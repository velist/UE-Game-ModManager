using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using UEModManager.Localization;
using UEModManager.Models;
using UEModManager.Services.Frameworks;
using UEModManager.Services.Plugins;
using UEModManager.Services.ResolvedViews;

namespace UEModManager.Services
{
    public enum GameSupportKind { None, Skyrim, Cyberpunk2077 }

    /// <summary>MOD 列表里某个 MOD 旁边的小标记（2077 显示需要的前置，老滚显示缺前置）。</summary>
    public sealed record ModSupportBadge(string Text, bool IsProblem, string Tooltip);

    /// <summary>主界面体检条、插件顺序页、前置框架页共用的一份检测结果。</summary>
    public sealed class GameSupportReport
    {
        public static readonly GameSupportReport None = new() { Kind = GameSupportKind.None };

        public GameSupportKind Kind { get; init; }
        public SkyrimPluginReportResult? Plugins { get; init; }
        public SkseStatus? Skse { get; init; }
        public FrameworkReport? Frameworks { get; init; }
        public IReadOnlyDictionary<string, ModSupportBadge> Badges { get; init; } =
            new Dictionary<string, ModSupportBadge>(StringComparer.OrdinalIgnoreCase);
        /// <summary>检测本身失败（路径没配好、仓库读不出）时的说明。</summary>
        public string? Error { get; init; }

        /// <summary>需要玩家处理的问题数（侧边栏角标）。</summary>
        public int IssueCount => Kind switch
        {
            GameSupportKind.Skyrim => (Plugins?.ProblemPluginCount ?? 0)
                                      + (Plugins?.Problems.Count(p => p.Kind is PluginProblemKind.TooManyFullPlugins
                                          or PluginProblemKind.TooManyLightPlugins) ?? 0)
                                      + (Skse?.State == SkseState.Mismatch ? 1 : 0),
            GameSupportKind.Cyberpunk2077 => Frameworks?.Missing.Count ?? 0,
            _ => 0,
        };
    }

    /// <summary>
    /// 上古卷轴5 / 赛博朋克2077 的专属检测：插件顺序、SKSE 版本、2077 前置框架。
    ///
    /// 用的是启动时同一份最终视图（含冲突选择），界面上看到的就是启动时会生效的状态；
    /// 库里没启用的 MOD 也一起看，这样缺前置时能直接说"启用 X 就好"。
    /// </summary>
    public class GameSupportService
    {
        private const int MaxScriptBytes = 256 * 1024;
        private const int MaxScriptsPerPackage = 200;

        private readonly ILogger<GameSupportService> _logger;
        private readonly GameConfigService _gameConfig;
        private readonly PackageRepository _packageRepo;
        private readonly ProfileService _profileService;
        private readonly ResolvedViewBuilder _viewBuilder;
        private readonly SkyrimPluginsService _skyrimPlugins;

        public GameSupportService(ILogger<GameSupportService> logger, GameConfigService gameConfig,
            PackageRepository packageRepo, ProfileService profileService, ResolvedViewBuilder viewBuilder,
            SkyrimPluginsService skyrimPlugins)
        {
            _logger = logger;
            _gameConfig = gameConfig;
            _packageRepo = packageRepo;
            _profileService = profileService;
            _viewBuilder = viewBuilder;
            _skyrimPlugins = skyrimPlugins;
        }

        public GameSupportKind CurrentKind => _gameConfig.CurrentEngineType switch
        {
            EngineType.CreationEngine => GameSupportKind.Skyrim,
            EngineType.REDengine => GameSupportKind.Cyberpunk2077,
            _ => GameSupportKind.None,
        };

        /// <summary>重新检测。涉及读文件，调用方放在后台线程。</summary>
        public async Task<GameSupportReport> BuildReportAsync()
        {
            var kind = CurrentKind;
            if (kind == GameSupportKind.None) return GameSupportReport.None;
            var gameRoot = _gameConfig.CurrentGamePath;
            if (string.IsNullOrWhiteSpace(gameRoot) || _profileService.CurrentProfile == null)
                return new GameSupportReport { Kind = kind, Error = "还没设置游戏路径" };

            try
            {
                var library = BuildLibraryCandidates();
                return kind == GameSupportKind.Skyrim
                    ? await BuildSkyrimAsync(gameRoot, library)
                    : BuildCyberpunk(gameRoot, library);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Game support report failed");
                return new GameSupportReport { Kind = kind, Error = ex.Message };
            }
        }

        // ─── 老滚 ───

