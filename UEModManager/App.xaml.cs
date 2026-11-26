using UEModManager.Localization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.EntityFrameworkCore;
using System;
using System.IO;
using System.Linq;
using System.Windows;
using UEModManager.Services;
using UEModManager.Services.Backends;
using UEModManager.ViewModels;
using UEModManager.Views;
using UEModManager.Data;
using UEModManager.Infrastructure;

namespace UEModManager
{
    /// <summary>
    /// Interaction logic for App.xaml
    /// </summary>
    public partial class App : Application
    {
        private IHost? _host;
        
        public IServiceProvider? ServiceProvider { get; private set; }

        private static string? _logFilePath;

        public App()
        {
            // 在构造阶段尽早挂接全局异常并重定向日志到文件，保证启动期崩溃可见
            try
            {
                AttachGlobalExceptionHandlers();
                SetupFileLogging();
                Console.WriteLine("[AppCtor] 应用程序构造完成，文件日志已准备");
            }
            catch { /* 忽略构造期异常，尽量不影响启动 */ }
        }

        /// <summary>
        /// 启动阶段的致命错误提示：优先用主题化弹窗（白话说明 + 复制诊断信息），
        /// 主题资源本身坏掉时退回系统弹窗，但同样不展示异常原文，只告诉用户日志在哪。
        /// </summary>
        private static void ShowFatalError(string stage, Exception ex, Window? owner = null)
        {
            try
            {
                UEModManager.Views.CyberMessageBox.ShowError(owner, stage, ex);
                return;
            }
            catch { }

            try
            {
                // 走到这里说明资源已经坏了，翻译表也可能读不出来：翻译失败就用中文原文
                static string T(string source, params object[] args)
                {
                    try { return args.Length == 0 ? UiText.Get(source) : UiText.Format(source, args); }
                    catch { return args.Length == 0 ? source : string.Format(source, args); }
                }
                var error = UEModManager.Diagnostics.UserFacingErrors.Describe(ex);
                MessageBox.Show(
                    $"{T("{0}失败。", T(stage))}\n\n{T(error.Summary)}\n{T(error.Suggestion)}\n\n{T("详细日志：")}{UEModManager.Infrastructure.AppPaths.LogsDirectory}",
                    T("爱酱MOD管理器"), MessageBoxButton.OK, MessageBoxImage.Error);
            }
            catch { }
        }

        protected override async void OnStartup(StartupEventArgs e)
        {
            // 再次确保异常挂接（防御重复初始化）
            AttachGlobalExceptionHandlers();

            Console.WriteLine("[App] OnStartup 开始");

            // 给所有窗口套上 Win11 系统圆角和浅色描边。挂 Window 的类级 Loaded 处理器，
            // 一处覆盖主窗口和全部对话框——此时 hwnd 已创建。
            // 详见 Infrastructure/WindowFrame.cs 里为什么不能改 WindowChrome.CornerRadius。
            EventManager.RegisterClassHandler(
                typeof(Window),
                FrameworkElement.LoadedEvent,
                new RoutedEventHandler((s, _) => WindowFrame.Apply(s as Window)));

            // 自绘标题栏的 × / 最小化 / 最大化：类级别接一次，任何窗口都不用再各写一段 CommandBindings。
            WindowCommands.RegisterClassBindings();

            base.OnStartup(e);

            // 读取UI语言偏好并提前应用
            try
            {
                LanguageManager.Initialize();
                Console.WriteLine($"[App] 已应用UI语言偏好: {(LanguageManager.IsEnglish ? "EN" : "ZH")}");
            }
            catch { }
            
            // 设置应用程序关闭模式为手动控制，防止窗口关闭时自动退出
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Console.WriteLine("[App] 应用程序关闭模式设置为 OnExplicitShutdown");

            // 🔒 临时禁用加密保护（v1.7.38调试）
            // try
            // {
            //     UEModManager.Security.SecretFileProtector.EnsureEncryptedFromPlain("brevo.env");
            //     UEModManager.Security.SecretFileProtector.EnsureEncryptedFromPlain("mailersend.env");
            //     Console.WriteLine("[App] 敏感配置文件加密保护已启用");
            // }
            // catch (Exception secEx)
            // {
            //     Console.WriteLine($"[App] 警告：配置文件加密失败: {secEx.Message}");
            // }

            try
            {
                Console.WriteLine("[App] 开始构建依赖注入容器");
                // 构建依赖注入容器
                _host = CreateHostBuilder().Build();
                ServiceProvider = _host.Services;

                // 启动主机
                await _host.StartAsync();


                // 显示认证窗口
                ShowAuthenticationWindow();
            }
            catch (Exception ex)
            {
                try { Console.WriteLine($"[FATAL] 应用程序启动失败: {ex}"); } catch { }
                ShowFatalError("启动程序", ex);
                Shutdown();
            }
        }

