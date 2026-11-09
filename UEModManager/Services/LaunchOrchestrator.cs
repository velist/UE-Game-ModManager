using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using UEModManager.Infrastructure;
using UEModManager.Models;
using UEModManager.Services.Conflict;
using UEModManager.Services.Gta5;
using UEModManager.Services.Launch;
using UEModManager.Services.Persistence;

namespace UEModManager.Services
{
    /// <summary>
    /// 启动编排器。
    /// 统一启动入口：预检 → 构建视图 → 部署 → 启动进程 → 记录会话。
    /// 从"静态管理器"升级为"运行环境管理器"。
    /// </summary>
    public class LaunchOrchestrator
    {
        private readonly ILogger<LaunchOrchestrator> _logger;
        private readonly GameConfigService _gameConfig;
        private readonly ProfileService _profileService;
        private readonly ResolvedViewBuilder _viewBuilder;
        private readonly DeploymentPlanner _deployPlanner;
        private readonly DeploymentService _deployService;
        private readonly ConflictModuleService _conflictModule;
        private readonly string _sessionLogDir;

        /// <summary>启动步骤进度变化事件。</summary>
        public event Action<LaunchStep>? StepChanged;

        /// <summary>最近一次启动会话。</summary>
        public LaunchSession? LastSession { get; private set; }

        /// <summary>历史会话列表（内存缓存，最多 20 条）。</summary>
        public List<LaunchSession> SessionHistory { get; } = [];

        public LaunchOrchestrator(
            ILogger<LaunchOrchestrator> logger,
            GameConfigService gameConfig,
            ProfileService profileService,
            ResolvedViewBuilder viewBuilder,
            DeploymentPlanner deployPlanner,
            DeploymentService deployService,
            ConflictModuleService conflictModule)
            : this(logger, gameConfig, profileService, viewBuilder, deployPlanner,
                deployService, conflictModule, AppPaths.LaunchSessionsDirectory)
        {
        }

        /// <summary>允许测试将启动记录写入独立目录；DI 使用不含 string 的构造函数。</summary>
        public LaunchOrchestrator(
            ILogger<LaunchOrchestrator> logger,
            GameConfigService gameConfig,
            ProfileService profileService,
            ResolvedViewBuilder viewBuilder,
            DeploymentPlanner deployPlanner,
            DeploymentService deployService,
            ConflictModuleService conflictModule,
            string sessionLogDirectory)
        {
            _logger = logger;
            _gameConfig = gameConfig;
            _profileService = profileService;
            _viewBuilder = viewBuilder;
            _deployPlanner = deployPlanner;
            _deployService = deployService;
            _conflictModule = conflictModule;

            _sessionLogDir = sessionLogDirectory;
            AppPaths.TryEnsureDirectory(_sessionLogDir);
        }

        /// <summary>
        /// 构建启动上下文（从当前配置和 Profile）。
        /// </summary>
        public LaunchContext BuildContext()
        {
            var profile = _profileService.CurrentProfile;
            var config = _gameConfig.Config;
            var gameRoot = config.GamePath ?? "";
            var executable = FindExecutable(config);
            var arguments = "";

            // GTA5：管理器启动的就是带 MOD 的单机，一律加 -nobattleye（只能进故事模式，MOD 不会被带进线上）。
            // 从 PlayGTAV.exe 启动：直接运行 GTA5.exe 会被交还给 Rockstar 启动器重新拉起，参数随之丢失。
            if (Gta5Game.IsGta5(_gameConfig.CurrentGameName))
                (executable, arguments) = Gta5Game.ResolveSinglePlayerLaunch(gameRoot, executable, arguments, File.Exists);

            return new LaunchContext
            {
                GameName = _gameConfig.CurrentGameName,
                ProfileId = profile?.Id ?? Guid.Empty,
                ProfileName = profile?.Name ?? "默认",
                GameRootPath = gameRoot,
                ExecutablePath = executable,
                WorkingDirectory = gameRoot,
                LaunchArguments = arguments
            };
        }

