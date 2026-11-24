using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UEModManager.Models;

namespace UEModManager.Services.Import
{
    /// <summary>对一个旧包要做的事。</summary>
    public enum ReEngineRepairAction
    {
        /// <summary>改正文件的安装位置（包留着，文件换地方）。</summary>
        Retarget,

        /// <summary>整个包装不出任何有用的文件（只有 <c>modinfo.ini</c> / 预览图），移出列表。</summary>
        Remove
    }

    /// <summary>
    /// 一个旧包的修复方案。
    /// </summary>
    /// <param name="PackageKey">包键。</param>
    /// <param name="Action">改位置还是移除。</param>
    /// <param name="Kind">修复后的包类型。</param>
    /// <param name="Targets">制品 Id → 修复后相对游戏根的位置；不在表里的制品不再部署（元数据）。</param>
    /// <param name="DisplayName">修复后的显示名；null 表示不改。</param>
    public sealed record ReEnginePackageRepair(
        string PackageKey,
        ReEngineRepairAction Action,
        PackageKind Kind,
        IReadOnlyDictionary<Guid, string> Targets,
        string? DisplayName);

    /// <summary>
    /// RE 引擎旧包的落位修复（纯函数）。
    ///
    /// 2.1.x 没有 RE 的布局规则，生化危机9 的 MOD 是按"通用引擎"导入的，留下四类装了也不生效的包
    /// （取自真实玩家的诊断包）：
    /// <list type="bullet">
    /// <item><b>锚点目录被当成包装目录剥掉</b>：压缩包顶层就是 <c>reframework/</c> 或 <c>natives/</c> 时，
    /// 那一层成了包名（<c>reframework</c>、<c>reframework_2</c>、<c>natives</c>），文件落到
    /// <c>&lt;游戏根&gt;\autorun\x.lua</c>、<c>&lt;游戏根&gt;\STM\...</c>，少了最要紧的一层。</item>
    /// <item><b>pak 进了"MOD 路径"</b>：<c>&lt;MOD 路径&gt;\&lt;包名&gt;\x.pak</c>，而 MOD 路径是玩家随手填的目录。
    /// 这一类不用改包 —— MOD 目录现在固定是 <c>pak_mods</c>，只需要把旧目录里的文件撤掉（调用方按部署清单做）。</item>
    /// <item><b>Fluffy 的 <c>modinfo.ini</c> 与预览图单独成包</b>，被复制进游戏根。</item>
    /// <item><b>单独导入的 <c>modinfo.ini</c></b> 按 UE 的默认目录装到 <c>Content\Paks\~mods</c>、
    /// <c>Saved\Config\WindowsNoEditor</c> —— RE 游戏根本没有这些目录。</item>
    /// </list>
    /// 规则只改能确定的：认不出的包原样留着，由玩家自己决定。对已经修好的包再跑一遍不产生任何方案。
    /// </summary>
    public static class ReEngineLegacyRepairPlanner
    {
        /// <summary>被剥掉后会变成包名的锚点目录。</summary>
        private static readonly string[] StrippedAnchors =
            [ReEngineModLayout.NativesDirectory, ReEngineModLayout.REFrameworkDirectory];

        /// <summary>撞名时导入加的序号后缀：<c>reframework_2</c>。</summary>
        private static readonly Regex NumericSuffix = new(@"_\d+$", RegexOptions.CultureInvariant);

        /// <summary>
        /// 给出需要修复的包。不需要动的包不在结果里。
        /// </summary>
        /// <param name="packages">当前游戏（RE 引擎）的全部包。</param>
        public static IReadOnlyList<ReEnginePackageRepair> Plan(IEnumerable<Package> packages)
        {
            if (packages == null) throw new ArgumentNullException(nameof(packages));

            var repairs = new List<ReEnginePackageRepair>();
            foreach (var package in packages)
            {
                var repair = PlanOne(package);
                if (repair != null) repairs.Add(repair);
            }
            return repairs;
        }

