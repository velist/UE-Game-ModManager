using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using UEModManager.Health;
using UEModManager.Models;
using UEModManager.Services.Import;

namespace UEModManager.Services
{
    /// <summary>
    /// 健康检查服务（IO 适配器）。
    ///
    /// 收集运行环境关键状态：
    /// - 当前游戏路径是否存在
    /// - 包仓库目录是否可访问
    /// - 当前 Profile 是否设置
    /// - 备份目录是否可写
    /// - SQLite 数据库文件是否存在
    ///
    /// 纯渲染逻辑下沉到 Core 的 <see cref="HealthReport"/> / <see cref="HealthReportFormatter"/>。
    /// </summary>
    public class HealthCheckService
    {
        private readonly ILogger<HealthCheckService> _logger;
        private readonly GameConfigService _gameConfig;
        private readonly ProfileService _profileService;
        private readonly PackageRepository _packageRepo;
        private readonly ReEnginePlacementRepairService? _placementRepair;

        public HealthCheckService(
            ILogger<HealthCheckService> logger,
            GameConfigService gameConfig,
            ProfileService profileService,
            PackageRepository packageRepo,
            ReEnginePlacementRepairService? placementRepair = null)
        {
            _placementRepair = placementRepair;
            _logger = logger;
            _gameConfig = gameConfig;
            _profileService = profileService;
            _packageRepo = packageRepo;
        }

        /// <summary>
        /// 收集所有检查项并生成报告。
        /// </summary>
        public async Task<HealthReport> CheckAsync()
        {
            var checks = new List<HealthCheck>
            {
                CheckCurrentGamePath(),
                CheckModPath(),
                CheckBackupPath(),
                CheckObjectStoreRoot(),
                CheckCurrentProfile(),
                CheckSqliteDb(),
                CheckBackupsDirectoryWritable(),
            };

            if (_gameConfig.CurrentEngineType == EngineType.REEngine)
            {
                checks.AddRange(CheckReEngineLoader());
                if (await CheckReEnginePlacementAsync() is { } placement) checks.Add(placement);
            }

            var report = new HealthReport { Checks = checks };

            _logger.LogInformation(
                "[Health] Overall={Status} Ok={Ok} Warn={Warn} Err={Err}",
                report.OverallStatus, report.OkCount, report.WarningCount, report.ErrorCount);

            return report;
        }

        /// <summary>
        /// 旧版本装错位置的 MOD（文件落在游戏不读的目录）。给的是"点哪里一键修好"，不是让玩家自己去禁用、改路径。
        /// </summary>
        private async Task<HealthCheck?> CheckReEnginePlacementAsync()
        {
            if (_placementRepair == null) return null;
            try
            {
                var status = await _placementRepair.InspectAsync();
                if (!status.NeedsRepair) return null;
                return new("ReEngineModPlacement", HealthStatus.Warning,
                    $"有 MOD 装在了游戏不会读取的位置（{status.MisplacedPackages} 个 MOD 位置不对，"
                    + $"{status.JunkPackages} 个只有说明文件，{status.StrandedFiles} 个文件留在旧 MOD 目录）",
                    "点 MOD 列表上方提示条里的「一键修复」：自动撤掉放错的文件，并按正确位置重新装好");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                return new("ReEngineModPlacement", HealthStatus.Warning, "没能检查 MOD 的安装位置", ex.Message);
            }
        }

        // ─── 单项检查 ───

        private HealthCheck CheckCurrentGamePath()
        {
            var path = _gameConfig.CurrentGamePath;
            if (string.IsNullOrWhiteSpace(path))
                return new("CurrentGamePath", HealthStatus.Warning, "未配置游戏路径");
            if (!Directory.Exists(path))
                return new("CurrentGamePath", HealthStatus.Error, $"路径不存在: {path}");
            return new("CurrentGamePath", HealthStatus.Ok, "OK", path);
        }

        private HealthCheck CheckModPath()
        {
            var path = _gameConfig.CurrentModPath;
            if (string.IsNullOrWhiteSpace(path))
                return new("ModPath", HealthStatus.Warning, "未配置 MOD 路径");
            if (!Directory.Exists(path))
                return new("ModPath", HealthStatus.Warning, $"路径不存在（部署时会创建）: {path}");
            return new("ModPath", HealthStatus.Ok, "OK", path);
        }