        /// <summary>
        /// 执行完整启动流水线。
        /// </summary>
        public async Task<LaunchSession> LaunchAsync(LaunchContext? context = null)
        {
            context ??= BuildContext();

            var session = new LaunchSession
            {
                GameName = context.GameName,
                ProfileName = context.ProfileName,
                ExecutablePath = context.ExecutablePath
            };

            var steps = BuildPipeline(context);
            var preparation = new LaunchPreparation();
            session.Steps.AddRange(steps);

            _logger.LogInformation("Launch pipeline started for {Game} / {Profile}, {Steps} steps",
                context.GameName, context.ProfileName, steps.Count);

            foreach (var step in steps)
            {
                step.Status = LaunchStepStatus.Running;
                step.StartedAt = DateTime.Now;
                StepChanged?.Invoke(step);

                try
                {
                    var passed = await ExecuteStepAsync(step, context, session, preparation);

                    step.CompletedAt = DateTime.Now;

                    if (!passed && step.Status != LaunchStepStatus.Warning)
                    {
                        step.Status = LaunchStepStatus.Failed;
                        StepChanged?.Invoke(step);

                        session.Success = false;
                        session.FailureReason = $"步骤「{step.DisplayName}」失败: {step.Message}";
                        _logger.LogWarning("Launch aborted at step {Step}: {Message}", step.DisplayName, step.Message);
                        break;
                    }

                    if (step.Status == LaunchStepStatus.Running)
                        step.Status = LaunchStepStatus.Passed;

                    StepChanged?.Invoke(step);
                }
                catch (Exception ex)
                {
                    step.Status = LaunchStepStatus.Failed;
                    step.Message = ex.Message;
                    step.CompletedAt = DateTime.Now;
                    StepChanged?.Invoke(step);

                    session.Success = false;
                    session.FailureReason = $"步骤「{step.DisplayName}」异常: {ex.Message}";
                    _logger.LogError(ex, "Launch step {Step} threw exception", step.DisplayName);
                    break;
                }
            }

            // 如果所有步骤都通过且有 LaunchProcess 步骤已 Passed，标记成功
            if (!session.Steps.Any(s => s.Status == LaunchStepStatus.Failed))
                session.Success = true;

            // 记录会话
            LastSession = session;
            SessionHistory.Insert(0, session);
            if (SessionHistory.Count > 20) SessionHistory.RemoveAt(20);

            await SaveSessionAsync(session);

            _logger.LogInformation("Launch session {Id}: {Result}",
                session.Id, session.Success ? "SUCCESS" : $"FAILED - {session.FailureReason}");

            return session;
        }

        // ─── 流水线构建 ───

        private List<LaunchStep> BuildPipeline(LaunchContext context)
            => LaunchPipelineBuilder.BuildPipeline(context);

        // ─── 步骤执行 ───

        private sealed class LaunchPreparation
        {
            public ResolvedView? View { get; set; }
        }

        private async Task<bool> ExecuteStepAsync(LaunchStep step, LaunchContext context, LaunchSession session, LaunchPreparation preparation)
        {
            return step.Type switch
            {
                LaunchStepType.ValidateGamePath => ValidateGamePath(step, context),
                LaunchStepType.ValidateExecutable => ValidateExecutable(step, context),
                LaunchStepType.BuildResolvedView => await BuildView(step, context, session, preparation),
                LaunchStepType.Deploy => await DeployIfNeeded(step, preparation),
                LaunchStepType.ConflictCheck => await CheckConflicts(step, context),
                LaunchStepType.LaunchProcess => LaunchProcess(step, context, session),
                _ => true
            };
        }

        private bool ValidateGamePath(LaunchStep step, LaunchContext context)
        {
            if (string.IsNullOrEmpty(context.GameRootPath) || !Directory.Exists(context.GameRootPath))
            {
                step.Message = $"游戏目录不存在: {context.GameRootPath}";
                return false;
            }
            step.Message = context.GameRootPath;
            return true;
        }

        private bool ValidateExecutable(LaunchStep step, LaunchContext context)
        {
            if (string.IsNullOrEmpty(context.ExecutablePath) || !File.Exists(context.ExecutablePath))
            {
                step.Message = $"可执行文件不存在: {context.ExecutablePath}";
                return false;
            }
            step.Message = Path.GetFileName(context.ExecutablePath);
            return true;
        }

        private async Task<bool> BuildView(LaunchStep step, LaunchContext context, LaunchSession session, LaunchPreparation preparation)
        {
            var view = await _viewBuilder.BuildAsync();
            preparation.View = view;
            context.ResolvedViewHash = view.ViewHash;
            session.ViewHash = view.ViewHash;

                var eval = LaunchStepEvaluator.EvaluateBuildView(view.TotalEntries);
            step.Message = eval.Message;
            if (eval.Status == LaunchStepStatus.Warning)
                step.Status = LaunchStepStatus.Warning;

            return eval.Passed;
        }