        /// <summary>
        /// 按修复方案生成替换用的包（包键、Id、仓库里的文件都不变，只改安装位置与类型）。
        /// </summary>
        public static Package Apply(Package package, ReEnginePackageRepair repair)
        {
            if (package == null) throw new ArgumentNullException(nameof(package));
            if (repair == null) throw new ArgumentNullException(nameof(repair));
            if (repair.Action != ReEngineRepairAction.Retarget)
                throw new InvalidOperationException("只有改位置的方案能生成替换包");

            var artifacts = new List<PackageArtifact>();
            foreach (var artifact in package.Artifacts)
            {
                if (!repair.Targets.TryGetValue(artifact.Id, out var target))
                {
                    // 包自己的预览图（不部署）留着；其余不在表里的是 modinfo.ini 之类，不再登记
                    if (artifact.ArtifactType == ArtifactType.PreviewImage) artifacts.Add(artifact);
                    continue;
                }

                artifacts.Add(new PackageArtifact
                {
                    Id = artifact.Id,
                    PackageId = artifact.PackageId,
                    RelativeSourcePath = artifact.RelativeSourcePath,
                    RelativeTargetPath = target,
                    FileName = artifact.FileName,
                    FileSize = artifact.FileSize,
                    FileHash = artifact.FileHash,
                    ArtifactType = PayloadType(artifact.ArtifactType, target),
                });
            }

            return new Package
            {
                Id = package.Id,
                PackageKey = package.PackageKey,
                DisplayName = repair.DisplayName ?? package.DisplayName,
                Version = package.Version,
                Note = package.Note,
                PreviewImagePath = package.PreviewImagePath,
                Kind = repair.Kind,
                Tags = [.. package.Tags],
                Artifacts = artifacts,
                ContentHash = package.ContentHash,
                TotalSize = package.TotalSize,
                ImportSourcePath = package.ImportSourcePath,
                ImportedAt = package.ImportedAt,
                LastModified = package.LastModified,
                HostGameName = package.HostGameName,
                // RE 的位置全部相对游戏根：不再套"安装目录"，也不套包目录
                TargetRootPath = null,
                PreservesInstallLayout = true,
            };
        }

        /// <summary>
        /// 游戏资源树里的图片是载荷（脚本界面用的 <c>reframework/images/x.png</c>），不是包的预览图。
        /// 旧导入按扩展名把它标成预览图，而预览图不部署 —— 脚本的界面图就这么丢了。
        /// </summary>
        public static ArtifactType PayloadType(ArtifactType type, string installPath)
            => type == ArtifactType.PreviewImage && IsUnderGameTree(installPath) ? ArtifactType.Other : type;

        private static ReEnginePackageRepair? PlanOne(Package package)
        {
            if (package.Artifacts.Count == 0) return null;
            var deployable = package.Artifacts.Where(a => a.ArtifactType != ArtifactType.PreviewImage).ToList();

            // MOD 包（pak）不用改：旧包记的是相对 MOD 目录的文件名，而 RE 的 MOD 目录现在固定是 pak_mods
            // （EngineProfile.FixedModDirectory），部署出来就是 pak_mods/<包名>/x.pak。
            // 留在旧"MOD 路径"下的那份已部署文件由调用方按部署清单撤掉。
            if (package.Kind == PackageKind.Mod) return null;

            return package.PreservesInstallLayout
                ? PlanLayoutPackage(package)
                : PlanLoosePackage(package, deployable);
        }

        /// <summary>保留目录结构的旧包：补回被剥掉的锚点层，剔掉元数据。</summary>
        private static ReEnginePackageRepair? PlanLayoutPackage(Package package)
        {
            var anchor = DetectStrippedAnchor(package);
            var targets = new Dictionary<Guid, string>();
            var changed = !string.IsNullOrWhiteSpace(package.TargetRootPath);

            foreach (var artifact in package.Artifacts)
            {
                var current = artifact.RelativeTargetPath;
                var resolved = anchor != null
                    ? anchor + Path.DirectorySeparatorChar + Normalize(current)
                    : ReEngineModLayout.ResolveInstallPath(Normalize(current));

                if (artifact.ArtifactType == ArtifactType.PreviewImage && !IsUnderGameTree(resolved))
                    continue; // 包的预览图，本来就不部署

                if (ReEngineModLayout.IsMetadata(resolved))
                {
                    changed = true; // modinfo.ini / 游戏资源树外的图片：不该进游戏目录
                    continue;
                }

                targets[artifact.Id] = resolved;
                if (!SamePath(resolved, current) || PayloadType(artifact.ArtifactType, resolved) != artifact.ArtifactType)
                    changed = true;
            }

            if (targets.Count == 0)
                return new ReEnginePackageRepair(package.PackageKey, ReEngineRepairAction.Remove, package.Kind, targets, null);

            // natives / reframework 载荷是"由 REFramework 加载的插件"；标成配置会被键级合并（.json / .ini）
            var kind = targets.Values.Any(IsUnderGameTree) ? PackageKind.Plugin : package.Kind;
            if (kind != package.Kind) changed = true;
            if (!changed) return null;

            return new ReEnginePackageRepair(package.PackageKey, ReEngineRepairAction.Retarget, kind, targets,
                anchor != null ? DescriptiveName(package, anchor) : null);
        }

