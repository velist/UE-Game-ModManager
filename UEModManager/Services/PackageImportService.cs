using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SharpCompress.Common;
using SharpCompress.Readers;
using UEModManager.Models;
using UEModManager.Services.Conflict;
using UEModManager.Services.Detection;
using UEModManager.Services.Import;
using UEModManager.Services.Gta5.Rpf;
using UEModManager.Services.InstallLayout;
using UEModManager.Services.Security;
using UEModManager.Localization;
using IOPath = System.IO.Path;

namespace UEModManager.Services
{
    /// <summary>
    /// 包导入结果。
    /// </summary>
    public class PackageImportResult
    {
        public bool Success { get; init; }
        public Package? Package { get; init; }
        public string? ErrorMessage { get; init; }
        public List<PackageArtifact> Artifacts { get; init; } = [];

        /// <summary>
        /// 导入成功、但这个包装不到游戏会读取的位置时的说明（可直接展示给玩家）。
        /// 以前这类包照样显示「导入成功 / 部署成功」，玩家只看到 MOD 不生效。
        /// </summary>
        public string? Warning { get; init; }
    }

    /// <summary>
    /// 仓库里已有内容完全相同的包。
    ///
    /// 用异常而不是返回值传递，是为了复用 <see cref="PackageImportService"/> 的
    /// 补偿清理：文件这时候已经落盘，只有补偿路径知道包目录是不是本次新建的。
    /// </summary>
    public sealed class DuplicateModContentException(string existingDisplayName, string message)
        : Exception(message)
    {
        public string ExistingDisplayName { get; } = existingDisplayName;
    }

    /// <summary>
    /// 包导入服务。v2.0 唯一的导入入口（v1.x 的 ModManagementService 已删除）。
    /// 负责：解压 → 类型识别 → 文件存储到仓库 → 生成 Package + Artifacts → 注册到 Repository。
    /// </summary>
    public class PackageImportService
    {
        private readonly ILogger<PackageImportService> _logger;
        private readonly PackageRepository _repository;
        private readonly ObjectStore _objectStore;
        private readonly GameConfigService _gameConfig;
        private readonly RepositoryReclaimService _reclaim;
        private readonly AssetIndexService _assetIndexService;
        private readonly long _maximumExtractedBytes;

        /// <summary>
        /// 导入完成时触发。
        /// </summary>
        public event Action<Package>? PackageImported;

        public PackageImportService(
            ILogger<PackageImportService> logger,
            PackageRepository repository,
            ObjectStore objectStore,
            GameConfigService gameConfig,
            RepositoryReclaimService reclaim,
            AssetIndexService assetIndexService)
            : this(logger, repository, objectStore, gameConfig, reclaim, assetIndexService,
                ArchiveExtractor.MaxTotalExtractedBytes)
        {
        }

        internal PackageImportService(
            ILogger<PackageImportService> logger,
            PackageRepository repository,
            ObjectStore objectStore,
            GameConfigService gameConfig,
            RepositoryReclaimService reclaim,
            AssetIndexService assetIndexService,
            long maximumExtractedBytes)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(maximumExtractedBytes);
            _logger = logger;
            _repository = repository;
            _objectStore = objectStore;
            _gameConfig = gameConfig;
            _reclaim = reclaim;
            _assetIndexService = assetIndexService;
            _maximumExtractedBytes = maximumExtractedBytes;
        }

        /// <summary>
        /// 当前引擎配置。
        /// </summary>
        private EngineProfile EngineConfig => EngineProfile.Get(_gameConfig.CurrentEngineType);

        /// <summary>
        /// 当前游戏是 RE 引擎：安装位置由 <see cref="ReEngineModLayout"/> 决定 ——
        /// pak 进 pak_mods/，natives/ 与 reframework/ 按原路径进游戏根。
        /// </summary>
        private bool IsReEngine => _gameConfig.CurrentEngineType == EngineType.REEngine;

        /// <summary>
        /// 当前游戏是 GTA5（RAGE 引擎）：安装位置由 <see cref="Gta5ModLayout"/> 决定 ——
        /// 一次导入一个插件包，文件按相对游戏根的位置原样落盘（ASI / ScriptHookV 进游戏根，
        /// 脚本进 scripts/，mods/ 文件夹原样）；.oiv、替换原版的 .rpf、dlcpacks 拒收。
        /// </summary>
        private bool IsGta5 => _gameConfig.CurrentEngineType == EngineType.RageEngine;

        /// <summary>解压 / 文件夹产物的筛选：GTA5 额外保留 RAGEPluginHook.exe。</summary>
        private bool ShouldImportExtracted(string filePath)
            => IsGta5 ? Gta5ModLayout.ShouldImport(filePath) : ArchiveImportPolicy.ShouldImport(filePath);

        /// <summary>
        /// 安装锚点目录名 = 引擎的 + 当前游戏的（影之刃零的 platform、UE 的 ue4ss）。
        /// 少了游戏那部分，<c>platform/steam/ue4ss/…</c> 的 platform 会被当成包装目录剥掉，
        /// 文件落到 <c>steam/ue4ss/…</c>，游戏永远读不到。
        /// </summary>
        private IReadOnlySet<string> InstallAnchors
            => _gameConfig.CurrentInstallLayoutRules.AnchorNames(EngineConfig.InstallAnchors);

        // ─── 主导入入口 ───

        /// <summary>
        /// 导入成功后立刻在后台建一次容器索引。
        ///
        /// 不预热的话，用户第一次打开冲突面板要现场读十几个 pak 的索引 ——
        /// 面板会先卡几秒再出内容。预热是 fire-and-forget：失败只记日志，
        /// 反正真分析时还会再读一次，不影响导入结果。
        /// </summary>
        private void WarmUpImported(IReadOnlyList<PackageImportResult> results)
        {
            foreach (var package in results.Where(r => r.Success && r.Package is not null)
                         .Select(r => r.Package!))
            {
                _ = _assetIndexService.WarmUpAsync(package, EngineConfig.ConflictStrategy);
            }
        }

        // ─── 会话：试运行（导入预览）与复用预览的解压结果 ───

        private static readonly AsyncLocal<ImportSession?> CurrentSession = new();

        private static ImportSession? Session => CurrentSession.Value;

        /// <summary>
        /// 导入预览：把每个输入按当前游戏的规则完整走一遍导入流水线（解压、拆包、定位、校验），
        /// 但不写仓库、不登记，返回"会生成哪些包、装到哪里、哪些会被拒收或跳过"。
        /// 确认后把返回值传给 <see cref="ImportAsync(string[], string?, ImportPreview?)"/>，复用已解压的目录。
        /// </summary>
        public async Task<ImportPreview> PreviewAsync(string[] filePaths, string? targetRootPath = null)
        {
            var extracted = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var registered = new List<Package>();
            var items = new List<ImportPreviewItem>();

            foreach (var filePath in filePaths)
            {
                var session = new ImportSession
                {
                    DryRun = true, Extracted = extracted, ReservedKeys = reserved, Registered = registered,
                };
                var item = new ImportPreviewItem { SourcePath = filePath };
                CurrentSession.Value = session;
                try
                {
                    item.Results.AddRange(await ImportSingleAsync(filePath, targetRootPath));
                }
                finally
                {
                    CurrentSession.Value = null;
                }
                item.Skipped.AddRange(session.Skipped);
                items.Add(item);
            }

            return new ImportPreview(items, extracted);
        }

        /// <summary>
        /// 从文件路径导入包。支持压缩包和直接文件。
        /// 返回导入成功的包列表。
        /// </summary>
        public Task<List<PackageImportResult>> ImportAsync(string[] filePaths, string? targetRootPath = null)
            => ImportAsync(filePaths, targetRootPath, preview: null);

        /// <summary>导入；传入预览时复用预览已解压的目录（用过即删）。</summary>
        public async Task<List<PackageImportResult>> ImportAsync(
            string[] filePaths, string? targetRootPath, ImportPreview? preview)
        {
            filePaths = CoalesceLooseContainerSets(filePaths);
            var results = new List<PackageImportResult>();
            CurrentSession.Value = preview == null
                ? null
                : new ImportSession { DryRun = false, Extracted = preview.ExtractedDirectories };
            try
            {
                foreach (var filePath in filePaths)
                {
                    var result = await ImportSingleAsync(filePath, targetRootPath);
                    results.AddRange(result);
                }
            }
            finally
            {
                CurrentSession.Value = null;
            }
            WarmUpImported(results);
            return results;
        }

        private async Task<(string relativePath, string fileHash, long fileSize)> StoreAsync(
            string packageKey, string sourceFilePath, string? targetRelativeName = null)
        {
            if (Session?.DryRun != true)
                return await _objectStore.StoreFileAsync(packageKey, sourceFilePath, targetRelativeName);

            // 试运行：路径与真实落盘一致、哈希照算（重复判定要用），只是不复制
            var name = PathSanitizer.SanitizeRelative(targetRelativeName ?? IOPath.GetFileName(sourceFilePath));
            return (IOPath.Combine(packageKey, "files", name),
                await ObjectStore.ComputeFileHashAsync(sourceFilePath),
                new FileInfo(sourceFilePath).Length);
        }

        private async Task RegisterAsync(Package package)
        {
            if (Session is { DryRun: true } session)
            {
                session.ReservedKeys.Add(package.PackageKey);
                session.Registered.Add(package);
                return;
            }

            await _repository.RegisterPackageAsync(package);
            PackageImported?.Invoke(package);
        }

        /// <summary>记下一个不会装进游戏的文件（日志由调用方照旧记）。</summary>
        private static void NoteSkipped(string rootDirectory, string filePath, string reason)
        {
            var session = Session;
            if (session == null) return;
            var relative = IOPath.GetRelativePath(rootDirectory, filePath);
            if (relative.StartsWith("..", StringComparison.Ordinal)) relative = IOPath.GetFileName(filePath);
            session.Skipped.Add(new ImportSkippedFile(relative, reason));
        }

        /// <summary>按通用筛选策略被排除的文件，给玩家看的原因。</summary>
        private static string ExclusionReason(string filePath)
        {
            if (ArchiveImportPolicy.IsJunkName(filePath)) return "压缩软件或系统留下的残留文件";
            return IOPath.GetExtension(filePath).ToLowerInvariant() switch
            {
                ".exe" or ".msi" or ".bat" or ".cmd" or ".ps1" => "独立的可执行程序，不会装进游戏目录",
                ".sig" or ".sha" or ".md5" or ".sfv" => "校验文件，装进去反而会让游戏校验报错",
                _ => "调试符号、日志等对游戏无用的文件",
            };
        }

