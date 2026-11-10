using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using UEModManager.Models;
using UEModManager.Services.Persistence;
using UEModManager.Services.Vfs;

namespace UEModManager.Services
{
    /// <summary>启动器进程的最小抽象，测试里用假的。</summary>
    public interface IVfsLauncherProcess : IDisposable
    {
        int Id { get; }
        bool HasExited { get; }
        int ExitCode { get; }
        Task WaitForExitAsync(CancellationToken cancellationToken = default);
        void Kill();
    }

    public interface IVfsLauncherRunner
    {
        IVfsLauncherProcess Start(string launcherPath, string planPath, string reportPath);
    }

    /// <summary>一次虚拟加载启动的最终结果（游戏退出之后）。</summary>
    public sealed record VfsLaunchResult(VfsLaunchReport? Report, VfsLaunchVerdict Verdict, int? LauncherExitCode);

    /// <summary>
    /// <see cref="VfsLaunchService.StartAsync"/> 的返回：<see cref="Verdict"/> 回答"游戏起来没有"，
    /// <see cref="Completion"/> 在游戏（整棵进程树）退出后完成。
    /// </summary>
    public sealed class VfsLaunchHandle
    {
        public required VfsLaunchVerdict Verdict { get; init; }
        public VfsLaunchReport? Report { get; init; }
        public required Task<VfsLaunchResult> Completion { get; init; }
    }

    /// <summary>
    /// 通过 AiVfsLauncher 以虚拟加载方式启动游戏：写清单 → 拉起启动器 → 等到报告说"游戏已启动"或出错。
    ///
    /// <para>
    /// 启动器是独立的 GPL 程序（https://github.com/velist/AiVfsLauncher），随安装包放在
    /// <c>{安装目录}\vfs\</c>。两边只通过命令行参数与 JSON 文件通信。
    /// </para>
    /// </summary>
    public class VfsLaunchService
    {
        public const string PlanFileName = "vfs-plan.json";
        public const string ReportFileName = "vfs-report.json";

        private readonly ILogger<VfsLaunchService> _logger;
        private readonly string _launcherPath;
        private readonly IVfsLauncherRunner _runner;
        private readonly TimeSpan _startTimeout;
        private readonly TimeSpan _pollInterval;

        public static string DefaultLauncherPath => Path.Combine(AppContext.BaseDirectory, "vfs", "AiVfsLauncher.exe");

        public VfsLaunchService(ILogger<VfsLaunchService> logger)
            // 映射上万个文件时启动器要先建完映射才拉起游戏，留足时间。
            : this(logger, DefaultLauncherPath, new ProcessVfsLauncherRunner(),
                TimeSpan.FromSeconds(90), TimeSpan.FromMilliseconds(200))
        {
        }

        /// <summary>测试用构造函数。DI 走上面的单参数版本。</summary>
        public VfsLaunchService(ILogger<VfsLaunchService> logger, string launcherPath, IVfsLauncherRunner runner,
            TimeSpan startTimeout, TimeSpan pollInterval)
        {
            _logger = logger;
            _launcherPath = launcherPath;
            _runner = runner;
            _startTimeout = startTimeout;
            _pollInterval = pollInterval;
        }

        public bool IsLauncherAvailable => File.Exists(_launcherPath);

