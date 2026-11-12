using System.IO.Compression;
using System.Net.Http;
using Microsoft.Extensions.Logging.Abstractions;
using UEModManager.Models;
using UEModManager.Services;
using UEModManager.Services.Backends;
using UEModManager.Services.Config;
using UEModManager.Services.Conflict;
using UEModManager.Services.DeploymentPlanning;
using UEModManager.Services.Loaders;
using UEModManager.Tests.Infrastructure;
using UEModManager.ViewModels;

namespace UEModManager.Tests.Services;

/// <summary>
/// 「一键安装 REFramework」的安装与更新链路：<b>下载好的压缩包 → 导入成插件包 → 部署 → 检测</b>，
/// 走真实的 MainViewModel 与部署服务（网络下载部分不在这里测）。
///
/// 压缩包形状照 2026-11 的 REFramework-nightly 通用包：只有 dinput8.dll 与 reframework_revision.txt。
/// 旧逻辑会把 revision 文件当成"说明 txt"丢掉，装完就再也读不出版本。
/// </summary>
public sealed class REFrameworkInstallEndToEndTests : IDisposable
{
    private const string GameName = "生化危机9";
    private const string OldRevision = "b3b05ff5ae6da59482a07c833c987d4d17ecfd26";
    private const string NewRevision = "f00d6bee503125180621a6666779499f9a30881d";

    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "UEModManager.Tests", "RefwE2E", Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task InstallThenUpdate_DeploysLoader_KeepsOldVersionForRollback()
    {
        var gameRoot = Path.Combine(_root, "steamapps", "common", "RESIDENT EVIL requiem BIOHAZARD requiem");
        Directory.CreateDirectory(gameRoot);
        File.WriteAllText(Path.Combine(gameRoot, "re9.exe"), "EXE");
        File.WriteAllText(Path.Combine(gameRoot, "re_chunk_000.pak"), "ORIGINAL");

        var host = await OpenAsync(gameRoot);
        Assert.True(host.Loader.IsRelevant);
        Assert.Equal(REFrameworkInstallState.NotInstalled, host.Loader.Detect()!.State);

        // ① 首次安装
        var v1 = CreateLoaderArchive("REFramework nightly 01437", "DLL-v1", OldRevision);
        var installed = await StaApplication.RunAsync(() => host.Main.InstallLoaderPackageAsync(v1, null));
        Assert.True(installed.Success, installed.Error);

        Assert.Equal("DLL-v1", await File.ReadAllTextAsync(Path.Combine(gameRoot, "dinput8.dll")));
        var detection = host.Loader.Detect()!;
        Assert.Equal(REFrameworkInstallState.Installed, detection.State);
        Assert.Equal(OldRevision, detection.Revision);
        var first = host.Loader.FindManagedPackage();
        Assert.NotNull(first);
        Assert.NotEqual(PackageKind.Mod, first!.Kind);

        // ② 更新：停用旧包、启用新包，旧包留在仓库里可回退
        var v2 = CreateLoaderArchive("REFramework nightly 01438", "DLL-v2", NewRevision);
        var updated = await StaApplication.RunAsync(() => host.Main.InstallLoaderPackageAsync(v2, first.PackageKey));
        Assert.True(updated.Success, updated.Error);

        Assert.Equal("DLL-v2", await File.ReadAllTextAsync(Path.Combine(gameRoot, "dinput8.dll")));
        Assert.Equal(NewRevision, host.Loader.Detect()!.Revision);
        Assert.NotNull(host.Repository.GetByKey(first.PackageKey));
        var entries = host.Profiles.CurrentProfile!.Packages;
        Assert.False(entries.Single(e => e.PackageKey == first.PackageKey).IsEnabled);
        Assert.True(entries.Single(e => e.PackageKey == host.Loader.FindManagedPackage()!.PackageKey).IsEnabled);

        // ③ 打开 LooseFileLoader：写 REFramework 自己的配置，第二次不重复写
        Assert.True(host.Loader.EnableLooseFileLoader());
        Assert.Contains("LooseFileLoader_Enabled=true",
            await File.ReadAllTextAsync(Path.Combine(gameRoot, REFrameworkLoader.ConfigFileName)));
        Assert.False(host.Loader.EnableLooseFileLoader());

        // 原版文件不动
        Assert.Equal("ORIGINAL", await File.ReadAllTextAsync(Path.Combine(gameRoot, "re_chunk_000.pak")));
    }

