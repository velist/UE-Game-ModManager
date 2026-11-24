using System.IO.Compression;
using Microsoft.Extensions.Logging.Abstractions;
using UEModManager.Models;
using UEModManager.Services;
using UEModManager.Services.Backends;
using UEModManager.Services.Config;
using UEModManager.Services.Conflict;
using UEModManager.Services.DeploymentPlanning;

namespace UEModManager.Tests.Services;

/// <summary>
/// 生化危机9 的安装效果端到端验证：<b>真实 zip 导入 → 启用 → 部署写盘 → 禁用 → 清理</b>，
/// 链路与 <see cref="PhantomBladeZeroInstallEndToEndTests"/> 相同，不 mock 任何一层。
///
/// 旧实现的部署结果（MOD 目录 = natives）：pak 落成 <c>natives/&lt;包名&gt;/re_chunk_000.pak.patch_002.pak</c>，
/// 松散文件落成 <c>natives/&lt;包名&gt;/leon.tex.241106027</c>，modinfo.ini 与预览图进了游戏根 —— 全部不生效。
///
/// 期望布局（REFramework 加载）：
/// <list type="bullet">
/// <item>pak → <c>pak_mods/&lt;包名&gt;/&lt;包名&gt;.pak</c>（REFramework 递归扫描、自动排号）</item>
/// <item>松散文件 → <c>natives/stm/...</c> 原路径（LooseFileLoader）</item>
/// <item>脚本 → <c>reframework/autorun/</c></item>
/// </list>
/// 游戏根布局照 Capcom 官方排障帖：<c>RESIDENT EVIL requiem BIOHAZARD requiem\re9.exe</c>。
/// </summary>
public sealed class ResidentEvilRequiemInstallEndToEndTests : IDisposable
{
    private const string GameName = "生化危机9";

    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "UEModManager.Tests", "Re9E2E", Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task FluffyShapedArchives_DeployToReFrameworkLayout_AndDisableCleansUp()
    {
        var gameRoot = CreateMirroredLayout();

        var detector = new GameConfigService(NullLogger<GameConfigService>.Instance, Path.Combine(_root, "probe.json"));
        Assert.Equal(EngineType.REEngine, detector.GetEngineType(GameName));
        Assert.Equal(Path.Combine(gameRoot, "re9.exe"), detector.AutoDetectExecutablePath(gameRoot, GameName));

        var modPath = Path.Combine(gameRoot, "pak_mods");
        var f = await Fixture.OpenAsync(_root, gameRoot, modPath);
        var originals = SnapshotRoot(gameRoot);

        // ① pak MOD：Fluffy 格式，作者给的是"手动丢进游戏根"用的补丁式名字
        var pakResults = await f.Imports.ImportSingleAsync(CreateArchive("Better Flashlight v1.2", new()
        {
            ["Better Flashlight/modinfo.ini"] = "name=Better Flashlight\r\nversion=1.2\r\n",
            ["Better Flashlight/screenshot.jpg"] = "JPEG",
            ["Better Flashlight/readme.txt"] = "装法：丢进游戏根",
            ["Better Flashlight/re_chunk_000.pak.sub_000.pak.patch_002.pak"] = "PAK:flashlight",
        }));
        var pak = Assert.Single(pakResults, r => r.Success).Package!;
        Assert.Equal("Better Flashlight", pak.DisplayName);
        Assert.Equal(PackageKind.Mod, pak.Kind);
        // pak 记的是相对游戏根的完整位置，不靠配置里的"MOD 路径"
        Assert.Equal([Path.Combine("pak_mods", "Better Flashlight", "Better Flashlight.pak")],
            pak.Artifacts.Select(a => a.RelativeTargetPath));

        // ② 松散文件 MOD：两个互斥选项，必须拆成两个包
        var looseResults = await f.Imports.ImportSingleAsync(CreateArchive("Leon Outfit", new()
        {
            ["Leon Outfit/modinfo.ini"] = "name=Leon Outfit",
            ["Leon Outfit/screenshot.png"] = "PNG",
            ["Leon Outfit/Black/modinfo.ini"] = "name=Leon Black",
            ["Leon Outfit/Black/natives/stm/character/leon.tex.241106027"] = "TEX:black",
            ["Leon Outfit/White/modinfo.ini"] = "name=Leon White",
            ["Leon Outfit/White/natives/stm/character/leon.tex.241106027"] = "TEX:white",
        }));
        Assert.All(looseResults, r => Assert.True(r.Success, r.ErrorMessage));
        Assert.Equal(["Leon Black", "Leon White"], looseResults.Select(r => r.Package!.DisplayName));
        var black = looseResults[0].Package!;
        var texRel = Path.Combine("natives", "stm", "character", "leon.tex.241106027");
        Assert.Equal([texRel], black.Artifacts.Select(a => a.RelativeTargetPath));
        Assert.NotEqual(PackageKind.Mod, black.Kind);

        // ③ REFramework 脚本：压缩包里少了 reframework/ 这一层
        var scriptResults = await f.Imports.ImportSingleAsync(CreateArchive("FOV Slider", new()
        {
            ["FOV Slider/autorun/fov_slider.lua"] = "-- lua",
        }));
        var script = Assert.Single(scriptResults, r => r.Success).Package!;
        var luaRel = Path.Combine("reframework", "autorun", "fov_slider.lua");
        Assert.Equal([luaRel], script.Artifacts.Select(a => a.RelativeTargetPath));

        // ④ 启用并部署
        var enabled = new[] { pak, black, script };
        await f.Profiles.AddPackagesToCurrentProfileAsync(enabled);
        foreach (var package in enabled)
            await f.Profiles.SetPackageEnabledFlagAsync(package.PackageKey, true);
        var deployed = await f.DeployAsync();
        Assert.Equal(DeploymentStatus.Committed, deployed.Status);

        var pakOnDisk = Path.Combine(modPath, pak.PackageKey, "Better Flashlight.pak");
        var texOnDisk = Path.Combine(gameRoot, texRel);
        var luaOnDisk = Path.Combine(gameRoot, luaRel);
        Assert.Equal("PAK:flashlight", await File.ReadAllTextAsync(pakOnDisk));
        Assert.Equal("TEX:black", await File.ReadAllTextAsync(texOnDisk));
        Assert.Equal("-- lua", await File.ReadAllTextAsync(luaOnDisk));

        // 元数据与说明不进游戏目录；官方 pak 一个字节都不能动
        Assert.Empty(Directory.EnumerateFiles(gameRoot, "modinfo.ini", SearchOption.AllDirectories));
        Assert.Empty(Directory.EnumerateFiles(gameRoot, "screenshot.*", SearchOption.AllDirectories));
        Assert.Empty(Directory.EnumerateFiles(gameRoot, "readme.txt", SearchOption.AllDirectories));
        Assert.Equal(originals, SnapshotRoot(gameRoot));

        // ⑤ 禁用后重新部署：全部移除
        foreach (var package in enabled)
            await f.Profiles.SetPackageEnabledFlagAsync(package.PackageKey, false);
        var removed = await f.DeployAsync();
        Assert.Equal(DeploymentStatus.Committed, removed.Status);
        Assert.False(File.Exists(pakOnDisk), $"禁用后仍残留: {pakOnDisk}");
        Assert.False(File.Exists(texOnDisk), $"禁用后仍残留: {texOnDisk}");
        Assert.False(File.Exists(luaOnDisk), $"禁用后仍残留: {luaOnDisk}");
        Assert.Equal(originals, SnapshotRoot(gameRoot));
    }

