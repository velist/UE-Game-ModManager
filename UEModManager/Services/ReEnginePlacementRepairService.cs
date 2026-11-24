using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using UEModManager.Localization;
using UEModManager.Models;
using UEModManager.Services.Import;

namespace UEModManager.Services
{
    /// <summary>当前游戏有没有装错位置的 MOD。</summary>
    /// <param name="MisplacedPackages">安装位置要改的包数。</param>
    /// <param name="JunkPackages">装不出任何东西、要移出列表的包数（只有 modinfo.ini / 预览图）。</param>
    /// <param name="StrandedFiles">留在旧"MOD 路径"名下、现在没人管的已部署文件数。</param>
    public sealed record PlacementRepairStatus(int MisplacedPackages, int JunkPackages, int StrandedFiles)
    {
        public static readonly PlacementRepairStatus None = new(0, 0, 0);

        public bool NeedsRepair => MisplacedPackages > 0 || JunkPackages > 0 || StrandedFiles > 0;
    }

    /// <summary>一键修复的结果。</summary>
    /// <param name="RepairedPackages">换到正确位置的包数。</param>
    /// <param name="RemovedPackages">移出列表的包数。</param>
    /// <param name="RemovedFiles">从游戏目录 / 旧 MOD 目录撤掉的文件数。</param>
    /// <param name="KeptFiles">内容已被改过、没敢删的文件（原样留下，不再由管理器管）。</param>
    /// <param name="Error">没修完时给玩家看的原因；成功为 null。</param>
    public sealed record PlacementRepairResult(
        int RepairedPackages, int RemovedPackages, int RemovedFiles, IReadOnlyList<string> KeptFiles, string? Error)
    {
        public bool Success => Error == null;
    }

    /// <summary>
    /// RE 引擎游戏的"装错位置"一键修复（IO 编排；判定规则在 Core 的 <see cref="ReEngineLegacyRepairPlanner"/>）。
    ///
    /// 体检以前只会说"请先禁用全部 MOD，再去设置里改 MOD 路径"——三步手工操作，玩家没照做，
    /// 也不该指望他照做。这里把它做成一个动作：
    /// <list type="number">
    /// <item><b>撤掉放错的文件</b>：这个游戏在每个用过的"MOD 路径"下都留有一份部署清单，
    /// 把清单里的文件逐个删掉（内容被改过的不删，原样留下）。只删清单里记着、且内容没变的文件，
    /// 游戏本体和玩家自己放的文件不会碰。</item>
    /// <item><b>改正包的安装位置</b>，把只有说明文件的空包移出列表。</item>
    /// <item><b>按正确位置重新部署</b>当前方案里启用的 MOD。</item>
    /// </list>
    /// 每一步都可以重跑：中途失败（游戏开着、文件被占用）再点一次就接着做。
    /// </summary>
    public class ReEnginePlacementRepairService
    {
        private readonly ILogger<ReEnginePlacementRepairService> _logger;
        private readonly GameConfigService _gameConfig;
        private readonly PackageRepository _repository;
        private readonly ProfileService _profiles;
        private readonly DeploymentStateStore _stateStore;
        private readonly DeploymentPlanner _planner;
        private readonly DeploymentService _deployment;

        public ReEnginePlacementRepairService(
            ILogger<ReEnginePlacementRepairService> logger, GameConfigService gameConfig,
            PackageRepository repository, ProfileService profiles, DeploymentStateStore stateStore,
            DeploymentPlanner planner, DeploymentService deployment)
        {
            _logger = logger;
            _gameConfig = gameConfig;
            _repository = repository;
            _profiles = profiles;
            _stateStore = stateStore;
            _planner = planner;
            _deployment = deployment;
        }

        private bool IsRelevant
            => _gameConfig.CurrentEngineType == EngineType.REEngine
               && !string.IsNullOrWhiteSpace(_gameConfig.CurrentGamePath);

        /// <summary>看看有没有要修的。不改任何东西。</summary>
        public async Task<PlacementRepairStatus> InspectAsync()
        {
            if (!IsRelevant) return PlacementRepairStatus.None;

            var repairs = ReEngineLegacyRepairPlanner.Plan(_repository.GetAllPackages());
            var stranded = 0;
            foreach (var state in await StrandedStatesAsync())
                stranded += state.Files.Count(f => File.Exists(f.TargetPath));

            return new PlacementRepairStatus(
                repairs.Count(r => r.Action == ReEngineRepairAction.Retarget),
                repairs.Count(r => r.Action == ReEngineRepairAction.Remove),
                stranded);
        }