        private void AttachGlobalExceptionHandlers()
        {
            // 避免重复注册
            AppDomain.CurrentDomain.UnhandledException -= CurrentDomain_UnhandledException;
            AppDomain.CurrentDomain.UnhandledException += CurrentDomain_UnhandledException;
            DispatcherUnhandledException -= App_DispatcherUnhandledException;
            DispatcherUnhandledException += App_DispatcherUnhandledException;
            System.Threading.Tasks.TaskScheduler.UnobservedTaskException -= TaskScheduler_UnobservedTaskException;
            System.Threading.Tasks.TaskScheduler.UnobservedTaskException += TaskScheduler_UnobservedTaskException;
        }

        private void CurrentDomain_UnhandledException(object? sender, UnhandledExceptionEventArgs e)
        {
            try { Console.WriteLine($"[FATAL] AppDomain Unhandled: {((Exception)e.ExceptionObject)}"); } catch { }
        }

        /// <summary>
        /// 进程级致命异常：继续运行只会让状态更坏，一律不拦截，让 WPF 走默认崩溃并落转储。
        /// （StackOverflowException 无法被托管代码捕获，列出仅作说明。）
        /// </summary>
        private static bool IsUnrecoverable(Exception ex)
            => ex is OutOfMemoryException
                or StackOverflowException
                or System.Runtime.InteropServices.SEHException
                or AccessViolationException;

        /// <summary>同一时刻只允许一个致命错误对话框，避免异常风暴把用户淹没在弹窗里。</summary>
        private bool _isShowingFatalDialog;

        private void App_DispatcherUnhandledException(object sender, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e)
        {
            try { Console.WriteLine($"[FATAL] Dispatcher Unhandled: {e.Exception}"); } catch { }

            if (IsUnrecoverable(e.Exception))
            {
                // 不设 Handled：让进程崩溃，保留可分析的转储
                return;
            }

            // UI 线程的异常绝大多数来自 async void 事件处理器。此前这里无条件 Handled=true
            // 且只写日志，结果是"点了没反应，日志里也没有"——必须让用户看见失败。
            if (!_isShowingFatalDialog)
            {
                _isShowingFatalDialog = true;
                try
                {
                    // 与启动失败同一套：主题化弹窗（白话 + 复制诊断信息），主题资源坏了才退回系统弹窗
                    var owner = Windows.OfType<Window>().FirstOrDefault(w => w.IsActive);
                    ShowFatalError("操作", e.Exception, owner);
                }
                catch { /* 弹窗本身失败时不能再抛，否则递归 */ }
                finally { _isShowingFatalDialog = false; }
            }

            e.Handled = true;
        }

        private void TaskScheduler_UnobservedTaskException(object? sender, System.Threading.Tasks.UnobservedTaskExceptionEventArgs e)
        {
            try { Console.WriteLine($"[FATAL] UnobservedTaskException: {e.Exception}"); } catch { }
            e.SetObserved();
        }

