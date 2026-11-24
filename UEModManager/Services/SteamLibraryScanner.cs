using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using UEModManager.Services.Steam;

namespace UEModManager.Services
{
    /// <summary>一款已安装的 Steam 游戏：清单内容 + 它在磁盘上的安装目录。</summary>
    public sealed record SteamInstalledApp(SteamAppManifest Manifest, string InstallPath);

    /// <summary>
    /// Steam 已安装清单的 IO 适配器：找 Steam 的安装位置、读 <c>libraryfolders.vdf</c> 与各库的
    /// <c>appmanifest_*.acf</c>。解析与匹配规则都在 Core（<see cref="SteamLibraryFolders"/>、
    /// <see cref="SteamAppManifest"/>、<see cref="SteamGameMatcher"/>），这里只读文件。
    ///
    /// 任何一步读不到（没装 Steam、清单被占用、文件损坏）都只是少几个结果，不抛异常：
    /// 调用方还有按目录名搜索的兜底。
    /// </summary>
    public class SteamLibraryScanner
    {
        /// <summary>清单文件的大小上限。真实清单只有几 KB，超出的不是清单，不读进内存。</summary>
        private const long MaxManifestBytes = 4 * 1024 * 1024;

        private readonly ILogger<SteamLibraryScanner> _logger;
        private readonly Func<IReadOnlyList<string>> _steamRootsProvider;

        public SteamLibraryScanner(ILogger<SteamLibraryScanner> logger)
            : this(logger, FindSteamRootsFromSystem)
        {
        }

        /// <summary>指定 Steam 安装位置来源的构造函数（测试用，不读注册表）。</summary>
        public SteamLibraryScanner(ILogger<SteamLibraryScanner>? logger, Func<IReadOnlyList<string>> steamRootsProvider)
        {
            _logger = logger ?? NullLogger<SteamLibraryScanner>.Instance;
            _steamRootsProvider = steamRootsProvider ?? throw new ArgumentNullException(nameof(steamRootsProvider));
        }

        /// <summary>
        /// 找出这款游戏在 Steam 里的安装目录（只返回磁盘上确实存在的），按匹配证据强弱排序。
        /// </summary>
        public IReadOnlyList<string> FindInstallDirectories(SteamGameIdentity identity)
        {
            ArgumentNullException.ThrowIfNull(identity);
            try
            {
                var installed = ReadInstalledApps();
                var byManifest = new Dictionary<SteamAppManifest, List<string>>(ReferenceEqualityComparer.Instance);
                foreach (var app in installed)
                {
                    if (!byManifest.TryGetValue(app.Manifest, out var paths))
                        byManifest[app.Manifest] = paths = new List<string>();
                    paths.Add(app.InstallPath);
                }

                return SteamGameMatcher.Match(identity, installed.Select(app => app.Manifest))
                    .SelectMany(manifest => byManifest[manifest])
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "读取 Steam 已安装清单失败，退回按目录名搜索");
                return Array.Empty<string>();
            }
        }

        /// <summary>读出所有库里已安装的游戏（安装目录不存在的清单会被丢掉）。</summary>
        public IReadOnlyList<SteamInstalledApp> ReadInstalledApps()
        {
            var result = new List<SteamInstalledApp>();
            foreach (var library in GetLibraryRoots())
            {
                var steamApps = Path.Combine(library, "steamapps");
                foreach (var manifest in ReadAppManifests(steamApps))
                {
                    var installPath = Path.Combine(steamApps, "common", manifest.InstallDir);
                    if (Directory.Exists(installPath))
                        result.Add(new SteamInstalledApp(manifest, installPath));
                }
            }
            return result;
        }

