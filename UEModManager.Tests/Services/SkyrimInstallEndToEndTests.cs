using System.IO.Compression;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json.Linq;
using UEModManager.Models;
using UEModManager.Services;
using UEModManager.Services.Backends;
using UEModManager.Services.Config;
using UEModManager.Services.Conflict;
using UEModManager.Services.Vfs;

namespace UEModManager.Tests.Services;

/// <summary>
/// 上古卷轴5 特别版端到端：<b>Nexus 形状的压缩包导入 → 启用 → 最终视图 / plugins.txt → 部署或虚拟加载</b>，
/// 不 mock 任何一层。游戏目录在临时目录里复刻（SkyrimSE.exe + Data\Skyrim.esm）。
/// </summary>
public sealed class SkyrimInstallEndToEndTests : IDisposable
{
    private const string GameName = GameConfigService.SkyrimGameName;

    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "UEModManager.Tests", "SkyrimE2E 测试", Guid.NewGuid().ToString("N"));

    private string GameRoot => Path.Combine(_root, "steamapps", "common", "Skyrim Special Edition");
    private string Data => Path.Combine(GameRoot, "Data");
    private string LocalAppData => Path.Combine(_root, "LocalAppData", "Skyrim Special Edition");

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); }
        catch { /* 临时目录清理失败不影响测试结论 */ }
    }

    [Fact]
    public async Task NexusShapedArchives_ImportIntoData_PluginsSorted_CopyDeployAndCleanup()
    {
        CreateGame(exeSource: null);
        var f = await Fixture.OpenAsync(_root, GameRoot, Data);

        var skyui = await ImportOneAsync(f, CreateArchive("SkyUI_5_2_SE.zip", new()
        {
            [@"SkyUI_5_2_SE\Data\SkyUI_SE.esp"] = Plugin("Skyrim.esm"),
            [@"SkyUI_5_2_SE\Data\interface\skyui\a.swf"] = Text("swf"),
            [@"SkyUI_5_2_SE\readme.txt"] = Text("readme"),
        }));
        var patch = await ImportOneAsync(f, CreateArchive("Armor Patch.zip", new()
        {
            ["Armor Patch.esp"] = Plugin("Skyrim.esm", "SkyUI_SE.esp"),
            [@"textures\爱酱\chest.dds"] = Text("dds"),
        }));

        // 路径相对游戏根，不套包目录；说明文件不进游戏
        Assert.True(skyui.PreservesInstallLayout);
        Assert.Equal(PackageKind.Mod, skyui.Kind);
        Assert.Equal(["Data/SkyUI_SE.esp", "Data/interface/skyui/a.swf"],
            skyui.Artifacts.Select(a => a.RelativeTargetPath.Replace('\\', '/')).OrderByDescending(p => p.EndsWith(".esp")));
        Assert.Contains(patch.Artifacts, a => a.RelativeTargetPath.Replace('\\', '/') == "Data/textures/爱酱/chest.dds");

        // 带安装向导的整体拒绝，不装半套
        var fomod = await f.Imports.ImportSingleAsync(CreateArchive("Fomod Mod.zip", new()
        {
            [@"fomod\ModuleConfig.xml"] = Text("<config/>"),
            [@"00 Core\Core.esp"] = Plugin(),
        }));
        var refused = Assert.Single(fomod);
        Assert.False(refused.Success);
        Assert.Contains("安装向导", refused.ErrorMessage);

        // 补丁先启用：顺序仍然要把前置排在前面
        await f.Profiles.AddPackagesToCurrentProfileAsync([patch, skyui]);
        await f.Profiles.SetPackageEnabledFlagAsync(patch.PackageKey, true);
        await f.Profiles.SetPackageEnabledFlagAsync(skyui.PackageKey, true);

        var view = await f.Views.BuildAsync();
        Assert.Contains(view.Entries, e => SamePath(e.TargetAbsolutePath, Path.Combine(Data, "SkyUI_SE.esp")));
        Assert.Contains(view.Entries, e => SamePath(e.TargetAbsolutePath, Path.Combine(Data, "textures", "爱酱", "chest.dds")));

        var plugins = new SkyrimPluginsService(NullLogger<SkyrimPluginsService>.Instance, LocalAppData);
        var order = plugins.Resolve(view);
        Assert.Empty(order.Problems);
        Assert.Equal(["SkyUI_SE.esp", "Armor Patch.esp"], order.Order);

        // 虚拟加载拆分：Data 下全部虚拟，没有必须真实复制的文件
        var split = VfsPlanBuilder.Build(new VfsPlanRequest
        {
            View = view,
            InstanceName = "x",
            Launch = new VfsLaunchSpec(Path.Combine(GameRoot, "SkyrimSE.exe")),
            RealFilePatterns = EngineProfile.Get(EngineType.CreationEngine).VfsRealFilePatterns,
        });
        Assert.Empty(split.RealFileView.Entries);
        Assert.All(split.Plan.Mappings, m => Assert.StartsWith(Data, m.Destination, StringComparison.OrdinalIgnoreCase));

        // 复制部署（虚拟加载被拦时的退路）：直接落进 Data，禁用后清理干净
        Assert.Equal(DeploymentStatus.Committed, (await f.DeployAsync()).Status);
        Assert.True(File.Exists(Path.Combine(Data, "SkyUI_SE.esp")));
        Assert.True(File.Exists(Path.Combine(Data, "interface", "skyui", "a.swf")));
        Assert.False(Directory.Exists(Path.Combine(Data, skyui.PackageKey)));

        await f.Profiles.SetPackageEnabledFlagAsync(patch.PackageKey, false);
        await f.Profiles.SetPackageEnabledFlagAsync(skyui.PackageKey, false);
        Assert.Equal(DeploymentStatus.Committed, (await f.DeployAsync()).Status);
        Assert.Equal(["Skyrim.esm"], Directory.EnumerateFileSystemEntries(Data).Select(Path.GetFileName));
    }

    [Fact]
    public async Task MissingMaster_BlocksLaunchWithPlayerReadableReason()
    {
        CreateGame(exeSource: null);
        var f = await Fixture.OpenAsync(_root, GameRoot, Data);
        var patch = await ImportOneAsync(f, CreateArchive("Patch.zip", new()
        {
            ["Patch.esp"] = Plugin("Skyrim.esm", "SkyUI_SE.esp"),
        }));
        await f.Profiles.AddPackagesToCurrentProfileAsync([patch]);
        await f.Profiles.SetPackageEnabledFlagAsync(patch.PackageKey, true);

        var session = await f.Orchestrator(_root, LocalAppData, vfs: null).LaunchAsync(Context(f, ""));

        Assert.False(session.Success);
        Assert.Contains("“Patch.esp”需要前置“SkyUI_SE.esp”", session.FailureReason);
        Assert.Equal(["Skyrim.esm"], Directory.EnumerateFileSystemEntries(Data).Select(Path.GetFileName));
    }

    [RequiresVfsLauncherFact]
    public async Task VirtualLaunch_GameSeesModsAndProfilePluginsTxt_GameFolderUntouched()
    {
        var launcherDir = Environment.GetEnvironmentVariable(VfsLauncherContractTests.EnvironmentVariable)!;
        // 假游戏：把测试用的 aivfs_probe 当作 SkyrimSE.exe
        CreateGame(exeSource: Path.Combine(launcherDir, "aivfs_probe.exe"));
        var f = await Fixture.OpenAsync(_root, GameRoot, Data);

        var skyui = await ImportOneAsync(f, CreateArchive("SkyUI.zip", new()
        {
            [@"SkyUI\Data\SkyUI_SE.esp"] = Plugin("Skyrim.esm"),
            [@"SkyUI\Data\interface\skyui\a.swf"] = Text("swf"),
        }));
        await f.Profiles.AddPackagesToCurrentProfileAsync([skyui]);
        await f.Profiles.SetPackageEnabledFlagAsync(skyui.PackageKey, true);

        var plugins = new SkyrimPluginsService(NullLogger<SkyrimPluginsService>.Instance, LocalAppData);
        var result = Path.Combine(_root, "probe.json");
        string Q(string p) => $"\"{p}\"";
        var args = $"--out {Q(result)} --list {Q(Data)} --read {Q(Path.Combine(Data, "SkyUI_SE.esp"))} " +
                   $"--read {Q(plugins.GamePluginsTxtPath)} --write {Q(Path.Combine(Data, "SKSE", "skse64.log"))}";

        var vfs = new VfsLaunchService(NullLogger<VfsLaunchService>.Instance,
            Path.Combine(launcherDir, "AiVfsLauncher.exe"), new ProcessVfsLauncherRunner(),
            TimeSpan.FromSeconds(30), TimeSpan.FromMilliseconds(100));
        var session = await f.Orchestrator(_root, LocalAppData, vfs).LaunchAsync(Context(f, args));

        Assert.True(session.Success, session.FailureReason);
        Assert.True(session.UsedVirtualDeployment);
        await WaitForFileAsync(result);

        var probe = JObject.Parse(await File.ReadAllTextAsync(result));
        var listed = probe["lists"]![Data]!.Values<string>().ToList();
        Assert.Contains("SkyUI_SE.esp", listed);
        Assert.Contains("interface", listed);
        Assert.Equal(Encoding.Latin1.GetString(Plugin("Skyrim.esm")),
            Encoding.Latin1.GetString(Encoding.UTF8.GetBytes((string)probe["reads"]![Path.Combine(Data, "SkyUI_SE.esp")]!)));
        Assert.Contains("*SkyUI_SE.esp\r\n", (string?)probe["reads"]![plugins.GamePluginsTxtPath]);

        // 游戏目录与玩家的 plugins.txt 都保持原样；游戏写的日志进了新增文件区
        Assert.Equal(["Skyrim.esm"], Directory.EnumerateFileSystemEntries(Data).Select(Path.GetFileName));
        Assert.False(File.Exists(plugins.GamePluginsTxtPath));
        Assert.True(File.Exists(Path.Combine(_root, "VfsStorage", GameName, "vfs", "Data", "SKSE", "skse64.log")));
    }

    // ─── 场景搭建 ───

    private void CreateGame(string? exeSource)
    {
        Directory.CreateDirectory(Data);
        File.WriteAllBytes(Path.Combine(Data, "Skyrim.esm"), Plugin());
        var exe = Path.Combine(GameRoot, "SkyrimSE.exe");
        if (exeSource != null) File.Copy(exeSource, exe);
        else File.WriteAllText(exe, "not really skyrim");
    }

    private static LaunchContext Context(Fixture f, string arguments) => new()
    {
        GameName = GameName,
        ProfileId = f.Profiles.CurrentProfile!.Id,
        GameRootPath = f.GameRoot,
        ExecutablePath = Path.Combine(f.GameRoot, "SkyrimSE.exe"),
        WorkingDirectory = f.GameRoot,
        LaunchArguments = arguments,
        DeploymentMode = DeploymentMode.Vfs,
        SkipConflictCheck = true,
    };

    private static async Task<Package> ImportOneAsync(Fixture f, string archive)
    {
        var results = await f.Imports.ImportSingleAsync(archive);
        var result = Assert.Single(results);
        Assert.True(result.Success, result.ErrorMessage);
        return result.Package!;
    }

    private string CreateArchive(string name, Dictionary<string, byte[]> files)
    {
        var path = Path.Combine(_root, "downloads", name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (entry, content) in files)
        {
            using var stream = zip.CreateEntry(entry.Replace('\\', '/')).Open();
            stream.Write(content);
        }
        return path;
    }

    private static byte[] Text(string text) => Encoding.UTF8.GetBytes(text);

    /// <summary>最小的 TES4 插件文件头，带指定的前置。</summary>
    private static byte[] Plugin(params string[] masters)
    {
        var data = new MemoryStream();
        void Sub(string type, byte[] payload)
        {
            data.Write(Encoding.ASCII.GetBytes(type));
            data.Write(BitConverter.GetBytes((ushort)payload.Length));
            data.Write(payload);
        }
        Sub("HEDR", new byte[12]);
        foreach (var m in masters)
        {
            Sub("MAST", [.. Encoding.ASCII.GetBytes(m), 0]);
            Sub("DATA", new byte[8]);
        }
        var file = new MemoryStream();
        file.Write(Encoding.ASCII.GetBytes("TES4"));
        file.Write(BitConverter.GetBytes((uint)data.Length));
        file.Write(new byte[16]);
        file.Write(data.ToArray());
        return file.ToArray();
    }

    private static bool SamePath(string a, string b)
        => string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    private static async Task WaitForFileAsync(string path)
    {
        for (var i = 0; i < 300 && !File.Exists(path); i++)
            await Task.Delay(100);
        Assert.True(File.Exists(path), $"假游戏没有写出结果: {path}");
        // 留出时间让启动器撤掉虚拟文件系统、删掉临时目录
        await Task.Delay(1500);
    }

    private sealed record Fixture(
        string GameRoot, GameConfigService Game, ProfileService Profiles, PackageImportService Imports,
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

            return new Fixture(gamePath, game, profiles, imports, views,
                new DeploymentPlanner(NullLogger<DeploymentPlanner>.Instance,
                    repository, store, profiles, game, views, state),
                new DeploymentService(NullLogger<DeploymentService>.Instance,
                    [new CopyBackend(NullLogger<CopyBackend>.Instance)], overwrites, state,
                    Path.Combine(root, "Backups")));
        }

        public LaunchOrchestrator Orchestrator(string root, string localAppData, VfsLaunchService? vfs)
            => new(NullLogger<LaunchOrchestrator>.Instance, Game, Profiles, Views, Planner, Deployment, null!,
                Path.Combine(root, "Sessions"), vfs,
                new SkyrimPluginsService(NullLogger<SkyrimPluginsService>.Instance, localAppData),
                Path.Combine(root, "VfsStorage"));

        public async Task<DeploymentTransaction> DeployAsync()
        {
            var view = await Views.BuildAsync();
            var plan = await Planner.CreatePlanForViewAsync(view);
            return await Deployment.ExecuteAsync(plan);
        }
    }
}
