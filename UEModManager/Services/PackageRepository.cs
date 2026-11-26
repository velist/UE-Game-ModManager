using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using UEModManager.Localization;
using UEModManager.Models;
using UEModManager.Services.Persistence;
using UEModManager.Services.Repository;
using UEModManager.Services.Security;

namespace UEModManager.Services
{
    public sealed record DuplicateMergeResult(
        int GroupCount,
        int DeletedCount,
        IReadOnlyList<string> Skipped);

    /// <summary>
    /// 包仓库管理服务。
    /// 管理 Package 的全生命周期：注册、查询、更新、删除、引用计数。
    /// 数据索引存储在 Data/{gameName}_packages.json，文件存储在 ObjectStore。
    ///
    /// 并发模型与 <see cref="ProfileService"/> 一致：写操作由 <see cref="_gate"/> 串行化、
    /// 结构性修改走 swap-on-write、事件在出锁后触发。详见 ProfileService 的类注释。
    /// </summary>
    public class PackageRepository : IPackageQuery
    {
        private readonly ILogger<PackageRepository> _logger;
        private readonly ObjectStore _objectStore;
        private readonly string _dataDirectory;
        private string _currentGame = string.Empty;

        /// <summary>串行化"改内存 + 落盘"。SemaphoreSlim 不可重入，锁内只能调 *Locked 方法。</summary>
        private readonly SemaphoreSlim _gate = new(1, 1);

        /// <summary>包索引。**只整体替换，不原地增删**，使无锁读取方的枚举始终安全。</summary>
        private List<Package> _packages = new();

        /// <summary>
        /// 内存里的索引比磁盘上的新：有改动还没写下去（改了内存之后写 manifest 或保存索引失败——
        /// 见 <see cref="SaveIndexAsync"/>，失败时不回滚内存）。改内存时置位，索引保存成功才清。
        /// 受 <see cref="_gate"/> 保护。<see cref="ReloadIndexAsync"/> 据此拒绝用磁盘上的旧内容覆盖内存。
        /// </summary>
        private bool _unsavedIndexChanges;

        /// <summary>当包列表发生变化时触发。</summary>
        public event Action? PackagesChanged;

        public PackageRepository(ILogger<PackageRepository> logger, ObjectStore objectStore)
            : this(logger, objectStore, Infrastructure.AppPaths.DataDirectory)
        {
        }

        /// <summary>
        /// 指定索引目录的构造函数（测试用）。DI 走上面的双参数构造函数——
        /// 容器无法解析 string，不会误选此重载。理由同 <see cref="OverwriteStore"/>：
        /// 索引目录归口 AppPaths 之后，测试若不注入位置就会写进开发者真实的 %LOCALAPPDATA%。
        /// </summary>
        public PackageRepository(ILogger<PackageRepository> logger, ObjectStore objectStore, string dataDirectory)
        {
            _logger = logger;
            _objectStore = objectStore;
            _dataDirectory = dataDirectory;
        }

        /// <summary>ObjectStore 实例。</summary>
        public ObjectStore Store => _objectStore;

        /// <summary>
        /// 包索引现在是为哪个游戏加载的；还没加载过时为空串。
        /// 「磁盘核对」据此确认手里的包清单确实是当前游戏的——加载中途出错时，这里会停在上一个游戏。
        /// </summary>
        public string CurrentGameName => _currentGame;

        // ─── 初始化 ───

        /// <summary>
        /// 设置当前游戏并加载包索引。
        /// </summary>
        public async Task SetCurrentGameAsync(string gameName)
        {
            var libraryReachable = true;
            try
            {
                _objectStore.EnsureInitialized();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                           or NotSupportedException or ArgumentException)
            {
                // MOD 库的位置访问不到（移动硬盘没插、网络盘掉线、盘符变了）。包索引不在那里，照样要加载。
                // 以前在这里把异常抛出去，整个初始化静默中断：列表是空的、没有任何提示，把硬盘接好也得重启
                // 管理器才看得到 MOD；切换游戏时还会留下"方案是新游戏的、包索引是旧游戏的"这种半截状态。
                // 现在列表照常显示，"文件访问不到"由「刷新」和部署时的报错如实告诉玩家。
                libraryReachable = false;
                _logger.LogWarning(ex, "MOD 库的位置访问不到，仍然加载包索引: {Root}", _objectStore.RepositoryRoot);
            }

            if (!Directory.Exists(_dataDirectory))
                Directory.CreateDirectory(_dataDirectory);

            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                var loaded = await LoadIndexAsync(GetIndexPath(gameName)).ConfigureAwait(false);
                // 库访问不到时不去找预览图：一张都找不到，而掉线的网络盘上每探一次都要等超时
                if (libraryReachable) RestorePreviewImagePaths(loaded);

                // 游戏名和包清单一起换，中间不留任何会抛异常的步骤。只换了名字、清单还是上一个游戏的话，
                // 之后任何一次保存都会把上一个游戏的包写进这个游戏的索引文件，
                // 「磁盘核对」也会把这份对不上号的清单当成当前游戏的。
                _currentGame = gameName;
                _packages = loaded;
                _unsavedIndexChanges = false;
                _logger.LogInformation("已加载 {Game} 的包索引: {Count} 个", gameName, loaded.Count);
            }
            finally { _gate.Release(); }
        }

