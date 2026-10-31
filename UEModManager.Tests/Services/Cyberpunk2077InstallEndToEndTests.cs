using System.IO.Compression;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json.Linq;
using UEModManager.Models;
using UEModManager.Services;
using UEModManager.Services.Backends;
using UEModManager.Services.Config;
using UEModManager.Services.Conflict;

namespace UEModManager.Tests.Services;

/// <summary>
/// 赛博朋克2077 端到端：按游戏根打包的 MOD 导入 → 启用 → 虚拟加载启动。
/// 框架（CET、RED4ext，在 bin/ 与 red4ext/ 下）真实复制进游戏目录，archive/ 与 r6/ 虚拟出来；
/// 主程序在 bin\x64，从那里启动。
/// </summary>
public sealed class Cyberpunk2077InstallEndToEndTests : IDisposable
{
    private const string GameName = GameConfigService.Cyberpunk2077GameName;

    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "UEModManager.Tests", "Cp2077E2E 测试", Guid.NewGuid().ToString("N"));

    private string GameRoot => Path.Combine(_root, "steamapps", "common", "Cyberpunk 2077");
    private string Exe => Path.Combine(GameRoot, "bin", "x64", "Cyberpunk2077.exe");
    private string ModDir => Path.Combine(GameRoot, "archive", "pc", "mod");

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); }
        catch { /* 临时目录清理失败不影响测试结论 */ }
    }

    [Fact]
    public async Task GameRootArchives_ImportWithGameRootPaths_AndExeIsDetected()
    {
        CreateGame(exeSource: null);
        var f = await Fixture.OpenAsync(_root, GameRoot, ModDir);

        Assert.Equal(Exe, f.Game.AutoDetectExecutablePath(GameRoot, GameName));

        var amm = await ImportOneAsync(f, CreateArchive("AMM.zip", new()
        {
            [@"AMM\archive\pc\mod\AMM.archive"] = "archive",
            [@"AMM\bin\x64\plugins\cyber_engine_tweaks\mods\AMM\init.lua"] = "lua",
            [@"AMM\r6\scripts\AMM\a.reds"] = "reds",
        }));
        var loose = await ImportOneAsync(f, CreateArchive("Outfit.zip", new() { ["Outfit.archive"] = "outfit" }));

        Assert.Equal(PackageKind.Mod, amm.Kind);
        Assert.Contains(amm.Artifacts, a => a.RelativeTargetPath.Replace('\\', '/') == "bin/x64/plugins/cyber_engine_tweaks/mods/AMM/init.lua");
        Assert.Equal("archive/pc/mod/Outfit.archive", Assert.Single(loose.Artifacts).RelativeTargetPath.Replace('\\', '/'));

        var redmod = Assert.Single(await f.Imports.ImportSingleAsync(CreateArchive("RedMod.zip", new()
        {
            [@"mods\RedMod\info.json"] = "{}",
            [@"mods\RedMod\archives\a.archive"] = "a",
        })));
        Assert.False(redmod.Success);
        Assert.Contains("REDmod", redmod.ErrorMessage);
    }

    [RequiresVfsLauncherFact]
    public async Task VirtualLaunch_FrameworksCopied_ArchivesVirtual_StartsFromBinX64()
    {
        var launcherDir = Environment.GetEnvironmentVariable(VfsLauncherContractTests.EnvironmentVariable)!;
        CreateGame(exeSource: Path.Combine(launcherDir, "aivfs_probe.exe"));
        var f = await Fixture.OpenAsync(_root, GameRoot, ModDir);

        var amm = await ImportOneAsync(f, CreateArchive("AMM.zip", new()
        {
            [@"AMM\archive\pc\mod\AMM.archive"] = "archive",
            [@"AMM\bin\x64\plugins\cyber_engine_tweaks\mods\AMM\init.lua"] = "lua",
        }));
        await f.Profiles.AddPackagesToCurrentProfileAsync([amm]);
        await f.Profiles.SetPackageEnabledFlagAsync(amm.PackageKey, true);

        var result = Path.Combine(_root, "probe.json");
        string Q(string p) => $"\"{p}\"";
        var vfs = new VfsLaunchService(NullLogger<VfsLaunchService>.Instance,
            Path.Combine(launcherDir, "AiVfsLauncher.exe"), new ProcessVfsLauncherRunner(),
            TimeSpan.FromSeconds(30), TimeSpan.FromMilliseconds(100));
        var orchestrator = new LaunchOrchestrator(NullLogger<LaunchOrchestrator>.Instance, f.Game, f.Profiles,
            f.Views, f.Planner, f.Deployment, null!, Path.Combine(_root, "Sessions"), vfs, null,
            Path.Combine(_root, "VfsStorage"));

        var session = await orchestrator.LaunchAsync(new LaunchContext
        {
            GameName = GameName,
            ProfileId = f.Profiles.CurrentProfile!.Id,
            GameRootPath = GameRoot,
            ExecutablePath = Exe,
            WorkingDirectory = GameRoot,
            // 相对路径：只有工作目录是 bin\x64 时才写得到这里
            LaunchArguments = $"--out {Q(result)} --list {Q(ModDir)} --read {Q(Path.Combine(ModDir, "AMM.archive"))} --write probe-cwd.txt",
            DeploymentMode = DeploymentMode.Vfs,
            SkipConflictCheck = true,
        });

        Assert.True(session.Success, session.FailureReason);
        for (var i = 0; i < 300 && !File.Exists(result); i++) await Task.Delay(100);
        await Task.Delay(1500);

        var probe = JObject.Parse(await File.ReadAllTextAsync(result));
        Assert.Equal(["AMM.archive"], probe["lists"]![ModDir]!.Values<string>());
        Assert.Equal("archive", (string?)probe["reads"]![Path.Combine(ModDir, "AMM.archive")]);

        // CET 的 MOD 在 bin/ 下：钩子前加载，真实复制；archive 只在虚拟视图里
        Assert.True(File.Exists(Path.Combine(GameRoot, "bin", "x64", "plugins", "cyber_engine_tweaks", "mods", "AMM", "init.lua")));
        Assert.False(Directory.Exists(Path.Combine(GameRoot, "archive")));
        // 工作目录是 bin\x64：游戏新建的文件按游戏根收集到新增文件区
        Assert.True(File.Exists(Path.Combine(_root, "VfsStorage", GameName, "vfs", "_root", "bin", "x64", "probe-cwd.txt")));
    }

    private void CreateGame(string? exeSource)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Exe)!);
        if (exeSource != null) File.Copy(exeSource, Exe);
        else File.WriteAllText(Exe, "not really cyberpunk");
        File.WriteAllText(Path.Combine(GameRoot, "bin", "x64", "REDprelauncher.exe"), "launcher");
    }

    private static async Task<Package> ImportOneAsync(Fixture f, string archive)
    {
        var result = Assert.Single(await f.Imports.ImportSingleAsync(archive));
        Assert.True(result.Success, result.ErrorMessage);
        return result.Package!;
    }

    private string CreateArchive(string name, Dictionary<string, string> files)
    {
        var path = Path.Combine(_root, "downloads", name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (entry, content) in files)
        {
            using var stream = zip.CreateEntry(entry.Replace('\\', '/')).Open();
            stream.Write(Encoding.UTF8.GetBytes(content));
        }
        return path;
    }

    private sealed record Fixture(
        GameConfigService Game, ProfileService Profiles, PackageImportService Imports,
        ResolvedViewBuilder Views, DeploymentPlanner Planner, DeploymentService Deployment)
    {
        public static async Task<Fixture> OpenAsync(string root, string gamePath, string modPath)
        {
            var data = Path.Combine(root, "AppData");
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
            return new Fixture(game, profiles, imports, views,
                new DeploymentPlanner(NullLogger<DeploymentPlanner>.Instance, repository, store, profiles, game, views, state),
                new DeploymentService(NullLogger<DeploymentService>.Instance,
                    [new CopyBackend(NullLogger<CopyBackend>.Instance)], overwrites, state, Path.Combine(root, "Backups")));
        }
    }
}
