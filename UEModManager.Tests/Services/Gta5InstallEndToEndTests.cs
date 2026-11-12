using System.IO.Compression;
using Microsoft.Extensions.Logging.Abstractions;
using UEModManager.Models;
using UEModManager.Services;
using UEModManager.Services.Backends;
using UEModManager.Services.Config;
using UEModManager.Services.Conflict;
using UEModManager.Services.DeploymentPlanning;
using UEModManager.Services.Gta5;

namespace UEModManager.Tests.Services;

/// <summary>
/// GTA5（传承版）的安装效果端到端验证：<b>真实 zip 导入 → 启用 → 部署写盘 → 禁用 → 清理</b>，
/// 链路与 <see cref="ResidentEvilRequiemInstallEndToEndTests"/> 相同，不 mock 任何一层。
///
/// 期望：ScriptHookV / ASI 进游戏根，SHVDN 脚本进 <c>scripts/</c>，LSPDFR 的 <c>plugins/</c>、<c>lspdfr/</c> 原样，
/// mods 文件夹原样进游戏根 <c>mods/</c>；.oiv、替换原版 .rpf、dlcpacks 拒收；
/// 原版文件（GTA5.exe、x64a.rpf、update/update.rpf）一个字节都不动；
/// 禁用后游戏根没有任何会被 BattlEye 发现的残留。
/// </summary>
public sealed class Gta5InstallEndToEndTests : IDisposable
{
    private const string GameName = Gta5Game.LegacyGameName;

    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "UEModManager.Tests", "Gta5E2E", Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task ScriptMods_DeployIntoGameRoot_AndDisableLeavesNoOnlineResidue()
    {
        var gameRoot = CreateMirroredLayout();

        var detector = new GameConfigService(NullLogger<GameConfigService>.Instance, Path.Combine(_root, "probe.json"));
        Assert.Equal(EngineType.RageEngine, detector.GetEngineType(GameName));
        Assert.Equal(Path.Combine(gameRoot, "GTA5.exe"), detector.AutoDetectExecutablePath(gameRoot, GameName));

        var f = await Fixture.OpenAsync(_root, gameRoot, Path.Combine(gameRoot, "mods"));
        var originals = SnapshotOriginals(gameRoot);

        // ① ScriptHookV 官方发布包：bin/ 下三个文件进游戏根，readme 不部署
        var shv = await ImportOneAsync(f, "ScriptHookV_3407.0", new()
        {
            ["ScriptHookV_3407.0/bin/ScriptHookV.dll"] = "SHV",
            ["ScriptHookV_3407.0/bin/dinput8.dll"] = "ASILOADER",
            ["ScriptHookV_3407.0/bin/NativeTrainer.asi"] = "TRAINER",
            ["ScriptHookV_3407.0/readme.txt"] = "readme",
        });
        Assert.Equal(PackageKind.Plugin, shv.Kind);
        Assert.Equal(["dinput8.dll", "NativeTrainer.asi", "ScriptHookV.dll"],
            shv.Artifacts.Select(a => a.RelativeTargetPath).Order(StringComparer.OrdinalIgnoreCase));

        // ② SHVDN 脚本：作者只给了裸 dll + ini
        var script = await ImportOneAsync(f, "Simple Trainer", new()
        {
            ["Simple Trainer/SimpleTrainer.dll"] = "SCRIPT",
            ["Simple Trainer/SimpleTrainer.ini"] = "[cfg]",
        });
        var scriptDll = Path.Combine("scripts", "SimpleTrainer.dll");
        Assert.Contains(scriptDll, script.Artifacts.Select(a => a.RelativeTargetPath));

        // ③ LSPDFR：RAGEPluginHook.exe 必须保留（通用策略会丢弃所有 exe）
        var lspdfr = await ImportOneAsync(f, "LSPDFR", new()
        {
            ["LSPDFR/Grand Theft Auto V/RAGEPluginHook.exe"] = "RPH",
            ["LSPDFR/Grand Theft Auto V/plugins/LSPD First Response.dll"] = "LSPDFR",
            ["LSPDFR/Grand Theft Auto V/lspdfr/data/stations.xml"] = "<xml/>",
        });
        Assert.Equal(
            [Path.Combine("lspdfr", "data", "stations.xml"), Path.Combine("plugins", "LSPD First Response.dll"), "RAGEPluginHook.exe"],
            lspdfr.Artifacts.Select(a => a.RelativeTargetPath).Order(StringComparer.OrdinalIgnoreCase));

        // ④ OpenIV mods 文件夹：副本原样进 mods/，原版 update/update.rpf 不动
        var modsFolder = await ImportOneAsync(f, "Realistic Weather", new()
        {
            ["Realistic Weather/mods/update/update.rpf"] = "MODDED-UPDATE",
        });
        var moddedUpdate = Path.Combine("mods", "update", "update.rpf");
        Assert.Equal([moddedUpdate], modsFolder.Artifacts.Select(a => a.RelativeTargetPath));

        // ⑤ 拒收：坏的 .oiv、替换原版 rpf、只能替换进 rpf 的松散资源
        // .oiv 第二期起按 OIV 安装；不是 zip 的坏包给出明确原因
        await AssertRejectedAsync(f, CreateFile("Car Pack.oiv", "OIV"), "zip");
        await AssertRejectedAsync(f, CreateArchive("Better Sky", new() { ["Better Sky/update/update.rpf"] = "X" }), "原版");
        await AssertRejectedAsync(f, CreateArchive("HD Police", new() { ["HD Police/police.ytd"] = "X" }), "OpenIV");
        await AssertRejectedAsync(f, CreateFile("x64v.rpf", "X"), "原版");

        // ⑥ 启用并部署
        var enabled = new[] { shv, script, lspdfr, modsFolder };
        await f.Profiles.AddPackagesToCurrentProfileAsync(enabled);
        foreach (var package in enabled)
            await f.Profiles.SetPackageEnabledFlagAsync(package.PackageKey, true);
        var deployed = await f.DeployAsync();
        Assert.Equal(DeploymentStatus.Committed, deployed.Status);

        var expected = new Dictionary<string, string>
        {
            ["ScriptHookV.dll"] = "SHV",
            ["dinput8.dll"] = "ASILOADER",
            ["NativeTrainer.asi"] = "TRAINER",
            [scriptDll] = "SCRIPT",
            ["RAGEPluginHook.exe"] = "RPH",
            [Path.Combine("plugins", "LSPD First Response.dll")] = "LSPDFR",
            [moddedUpdate] = "MODDED-UPDATE",
        };
        foreach (var (rel, content) in expected)
            Assert.Equal(content, await File.ReadAllTextAsync(Path.Combine(gameRoot, rel)));

        Assert.False(File.Exists(Path.Combine(gameRoot, "readme.txt")));
        Assert.Equal(originals, SnapshotOriginals(gameRoot));

        // 部署后扫描：加载器与 ASI 被认出是线上风险
        var residue = Gta5OnlineSafetyService.ScanResidue(gameRoot).Select(r => r.RelativePath).ToArray();
        Assert.Equal(["dinput8.dll", "NativeTrainer.asi", "ScriptHookV.dll"], residue);

        // ⑦ 禁用后重新部署：全部移除，游戏根没有任何线上残留，原版文件原样
        foreach (var package in enabled)
            await f.Profiles.SetPackageEnabledFlagAsync(package.PackageKey, false);
        var removed = await f.DeployAsync();
        Assert.Equal(DeploymentStatus.Committed, removed.Status);
        foreach (var rel in expected.Keys)
            Assert.False(File.Exists(Path.Combine(gameRoot, rel)), $"禁用后仍残留: {rel}");
        Assert.Empty(Gta5OnlineSafetyService.ScanResidue(gameRoot));
        Assert.Equal(originals, SnapshotOriginals(gameRoot));
    }