        /// <summary>
        /// 读出一个 <c>steamapps</c> 目录下的全部应用清单（<c>appmanifest_*.acf</c>），不管安装目录还在不在。
        /// 读不到、被占用、超大或解析不出来的清单只是少一份，不抛异常。
        ///
        /// **读清单只有这一处**：自动搜索游戏（<see cref="ReadInstalledApps"/>）与启动时按游戏路径查 appid
        /// （<c>WindowsGameLaunchPlatform.ReadAppManifests</c>）都走这里，大小上限与共享读的处理因此一致。
        /// </summary>
        public IReadOnlyList<SteamAppManifest> ReadAppManifests(string steamAppsDirectory)
        {
            var result = new List<SteamAppManifest>();
            foreach (var manifestFile in EnumerateManifestFiles(steamAppsDirectory))
            {
                var manifest = SteamAppManifest.Parse(ReadSmallTextFile(manifestFile), Path.GetFileName(manifestFile));
                if (manifest != null) result.Add(manifest);
            }
            return result;
        }

        /// <summary>
        /// 所有游戏库的根目录：Steam 自己的安装目录 + <c>libraryfolders.vdf</c> 里登记的其它库。
        /// </summary>
        public IReadOnlyList<string> GetLibraryRoots()
        {
            var roots = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void Add(string? path)
            {
                var normalized = NormalizeDirectory(path);
                if (normalized != null && seen.Add(normalized)) roots.Add(normalized);
            }

            foreach (var steamRoot in _steamRootsProvider())
            {
                Add(steamRoot);
                var normalizedRoot = NormalizeDirectory(steamRoot);
                if (normalizedRoot == null) continue;

                // 新版 Steam 在 steamapps 下，旧版另有一份在 config 下
                foreach (var vdf in new[]
                         {
                             Path.Combine(normalizedRoot, "steamapps", "libraryfolders.vdf"),
                             Path.Combine(normalizedRoot, "config", "libraryfolders.vdf")
                         })
                {
                    foreach (var library in SteamLibraryFolders.ParseLibraryPaths(ReadSmallTextFile(vdf)))
                        Add(library);
                }
            }
            return roots;
        }

        private IEnumerable<string> EnumerateManifestFiles(string steamAppsDirectory)
        {
            try
            {
                return Directory.Exists(steamAppsDirectory)
                    ? Directory.GetFiles(steamAppsDirectory, "appmanifest_*.acf", SearchOption.TopDirectoryOnly)
                    : Array.Empty<string>();
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "枚举 Steam 清单失败，跳过: {Path}", steamAppsDirectory);
                return Array.Empty<string>();
            }
        }

        private string? ReadSmallTextFile(string path)
        {
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists || info.Length > MaxManifestBytes) return null;

                // Steam 运行时会改写清单：允许别人同时读写，不抢它的文件
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                return reader.ReadToEnd();
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "读取 Steam 清单失败，跳过: {Path}", path);
                return null;
            }
        }

        /// <summary>规整成完整路径；不是合法的绝对路径（清单里写坏了）返回 null。</summary>
        private static string? NormalizeDirectory(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            try
            {
                var trimmed = path.Trim();
                if (!Path.IsPathFullyQualified(trimmed)) return null;
                return Path.TrimEndingDirectorySeparator(Path.GetFullPath(trimmed));
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// Steam 的安装位置：注册表（当前用户的 SteamPath、本机的 InstallPath）+ 默认安装目录。
        /// 不验证是否存在，读清单时自然会跳过不存在的。
        /// </summary>
        private static IReadOnlyList<string> FindSteamRootsFromSystem()
        {
            var roots = new List<string>();

            void AddFromRegistry(Microsoft.Win32.RegistryKey hive, string subKey, string valueName)
            {
                try
                {
                    using var key = hive.OpenSubKey(subKey);
                    var value = key?.GetValue(valueName)?.ToString();
                    // SteamPath 用正斜杠（c:/program files (x86)/steam）
                    if (!string.IsNullOrWhiteSpace(value)) roots.Add(value.Replace('/', '\\'));
                }
                catch (Exception)
                {
                    // 注册表读不了（权限、精简系统）：还有默认目录可试
                }
            }

            AddFromRegistry(Microsoft.Win32.Registry.CurrentUser, @"Software\Valve\Steam", "SteamPath");
            AddFromRegistry(Microsoft.Win32.Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath");
            AddFromRegistry(Microsoft.Win32.Registry.LocalMachine, @"SOFTWARE\Valve\Steam", "InstallPath");

            roots.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam"));
            roots.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Steam"));
            return roots;
        }
    }
}