        private void SetupFileLogging()
        {
            try
            {
                // 日志随数据一起移出安装目录：装在 Program Files 下时那里没有写权限，
                // 且卸载/覆盖安装会连同日志一起抹掉——出问题时最需要的证据反而最先消失。
                var logDir = AppPaths.LogsDirectory;
                if (!AppPaths.TryEnsureDirectory(logDir))
                {
                    // 新位置不可用时退回安装目录，有日志总比没有强。
                    logDir = AppDomain.CurrentDomain.BaseDirectory;
                }

                _logFilePath = System.IO.Path.Combine(logDir, "console.log");
                // 轮转旧日志
                if (System.IO.File.Exists(_logFilePath))
                {
                    var bak = System.IO.Path.Combine(logDir, $"console_{DateTime.Now:yyyyMMdd_HHmmss}.log");
                    System.IO.File.Move(_logFilePath, bak, true);
                }
                PruneRotatedLogs(logDir);
                var sw = new StreamWriter(System.IO.File.Open(_logFilePath, FileMode.Create, FileAccess.Write, FileShare.Read)) { AutoFlush = true };
                var structured = new UEModManager.Logging.StructuredLogWriter(sw);
                Console.SetOut(structured);
                Console.SetError(structured);
                Console.WriteLine($"[App] 文件日志重定向 -> {_logFilePath}");
            }
            catch { /* 如果失败，不阻断启动 */ }
        }

        /// <summary>
        /// 只保留最近 <see cref="MaxRotatedLogs"/> 份轮转日志。
        /// 此前每次启动都新增一份且从不清理，长期运行的机器上会攒出成百上千个文件。
        /// </summary>
        private static void PruneRotatedLogs(string logDir)
        {
            const int MaxRotatedLogs = 10;
            try
            {
                var stale = new DirectoryInfo(logDir)
                    .EnumerateFiles("console_*.log")
                    .OrderByDescending(f => f.LastWriteTimeUtc)
                    .Skip(MaxRotatedLogs);

                foreach (var file in stale)
                {
                    try { file.Delete(); } catch { /* 被占用就留到下次 */ }
                }
            }
            catch { /* 清理是尽力而为，绝不能挡住日志初始化 */ }
        }

        /// <summary>
        /// 退出清理。必须是同步的：WPF 不会 await 派生的 OnExit，
        /// async void 版本会在第一个 await 处让出，随后 _host.Dispose() 与 base.OnExit()
        /// 能否执行取决于与进程终止的竞速——SQLite 上下文可能不被确定性释放、
        /// 日志 writer 可能来不及 flush。
        /// </summary>
        protected override void OnExit(ExitEventArgs e)
        {
            try
            {
                _host?.StopAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                try { Console.WriteLine($"[App] 停止 Host 失败: {ex}"); } catch { }
            }
            finally
            {
                _host?.Dispose();
                try { Console.Out.Flush(); } catch { }
                base.OnExit(e);
            }
        }