    [Fact]
    public async Task SingleLuaFile_GoesToAutorun_AndBareTextureIsRejected()
    {
        var gameRoot = CreateMirroredLayout();
        var f = await Fixture.OpenAsync(_root, gameRoot, Path.Combine(gameRoot, "pak_mods"));

        var lua = Path.Combine(_root, "drops", "no_vignette.lua");
        Directory.CreateDirectory(Path.GetDirectoryName(lua)!);
        await File.WriteAllTextAsync(lua, "-- lua");
        var luaResult = Assert.Single(await f.Imports.ImportSingleAsync(lua));
        Assert.True(luaResult.Success, luaResult.ErrorMessage);
        Assert.Equal([Path.Combine("reframework", "autorun", "no_vignette.lua")],
            luaResult.Package!.Artifacts.Select(a => a.RelativeTargetPath));

        // 单个松散资源没有 natives 路径，装到哪里游戏都读不到：拒收并说明原因
        var tex = Path.Combine(_root, "drops", "leon.tex.241106027");
        await File.WriteAllTextAsync(tex, "TEX");
        var texResult = Assert.Single(await f.Imports.ImportSingleAsync(tex));
        Assert.False(texResult.Success);
        Assert.Contains("natives", texResult.ErrorMessage);
    }

    // ─── 场景搭建 ───