        /// <summary>
        /// 重新从磁盘读当前游戏的包索引，换掉内存里的那一份。
        ///
        /// <para>
        /// 平时用不着：每次改动都是"改内存 + 立刻落盘"，两边本来就一致。留给「刷新」用——
        /// 玩家点刷新就是在说"别信你记着的，去看磁盘"，索引文件被别的实例或手工恢复改过时也能跟上。
        /// </para>
        ///
        /// <para>
        /// <b>读不出来就保持原样</b>，这一点与启动时的 <see cref="LoadIndexAsync"/> 相反：
        /// 启动时读不出来只能从空列表开始；而这里内存里已经有一份好的，
        /// 换成空列表等于把所有 MOD 从界面上抹掉，下一次保存还会把空列表写回磁盘。
        /// 内存里有<b>还没写下去的改动</b>（上一次保存失败）时同样不读——那份改动只存在于内存，
        /// 读回旧文件会把它丢掉，而仓库里对应的文件已经真实存在了。
        /// </para>
        /// </summary>
        /// <returns>true = 已换成磁盘上的内容；false = 保持内存里的不变。</returns>
        public async Task<bool> ReloadIndexAsync()
        {
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (string.IsNullOrEmpty(_currentGame)) return false;
                if (_unsavedIndexChanges)
                {
                    _logger.LogWarning("包索引有尚未写入磁盘的改动，本次不重新读取");
                    return false;
                }

                var path = GetIndexPath();
                if (!File.Exists(path)) return false;

                List<Package> loaded;
                try
                {
                    var json = await File.ReadAllTextAsync(path).ConfigureAwait(false);
                    loaded = JsonSerializer.Deserialize<List<Package>>(json)
                        ?? throw new InvalidDataException("包索引内容为空");
                    // 文件能解析、里面却有空记录：同样算读不出来。换进内存的话，所有遍历包清单的地方都会崩
                    if (loaded.Any(package => package == null))
                        throw new InvalidDataException("包索引里有空记录");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
                {
                    _logger.LogWarning(ex, "重新读取包索引失败，继续使用内存里的索引: {Path}", path);
                    return false;
                }

                // 库访问不到时不去找预览图（理由同 SetCurrentGameAsync）
                if (Directory.Exists(_objectStore.RepositoryRoot)) RestorePreviewImagePaths(loaded);
                _packages = loaded;
                _logger.LogInformation("已重新读取 {Game} 的包索引: {Count} 个", _currentGame, loaded.Count);
            }
            finally { _gate.Release(); }

            PackagesChanged?.Invoke();
            return true;
        }