        /// <summary>
        /// RE 引擎的 MOD 全靠 REFramework 加载：pak 由它从 pak_mods/ 挂进游戏，
        /// natives/ 松散文件由它的 LooseFileLoader 读取（默认关闭）。缺了它，MOD 部署得再对也不生效。
        /// </summary>
        private IEnumerable<HealthCheck> CheckReEngineLoader()
        {
            var gamePath = _gameConfig.CurrentGamePath;
            if (string.IsNullOrWhiteSpace(gamePath) || !Directory.Exists(gamePath))
                yield break;

            var loader = Path.Combine(gamePath, ReEngineModLayout.REFrameworkLoaderFileName);
            yield return File.Exists(loader)
                ? new("REFramework", HealthStatus.Ok, "OK", loader)
                : new("REFramework", HealthStatus.Warning,
                    "未安装 REFramework：pak MOD 与 natives 松散文件 MOD 都要靠它加载",
                    "从 github.com/praydog/REFramework-nightly 下载本游戏对应的压缩包，把 dinput8.dll 放到游戏根目录");

            // MOD 路径不用再查：RE 引擎的 MOD 目录固定是游戏根下的 pak_mods（EngineProfile.FixedModDirectory），
            // 配置里填什么都不采用。旧版本装错位置的文件由 CheckReEnginePlacementAsync 报告并可一键修复。

            // REFramework 的配置文件按游戏命名（re9_fw_config.txt …），LooseFileLoader 默认是关的
            string[] configs;
            try { configs = Directory.GetFiles(gamePath, "*_fw_config.txt"); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { configs = []; }
            foreach (var config in configs)
            {
                string text;
                try { text = File.ReadAllText(config); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }

                if (text.Contains("LooseFileLoader_Enabled=false", StringComparison.OrdinalIgnoreCase)
                    && Directory.Exists(Path.Combine(gamePath, ReEngineModLayout.NativesDirectory)))
                {
                    yield return new("REFrameworkLooseFiles", HealthStatus.Warning,
                        "REFramework 的松散文件加载（LooseFileLoader）没开，natives 里的 MOD 不会生效",
                        "游戏里按 Insert 打开 REFramework 菜单，勾选 LooseFileLoader 的 Enable；或把 " +
                        $"{Path.GetFileName(config)} 里的 LooseFileLoader_Enabled=false 改成 true");
                }
            }
        }

        private HealthCheck CheckBackupPath()
        {
            var path = _gameConfig.CurrentBackupPath;
            if (string.IsNullOrWhiteSpace(path))
                return new("BackupPath", HealthStatus.Warning, "未配置备份路径");
            return new("BackupPath", HealthStatus.Ok, "OK", path);
        }

        private HealthCheck CheckObjectStoreRoot()
        {
            try
            {
                var root = _packageRepo.Store.RepositoryRoot;
                if (!Directory.Exists(root))
                    return new("ObjectStore", HealthStatus.Warning, $"仓库目录将延迟创建: {root}");
                return new("ObjectStore", HealthStatus.Ok, "OK", root);
            }
            catch (Exception ex)
            {
                return new("ObjectStore", HealthStatus.Error, "无法访问仓库", ex.Message);
            }
        }

        private HealthCheck CheckCurrentProfile()
        {
            var profile = _profileService.CurrentProfile;
            if (profile == null)
                return new("CurrentProfile", HealthStatus.Warning, "未设置活跃 Profile");
            return new("CurrentProfile", HealthStatus.Ok,
                $"\"{profile.Name}\" ({profile.Packages.Count} 个包)");
        }

        private static HealthCheck CheckSqliteDb()
        {
            try
            {
                // 必须与 LocalDbContext 实际打开的是同一个文件，否则"检查通过"只是在
                // 报告另一个碰巧存在的库，等于没查。
                var dbPath = Infrastructure.AppPaths.LocalDatabaseFile;
                if (!File.Exists(dbPath))
                    return new("SqliteDb", HealthStatus.Warning, $"数据库文件不存在: {dbPath}");
                var size = new FileInfo(dbPath).Length;
                return new("SqliteDb", HealthStatus.Ok, $"{size / 1024.0:F1} KB", dbPath);
            }
            catch (Exception ex)
            {
                return new("SqliteDb", HealthStatus.Error, "数据库检查失败", ex.Message);
            }
        }

        private static HealthCheck CheckBackupsDirectoryWritable()
        {
            try
            {
                var backupsDir = Infrastructure.AppPaths.DeploymentBackupsDirectory;
                Directory.CreateDirectory(backupsDir);
                var probePath = Path.Combine(backupsDir, ".health_probe");
                File.WriteAllText(probePath, "ok");
                File.Delete(probePath);
                return new("BackupsWritable", HealthStatus.Ok, "OK", backupsDir);
            }
            catch (Exception ex)
            {
                return new("BackupsWritable", HealthStatus.Error, "无法写入备份目录", ex.Message);
            }
        }
    }
}