        private IHostBuilder CreateHostBuilder()
        {
            AppPaths.TryEnsureDirectory(AppPaths.DataDirectory);

            return Host.CreateDefaultBuilder()
                .ConfigureServices((context, services) =>
                {
                    // 注册本地SQLite数据库
                    services.AddDbContext<LocalDbContext>(options =>
                    {
                        var dbPath = AppPaths.LocalDatabaseFile;
                        AppPaths.TryEnsureDirectory(Path.GetDirectoryName(dbPath)!);
                        options.UseSqlite($"Data Source={dbPath}");
                    });

                    // 注册本地认证服务
                    services.AddScoped<LocalAuthService>();

                    // 注册云端认证服务
                    services.AddScoped<CloudAuthService>();
                    services.AddSingleton(new UEModManager.Services.CloudConfig
                    {
                        ApiBaseUrl = "https://api.modmanger.com",
                        RequestTimeoutSeconds = 30
                    });

                    // 注册统一认证服务
                    services.AddScoped<UnifiedAuthService>();

                    // 注册 Worker 邮箱验证码协议
                    RegisterEmailServices(services);

                    // 注册邮箱登录流程（验证码由服务端生成和核验）
                    services.AddSingleton<CustomOtpService>();

                    // 注册新服务层（Phase 1/3 产物）
                    services.AddSingleton<GameConfigService>();
                    services.AddSingleton<SteamLibraryScanner>();
                    services.AddSingleton<NewCategoryService>();
                    services.AddSingleton<ProfileService>();

                    // v2.0 Phase 2: 包仓库服务
                    services.AddSingleton<ObjectStore>();
                    services.AddSingleton<PackageRepository>();
                    // 仓库孤儿对象的事后回收。PackageImportService 注入它，在每次压缩包导入前
                    // 回收上一次进程被强杀留下的解压临时目录。
                    services.AddSingleton<RepositoryReclaimService>();
                    services.AddSingleton<PackageImportService>();
                    services.AddSingleton<REFrameworkService>();
                    services.AddSingleton<Ue4ssService>();
                    services.AddSingleton<Gta5OnlineSafetyService>();
                    services.AddSingleton<Gta5KeyProvider>();
                    services.AddSingleton<Gta5ArchiveComposer>();
                    services.AddSingleton<DataMigrationService>();
                    services.AddSingleton<AvatarLocationMigrator>();

                    // v2.0 Phase 3: 部署服务
                    //
                    // 部署后端按接口注册，由 DI 汇集成 IEnumerable<IDeploymentBackend>
                    // 注入 DeploymentService。新增一种部署方式只需在此加一行，
                    // 不必再改 DeploymentService 的构造函数签名。
                    // 同一 DeploymentBackendType 若注册多次，后注册的覆盖先注册的，
                    // 因此自定义实现放在内置实现之后即可替换内置行为。
                    // 注意：后端仍需编译进本项目，没有插件式动态加载。
                    services.AddSingleton<IDeploymentBackend, CopyBackend>();
                    // HardLinkBackend 已于 2026-08-28 下线，不再注册：DeploymentService.GetBackend
                    // 找不到已选后端时兜底为 Copy，旧配置里的 HardLink 因此自动降级。
                    // 类与其测试保留，便于将来带上"备份隔离"防护后重新启用。
                    services.AddSingleton<DeploymentStateStore>();
                    services.AddSingleton<DeploymentPlanner>();
                    services.AddSingleton<DeploymentService>();
                    services.AddSingleton<ProfileSwitchService>();

                    // 临时数据的定时清理（部署备份、旧部署快照、解压临时目录）。
                    // 依赖按委托给：见 TempCacheJanitor 构造函数的说明。由 MainWindow 启动。
                    services.AddSingleton(sp => new TempCacheJanitor(
                        sp.GetRequiredService<ILogger<TempCacheJanitor>>(),
                        sp.GetRequiredService<DeploymentService>,
                        sp.GetRequiredService<OverwriteStore>,
                        sp.GetRequiredService<RepositoryReclaimService>,
                        sp.GetRequiredService<ObjectStore>));

                    // v2.0 Phase 4: 冲突治理
                    // ConflictAnalyzer 已随"冲突检测模块重做"删除：
                    // 它按目标路径裁决胜者/败者，而新模型按资产比对、一个组给一个决策。
                    services.AddSingleton<Services.Conflict.AssetIndexService>();
                    services.AddSingleton<Services.Conflict.ConflictModuleService>();

                    // v2.0 Phase 5: 生成物管理
                    services.AddSingleton<OverwriteStore>();

                    // v2.0 Phase 7: 配置合并
                    services.AddSingleton<Services.Config.ConfigMergeEngine>();

                    // v2.0 Phase 8: 最终视图
                    services.AddSingleton<ResolvedViewBuilder>();

                    // v2.0 Phase 9: 启动编排
                    services.AddSingleton<VfsLaunchService>();
                    services.AddSingleton<SkyrimPluginsService>();
                    services.AddSingleton<GameSupportService>();
                    services.AddSingleton<LaunchOrchestrator>();

                    // Phase 11: 诊断包导出
                    services.AddSingleton<DiagnosticExportService>();

                    // Phase 11: 崩溃恢复
                    services.AddSingleton<CrashRecoveryService>();

                    // Phase 11: 健康检查
                    services.AddSingleton<ReEnginePlacementRepairService>();
                    services.AddSingleton<HealthCheckService>();

                    // 「刷新」：把记着的东西和磁盘对一遍（仓库源文件、游戏目录里装好的文件）
                    services.AddSingleton<DiskReconcileService>();

                    // Phase 12: Profile lock 导出/导入
                    services.AddSingleton<ProfileLockService>();

                    // 数据目录搬迁（安装目录 → %LOCALAPPDATA%）
                    services.AddSingleton<DataLocationMigrator>();

                    // 首次运行时引导用户挑一个包仓库位置（默认在系统盘，而仓库可能几十 GB）
                    services.AddSingleton<RepositorySetupService>();

                    // 主窗口顶部的推广条（每天最多一次，到期自动下线）。不联网、不统计，
                    // 时钟与活动来源都用默认值；写成工厂是为了不让容器去猜那几个可选的委托参数。
                    services.AddSingleton(_ => new PromoBarService());

                    // 更新检查 + 匿名用量统计（注册数 / 在线数）。
                    //
                    // 取当前登录邮箱做成委托而不是直接注入 LocalAuthService：本服务是单例、
                    // 认证服务是 scoped，更重要的是 TelemetryService 不该知道邮箱从哪来，
                    // 它只需要一个字符串去算哈希。这条链路也是**注册数的主要来源**——
                    // 绝大多数老用户靠"记住我"自动登录、根本不经过登录窗口，
                    // 只在 LoginWindow 里上报的话他们一个都不会被计入。
                    services.AddSingleton<TelemetryService>(sp => new TelemetryService(
                        sp.GetService<ILogger<TelemetryService>>(),
                        () =>
                        {
                            try { return sp.GetService<LocalAuthService>()?.CurrentUser?.Email; }
                            catch { return null; }
                        }));

                    // 换一个位置存 MOD：先搬数据、搬成了才改存放位置。
                    // 全项目唯一允许改仓库位置的地方（守卫测试钉住）。
                    //
                    // ObjectStore 用工厂而不是直接注入：启动期的断电恢复要解析本服务，
                    // 而解析时若把 ObjectStore 一并构造出来，它就会把"恢复之前"的存放位置
                    // 记进字段——恢复紧接着把位置改到新位置，用户这一整次会话却仍看着旧的空仓库。
                    services.AddSingleton<RepositoryRelocationService>(sp =>
                        new RepositoryRelocationService(
                            sp.GetRequiredService<ILogger<RepositoryRelocationService>>(),
                            sp.GetRequiredService<ObjectStore>));

                    services.AddTransient<ViewModels.MainViewModel>();
                    // 注册窗口
                    services.AddTransient<MainWindow>();
                    services.AddTransient<LoginWindow>();
                    services.AddTransient<Views.ProfileManagerWindow>();

                    // v2.0 Phase 2-4 UI 窗口
                    services.AddTransient<Views.ImportDialog>();
                    services.AddTransient<Views.ImportConfirmDialog>();
                    services.AddTransient<Views.LaunchCenterWindow>();
                    services.AddTransient<Views.ManagementCenterWindow>();

                    // 添加 HTTP 客户端（如果需要）
                    services.AddHttpClient();
                })
                .ConfigureLogging(logging =>
                {
                    logging.ClearProviders();
                    logging.AddConsole();
                    logging.SetMinimumLevel(LogLevel.Information);
                });
        }