        /// <summary>
        /// 索引里记的预览图路径失效时，改指向仓库里实际存在的那一张（只改内存）。
        /// 某个包的目录列不出来（没权限、包键不合法）只跳过它：一张预览图不值得让整个索引加载失败。
        /// </summary>
        private void RestorePreviewImagePaths(List<Package> packages)
        {
            foreach (var pkg in packages)
            {
                try
                {
                    if (string.IsNullOrEmpty(pkg.PreviewImagePath) || !File.Exists(pkg.PreviewImagePath))
                    {
                        var preview = _objectStore.GetPreviewImagePath(pkg.PackageKey);
                        if (preview != null)
                            pkg.PreviewImagePath = preview;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    _logger.LogWarning(ex, "恢复预览图路径失败，跳过: {Key}", pkg.PackageKey);
                }
            }
        }

        // ─── 查询 ───

        /// <summary>获取所有包。</summary>
        public IReadOnlyList<Package> GetAllPackages() => _packages.AsReadOnly();

        /// <summary>按 PackageKey 获取包。</summary>
        public Package? GetByKey(string packageKey)
            => FindByKey(packageKey);

        /// <summary>
        /// 无锁按 key 查找。读一次字段引用再查（写入方走 swap-on-write，不会原地增删）。
        /// 锁内代码也用它——它不抢锁，因此不会自锁。
        /// </summary>
        private Package? FindByKey(string packageKey)
            => _packages.FirstOrDefault(p => p.PackageKey.Equals(packageKey, StringComparison.OrdinalIgnoreCase));

        /// <summary>按 ID 获取包。</summary>
        public Package? GetById(Guid id) => _packages.FirstOrDefault(p => p.Id == id);

        /// <summary>按类型过滤。</summary>
        public IReadOnlyList<Package> GetByKind(PackageKind kind)
            => _packages.Where(p => p.Kind == kind).ToList().AsReadOnly();

        /// <summary>搜索包（名称/标签）。</summary>
        public IReadOnlyList<Package> Search(string query)
        {
            if (string.IsNullOrWhiteSpace(query)) return _packages.AsReadOnly();
            var q = query.Trim().ToLower();
            return _packages.Where(p =>
                p.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                p.PackageKey.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                p.Tags.Any(t => t.Contains(q, StringComparison.OrdinalIgnoreCase))
            ).ToList().AsReadOnly();
        }

        /// <summary>包是否存在。</summary>
        public bool Exists(string packageKey) => GetByKey(packageKey) != null;

        // ─── 注册/添加 ───

        /// <summary>
        /// 注册一个新包到仓库。
        /// 同时写 manifest 和索引。
        /// </summary>
        public async Task<Package> RegisterPackageAsync(Package package)
        {
            Package result;

            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                // 检查重复。注意：不能在锁内调 UpdatePackageAsync（它自己也要抢锁），
                // 走 *Locked 版本。
                var existing = FindByKey(package.PackageKey);
                if (existing != null)
                {
                    _logger.LogWarning("包已存在，更新: {Key}", package.PackageKey);
                    result = await UpdatePackageLockedAsync(existing, package).ConfigureAwait(false);
                }
                else
                {
                    _packages = [.. _packages, package];
                    // 从这一刻起内存比磁盘新：下面写 manifest 就可能失败，不必等到保存索引那一步
                    _unsavedIndexChanges = true;
                    await WriteManifestAsync(package).ConfigureAwait(false);
                    await SaveIndexAsync().ConfigureAwait(false);
                    _logger.LogInformation("包已注册: {Key} ({Kind})", package.PackageKey, package.Kind);
                    result = package;
                }
            }
            finally { _gate.Release(); }

            PackagesChanged?.Invoke();
            return result;
        }

        /// <summary>
        /// 用修正过的包替换同键的旧包（制品的安装位置、包类型都可能变），重写 manifest 与索引。
        ///
        /// <see cref="UpdatePackageAsync"/> 只合并名称、备注这类元数据；修复装错位置的旧包要改的是
        /// <see cref="Package.Artifacts"/> 与 <see cref="Package.Kind"/>，后者是 init-only，只能整包替换。
        /// 仓库里的文件不动。
        /// </summary>
        public async Task ReplacePackageAsync(Package replacement)
        {
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                var existing = FindByKey(replacement.PackageKey)
                    ?? throw new InvalidOperationException($"包不存在: {replacement.PackageKey}");
                var previous = _packages;
                replacement.LastModified = DateTime.Now;
                _packages = _packages.Select(p => ReferenceEquals(p, existing) ? replacement : p).ToList();
                try
                {
                    await WriteManifestAsync(replacement).ConfigureAwait(false);
                    await SaveIndexAsync().ConfigureAwait(false);
                }
                catch
                {
                    _packages = previous;
                    throw;
                }
            }
            finally { _gate.Release(); }

