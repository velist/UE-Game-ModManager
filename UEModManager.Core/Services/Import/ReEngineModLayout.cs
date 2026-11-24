using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace UEModManager.Services.Import
{
    /// <summary>
    /// 一个 RE 引擎 MOD 的"根"：<c>natives/</c>、<c>reframework/</c>、<c>.pak</c> 或
    /// Fluffy 的 <c>modinfo.ini</c> 所在的那一层目录。
    /// </summary>
    /// <param name="Name">包名：<c>modinfo.ini</c> 里的 <c>name=</c>，没有就用根目录名。</param>
    /// <param name="RootDirectory">根目录绝对路径，包内路径都相对它计算。</param>
    /// <param name="Files">属于这个根的文件绝对路径（不含 <c>modinfo.ini</c>）。</param>
    /// <param name="HasModInfo">根上有 <c>modinfo.ini</c>：Fluffy 约定里它描述的就是"一个 MOD"，里面的 pak 不再按文件拆开。</param>
    public sealed record ReEngineModRoot(string Name, string RootDirectory, IReadOnlyList<string> Files, bool HasModInfo = false);

    /// <summary>
    /// RE 引擎（生化危机 / 怪猎荒野 / 识质存在 …）的 MOD 安装布局（纯函数）。
    ///
    /// 旧实现把 RE 当成"把文件扔进一个 MOD 目录"：MOD 目录是 <c>natives</c> 或 <c>Mods</c>，
    /// 部署成 <c>natives/&lt;包名&gt;/xxx.pak</c>，松散文件只留裸文件名。三种 MOD 全部不生效：
    /// <list type="bullet">
    /// <item><b>pak MOD</b>：引擎只加载 exe 同级、连续编号的 <c>re_chunk_000.pak(.sub_000.pak).patch_NNN.pak</c>。
    /// 现在交给 REFramework 的 <c>pak_mods/</c> 目录：它启动时递归扫描该目录下的 <c>.pak</c>，
    /// 依次挂到官方最后一个补丁号之后（见 REFramework <c>IntegrityCheckBypass.cpp</c>），
    /// 因此不用改名、不用排号，游戏更新新增官方补丁也不会被 MOD 顶掉。</item>
    /// <item><b>松散文件 MOD</b>（<c>natives/stm/...</c>）：由 REFramework 的 LooseFileLoader 按游戏内
    /// 资源路径读取，必须原样落在游戏根的 <c>natives/</c> 下，目录层级一层都不能少。</item>
    /// <item><b>REFramework 脚本</b>（<c>.lua</c>）：必须在 <c>reframework/autorun/</c>。</item>
    /// </list>
    /// 压缩包格式参考 Fluffy Mod Manager 的约定：每个 MOD（或每个可选项）一个目录，
    /// 目录里放 <c>modinfo.ini</c> 与 <c>natives/</c> 或 <c>.pak</c>。
    /// </summary>
    public static class ReEngineModLayout
    {
        /// <summary>REFramework 加载自定义 pak 的目录（相对 exe 所在的游戏根）。</summary>
        public const string PakModsDirectory = "pak_mods";

        /// <summary>松散资源根目录。</summary>
        public const string NativesDirectory = "natives";

        /// <summary>REFramework 自己的目录（脚本 / 插件 / 配置）。</summary>
        public const string REFrameworkDirectory = "reframework";

        /// <summary>REFramework 的入口：代理 DLL，放在 exe 同级。</summary>
        public const string REFrameworkLoaderFileName = "dinput8.dll";

        /// <summary>Fluffy Mod Manager 的 MOD 描述文件。</summary>
        public const string ModInfoFileName = "modinfo.ini";

        /// <summary>
        /// 补丁式 pak 名：<c>re_chunk_000.pak.patch_002.pak</c>、
        /// <c>re_chunk_000.pak.sub_000.pak.patch_014.pak</c>。
        /// 这是作者让玩家"手动丢进游戏根"时用的名字，放进 <c>pak_mods/</c> 后
        /// REFramework 会把它钉死在名字里的补丁号上 —— 与官方补丁撞号就被跳过。
        /// </summary>
        private static readonly Regex PatchStylePakName = new(
            @"^re_chunk_\d+\.pak(?:\.sub_\d+\.pak)?\.patch_\d+\.pak$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>
        /// <c>natives/</c> 下的平台目录。作者常从 <c>natives</c> 里面开始打包，
        /// 压缩包里直接就是 <c>stm/...</c>，必须补回 <c>natives/</c>。
        /// </summary>
        private static readonly HashSet<string> NativesPlatformDirectories = new(StringComparer.OrdinalIgnoreCase)
        {
            "stm", "x64",
        };

        /// <summary>REFramework 目录下的子目录：压缩包少打了 <c>reframework/</c> 这一层时据此补回。</summary>
        private static readonly HashSet<string> REFrameworkSubdirectories = new(StringComparer.OrdinalIgnoreCase)
        {
            "autorun", "plugins",
        };

        /// <summary>能标出"MOD 根"的目录名：它们的上一层就是 MOD 根。</summary>
        private static readonly HashSet<string> RootMarkerDirectories = new(StringComparer.OrdinalIgnoreCase)
        {
            NativesDirectory, REFrameworkDirectory, PakModsDirectory,
        };

        private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp",
        };

        /// <summary>是否补丁式 pak 名（见 <see cref="PatchStylePakName"/>）。</summary>
        public static bool IsPatchStylePakName(string? fileName)
            => !string.IsNullOrEmpty(fileName) && PatchStylePakName.IsMatch(Path.GetFileName(fileName));

        /// <summary>是否 Fluffy 的 <c>modinfo.ini</c>。</summary>
        public static bool IsModInfoFile(string? filePath)
            => string.Equals(Path.GetFileName(filePath ?? string.Empty), ModInfoFileName, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// 部署进 <c>pak_mods/&lt;包名&gt;/</c> 的 pak 文件名。
        ///
        /// 补丁式名字改成 <c>&lt;包名&gt;.pak</c>（同包第 2 个起加 <c>_2</c>），让 REFramework 自动排号；
        /// 扩展名统一成小写 <c>.pak</c> —— REFramework 比较扩展名区分大小写，<c>.PAK</c> 会被无视。
        /// </summary>
        /// <param name="fileName">原始文件名。</param>
        /// <param name="packageName">包名，补丁式名字据此改名。</param>
        /// <param name="ordinal">本包内第几个需要改名的补丁式 pak（从 1 开始）。</param>
        public static string ResolvePakFileName(string fileName, string packageName, int ordinal = 1)
        {
            if (string.IsNullOrWhiteSpace(fileName)) throw new ArgumentException("文件名不能为空", nameof(fileName));
            var name = Path.GetFileName(fileName);

            if (IsPatchStylePakName(name))
            {
                var stem = ToSafeFileStem(packageName);
                return ordinal > 1 ? $"{stem}_{ordinal}.pak" : $"{stem}.pak";
            }

            return name.EndsWith(".pak", StringComparison.OrdinalIgnoreCase)
                ? name[..^4] + ".pak"
                : name;
        }

        /// <summary>
        /// 把一个"相对 MOD 根"的路径规范成"相对游戏根"的安装位置。
        /// <list type="bullet">
        /// <item>路径中途出现 <c>natives/</c>、<c>reframework/</c>：从它开始截取（前面是包装目录 / 选项名）。</item>
        /// <item>以 <c>stm/</c>、<c>x64/</c> 开头：补回 <c>natives/</c>。</item>
        /// <item>以 <c>autorun/</c>、<c>plugins/</c> 开头：补回 <c>reframework/</c>。</item>
        /// <item>裸 <c>.lua</c>：放进 <c>reframework/autorun/</c>。</item>
        /// <item>其余原样（<c>dinput8.dll</c> 这类本就在游戏根的文件）。</item>
        /// </list>
        /// </summary>
        public static string ResolveInstallPath(string relativePath)
        {
            if (string.IsNullOrWhiteSpace(relativePath)) return relativePath;

            var parts = Split(relativePath);
            if (parts.Length == 0) return relativePath;

            for (var i = 0; i < parts.Length - 1; i++)
            {
                if (parts[i].Equals(NativesDirectory, StringComparison.OrdinalIgnoreCase)
                    || parts[i].Equals(REFrameworkDirectory, StringComparison.OrdinalIgnoreCase))
                    return Join(parts.Skip(i));
            }

            if (parts.Length > 1 && NativesPlatformDirectories.Contains(parts[0]))
                return Join(parts.Prepend(NativesDirectory));

            if (parts.Length > 1 && REFrameworkSubdirectories.Contains(parts[0]))
                return Join(parts.Prepend(REFrameworkDirectory));

            if (parts.Length == 1 && parts[0].EndsWith(".lua", StringComparison.OrdinalIgnoreCase))
                return Join([REFrameworkDirectory, "autorun", parts[0]]);

            return Join(parts);
        }

        /// <summary>
        /// 一个 MOD 的全部文件相对**游戏根**的安装位置（相对 MOD 根的源路径 → 目标路径）。
        ///
        /// pak 也给出完整位置 <c>pak_mods/&lt;包名&gt;/&lt;文件名&gt;.pak</c>，而不是"相对 MOD 目录的文件名"：
        /// <list type="bullet">
        /// <item>一个 Fluffy 格式的 MOD 常同时带 pak、<c>reframework/</c> 脚本与 <c>natives/</c> 资源，
        /// 三者缺一不可。都相对游戏根才能放进同一个包、一起启用一起禁用；
        /// 旧实现按"pak 进 MOD 目录、其余进游戏根"拆成几个互不相干的包，玩家只开其中一个 MOD 就是坏的。</item>
        /// <item>落点不再依赖配置里的"MOD 路径"。玩家把它填成别的目录时（现场：下载文件夹、游戏根、
        /// <c>mods</c>），pak 就被装到了 REFramework 根本不看的地方，界面仍显示部署成功。</item>
        /// </list>
        /// 元数据（<c>modinfo.ini</c>、游戏资源目录外的预览图）不在结果里。
        /// </summary>
        /// <param name="relativePaths">相对 MOD 根的文件路径。</param>
        /// <param name="packageName">包名（已唯一化的包键），用作 <c>pak_mods/</c> 下的子目录与补丁式 pak 的新名字。</param>
        public static IReadOnlyDictionary<string, string> PlanInstall(IEnumerable<string> relativePaths, string packageName)
        {
            if (relativePaths == null) throw new ArgumentNullException(nameof(relativePaths));

            var sources = relativePaths.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
            var wrapper = FindWrapperDirectory(sources);

            var plan = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var usedTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var packageDirectory = ToSafeFileStem(packageName);
            var patchStyleOrdinal = 0;

            foreach (var source in sources)
            {
                if (plan.ContainsKey(source)) continue;

                var installPath = ResolveInstallPath(wrapper ? Join(Split(source).Skip(1)) : source);
                string target;
                if (IsPakOutsideGameTree(installPath))
                {
                    var ordinal = IsPatchStylePakName(installPath) ? ++patchStyleOrdinal : 1;
                    var fileName = ResolvePakFileName(installPath, packageName, ordinal);
                    target = Join([PakModsDirectory, packageDirectory, fileName]);
                    // 同一个 MOD 里不同子目录下的同名 pak：平铺进同一个目录后不能互相覆盖
                    for (var n = 2; !usedTargets.Add(target); n++)
                        target = Join([PakModsDirectory, packageDirectory, $"{fileName[..^4]}_{n}.pak"]);
                }
                else
                {
                    if (IsMetadata(installPath)) continue;
                    target = installPath;
                    usedTargets.Add(target);
                }

                plan[source] = target;
            }

            return plan;
        }

        /// <summary>
        /// 所有文件是否套在同一层包装目录里（<c>FOV Slider/autorun/x.lua</c> 里的 <c>FOV Slider</c>）。
        ///
        /// 只认一层，且那一层不能是 RE 自己的目录名 —— <c>autorun/</c>、<c>stm/</c> 是要补回上级的安装位置，
        /// 不是包装。含 <c>natives/</c>、<c>reframework/</c> 的路径不用管：<see cref="ResolveInstallPath"/> 会从它们截起。
        /// </summary>
        private static bool FindWrapperDirectory(IReadOnlyList<string> relativePaths)
        {
            if (relativePaths.Count == 0) return false;

            string? first = null;
            foreach (var path in relativePaths)
            {
                var parts = Split(path);
                if (parts.Length < 2) return false; // 根上有文件：没有包装层
                first ??= parts[0];
                if (!parts[0].Equals(first, StringComparison.OrdinalIgnoreCase)) return false;
            }

            return !RootMarkerDirectories.Contains(first!)
                   && !NativesPlatformDirectories.Contains(first!)
                   && !REFrameworkSubdirectories.Contains(first!);
        }

        /// <summary>
        /// 单个 pak 的安装位置：<c>pak_mods/&lt;包名&gt;/&lt;文件名&gt;.pak</c>（相对游戏根）。
        /// </summary>
        public static string ResolvePakInstallPath(string fileName, string packageName)
            => Join([PakModsDirectory, ToSafeFileStem(packageName), ResolvePakFileName(fileName, packageName)]);

        /// <summary>
        /// 要交给 <c>pak_mods/</c> 的 pak：扩展名是 <c>.pak</c>，且不在 <c>natives/</c>、<c>reframework/</c> 之下
        /// （那两棵树里的文件按原路径读取，哪怕它恰好叫 .pak）。
        /// </summary>
        private static bool IsPakOutsideGameTree(string installPath)
        {
            if (!Path.GetExtension(installPath).Equals(".pak", StringComparison.OrdinalIgnoreCase)) return false;
            var parts = Split(installPath);
            return !(parts.Length > 1
                     && (parts[0].Equals(NativesDirectory, StringComparison.OrdinalIgnoreCase)
                         || parts[0].Equals(REFrameworkDirectory, StringComparison.OrdinalIgnoreCase)));
        }

        /// <summary>
        /// 不该部署进游戏目录的 MOD 元数据：<c>modinfo.ini</c>，以及游戏资源目录以外的预览图
        /// （Fluffy 格式的 <c>screenshot.jpg</c>，旧实现会把它复制进游戏根）。
        /// </summary>
        /// <param name="installPath"><see cref="ResolveInstallPath"/> 的结果。</param>
        public static bool IsMetadata(string installPath)
        {
            if (string.IsNullOrWhiteSpace(installPath)) return false;
            if (IsModInfoFile(installPath)) return true;

            var parts = Split(installPath);
            var underGameTree = parts.Length > 1
                && (parts[0].Equals(NativesDirectory, StringComparison.OrdinalIgnoreCase)
                    || parts[0].Equals(REFrameworkDirectory, StringComparison.OrdinalIgnoreCase));
            return !underGameTree && ImageExtensions.Contains(Path.GetExtension(installPath));
        }

        /// <summary>
        /// 单独拖进来的松散资源文件（<c>xxx.tex.241106027</c>：RE 资源扩展名后跟版本号）。
        /// 它不带 <c>natives/...</c> 路径，装到哪里都不会被游戏读取，只能拒收。
        /// </summary>
        public static bool IsVersionedLooseAsset(string? filePath)
        {
            var name = Path.GetFileName(filePath ?? string.Empty);
            var ext = Path.GetExtension(name);
            if (ext.Length < 2 || !ext.Skip(1).All(char.IsDigit)) return false;
            // 至少还剩一段资源扩展名：foo.tex.241106027 是，foo.241106027 不算
            return Path.GetExtension(Path.GetFileNameWithoutExtension(name)).Length > 1;
        }

        /// <summary>
        /// 从 <c>modinfo.ini</c> 读 MOD 名（<c>name=</c>）。没有或为空时返回 null。
        /// </summary>
        public static string? ParseModInfoName(string? content)
        {
            if (string.IsNullOrEmpty(content)) return null;

            foreach (var rawLine in content.Split('\n'))
            {
                var line = rawLine.Trim().TrimStart((char)0xFEFF);
                var eq = line.IndexOf('=');
                if (eq <= 0) continue;
                if (!line[..eq].Trim().Equals("name", StringComparison.OrdinalIgnoreCase)) continue;

                var value = line[(eq + 1)..].Trim();
                return value.Length == 0 ? null : value;
            }

            return null;
        }

        /// <summary>
        /// 按 MOD 根切分一次导入的文件。
        ///
        /// 通用切分（<see cref="ArchiveImportUnitResolver"/>）以压缩包的顶层目录为界，
        /// 对 RE 有两处不对：顶层直接是 <c>natives/</c> 时会把它当成一个叫 natives 的 MOD；
        /// Fluffy 的多选项包（<c>MOD名/选项A/natives</c>、<c>MOD名/选项B/natives</c>）
        /// 顶层只有一个目录，几个互斥选项会被并成一个包、启用后互相覆盖。
        ///
        /// MOD 根的判定：<c>natives/</c>、<c>reframework/</c>、<c>pak_mods/</c> 的上一层，
        /// <c>.pak</c> 与 <c>modinfo.ini</c> 所在的那一层。不在任何根之下的文件
        /// （压缩包根上的说明、预览图）归入离它最近的上级根；没有上级根的丢给调用方的日志。
        /// </summary>
        /// <param name="filePaths">已筛选的导入文件绝对路径。</param>
        /// <param name="rootDirectory">解压根 / 导入的文件夹。</param>
        /// <param name="fallbackName">根就是解压根、又没有 modinfo 名字时用的包名（压缩包名）。</param>
        /// <param name="readModInfo">读 <c>modinfo.ini</c> 内容（Core 不做 IO，由调用方注入）。</param>
        /// <returns>
        /// 找不到任何 MOD 根（纯 <c>.lua</c> 脚本包、只有 <c>dinput8.dll</c> 的 REFramework 本体…）时返回空列表，
        /// 调用方应退回通用切分。
        /// </returns>
        public static IReadOnlyList<ReEngineModRoot> PartitionModRoots(
            IReadOnlyList<string> filePaths, string rootDirectory, string fallbackName,
            Func<string, string?> readModInfo)
        {
            if (filePaths == null) throw new ArgumentNullException(nameof(filePaths));
            if (rootDirectory == null) throw new ArgumentNullException(nameof(rootDirectory));
            if (readModInfo == null) throw new ArgumentNullException(nameof(readModInfo));

            var root = Path.GetFullPath(rootDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            // 相对解压根的 MOD 根目录（"" = 解压根本身），保持首次出现顺序
            var rootOrder = new List<string>();
            var rootSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var fileRoots = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

            foreach (var file in filePaths)
            {
                var relative = Path.GetRelativePath(root, Path.GetFullPath(file));
                if (relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathFullyQualified(relative))
                {
                    fileRoots[file] = null;
                    continue;
                }

                var modRoot = DetectModRoot(Split(relative), file);
                fileRoots[file] = modRoot;
                if (modRoot != null && rootSet.Add(modRoot)) rootOrder.Add(modRoot);
            }

            if (rootOrder.Count == 0) return [];

            var buckets = rootOrder.ToDictionary(r => r, _ => new List<string>(), StringComparer.OrdinalIgnoreCase);
            var modInfoByRoot = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            foreach (var file in filePaths)
            {
                var relativeDir = RelativeDirectory(root, file);
                if (relativeDir == null) continue;

                // 离文件最近的上级根（含自己所在目录）
                var owner = rootOrder
                    .Where(r => IsSameOrAncestor(r, relativeDir))
                    .OrderByDescending(r => r.Length)
                    .Cast<string?>()
                    .FirstOrDefault();
                if (owner == null) continue;

                if (IsModInfoFile(file))
                {
                    if (string.Equals(owner, relativeDir, StringComparison.OrdinalIgnoreCase))
                        modInfoByRoot[owner] = file;
                    continue;
                }

                buckets[owner].Add(file);
            }

            var result = new List<ReEngineModRoot>();
            foreach (var modRoot in rootOrder)
            {
                var files = buckets[modRoot];
                var absolute = modRoot.Length == 0 ? root : Path.Combine(root, modRoot);

                // 只剩 modinfo 与预览图的根装不出任何东西，不能登记成一个空包
                if (files.All(f => IsMetadata(ResolveInstallPath(Path.GetRelativePath(absolute, f)))))
                    continue;

                string? name = null;
                if (modInfoByRoot.TryGetValue(modRoot, out var modInfoPath))
                    name = ParseModInfoName(readModInfo(modInfoPath));
                if (string.IsNullOrWhiteSpace(name))
                    name = modRoot.Length == 0 ? fallbackName : Path.GetFileName(modRoot);

                result.Add(new ReEngineModRoot(name!.Trim(), absolute, files, modInfoPath != null));
            }

            return result;
        }

        /// <summary>文件所属的 MOD 根（相对解压根），不能据此判定时返回 null。</summary>
        private static string? DetectModRoot(string[] relativeParts, string file)
        {
            // 目录段里第一个 natives / reframework / pak_mods：它的上一层是根
            for (var i = 0; i < relativeParts.Length - 1; i++)
            {
                if (RootMarkerDirectories.Contains(relativeParts[i]))
                    return Join(relativeParts.Take(i));
            }

            if (IsModInfoFile(file) || Path.GetExtension(file).Equals(".pak", StringComparison.OrdinalIgnoreCase))
                return Join(relativeParts.Take(relativeParts.Length - 1));

            return null;
        }

        private static bool IsSameOrAncestor(string ancestor, string directory)
            => ancestor.Length == 0
               || string.Equals(ancestor, directory, StringComparison.OrdinalIgnoreCase)
               || directory.StartsWith(ancestor + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

        private static string? RelativeDirectory(string root, string file)
        {
            var relative = Path.GetRelativePath(root, Path.GetFullPath(file));
            if (relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathFullyQualified(relative)) return null;
            return Join(Split(relative).SkipLast(1));
        }

        private static string ToSafeFileStem(string? name)
        {
            var invalid = Path.GetInvalidFileNameChars();
            var chars = (name ?? string.Empty)
                .Select(c => invalid.Contains(c) || c is '<' or '>' or ':' or '"' or '/' or '\\' or '|' or '?' or '*' || char.IsControl(c) ? '_' : c)
                .ToArray();
            var stem = new string(chars).Trim().TrimEnd('.', ' ');
            return stem.Length == 0 ? "mod" : stem;
        }

        private static string[] Split(string path)
            => path.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);

        private static string Join(IEnumerable<string> parts)
            => string.Join(Path.DirectorySeparatorChar, parts);
    }
}
