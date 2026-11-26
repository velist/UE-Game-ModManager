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
using UEModManager.Services.Reconciliation;
using UEModManager.Services.Vfs;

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
        private readonly VfsLaunchService? _vfsLaunch;
        private readonly SkyrimPluginsService? _skyrimPlugins;
        private readonly string _sessionLogDir;
        private readonly string _vfsWorkRoot;
        private readonly string _vfsCaptureRoot;
        private readonly string _vfsLogFile;
        private readonly GameProcessLauncher _processLauncher;
        private int _launching;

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
            ConflictModuleService conflictModule,
            VfsLaunchService vfsLaunch,
            SkyrimPluginsService skyrimPlugins)
            : this(logger, gameConfig, profileService, viewBuilder, deployPlanner,
                deployService, conflictModule, AppPaths.LaunchSessionsDirectory, vfsLaunch, skyrimPlugins)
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
            string sessionLogDirectory,
            VfsLaunchService? vfsLaunch = null,
            SkyrimPluginsService? skyrimPlugins = null,
            string? vfsStorageRoot = null)
            : this(logger, gameConfig, profileService, viewBuilder, deployPlanner,
                deployService, conflictModule, sessionLogDirectory,
                new WindowsGameLaunchPlatform(), LaunchWatchTimings.Default,
                vfsLaunch, skyrimPlugins, vfsStorageRoot)
        {
        }

        /// <summary>测试用：替换掉"起进程 / 看进程 / 等待"这些系统接口，不会真的启动任何程序。</summary>
        public LaunchOrchestrator(
            ILogger<LaunchOrchestrator> logger,
            GameConfigService gameConfig,
            ProfileService profileService,
            ResolvedViewBuilder viewBuilder,
            DeploymentPlanner deployPlanner,
            DeploymentService deployService,
            ConflictModuleService conflictModule,
            string sessionLogDirectory,
            IGameLaunchPlatform launchPlatform,
            LaunchWatchTimings watchTimings,
            VfsLaunchService? vfsLaunch = null,
            SkyrimPluginsService? skyrimPlugins = null,
            string? vfsStorageRoot = null)
        {
            _logger = logger;
            _gameConfig = gameConfig;
            _profileService = profileService;
            _viewBuilder = viewBuilder;
            _deployPlanner = deployPlanner;
            _deployService = deployService;
            _conflictModule = conflictModule;
            _vfsLaunch = vfsLaunch;
            _skyrimPlugins = skyrimPlugins;

            _sessionLogDir = sessionLogDirectory;
            // 清单与报告放在启动记录旁边，测试注入的目录同样隔离它们。
            _vfsWorkRoot = Path.Combine(sessionLogDirectory, "vfs");
            // 新增文件区与启动器日志默认在用户数据目录；测试传入独立目录，不碰开发者真实的 %LOCALAPPDATA%。
            _vfsCaptureRoot = vfsStorageRoot ?? AppPaths.OverwritesRoot;
            _vfsLogFile = Path.Combine(vfsStorageRoot ?? AppPaths.LogsDirectory, "vfs-launcher.log");
            _processLauncher = new GameProcessLauncher(logger, launchPlatform, watchTimings);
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
                LaunchArguments = arguments,
                // 由管理器负责启动、不能交给 Steam 的游戏：GTA5（启动入口与 -nobattleye 是规则定死的），
                // 以及声明了虚拟加载的引擎（老滚 / 2077；改用复制方式启动的那一次也一样）
                RequiresExactProgram = Gta5Game.IsGta5(_gameConfig.CurrentGameName)
                    || _gameConfig.CurrentEngineProfile.DeploymentMode == DeploymentMode.Vfs,
                DeploymentMode = _gameConfig.CurrentEngineProfile.DeploymentMode
            };
        }

        /// <summary>
        /// 当前游戏这一次会怎么启动（经 Steam 还是直接运行 exe）。只读清单、不启动任何东西，界面用它显示启动方式。
        /// </summary>
        /// <remarks>
        /// 以下情形一律直接运行、界面不给「改为通过 Steam 启动」：声明了虚拟加载的游戏（老滚 / 2077，
        /// 由 AiVfsLauncher 拉起；改用复制方式启动时同样直接运行）、要启动的是加载器而不是游戏主程序
        /// （装了 SKSE 的上古卷轴5）、启动入口由游戏规则指定（GTA5）。
        /// 这里还没有最终视图，加载器只看游戏目录里现在有没有；真正启动时
        /// <see cref="ResolveLaunchTarget"/> 还会把"这次才部署进去"的也算上。
        /// </remarks>
        public GameLaunchPlan ResolveLaunchPlan(LaunchContext? context = null)
        {
            context ??= BuildContext();
            var mustRunExactProgram = context.UsesVirtualDeployment
                || LaunchTargetPolicy.MustRunExactProgram(
                    context.ExecutablePath,
                    ResolveLaunchExecutable(context, _gameConfig.CurrentEngineProfile, view: null),
                    context.RequiresExactProgram);
            return _processLauncher.ResolvePlan(
                context, _gameConfig.IsDirectLaunchPreferred(context.GameName), mustRunExactProgram);
        }

        /// <summary>
        /// 执行完整启动流水线。
        ///
        /// 同一时刻只跑一条：上一次还在部署或还在等游戏出现时再点，直接返回一个"正在启动"的失败会话，
        /// 不重复部署、也不重复拉起游戏（该会话不进历史、不落盘）。
        /// </summary>
        public async Task<LaunchSession> LaunchAsync(LaunchContext? context = null)
        {
            context ??= BuildContext();

            if (System.Threading.Interlocked.CompareExchange(ref _launching, 1, 0) != 0)
            {
                _logger.LogInformation("Launch request ignored: a launch is already in progress");
                return new LaunchSession
                {
                    GameName = context.GameName,
                    ProfileName = context.ProfileName,
                    ExecutablePath = context.ExecutablePath,
                    Success = false,
                    FailureReason = LaunchInProgressMessage
                };
            }

            try
            {
                return await RunPipelineAsync(context);
            }
            finally
            {
                System.Threading.Interlocked.Exchange(ref _launching, 0);
            }
        }

        /// <summary>重复点击启动时返回的说明。</summary>
        public const string LaunchInProgressMessage = "游戏正在启动中，请稍等片刻。";

        private async Task<LaunchSession> RunPipelineAsync(LaunchContext context)
        {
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
                        // 启动这一步自己写了给玩家看的原因和下一步，不要盖掉
                        session.FailureReason ??= $"步骤「{step.DisplayName}」失败: {step.Message}";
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

            // 只有确实看到游戏在运行才算成功：进程起来又秒退、交给 Steam 后迟迟不见游戏，都不是成功。
            session.Success = session.Outcome == LaunchOutcome.Running
                              && !session.Steps.Any(s => s.Status == LaunchStepStatus.Failed);
            if (!session.Success && string.IsNullOrEmpty(session.FailureReason))
                session.FailureReason = "游戏没有启动起来";

            // 记录会话
            LastSession = session;
            SessionHistory.Insert(0, session);
            if (SessionHistory.Count > 20) SessionHistory.RemoveAt(20);

            await SaveSessionAsync(session);

            _logger.LogInformation("Launch session {Id}: {Result}",
                session.Id,
                session.Success ? "SUCCESS"
                    : session.Outcome == LaunchOutcome.NotConfirmed ? $"UNCONFIRMED - {session.FailureReason}"
                    : $"FAILED - {session.FailureReason}");

            return session;
        }

        // ─── 流水线构建 ───

        private List<LaunchStep> BuildPipeline(LaunchContext context)
            => LaunchPipelineBuilder.BuildPipeline(context);

        // ─── 步骤执行 ───

        private sealed class LaunchPreparation
        {
            /// <summary>要真实复制部署的视图。虚拟加载时只含必须真实存在的文件。</summary>
            public ResolvedView? View { get; set; }

            /// <summary>虚拟加载的映射清单；复制部署时为 null。</summary>
            public VfsPlanDocument? VfsPlan { get; set; }

            /// <summary>上古卷轴5 的插件顺序（要写进 plugins.txt）；其他游戏为 null。</summary>
            public IReadOnlyList<string>? SkyrimPluginOrder { get; set; }

            /// <summary>实际启动的程序（如装了 SKSE 时的 skse64_loader.exe）与工作目录。</summary>
            public string? LaunchExecutable { get; set; }
            public string? LaunchWorkingDirectory { get; set; }
        }

        private async Task<bool> ExecuteStepAsync(LaunchStep step, LaunchContext context, LaunchSession session, LaunchPreparation preparation)
        {
            return step.Type switch
            {
                LaunchStepType.ValidateGamePath => ValidateGamePath(step, context),
                LaunchStepType.ValidateExecutable => ValidateExecutable(step, context),
                LaunchStepType.BuildResolvedView => await BuildView(step, context, session, preparation),
                LaunchStepType.Deploy => await DeployIfNeeded(step, session, preparation),
                LaunchStepType.ConflictCheck => await CheckConflicts(step, context),
                // 虚拟加载由 AiVfsLauncher 拉起游戏（钩子要在游戏进程里），不经 Steam，也不走下面的启动方式决策
                LaunchStepType.LaunchProcess => context.UsesVirtualDeployment
                    ? await LaunchVirtualAsync(step, session, preparation)
                    : await LaunchProcessAsync(step, context, session, preparation),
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
            session.UsedVirtualDeployment = context.UsesVirtualDeployment;

            var engine = _gameConfig.CurrentEngineProfile;
            if (engine.ManagesSkyrimPlugins && _skyrimPlugins != null)
            {
                // 插件缺前置是老滚启动即闪退的头号原因，在启动前拦下并说清是哪一个。
                var loadOrder = _skyrimPlugins.Resolve(view);
                var blocking = SkyrimPluginsService.DescribeBlockingProblems(loadOrder);
                if (blocking != null)
                {
                    step.Message = blocking;
                    session.Blocker = LaunchBlocker.SkyrimPlugins;
                    return false;
                }
                preparation.SkyrimPluginOrder = loadOrder.Order;
            }
            ResolveLaunchTarget(context, engine, view, preparation);

            if (engine.ManagesSkyrimPlugins && _skyrimPlugins != null && UsesSkseLoader(preparation))
            {
                // SKSE 只支持一个游戏版本。Steam 更新游戏后加载器会直接报错退出，依赖 SKSE 的 MOD 全部失效；
                // 在这里拦下，让玩家选"去下载新版 SKSE"或"先不用 SKSE 玩"。
                var root = Path.GetFullPath(context.GameRootPath);
                var skse = _skyrimPlugins.EvaluateSkse(context.GameRootPath, view.Entries
                    .Where(e => string.Equals(Path.GetDirectoryName(Path.GetFullPath(e.TargetAbsolutePath)), root,
                        StringComparison.OrdinalIgnoreCase))
                    .Select(e => e.TargetAbsolutePath));
                if (skse.State == Services.Plugins.SkseState.Mismatch)
                {
                    step.Message = $"游戏已更新到 {skse.GameVersion}，但装的 SKSE 只支持 {skse.SupportedText}。"
                                   + "通过 SKSE 启动会报错，依赖 SKSE 的 MOD 也不会生效。";
                    session.Blocker = LaunchBlocker.SkseVersionMismatch;
                    return false;
                }
            }

            if (context.UsesVirtualDeployment)
            {
                // 同一份最终视图拆两半：钩子前就要加载的文件照旧走复制部署（事务、回滚、崩溃恢复不变），
                // 其余交给启动器虚拟出来。上次复制进游戏目录、这次改为虚拟的文件，会被部署步骤按托管清单移除。
                var split = VfsPlanBuilder.Build(CreateVfsRequest(view, context, preparation));
                preparation.View = split.RealFileView;
                preparation.VfsPlan = split.Plan;
                _logger.LogInformation("VFS split: {Virtual} virtual, {Real} real files",
                    split.VirtualEntries.Count, split.RealFileView.Entries.Count);
            }

                var eval = LaunchStepEvaluator.EvaluateBuildView(view.TotalEntries);
            step.Message = eval.Message;
            if (eval.Status == LaunchStepStatus.Warning)
                step.Status = LaunchStepStatus.Warning;

            return eval.Passed;
        }

        /// <summary>
        /// 启动前把游戏目录对齐到当前方案。
        ///
        /// <para>
        /// <b>以磁盘为准，不是以部署清单为准。</b>计划器对清单里和方案里的每个目标都会看一眼磁盘
        /// （<c>DeploymentPlanner.CreatePlanForViewAsync</c> 里的 <c>File.Exists</c> + 哈希）：
        /// 清单说装过、磁盘上没有的文件会排成"新增"重新装进去，所以"MOD 文件夹被手动删掉 / 被游戏更新清掉"
        /// 在这一步就会被补回来，不需要另写一套修复。
        /// </para>
        ///
        /// <para>
        /// 以前这件事悄悄发生：步骤只写"已部署 N 个操作"，玩家不知道自己的 MOD 刚才并不在游戏里。
        /// 现在把"丢了又装回去"的那部分从计划里认出来（<see cref="DeploymentRestoration"/>），
        /// 记进会话，由界面告诉玩家。
        /// </para>
        /// </summary>
        private async Task<bool> DeployIfNeeded(LaunchStep step, LaunchSession session, LaunchPreparation preparation)
        {
            // 异常交由 LaunchAsync 记录并终止流水线，与失败事务保持同一语义。
            var plan = await _deployPlanner.CreatePlanForViewAsync(
                preparation.View ?? throw new InvalidOperationException("尚未构建部署视图"));
            var restored = DeploymentRestoration.FindRestoredFiles(plan);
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

            if (resultEval.Passed && restored.Count > 0)
            {
                // 事务提交时逐个文件核对过哈希，走到这里说明丢的那些确实已经回到游戏目录里了
                session.RestoredPackages.AddRange(restored.Select(r => r.DisplayName));
                _logger.LogWarning(
                    "Launch: {Packages} 个 MOD 的 {Files} 个文件在游戏目录里丢失，已重新部署: {Names}",
                    restored.Count, restored.Sum(r => r.FileCount),
                    string.Join(", ", restored.Select(r => r.PackageKey)));
            }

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

        /// <summary>
        /// 决定实际启动的程序：引擎声明了优先启动的加载器（SKSE）且它在游戏目录里、或这次会被部署进去时用它。
        /// 游戏根布局的游戏以主程序所在目录为工作目录（2077 是 bin 下的 x64），其余沿用原设置。
        /// </summary>
        private static void ResolveLaunchTarget(LaunchContext context, EngineProfile engine, ResolvedView? view,
            LaunchPreparation preparation)
        {
            var executable = ResolveLaunchExecutable(context, engine, view);
            preparation.LaunchExecutable = executable;
            preparation.LaunchWorkingDirectory = engine.GameRootExecutable != null
                ? Path.GetDirectoryName(executable) ?? context.WorkingDirectory
                : context.WorkingDirectory;
        }

        /// <summary>
        /// 这次实际要运行的程序：引擎声明的加载器（<see cref="EngineProfile.PreferredLaunchExecutables"/>）
        /// 在游戏目录里、或在这次要部署的视图里时用它，否则就是游戏主程序。
        /// <paramref name="view"/> 为 null 时只看磁盘（界面显示启动方式时还没有视图）。
        /// </summary>
        private static string ResolveLaunchExecutable(LaunchContext context, EngineProfile engine, ResolvedView? view)
        {
            foreach (var relative in context.SkipPreferredLauncher ? [] : engine.PreferredLaunchExecutables)
            {
                if (string.IsNullOrEmpty(context.GameRootPath)) break;
                var candidate = Path.GetFullPath(Path.Combine(context.GameRootPath, relative));
                if (File.Exists(candidate) || (view != null && view.Entries.Any(e =>
                        string.Equals(Path.GetFullPath(e.TargetAbsolutePath), candidate, StringComparison.OrdinalIgnoreCase))))
                {
                    return candidate;
                }
            }
            return context.ExecutablePath;
        }

        private static bool UsesSkseLoader(LaunchPreparation preparation)
            => string.Equals(Path.GetFileName(preparation.LaunchExecutable), Services.Plugins.SkseCompatibility.LoaderFileName,
                StringComparison.OrdinalIgnoreCase);

        private VfsPlanRequest CreateVfsRequest(ResolvedView view, LaunchContext context, LaunchPreparation preparation)
        {
            var engine = _gameConfig.CurrentEngineProfile;
            var instanceName = VfsPlanBuilder.MakeInstanceName(context.GameName, context.ProfileId);
            // 按游戏收集，所有方案共用一个新增文件区（与 MO2 的 Overwrite 一致）。
            var captureBase = Path.Combine(_vfsCaptureRoot,
                Security.PathSanitizer.SanitizeSegment(context.GameName), "vfs");
            var captures = engine.VfsCaptureDirectories
                .Select(rel => new VfsCaptureRoot(rel,
                    Path.Combine(captureBase, string.IsNullOrEmpty(rel) ? "_root" : rel)))
                .ToList();
            foreach (var capture in captures)
                Directory.CreateDirectory(capture.StorageDirectory);

            var extra = new List<VfsMapping>();
            if (preparation.SkyrimPluginOrder != null && _skyrimPlugins != null)
            {
                // 方案自己的 plugins.txt 副本映射到游戏读取的位置：切方案即切插件列表，玩家原文件不动。
                var profileCopy = Path.Combine(_vfsWorkRoot, instanceName, "plugins.txt");
                _skyrimPlugins.WriteProfileCopy(profileCopy, preparation.SkyrimPluginOrder);
                extra.Add(new VfsMapping(VfsMappingType.File, profileCopy, _skyrimPlugins.GamePluginsTxtPath));
            }

            return new VfsPlanRequest
            {
                View = view,
                InstanceName = instanceName,
                Launch = new VfsLaunchSpec(preparation.LaunchExecutable ?? context.ExecutablePath,
                    context.LaunchArguments, preparation.LaunchWorkingDirectory ?? context.WorkingDirectory),
                RealFilePatterns = engine.VfsRealFilePatterns,
                ExtraMappings = extra,
                CaptureRoots = captures,
                LogFile = _vfsLogFile,
            };
        }

        private async Task<bool> LaunchVirtualAsync(LaunchStep step, LaunchSession session, LaunchPreparation preparation)
        {
            if (_vfsLaunch == null)
                throw new InvalidOperationException("未注册虚拟加载服务");
            var plan = preparation.VfsPlan ?? throw new InvalidOperationException("尚未生成虚拟加载清单");

            var handle = await _vfsLaunch.StartAsync(plan, Path.Combine(_vfsWorkRoot, plan.InstanceName));
            session.CanFallbackToCopy = handle.Verdict.CanFallbackToCopy;
            session.SuspectedAntivirus = handle.Verdict.SuspectedAntivirus;
            // 虚拟加载恒为"管理器直接拉起"，不存在改走 Steam 的选项（CanUseSteam 保持 false）
            session.LaunchMethod = GameLaunchMethod.DirectExecutable;

            if (!handle.Verdict.GameStarted)
            {
                session.Outcome = LaunchOutcome.Failed;
                step.Message = handle.Verdict.PlayerMessage;
                return false;
            }

            // 启动器的结论就是"游戏进程起来了"：会话成功与否只看 Outcome
            session.Outcome = LaunchOutcome.Running;
            session.ProcessId = handle.Report?.RootProcessId;
            step.Message = session.ProcessId is { } pid ? $"PID {pid}" : "已启动";
            _logger.LogInformation("Game launched via VFS: PID {Pid}, {Path}", session.ProcessId, session.ExecutablePath);
            return true;
        }

        /// <summary>
        /// 拉起游戏并确认它真的在运行（复制部署；虚拟加载见 <see cref="LaunchVirtualAsync"/>）。
        ///
        /// 此前这里直接 Process.Start 游戏 exe，只要拿到进程对象就记成功。装在 Steam 里的游戏被直接运行时，
        /// Steam 客户端会接管（弹回 Steam、甚至重启 Steam），那个进程随即退出，游戏并没有出现 ——
        /// 而管理器仍然显示"启动成功"。现在装在 Steam 库里的游戏默认交给 Steam 启动，并且看到游戏进程才算成功。
        ///
        /// **只有要启动的是游戏主程序时才交给 Steam。** 这次要运行的是加载器（装了 SKSE 的上古卷轴5 运行
        /// <c>skse64_loader.exe</c>）或游戏规定的启动入口（GTA5 的 <c>PlayGTAV.exe -nobattleye</c>）时，
        /// 一律原样直接运行那个程序：Steam 只会启动游戏主程序，加载器就被绕过去了。判定在 Core 的
        /// <see cref="LaunchTargetPolicy"/>。
        /// </summary>
        private async Task<bool> LaunchProcessAsync(
            LaunchStep step, LaunchContext context, LaunchSession session, LaunchPreparation preparation)
        {
            if (preparation.SkyrimPluginOrder != null && _skyrimPlugins != null)
            {
                try
                {
                    _skyrimPlugins.WriteGameFile(preparation.SkyrimPluginOrder);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    step.Message = ex.Message;
                    return false;
                }
            }

            // 跳过了"构建视图"那一步（SkipDeployCheck）时还没人定过启动目标：按磁盘现状定，
            // 不能因为少跑一步就退回游戏主程序、把加载器绕过去。
            if (preparation.LaunchExecutable == null)
                ResolveLaunchTarget(context, _gameConfig.CurrentEngineProfile, view: null, preparation);

            var target = new GameLaunchTarget(
                preparation.LaunchExecutable ?? context.ExecutablePath,
                preparation.LaunchWorkingDirectory ?? context.WorkingDirectory);
            var preferDirect = _gameConfig.IsDirectLaunchPreferred(context.GameName);
            var result = await _processLauncher.LaunchAsync(context, preferDirect, message =>
            {
                step.Message = message;
                StepChanged?.Invoke(step);
            }, target);

            session.LaunchMethod = result.Plan.Method;
            session.SteamAppId = result.Plan.Method == GameLaunchMethod.Steam ? result.Plan.SteamAppId : 0;
            session.CanUseSteam = result.Plan.CanUseSteam;
            session.Outcome = result.Outcome;
            session.ProcessId = result.ProcessId;

            var text = LaunchOutcomeText.Describe(result.Outcome, result.Plan.Method, result.Plan.CanUseSteam);
            if (result.Outcome == LaunchOutcome.Running)
            {
                step.Message = result.Plan.Method == GameLaunchMethod.Steam
                    ? $"Steam AppID {result.Plan.SteamAppId}"
                    : $"PID {result.ProcessId}";
                return true;
            }

            step.Message = string.IsNullOrEmpty(result.Error) ? text.Title : result.Error;
            session.FailureReason = string.IsNullOrEmpty(result.Error)
                ? $"{text.Title}：{text.Detail}"
                : $"{text.Title}：{result.Error}";

            // "没确认"不是失败：游戏很可能稍后就出现，步骤标成警告而不是红叉。
            if (result.Outcome == LaunchOutcome.NotConfirmed)
            {
                step.Status = LaunchStepStatus.Warning;
                return true;
            }
            return false;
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
