using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using UEModManager.Models;
using UEModManager.Services.Loaders;

namespace UEModManager.Services
{
    /// <summary>
    /// REFramework 的检测、查新与下载（IO 适配器）。判定规则在 Core 的 <see cref="REFrameworkLoader"/>。
    ///
    /// 安装本身不在这里：下载好的压缩包交给导入流水线做成一个插件包再部署，
    /// 这样 REFramework 和别的 MOD 一样能禁用、能卸载，游戏目录里不留没人管的文件。
    /// </summary>
    public sealed class REFrameworkService
    {
        private readonly ILogger<REFrameworkService> _logger;
        private readonly GameConfigService _gameConfig;
        private readonly PackageRepository _repository;
        private readonly IHttpClientFactory _httpFactory;

        public REFrameworkService(
            ILogger<REFrameworkService> logger,
            GameConfigService gameConfig,
            PackageRepository repository,
            IHttpClientFactory httpFactory)
        {
            _logger = logger;
            _gameConfig = gameConfig;
            _repository = repository;
            _httpFactory = httpFactory;
        }

        /// <summary>当前游戏是否需要 REFramework（RE 引擎）。</summary>
        public bool IsRelevant => _gameConfig.CurrentEngineType == EngineType.REEngine;

        /// <summary>检测当前游戏根里的安装状态。游戏路径没配好时返回 null。</summary>
        public REFrameworkDetection? Detect()
        {
            var gameRoot = _gameConfig.CurrentGamePath;
            if (!IsRelevant || string.IsNullOrWhiteSpace(gameRoot) || !Directory.Exists(gameRoot)) return null;

            return REFrameworkLoader.Detect(
                rel => File.Exists(Path.Combine(gameRoot, rel)),
                rel => Directory.Exists(Path.Combine(gameRoot, rel)),
                rel =>
                {
                    try { return File.ReadAllText(Path.Combine(gameRoot, rel)); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
                });
        }

        /// <summary>
        /// 仓库里由管理器装的 REFramework 包（带 dinput8.dll 与 revision 文件的插件包），最新导入的在前。
        /// 只有它才能由管理器更新；Fluffy / 手动装的不接管。
        /// </summary>
        public Package? FindManagedPackage()
            => _repository.GetAllPackages()
                .Where(p => p.Kind != PackageKind.Mod
                    && p.Artifacts.Any(a => IsRootFile(a.RelativeTargetPath, REFrameworkLoader.LoaderFileName))
                    && p.Artifacts.Any(a => IsRootFile(a.RelativeTargetPath, REFrameworkLoader.RevisionFileName)))
                .OrderByDescending(p => p.ImportedAt)
                .FirstOrDefault();

        /// <summary>查最新版。网络不通或返回异常时返回 null（只记日志，不打扰玩家）。</summary>
        public async Task<REFrameworkRelease?> GetLatestReleaseAsync(CancellationToken cancellationToken = default)
        {
            try
            {
                using var client = CreateClient(LoaderDownload.LookupTimeout);
                using var request = new HttpRequestMessage(HttpMethod.Get, REFrameworkLoader.ReleasesApiUrl);
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
                using var response = await client.SendAsync(request, cancellationToken);
                if (!response.IsSuccessStatusCode)
                {
                    _logger.LogWarning("查询 REFramework 最新版失败: HTTP {Status}", (int)response.StatusCode);
                    return null;
                }

                var release = REFrameworkLoader.ParseLatestRelease(await response.Content.ReadAsStringAsync(cancellationToken));
                if (release == null) _logger.LogWarning("REFramework 发布列表里没有可用的 {Asset}", REFrameworkLoader.ReleaseAssetName);
                return release;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                _logger.LogWarning(ex, "查询 REFramework 最新版失败（网络）");
                return null;
            }
        }

        /// <summary>
        /// 下载到一个新建的临时目录并校验大小与 sha256，返回压缩包路径。
        /// 文件名带版本号，导入后包名就是「REFramework nightly 01438」。
        ///
        /// 先走 api.github.com 的资产接口，再退回 github.com 直链：
        /// 国内网络常见的情况是 api.github.com 通、github.com 不通。
        /// </summary>
        /// <exception cref="InvalidOperationException">两个地址都下载失败，或校验不通过。</exception>
        public async Task<string> DownloadAsync(
            REFrameworkRelease release, IProgress<double>? progress, CancellationToken cancellationToken = default)
        {
            var dir = Path.Combine(DownloadRoot, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var target = Path.Combine(dir, $"REFramework {release.DisplayVersion}.zip");

            var sources = new[] { (release.AssetApiUrl, true), (release.BrowserDownloadUrl, false) }
                .Where(source => REFrameworkLoader.IsOfficialUrl(source.Item1));
            var lastError = await LoaderDownload.TryDownloadAsync(
                _httpFactory, nameof(REFrameworkService), sources, target, release.Size,
                path => LoaderDownload.VerifyDigest(path, release.Size, release.Sha256), progress, _logger, cancellationToken);
            if (lastError == null)
            {
                _logger.LogInformation("REFramework {Version} 下载完成并通过校验: {Path}", release.DisplayVersion, target);
                return target;
            }

            LoaderDownload.TryDeleteDirectory(dir, _logger);
            throw new InvalidOperationException(
                "下载 REFramework 失败，可能是网络连不上 GitHub。可以稍后再试，或手动从 github.com/praydog/REFramework-nightly 下载 REFramework.zip 后拖进管理器导入。",
                lastError);
        }

        /// <summary>
        /// 打开 LooseFileLoader（natives 松散文件 MOD 要靠它，REFramework 默认关闭）。
        /// 写的是 REFramework 自己的配置文件：它启动时先读这个文件，缺的键用默认值，之后整份重写。
        /// </summary>
        /// <returns>是否改动了配置。</returns>
        public bool EnableLooseFileLoader()
        {
            var gameRoot = _gameConfig.CurrentGamePath;
            if (string.IsNullOrWhiteSpace(gameRoot) || !Directory.Exists(gameRoot)) return false;

            var path = Path.Combine(gameRoot, REFrameworkLoader.ConfigFileName);
            try
            {
                var existing = File.Exists(path) ? File.ReadAllText(path) : null;
                var updated = REFrameworkLoader.EnableLooseFileLoader(existing);
                if (updated == null) return false;

                File.WriteAllText(path, updated);
                _logger.LogInformation("已在 {Path} 打开 LooseFileLoader", path);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "打开 LooseFileLoader 失败: {Path}", path);
                return false;
            }
        }

        /// <summary>REFramework 的配置文件还不存在（装好后从没运行过）。</summary>
        public bool ConfigMissing()
        {
            var gameRoot = _gameConfig.CurrentGamePath;
            return !string.IsNullOrWhiteSpace(gameRoot) && Directory.Exists(gameRoot)
                && !File.Exists(Path.Combine(gameRoot, REFrameworkLoader.ConfigFileName));
        }

        /// <summary>REFramework 配置里明确关着 LooseFileLoader（没有配置文件不算：首次安装时会替玩家打开）。</summary>
        public bool IsLooseFileLoaderDisabled()
        {
            var gameRoot = _gameConfig.CurrentGamePath;
            if (string.IsNullOrWhiteSpace(gameRoot)) return false;
            var path = Path.Combine(gameRoot, REFrameworkLoader.ConfigFileName);
            try
            {
                return File.Exists(path) && REFrameworkLoader.EnableLooseFileLoader(File.ReadAllText(path)) != null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }

        private HttpClient CreateClient(TimeSpan timeout)
            => LoaderDownload.CreateClient(_httpFactory, nameof(REFrameworkService), timeout);

        private static bool IsRootFile(string? relativePath, string fileName)
            => string.Equals(relativePath, fileName, StringComparison.OrdinalIgnoreCase);

        /// <summary>下载落脚处：系统临时目录下本程序自己的一块。</summary>
        private static string DownloadRoot => Path.Combine(Path.GetTempPath(), "UEModManager", "REFramework");

        /// <summary>
        /// 安装完（或装失败）后丢掉下载下来的压缩包。此前装完就不管了，
        /// 每装/更新一次 REFramework 就在系统盘的临时目录里多留一份。
        /// 只删 <see cref="DownloadRoot"/> 下面的东西——传进来别处的路径一概不动。
        /// </summary>
        public void DiscardDownload(string? archivePath)
            => LoaderDownload.Discard(DownloadRoot, archivePath, _logger);
    }
}