    [Fact]
    public async Task ManuallyInstalledLoader_IsMovedOutOfGameRoot()
    {
        var gameRoot = CreateMirroredLayout();
        var originals = SnapshotOriginals(gameRoot);
        await File.WriteAllTextAsync(Path.Combine(gameRoot, "dinput8.dll"), "MANUAL");
        await File.WriteAllTextAsync(Path.Combine(gameRoot, "Manual.asi"), "ASI");
        Directory.CreateDirectory(Path.Combine(gameRoot, "scripts"));
        await File.WriteAllTextAsync(Path.Combine(gameRoot, "scripts", "Hidden.asi"), "ASI2");

        var residue = Gta5OnlineSafetyService.ScanResidue(gameRoot);
        Assert.Equal(3, residue.Count);

        var destination = Path.Combine(_root, "quarantine");
        var result = Gta5OnlineSafetyService.Quarantine(gameRoot, destination, residue);

        Assert.Equal(3, result.Moved.Count);
        Assert.Empty(result.Failed);
        Assert.Equal(destination, result.Destination);
        Assert.Empty(Gta5OnlineSafetyService.ScanResidue(gameRoot));
        // 移走而不是删除，保持相对路径，可以原样放回
        Assert.Equal("MANUAL", await File.ReadAllTextAsync(Path.Combine(destination, "dinput8.dll")));
        Assert.Equal("ASI2", await File.ReadAllTextAsync(Path.Combine(destination, "scripts", "Hidden.asi")));
        Assert.Equal(originals, SnapshotOriginals(gameRoot));
    }

