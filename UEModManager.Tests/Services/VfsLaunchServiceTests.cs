using Microsoft.Extensions.Logging.Abstractions;
using UEModManager.Models;
using UEModManager.Services;
using UEModManager.Services.Vfs;

namespace UEModManager.Tests.Services;

public sealed class VfsLaunchServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "UEModManager.Tests", "Vfs", Guid.NewGuid().ToString("N"));

    private string LauncherPath => Path.Combine(_root, "vfs", "AiVfsLauncher.exe");
    private string WorkDir => Path.Combine(_root, "work");

    public VfsLaunchServiceTests()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(LauncherPath)!);
        File.WriteAllBytes(LauncherPath, []);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private static VfsPlanDocument Plan() => new()
    {
        InstanceName = "test",
        Mappings = [new VfsMapping(VfsMappingType.File, @"D:\r\a.esp", @"C:\g\Data\a.esp")],
        Launch = new VfsLaunchSpec(@"C:\g\game.exe"),
    };

    private VfsLaunchService Service(FakeRunner runner, int timeoutMs = 2000)
        => new(NullLogger<VfsLaunchService>.Instance, LauncherPath, runner,
            TimeSpan.FromMilliseconds(timeoutMs), TimeSpan.FromMilliseconds(10));

    [Fact]
    public async Task RunningReport_MeansGameStarted_CompletionWaitsForLauncherExit()
    {
        var runner = new FakeRunner(onStart: p =>
        {
            p.WriteReport("""{ "status": "running", "errorCode": "none", "rootProcessId": 77 }""");
        });
        var handle = await Service(runner).StartAsync(Plan(), WorkDir);

        Assert.True(handle.Verdict.GameStarted);
        Assert.Equal(77, handle.Report!.RootProcessId);
        Assert.False(handle.Completion.IsCompleted);

        // 计划文件按启动器格式写出，且只写一次
        var planJson = await File.ReadAllTextAsync(Path.Combine(WorkDir, VfsLaunchService.PlanFileName));
        Assert.Equal(VfsPlanSerializer.Serialize(Plan()), planJson);
        Assert.Equal(Path.Combine(WorkDir, VfsLaunchService.ReportFileName), runner.Last!.ReportPath);

        runner.Last.WriteReport("""{ "status": "ok", "errorCode": "none", "rootExitCode": 0, "processIds": [77, 78] }""");
        runner.Last.Exit(0);
        var result = await handle.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(VfsLaunchStatus.Ok, result.Report!.Status);
        Assert.Equal([77, 78], result.Report.ProcessIds);
        Assert.Equal(0, result.LauncherExitCode);
        Assert.True(runner.Last.Disposed);
    }

    [Fact]
    public async Task ErrorReport_FailsFastWithPlayerMessage()
    {
        var runner = new FakeRunner(onStart: p =>
        {
            p.WriteReport("""{ "status": "error", "errorCode": "injectionFailed", "suspectedAntivirus": true }""");
            p.Exit(11);
        });
        var handle = await Service(runner).StartAsync(Plan(), WorkDir);

        Assert.False(handle.Verdict.GameStarted);
        Assert.True(handle.Verdict.SuspectedAntivirus);
        Assert.True(handle.Verdict.CanFallbackToCopy);
        Assert.Contains("杀毒软件", handle.Verdict.PlayerMessage);
        var result = await handle.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(11, result.LauncherExitCode);
    }

    [Fact]
    public async Task LauncherExitsWithoutReport_IsReportedAsCrash()
    {
        var runner = new FakeRunner(onStart: p => p.Exit(-1073741515));
        var handle = await Service(runner).StartAsync(Plan(), WorkDir);

        Assert.False(handle.Verdict.GameStarted);
        Assert.True(handle.Verdict.CanFallbackToCopy);
        Assert.Contains("-1073741515", handle.Verdict.PlayerMessage);
    }

    [Fact]
    public async Task NoReportBeforeTimeout_KillsLauncher()
    {
        var runner = new FakeRunner(onStart: _ => { });
        var handle = await Service(runner, timeoutMs: 100).StartAsync(Plan(), WorkDir);

        Assert.False(handle.Verdict.GameStarted);
        Assert.True(runner.Last!.Killed);
        Assert.True(handle.Completion.IsCompleted);
    }

    [Fact]
    public async Task StaleReportFromPreviousRun_IsDeletedBeforeStart()
    {
        Directory.CreateDirectory(WorkDir);
        await File.WriteAllTextAsync(Path.Combine(WorkDir, VfsLaunchService.ReportFileName),
            """{ "status": "ok", "errorCode": "none" }""");
        var runner = new FakeRunner(onStart: p => p.Exit(-1));

        var handle = await Service(runner).StartAsync(Plan(), WorkDir);

        // 读到旧报告就会误判为"已启动"
        Assert.False(handle.Verdict.GameStarted);
    }

    [Fact]
    public async Task MissingLauncher_DoesNotStartAnything()
    {
        File.Delete(LauncherPath);
        var runner = new FakeRunner(onStart: _ => throw new InvalidOperationException("不应启动"));
        var service = Service(runner);

        Assert.False(service.IsLauncherAvailable);
        var handle = await service.StartAsync(Plan(), WorkDir);
        Assert.False(handle.Verdict.GameStarted);
        Assert.Contains("重新安装", handle.Verdict.PlayerMessage);
        Assert.Null(runner.Last);
    }

    private sealed class FakeRunner(Action<FakeProcess> onStart) : IVfsLauncherRunner
    {
        public FakeProcess? Last { get; private set; }

        public IVfsLauncherProcess Start(string launcherPath, string planPath, string reportPath)
        {
            Assert.True(File.Exists(planPath), "启动前清单必须已经写好");
            Last = new FakeProcess(reportPath);
            onStart(Last);
            return Last;
        }
    }

    private sealed class FakeProcess(string reportPath) : IVfsLauncherProcess
    {
        private readonly TaskCompletionSource _exited = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string ReportPath { get; } = reportPath;
        public bool Killed { get; private set; }
        public bool Disposed { get; private set; }
        public int Id => 4242;
        public bool HasExited => _exited.Task.IsCompleted;
        public int ExitCode { get; private set; }

        public void WriteReport(string json) => File.WriteAllText(ReportPath, json);

        public void Exit(int code)
        {
            ExitCode = code;
            _exited.TrySetResult();
        }

        public Task WaitForExitAsync(CancellationToken cancellationToken = default)
            => _exited.Task.WaitAsync(cancellationToken);

        public void Kill()
        {
            Killed = true;
            Exit(1);
        }

        public void Dispose() => Disposed = true;
    }
}