        /// <summary>单文件导入的旧包（带"安装目录"、不保留布局）。</summary>
        private static ReEnginePackageRepair? PlanLoosePackage(Package package, List<PackageArtifact> deployable)
        {
            if (deployable.Count == 0) return null;

            // 单独导入的 modinfo.ini：它只是 Fluffy 给 MOD 写的说明，装到哪里都没用
            if (deployable.All(a => ReEngineModLayout.IsModInfoFile(a.RelativeTargetPath)))
            {
                return new ReEnginePackageRepair(package.PackageKey, ReEngineRepairAction.Remove, package.Kind,
                    new Dictionary<Guid, string>(), null);
            }

            // 单独导入的 .lua：REFramework 只从 reframework/autorun 加载脚本
            if (deployable.Count == 1
                && !HasDirectory(deployable[0].RelativeTargetPath)
                && deployable[0].RelativeTargetPath.EndsWith(".lua", StringComparison.OrdinalIgnoreCase))
            {
                var target = ReEngineModLayout.ResolveInstallPath(deployable[0].RelativeTargetPath);
                return new ReEnginePackageRepair(package.PackageKey, ReEngineRepairAction.Retarget, PackageKind.Plugin,
                    new Dictionary<Guid, string> { [deployable[0].Id] = target }, null);
            }

            return null;
        }

        /// <summary>
        /// 包名就是被剥掉的锚点目录名（<c>natives</c>、<c>reframework_2</c>），且内容对得上时返回那个锚点。
        ///
        /// 光看包名不够：从 <c>REFramework.zip</c> 导入的 REFramework 本体也叫 REFramework，
        /// 它的 <c>dinput8.dll</c> 本来就该在游戏根。所以还要求每个文件都带目录、且不含加载器本体。
        /// </summary>
        private static string? DetectStrippedAnchor(Package package)
        {
            var stem = NumericSuffix.Replace(package.PackageKey ?? string.Empty, string.Empty);
            var anchor = StrippedAnchors.FirstOrDefault(a => a.Equals(stem, StringComparison.OrdinalIgnoreCase));
            if (anchor == null) return null;

            foreach (var artifact in package.Artifacts)
            {
                var path = artifact.RelativeTargetPath;
                if (!HasDirectory(path)) return null;       // 根上的文件：不是从锚点目录里出来的
                if (IsUnderGameTree(path)) return null;     // 已经带着锚点层
            }
            return anchor;
        }

        /// <summary>
        /// 给"natives""reframework_2"这种看不出是什么的包起个能认的名字：来源压缩包名 + 这一部分是什么。
        /// 玩家自己改过名的不动。
        /// </summary>
        private static string? DescriptiveName(Package package, string anchor)
        {
            if (!string.Equals(package.DisplayName, package.PackageKey, StringComparison.Ordinal)) return null;
            var source = Path.GetFileNameWithoutExtension(package.ImportSourcePath ?? string.Empty);
            return string.IsNullOrWhiteSpace(source) ? null : $"{source} ({anchor})";
        }

        private static bool IsUnderGameTree(string path)
        {
            var parts = Normalize(path).Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
            return parts.Length > 1
                   && (parts[0].Equals(ReEngineModLayout.NativesDirectory, StringComparison.OrdinalIgnoreCase)
                       || parts[0].Equals(ReEngineModLayout.REFrameworkDirectory, StringComparison.OrdinalIgnoreCase));
        }

        private static bool HasDirectory(string path)
            => Normalize(path).Contains(Path.DirectorySeparatorChar);

        private static bool SamePath(string a, string b)
            => string.Equals(Normalize(a), Normalize(b), StringComparison.OrdinalIgnoreCase);

        private static string Normalize(string path)
            => (path ?? string.Empty).Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar)
                .Trim(Path.DirectorySeparatorChar);
    }
}