    [Fact]
    public async Task SingleFiles_AsiToRoot_ScriptSourceToScripts()
    {
        var gameRoot = CreateMirroredLayout();
        var f = await Fixture.OpenAsync(_root, gameRoot, Path.Combine(gameRoot, "mods"));

        var asi = Assert.Single(await f.Imports.ImportSingleAsync(CreateFile("OpenCamera.asi", "ASI")));
        Assert.True(asi.Success, asi.ErrorMessage);
        Assert.Equal(["OpenCamera.asi"], asi.Package!.Artifacts.Select(a => a.RelativeTargetPath));
        Assert.True(asi.Package.PreservesInstallLayout);

        var cs = Assert.Single(await f.Imports.ImportSingleAsync(CreateFile("NoWanted.cs", "// cs")));
        Assert.True(cs.Success, cs.ErrorMessage);
        Assert.Equal([Path.Combine("scripts", "NoWanted.cs")], cs.Package!.Artifacts.Select(a => a.RelativeTargetPath));

        await f.Profiles.AddPackagesToCurrentProfileAsync([asi.Package, cs.Package]);
        await f.Profiles.SetPackageEnabledFlagAsync(asi.Package.PackageKey, true);
        await f.Profiles.SetPackageEnabledFlagAsync(cs.Package.PackageKey, true);
        Assert.Equal(DeploymentStatus.Committed, (await f.DeployAsync()).Status);
        Assert.True(File.Exists(Path.Combine(gameRoot, "OpenCamera.asi")));
        Assert.True(File.Exists(Path.Combine(gameRoot, "scripts", "NoWanted.cs")));
    }

    // ─── 场景搭建 ───

    private static async Task<Package> ImportOneAsync(Fixture f, string name, Dictionary<string, string> entries)
    {
        var results = await f.Imports.ImportSingleAsync(f.Archive(name, entries));
        var result = Assert.Single(results);
        Assert.True(result.Success, result.ErrorMessage);
        Assert.True(result.Package!.PreservesInstallLayout);
        Assert.Null(result.Package.TargetRootPath);
        return result.Package;
    }

    private static async Task AssertRejectedAsync(Fixture f, string path, string reasonFragment)
    {
        var result = Assert.Single(await f.Imports.ImportSingleAsync(path));
        Assert.False(result.Success);
        Assert.Contains(reasonFragment, result.ErrorMessage);
    }

    /// <summary>Steam 传承版目录：游戏根有主程序、启动器入口、BattlEye 外壳与原版 rpf。</summary>
    private static readonly string[] OriginalFiles =
    [
        "GTA5.exe", "PlayGTAV.exe", "GTA5_BE.exe", "x64a.rpf", "common.rpf",
        "bink2w64.dll", "steam_api64.dll", Path.Combine("update", "update.rpf"),
    ];

    private string CreateMirroredLayout()
    {
        var root = Path.Combine(_root, "steamapps", "common", "Grand Theft Auto V");
        foreach (var rel in OriginalFiles)
        {
            var full = Path.Combine(root, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, "ORIGINAL:" + rel);
        }
        return root;
    }

    private string CreateFile(string name, string content)
    {
        var path = Path.Combine(_root, "drops", Guid.NewGuid().ToString("N"), name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    private string CreateArchive(string name, Dictionary<string, string> entries)
        => BuildArchive(_root, name, entries);

    private static string BuildArchive(string root, string name, Dictionary<string, string> entries)
    {
        var staging = Path.Combine(root, "staging", Guid.NewGuid().ToString("N"));
        foreach (var (rel, content) in entries)
        {
            var full = Path.Combine(staging, rel.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, content);
        }

        var zipDir = Path.Combine(root, "zips", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(zipDir);
        var zip = Path.Combine(zipDir, name + ".zip");
        ZipFile.CreateFromDirectory(staging, zip);
        return zip;
    }

    /// <summary>原版文件（OriginalFiles）的名字、大小、时间与内容，证明部署 / 禁用都没碰它们。</summary>
    private static string SnapshotOriginals(string gameRoot)
        => string.Join("\n", OriginalFiles
            .Select(rel => new FileInfo(Path.Combine(gameRoot, rel)))
            .Select(i => $"{Path.GetRelativePath(gameRoot, i.FullName)}|{i.Length}|{i.LastWriteTimeUtc.Ticks}|{File.ReadAllText(i.FullName)}"));

    private sealed record Fixture(
        string Root, ProfileService Profiles, PackageImportService Imports,
        ResolvedViewBuilder Views, DeploymentPlanner Planner, DeploymentService Deployment)
    {
        public string Archive(string name, Dictionary<string, string> entries) => BuildArchive(Root, name, entries);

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

            return new Fixture(root, profiles, imports, views,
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
