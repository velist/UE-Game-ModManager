using Microsoft.Extensions.Logging.Abstractions;
using UEModManager.Models;
using UEModManager.Services;
using UEModManager.Services.Games;
using UEModManager.Services.Gta5;
using UEModManager.Services.Launch;
using UEModManager.Services.Steam;

namespace UEModManager.Tests.Services;

/// <summary>
/// 「Steam 游戏交给 Steam 启动」不能把加载器绕过去。
///
/// 两条线合到一起之后的事故原型：上古卷轴5 装在 Steam 库里、也装了 SKSE。管理器本该运行
/// <c>skse64_loader.exe</c>，却因为"游戏在 Steam 库里"改成打开 <c>steam://rungameid/…</c> ——
/// Steam 启动的是 <c>SkyrimSE.exe</c>，SKSE 没加载，依赖它的 MOD 全部失效，界面还显示"启动成功"。
///
/// 规则（Core 的 <see cref="LaunchTargetPolicy"/>）：只有要启动的是游戏主程序时才交给 Steam；
/// 加载器、游戏规定的启动入口（GTA5）、虚拟加载一律由管理器原样直接运行。
/// 全部用假的系统接口，不会启动任何程序。
/// </summary>
public sealed class LoaderLaunchTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "UEModManager.Tests", "LoaderLaunch", Guid.NewGuid().ToString("N"));

    private static readonly LaunchWatchTimings Timings = new()
    {
        PollInterval = TimeSpan.FromSeconds(1),
        DirectSettle = TimeSpan.FromSeconds(3),
        HandOffGrace = TimeSpan.FromSeconds(4),
        SteamTimeout = TimeSpan.FromSeconds(10),
    };

    private sealed class FakeProcess : IStartedProcess
    {
        public int Id { get; init; } = 4242;
        public bool HasExited { get; set; }
    }

    /// <summary>本机有 Steam、清单里认得出这款游戏：不加限制的话一定会走 Steam。</summary>
    private sealed class FakePlatform(string installDir) : IGameLaunchPlatform
    {
        public List<string> OpenedUris = [];
        public List<(string Path, string WorkingDirectory, string? Arguments)> Started = [];
        public FakeProcess Process = new();
        public Func<int, IReadOnlyList<RunningProcessInfo>> Processes = _ => [];
        public Action<int>? OnDelay;
        public int Delays;

        public bool IsSteamClientAvailable() => true;

        public IReadOnlyList<SteamAppManifest> ReadAppManifests(string steamAppsDirectory)
            => [new SteamAppManifest(489830, installDir, installDir)];

        public void OpenUri(string uri) => OpenedUris.Add(uri);

        public IStartedProcess? StartExecutable(
            string path, string workingDirectory, string? arguments, IReadOnlyDictionary<string, string> environment)
        {
            Started.Add((path, workingDirectory, arguments));
            return Process;
        }

        public IReadOnlyList<RunningProcessInfo> SnapshotProcesses() => Processes(Delays);

        public Task DelayAsync(TimeSpan delay)
        {
            Delays++;
            OnDelay?.Invoke(Delays);
            return Task.CompletedTask;
        }
    }

    private LaunchOrchestrator Orchestrator(FakePlatform platform, string gameName, string gameRoot)
        => OrchestratorFor(platform,
            new GameConfigService(NullLogger<GameConfigService>.Instance, Path.Combine(_root, "config.json")),
            gameName, gameRoot);

    /// <summary>在 <c>steamapps\common\</c> 下造一个假游戏目录，返回游戏根。</summary>
    private string CreateSteamGame(string installDir, params string[] files)
    {
        var root = Path.Combine(_root, "Lib", "steamapps", "common", installDir);
        foreach (var file in files)
        {
            var path = Path.Combine(root, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, []);
        }
        return root;
    }

    /// <summary>只跑"验证路径 → 验证程序 → 启动游戏"三步，复制部署。</summary>
    private static LaunchContext CopyContext(string gameName, string gameRoot, string exe) => new()
    {
        GameName = gameName, GameRootPath = gameRoot, ExecutablePath = exe, WorkingDirectory = gameRoot,
        SkipDeployCheck = true, SkipConflictCheck = true,
    };

    // ─── 上古卷轴5 + SKSE ───

    [Fact]
    public async Task 老滚装了SKSE_即使在Steam库里也直接运行加载器_不交给Steam()
    {
        const string installDir = "Skyrim Special Edition";
        var gameRoot = CreateSteamGame(installDir, "SkyrimSE.exe", "skse64_loader.exe");
        var gameExe = Path.Combine(gameRoot, "SkyrimSE.exe");
        var loader = Path.Combine(gameRoot, "skse64_loader.exe");
        var platform = new FakePlatform(installDir);
        // 加载器拉起游戏后自己退出：看到游戏进程才算成功
        platform.OnDelay = delays => { if (delays == 1) platform.Process.HasExited = true; };
        platform.Processes = delays => delays >= 1 ? [new RunningProcessInfo(9000, "SkyrimSE", gameExe)] : [];
        var launcher = Orchestrator(platform, GameRegistry.SkyrimGameName, gameRoot);
        var context = CopyContext(GameRegistry.SkyrimGameName, gameRoot, gameExe);

        // 启动中心显示的启动方式：直接运行，且不给「改为通过 Steam 启动」
        var plan = launcher.ResolveLaunchPlan(context);
        Assert.Equal(GameLaunchMethod.DirectExecutable, plan.Method);
        Assert.True(plan.ExactProgramRequired);
        Assert.False(plan.CanUseSteam);
        Assert.Equal(489830u, plan.SteamAppId);

        var session = await launcher.LaunchAsync(context);

        Assert.True(session.Success, session.FailureReason);
        Assert.Empty(platform.OpenedUris);
        var started = Assert.Single(platform.Started);
        Assert.Equal(loader, started.Path, ignoreCase: true);
        Assert.Equal(gameRoot, started.WorkingDirectory, ignoreCase: true);
        Assert.Equal(GameLaunchMethod.DirectExecutable, session.LaunchMethod);
        Assert.Equal(0u, session.SteamAppId);
        // 秒退时也不会建议"改为通过 Steam 启动"
        Assert.False(session.CanUseSteam);
    }

    [Fact]
    public async Task 老滚装了SKSE_加载器秒退_不建议改走Steam()
    {
        const string installDir = "Skyrim Special Edition";
        var gameRoot = CreateSteamGame(installDir, "SkyrimSE.exe", "skse64_loader.exe");
        var platform = new FakePlatform(installDir) { Process = new FakeProcess { HasExited = true } };
        var launcher = Orchestrator(platform, GameRegistry.SkyrimGameName, gameRoot);

        var session = await launcher.LaunchAsync(
            CopyContext(GameRegistry.SkyrimGameName, gameRoot, Path.Combine(gameRoot, "SkyrimSE.exe")));

        Assert.False(session.Success);
        Assert.Equal(LaunchOutcome.ExitedImmediately, session.Outcome);
        Assert.Empty(platform.OpenedUris);
        Assert.Equal(LaunchAdvice.None,
            LaunchOutcomeText.Describe(session.Outcome, session.LaunchMethod, session.CanUseSteam).Advice);
        // Steam 可能接手把游戏重新拉起来：照样按 Steam 的时长等，不提前判秒退
        Assert.Equal(10, platform.Delays);
    }

    [Fact]
    public async Task 老滚选了先不用SKSE并改用复制方式_直接运行游戏主程序_仍不交给Steam()
    {
        const string installDir = "Skyrim Special Edition";
        var gameRoot = CreateSteamGame(installDir, "SkyrimSE.exe", "skse64_loader.exe");
        var gameExe = Path.Combine(gameRoot, "SkyrimSE.exe");
        var platform = new FakePlatform(installDir);
        var launcher = Orchestrator(platform, GameRegistry.SkyrimGameName, gameRoot);

        // 真实的上下文：老滚声明了虚拟加载，启动一律由管理器负责
        var context = launcher.BuildContext();
        Assert.True(context.RequiresExactProgram);
        context.ForceCopyDeployment = true;     // 虚拟加载被拦后，玩家选了"这次用复制方式启动"
        context.SkipPreferredLauncher = true;   // SKSE 版本不匹配，玩家选了"先不用 SKSE 玩"
        context.SkipDeployCheck = true;
        context.SkipConflictCheck = true;

        Assert.Equal(GameLaunchMethod.DirectExecutable, launcher.ResolveLaunchPlan(context).Method);
        var session = await launcher.LaunchAsync(context);

        Assert.True(session.Success, session.FailureReason);
        Assert.Empty(platform.OpenedUris);
        Assert.Equal(gameExe, Assert.Single(platform.Started).Path, ignoreCase: true);
        Assert.False(session.CanUseSteam);
    }

    // ─── 赛博朋克2077：没有加载器，但工作目录是 bin\x64 ───

    [Fact]
    public async Task 赛博朋克改用复制方式启动_直接运行主程序_工作目录是bin_x64_不交给Steam()
    {
        const string installDir = "Cyberpunk 2077";
        var gameRoot = CreateSteamGame(installDir, Path.Combine("bin", "x64", "Cyberpunk2077.exe"));
        var gameExe = Path.Combine(gameRoot, "bin", "x64", "Cyberpunk2077.exe");
        var platform = new FakePlatform(installDir);
        var launcher = Orchestrator(platform, GameRegistry.Cyberpunk2077GameName, gameRoot);

        var context = launcher.BuildContext();
        Assert.Equal(gameExe, context.ExecutablePath, ignoreCase: true);
        context.ForceCopyDeployment = true;
        context.SkipDeployCheck = true;
        context.SkipConflictCheck = true;
        Assert.False(context.UsesVirtualDeployment);

        // 启动中心显示的是直接运行（按虚拟加载算的），改用复制方式的这一次实际也必须是直接运行
        Assert.Equal(GameLaunchMethod.DirectExecutable, launcher.ResolveLaunchPlan().Method);
        Assert.Equal(GameLaunchMethod.DirectExecutable, launcher.ResolveLaunchPlan(context).Method);

        var session = await launcher.LaunchAsync(context);

        Assert.True(session.Success, session.FailureReason);
        Assert.Empty(platform.OpenedUris);
        var started = Assert.Single(platform.Started);
        Assert.Equal(gameExe, started.Path, ignoreCase: true);
        Assert.Equal(Path.GetDirectoryName(gameExe), started.WorkingDirectory, ignoreCase: true);
        Assert.False(session.CanUseSteam);
    }

    private LaunchOrchestrator OrchestratorFor(FakePlatform platform, GameConfigService game, string gameName, string gameRoot)
    {
        Directory.CreateDirectory(_root);
        game.Config.GameName = gameName;
        game.Config.GamePath = gameRoot;
        var profiles = new ProfileService(NullLogger<ProfileService>.Instance, Path.Combine(_root, "Data"));
        return new LaunchOrchestrator(NullLogger<LaunchOrchestrator>.Instance,
            game, profiles, null!, null!, null!, null!, Path.Combine(_root, "Sessions"), platform, Timings);
    }

    // ─── 虚拟加载 ───

    [Theory]
    [InlineData("上古卷轴5 特别版", "SkyrimSE.exe")]
    [InlineData("赛博朋克2077", @"bin\x64\Cyberpunk2077.exe")]
    public void 虚拟加载的游戏_启动方式恒为直接运行_不给切换到Steam的入口(string gameName, string exe)
    {
        var gameRoot = CreateSteamGame("Game", exe);
        var launcher = Orchestrator(new FakePlatform("Game"), gameName, gameRoot);

        // 不传上下文：走真实的 BuildContext（引擎声明了虚拟加载）
        var context = launcher.BuildContext();
        Assert.True(context.UsesVirtualDeployment);
        var plan = launcher.ResolveLaunchPlan(context);

        Assert.Equal(GameLaunchMethod.DirectExecutable, plan.Method);
        Assert.True(plan.ExactProgramRequired);
        Assert.False(plan.CanUseSteam);
    }

    // ─── GTA5：启动入口与 -nobattleye 是规则定死的 ───

    [Fact]
    public async Task GTA5_一律从PlayGTAV带nobattleye直接运行_不交给Steam()
    {
        const string installDir = "Grand Theft Auto V";
        var gameRoot = CreateSteamGame(installDir, "GTA5.exe", "PlayGTAV.exe");
        var platform = new FakePlatform(installDir)
        {
            Processes = _ => [new RunningProcessInfo(9000, "GTA5", Path.Combine(gameRoot, "GTA5.exe"))]
        };
        platform.Process.HasExited = true;
        var launcher = Orchestrator(platform, Gta5Game.LegacyGameName, gameRoot);

        var context = launcher.BuildContext();
        Assert.True(context.RequiresExactProgram);
        Assert.False(context.UsesVirtualDeployment);
        context.SkipDeployCheck = true;
        context.SkipConflictCheck = true;

        var plan = launcher.ResolveLaunchPlan(context);
        Assert.Equal(GameLaunchMethod.DirectExecutable, plan.Method);
        Assert.False(plan.CanUseSteam);

        var session = await launcher.LaunchAsync(context);

        Assert.True(session.Success, session.FailureReason);
        Assert.Empty(platform.OpenedUris);
        var started = Assert.Single(platform.Started);
        Assert.Equal(Path.Combine(gameRoot, "PlayGTAV.exe"), started.Path, ignoreCase: true);
        Assert.Equal(Gta5Game.NoBattlEyeArgument, started.Arguments);
    }

    // ─── 对照：普通游戏不受这条规则影响 ───

    [Fact]
    public async Task 普通Steam游戏_启动的是主程序_照旧交给Steam()
    {
        const string installDir = "b1";
        var gameRoot = CreateSteamGame(installDir, "b1.exe");
        var gameExe = Path.Combine(gameRoot, "b1.exe");
        var platform = new FakePlatform(installDir)
        {
            Processes = _ => [new RunningProcessInfo(9000, "b1-Win64-Shipping", Path.Combine(gameRoot, "b1", "Binaries", "Win64", "b1-Win64-Shipping.exe"))]
        };
        var launcher = Orchestrator(platform, "黑神话·悟空", gameRoot);

        var context = CopyContext("黑神话·悟空", gameRoot, gameExe);
        var plan = launcher.ResolveLaunchPlan(context);
        Assert.Equal(GameLaunchMethod.Steam, plan.Method);
        Assert.False(plan.ExactProgramRequired);
        Assert.True(plan.CanUseSteam);

        var session = await launcher.LaunchAsync(context);

        Assert.True(session.Success, session.FailureReason);
        Assert.Single(platform.OpenedUris);
        Assert.Empty(platform.Started);
        Assert.True(session.CanUseSteam);

        // 真实上下文同样不被"必须原样运行"波及
        Assert.False(launcher.BuildContext().RequiresExactProgram);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); }
        catch { /* 临时目录清理失败不影响测试结论 */ }
    }
}