    private string CreateMirroredLayout()
    {
        var root = Path.Combine(_root, "steamapps", "common", "RESIDENT EVIL requiem BIOHAZARD requiem");
        foreach (var rel in new[]
                 {
                     "re9.exe",
                     "CrashReport.exe",
                     "InstallerMessage.exe",
                     "re_chunk_000.pak",
                     "re_chunk_000.pak.sub_000.pak",
                     "re_chunk_000.pak.sub_000.pak.patch_001.pak",
                     "dinput8.dll",
                 })
        {
            var full = Path.Combine(root, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, "ORIGINAL:" + rel);
        }
        return root;
    }

    private string CreateArchive(string name, Dictionary<string, string> entries)
    {
        var staging = Path.Combine(_root, "staging", Guid.NewGuid().ToString("N"));
        foreach (var (rel, content) in entries)
        {
            var full = Path.Combine(staging, rel.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, content);
        }

        var zip = Path.Combine(_root, name + ".zip");
        ZipFile.CreateFromDirectory(staging, zip);
        return zip;
    }

    /// <summary>游戏根顶层原有文件的名字与大小/时间，用来证明部署没碰它们。</summary>
    private static string SnapshotRoot(string gameRoot)
        => string.Join("\n", Directory.GetFiles(gameRoot, "*", SearchOption.TopDirectoryOnly)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .Select(p => new FileInfo(p))
            .Select(i => $"{i.Name}|{i.Length}|{i.LastWriteTimeUtc.Ticks}"));

    private sealed record Fixture(
        ProfileService Profiles, PackageImportService Imports,
        ResolvedViewBuilder Views, DeploymentPlanner Planner, DeploymentService Deployment)
    {
        public static async Task<Fixture> OpenAsync(string root, string gamePath, string modPath)
        {
            var data = Path.Combine(root, "Data");
            var store = new ObjectStore(NullLogger<ObjectStore>.Instance, Path.Combine(root, "Repository"));
            var repository = new PackageRepository(NullLogger<PackageRepository>.Instance, store, data);
            var profiles = new ProfileService(NullLogger<ProfileService>.Instance, data);
            var game = new GameConfigService(NullLogger<GameConfigService>.Instance, Path.Combine(root, "config.json"));
            game.Config.GameName = GameName;
            game.Config.GamePath = gamePath;
            game.Config.ModPath = modPath;

            await repository.SetCurrentGameAsync(GameName);
            await profiles.SetCurrentGameAsync(GameName);

            var overwrites = new OverwriteStore(NullLogger<OverwriteStore>.Instance, repository, null!,
                data, Path.Combine(root, "Overwrites"));
            await overwrites.SetCurrentGameAsync(GameName);

            var imports = new PackageImportService(NullLogger<PackageImportService>.Instance,
                repository, store, game,
                new RepositoryReclaimService(NullLogger<RepositoryReclaimService>.Instance, store, data),
                new AssetIndexService(NullLogger<AssetIndexService>.Instance, store, data));
            var views = new ResolvedViewBuilder(NullLogger<ResolvedViewBuilder>.Instance, repository, profiles,
                new ConfigMergeEngine(NullLogger<ConfigMergeEngine>.Instance), overwrites, game);
            var state = new DeploymentStateStore(NullLogger<DeploymentStateStore>.Instance,
                Path.Combine(root, "DeploymentState"));

            return new Fixture(profiles, imports, views,
                new DeploymentPlanner(NullLogger<DeploymentPlanner>.Instance,
                    repository, store, profiles, game, views, state),
                new DeploymentService(NullLogger<DeploymentService>.Instance,
                    [new CopyBackend(NullLogger<CopyBackend>.Instance)], overwrites, state,
                    Path.Combine(root, "Backups")));
        }

        public async Task<DeploymentTransaction> DeployAsync()
        {
            var view = await Views.BuildAsync();
            var plan = await Planner.CreatePlanForViewAsync(view);
            return await Deployment.ExecuteAsync(plan);
        }
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); }
        catch { /* 临时目录清理失败不影响测试结论 */ }
    }
}
