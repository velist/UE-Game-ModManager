using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using UEModManager.Models;
using UEModManager.Services.InstallLayout;
using UEModManager.Services.Loaders;

namespace UEModManager.Services
{
    /// <summary>
    /// UE4SS 的检测、查新与下载（IO 适配器）。判定规则在 Core 的 <see cref="Ue4ssLoader"/>。
    ///
    /// 与 <see cref="REFrameworkService"/> 同一个分工：安装本身不在这里，下载好的压缩包交给导入流水线做成一个
    /// 插件包再部署，UE4SS 因此和别的 MOD 一样能停用、能卸载，游戏目录里不留没人管的文件。
    /// </summary>
    public sealed class Ue4ssService
    {
        private readonly ILogger<Ue4ssService> _logger;
        private readonly GameConfigService _gameConfig;
        private readonly PackageRepository _repository;
        private readonly ProfileService _profiles;
        private readonly IHttpClientFactory _httpFactory;

        public Ue4ssService(
            ILogger<Ue4ssService> logger,
            GameConfigService gameConfig,
            PackageRepository repository,
            ProfileService profiles,
            IHttpClientFactory httpFactory)
        {
            _logger = logger;
            _gameConfig = gameConfig;
            _repository = repository;
            _profiles = profiles;
            _httpFactory = httpFactory;
        }

        /// <summary>当前游戏是否可能用到 UE4SS（虚幻引擎）。</summary>
        public bool IsRelevant => _gameConfig.CurrentEngineType == EngineType.UnrealEngine;

        /// <summary>
        /// 检测当前游戏插件根（游戏本体所在目录）里的安装状态。不是 UE 游戏、或游戏路径没配好时返回 null。
        /// </summary>
        public Ue4ssDetection? Detect()
        {
            if (!IsRelevant) return null;
            var root = _gameConfig.CurrentPluginRootPath;
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) return null;
            return _gameConfig.DetectUe4ss();
        }

        /// <summary>
        /// 仓库里由管理器管着的 UE4SS 本体包（自带代理 DLL 与 UE4SS 本体的插件包），最新导入的在前。
        /// 一键安装的、玩家把官方压缩包拖进来的、MOD 整合包里自带的都算。
        /// </summary>
        public Package? FindManagedPackage()
        {
            // 规则里的脚本 MOD 目录要探测磁盘，取一次给所有包用
            var rules = _gameConfig.CurrentInstallLayoutRules;
            return _repository.GetAllPackages()
                .Where(package => IsRuntimePackage(package, rules))
                .OrderByDescending(p => p.ImportedAt)
                .FirstOrDefault();
        }