        private async void ShowAuthenticationWindow()
        {
            try
            {
                Console.WriteLine("[Auth] ShowAuthenticationWindow START");
                // 添加安全检查防止访问已释放的ServiceProvider
                if (ServiceProvider == null)
                {
                    MessageBox.Show(UiText.Get("服务未正确初始化"), UiText.Get("错误"), MessageBoxButton.OK, MessageBoxImage.Error);
                    Shutdown();
                    return;
                }

                // 数据目录搬迁：必须在任何服务读写数据之前完成。
                // 迁移器自身不抛异常——失败时沿用旧位置继续，绝不阻断启动。
                //
                // 结果留在 DataLocationMigrator.LastOutcome 上供 UI 取用：迁移失败时数据
                // 分处新旧两地、每次启动都在重试，而用户界面上一点痕迹都没有，只能靠翻日志
                // 才发现——这正是 355589a 那轮修掉的"UI 静默失败通道"。
                //
                // MainWindow 初始化后读取 LastOutcome，并在状态栏展示需要用户关注的迁移结果。
                // 判据必须是 ShouldNotifyUser，不能是 Completed —— 搬移开关关着时每台老用户
                // 机器都有推迟项、Completed 恒为 false，照它提示等于给全体用户天天报一次警。
                Console.WriteLine("[Startup] DataLocationMigrator");
                try
                {
                    var migrator = ServiceProvider.GetRequiredService<DataLocationMigrator>();
                    var outcome = await migrator.RunAsync();
                    Console.WriteLine($"[Startup] 数据目录迁移: {outcome.Status}｜{outcome.Summary}");
                    if (outcome.ShouldNotifyUser)
                    {
                        Console.WriteLine($"[Startup] 数据目录迁移需提示用户: {outcome.UserMessage}");
                    }
                }
                catch (Exception migEx)
                {
                    // 只有解析服务本身失败才会走到这里（RunAsync 自己不抛）。
                    // 此时 LastOutcome 仍是 null，UI 侧按"没有可提示的状态"处理即可。
                    Console.WriteLine($"[Startup] 数据目录迁移异常（沿用旧位置继续）: {migEx}");
                }

                // 上次被中断（断电/强杀/崩溃）的仓库搬移，在这里自愈。
                // 位置的两头与下面那个首次运行引导完全相同，理由也相同：
                //   上界 —— 搬迁器的原地登记会写存放位置；
                //   下界 —— ObjectStore 构造时读一次存放位置就记进字段，晚一步的话
                //           恢复推过去的新位置这次会话根本不生效，用户看到的是一个空仓库。
                // 排在引导之前是必须的：引导判定"老用户"最主要的两条判据是
                // "配置里有没有仓库位置"和"当前仓库里有没有包"，而一次被中断的搬移
                // 恰好会让这两条都读成 false —— 于是一个 MOD 正躺在半搬完状态的老用户
                // 会被弹窗问"MOD 放哪个盘"。
                RecoverInterruptedRepositoryRelocation();

                // 首次运行的仓库位置引导。位置必须夹在这两件事之间，两头都是硬约束：
                //
                // 上界（搬迁器之后）：搬迁器的"原地登记"会把老用户的旧仓库位置写进配置，
                //   而"配置里已有仓库位置"正是 RepositorySetupPrompt 判定老用户最主要的一条判据。
                //   抢在它前面判，装满 MOD 的老用户会被读成"未配置"，于是被弹窗问一次
                //   ——他很可能会认真挑一个大盘，而引导只改指针不搬数据，他的 MOD 当场"消失"。
                //
                // 下界（ObjectStore 首次解析之前）：ObjectStore 是 DI 单例，在构造时读一次
                //   AppPaths.RepositoryRoot 并记进字段，之后本次会话不再回头看配置。
                //   引导只写偏好、刻意不去碰 ObjectStore —— 解析它就等于把它构造出来，
                //   反而会把"第一次读配置"的时机提前到引导内部。所以这里必须早于任何会拖出
                //   ObjectStore 的解析（下面第一处是 LocalDbContext，真正拖出它的是 MainWindow）。
                //
                // 两条约束都有源码守卫测试钉住（StartupSequenceGuardTests）。
                ShowRepositorySetupIfNeeded();

                // 初始化本地数据库
                Console.WriteLine("[Auth] Resolve LocalDbContext");
                var localDbContext = ServiceProvider.GetRequiredService<LocalDbContext>();
                Console.WriteLine("[Auth] EnsureDatabaseCreatedAsync");
                var databaseReady = await localDbContext.EnsureDatabaseCreatedAsync();
                if (!databaseReady)
                {
                    var choice = MessageBox.Show(
                        UiText.Get("本地数据库初始化失败。可以以离线只读方式继续，但账号登录、会话恢复和本地资料保存可能不可用。\n\n是否继续？"),
                        UiText.Get("数据库初始化失败"),
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Warning);
                    if (choice == MessageBoxResult.Yes)
                    {
                        Console.WriteLine("[Auth] Database init failed, continue in offline read-only mode");
                        ShowMainWindow();
                    }
                    else
                    {
                        Console.WriteLine("[Auth] Database init failed, user chose exit");
                        Shutdown();
                    }
                    return;
                }

                // 初始化默认管理员账户
                // 头像迁移：把 Users.Avatar 里指向安装目录的旧路径搬到漫游数据目录。
                // 必须在建库之后（要读 Users 表），且早于任何显示头像的 UI。
                // 失败不阻断启动，语义与 DataLocationMigrator 一致。
                try
                {
                    Console.WriteLine("[Auth] AvatarLocationMigrator");
                    var avatarMigrator = ServiceProvider.GetRequiredService<AvatarLocationMigrator>();
                    await avatarMigrator.RunAsync(localDbContext);
                }
                catch (Exception avEx)
                {
                    Console.WriteLine($"[Auth] AvatarLocationMigrator failed: {avEx}");
                }
                Console.WriteLine("[Auth] Resolve LocalAuthService");
                var localAuthService = ServiceProvider.GetRequiredService<LocalAuthService>();
                Console.WriteLine("[Auth] EnsureDefaultAdminAsync");
                await localAuthService.EnsureDefaultAdminAsync();

                // 初始化统一认证服务
                Console.WriteLine("[Auth] Resolve UnifiedAuthService");
                var unifiedAuthService = ServiceProvider.GetRequiredService<UnifiedAuthService>();
                Console.WriteLine("[Auth] UnifiedAuthService.InitializeAsync");
                await unifiedAuthService.InitializeAsync();
                try { Console.WriteLine("[Auth] SetAuthMode -> OfflineOnly"); await unifiedAuthService.SetAuthModeAsync(UEModManager.Services.UnifiedAuthService.AuthMode.OfflineOnly); } catch (Exception smEx) { Console.WriteLine($"[Auth] SetAuthMode failed: {smEx}"); }

                // 尝试恢复会话（自动登录）
                Console.WriteLine("[Auth] Try RestoreSession");
                var restoreResult = await unifiedAuthService.RestoreSessionAsync();
                if (restoreResult.IsSuccess)
                {
                    Console.WriteLine("[Auth] RestoreSession -> Success, show MainWindow");
                    ShowMainWindow();
                    return;
                }

                // 没有可恢复的会话：直接进主窗口，不再先弹登录窗口。
                // 核心 MOD 管理不需要登录，而登录窗口唯一的出口是右上角一个小 ×，
                // 很多玩家会以为"必须登录才能用"。账号入口在主窗口侧栏（"点击登录账号"）。
                Console.WriteLine("[Auth] No session -> ShowMainWindow (login from sidebar)");
                ShowMainWindow();
            }
            catch (ObjectDisposedException)
            {
                // ServiceProvider已被释放，直接退出
                Console.WriteLine("[Auth] ObjectDisposedException on ShowAuthenticationWindow");
                Shutdown();
            }
            catch (Exception ex)
            {
                try { Console.WriteLine($"[FATAL][Auth] ShowAuthenticationWindow failed: {ex}"); } catch { }
                ShowFatalError("打开登录窗口", ex);
                Shutdown();
            }
        }