    private string CreateLoaderArchive(string name, string dllContent, string revision)
    {
        var staging = Path.Combine(_root, "staging", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        File.WriteAllText(Path.Combine(staging, "dinput8.dll"), dllContent);
        File.WriteAllText(Path.Combine(staging, "reframework_revision.txt"), revision);

        var zip = Path.Combine(_root, name + ".zip");
        ZipFile.CreateFromDirectory(staging, zip);
        return zip;
    }

    private sealed record Host(
        MainViewModel Main, REFrameworkService Loader, PackageRepository Repository, ProfileService Profiles);

    private async Task<Host> OpenAsync(string gameRoot)
    {
        var root = _root;
        var data = Path.Combine(root, "Data");
        var store = new ObjectStore(NullLogger<ObjectStore>.Instance, Path.Combine(root, "Repository"));
        var repository = new PackageRepository(NullLogger<PackageRepository>.Instance, store, data);
        var profiles = new ProfileService(NullLogger<ProfileService>.Instance, data);
        var game = new GameConfigService(NullLogger<GameConfigService>.Instance, Path.Combine(root, "config.json"));
        game.Config.GameName = GameName;
        game.Config.GamePath = gameRoot;
        game.Config.ModPath = Path.Combine(gameRoot, "pak_mods");

        await repository.SetCurrentGameAsync(GameName);
        await profiles.SetCurrentGameAsync(GameName);

        var overwrites = new OverwriteStore(NullLogger<OverwriteStore>.Instance, repository, null!,
            data, Path.Combine(root, "Overwrites"));
        await overwrites.SetCurrentGameAsync(GameName);

        var indexes = new AssetIndexService(NullLogger<AssetIndexService>.Instance, store, data);
        var imports = new PackageImportService(NullLogger<PackageImportService>.Instance,
            repository, store, game,
            new RepositoryReclaimService(NullLogger<RepositoryReclaimService>.Instance, store, data),
            indexes);
        var conflicts = new ConflictModuleService(NullLogger<ConflictModuleService>.Instance,
            repository, profiles, game, indexes);
        await conflicts.SetCurrentGameAsync(GameName);

        var views = new ResolvedViewBuilder(NullLogger<ResolvedViewBuilder>.Instance, repository, profiles,
            new ConfigMergeEngine(NullLogger<ConfigMergeEngine>.Instance), overwrites, game);
        var state = new DeploymentStateStore(NullLogger<DeploymentStateStore>.Instance,
            Path.Combine(root, "DeploymentState"));
        var planner = new DeploymentPlanner(NullLogger<DeploymentPlanner>.Instance,
            repository, store, profiles, game, views, state);
        var deployment = new DeploymentService(NullLogger<DeploymentService>.Instance,
            [new CopyBackend(NullLogger<CopyBackend>.Instance)], overwrites, state,
            Path.Combine(root, "Backups"));
        var orchestrator = new LaunchOrchestrator(NullLogger<LaunchOrchestrator>.Instance,
            game, profiles, views, planner, deployment, conflicts,
            Path.Combine(root, "LaunchSessions"));

        var categoryService = new NewCategoryService(NullLogger<NewCategoryService>.Instance, data);
        await categoryService.SetCurrentGameAsync(GameName);

        var main = new MainViewModel(game, categoryService, profiles, repository, imports,
            new DataMigrationService(NullLogger<DataMigrationService>.Instance, repository, store, game),
            planner, deployment, conflicts, overwrites,
            new ConfigMergeEngine(NullLogger<ConfigMergeEngine>.Instance), views, orchestrator,
            NullLogger<MainViewModel>.Instance);

        var loader = new REFrameworkService(NullLogger<REFrameworkService>.Instance, game, repository,
            new NoNetworkHttpClientFactory());
        return new Host(main, loader, repository, profiles);
    }

    /// <summary>本测试不走网络。</summary>
    private sealed class NoNetworkHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => throw new InvalidOperationException("测试不应访问网络");
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); }
        catch { /* 临时目录清理失败不影响测试结论 */ }
    }
}