        /// <summary>
        /// 导入单个文件（可能产生多个包，如压缩包内含多组 MOD）。
        /// </summary>
        public async Task<List<PackageImportResult>> ImportSingleAsync(string filePath, string? targetRootPath = null)
        {
            var results = new List<PackageImportResult>();

            try
            {
                var isDirectory = Directory.Exists(filePath) && !File.Exists(filePath);
                if (!File.Exists(filePath) && !isDirectory)
                {
                    results.Add(new PackageImportResult { Success = false, ErrorMessage = "文件或文件夹不存在" });
                    return results;
                }

                // 文件夹不是压缩包也不是可直读文件：走目录导入，保留其内部目录结构。
                // 旧实现用 File.Exists 判定，文件夹一路被拒成"文件不存在"，
                // 而唯一支持目录的 ImportPluginAsync 没有任何调用方 —— 拖文件夹导入因此完全不可用。
                if (isDirectory)
                {
                    results = await ImportFolderAsync(filePath, targetRootPath);
                    return results;
                }

                if (IsReEngine && ReEngineModLayout.IsVersionedLooseAsset(filePath))
                {
                    _logger.LogInformation("拒收缺少 natives 路径的 RE 松散资源: {Path}", filePath);
                    results.Add(new PackageImportResult
                    {
                        Success = false,
                        ErrorMessage = UiText.Interpolate(
                            $"“{IOPath.GetFileName(filePath)}”是单个游戏资源文件，缺少 natives 目录结构，装进去游戏也读不到。请导入这个 MOD 的整个压缩包或文件夹")
                    });
                    return results;
                }

                if (IsReEngine && ReEngineModLayout.IsModInfoFile(filePath))
                {
                    // modinfo.ini 只是 Fluffy Mod Manager 给 MOD 写的说明（名字、作者、截图），游戏与 REFramework 都不读它。
                    // 旧版本把它当配置文件导入，还按 UE 的默认目录装进了 Content/Paks/~mods。
                    _logger.LogInformation("拒收单独的 modinfo.ini: {Path}", filePath);
                    results.Add(new PackageImportResult
                    {
                        Success = false,
                        ErrorMessage = UiText.Get("modinfo.ini 只是 MOD 的说明文件，单独导入没有作用。请导入这个 MOD 的整个压缩包或文件夹")
                    });
                    return results;
                }

                if (IsGta5)
                {
                    results = await ImportGta5FileAsync(filePath, targetRootPath);
                    return results;
                }

                var kind = ImportFileKindClassifier.Classify(filePath, EngineConfig.DirectImportExtensions);
                if (EngineConfig.RootLayout is { } layout
                    && kind is not (ImportFileKind.Compressed or ImportFileKind.NotAMod))
                {
                    // 散文件（单个 .esp / .archive）同样按游戏根布局决定落点。
                    await ImportRootLayoutAsync([filePath], IOPath.GetDirectoryName(filePath)!,
                        IOPath.GetFileNameWithoutExtension(filePath), filePath, layout, results);
                    return results;
                }
                switch (kind)
                {
                    case ImportFileKind.Compressed:
                        results = await ImportCompressedAsync(filePath, targetRootPath);
                        break;
                    case ImportFileKind.DirectImport:
                        results.Add(await ImportDirectFileAsync(filePath, targetRootPath));
                        break;
                    case ImportFileKind.NotAMod:
                        _logger.LogInformation("跳过非 MOD 文件: {Path}", filePath);
                        results.Add(new PackageImportResult
                        {
                            Success = false,
                            ErrorMessage = UiText.Interpolate($"“{IOPath.GetFileName(filePath)}”不是 MOD 文件（说明、图片或网页），已跳过")
                        });
                        break;
                    default:
                        results.Add(await ImportAsPluginAsync(filePath, targetRootPath));
                        break;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "导入文件失败: {Path}", filePath);
                results.Add(new PackageImportResult { Success = false, ErrorMessage = ex.Message });
            }

            return results;
        }

