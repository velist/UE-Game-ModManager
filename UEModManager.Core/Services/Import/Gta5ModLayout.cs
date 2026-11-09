using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace UEModManager.Services.Import
{
    /// <summary>压缩包 / 文件夹里的一个文件与它在游戏根下的安装位置。</summary>
    /// <param name="SourceRelativePath">相对解压根（或导入的文件夹）的路径。</param>
    /// <param name="InstallPath">相对游戏根的安装位置。</param>
    public sealed record Gta5PlannedFile(string SourceRelativePath, string InstallPath);

    /// <summary>
    /// 一次 GTA5 导入的安装方案。<see cref="RejectionReason"/> 不为空时整包拒收，<see cref="Files"/> 为空。
    /// </summary>
    public sealed record Gta5InstallPlan(IReadOnlyList<Gta5PlannedFile> Files, string? RejectionReason)
    {
        /// <summary>是否被拒收。</summary>
        public bool IsRejected => RejectionReason != null;

        /// <summary>
        /// 追加 DLC：dlc.rpf 已放进 <c>mods\update\x64\dlcpacks\&lt;名字&gt;\</c>，
        /// 还要在 mods 那份 update.rpf 的 <c>common\data\dlclist.xml</c> 里登记这些名字（由合成器完成）。
        /// </summary>
        public IReadOnlyList<string> DlcPacks { get; init; } = [];

        internal static Gta5InstallPlan Reject(string reason) => new([], reason);
    }

    /// <summary>
    /// GTA5（PC）的 MOD 安装布局（纯函数）。
    ///
    /// 第一期只做"往游戏根新增文件"的 MOD，原版 <c>.rpf</c> 一个字节都不碰：
    /// <list type="bullet">
    /// <item><b>ScriptHookV / ASI</b>：<c>ScriptHookV.dll</c>、<c>dinput8.dll</c>（ASI 加载器）与 <c>*.asi</c> 放游戏根，
    /// 同目录的配置、附带文件夹（Menyoo 的 <c>menyooStuff/</c>）跟着放游戏根。</item>
    /// <item><b>ScriptHookVDotNet 脚本</b>：<c>.cs</c> / <c>.vb</c> / 脚本 <c>.dll</c> 放 <c>scripts/</c>；
    /// 压缩包自带 <c>scripts/</c> 时原样。</item>
    /// <item><b>RagePluginHook / LSPDFR</b>：<c>plugins/</c>、<c>lspdfr/</c> 原样；<c>RAGEPluginHook.exe</c>、
    /// <c>RAGENativeUI.dll</c> 放游戏根。</item>
    /// <item><b>OpenIV 的 mods 文件夹</b>：压缩包自带 <c>mods/...</c> 结构的原样落到游戏根 <c>mods/</c> 下
    /// （那里是原版 rpf 的副本，由 OpenIV.asi 重定向读取）。</item>
    /// </list>
    /// <item><b>追加 DLC（第二期）</b>：<c>dlc.rpf</c> 所在的包目录放进 <c>mods\update\x64\dlcpacks\&lt;名字&gt;\</c>，
    /// 名字记进 <see cref="Gta5InstallPlan.DlcPacks"/>，由合成器在 mods 那份 update.rpf 的 dlclist.xml 里登记。</item>
    /// 拒收（给出中文说明）：替换原版的裸 <c>.rpf</c>、只能用 OpenIV 替换进 rpf 的松散资源（<c>.ytd</c>/<c>.yft</c>…）。
    /// <c>.oiv</c> 由导入服务交给 <c>OivPackageParser</c>，不走这里。
    /// </summary>
    public static class Gta5ModLayout
    {
        /// <summary>OpenIV 的 mods 文件夹。</summary>
        public const string ModsDirectory = "mods";

        /// <summary>ScriptHookVDotNet 脚本目录（ASI 加载器也会扫描）。</summary>
        public const string ScriptsDirectory = "scripts";

        /// <summary>RagePluginHook 插件目录（ASI 加载器也会扫描）。</summary>
        public const string PluginsDirectory = "plugins";

        /// <summary>LSPDFR 数据目录。</summary>
        public const string LspdfrDirectory = "lspdfr";

        /// <summary>
        /// 安装锚点：路径中出现这些目录时，从它开始就是相对游戏根的安装位置，前面的层级都是包装
        /// （<c>Grand Theft Auto V/</c>、<c>MOD名 v1.2/</c>…）。
        /// </summary>
        private static readonly string[] AnchorDirectories = [ModsDirectory, ScriptsDirectory, PluginsDirectory, LspdfrDirectory];

        /// <summary>只能放游戏根的运行时文件：它们所在的目录就是"游戏根"那一层。</summary>
        private static readonly HashSet<string> RootRuntimeFiles = new(StringComparer.OrdinalIgnoreCase)
        {
            "ScriptHookV.dll", "dinput8.dll",
            "ScriptHookVDotNet.asi", "ScriptHookVDotNet2.dll", "ScriptHookVDotNet3.dll",
            "RAGEPluginHook.exe", "RAGENativeUI.dll",
        };

        /// <summary>
        /// 必须保留的 exe：<c>ArchiveImportPolicy</c> 默认丢弃所有 exe（第三方修改器之类），
        /// 但 RagePluginHook 本体就是 exe，丢了 LSPDFR 整个不能用。
        /// </summary>
        private static readonly HashSet<string> RequiredExecutables = new(StringComparer.OrdinalIgnoreCase)
        {
            "RAGEPluginHook.exe",
        };

        /// <summary>SHVDN 脚本源码。</summary>
        private static readonly HashSet<string> ScriptSourceExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".cs", ".vb",
        };

        /// <summary>只有 OpenIV 才能替换进 rpf 的游戏资源：单独放在游戏根下游戏不会读。</summary>
        private static readonly HashSet<string> RageAssetExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".ytd", ".ydr", ".yft", ".ydd", ".ycd", ".ymap", ".ytyp", ".ybn", ".ynv", ".ymt", ".awc", ".gxt2", ".rel",
        };

        /// <summary>说明 / 预览：放在包的最外层时不部署。</summary>
        private static readonly HashSet<string> DocumentExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".txt", ".md", ".pdf", ".htm", ".html", ".url", ".rtf", ".doc", ".docx", ".nfo",
            ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp",
        };

        /// <summary>没有扩展名的说明文件（LICENSE / README / CHANGELOG）。</summary>
        private static readonly string[] DocumentNamePrefixes = ["readme", "license", "licence", "changelog", "credits"];

        /// <summary>OIV 安装包混在普通压缩包里（应由导入服务先按 OIV 处理）。</summary>
        public const string OivRejection =
            "这是 OpenIV 的 .oiv 安装包，请直接导入 .oiv 文件本身。";

        /// <summary>替换原版 rpf。</summary>
        public const string RpfReplaceRejection =
            "这个 MOD 是直接替换游戏原版 .rpf 的，管理器不会改动原版文件，所以这一期不支持。" +
            "如果作者提供了 mods 文件夹版本，请导入那个版本；或用 OpenIV 把文件放进 mods 文件夹里的副本，再把 mods 文件夹打包导入。";

        /// <summary>dlcpacks 里有 dlc.rpf 以外的 rpf，结构看不懂。</summary>
        public const string DlcPackRejection =
            "这个附加 DLC 的目录结构看不懂（dlcpacks 里没有 dlc.rpf）。请检查压缩包，或按作者说明用 OpenIV 安装到 mods 文件夹。";

        /// <summary>只能替换进 rpf 的松散资源。</summary>
        public const string LooseAssetRejection =
            "这个 MOD 是一组游戏资源文件（.ytd / .yft 等），要用 OpenIV 替换进 .rpf 才会生效，单独放进游戏目录游戏读不到，管理器这一期还不支持。" +
            "如果作者提供了 mods 文件夹版本或 .asi / 脚本版本，请导入那个版本。";

        /// <summary>没有可装的文件。</summary>
        public const string EmptyRejection = "压缩包里没有能装进 GTA5 的文件（只有说明或图片）。";

        /// <summary>
        /// 解压 / 筛选时是否保留该文件。在 <see cref="ArchiveImportPolicy.ShouldImport"/> 之外
        /// 额外放行 RagePluginHook 本体。
        /// </summary>
        public static bool ShouldImport(string filePath)
            => ArchiveImportPolicy.ShouldImport(filePath)
               || (!ArchiveImportPolicy.IsJunkName(filePath) && RequiredExecutables.Contains(Path.GetFileName(filePath)));

        /// <summary>
        /// 单个文件直接拖进来（不是压缩包、不是文件夹）时：拒收原因，可以导入时返回 null。
        /// <c>.oiv</c> 与 <c>dlc.rpf</c> 由导入服务分别按 OIV / 追加 DLC 处理，这里放行。
        /// </summary>
        public static string? ClassifySingleFileRejection(string filePath)
        {
            var ext = Path.GetExtension(filePath ?? string.Empty);
            if (ext.Equals(".oiv", StringComparison.OrdinalIgnoreCase)) return null;
            if (ext.Equals(".rpf", StringComparison.OrdinalIgnoreCase))
                return string.Equals(Path.GetFileName(filePath), "dlc.rpf", StringComparison.OrdinalIgnoreCase)
                    ? null
                    : RpfReplaceRejection;
            if (RageAssetExtensions.Contains(ext)) return LooseAssetRejection;
            return null;
        }

        /// <summary>单个文件直接拖进来时的安装位置：脚本源码进 <c>scripts/</c>，其余放游戏根。</summary>
        public static string ResolveSingleFileInstallPath(string filePath)
        {
            var name = Path.GetFileName(filePath ?? string.Empty);
            return ScriptSourceExtensions.Contains(Path.GetExtension(name))
                ? Path.Combine(ScriptsDirectory, name)
                : name;
        }

        /// <summary>
        /// 为一次导入（一个压缩包或文件夹）计划安装位置。
        /// </summary>
        /// <param name="sourceRelativePaths">已按 <see cref="ShouldImport"/> 筛过的文件，相对解压根。</param>
        /// <param name="fallbackPackName">dlc.rpf 直接放在压缩包根上、没有包目录时用的 DLC 名（压缩包名）。</param>
        public static Gta5InstallPlan Plan(IReadOnlyList<string> sourceRelativePaths, string? fallbackPackName = null)
        {
            if (sourceRelativePaths == null) throw new ArgumentNullException(nameof(sourceRelativePaths));

            var entries = sourceRelativePaths
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Select(p => new Entry(p, Split(p)))
                .Where(e => e.Parts.Length > 0)
                .ToList();
            if (entries.Count == 0) return Gta5InstallPlan.Reject(EmptyRejection);

            // OIV：.oiv 本体，或解压开的 OIV（assembly.xml + content/）
            if (entries.Any(e => HasExtension(e.Name, ".oiv")))
                return Gta5InstallPlan.Reject(OivRejection);
            if (entries.Any(e => e.Name.Equals("assembly.xml", StringComparison.OrdinalIgnoreCase))
                && entries.Any(e => e.Parts.Take(e.Parts.Length - 1).Any(p => p.Equals("content", StringComparison.OrdinalIgnoreCase))))
                return Gta5InstallPlan.Reject(OivRejection);

            // 0. 追加 DLC：dlc.rpf 所在目录就是一个 DLC 包，整目录放进 mods\update\x64\dlcpacks\<名字>\。
            //    自带完整 mods 文件夹（含 mods\update\update.rpf，dlclist 已经改好）的导出物原样处理，不登记。
            var shipsUpdateRpf = entries.Any(e => e.Parts.Length >= 3
                && e.Parts[^1].Equals("update.rpf", StringComparison.OrdinalIgnoreCase)
                && e.Parts[^2].Equals("update", StringComparison.OrdinalIgnoreCase)
                && e.Parts[^3].Equals(ModsDirectory, StringComparison.OrdinalIgnoreCase));
            var dlcPacks = new List<string>();
            if (!shipsUpdateRpf)
            {
                foreach (var dlc in entries.Where(e => e.Name.Equals("dlc.rpf", StringComparison.OrdinalIgnoreCase)).ToList())
                {
                    if (dlc.Install != null) continue;
                    var packDirectory = dlc.Parts[..^1];
                    var packName = UEModManager.Services.Gta5.Rpf.Gta5DlcList.NormalizePackName(
                        packDirectory.Length > 0 ? packDirectory[^1] : fallbackPackName ?? "addon");
                    var members = packDirectory.Length == 0
                        ? [dlc]
                        : entries.Where(e => e.Install == null && StartsWithDirectory(e.Parts, packDirectory)).ToList();
                    foreach (var member in members)
                    {
                        member.IsDlcPack = true;
                        member.Install = Join(new[] { ModsDirectory, "update", "x64", "dlcpacks", packName }
                            .Concat(member.Parts.Skip(packDirectory.Length)));
                    }
                    if (!dlcPacks.Contains(packName)) dlcPacks.Add(packName);
                }
            }

            // 1. 带锚点的文件：锚点之前是包装层，锚点所在那一层就是游戏根
            foreach (var entry in entries.Where(e => e.Install == null))
                entry.AnchorIndex = FindAnchor(entry.Parts);

            // 锚点落在别的文件的包装层里时作废：LSPDFR/Grand Theft Auto V/RAGEPluginHook.exe 唯一的"锚点"
            // 是外层的 LSPDFR，而同包的 plugins/ 告诉我们游戏根是 LSPDFR/Grand Theft Auto V
            var gameRoots = entries
                .Where(e => e.AnchorIndex >= 0)
                .Select(e => e.Parts.Take(e.AnchorIndex).ToArray())
                .ToList();
            foreach (var entry in entries.Where(e => e.AnchorIndex >= 0))
            {
                if (gameRoots.Any(r => r.Length > entry.AnchorIndex && StartsWithDirectory(entry.Parts, r)))
                    entry.AnchorIndex = -1;
            }

            foreach (var entry in entries.Where(e => e.AnchorIndex >= 0))
                entry.Install = Join(entry.Parts.Skip(entry.AnchorIndex));

            // 2. 没有锚点、但在某个游戏根之下的文件（LSPDFR 依赖的 dll、配置）：相对那个游戏根原样
            foreach (var entry in entries.Where(e => e.Install == null))
            {
                var root = gameRoots
                    .Where(r => r.Length < entry.Parts.Length && StartsWithDirectory(entry.Parts, r))
                    .OrderByDescending(r => r.Length)
                    .FirstOrDefault();
                if (root == null) continue;
                var stripped = entry.Parts.Skip(root.Length).ToArray();
                entry.IsTopLevel = stripped.Length == 1;
                entry.Install = Join(stripped);
            }

            // 3. 其余文件：剥掉包装层，按内容决定放游戏根还是 scripts/
            var loose = entries.Where(e => e.Install == null).ToList();
            var hasCode = entries.Any(e => e.Install != null
                && (IsUnderAny(e.Install, ScriptsDirectory, PluginsDirectory, LspdfrDirectory) || IsRootMarker(e) || IsScriptFile(e)));
            if (loose.Count > 0)
            {
                var hasRootRuntime = loose.Any(IsRootMarker);
                var markerFiles = hasRootRuntime ? loose.Where(IsRootMarker).ToList() : loose;
                var prefix = CommonDirectory(markerFiles);
                var fallbackPrefix = CommonDirectory(loose);

                var isScriptPackage = !hasRootRuntime && loose.Any(IsScriptFile);

                foreach (var entry in loose)
                {
                    var stripped = StripPrefix(entry.Parts, prefix) ?? StripPrefix(entry.Parts, fallbackPrefix) ?? entry.Parts;
                    entry.IsTopLevel = stripped.Length == 1;
                    entry.Install = isScriptPackage
                        ? Join(stripped.Prepend(ScriptsDirectory))
                        : Join(stripped);
                }

                hasCode |= hasRootRuntime || isScriptPackage;
            }

            // 没有任何代码、却带着 .ytd/.yft（且不在 mods/ 里）：这是"用 OpenIV 替换进 rpf"的资源包
            if (!hasCode && entries.Any(e => !IsUnder(e.Install!, ModsDirectory)
                    && RageAssetExtensions.Contains(Path.GetExtension(e.Name))))
                return Gta5InstallPlan.Reject(LooseAssetRejection);

            // 3. rpf：只接受 mods/ 里的副本；dlcpacks 只接受自带 dlclist（mods/update/update.rpf）的完整 mods 文件夹
            foreach (var entry in entries.Where(e => HasExtension(e.Name, ".rpf") && !e.IsDlcPack))
            {
                var underMods = IsUnder(entry.Install!, ModsDirectory);
                var isDlc = entry.Name.Equals("dlc.rpf", StringComparison.OrdinalIgnoreCase)
                    || Split(entry.Install!).Any(p => p.Equals("dlcpacks", StringComparison.OrdinalIgnoreCase));

                if (!underMods)
                    return Gta5InstallPlan.Reject(isDlc ? DlcPackRejection : RpfReplaceRejection);
                if (isDlc && !shipsUpdateRpf)
                    return Gta5InstallPlan.Reject(DlcPackRejection);
            }

            // 4. 最外层的说明 / 预览图不部署
            var files = entries
                .Where(e => !(e.IsTopLevel && IsDocument(e.Name)))
                .Select(e => new Gta5PlannedFile(e.Source, e.Install!))
                .ToList();

            return files.Count == 0 ? Gta5InstallPlan.Reject(EmptyRejection) : new Gta5InstallPlan(files, null) { DlcPacks = dlcPacks };
        }

        private sealed class Entry(string source, string[] parts)
        {
            public string Source { get; } = source;
            public string[] Parts { get; } = parts;
            public string Name => Parts[^1];
            public string? Install { get; set; }
            public bool IsTopLevel { get; set; }
            public int AnchorIndex { get; set; } = -1;
            public bool IsDlcPack { get; set; }
        }

        private static bool IsAnchor(string segment)
            => AnchorDirectories.Any(a => a.Equals(segment, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// 路径里作为"游戏根下第一层"的锚点位置，没有返回 -1。
        ///
        /// 不能取第一个命中：LSPDFR 的压缩包外层目录往往就叫 <c>LSPDFR</c>
        /// （<c>LSPDFR/Grand Theft Auto V/plugins/…</c>），会被当成 <c>lspdfr/</c>。
        /// 包装目录总在外层，所以取最深的锚点；但 <c>plugins/LSPDFR/</c> 是 RagePluginHook 插件目录里的
        /// LSPDFR 子目录，不是游戏根下的 <c>lspdfr/</c>，跳过。
        /// <c>mods/</c> 例外取第一个：它下面是原版目录结构的镜像，不会再有包装层。
        /// </summary>
        private static int FindAnchor(string[] parts)
        {
            var directories = parts.Length - 1;
            for (var i = 0; i < directories; i++)
            {
                if (parts[i].Equals(ModsDirectory, StringComparison.OrdinalIgnoreCase)) return i;
            }

            for (var i = directories - 1; i >= 0; i--)
            {
                if (!IsAnchor(parts[i])) continue;
                var nestedInPlugins = i > 0
                    && parts[i - 1].Equals(PluginsDirectory, StringComparison.OrdinalIgnoreCase)
                    && parts[i].Equals(LspdfrDirectory, StringComparison.OrdinalIgnoreCase);
                if (!nestedInPlugins) return i;
            }

            return -1;
        }

        private static bool IsRootMarker(Entry entry)
            => HasExtension(entry.Name, ".asi") || RootRuntimeFiles.Contains(entry.Name);

        /// <summary>SHVDN 脚本：源码，或不是已知根目录运行时的 dll。</summary>
        private static bool IsScriptFile(Entry entry)
            => ScriptSourceExtensions.Contains(Path.GetExtension(entry.Name))
               || (HasExtension(entry.Name, ".dll") && !RootRuntimeFiles.Contains(entry.Name));

        private static bool IsDocument(string name)
            => DocumentExtensions.Contains(Path.GetExtension(name))
               || (Path.GetExtension(name).Length == 0
                   && DocumentNamePrefixes.Any(p => name.StartsWith(p, StringComparison.OrdinalIgnoreCase)));

        private static bool HasExtension(string name, string ext)
            => Path.GetExtension(name).Equals(ext, StringComparison.OrdinalIgnoreCase);

        private static bool IsUnderAny(string installPath, params string[] directories)
            => directories.Any(d => IsUnder(installPath, d));

        /// <summary>路径的目录部分是否以 <paramref name="prefix"/> 开头。</summary>
        private static bool StartsWithDirectory(string[] parts, string[] prefix)
        {
            if (prefix.Length >= parts.Length) return false;
            for (var i = 0; i < prefix.Length; i++)
            {
                if (!prefix[i].Equals(parts[i], StringComparison.OrdinalIgnoreCase)) return false;
            }
            return true;
        }

        private static bool IsUnder(string installPath, string directory)
        {
            var parts = Split(installPath);
            return parts.Length > 1 && parts[0].Equals(directory, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>一组文件共同的目录前缀（目录段数组）。</summary>
        private static string[] CommonDirectory(IReadOnlyList<Entry> entries)
        {
            if (entries.Count == 0) return [];
            var first = entries[0].Parts.Take(entries[0].Parts.Length - 1).ToArray();
            var length = first.Length;
            foreach (var entry in entries.Skip(1))
            {
                var dirs = entry.Parts.Length - 1;
                length = Math.Min(length, dirs);
                for (var i = 0; i < length; i++)
                {
                    if (!first[i].Equals(entry.Parts[i], StringComparison.OrdinalIgnoreCase))
                    {
                        length = i;
                        break;
                    }
                }
            }
            return first.Take(length).ToArray();
        }

        /// <summary>路径以 <paramref name="prefix"/> 开头时去掉它；不以它开头返回 null。</summary>
        private static string[]? StripPrefix(string[] parts, string[] prefix)
        {
            if (prefix.Length >= parts.Length) return prefix.Length == 0 ? parts : null;
            for (var i = 0; i < prefix.Length; i++)
            {
                if (!prefix[i].Equals(parts[i], StringComparison.OrdinalIgnoreCase)) return null;
            }
            return parts.Skip(prefix.Length).ToArray();
        }

        private static string[] Split(string path)
            => path.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);

        private static string Join(IEnumerable<string> parts)
            => string.Join(Path.DirectorySeparatorChar, parts);
    }
}