        /// <summary>
        /// 收拾上次被中断的仓库搬移。
        ///
        /// <para>
        /// 判定与执行都在 <see cref="RepositoryRelocationService.RecoverInterrupted"/> 里，
        /// 它自己已经兜住全部异常；这里再包一层只为防住"解析服务本身失败"。
        /// 恢复失败绝不能阻断启动——什么都不做是安全的（两边的数据此刻至少有一份是完整的），
        /// 下次启动还会再判一次。
        /// </para>
        ///
        /// <para>
        /// 与引导一样<b>刻意不解析 ObjectStore</b>：解析它就等于把它构造出来，
        /// 正好把"第一次读存放位置"的时机提前到恢复内部，反手制造出这段代码要防的问题。
        /// </para>
        /// </summary>
        private void RecoverInterruptedRepositoryRelocation()
        {
            try
            {
                var service = ServiceProvider!.GetRequiredService<RepositoryRelocationService>();
                var plan = service.RecoverInterrupted();
                Console.WriteLine($"[Startup] 仓库搬移恢复: {plan}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Startup] 仓库搬移恢复失败（沿用当前位置继续）: {ex}");
            }
        }

        /// <summary>
        /// 首次运行时问一句"MOD 存哪个盘"。判定与对话框都不允许影响启动：
        /// 判定本身不抛（<see cref="RepositorySetupService.Decide"/> 内部兜住），
        /// 这里再包一层是为了防住"弹窗构造/显示失败"这类 UI 侧异常——
        /// 一个可选的引导把用户挡在主界面之外是完全不成比例的代价。
        /// </summary>
        private void ShowRepositorySetupIfNeeded()
        {
            try
            {
                var setup = ServiceProvider!.GetRequiredService<RepositorySetupService>();
                var decision = setup.Decide();
                Console.WriteLine($"[Startup] 仓库位置引导: {decision}");
                if (!decision.ShouldPrompt)
                {
                    // 不弹引导时也别让仓库默认待在系统盘（空的默认位置才会被移走）
                    setup.EnsureDefaultOffSystemDrive();
                    return;
                }

                var logger = ServiceProvider.GetService<ILogger<Views.RepositorySetupWindow>>();
                new Views.RepositorySetupWindow(setup, logger).ShowDialog();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Startup] 仓库位置引导失败（沿用默认位置继续）: {ex}");
            }
        }