        /// <summary>
        /// 导入插件文件。
        /// </summary>
        public async Task<PackageImportResult> ImportPluginAsync(string filePath, string pluginTargetPath)
        {
            // 供补偿清理使用：包键在下面才确定，失败时据此判断能否删除残留目录
            string? pluginName = null;
            var directoryPreexisted = false;

            try
            {
                if (!File.Exists(filePath) && !Directory.Exists(filePath))
                    return new PackageImportResult { Success = false, ErrorMessage = "路径不存在" };

                var isDirectory = Directory.Exists(filePath) && !File.Exists(filePath);
                var rawName = isDirectory
                    ? new DirectoryInfo(filePath).Name
                    : IOPath.GetFileNameWithoutExtension(filePath);

                // 唯一化（索引 + 磁盘目录一起查）
                pluginName = EnsureUniquePackageKey(rawName);
                directoryPreexisted = _objectStore.PackageDirectoryExists(pluginName);

                var gameName = _gameConfig.CurrentGameName ?? "Unknown";
                var package = new Package
                {
                    PackageKey = pluginName,
                    DisplayName = pluginName,
                    Kind = PackageKind.Plugin,
                    // 不再自动打"插件"分类：类型已由 Kind 表达，主界面有类型切换；分类留给玩家自己的归类
                    Tags = new List<string> { DetectCategory(pluginName) },
                    HostGameName = gameName,
                    TargetRootPath = NormalizeTargetRootPath(pluginTargetPath),
                    ImportSourcePath = filePath,
                    // 目录导入保留目录结构，RelativeTargetPath 即相对游戏根的安装位置：
                    // 裸文件名（dwmapi.dll / version.dll）必须落在游戏根，不能再套包目录。
                    // 单文件导入没有方位信息，保持 false 靠包目录隔离避免同名互相覆盖。
                    PreservesInstallLayout = isDirectory,
                };

                // 收集文件。目录导入同样按黑名单过滤，避免把调试符号/日志一起搬进仓库。
                List<string> files;
                if (isDirectory)
                    files = Directory.EnumerateFiles(filePath, "*.*", SearchOption.AllDirectories)
                        .Where(ArchiveImportPolicy.ShouldImport)
                        .ToList();
                else
                    files = new List<string> { filePath };

                // 存储到仓库
                long totalSize = 0;
                var seenArtifacts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var file in files)
                {
                    // 保留目录结构，但剥掉文件夹自带的游戏根层级
                    // （b1/Binaries/Win64/ue4ss/... → ue4ss/...），
                    // 否则会部署成 <gamePath>/b1/Binaries/Win64/ue4ss/... 而游戏找不到。
                    var relativeName = isDirectory
                        ? ArchiveTargetPathResolver.StripLeadingGameAnchor(
                            IOPath.GetRelativePath(filePath, file)
                                .Replace(IOPath.AltDirectorySeparatorChar, IOPath.DirectorySeparatorChar))
                        : IOPath.GetFileName(file);
                    string safeRelativeName;
                    try
                    {
                        safeRelativeName = PathSanitizer.SanitizeRelative(relativeName);
                    }
                    catch (ArgumentException ex)
                    {
                        _logger.LogWarning(ex, "跳过非法导入相对路径: {Path}", relativeName);
                        continue;
                    }

                    if (string.IsNullOrWhiteSpace(safeRelativeName)) continue;

                    var (relPath, hash, size) = await StoreAsync(pluginName, file, safeRelativeName);
                    if (!seenArtifacts.Add(safeRelativeName + "\n" + hash)) continue;

                    totalSize += size;

                    package.Artifacts.Add(new PackageArtifact
                    {
                        PackageId = package.Id,
                        RelativeSourcePath = relPath,
                        RelativeTargetPath = safeRelativeName,
                        FileName = IOPath.GetFileName(file),
                        FileSize = size,
                        FileHash = hash,
                        ArtifactType = ArtifactType.PluginFile,
                    });
                }

                package.TotalSize = totalSize;
                package.ContentHash = await ObjectStore.ComputeContentHashAsync(files);

                await RegisterAsync(package);

                _logger.LogInformation("插件已导入: {Name} ({Count} 个文件)", pluginName, files.Count);
                return new PackageImportResult { Success = true, Package = package };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "导入插件失败: {Path}", filePath);
                if (pluginName != null)
                    CleanupPartialImport(pluginName, directoryPreexisted);
                return new PackageImportResult { Success = false, ErrorMessage = ex.Message };
            }
        }

        // ─── 内部导入逻辑 ───

        private Task<PackageImportResult> ImportDirectFileAsync(string filePath, string? targetRootPath = null)
        {
            var containerSet = ResolveLooseContainerSet(filePath);
            if (containerSet.Count > 1)
                return ImportLooseContainerSetAsync(containerSet, filePath, targetRootPath);

            var fileName = EnsureUniquePackageKey(IOPath.GetFileNameWithoutExtension(filePath));

            return ImportWithCompensationAsync(fileName, async () =>
            {
                var gameName = _gameConfig.CurrentGameName ?? "Unknown";
                var kind = DetectPackageKind(filePath);

                // 引擎为这个扩展名声明了固定安装根时（RE 的 .lua → reframework/autorun），
                // 位置由引擎决定，不看玩家填的目标目录：REFramework 只从 reframework/autorun/
                // 加载脚本，按默认的 Binaries/Win64 填等于装了个没人读的文件。
                var looseRoot = LoosePayloadRootFor(filePath);
                // RE 的 pak 记完整位置 pak_mods/<包名>/x.pak（相对游戏根），不靠配置里的"MOD 路径"：
                // 那个路径是玩家能随手改的，改错了 pak 就落到 REFramework 不看的目录。
                var rePak = IsReEngine && kind == PackageKind.Mod;
                var package = new Package
                {
                    PackageKey = fileName,
                    DisplayName = fileName,
                    Kind = kind,
                    Tags = new List<string> { DetectCategory(fileName) },
                    HostGameName = gameName,
                    ImportSourcePath = filePath,
                    TargetRootPath = kind == PackageKind.Mod || looseRoot != null
                        ? null
                        : NormalizeTargetRootPath(targetRootPath),
                    // 固定安装根的载荷自带方位，部署时不能再套包目录。
                    PreservesInstallLayout = looseRoot != null || rePak,
                };

                var (relPath, hash, size) = await StoreAsync(fileName, filePath);
                package.TotalSize = size;
                package.ContentHash = hash;

                // RE：re_chunk_000.pak.patch_002.pak 这类"手动丢进游戏根"用的名字改成包名，
                // 交给 REFramework 在 pak_mods/ 里自动排号，否则会钉死在可能已被官方补丁占用的号上。
                var targetName = rePak
                    ? ReEngineModLayout.ResolvePakInstallPath(filePath, fileName)
                    : IOPath.GetFileName(filePath);

                package.Artifacts.Add(new PackageArtifact
                {
                    PackageId = package.Id,
                    RelativeSourcePath = relPath,
                    // 引擎声明了固定安装根的松散载荷：位置由引擎决定（RE 的 .lua → reframework/autorun/）；
                    // 其余走 targetName（RE 的补丁式 pak 改名后进 pak_mods/，其它引擎就是原文件名）。
                    RelativeTargetPath = looseRoot is null
                        ? targetName
                        : IOPath.Combine(looseRoot, IOPath.GetFileName(filePath)),
                    FileName = IOPath.GetFileName(filePath),
                    FileSize = size,
                    FileHash = hash,
                    ArtifactType = KindToArtifactType(kind),
                });

                // 与压缩包导入同一道拦截：内容完全相同的 MOD 再导一次没有意义。
                // 直接拖一个 .pak 进来走的是这条路径，漏掉它就会出现
                // "红色经文金箍棒_2 与 红色经文金箍棒 内容完全相同"这种重复包。
                if (kind == PackageKind.Mod)
                {
                    var duplicate = FindDuplicateModByContent(package.Artifacts, fileName);
                    if (duplicate is not null)
                    {
                        throw new DuplicateModContentException(
                            duplicate.DisplayName,
                            UiText.Interpolate($"仓库已有相同内容的 MOD：{duplicate.DisplayName}"));
                    }
                }
                // 查找同目录预览图
                var previewDir = IOPath.GetDirectoryName(filePath);
                if (!string.IsNullOrEmpty(previewDir))
                {
                    var preview = FindPreviewInDirectory(previewDir);
                    if (preview != null)
                    {
                        package.PreviewImagePath = TryStorePreviewImage(fileName, preview);
                    }
                }

                await RegisterAsync(package);

                return new PackageImportResult { Success = true, Package = package };
            });
        }

        // ─── 散装容器组（.pak + .utoc + .ucas 这类同名分片） ───

        /// <summary>
        /// 同一组分片被一起选中时只留一个代表，整组由 <see cref="ImportDirectFileAsync"/> 一并带上。
        /// 不做这一步，三件套会被逐个导入成 <c>X</c>、<c>X_2</c>、<c>X_3</c> 三个包。
        /// </summary>
        private string[] CoalesceLooseContainerSets(string[] filePaths)
        {
            var coalesced = LooseContainerSet.Coalesce(filePaths, EngineConfig.BinaryModExtensions);
            if (coalesced.Count != filePaths.Length)
                _logger.LogInformation("导入: {Selected} 个文件里有同名分片，合并为 {Count} 项", filePaths.Length, coalesced.Count);
            return [.. coalesced];
        }

        /// <summary>
        /// <paramref name="filePath"/> 所在的容器组；不是主载荷、或目录读不了时只有它自己。
        /// </summary>
        private IReadOnlyList<string> ResolveLooseContainerSet(string filePath)
        {
            var directory = IOPath.GetDirectoryName(filePath);
            if (string.IsNullOrEmpty(directory)) return [filePath];

            try
            {
                return LooseContainerSet.Members(
                    filePath, Directory.EnumerateFiles(directory), EngineConfig.BinaryModExtensions);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 列不出同目录文件不该让这个文件也导不进来：退回只导它自己。
                _logger.LogWarning(ex, "无法列出同目录文件，按单文件导入: {Path}", filePath);
                return [filePath];
            }
        }

        /// <summary>
        /// 把一组同名分片导入成一个 MOD 包，包名取自优先扩展名的那个文件（见
        /// <see cref="EngineProfile.GroupPriorityExtensions"/>），与压缩包导入的命名一致。
        /// </summary>
        private Task<PackageImportResult> ImportLooseContainerSetAsync(
            IReadOnlyList<string> members, string pickedFile, string? targetRootPath)
        {
            var files = members.ToList();
            var packageName = EnsureUniquePackageKey(
                DetermineGroupName(files) ?? IOPath.GetFileNameWithoutExtension(pickedFile));
            var directory = IOPath.GetDirectoryName(pickedFile)!;

            _logger.LogInformation("导入 {Package}: 同目录下 {Count} 个同名分片合成一个包", packageName, files.Count);
            return ImportFilesAsPackageAsync(packageName, files, directory, pickedFile, targetRootPath);
        }

        private async Task<List<PackageImportResult>> ImportCompressedAsync(string filePath, string? targetRootPath = null)
        {
            var results = new List<PackageImportResult>();
            _objectStore.EnsureInitialized();
            // 临时目录固定挂在仓库根下：解压产物的最终去处就是仓库（ObjectStore.StoreFileAsync），
            // 放在这里天然与目标同盘，不会出现"临时目录在 D 盘、成品往 E 盘搬"的跨盘复制；
            // 而仓库根本身是用户可改的（UiPreferences.LoadRepositoryRoot），
            // 想让几十 GB 的解压不落在系统盘，改仓库位置就够了——不需要另一套选盘策略。
            var tempRoot = IOPath.Combine(_objectStore.RepositoryRoot, ".import-tmp");
            var tempDir = IOPath.Combine(tempRoot, $"uemod_import_{Guid.NewGuid()}");
            var archiveName = IOPath.GetFileNameWithoutExtension(filePath);
            var archiveKey = IOPath.GetFullPath(filePath);

            // 确认导入时复用预览已解压好的目录；预览窗口开得太久、目录已被残留回收清掉时重新解压
            var session = Session;
            var reused = false;
            if (session is { DryRun: false } && session.Extracted.Remove(archiveKey, out var previewDir)
                && Directory.Exists(previewDir))
            {
                tempDir = previewDir;
                reused = true;
            }
            var keepForCommit = false;

            try
            {
                if (reused)
                {
                    _logger.LogInformation("导入 {Archive}: 复用预览时解压的目录", archiveName);
                }
                else
                {
                    // 先回收上次没能清掉的解压残留：本方法的 finally 会删自己的临时目录，但进程被强杀
                    // （任务管理器结束进程/断电）时不会执行，几十 GB 的解压产物就永久留在仓库根下。
                    // 放在导入前顺手做，比另起一个用户看不懂的按钮更合理；判据见
                    // RepositoryReclaimPlanner.PlanImportTemp，无歧义故不需要确认。
                    _reclaim.ReclaimStaleImportTemp(tempRoot);
                    Directory.CreateDirectory(tempDir);
                    if (!ExtractArchive(filePath, tempDir, results)) return results;
                    if (session is { DryRun: true })
                    {
                        session.Extracted[archiveKey] = tempDir;
                        keepForCommit = true;
                    }
                }

                await CollectExtractedAsync(filePath, tempDir, archiveName, targetRootPath, results);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "导入压缩包失败: {Path}", filePath);
                results.Add(new PackageImportResult { Success = false, ErrorMessage = ex.Message });
            }
            finally
            {
                // 删不掉不阻断导入结果的返回（成品已经在仓库里了），但必须留痕：
                // 此前这里是裸 catch{}，几十 GB 的解压产物默默留在磁盘上，日志里一个字都没有。
                // 删不掉的会由下一次导入前的 ReclaimStaleImportTemp 回收。
                // 试运行解压的目录留给确认导入复用（取消时由 ImportPreview.Dispose 删除）。
                if (!keepForCommit)
                {
                    try
                    {
                        if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "删除解压临时目录失败，将在下次导入时回收: {Dir}", tempDir);
                    }
                }
            }

            return results;
        }

        /// <summary>解压压缩包（含嵌套压缩包）到临时目录；失败时往结果里写原因并返回 false。</summary>
        private bool ExtractArchive(string filePath, string tempDir, List<PackageImportResult> results)
        {
            var extractionBudget = new ExtractionBudget(_maximumExtractedBytes);
            if (!ArchiveExtractor.ExtractCompressedFile(filePath, tempDir, _logger, extractionBudget))
            {
                results.Add(new PackageImportResult
                {
                    Success = false,
                    ErrorMessage = extractionBudget.IsExceeded ? "解压体积超过上限" : "解压失败"
                });
                return false;
            }

            // 处理嵌套压缩包
            var nested = ArchiveExtractor.ProcessNestedArchives(
                tempDir, _logger, ArchiveExtractor.MaxNestingDepth, extractionBudget);
            if (nested.StoppedBySizeLimit)
            {
                results.Add(new PackageImportResult { Success = false, ErrorMessage = "解压体积超过上限" });
                return false;
            }
            CleanupArchives(tempDir);
            return true;
        }

        private async Task CollectExtractedAsync(
            string filePath, string tempDir, string archiveName, string? targetRootPath, List<PackageImportResult> results)
        {
            // 收集解压产物。这里不再按 EngineProfile 的扩展名白名单过滤——
            // 白名单只含 .pak/.ucas/.utoc/.json，会把插件型 MOD 的 .lua/.dll/.ini
            // 整包丢掉且不留日志（实测 1194 个文件丢 1174 个）。
            // 现改为黑名单：只排除调试符号、日志、系统垃圾与第三方可执行程序。
            var allFiles = Directory.EnumerateFiles(tempDir, "*.*", SearchOption.AllDirectories).ToList();
            var keptFiles = new List<string>();
            var droppedCount = 0;
            long droppedBytes = 0;
            foreach (var candidate in allFiles)
            {
                if (ShouldImportExtracted(candidate))
                {
                    keptFiles.Add(candidate);
                }
                else
                {
                    droppedCount++;
                    try { droppedBytes += new FileInfo(candidate).Length; } catch (IOException) { }
                    NoteSkipped(tempDir, candidate, ExclusionReason(candidate));
                }
            }

            if (droppedCount > 0)
            {
                // 每次排除都留痕：旧实现静默丢弃，用户与日志都无从察觉。
                _logger.LogInformation(
                    "导入 {Archive}: 保留 {Kept} 个文件，按策略排除 {Dropped} 个（{Bytes} 字节）",
                    archiveName, keptFiles.Count, droppedCount, droppedBytes);
            }

            if (keptFiles.Count == 0)
            {
                results.Add(new PackageImportResult { Success = false, ErrorMessage = "压缩包中无可识别文件" });
                return;
            }

            await ImportCollectedFilesAsync(keptFiles, tempDir, archiveName, filePath, targetRootPath, results);
        }

        private Task<PackageImportResult> ImportFilesAsPackageAsync(
            string packageName, List<string> files, string tempDir, string sourcePath,
            string? targetRootPath = null, bool keepDirectoryStructure = false, PackageKind? kindOverride = null,
            // 布局规则给出的"相对游戏根的安装位置"表（文件 → 目标相对路径），由两类布局共用：
            // GTA5（Gta5ModLayout.Plan）与按游戏根布局导入的游戏（RootLayoutImportPlanner）。
            // 两边传进来的 files 都取自表的键（GTA5 的说明/预览图在调用前已经剔掉），表里查不到的文件不落位。
            // 非 null 时逐文件按此表落位，连 MOD 包也相对游戏根、不再套包目录。
            IReadOnlyDictionary<string, string>? targetPaths = null)
        {
            return ImportWithCompensationAsync(packageName, async () =>
            {
                var gameName = _gameConfig.CurrentGameName ?? "Unknown";
                var kind = kindOverride ?? DetectPackageKindFromFiles(files);
                var package = new Package
                {
                    PackageKey = packageName,
                    DisplayName = packageName,
                    Kind = kind,
                    Tags = new List<string> { DetectCategory(packageName) },
                    HostGameName = gameName,
                    ImportSourcePath = sourcePath,
                    // 安装位置由布局规则决定的引擎（RE 的 natives/、reframework/ 自带位置，GTA5 与游戏根布局同理），
                    // 非 MOD 载荷一律相对游戏根，不采用另填的安装目录 —— 与导入确认框"不问安装目录"读的是同一个判据。
                    TargetRootPath = kind == PackageKind.Mod || EngineConfig.LayoutDecidesInstallPath || targetPaths != null
                        ? null : NormalizeTargetRootPath(targetRootPath),
                    // 保留目录结构的导入（文件夹 / 压缩包整体导入的产物）：
                    // RelativeTargetPath 就是相对游戏根的安装位置，裸文件名即必须在游戏根。
                    // 部署时不得再套包目录，否则 UE4SS / CSharpLoader 的代理 DLL 会被关进子目录。
                    // 游戏根布局导入（targetPaths）同理，连 MOD 包也相对游戏根。
                    PreservesInstallLayout = keepDirectoryStructure || targetPaths != null,
                };

                long totalSize = 0;
                var hashFiles = new List<string>();
                // 同一个包内不允许出现重复的 (目标相对路径, 哈希)：
                // 压缩包里不同文件夹下的同名同内容文件（如两个 ue4ss 的 mods.json）
                // 会折叠成同一个目标路径，重复登记只会撑大索引并制造假冲突。
                var seenArtifacts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                // 共有包装目录必须在"剥游戏根锚点之前"算：剥完锚点后最短的路径可能只剩裸文件名
                // （b1/Binaries/Win64/version.dll -> version.dll），共有前缀就再也算不出来，
                // 同包里没命中锚点的文件（MOD名/说明与事项.txt）会带着 MOD 名目录落进游戏根，
                // 在游戏根下留下一个以 MOD 命名的杂项目录。
                var relativePaths = keepDirectoryStructure
                    ? files.Select(f => ArchiveTargetPathResolver.ResolveRelativePath(f, tempDir)).ToList()
                    : files.Select(IOPath.GetFileName).ToList();
                var commonPrefix = keepDirectoryStructure
                    ? ArchiveTargetPathResolver.StripCommonPrefix(relativePaths, InstallAnchors)
                    : string.Empty;
                // 共有的那层目录如果正是脚本 MOD 文件夹本身（X/Scripts/main.lua 的 X），它是 MOD 名而不是包装：
                // 剥掉后只剩 Scripts/main.lua，再也不知道该装进 ue4ss/Mods 下的哪个文件夹。
                if (commonPrefix.Length > 0
                    && InstallLayoutNormalizer.ScriptModFolders(relativePaths, _gameConfig.CurrentInstallLayoutRules)
                        .Contains(commonPrefix, StringComparer.OrdinalIgnoreCase))
                    commonPrefix = string.Empty;

                // 每个文件的安装位置，与 files 一一对应；null 表示这个文件不落位。
                IReadOnlyList<string?> plannedPaths;
                var layoutRules = _gameConfig.CurrentInstallLayoutRules;
                if (targetPaths != null)
                {
                    // 布局规则（RE / GTA5 / 游戏根布局）已经逐文件给出了相对游戏根的安装位置，
                    // 不再走通用推断，也不再套加载器归位。表里查不到的文件不落位。
                    plannedPaths = files
                        .Select(file => targetPaths.TryGetValue(file, out var planned) ? planned : null)
                        .ToList();
                }
                else
                {
                    IReadOnlyList<string> inferred = files
                        .Select(file => keepDirectoryStructure
                            ? ArchiveTargetPathResolver.Resolve(file, tempDir, true, commonPrefix)
                            : IOPath.GetFileName(file))
                        .ToList();
                    // 归位到「相对插件根」的安装位置：剥掉游戏本体目录及之前的层级、ue4ss 之前的包装目录，
                    // 散装的 UE4SS MOD 文件夹收进 ue4ss/Mods/。玩家自己填了安装子目录时位置由玩家定，不动。
                    if (keepDirectoryStructure && package.TargetRootPath == null)
                        inferred = InstallLayoutNormalizer.Normalize(inferred, layoutRules);
                    plannedPaths = inferred;
                }

                for (var fileIndex = 0; fileIndex < files.Count; fileIndex++)
                {
                    var file = files[fileIndex];
                    if (plannedPaths[fileIndex] is not { } plannedPath) continue;
                    var relativePath = ArchiveTargetPathResolver.NormalizeGameRelativePath(plannedPath);
                    if (string.IsNullOrWhiteSpace(relativePath)) continue;

                    var (relPath, hash, size) = await StoreAsync(packageName, file, relativePath);
                    if (!seenArtifacts.Add(relativePath + "\n" + hash)) continue;

                    totalSize += size;
                    hashFiles.Add(file);

                    package.Artifacts.Add(new PackageArtifact
                    {
                        PackageId = package.Id,
                        RelativeSourcePath = relPath,
                        RelativeTargetPath = relativePath,
                        FileName = IOPath.GetFileName(file),
                        FileSize = size,
                        FileHash = hash,
                        // 保留安装布局的包（整体导入的文件夹 / 压缩包，或布局规则逐文件给出位置的包）里，
                        // 带目录的图片是 MOD 的资源（脚本界面图、贴图），不是预览图：记成预览图部署时会被整批跳过。
                        // 只有包根上的图片才当预览图。规则只有一处：ArtifactTypeDetector.ForInstalledPayload。
                        ArtifactType = InstallLayoutNormalizer.EffectiveArtifactType(
                            DetectArtifactType(file), relativePath, package.PreservesInstallLayout),
                    });
                }

                package.TotalSize = totalSize;
                if (hashFiles.Count > 0)
                    package.ContentHash = await ObjectStore.ComputeContentHashAsync(hashFiles);

                // 内容完全相同的 MOD 再导一次没有意义：玩家的"装错了"表现是列表里
                // 出现两个一模一样的 MOD，之后还要靠冲突面板的"重复"提示去删。
                // 在入口拦住并说清是哪一个，比事后让他自己发现更好。
                var duplicate = kind == PackageKind.Mod
                    ? FindDuplicateModByContent(package.Artifacts, packageName)
                    : null;
                if (duplicate is not null)
                {
                    // 走异常而不是就地 return：包目录已经落盘了，必须由
                    // ImportWithCompensationAsync 的补偿清理收尾（它才知道目录
                    // 是不是本次新建的）。就地 return 会把残留目录留在仓库里。
                    throw new DuplicateModContentException(
                        duplicate.DisplayName,
                        UiText.Interpolate($"仓库已有相同内容的 MOD：{duplicate.DisplayName}"));
                }

                // 查找预览图
                var modFileDir = IOPath.GetDirectoryName(files[0]) ?? tempDir;
                var preview = FindPreviewInDirectory(modFileDir) ?? FindPreviewInDirectory(tempDir);
                if (preview != null)
                {
                    package.PreviewImagePath = TryStorePreviewImage(packageName, preview);
                }

                await RegisterAsync(package);

                return new PackageImportResult
                {
                    Success = true, Package = package,
                    Warning = InstallPlacementText.Describe(InstallPlacementAnalyzer.Analyze(package, layoutRules))
                };
            });
        }

        private Task<PackageImportResult> ImportAsPluginAsync(string filePath, string? targetRootPath = null)
        {
            var fileName = EnsureUniquePackageKey(IOPath.GetFileNameWithoutExtension(filePath));

            return ImportWithCompensationAsync(fileName, async () =>
            {
                var gameName = _gameConfig.CurrentGameName ?? "Unknown";
                var kind = DetectPackageKind(filePath);
                var package = new Package
                {
                    PackageKey = fileName,
                    DisplayName = fileName,
                    Kind = kind,
                    Tags = new List<string> { DetectCategory(fileName) },
                    HostGameName = gameName,
                    ImportSourcePath = filePath,
                    TargetRootPath = kind == PackageKind.Mod || IsReEngine ? null : NormalizeTargetRootPath(targetRootPath),
                    // RE：裸文件的位置由布局规则给出（.lua → reframework/autorun/，dinput8.dll → 游戏根），
                    // 不再套包目录 —— REFramework 不会去 <游戏根>/<包名>/ 里找脚本。
                    PreservesInstallLayout = IsReEngine,
                };

                var (relPath, hash, size) = await StoreAsync(fileName, filePath);
                package.TotalSize = size;
                package.ContentHash = hash;

                var targetPath = IsReEngine
                    ? ReEngineModLayout.ResolveInstallPath(IOPath.GetFileName(filePath))
                    : IOPath.GetFileName(filePath);

                package.Artifacts.Add(new PackageArtifact
                {
                    PackageId = package.Id,
                    RelativeSourcePath = relPath,
                    RelativeTargetPath = targetPath,
                    FileName = IOPath.GetFileName(filePath),
                    FileSize = size,
                    FileHash = hash,
                    ArtifactType = DetectArtifactType(filePath),
                });

                await RegisterAsync(package);

                return new PackageImportResult
                {
                    Success = true, Package = package,
                    Warning = InstallPlacementText.Describe(InstallPlacementAnalyzer.Analyze(package, _gameConfig.CurrentInstallLayoutRules))
                };
            });
        }

        private static string? NormalizeTargetRootPath(string? targetRootPath)
        {
            if (string.IsNullOrWhiteSpace(targetRootPath)) return null;
            return PathSanitizer.SanitizeRelative(targetRootPath);
        }

        /// <summary>
        /// 目录导入的默认落点（相对游戏根）。
        ///
        /// 拖入文件夹时用户没有机会填安装目录。游戏根（<c>CurrentGamePath</c>）本身就已经是
        /// UE 的 <c>.../b1/Binaries/Win64</c>，所以这里必须是空串：
        /// 再填一次 <c>Binaries/Win64</c> 会部署成 <c>.../Win64/Binaries/Win64/...</c>，
        /// 与 UE4SS 约定目录错位，插件永远不生效。
        /// 文件夹里剥掉游戏根锚点后剩下的层级（<c>ue4ss/Mods/...</c>）就是最终安装位置。
        /// </summary>
        private const string DefaultPluginTargetRootPath = "";

        /// <summary>
        /// 目录导入：按**内容**决定是 MOD 包还是插件/配置包，而不是一律当成插件。
        ///
        /// 用户手动解压后把文件夹拖进来是最常见的用法（RAR 本身就要求先手动解压），
        /// 而旧实现把文件夹拒成"文件不存在"，唯一支持目录的 ImportPluginAsync 没有调用方。
        /// 这里复用压缩包导入的同一套分组逻辑：有 .pak 就按 pak 分组出多个 MOD 包
        /// （同名 pak + 配置归一组），没有 .pak 才整包当作插件/配置保留目录结构。
        /// </summary>
        private async Task<List<PackageImportResult>> ImportFolderAsync(string folderPath, string? targetRootPath)
        {
            var results = new List<PackageImportResult>();

            var keptFiles = new List<string>();
            foreach (var candidate in Directory.EnumerateFiles(folderPath, "*.*", SearchOption.AllDirectories))
            {
                if (ShouldImportExtracted(candidate)) keptFiles.Add(candidate);
                else NoteSkipped(folderPath, candidate, ExclusionReason(candidate));
            }
            if (keptFiles.Count == 0)
            {
                results.Add(new PackageImportResult { Success = false, ErrorMessage = "文件夹中无可识别文件" });
                return results;
            }

            var archiveName = new DirectoryInfo(folderPath).Name;
            var rootDirectory = folderPath;

            // 拖进来的文件夹本身就是引擎的安装锚点（reframework、natives、BepInEx…）：
            // 它是文件该待的那一层，不是包装。以它为根算相对路径会把这一层丢掉
            // （reframework/autorun/x.lua 变成 autorun/x.lua，落到游戏根下的 autorun），
            // 所以退一层，从它的上级目录算起；包名也改用上级目录名，"reframework"认不出是哪个 MOD。
            var parent = IOPath.GetDirectoryName(IOPath.GetFullPath(folderPath).TrimEnd(
                IOPath.DirectorySeparatorChar, IOPath.AltDirectorySeparatorChar));
            if (!string.IsNullOrEmpty(parent)
                && EngineConfig.InstallAnchors.Any(a => a.Equals(archiveName, StringComparison.OrdinalIgnoreCase)))
            {
                rootDirectory = parent;
                var parentName = new DirectoryInfo(parent).Name.TrimEnd(
                    IOPath.DirectorySeparatorChar, IOPath.VolumeSeparatorChar);
                if (!string.IsNullOrWhiteSpace(parentName)) archiveName = parentName;
            }

            await ImportCollectedFilesAsync(
                keptFiles, rootDirectory, archiveName, folderPath,
                targetRootPath ?? DefaultPluginTargetRootPath, results);
            return results;
        }

        /// <summary>
        /// 压缩包与文件夹共用的"已筛选文件 → 包"分配逻辑。
        ///
        /// 以**顶层目录**为界把一个文件夹/压缩包切成多个互不相干的包：
        /// 一个顶层目录 = 一个 MOD。这是打包者表达"我这里面有几个 MOD"的唯一方式，
        /// 丢掉它就等于把整包当成一个 MOD。
        ///
        /// 旧实现把整包所有 <c>.pak</c> 丢进同一个分组池按基础名分组，再把全部非 MOD 载荷
        /// 折成一个以压缩包名命名的包。实测 <c>0916.zip</c>（7 个 MOD 文件夹、14 个 .pak、
        /// 1177 个插件载荷文件）因此变成单个名叫 <c>0916</c> 的包：界面里只有一个条目，
        /// 而冲突检测也随之失效 —— 所有文件同属一个 PackageKey，
        /// <c>ConflictDetector</c> 去重后只剩一个声称者，"两个包抢同一路径"永远不成立
        /// （实测该压缩包内有 583 处跨 MOD 重叠，全部漏报）。
        ///
        /// 每个单元内部再按 MOD 文件分组：单元里没有 .pak 时整单元做成一个保留目录结构的
        /// 插件/配置包；有 .pak 时按基础名分组成 MOD 包，剩下的非 MOD 载荷另成一个包。
        /// </summary>
        private async Task ImportCollectedFilesAsync(
            List<string> keptFiles, string rootDirectory, string archiveName, string sourcePath,
            string? targetRootPath, List<PackageImportResult> results)
        {
            if (EngineConfig.RootLayout is { } layout)
            {
                await ImportRootLayoutAsync(keptFiles, rootDirectory, archiveName, sourcePath, layout, results);
                return;
            }

            var usedPackageNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (IsGta5)
            {
                results.AddRange(await ImportGta5PackageAsync(keptFiles, rootDirectory, archiveName, sourcePath));
                return;
            }

            if (IsReEngine && await ImportReEngineModRootsAsync(
                    keptFiles, rootDirectory, archiveName, sourcePath, targetRootPath, usedPackageNames, results))
                return;

            var units = ArchiveImportUnitResolver.Partition(keptFiles, rootDirectory);
            var multiUnit = units.Count > 1 || (units.Count == 1 && units[0].Name != ArchiveImportUnitResolver.RootUnitName);

            // 顶层第一段是 b1 / Binaries 这类引擎锚点，说明这不是"一个压缩包里装了多个 MOD"，
            // 而是"这一个 MOD 自带游戏目录层级"（用户单独拖入解压后的「超级识破」文件夹，
            // 或压缩包内容直接是 b1\Binaries\...）。退回单单元，用压缩包名 / 文件夹名命名，
            // 否则包名会变成 b1，第二个这样的 MOD 变成 b1_2，真名全丢。
            if (multiUnit && ArchiveImportUnitResolver.LooksLikeSingleModLayout(units, InstallAnchors))
            {
                _logger.LogWarning(
                    "导入 {Name}: 顶层目录 {Units} 命中安装锚点，按「整个输入就是一个 MOD」处理，" +
                    "包名改用压缩包/文件夹名；若这是把多个 MOD 打进了同一个压缩包，请重新打包",
                    archiveName,
                    string.Join(", ", units.Select(u => u.Name)));
                multiUnit = false;
            }

            if (multiUnit)
            {
                // 以压缩包名命名根单元，其余单元用自己的目录名。
                // 目录名天然互不相同，_2 这类后缀因此不再出现（旧实现里每个单元
                // 都拿同一批 pak 去抢同一个基础名，撞名后被迫加序号）。
                foreach (var unit in units)
                {
                    var unitName = string.IsNullOrEmpty(unit.Name) ? archiveName : unit.Name;
                    await ImportUnitAsync(unit.Files, rootDirectory, unitName, sourcePath,
                        targetRootPath, usedPackageNames, results);
                }
                return;
            }

            // 没有可用的顶层目录（压缩包根下直接平铺文件）：沿用单包行为。
            await ImportUnitAsync(keptFiles, rootDirectory, archiveName, sourcePath,
                targetRootPath, usedPackageNames, results);
        }

        /// <summary>
        /// RE 引擎按"MOD 根"切包（规则见 <see cref="ReEngineModLayout.PartitionModRoots"/>）：
        /// 每个含 natives/、reframework/、.pak 或 modinfo.ini 的目录各成一个包，
        /// Fluffy 多选项压缩包的每个选项因此是独立的包，玩家只启用想要的那个。
        /// </summary>
        /// <returns>找不到任何 MOD 根时返回 false，由调用方走通用切分（纯 .lua 脚本包等）。</returns>
        private async Task<bool> ImportReEngineModRootsAsync(
            List<string> keptFiles, string rootDirectory, string archiveName, string sourcePath,
            string? targetRootPath, HashSet<string> usedPackageNames, List<PackageImportResult> results)
        {
            var roots = ReEngineModLayout.PartitionModRoots(keptFiles, rootDirectory, archiveName, ReadModInfo);
            if (roots.Count == 0) return false;

            var assigned = roots.SelectMany(r => r.Files).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var leftoverFiles = keptFiles.Where(f => !assigned.Contains(f) && !ReEngineModLayout.IsModInfoFile(f)).ToList();
            foreach (var file in leftoverFiles)
                NoteSkipped(rootDirectory, file, "不属于任何 MOD（不在含 natives、reframework 或 .pak 的文件夹里）");
            var leftovers = leftoverFiles.Count;
            _logger.LogInformation(
                "导入 {Name}: 识别出 {Count} 个 RE MOD（{Roots}），{Leftovers} 个不属于任何 MOD 的文件不导入",
                archiveName, roots.Count, string.Join(", ", roots.Select(r => r.Name)), leftovers);

            foreach (var root in roots)
            {
                await ImportUnitAsync(root.Files, root.RootDirectory, root.Name, sourcePath,
                    targetRootPath, usedPackageNames, results, singleMod: root.HasModInfo);
            }
            return true;
        }

        /// <summary>
        /// GTA5：一个压缩包 / 文件夹就是一个 MOD，整包做成一个保留安装布局的插件包。
        ///
        /// 不走通用切分：GTA5 的压缩包几乎总是"一个 MOD + 外面套几层包装目录"
        /// （<c>Grand Theft Auto V/</c>、<c>MOD名 v1.2/</c>），按顶层目录切会把 ScriptHookV 的
        /// <c>bin/</c> 与说明拆成两个包；位置也不能靠通用的锚点推断 —— <c>scripts/</c>、<c>lspdfr/</c>
        /// 不在通用锚点表里，会被当成包装目录剥掉。
        /// 一律定型为插件：mods/ 文件夹的 .rpf 副本按扩展名会被判成"配置"，
        /// 而配置包同目标会被合并只部署一份，不适合整份 rpf。
        ///
        /// 第二期：压缩包里是 OIV（.oiv 文件，或解开的 assembly.xml + content/）就按 OIV 安装；
        /// 带 dlc.rpf 的追加 DLC 放进 mods\update\x64\dlcpacks\ 并附一个"往 dlclist.xml 登记"的档案补丁。
        /// </summary>
        private async Task<List<PackageImportResult>> ImportGta5PackageAsync(
            List<string> keptFiles, string rootDirectory, string archiveName, string sourcePath)
        {
            // 解开的 OIV：assembly.xml 旁边有 content/
            var assembly = keptFiles.FirstOrDefault(f =>
                string.Equals(IOPath.GetFileName(f), OivPackageParser.AssemblyFileName, StringComparison.OrdinalIgnoreCase)
                && Directory.Exists(IOPath.Combine(IOPath.GetDirectoryName(f)!, OivPackageParser.ContentDirectory)));
            if (assembly != null)
                return [await ImportOivDirectoryAsync(IOPath.GetDirectoryName(assembly)!, archiveName, sourcePath)];

            // 压缩包里装着 .oiv
            var oivFiles = keptFiles.Where(f => IOPath.GetExtension(f).Equals(".oiv", StringComparison.OrdinalIgnoreCase)).ToList();
            if (oivFiles.Count > 0)
            {
                var oivResults = new List<PackageImportResult>();
                foreach (var oiv in oivFiles)
                    oivResults.Add(await ImportOivFileAsync(oiv, sourcePath));
                return oivResults;
            }

            var relativeBySource = keptFiles.ToDictionary(
                f => f,
                f => IOPath.GetRelativePath(rootDirectory, f),
                StringComparer.OrdinalIgnoreCase);
            var plan = Gta5ModLayout.Plan(relativeBySource.Values.ToList(), archiveName);
            if (plan.IsRejected)
            {
                _logger.LogInformation("拒收 GTA5 MOD {Name}: {Reason}", archiveName, plan.RejectionReason);
                return [Gta5Rejected(archiveName, UiText.Get(plan.RejectionReason!))];
            }

            var sourceByRelative = relativeBySource.ToDictionary(p => p.Value, p => p.Key, StringComparer.OrdinalIgnoreCase);
            var installPaths = plan.Files.ToDictionary(
                f => sourceByRelative[f.SourceRelativePath], f => f.InstallPath, StringComparer.OrdinalIgnoreCase);
            var files = installPaths.Keys.ToList();
            foreach (var file in keptFiles.Where(f => !installPaths.ContainsKey(f)))
                NoteSkipped(rootDirectory, file, "说明或预览图，不会装进游戏目录");

            _logger.LogInformation("导入 GTA5 MOD {Name}: {Count} 个文件（{Skipped} 个说明/预览不部署），追加 DLC {Dlc}",
                archiveName, files.Count, keptFiles.Count - files.Count, string.Join(", ", plan.DlcPacks));

            var packageName = EnsureUniquePackageKey(archiveName);
            if (plan.DlcPacks.Count == 0)
            {
                return
                [
                    await ImportFilesAsPackageAsync(
                        packageName, files, rootDirectory, sourcePath, targetRootPath: null,
                        keepDirectoryStructure: true, kindOverride: PackageKind.Plugin, targetPaths: installPaths)
                ];
            }

            // 追加 DLC：dlc.rpf 是普通文件；dlclist.xml 的登记做成 update.rpf 的补丁，部署时与其他 MOD 的登记合并
            var patch = new Gta5ArchivePatch { Archive = Gta5ArchivePaths.UpdateArchive };
            patch.Operations.AddRange(plan.DlcPacks.Select(Gta5PatchOperation.AddDlcPack));
            return
            [
                await ImportGta5ComposedPackageAsync(packageName, sourcePath,
                    installPaths.Select(p => (p.Key, p.Value)).ToList(),
                    [(patch, (IReadOnlyDictionary<string, byte[]>)new Dictionary<string, byte[]>())])
            ];
        }

        /// <summary>
        /// GTA5 的单文件导入：压缩包走整包导入；.oiv 按 OIV 安装；dlc.rpf 按追加 DLC（DLC 名取所在文件夹名）；
        /// 替换原版的 .rpf / 松散资源拒收；.asi / .dll 进游戏根，.cs / .vb 脚本进 scripts/。
        /// </summary>
        private async Task<List<PackageImportResult>> ImportGta5FileAsync(string filePath, string? targetRootPath)
        {
            var fileName = IOPath.GetFileName(filePath);
            if (IOPath.GetExtension(filePath).Equals(".oiv", StringComparison.OrdinalIgnoreCase))
                return [await ImportOivFileAsync(filePath, filePath)];

            if (string.Equals(fileName, "dlc.rpf", StringComparison.OrdinalIgnoreCase))
            {
                var packDirectory = IOPath.GetDirectoryName(filePath) ?? string.Empty;
                var root = IOPath.GetDirectoryName(packDirectory) ?? packDirectory;
                var name = IOPath.GetFileName(packDirectory);
                return await ImportGta5PackageAsync([filePath], root, string.IsNullOrEmpty(name) ? "addon" : name, filePath);
            }

            var rejection = Gta5ModLayout.ClassifySingleFileRejection(filePath);
            if (rejection != null)
            {
                _logger.LogInformation("拒收 GTA5 文件 {Path}: {Reason}", filePath, rejection);
                return [Gta5Rejected(fileName, UiText.Get(rejection))];
            }

            var kind = ImportFileKindClassifier.Classify(filePath, EngineConfig.DirectImportExtensions);
            if (kind == ImportFileKind.Compressed)
                return await ImportCompressedAsync(filePath, targetRootPath);

            if (kind == ImportFileKind.NotAMod)
            {
                return
                [
                    new PackageImportResult
                    {
                        Success = false,
                        ErrorMessage = UiText.Interpolate($"“{fileName}”不是 MOD 文件（说明、图片或网页），已跳过")
                    }
                ];
            }

            var directory = IOPath.GetDirectoryName(filePath) ?? string.Empty;
            var packageName = EnsureUniquePackageKey(IOPath.GetFileNameWithoutExtension(filePath));
            var installPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                [filePath] = Gta5ModLayout.ResolveSingleFileInstallPath(filePath),
            };
            return
            [
                await ImportFilesAsPackageAsync(
                    packageName, [filePath], directory, filePath, targetRootPath: null,
                    keepDirectoryStructure: true, kindOverride: PackageKind.Plugin, targetPaths: installPaths)
            ];
        }

        private static PackageImportResult Gta5Rejected(string name, string reason)
            => new() { Success = false, ErrorMessage = UiText.Interpolate($"“{name}”：{reason}") };

        /// <summary>导入 .oiv 文件：解压到临时目录后按 OIV 目录导入。</summary>
        private async Task<PackageImportResult> ImportOivFileAsync(string oivPath, string sourcePath)
        {
            _objectStore.EnsureInitialized();
            var tempDir = IOPath.Combine(_objectStore.RepositoryRoot, ".import-tmp",
                $"{UEModManager.Services.Repository.RepositoryReclaimPlanner.ImportTempDirectoryPrefix}oiv_{Guid.NewGuid():N}");
            try
            {
                Directory.CreateDirectory(tempDir);
                try
                {
                    // .NET 的 ExtractToDirectory 会拒绝解压到目标目录之外的条目（zip-slip）
                    ZipFile.ExtractToDirectory(oivPath, tempDir);
                }
                catch (Exception ex) when (ex is InvalidDataException or IOException)
                {
                    return Gta5Rejected(IOPath.GetFileName(oivPath), UiText.Get("OIV 包不是有效的 zip 文件，可能已损坏"));
                }
                return await ImportOivDirectoryAsync(tempDir, IOPath.GetFileNameWithoutExtension(oivPath), sourcePath);
            }
            finally
            {
                try
                {
                    if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "删除 OIV 临时目录失败，将在下次导入时回收: {Dir}", tempDir);
                }
            }
        }

        /// <summary>
        /// 按 OIV 规范导入（规则见 <see cref="OivPackageParser"/>）：校验全部通过才入库，
        /// 任何一条做不到就整包拒收并列出原因。档案外的文件按重定向后的位置落盘，
        /// 档案内的修改做成补丁，部署时由合成器在 mods 里的副本上应用。
        /// </summary>
        private async Task<PackageImportResult> ImportOivDirectoryAsync(string oivRoot, string fallbackName, string sourcePath)
        {
            var assemblyPath = IOPath.Combine(oivRoot, OivPackageParser.AssemblyFileName);
            if (!File.Exists(assemblyPath))
                return Gta5Rejected(fallbackName, UiText.Get("OIV 包里没有 assembly.xml"));

            var contentRoot = IOPath.Combine(oivRoot, OivPackageParser.ContentDirectory);
            string ContentPath(string source) => PathSanitizer.SafeCombine(contentRoot, source.Replace('/', IOPath.DirectorySeparatorChar));

            var plan = OivPackageParser.Parse(await File.ReadAllTextAsync(assemblyPath), source =>
            {
                try { return File.Exists(ContentPath(source)); }
                catch (ArgumentException) { return false; }
            });
            if (!plan.IsValid)
            {
                _logger.LogInformation("拒收 OIV {Name}: {Errors}", plan.Name, string.Join(" | ", plan.Errors));
                var reasons = string.Join("\n", plan.Errors.Take(8).Select(e => "• " + e));
                if (plan.Errors.Count > 8) reasons += UiText.Interpolate($"\n… 共 {plan.Errors.Count} 处");
                return Gta5Rejected(fallbackName, UiText.Interpolate($"这个 OIV 包有管理器做不到的操作，为避免装一半，整包没有导入：\n{reasons}"));
            }

            var patches = new List<(Gta5ArchivePatch Patch, IReadOnlyDictionary<string, byte[]> Payloads)>();
            foreach (var patch in plan.Patches)
            {
                var payloads = new Dictionary<string, byte[]>(StringComparer.Ordinal);
                foreach (var id in PayloadIds(patch.Operations))
                    payloads[id] = await File.ReadAllBytesAsync(ContentPath(id));
                patches.Add((patch, payloads));
            }

            var displayName = string.IsNullOrWhiteSpace(plan.Name) || plan.Name == "OIV" ? fallbackName : plan.Name;
            var packageName = EnsureUniquePackageKey(PathSanitizer.SanitizeSegment(displayName));
            _logger.LogInformation("导入 OIV {Name}: {Files} 个文件，{Archives} 个档案补丁", displayName, plan.Files.Count, patches.Count);
            return await ImportGta5ComposedPackageAsync(packageName, sourcePath,
                plan.Files.Select(f => (ContentPath(f.Source), f.Target)).ToList(), patches);

            static IEnumerable<string> PayloadIds(IEnumerable<Gta5PatchOperation> operations)
                => operations.SelectMany(op => op.Kind == "archive"
                        ? PayloadIds(op.Operations ?? [])
                        : op.Payload != null ? [op.Payload] : Array.Empty<string>())
                    .Distinct(StringComparer.Ordinal);
        }

        /// <summary>
        /// 入库一个"普通文件 + 档案补丁"的 GTA5 包：补丁存成 <c>&lt;目标&gt;.gta5patch</c>，
        /// Artifact 的目标就是 mods 里的档案（如 <c>mods\update\update.rpf</c>），部署视图据此合成。
        /// </summary>
        private Task<PackageImportResult> ImportGta5ComposedPackageAsync(
            string packageName, string sourcePath,
            IReadOnlyList<(string Source, string Target)> files,
            IReadOnlyList<(Gta5ArchivePatch Patch, IReadOnlyDictionary<string, byte[]> Payloads)> patches)
        {
            return ImportWithCompensationAsync(packageName, async () =>
            {
                var package = new Package
                {
                    PackageKey = packageName,
                    DisplayName = packageName,
                    Kind = PackageKind.Plugin,
                    Tags = new List<string> { DetectCategory(packageName) },
                    HostGameName = _gameConfig.CurrentGameName ?? "Unknown",
                    ImportSourcePath = sourcePath,
                    TargetRootPath = null,
                    PreservesInstallLayout = true,
                };

                long total = 0;
                var hashed = new List<string>();
                foreach (var (source, target) in files)
                {
                    var relative = ArchiveTargetPathResolver.NormalizeGameRelativePath(target);
                    if (string.IsNullOrWhiteSpace(relative)) continue;
                    var (relPath, hash, size) = await StoreAsync(packageName, source, relative);
                    total += size;
                    hashed.Add(source);
                    package.Artifacts.Add(new PackageArtifact
                    {
                        PackageId = package.Id, RelativeSourcePath = relPath, RelativeTargetPath = relative,
                        FileName = IOPath.GetFileName(source), FileSize = size, FileHash = hash,
                        ArtifactType = DetectArtifactType(source),
                    });
                }

                var temp = IOPath.Combine(_objectStore.RepositoryRoot, ".import-tmp",
                    $"{UEModManager.Services.Repository.RepositoryReclaimPlanner.ImportTempDirectoryPrefix}patch_{Guid.NewGuid():N}");
                Directory.CreateDirectory(temp);
                try
                {
                    foreach (var (patch, payloads) in patches)
                    {
                        var target = ArchiveTargetPathResolver.NormalizeGameRelativePath(patch.ModsTarget);
                        var bundle = IOPath.Combine(temp, Guid.NewGuid().ToString("N") + Gta5PatchBundle.Extension);
                        await File.WriteAllBytesAsync(bundle, Gta5PatchBundle.Write(patch, payloads));
                        var (relPath, hash, size) = await StoreAsync(
                            packageName, bundle, target + Gta5PatchBundle.Extension);
                        total += size;
                        hashed.Add(bundle);
                        package.Artifacts.Add(new PackageArtifact
                        {
                            PackageId = package.Id, RelativeSourcePath = relPath, RelativeTargetPath = target,
                            FileName = IOPath.GetFileName(target) + Gta5PatchBundle.Extension, FileSize = size, FileHash = hash,
                            ArtifactType = ArtifactType.PluginFile,
                        });
                    }

                    package.TotalSize = total;
                    if (hashed.Count > 0) package.ContentHash = await ObjectStore.ComputeContentHashAsync(hashed);
                }
                finally
                {
                    try { Directory.Delete(temp, true); } catch (IOException) { }
                }

                if (package.Artifacts.Count == 0)
                    return new PackageImportResult { Success = false, ErrorMessage = UiText.Get("没有可安装的内容") };

                await RegisterAsync(package);
                return new PackageImportResult { Success = true, Package = package };
            });
        }

        private string? ReadModInfo(string path)
        {
            try
            {
                return File.ReadAllText(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "读取 modinfo.ini 失败，改用目录名命名: {Path}", path);
                return null;
            }
        }

        /// <summary>
        /// 导入单个单元（一个 MOD 文件夹的全部文件）。
        /// </summary>
        private async Task ImportUnitAsync(
            IReadOnlyList<string> unitFiles, string rootDirectory, string unitName, string sourcePath,
            string? targetRootPath, HashSet<string> usedPackageNames, List<PackageImportResult> results,
            // RE：这个单元是带 modinfo.ini 的 MOD 根，里面的多个 pak 属于同一个 MOD，不按文件拆包
            bool singleMod = false)
        {
            // 单元根上的说明文件（readme*、说明*、*.txt）不部署：
            // 它们会被原样复制进游戏目录，在 Win64 根下留下"steam属性口令.txt"
            // 这类和游戏毫无关系的文件。
            //
            // 本方法的 unitFiles 是相对**解压根**的，而单元边界就是解压根下的第一段目录
            // （见 ArchiveImportUnitResolver），所以实测 0916.zip 里的
            // 「红色经文金箍棒/steam属性口令.txt」在这里看是低了一层。
            // "是否只有一个顶层目录"区分两种情况：单元被包了一层时（只有 MOD名/）
            // 那层是包装，说明文件其实就在单元根上；而 ue4ss/ 与 b1/ 并列时
            // 那些是真实安装位置，里面的 mods.txt 属于运行时，不能当说明丢掉。
            var topLevelDirectories = unitFiles
                .Select(f => Path.GetRelativePath(rootDirectory, f))
                .Where(p => p.Contains(Path.DirectorySeparatorChar))
                .Select(p => p[..p.IndexOf(Path.DirectorySeparatorChar)])
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            // 只有一个顶层目录、且"低一层是单元根"还不足以判定它是包装：
            // 单元内容直接就是「ue4ss/Mods/…」（用户单独拖入解压后的 UE4SS MOD）时，
            // 那一层是真实安装位置，里面的 mods.txt 不能当说明丢掉。
            // 安装锚点名录是现成的判据 —— 与 ArchiveImportUnitResolver 判断
            // "这一层是包装还是安装位置"用的是同一套词汇。
            var wrapped = topLevelDirectories.Count == 1
                && !ArchiveTargetPathResolver.IsInstallAnchor(topLevelDirectories[0], InstallAnchors);
            // 脚本 MOD 文件夹（X/Scripts/main.lua 的 X）里的 txt 不是说明：enabled.txt 是 UE4SS 的启用标记，
            // 丢了它 MOD 根本不会被加载；points.txt 这类是 MOD 自己的数据。
            var scriptModFolders = InstallLayoutNormalizer.ScriptModFolders(
                unitFiles.Select(f => Path.GetRelativePath(rootDirectory, f)), _gameConfig.CurrentInstallLayoutRules);
            // REFramework 的 reframework_revision.txt 是版本标记，不是说明：
            // 丢掉它就再也判断不出装的是哪一版、要不要更新。
            var attachments = unitFiles
                .Where(f => SharedComponentClassifier.IsAttachment(
                    Path.GetRelativePath(rootDirectory, f), wrapped))
                .Where(f => !InstallLayoutNormalizer.IsInsideAny(Path.GetRelativePath(rootDirectory, f), scriptModFolders))
                .Where(f => !(IsReEngine && string.Equals(Path.GetFileName(f),
                    Loaders.REFrameworkLoader.RevisionFileName, StringComparison.OrdinalIgnoreCase)))
                .ToList();
            if (attachments.Count > 0)
            {
                var dropped = attachments.Sum(f => { try { return new FileInfo(f).Length; } catch (IOException) { return 0L; } });
                _logger.LogInformation("导入 {Unit}: 跳过 {Count} 个说明文件（{Bytes} 字节）",
                    unitName, attachments.Count, dropped);
                foreach (var attachment in attachments)
                    NoteSkipped(rootDirectory, attachment, "说明文件，不会装进游戏目录");
                unitFiles = unitFiles.Except(attachments, StringComparer.OrdinalIgnoreCase).ToList();
                if (unitFiles.Count == 0) return;
            }

            if (IsReEngine)
            {
                await ImportReEngineUnitAsync(unitFiles, rootDirectory, unitName, sourcePath, usedPackageNames, results, singleMod);
                return;
            }

            var modFiles = unitFiles.Where(IsBinaryModFile).ToList();

            if (modFiles.Count == 0)
            {
                // 纯插件/配置（UE4SS / CSharpLoader 型 MOD）：整单元一个包，保留目录结构，
                // 否则插件按约定找不到自己的文件。
                results.Add(await ImportFilesAsPackageAsync(
                    EnsureUniquePackageName(unitName, usedPackageNames), [.. unitFiles],
                    rootDirectory, sourcePath, targetRootPath,
                    keepDirectoryStructure: true, kindOverride: KindForPayload(unitFiles)));
                return;
            }

            var groups = ModFileGrouper.SplitByImportScope(modFiles, rootDirectory)
                .SelectMany(scope => GroupModFilesByPrefix(scope)
                    .Where(g => g.Value.Count > 0)
                    .Select(g => new KeyValuePair<string, List<string>>(g.Key, g.Value)))
                .ToList();

            var index = 1;
            foreach (var group in groups)
            {
                var packageName = DetermineGroupName(group.Value) ?? group.Key ?? $"{unitName}_{index}";
                packageName = EnsureUniquePackageName(packageName, usedPackageNames);

                results.Add(await ImportFilesAsPackageAsync(
                    packageName, group.Value, rootDirectory, sourcePath, targetRootPath));
                index++;
            }

            // 单元内没被任何 MOD 组认领的载荷不能丢：单独成一个保留目录结构的包。
            var claimed = groups.SelectMany(g => g.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var unclaimed = unitFiles.Where(f => !modFiles.Contains(f) && !claimed.Contains(f)).ToList();
            if (unclaimed.Count > 0)
            {
                var packageName = EnsureUniquePackageName(unitName, usedPackageNames);
                _logger.LogInformation("导入 {Unit}: {Count} 个非 MOD 文件单独成包 {Package}",
                    unitName, unclaimed.Count, packageName);
                // 这一包里全是插件/配置载荷，显式定型：按扩展名聚合会因单个 .pak 被判成 Mod，
                // 从而落错部署根（MOD 根而不是游戏根）。
                results.Add(await ImportFilesAsPackageAsync(
                    packageName, unclaimed, rootDirectory, sourcePath, targetRootPath,
                    keepDirectoryStructure: true, kindOverride: KindForPayload(unclaimed)));
            }
        }

        /// <summary>
        /// RE 引擎的一个单元（MOD 根）→ 包。位置全部由 <see cref="ReEngineModLayout.PlanInstall"/> 给出、相对游戏根。
        ///
        /// 一个 MOD 根默认就是一个包：pak、<c>reframework/</c> 脚本、<c>natives/</c> 资源一起启用一起禁用。
        /// Fluffy 格式的 MOD 这三样常常缺一不可（脚本负责切换 pak 里的模型），旧实现拆成
        /// "pak 一个包 + 其余一个包"，玩家只开一个就是坏的。
        /// 只有"没有 modinfo.ini、根上平铺了多个有自己名字的 pak"才按合集处理：每个 pak 一个包，
        /// 其余文件（连同补丁式 pak）归到以单元命名的包里。补丁式 pak 不能按文件拆 ——
        /// <c>re_chunk_000.pak.patch_001.pak</c> 这种名字认不出谁是谁，一个 MOD 也常带好几个。
        /// </summary>
        private async Task ImportReEngineUnitAsync(
            IReadOnlyList<string> unitFiles, string rootDirectory, string unitName, string sourcePath,
            HashSet<string> usedPackageNames, List<PackageImportResult> results, bool singleMod)
        {
            var namedPaks = unitFiles
                .Where(f => IsBinaryModFile(f) && !ReEngineModLayout.IsPatchStylePakName(f))
                .ToList();

            var groups = new List<(string Name, List<string> Files)>();
            if (!singleMod && namedPaks.Count > 1)
            {
                groups.AddRange(namedPaks.Select(p => (IOPath.GetFileNameWithoutExtension(p), new List<string> { p })));
                var rest = unitFiles.Except(namedPaks, StringComparer.OrdinalIgnoreCase).ToList();
                if (rest.Count > 0) groups.Add((unitName, rest));
            }
            else
            {
                groups.Add((unitName, unitFiles.ToList()));
            }

            foreach (var (name, files) in groups)
            {
                var relative = files.ToDictionary(
                    f => f, f => Path.GetRelativePath(rootDirectory, f), StringComparer.OrdinalIgnoreCase);
                // 包名先定下来：pak 的目录 pak_mods/<包名>/ 用的是唯一化之后的名字
                var packageName = EnsureUniquePackageName(name, usedPackageNames);
                var plan = ReEngineModLayout.PlanInstall(files.Select(f => relative[f]), packageName);

                var targets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var file in files)
                {
                    if (plan.TryGetValue(relative[file], out var target)) targets[file] = target;
                    else NoteSkipped(rootDirectory, file, "MOD 信息或预览图，不会装进游戏目录");
                }
                if (targets.Count == 0)
                {
                    usedPackageNames.Remove(packageName);
                    continue;
                }

                var hasPak = targets.Values.Any(t => t.StartsWith(
                    ReEngineModLayout.PakModsDirectory + IOPath.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
                results.Add(await ImportFilesAsPackageAsync(
                    packageName, [.. targets.Keys], rootDirectory, sourcePath,
                    kindOverride: hasPak ? PackageKind.Mod : KindForPayload([.. targets.Values]),
                    targetPaths: targets));
            }
        }

        /// <summary>
        /// 游戏根布局的游戏（上古卷轴5、赛博朋克2077）：整个输入就是一个 MOD，
        /// 每个文件按 <see cref="RootLayoutImportPlanner"/> 算出相对游戏根的位置。
        /// 带安装向导（FOMOD）或 REDmod 的输入整体拒绝：选项决定装哪些文件，全装进去比不装更糟。
        /// </summary>
        private async Task ImportRootLayoutAsync(
            IReadOnlyList<string> files, string rootDirectory, string name, string sourcePath,
            RootLayoutRules layout, List<PackageImportResult> results)
        {
            var plan = RootLayoutImportPlanner.Plan(
                files.Select(f => IOPath.GetRelativePath(rootDirectory, f)).ToList(), layout);

            if (plan.Refusal != RootLayoutRefusal.None)
            {
                _logger.LogWarning("导入 {Name} 被拒绝: {Reason}，跳过 {Skipped} 个文件", name, plan.Refusal, plan.Skipped.Count);
                results.Add(new PackageImportResult
                {
                    Success = false,
                    ErrorMessage = plan.Refusal switch
                    {
                        RootLayoutRefusal.FomodInstaller => UiText.Interpolate(
                            $"“{name}”带安装向导（FOMOD），测试版还不支持。请到 MOD 页面下载手动安装版本，或解压后只把需要的选项文件夹拖进来。"),
                        RootLayoutRefusal.RedMod => UiText.Interpolate(
                            $"“{name}”是 REDmod 格式，测试版还不支持。请下载这个 MOD 的普通版本（不带 REDmod 的）。"),
                        _ => UiText.Interpolate($"“{name}”里没有认出能放进游戏的文件。"),
                    }
                });
                return;
            }

            if (plan.Skipped.Count > 0)
            {
                _logger.LogInformation("导入 {Name}: 跳过 {Count} 个不属于游戏的文件，例如 {Examples}",
                    name, plan.Skipped.Count, string.Join(", ", plan.Skipped.Take(5)));
            }

            var targets = plan.Files.ToDictionary(
                f => IOPath.Combine(rootDirectory, f.SourceRelativePath), f => f.TargetRelativePath,
                StringComparer.OrdinalIgnoreCase);
            results.Add(await ImportFilesAsPackageAsync(
                EnsureUniquePackageKey(name), [.. targets.Keys], rootDirectory, sourcePath,
                kindOverride: plan.Kind, targetPaths: targets));
        }

        /// <summary>非 MOD 载荷的包类型，规则见 <see cref="PackageKindDetector.ClassifyPayload"/>。</summary>
        /// <remarks>
        /// RE 引擎的 natives / reframework 载荷归为插件：它们由 REFramework 加载，
        /// 按扩展名会被判成"配置"（.tex/.mesh 不是插件扩展名），玩家看到一套服装标着"配置"会困惑。
        /// 部署方式两者一样（保留安装布局、落在游戏根）。
        /// </remarks>
        private PackageKind KindForPayload(IReadOnlyList<string> files)
            => IsReEngine && files.Any(f => f.Split(IOPath.DirectorySeparatorChar, IOPath.AltDirectorySeparatorChar)
                   .Any(seg => seg.Equals(ReEngineModLayout.NativesDirectory, StringComparison.OrdinalIgnoreCase)
                               || seg.Equals(ReEngineModLayout.REFrameworkDirectory, StringComparison.OrdinalIgnoreCase)))
                ? PackageKind.Plugin
                : PackageKindDetector.ClassifyPayload(files);

        // ─── 类型检测 ───

        /// <summary>
        /// 根据文件扩展名检测包类型。
        /// </summary>
        public static PackageKind DetectPackageKind(string filePath)
            => PackageKindDetector.DetectByExtension(filePath);

        /// <summary>
        /// 根据多个文件检测包类型。
        /// </summary>
        public static PackageKind DetectPackageKindFromFiles(IEnumerable<string> files)
            => PackageKindDetector.AggregateFromFiles(files);

        private ArtifactType DetectArtifactType(string filePath)
            => ArtifactTypeDetector.DetectForImport(filePath, EngineConfig.ModFileExtensions);

        private static ArtifactType KindToArtifactType(PackageKind kind)
            => PackageKindDetector.KindToArtifactType(kind);

        // ─── 分类检测 ───

        /// <summary>
        /// 根据名称智能推测分类。委托 Core 的 ModCategoryClassifier。
        /// </summary>
        public static string DetectCategory(string name)
            => ModCategoryClassifier.Classify(name);

        // ─── 解压缩（委托 ArchiveExtractor） ───
        private static void CleanupArchives(string directory)
            => ArchiveExtractor.CleanupArchives(directory);

        // ─── 文件分组（委托 Core ModFileGrouper） ───

        private Dictionary<string, List<string>> GroupModFilesByPrefix(List<string> modFiles)
        {
            var grouped = ModFileGrouper.GroupByBaseName(modFiles);

            // 剑星 CNS 模式：外观 .pak 与 CNS 配置 .json 文件名不同源
            // （DekCNS-Nier2B.json 配 Nier2B_P.pak），按基础名分组会拆成两个包，
            // 用户只启用其中一个则配置不生效。这里把它们合回一个包。
            if (_gameConfig.CurrentGameType == GameType.StellarBladeCNS)
                grouped = CnsGroupMerger.Merge(grouped);

            return grouped.ToDictionary(
                kv => kv.Key,
                kv => kv.Value,
                StringComparer.OrdinalIgnoreCase);
        }

        private string? DetermineGroupName(List<string> groupFiles)
            => ModFileGrouper.SelectGroupName(groupFiles, EngineConfig.GroupPriorityExtensions);

        private string EnsureUniquePackageName(string packageName, HashSet<string> usedPackageNames)
        {
            var uniqueName = packageName;
            var suffix = 1;
            while (IsPackageKeyTaken(uniqueName) || usedPackageNames.Contains(uniqueName))
            {
                suffix++;
                uniqueName = $"{packageName}_{suffix}";
            }

            usedPackageNames.Add(uniqueName);
            return uniqueName;
        }

        /// <summary>
        /// 包键是否已被占用：索引里有记录，**或**磁盘上已有同名目录。
        ///
        /// 只查索引不够：导入中途失败会留下"有 files/、无 manifest、无索引"的孤儿目录，
        /// 复用该键会让 StoreFileAsync 的 File.Copy(overwrite:true) 把残留文件混进新包。
        /// 另外仓库根是跨游戏共享的，而索引是按游戏分的，只查索引还会撞上别的游戏的包目录。
        /// </summary>
        private bool IsPackageKeyTaken(string packageKey)
            => _repository.Exists(packageKey) || _objectStore.PackageDirectoryExists(packageKey)
               || Session?.ReservedKeys.Contains(packageKey) == true;

        /// <summary>
        /// 用序号后缀避开已被占用的包键。
        ///
        /// 取 _2、_3… 而不是时间戳：用户看到的包名是"红色经文金箍棒_2"这种，
        /// 一眼能对上"这是同一款 MOD 的第二份"；时间戳后缀
        /// （…_20260922_143012）只会让人以为是另一个 MOD。
        /// </summary>
        private string EnsureUniquePackageKey(string packageKey)
        {
            if (!IsPackageKeyTaken(packageKey)) return packageKey;

            var suffix = 2;
            var candidate = $"{packageKey}_{suffix}";
            while (IsPackageKeyTaken(candidate))
                candidate = $"{packageKey}_{++suffix}";

            return candidate;
        }

        /// <summary>
        /// 包装一次"逐文件落盘 → 注册"的导入，失败时补偿删除本次创建的包目录。
        ///
        /// 不补偿的话，磁盘上会留下没有 manifest、没有索引记录的孤儿目录：
        /// ObjectStore 没有任何启动期 GC，CheckIntegrityAsync 又只从索引出发查，
        /// 这些目录既不会被发现也不会被回收，只会在下次同名导入时把残留文件混进新包。
        /// </summary>
        private async Task<PackageImportResult> ImportWithCompensationAsync(
            string packageKey, Func<Task<PackageImportResult>> importAsync)
        {
            var directoryPreexisted = _objectStore.PackageDirectoryExists(packageKey);

            try
            {
                return await importAsync();
            }
            catch (Exception ex)
            {
                // 重复内容不算错误：这是导入入口的主动拦截，日志按 Information 记，
                // 失败消息原样带给用户（"仓库已有相同内容的 MOD：xxx"）。
                if (ex is DuplicateModContentException duplicate)
                {
                    _logger.LogInformation("导入 {Package}: 仓库已有相同内容的 {Existing}，取消导入",
                        packageKey, duplicate.ExistingDisplayName);
                }
                else
                {
                    _logger.LogError(ex, "导入失败: {Package}", packageKey);
                }
                CleanupPartialImport(packageKey, directoryPreexisted);
                return new PackageImportResult { Success = false, ErrorMessage = ex.Message };
            }
        }

        /// <summary>
        /// 仓库里是否已有"内容完全相同"的包。
        ///
        /// 用**逐文件哈希的多重集**判定，不用 <see cref="Package.ContentHash"/>：
        /// 那个哈希把 <c>RelativeSourcePath</c> 也算进去，同一个 MOD 换个文件夹名导入
        /// 就会算出不同的值，拿它去重等于没去重。
        ///
        /// 只对**文件完全一致**的 MOD 判重：真·重复 MOD（红色经文金箍棒 / _2）文件数
        /// 相同、逐个哈希相同。凡是文件集合或数量不同的，一个都不拦 —— 两个各带一份
        /// 相同 dwmapi.dll 的插件 MOD 内容并不相同（判重在调用方已限定 Kind == Mod，
        /// 插件的代理 DLL 由共享组件裁决处理）；压缩包里夹了一篇导入说明
        /// （说明与事项.txt）的 MOD，除了那篇说明外完全一致，也不该被当成重复。
        /// </summary>
        private Package? FindDuplicateModByContent(IReadOnlyList<PackageArtifact> artifacts, string packageKey)
        {
            var own = artifacts.Select(a => a.FileHash).OrderBy(h => h, StringComparer.Ordinal).ToList();
            if (own.Count == 0) return null;

            var candidates = Session?.DryRun == true
                ? _repository.GetAllPackages().Concat(Session.Registered)
                : _repository.GetAllPackages();
            foreach (var candidate in candidates)
            {
                if (string.Equals(candidate.PackageKey, packageKey, StringComparison.OrdinalIgnoreCase)) continue;
                if (candidate.PackageKey.StartsWith(packageKey + "_", StringComparison.OrdinalIgnoreCase)) continue;
                if (candidate.Artifacts.Count != own.Count) continue;

                var theirs = candidate.Artifacts.Select(a => a.FileHash)
                    .OrderBy(h => h, StringComparer.Ordinal).ToList();
                if (own.SequenceEqual(theirs, StringComparer.OrdinalIgnoreCase))
                {
                    _logger.LogInformation("导入 {Package}: 与 {Existing} 内容完全相同", packageKey, candidate.PackageKey);
                    return candidate;
                }
            }

            return null;
        }

        /// <summary>只删本次导入自己创建、且最终没能登记成功的包目录。</summary>
        private void CleanupPartialImport(string packageKey, bool directoryPreexisted)
        {
            if (Session?.DryRun == true) return; // 试运行没写过仓库

            if (_repository.Exists(packageKey))
            {
                // 已经进了索引，说明失败发生在注册之后（如事件回调）：删目录只会制造索引与磁盘不一致
                _logger.LogWarning("包 {Package} 已登记在索引中，跳过残留清理", packageKey);
                return;
            }

            if (directoryPreexisted)
            {
                // 目录在本次导入前就存在，可能是别的包/别的游戏的数据，不能替用户做主删除
                _logger.LogWarning("包目录 {Package} 在本次导入前已存在，跳过残留清理", packageKey);
                return;
            }

            if (_objectStore.DeletePackage(packageKey))
                _logger.LogInformation("已清理导入失败残留的包目录: {Package}", packageKey);
        }

        // ─── 辅助方法 ───

        /// <summary>
        /// 当前引擎为这个扩展名声明的松散载荷安装根（相对游戏根）；没有则 null。
        ///
        /// 引擎档案里一律用 '/' 写（与文档、压缩包内的路径一致），这里换成本平台分隔符，
        /// 免得拼出来的目标路径一半 '/' 一半 '\'。
        /// </summary>
        private string? LoosePayloadRootFor(string filePath)
        {
            var ext = IOPath.GetExtension(filePath).ToLowerInvariant();
            return EngineConfig.LoosePayloadRoots.TryGetValue(ext, out var root)
                   && !string.IsNullOrWhiteSpace(root)
                ? root.Replace(IOPath.AltDirectorySeparatorChar, IOPath.DirectorySeparatorChar)
                : null;
        }

        /// <summary>
        /// 是否为"主 MOD 载荷"：当前引擎从 MOD 目录加载的容器（见 <see cref="EngineProfile.BinaryModExtensions"/>）。
        ///
        /// 以前写死 .pak/.ucas/.utoc：杀戮尖塔2 的 .pck、暗黑4 的 .mpq 装在压缩包里时被当成
        /// 插件/配置装进游戏根，而同一个文件直接拖进来却按 MOD 进 MOD 目录。
        /// 刻意不看引擎的 ModFileExtensions：它含 <c>.json</c>，
        /// 用它做分流会把 UE4SS 的 mods.json 当 MOD 处理，并让同包的 .lua/.dll 变成
        /// 无人认领的孤儿文件而被静默丢弃。
        /// </summary>
        private bool IsBinaryModFile(string filePath)
            => EngineConfig.BinaryModExtensions.Contains(IOPath.GetExtension(filePath).ToLowerInvariant());

        private static string? FindPreviewInDirectory(string directory)
        {
            if (!Directory.Exists(directory)) return null;
            var files = Directory.EnumerateFiles(directory, "*.*", SearchOption.TopDirectoryOnly);
            return PreviewImageSelector.Select(files);
        }

        /// <summary>
        /// 存预览图，失败只记 Warning 并返回 null。
        ///
        /// <see cref="ObjectStore.StorePreviewImage"/> 现在会把写失败抛出来，但在导入路径上
        /// 不能让它中止整包导入：MOD 文件本体可能已经全部落盘，为了一张缩略图回滚
        /// 是拿主要功能给次要功能陪葬。包会以"没有预览图"的形态正常入库。
        /// </summary>
        private string? TryStorePreviewImage(string packageKey, string sourceImagePath)
        {
            try
            {
                if (Session?.DryRun == true) return null;
                return _objectStore.StorePreviewImage(packageKey, sourceImagePath);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "存储预览图失败，包将以无预览图的形态导入: {Package}", packageKey);
                return null;
            }
        }
    }
}