        /// <summary>执行修复。</summary>
        public async Task<PlacementRepairResult> RepairAsync()
        {
            if (!IsRelevant) return new PlacementRepairResult(0, 0, 0, [], null);

            var gameRoot = DeploymentStateStore.NormalizeRoot(_gameConfig.CurrentGamePath);
            if (!Directory.Exists(gameRoot))
                return new PlacementRepairResult(0, 0, 0, [], UiText.Get("游戏目录不存在，无法修复。请先在游戏路径设置里重新选择游戏目录。"));

            var repairs = ReEngineLegacyRepairPlanner.Plan(_repository.GetAllPackages());
            var stranded = await StrandedStatesAsync();
            // 当前清单也一起撤：要改位置的包在当前清单里的旧文件同样得清掉，而且旧版本换 MOD 路径时
            // 会把自己早先放的文件当成"游戏原有文件"备份下来，禁用时又原样放回去 —— 留着这份清单等于留着这个坑。
            var states = repairs.Count > 0 ? await StatesForCurrentRootAsync() : stranded;

            // ① 撤掉放错的文件
            var ownHashes = _repository.GetAllPackages()
                .SelectMany(p => p.Artifacts).Select(a => a.FileHash)
                .Concat(states.SelectMany(s => s.Files).Select(f => f.FileHash))
                .Where(h => !string.IsNullOrEmpty(h))
                .ToHashSet(StringComparer.OrdinalIgnoreCase)!;

            var removedFiles = 0;
            var kept = new List<string>();
            var locked = new List<string>();
            foreach (var state in states)
            {
                using var lease = await _stateStore.LockAsync(state);
                var remaining = new List<ManagedDeploymentFile>();
                foreach (var file in state.Files)
                {
                    switch (await RemoveManagedFileAsync(state, file, ownHashes))
                    {
                        case RemovalOutcome.Removed: removedFiles++; break;
                        case RemovalOutcome.Kept: kept.Add(file.TargetPath); break;
                        case RemovalOutcome.Locked: locked.Add(file.TargetPath); remaining.Add(file); break;
                    }
                }

                if (remaining.Count == 0)
                {
                    _stateStore.Discard(state);
                }
                else
                {
                    // 删不掉的留在清单里，下次再点修复时接着删
                    await _stateStore.WriteAsync(new DeploymentState
                    {
                        HostGameName = state.HostGameName, GameRootPath = state.GameRootPath,
                        ModRootPath = state.ModRootPath, Revision = Guid.NewGuid(), Files = remaining
                    });
                }
            }

            if (locked.Count > 0)
            {
                _logger.LogWarning("修复安装位置：{Count} 个文件删不掉，例如 {Path}", locked.Count, locked[0]);
                return new PlacementRepairResult(0, 0, removedFiles, kept,
                    UiText.Format("有 {0} 个文件删不掉，游戏可能正在运行。请关闭游戏后再点一次「一键修复」。", locked.Count));
            }

            // ② 改正包的安装位置
            var repaired = 0;
            var removedPackages = 0;
            foreach (var repair in repairs)
            {
                var package = _repository.GetByKey(repair.PackageKey);
                if (package == null) continue;

                if (repair.Action == ReEngineRepairAction.Remove)
                {
                    await _profiles.RemovePackageReferencesAsync(package.PackageKey);
                    await _repository.DeletePackageAsync(package.PackageKey, allProfiles: null, force: true);
                    removedPackages++;
                    continue;
                }

                await _repository.ReplacePackageAsync(ReEngineLegacyRepairPlanner.Apply(package, repair));
                await _profiles.SetPackagePlacementAsync(package.PackageKey, repair.Kind, targetRootPath: null);
                repaired++;
            }

            _logger.LogInformation(
                "修复安装位置：撤掉 {Files} 个文件，{Repaired} 个包改了位置，{Removed} 个空包移出列表，{Kept} 个被改过的文件原样留下",
                removedFiles, repaired, removedPackages, kept.Count);

            // ③ 按正确位置重新部署
            if (_profiles.CurrentProfile != null)
            {
                try
                {
                    var plan = await _planner.CreatePlanAsync(releaseExternallyModified: true);
                    var transaction = await _deployment.ExecuteAsync(plan);
                    if (transaction.Status != DeploymentStatus.Committed)
                    {
                        return new PlacementRepairResult(repaired, removedPackages, removedFiles, kept,
                            UiText.Format("放错的文件已经清掉，但重新安装没有完成：{0}。请把 MOD 关掉再打开一次。",
                                transaction.ErrorMessage ?? transaction.Status.ToString()));
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "修复安装位置后重新部署失败");
                    return new PlacementRepairResult(repaired, removedPackages, removedFiles, kept,
                        UiText.Format("放错的文件已经清掉，但重新安装没有完成：{0}。请把 MOD 关掉再打开一次。", ex.Message));
                }
            }

            return new PlacementRepairResult(repaired, removedPackages, removedFiles, kept, null);
        }