        /// <summary>
        /// 当前方案里已启用的脚本 MOD（UE4SS 的 Lua / C++ MOD）文件夹名。空表示这位玩家用不上 UE4SS，不要打扰他。
        /// </summary>
        public IReadOnlyList<string> EnabledScriptModNames()
        {
            var profile = _profiles.CurrentProfile;
            if (!IsRelevant || profile == null) return [];

            var rules = _gameConfig.CurrentInstallLayoutRules;
            var names = new List<string>();
            foreach (var entry in profile.Packages.Where(e => e.IsEnabled))
            {
                var package = _repository.GetByKey(entry.PackageKey);
                if (package == null || package.Kind == PackageKind.Mod) continue;
                if (!string.IsNullOrWhiteSpace(entry.TargetRootPath ?? package.TargetRootPath)) continue;
                names.AddRange(Ue4ssLoader.ScriptModNames(NormalizedPaths(package, rules), rules));
            }
            return names.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>查最新正式版。网络不通或返回异常时返回 null（只记日志，由调用方决定怎么告诉玩家）。</summary>
        public async Task<Ue4ssRelease?> GetLatestReleaseAsync(CancellationToken cancellationToken = default)
        {
            try
            {
                using var client = LoaderDownload.CreateClient(_httpFactory, nameof(Ue4ssService), LoaderDownload.LookupTimeout);
                using var request = new HttpRequestMessage(HttpMethod.Get, Ue4ssLoader.LatestReleaseApiUrl);
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
                using var response = await client.SendAsync(request, cancellationToken);
                if (!response.IsSuccessStatusCode)
                {
                    _logger.LogWarning("查询 UE4SS 最新版失败: HTTP {Status}", (int)response.StatusCode);
                    return null;
                }

                var release = Ue4ssLoader.ParseLatestRelease(await response.Content.ReadAsStringAsync(cancellationToken));
                if (release == null) _logger.LogWarning("UE4SS 的最新发布里没有可用的普通包");
                return release;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                _logger.LogWarning(ex, "查询 UE4SS 最新版失败（网络）");
                return null;
            }
        }

        /// <summary>
        /// 下载到一个新建的临时目录并校验，返回压缩包路径。文件名带版本号，导入后包名就是「UE4SS v4.0.0」。
        ///
        /// 校验三层：大小与 sha256（GitHub 发布接口给的）、是合法 zip、里面确实是一份完整的 UE4SS
        /// （代理 DLL + 本体，且没有越界路径，见 <see cref="Ue4ssLoader.ValidateArchiveEntries"/>）。
        /// 先走 api.github.com 的资产接口，再退回 github.com 直链。
        /// </summary>
        /// <exception cref="InvalidOperationException">两个地址都下载失败，或校验不通过。</exception>
        public async Task<string> DownloadAsync(
            Ue4ssRelease release, IProgress<double>? progress, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(release);
            var dir = Path.Combine(DownloadRoot, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var target = Path.Combine(dir, $"UE4SS {release.DisplayVersion}.zip");

            var sources = new[] { (release.AssetApiUrl, true), (release.BrowserDownloadUrl, false) }
                .Where(source => Ue4ssLoader.IsOfficialUrl(source.Item1));
            var lastError = await LoaderDownload.TryDownloadAsync(
                _httpFactory, nameof(Ue4ssService), sources, target, release.Size,
                path =>
                {
                    LoaderDownload.VerifyDigest(path, release.Size, release.Sha256);
                    VerifyArchive(path);
                },
                progress, _logger, cancellationToken);
            if (lastError == null)
            {
                _logger.LogInformation("UE4SS {Version} 下载完成并通过校验: {Path}", release.DisplayVersion, target);
                return target;
            }

            LoaderDownload.TryDeleteDirectory(dir, _logger);
            throw new InvalidOperationException("下载 UE4SS 失败，可能是网络连不上 GitHub。", lastError);
        }

        /// <summary>压缩包是合法 zip，并且是一份完整的 UE4SS。</summary>
        /// <exception cref="InvalidDataException">不是 zip，或内容不对。</exception>
        public static void VerifyArchive(string path)
        {
            List<string> entries;
            using (var zip = ZipFile.OpenRead(path))
                entries = zip.Entries.Select(e => e.FullName).ToList();

            var problem = Ue4ssLoader.ValidateArchiveEntries(entries);
            if (problem != null) throw new InvalidDataException(problem);
        }

        /// <summary>安装完（或装失败）后丢掉下载下来的压缩包，别留在系统盘的临时目录里。</summary>
        public void DiscardDownload(string? archivePath)
            => LoaderDownload.Discard(DownloadRoot, archivePath, _logger);

        private static bool IsRuntimePackage(Package package, InstallLayoutRules rules)
        {
            if (package.Kind == PackageKind.Mod || !string.IsNullOrWhiteSpace(package.TargetRootPath)) return false;
            var paths = NormalizedPaths(package, rules);
            return InstallLayoutNormalizer.IsLoaderRuntime(paths, rules) && Ue4ssLoader.Detect(paths).IsInstalled;
        }

        private static IReadOnlyList<string> NormalizedPaths(Package package, InstallLayoutRules rules)
            => InstallLayoutNormalizer.Normalize(
                package.Artifacts
                    .Where(a => a.ArtifactType != ArtifactType.PreviewImage)
                    .Select(a => a.RelativeTargetPath ?? string.Empty).ToList(),
                rules);

        /// <summary>下载落脚处：系统临时目录下本程序自己的一块。</summary>
        private static string DownloadRoot => Path.Combine(Path.GetTempPath(), "UEModManager", "UE4SS");
    }
}