        private async Task<bool> DeployIfNeeded(LaunchStep step, LaunchPreparation preparation)
        {
            // 异常交由 LaunchAsync 记录并终止流水线，与失败事务保持同一语义。
            var plan = await _deployPlanner.CreatePlanForViewAsync(
                preparation.View ?? throw new InvalidOperationException("尚未构建部署视图"));
            var skipEval = LaunchStepEvaluator.EvaluateDeploymentSkip(plan.Operations.Count);

            if (skipEval.Status == LaunchStepStatus.Skipped)
            {
                if (plan.RequiresStateCommit)
                {
                    var stateTransaction = await _deployService.ExecuteAsync(plan);
                    if (stateTransaction.Status != DeploymentStatus.Committed)
                    {
                        step.Message = stateTransaction.ErrorMessage ?? "部署归属清单保存失败";
                        return false;
                    }
                }
                step.Message = skipEval.Message;
                step.Status = LaunchStepStatus.Skipped;
                return true;
            }

            step.Message = skipEval.Message;
            StepChanged?.Invoke(step);

            var tx = await _deployService.ExecuteAsync(plan);
            var resultEval = LaunchStepEvaluator.EvaluateDeploymentResult(
                tx.Status, tx.CompletedOperations, tx.ErrorMessage);

            step.Message = resultEval.Message;
            return resultEval.Passed;
        }

        private async Task<bool> CheckConflicts(LaunchStep step, LaunchContext context)
        {
            // 报的是**冲突组数**（面板上有几个框），不是资产数或路径数 ——
            // 旧模型按目标路径报出"582 个冲突"，用户数的是自己的 MOD 个数，
            // 两边永远对不上。
            var report = await _conflictModule.AnalyzeAsync();

            var eval = LaunchStepEvaluator.EvaluateConflictCheck(report.Groups.Count);
            step.Message = eval.Message;
            if (eval.Status == LaunchStepStatus.Warning)
                step.Status = LaunchStepStatus.Warning;

            return eval.Passed;
        }

        private bool LaunchProcess(LaunchStep step, LaunchContext context, LaunchSession session)
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = context.ExecutablePath,
                    WorkingDirectory = context.WorkingDirectory,
                    UseShellExecute = true
                };

                if (!string.IsNullOrEmpty(context.LaunchArguments))
                    psi.Arguments = context.LaunchArguments;

                foreach (var (key, value) in context.EnvironmentVariables)
                    psi.Environment[key] = value;

                var process = Process.Start(psi);
                if (process != null)
                {
                    session.ProcessId = process.Id;
                    step.Message = $"PID {process.Id}";
                    _logger.LogInformation("Game launched: PID {Pid}, {Path}", process.Id, context.ExecutablePath);
                    return true;
                }

                step.Message = "进程启动返回 null";
                return false;
            }
            catch (Exception ex)
            {
                step.Message = ex.Message;
                return false;
            }
        }

        // ─── 辅助 ───

        /// <summary>
        /// 解析要启动的可执行文件。
        ///
        /// 检测逻辑复用 <see cref="GameConfigService.AutoDetectExecutablePath"/>：
        /// 此处原本是 GetFiles(TopDirectoryOnly).FirstOrDefault()，没有任何排除，
        /// 结果由目录枚举顺序决定，可能直接启动 unins000.exe / launcher.exe，
        /// 且与主界面「启动游戏」用的是两套逻辑、行为不一致。
        /// </summary>
        private string FindExecutable(AppConfig config)
        {
            if (!string.IsNullOrEmpty(config.ExecutableName) && !string.IsNullOrEmpty(config.GamePath))
            {
                var fullPath = Path.Combine(config.GamePath, config.ExecutableName);
                if (File.Exists(fullPath)) return fullPath;
            }

            if (!string.IsNullOrEmpty(config.GamePath))
            {
                var detected = _gameConfig.AutoDetectExecutablePath(config.GamePath, config.GameName ?? "");
                if (!string.IsNullOrEmpty(detected)) return detected;
            }

            return config.ExecutableName ?? "";
        }

        private async Task SaveSessionAsync(LaunchSession session)
        {
            try
            {
                var path = Path.Combine(_sessionLogDir, $"{session.Id:N}.json");
                var json = JsonConvert.SerializeObject(session, Formatting.Indented);
                await AtomicFileWriter.WriteAllTextAsync(path, json);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to save launch session {Id}", session.Id);
            }
        }
    }
}