        private enum RemovalOutcome { Removed, Gone, Kept, Locked }

        private async Task<RemovalOutcome> RemoveManagedFileAsync(
            DeploymentState state, ManagedDeploymentFile file, HashSet<string> ownHashes)
        {
            var path = file.TargetPath;
            try
            {
                // 清单里的路径必须还在它记录的游戏根 / MOD 目录之内，且途中没有联接目录
                DeploymentStateStore.ValidateTarget(state, path);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                // 越界或经过联接目录：不认这条记录，也不碰那个文件
                _logger.LogWarning(ex, "修复安装位置：跳过不安全的清单记录 {Path}", path);
                return RemovalOutcome.Gone;
            }

            try
            {
                if (!File.Exists(path)) return RemovalOutcome.Gone;

                var hash = await ObjectStore.ComputeFileHashAsync(path);
                if (!string.Equals(hash, file.FileHash, StringComparison.OrdinalIgnoreCase))
                {
                    // 内容和当初放进去的不一样：游戏更新或玩家自己换过，不是我们的了
                    _logger.LogInformation("修复安装位置：文件已被改过，原样留下 {Path}", path);
                    return RemovalOutcome.Kept;
                }

                File.Delete(path);

                // 放进去之前这里本来有别的文件（玩家自己装的 dinput8.dll 之类）：放回去。
                // 备份内容与管理器自己的文件相同的不放回 —— 那是换 MOD 路径时把自己放的文件误当成了原有文件。
                if (file.OriginalFilePath != null && File.Exists(file.OriginalFilePath)
                    && !ownHashes.Contains(await ObjectStore.ComputeFileHashAsync(file.OriginalFilePath)))
                {
                    File.Copy(file.OriginalFilePath, path, overwrite: false);
                }
                else
                {
                    RemoveEmptyDirectories(Path.GetDirectoryName(path), state);
                }
                return RemovalOutcome.Removed;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "修复安装位置：删不掉 {Path}", path);
                return RemovalOutcome.Locked;
            }
        }

        /// <summary>删掉文件后留下的空目录一路往上清，到游戏根 / MOD 目录为止（根本身不删）。</summary>
        private static void RemoveEmptyDirectories(string? directory, DeploymentState state)
        {
            while (!string.IsNullOrEmpty(directory))
            {
                var current = DeploymentStateStore.NormalizeRoot(directory);
                if (string.Equals(current, state.GameRootPath, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(current, state.ModRootPath, StringComparison.OrdinalIgnoreCase))
                    return;
                if (!DeploymentStateStore.IsInside(state.GameRootPath, current)
                    && !DeploymentStateStore.IsInside(state.ModRootPath, current))
                    return;
                if (!Directory.Exists(current) || Directory.EnumerateFileSystemEntries(current).Any()) return;

                Directory.Delete(current);
                directory = Path.GetDirectoryName(current);
            }
        }

        /// <summary>这个游戏、这个游戏根下的全部部署清单（含当前的）。</summary>
        private async Task<List<DeploymentState>> StatesForCurrentRootAsync()
        {
            var gameRoot = DeploymentStateStore.NormalizeRoot(_gameConfig.CurrentGamePath);
            var all = await _stateStore.ReadAllForGameAsync(_gameConfig.CurrentGameName);
            // 游戏根不同的清单属于另一处安装（玩家换过游戏目录），不在这次修复范围
            return all.Where(s => string.Equals(
                DeploymentStateStore.NormalizeRoot(s.GameRootPath), gameRoot, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        /// <summary>旧"MOD 路径"名下的清单：MOD 路径改掉之后就没人再读它们。</summary>
        private async Task<List<DeploymentState>> StrandedStatesAsync()
        {
            var modRoot = DeploymentStateStore.NormalizeRoot(_gameConfig.CurrentModPath);
            return (await StatesForCurrentRootAsync())
                .Where(s => !string.Equals(
                    DeploymentStateStore.NormalizeRoot(s.ModRootPath), modRoot, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }
    }
}