        private void ShowMainWindow()
        {
            try
            {
                Console.WriteLine("[App] ShowMainWindow 开始");

                // 添加安全检查防止访问已释放的ServiceProvider
                if (ServiceProvider == null)
                {
                    Console.WriteLine("[App] ServiceProvider 为空，退出应用程序");
                    MessageBox.Show(UiText.Get("服务未正确初始化"), UiText.Get("错误"), MessageBoxButton.OK, MessageBoxImage.Error);
                    Shutdown();
                    return;
                }

                Console.WriteLine("[App] 开始创建主窗口");
                var mainWindow = ServiceProvider.GetRequiredService<MainWindow>();
                Console.WriteLine("[App] 主窗口创建完成");

                // 设置为应用程序主窗口
                MainWindow = mainWindow;
                Console.WriteLine("[App] 主窗口设置完成");

                // 显示主窗口
                mainWindow.Show();
                Console.WriteLine("[App] 主窗口显示完成");

                // 设置应用程序关闭模式为主窗口关闭时退出
                ShutdownMode = ShutdownMode.OnMainWindowClose;
                Console.WriteLine("[App] 应用程序关闭模式已更改为 OnMainWindowClose");
            }
            catch (ObjectDisposedException)
            {
                Console.WriteLine("[App] ServiceProvider 已被释放，退出应用程序");
                // ServiceProvider已被释放，直接退出
                Shutdown();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[App] 主窗口启动失败: {ex.Message}");
                Console.WriteLine($"[App] 异常详情: {ex}");
                ShowFatalError("打开主窗口", ex);
                Shutdown();
            }
        }

        /// <summary>
        /// 邮箱登录只使用 Worker 的固定验证码协议；客户端不再读取发信密钥或选择邮件正文。
        /// </summary>
        private static void RegisterEmailServices(IServiceCollection services)
        {
            services.AddSingleton<WorkerEmailService>(provider => new WorkerEmailService(
                provider.GetRequiredService<ILogger<WorkerEmailService>>(), "https://api.modmanger.com"));
        }
    }
}