            PackagesChanged?.Invoke();
        }

        // ─── 更新 ───

        /// <summary>
        /// 更新包的元数据（名称、备注、标签、预览图）。
        /// </summary>
        public async Task<Package> UpdatePackageAsync(Package updated)
        {
            Package existing;

            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                var found = FindByKey(updated.PackageKey)
                    ?? throw new InvalidOperationException($"包不存在: {updated.PackageKey}");
                existing = await UpdatePackageLockedAsync(found, updated).ConfigureAwait(false);
            }
            finally { _gate.Release(); }

            PackagesChanged?.Invoke();
            return existing;
        }

        /// <summary>把 <paramref name="updated"/> 的元数据合并进 <paramref name="existing"/>。调用方必须已持有 <see cref="_gate"/>。</summary>
        private async Task<Package> UpdatePackageLockedAsync(Package existing, Package updated)
        {
            // 内存先改，manifest 与索引后写：中间任何一步失败，内存都比磁盘新
            _unsavedIndexChanges = true;
            existing.DisplayName = updated.DisplayName;
            existing.Note = updated.Note;
            existing.Tags = new List<string>(updated.Tags);
            existing.PreviewImagePath = updated.PreviewImagePath;
            existing.PluginTargetPath = updated.PluginTargetPath;
            existing.LastModified = DateTime.Now;

            await WriteManifestAsync(existing).ConfigureAwait(false);
            await SaveIndexAsync().ConfigureAwait(false);
            return existing;
        }

        /// <summary>
        /// 更新包的预览图。返回落盘后的路径；包不在索引中时返回 null。
        /// 预览图或索引写失败会上抛——这是用户显式发起的操作，必须看得见失败。
        /// </summary>
        public async Task<string?> UpdatePreviewImageAsync(string packageKey, string imagePath)
        {
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                var package = FindByKey(packageKey);
                if (package == null) return null;

                var storedPath = _objectStore.StorePreviewImage(packageKey, imagePath);
                package.PreviewImagePath = storedPath;
                package.LastModified = DateTime.Now;
                await SaveIndexAsync().ConfigureAwait(false);
                return storedPath;
            }
            finally { _gate.Release(); }
        }

        /// <summary>
        /// 按索引里的记录重写一个包的 manifest.json。包不在索引里时返回 false。
        ///
        /// 给「从游戏目录找回」用：玩家把仓库里的包文件夹整个删掉时 manifest 跟着没了，
        /// 文件找回来之后要把它补上——没有 manifest 的包目录会被完整性检查当成导入残留。
        /// </summary>
        public async Task<bool> RewriteManifestAsync(string packageKey)
        {
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                var package = FindByKey(packageKey);
                if (package == null) return false;

                await WriteManifestAsync(package).ConfigureAwait(false);
                return true;
            }
            finally { _gate.Release(); }
        }

        // ─── 删除 ───

        /// <summary>
        /// MOD 库的位置访问不到时抛 <see cref="IOException"/>，说明为什么没有删除这个包。
        ///
        /// <see cref="DeletePackageAsync(string, IEnumerable{InstanceProfile}?, bool)"/> 自己会查；
        /// 删除之前还要先做别的事的调用方（先把它从游戏目录撤掉）应当一开始就调一次，
        /// 免得撤完才发现记录删不了，留下"删了一半"。
        /// </summary>
        public void ThrowIfLibraryUnreachable(Package package)
        {
            ArgumentNullException.ThrowIfNull(package);
            if (Directory.Exists(_objectStore.RepositoryRoot)) return;

            var name = string.IsNullOrWhiteSpace(package.DisplayName) ? package.PackageKey : package.DisplayName;
            throw new IOException(UiText.Interpolate(
                $"MOD 库的位置现在访问不到，所以没有删除「{name}」，它的记录也没有改动。请先让 MOD 库恢复可用（接好移动硬盘或网络盘）再试：{_objectStore.RepositoryRoot}"));
        }

        /// <summary>
        /// 计算给定 packageKey 在所有 Profile 中的引用情况，并产生删除决策。
        /// 不做任何 IO；调用方根据返回的 Plan 决定是否调用 <see cref="DeletePackageAsync"/>。
        /// </summary>
        public PackageDeletionPlan PlanDeletion(
            string packageKey,
            IEnumerable<InstanceProfile> allProfiles)
        {
            var report = PackageReferenceCounter.Count(packageKey, allProfiles);
            return PackageDeletionPlanner.Plan(report);
        }

        /// <summary>
        /// 从仓库中删除包（索引 + 仓库文件）。
        ///
        /// ⚠ 必须先调用 <see cref="PlanDeletion"/> 检查引用情况！
        /// 默认拒绝删除仍被任何 Profile 引用的包；通过 <paramref name="force"/> 可强制覆盖，
        /// 但调用方需确保已先回滚相关 Profile 的部署文件。
        /// </summary>
        /// <param name="packageKey">要删除的包标识。</param>
        /// <param name="allProfiles">所有 Profile（用于引用计数）。传 null 表示跳过检查（仅供测试）。</param>
        /// <param name="force">true = 即使被引用也强制删除（必须先自行回滚部署）。</param>
        /// <returns>(成功否, 决策详情)。Decision=ActivelyDeployed 且 force=false 时返回 (false, plan)。</returns>
        /// <exception cref="IOException">仓库文件删不掉（被占用/权限不足），或 MOD 库的位置访问不到。此时索引未被改动。</exception>
        public async Task<(bool Success, PackageDeletionPlan? Plan)> DeletePackageAsync(
            string packageKey,
            IEnumerable<InstanceProfile>? allProfiles,
            bool force = false)
        {
            // 引用计数在锁外算：它只读传入的 profiles，不碰本服务状态，
            // 而且 allProfiles 可能是 ProfileService 的实时视图，锁内枚举没有必要。
            var profileSnapshot = allProfiles?.ToList();

            PackageDeletionPlan? plan = null;
            bool deleted;

            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                var package = FindByKey(packageKey);
                if (package == null) return (false, null);

                if (profileSnapshot != null)
                {
                    plan = PlanDeletion(packageKey, profileSnapshot);
                    if (plan.RequiresUserConfirmation && !force)
                    {
                        _logger.LogWarning(
                            "[PackageRepo] 拒绝删除 {Key}: {Decision} — {Explanation}",
                            packageKey, plan.Decision, plan.Explanation);
                        return (false, plan);
                    }
                }

                // MOD 库的位置访问不到（移动硬盘没插、网络盘掉线）时不删。这时包目录"不存在"只是因为看不见它：
                // ObjectStore.DeletePackage 会当成"没什么可删"返回成功，接着索引里的记录被抹掉——
                // 硬盘接回来以后，那个文件夹就成了索引里没有记录、界面上也找不到的残留。
                // 「刷新」只在看得清仓库时才提议移除；这里是所有删除路径的最后一道闸，
                // 核对之后、动手之前硬盘刚好断开的那一瞬间也由它挡住。
                ThrowIfLibraryUnreachable(package);

                // 先删仓库文件、再动索引。反过来的话文件删不掉（被游戏占用/权限不足）
                // 就会留下"索引里没有、磁盘上还在几十 GB"的孤儿目录，而且用户重试也删不掉了
                // ——包已经不在索引里，界面上根本找不到它。
                if (!_objectStore.DeletePackage(packageKey))
                    throw new IOException(
                        $"无法删除包「{packageKey}」的仓库文件，文件可能被游戏占用或权限不足。索引未改动，可稍后重试。");

                _packages = _packages.Where(p => !ReferenceEquals(p, package)).ToList();
                await SaveIndexAsync().ConfigureAwait(false);

                _logger.LogInformation(
                    "[PackageRepo] 包已删除: {Key} (force={Force}, decision={Decision})",
                    packageKey, force, plan?.Decision.ToString() ?? "Unchecked");
                deleted = true;
            }
            finally { _gate.Release(); }

            if (deleted) PackagesChanged?.Invoke();
            return (true, plan);
        }

        /// <summary>
        /// [向后兼容] 旧签名 — 直接删除，不做引用检查。
        /// 新代码应改用带引用检查的重载。
        /// </summary>
        [Obsolete("此重载会跳过引用计数检查，可能导致游戏目录残留孤儿文件。请使用带 allProfiles 参数的重载。")]
        public async Task<bool> DeletePackageAsync(string packageKey)
        {
            var (success, _) = await DeletePackageAsync(packageKey, allProfiles: null, force: true);
            return success;
        }

        // ─── 仓库统计 ───

        /// <summary>仓库总占用大小。</summary>
        public long GetTotalSize() => _objectStore.GetTotalSize();

        /// <summary>包总数。</summary>
        public int GetTotalCount() => _packages.Count;

        /// <summary>
        /// 获取未被任何 Profile 引用的孤立包。
        /// </summary>
        public List<Package> GetOrphanPackages(IEnumerable<string> referencedKeys)
        {
            var refSet = new HashSet<string>(referencedKeys, StringComparer.OrdinalIgnoreCase);
            return _packages.Where(p => !refSet.Contains(p.PackageKey)).ToList();
        }

        /// <summary>
        /// 获取内容哈希相同的重复包组。
        /// </summary>
        public List<List<Package>> GetDuplicateGroups()
        {
            return _packages
                // 按与系统语言无关的指纹分组（ContentHash 的拼接顺序受文化排序影响）
                .Select(p => (Package: p, Fingerprint: PackageFingerprint.Of(p)))
                .Where(x => !string.IsNullOrEmpty(x.Fingerprint))
                .GroupBy(x => x.Fingerprint!, x => x.Package, StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count() > 1)
                // 不依赖索引写入顺序。重复合并的保留规则是：最新导入，
                // 再按最后修改时间和 PackageKey 稳定决胜。
                .Select(g => g
                    .OrderByDescending(p => p.ImportedAt)
                    .ThenByDescending(p => p.LastModified)
                    .ThenBy(p => p.PackageKey, StringComparer.Ordinal)
                    .ThenBy(p => p.Id)
                    .ToList())
                .ToList();
        }

        /// <summary>
        /// 合并所有重复包，保留每组最新的包。
        ///
        /// 删除必须经过统一的引用保护流程；被 Profile 引用的旧包会被跳过，
        /// 而不是为了让统计数字好看而强制删除。
        /// </summary>
        public async Task<DuplicateMergeResult> MergeDuplicateGroupsAsync(
            IEnumerable<InstanceProfile> allProfiles)
        {
            var groups = GetDuplicateGroups();
            var profileSnapshot = allProfiles?.ToList() ?? new List<InstanceProfile>();
            var skipped = new List<string>();
            var deleted = 0;

            foreach (var group in groups)
            {
                // GetDuplicateGroups 已按保留规则排序，第一项就是规范包。
                foreach (var duplicate in group.Skip(1))
                {
                    try
                    {
                        var (success, plan) = await DeletePackageAsync(
                            duplicate.PackageKey, profileSnapshot, force: false)
                            .ConfigureAwait(false);

                        if (success)
                        {
                            deleted++;
                        }
                        else
                        {
                            var reason = plan?.Explanation ?? "包不存在或删除失败";
                            skipped.Add($"{duplicate.PackageKey}: {reason}");
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "合并重复包时跳过删除: {Key}", duplicate.PackageKey);
                        skipped.Add($"{duplicate.PackageKey}: {ex.Message}");
                    }
                }
            }

            return new DuplicateMergeResult(groups.Count, deleted, skipped);
        }

        /// <summary>
        /// 检查仓库完整性：从索引出发，逐个包核对 manifest 与文件是否齐全。
        ///
        /// <para>
        /// **只做正向检查**。"磁盘上有目录、索引里没记录"的反向检查归
        /// <see cref="RepositoryReclaimService"/>：那条判定需要跨游戏读取全部
        /// <c>*_packages.json</c>（仓库根全局共享而索引按游戏分文件）、需要排除
        /// <c>.import-tmp</c> 这类内部目录、还需要看目录形态才能区分"导入残留"与
        /// "用户把仓库根指到了自己已有的文件夹"。这套判据一旦有两份实现就一定会漂移，
        /// 而漂移的后果是误删用户数据，所以只留一份在 Core 的
        /// <c>RepositoryReclaimPlanner</c> 里，本类不再重复。
        /// </para>
        /// <para>
        /// 这里检出的"文件缺失"是另一类不一致（索引记了、实体不全），**永远不会被自动清理**：
        /// 那是数据丢失而不是垃圾，删掉只会让用户连"曾经有这个包"都看不到。
        /// </para>
        /// <para>
        /// 本方法只做 IO：探测每个已登记文件的存在性/大小/哈希，把事实交给 Core 的
        /// <see cref="PackageIntegrityAnalyzer"/> 判定。七类判据与全部文案都在那里，可独立单测。
        /// **判据不要写回这里** —— MOD 库是备份本体，它的完整性判定必须留在测得到的地方。
        /// </para>
        /// </summary>
        public async Task<List<(string packageKey, string issue)>> CheckIntegrityAsync()
        {
            var issues = new List<(string, string)>();
            foreach (var pkg in _packages)
            {
                var report = await InspectPackageAsync(pkg).ConfigureAwait(false);
                if (report.IsIntact) continue;

                issues.Add((pkg.PackageKey, PackageIntegrityAnalyzer.DescribeIssues(report.Issues)));
            }

            return issues;
        }

        /// <summary>
        /// 探测一个包的实体文件，把事实交给 Core 判定。
        /// </summary>
        private async Task<PackageIntegrityReport> InspectPackageAsync(Package pkg)
        {
            if (!_objectStore.PackageExists(pkg.PackageKey))
            {
                return PackageIntegrityAnalyzer.Analyze(
                    pkg.PackageKey, hasManifest: false,
                    Array.Empty<PackageFileProbe>(), Array.Empty<string>());
            }

            var filesDir = _objectStore.GetPackageFilesDirectory(pkg.PackageKey);
            var probes = new List<PackageFileProbe>(pkg.Artifacts.Count);

            // 重复登记的条目也会被完整探测一遍（同一个文件哈希算两次）。不在这里提前跳过：
            // "哪两条算重复"是判据、只能有一份实现。为一个 manifest 损坏才会出现的情形
            // 在 IO 层复制一份去重逻辑，省下的时间远不抵判据漂移的代价。
            foreach (var artifact in pkg.Artifacts)
            {
                probes.Add(await ProbeArtifactAsync(pkg.PackageKey, filesDir, artifact).ConfigureAwait(false));
            }

            return PackageIntegrityAnalyzer.Analyze(
                pkg.PackageKey, hasManifest: true, probes, EnumerateRelativeFiles(filesDir));
        }

        /// <summary>
        /// 探测单个已登记文件：只取事实，不下判断。
        /// </summary>
        private static async Task<PackageFileProbe> ProbeArtifactAsync(
            string packageKey, string filesDir, PackageArtifact artifact)
        {
            var raw = artifact.RelativeSourcePath ?? string.Empty;
            var normalized = raw.Replace('\\', '/');

            string resolved;
            string absolutePath;
            try
            {
                resolved = PackageIntegrityAnalyzer.ResolveRepositoryRelativePath(packageKey, raw);
                // SafeCombine 的越界二次校验必须保留：解析只看字符串，落地才知道有没有越出 filesDir。
                absolutePath = PathSanitizer.SafeCombine(filesDir, resolved);
            }
            catch (ArgumentException)
            {
                return new PackageFileProbe(raw, normalized, artifact.FileSize, artifact.FileHash,
                    ResolvedRelativePath: null, Exists: false, ActualSize: 0,
                    SizeReadError: null, ActualHash: null, HashReadError: null);
            }

            if (!File.Exists(absolutePath))
            {
                return new PackageFileProbe(raw, normalized, artifact.FileSize, artifact.FileHash,
                    resolved, Exists: false, ActualSize: 0,
                    SizeReadError: null, ActualHash: null, HashReadError: null);
            }

            long actualSize = 0;
            string? sizeReadError = null;
            if (artifact.FileSize >= 0)
            {
                try
                {
                    actualSize = new FileInfo(absolutePath).Length;
                }
                catch (Exception ex)
                {
                    sizeReadError = ex.Message;
                }
            }

            string? actualHash = null;
            string? hashReadError = null;
            // 大小读失败就不再算哈希：连长度都读不到的文件哈希也算不出来，白付一次 SHA-256。
            if (sizeReadError == null && !string.IsNullOrWhiteSpace(artifact.FileHash))
            {
                try
                {
                    actualHash = await ObjectStore.ComputeFileHashAsync(absolutePath).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    hashReadError = ex.Message;
                }
            }

            return new PackageFileProbe(raw, normalized, artifact.FileSize, artifact.FileHash,
                resolved, Exists: true, actualSize, sizeReadError, actualHash, hashReadError);
        }

        /// <summary>
        /// <c>files/</c> 下的全部文件，相对 <c>files/</c>、正斜杠归一
        /// （与 <see cref="PackageIntegrityAnalyzer"/> 的比较键一致）。目录不存在时返回空集合。
        /// </summary>
        private static IReadOnlyCollection<string> EnumerateRelativeFiles(string filesDir)
        {
            if (!Directory.Exists(filesDir)) return Array.Empty<string>();

            return Directory.EnumerateFiles(filesDir, "*", SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(filesDir, f).Replace('\\', '/'))
                .ToList();
        }

        // ─── 持久化 ───

        private string GetIndexPath() => GetIndexPath(_currentGame);

        private string GetIndexPath(string gameName) => Path.Combine(_dataDirectory, $"{gameName}_packages.json");

        /// <summary>读一个游戏的包索引。<b>从不抛异常</b>：读不出来回落空列表（原文件先备份）。</summary>
        private async Task<List<Package>> LoadIndexAsync(string path)
        {
            try
            {
                if (!File.Exists(path)) return new List<Package>();
                var json = await File.ReadAllTextAsync(path);
                var loaded = JsonSerializer.Deserialize<List<Package>>(json) ?? new List<Package>();

                // 文件能解析、里面却夹着空记录（手工改过、合并出错）。空记录不带任何信息：丢掉它们、
                // 留下其余的——一条坏记录不该让玩家整个游戏的 MOD 列表都看不到。留着更不行：
                // 换进内存以后，所有遍历包清单的地方都会崩。
                var dropped = loaded.RemoveAll(package => package == null);
                if (dropped > 0)
                {
                    BackupUnusableIndexFile(path,
                        new InvalidDataException($"包索引里有 {dropped} 条空记录，已忽略，其余 {loaded.Count} 条照常加载"));
                    // 当场把清理后的索引写回去，这件事只发生一次；不写的话每次启动都会再备份一遍。
                    // 写不进去不要紧：内存里已经是干净的，下一次保存照样会重写它。
                    try
                    {
                        await AtomicFileWriter.WriteAllTextAsync(path,
                            JsonSerializer.Serialize(loaded, new JsonSerializerOptions { WriteIndented = true }));
                    }
                    catch (Exception ex)
                    {
                        // 什么原因都一样处理：这里再往外抛，外层会当成"索引读不出来"把刚读好的清单丢掉
                        _logger.LogWarning(ex, "清理后的包索引没能写回: {Path}", path);
                    }
                }
                return loaded;
            }
            catch (Exception ex)
            {
                // 读失败回落空列表：包索引读不出来不该让整个初始化中断，
                // 否则用户连界面都进不去，比暂时看不到 MOD 列表更糟。
                // 但空列表接下来会被任意一次保存全量覆盖，原索引就此消失——
                // 故先备份原文件，与 ProfileService.BackupCorruptProfileFile /
                // GameConfigService.BackupBrokenConfigFile 的处理一致。
                _logger.LogError(ex, "加载包索引失败: {Path}", path);
                BackupUnusableIndexFile(path, ex);
                return new List<Package>();
            }
        }

        /// <summary>
        /// 备份读不出来的包索引，命名与 ProfileService / GameConfigService 对齐。
        /// </summary>
        private void BackupUnusableIndexFile(string path, Exception cause)
        {
            if (!File.Exists(path)) return;

            try
            {
                var backupPath = $"{path}.corrupt-{DateTime.Now:yyyyMMddHHmmss}.bak";
                File.Copy(path, backupPath, overwrite: false);
                _logger.LogWarning(cause, "已备份无法读取的包索引: {BackupPath}", backupPath);
            }
            catch (Exception backupException)
            {
                // 备份失败无处可退，至少留痕：此刻原文件仍在原地，直到下一次保存才会被覆盖。
                _logger.LogError(backupException, "备份无法读取的包索引失败: {Path}", path);
            }
        }

        /// <summary>
        /// 落盘包索引。
        ///
        /// 写失败必须上抛：索引丢了等于所有 MOD 的登记信息丢了（仓库里的文件还在，
        /// 界面上却什么都不剩）。此前这里把异常吞掉，用户导入/删除后看到界面正常刷新，
        /// 重启后包凭空消失。语义与 GameConfigService / ProfileService 统一为 log + throw，
        /// 由调用链上的 SafeEvent.Run 或 MainViewModel 的 OperationResult 呈现。
        ///
        /// 失败时**不**回滚内存里的 <c>_packages</c>：仓库文件已经真实写进去了，
        /// 从内存抹掉只会让用户在本次会话里既看不到也删不掉它。保留内存状态 + 明确报错，
        /// 用户修好目录后下一次操作仍会把完整索引写下去。
        /// </summary>
        private async Task SaveIndexAsync()
        {
            var path = GetIndexPath();
            try
            {
                var json = JsonSerializer.Serialize(_packages, new JsonSerializerOptions { WriteIndented = true });
                await AtomicFileWriter.WriteAllTextAsync(path, json);
                _unsavedIndexChanges = false;
            }
            catch (Exception ex)
            {
                // 内存不回滚（见上），所以从这一刻起内存比磁盘新
                _unsavedIndexChanges = true;
                _logger.LogError(ex, "保存包索引失败: {Path}", path);
                throw;
            }
        }

        /// <summary>
        /// 写包的 manifest.json。写失败上抛，理由同 <see cref="SaveIndexAsync"/>：
        /// manifest 是仓库的自描述来源，缺了它 <see cref="CheckIntegrityAsync"/>
        /// 会把这个包判成"导入残留目录"。
        /// </summary>
        private async Task WriteManifestAsync(Package package)
        {
            try
            {
                // manifest 不经过 ObjectStore 的写方法（这里直接拿路径 + AtomicFileWriter），
                // 所以要自己问一次搬移闸门。漏掉它的后果是：搬移期间写下的 manifest 落在
                // 旧位置，搬完随旧位置一起被清空，那个包从此没有自描述、
                // 下次完整性检查会把它判成"导入残留目录"。
                _objectStore.ThrowIfRelocating("保存 MOD 信息");
                _objectStore.EnsureInitialized();
                var manifestPath = _objectStore.GetManifestPath(package.PackageKey);
                var dir = Path.GetDirectoryName(manifestPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                var manifest = PackageManifest.FromPackage(package);
                var json = JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true });
                await AtomicFileWriter.WriteAllTextAsync(manifestPath, json);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "写入 manifest 失败: {Key}", package.PackageKey);
                throw;
            }
        }
    }
}