        /// <param name="workDirectory">放清单与报告的目录（每个游戏/方案一个）。</param>
        public async Task<VfsLaunchHandle> StartAsync(VfsPlanDocument plan, string workDirectory,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(plan);

            if (!IsLauncherAvailable)
            {
                _logger.LogError("VFS launcher missing: {Path}", _launcherPath);
                var missing = new VfsLaunchVerdict(false, true, true,
                    "MOD 加载组件不见了：可能被杀毒软件隔离，或安装不完整。请重新安装爱酱MOD管理器。");
                return new VfsLaunchHandle
                {
                    Verdict = missing,
                    Completion = Task.FromResult(new VfsLaunchResult(null, missing, null)),
                };
            }

            Directory.CreateDirectory(workDirectory);
            var planPath = Path.Combine(workDirectory, PlanFileName);
            var reportPath = Path.Combine(workDirectory, ReportFileName);
            // 上一次的报告留着会被误读成这一次的结果。
            File.Delete(reportPath);
            await AtomicFileWriter.WriteAllTextAsync(planPath, VfsPlanSerializer.Serialize(plan));

            var process = _runner.Start(_launcherPath, planPath, reportPath);
            _logger.LogInformation("VFS launcher started: PID {Pid}, {Mappings} mappings, plan {Plan}",
                process.Id, plan.Mappings.Count, planPath);

            VfsLaunchReport? report = null;
            var deadline = DateTime.UtcNow + _startTimeout;
            while (true)
            {
                report = TryReadReport(reportPath);
                if (report != null) break;
                if (process.HasExited)
                {
                    // 退出与写报告之间没有竞态：报告先写完启动器才退出。
                    report = TryReadReport(reportPath);
                    break;
                }
                if (DateTime.UtcNow >= deadline) break;
                await Task.Delay(_pollInterval, cancellationToken);
            }

            if (report == null && !process.HasExited)
            {
                // 超时仍无报告：结束它，免得玩家重试后又冒出一个迟到的游戏进程。
                _logger.LogWarning("VFS launcher gave no report within {Timeout}, killing PID {Pid}", _startTimeout, process.Id);
                process.Kill();
                await process.WaitForExitAsync(CancellationToken.None);
                var timedOut = VfsLaunchVerdicts.Evaluate(null, null);
                process.Dispose();
                return new VfsLaunchHandle
                {
                    Verdict = timedOut,
                    Completion = Task.FromResult(new VfsLaunchResult(null, timedOut, null)),
                };
            }

            var exitCode = process.HasExited ? process.ExitCode : (int?)null;
            var verdict = VfsLaunchVerdicts.Evaluate(report, exitCode);
            Log(report, verdict, exitCode);

            return new VfsLaunchHandle
            {
                Verdict = verdict,
                Report = report,
                Completion = WaitForCompletionAsync(process, reportPath),
            };
        }

        private async Task<VfsLaunchResult> WaitForCompletionAsync(IVfsLauncherProcess process, string reportPath)
        {
            using (process)
            {
                await process.WaitForExitAsync(CancellationToken.None);
                var report = TryReadReport(reportPath);
                var verdict = VfsLaunchVerdicts.Evaluate(report, process.ExitCode);
                _logger.LogInformation("VFS session ended: launcher exit {Exit}, game exit {GameExit}, processes {Count}",
                    process.ExitCode, report?.RootExitCode, report?.ProcessIds.Count ?? 0);
                return new VfsLaunchResult(report, verdict, process.ExitCode);
            }
        }

        private void Log(VfsLaunchReport? report, VfsLaunchVerdict verdict, int? exitCode)
        {
            if (verdict.GameStarted)
            {
                _logger.LogInformation("VFS game started: PID {Pid}, {Mappings} mappings, usvfs {Version}",
                    report?.RootProcessId, report?.MappingsApplied, report?.UsvfsVersion);
                return;
            }
            _logger.LogWarning(
                "VFS launch failed: {Code} ({Message}), win32 {Win32}, antivirus {Av}, launcher exit {Exit}, plan errors {Errors}",
                report?.ErrorCode, report?.Message, report?.Win32Error, verdict.SuspectedAntivirus, exitCode,
                report == null ? "" : string.Join("; ", report.PlanErrors));
        }

        private static VfsLaunchReport? TryReadReport(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                return VfsPlanSerializer.ParseReport(reader.ReadToEnd());
            }
            catch (IOException)
            {
                // 启动器正在替换报告文件，下一轮再读。
                return null;
            }
            catch (UnauthorizedAccessException)
            {
                return null;
            }
        }
    }

    internal sealed class ProcessVfsLauncherRunner : IVfsLauncherRunner
    {
        public IVfsLauncherProcess Start(string launcherPath, string planPath, string reportPath)
        {
            var psi = new ProcessStartInfo
            {
                FileName = launcherPath,
                WorkingDirectory = Path.GetDirectoryName(launcherPath)!,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("run");
            psi.ArgumentList.Add("--plan");
            psi.ArgumentList.Add(planPath);
            psi.ArgumentList.Add("--report");
            psi.ArgumentList.Add(reportPath);
            var process = Process.Start(psi) ?? throw new InvalidOperationException("无法启动 MOD 加载组件");
            return new ProcessAdapter(process);
        }

        private sealed class ProcessAdapter(Process process) : IVfsLauncherProcess
        {
            public int Id => process.Id;
            public bool HasExited => process.HasExited;
            public int ExitCode => process.ExitCode;
            public Task WaitForExitAsync(CancellationToken cancellationToken = default)
                => process.WaitForExitAsync(cancellationToken);
            public void Kill() => process.Kill(entireProcessTree: false);
            public void Dispose() => process.Dispose();
        }
    }
}