        private async Task<GameSupportReport> BuildSkyrimAsync(string gameRoot, LibraryCandidates library)
        {
            var view = await _viewBuilder.BuildAsync();
            var dataDirectory = Path.GetFullPath(Path.Combine(gameRoot, "Data"));
            var libraryPlugins = library.Entries
                .Where(e => !library.IsEnabled(e.PackageKey) && SkyrimPluginsService.IsInDataDirectory(e.TargetAbsolutePath, dataDirectory))
                .Select(e => new LibraryPlugin(Path.GetFileName(e.TargetAbsolutePath), _skyrimPlugins.ReadMasters(e.SourceAbsolutePath),
                    e.PackageKey!, e.PackageDisplayName ?? e.PackageKey!))
                .ToList();
            var plugins = _skyrimPlugins.BuildReport(view, libraryPlugins);

            var root = Path.GetFullPath(gameRoot);
            var deployedRootFiles = view.Entries
                .Where(e => string.Equals(Path.GetDirectoryName(Path.GetFullPath(e.TargetAbsolutePath)), root, StringComparison.OrdinalIgnoreCase))
                .Select(e => e.TargetAbsolutePath);
            var skse = _skyrimPlugins.EvaluateSkse(gameRoot, deployedRootFiles);

            var badges = new Dictionary<string, ModSupportBadge>(StringComparer.OrdinalIgnoreCase);
            foreach (var group in view.Entries
                         .Where(e => e.PackageKey != null && SkyrimPluginsService.IsInDataDirectory(e.TargetAbsolutePath, dataDirectory))
                         .GroupBy(e => e.PackageKey!, StringComparer.OrdinalIgnoreCase))
            {
                var names = group.Select(e => Path.GetFileName(e.TargetAbsolutePath)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var missing = plugins.Rows.Where(r => names.Contains(r.FileName)).SelectMany(r => r.MissingMasters)
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                badges[group.Key] = missing.Count > 0
                    ? new ModSupportBadge(UiText.Format("缺前置 {0} 个", missing.Count), true,
                        UiText.Format("这个 MOD 需要的前置没有启用：{0}。不处理的话进游戏会闪退，去「插件顺序」一键修好。",
                            string.Join("、", missing)))
                    : new ModSupportBadge(UiText.Format("{0} 个插件", names.Count), false,
                        UiText.Get("带插件（.esp/.esm/.esl），参与插件顺序。"));
            }

            return new GameSupportReport { Kind = GameSupportKind.Skyrim, Plugins = plugins, Skse = skse, Badges = badges };
        }

        // ─── 2077 ───

        private GameSupportReport BuildCyberpunk(string gameRoot, LibraryCandidates library)
        {
            var root = Path.GetFullPath(gameRoot);
            var mods = library.Entries
                .Where(e => e.PackageKey != null)
                .GroupBy(e => e.PackageKey!, StringComparer.OrdinalIgnoreCase)
                .Select(g =>
                {
                    var paths = g.Select(e => Path.GetRelativePath(root, e.TargetAbsolutePath)).ToList();
                    return new FrameworkModInput(g.Key, g.First().PackageDisplayName ?? g.Key, library.IsEnabled(g.Key), paths,
                        MentionsCodeware(g));
                })
                .ToList();
            var markersOnDisk = Cp2077Frameworks.All
                .SelectMany(f => f.Markers)
                .Where(m => File.Exists(Path.Combine(root, m)))
                .ToList();
            var report = Cp2077Frameworks.Evaluate(mods, markersOnDisk);

            var badges = new Dictionary<string, ModSupportBadge>(StringComparer.OrdinalIgnoreCase);
            foreach (var (key, required) in report.RequirementsByPackage)
            {
                if (required.Count == 0) continue;
                var missing = report.MissingFor(key);
                var names = required.Select(id => Cp2077Frameworks.Get(id).Name).ToList();
                badges[key] = missing.Count > 0
                    ? new ModSupportBadge(UiText.Format("缺 {0}", string.Join("、", missing.Select(m => m.Definition.Name))), true,
                        UiText.Format("这个 MOD 需要 {0}，其中 {1} 还没装，进游戏会报错或不生效。去「前置框架」处理。",
                            string.Join("、", names), string.Join("、", missing.Select(m => m.Definition.Name))))
                    : new ModSupportBadge(UiText.Format("需要 {0}", string.Join("、", names)), false,
                        UiText.Format("这个 MOD 需要 {0}，都已经装好了。", string.Join("、", names)));
            }

            return new GameSupportReport { Kind = GameSupportKind.Cyberpunk2077, Frameworks = report, Badges = badges };
        }

        private static bool MentionsCodeware(IEnumerable<ResolvedEntry> entries)
        {
            foreach (var entry in entries
                         .Where(e => e.TargetAbsolutePath.EndsWith(".reds", StringComparison.OrdinalIgnoreCase))
                         .Take(MaxScriptsPerPackage))
            {
                try
                {
                    var info = new FileInfo(entry.SourceAbsolutePath);
                    if (!info.Exists || info.Length > MaxScriptBytes) continue;
                    if (Cp2077Frameworks.ScriptMentionsCodeware(File.ReadAllText(info.FullName))) return true;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // 读不了就当没引用：宁可漏报一个前置，也不能让整份检测失败。
                }
            }
            return false;
        }

        // ─── 库里所有 MOD 的落点 ───

        private sealed record LibraryCandidates(IReadOnlyList<ResolvedEntry> Entries, IReadOnlySet<string> EnabledKeys)
        {
            public bool IsEnabled(string? key) => key != null && EnabledKeys.Contains(key);
        }

        /// <summary>
        /// 当前方案里的每个包（不管启用没有）装进游戏后的落点。按"全部启用"算一遍候选，
        /// 这样没启用的 MOD 带了哪些文件也知道。
        /// </summary>
        private LibraryCandidates BuildLibraryCandidates()
        {
            var profile = _profileService.CurrentProfile!;
            var packages = _packageRepo.GetAllPackages().ToDictionary(p => p.PackageKey, StringComparer.OrdinalIgnoreCase);
            var all = new InstanceProfile
            {
                Id = profile.Id,
                HostGameName = profile.HostGameName,
                Packages = profile.Packages
                    .Where(p => packages.ContainsKey(p.PackageKey))
                    .Select(p => new ProfilePackageEntry { PackageKey = p.PackageKey, IsEnabled = true, Priority = p.Priority, Kind = p.Kind, TargetRootPath = p.TargetRootPath })
                    .ToList(),
            };
            var modPath = DeploymentStateStore.NormalizeRoot(_gameConfig.CurrentModPath);
            var gamePath = DeploymentStateStore.NormalizeRoot(_gameConfig.CurrentGamePath);
            var entries = ResolvedViewLayerBuilder.BuildDeploymentCandidates(all, packages, _packageRepo.Store, modPath, gamePath);
            var enabled = profile.Packages.Where(p => p.IsEnabled).Select(p => p.PackageKey)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            return new LibraryCandidates(entries, enabled);
        }
    }
}
