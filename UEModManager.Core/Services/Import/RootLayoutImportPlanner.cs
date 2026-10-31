using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UEModManager.Models;
using UEModManager.Services.Vfs;

namespace UEModManager.Services.Import
{
    /// <summary>
    /// "按游戏根布局导入"的规则：MOD 文件的路径一律相对游戏根，靠目录锚点认出该放哪里。
    ///
    /// 适用于只认固定目录的游戏（上古卷轴5 的 <c>Data/</c>、赛博朋克2077 的 <c>archive/pc/mod/</c>、
    /// <c>r6/scripts/</c>……）。这些游戏的 MOD 压缩包大多直接按游戏根打包，或者少一层（老滚的
    /// <c>textures/</c>、<c>meshes/</c> 省掉了 <c>Data/</c>），外面常再包一层 MOD 名目录。
    /// </summary>
    public sealed class RootLayoutRules
    {
        /// <summary>游戏根下的一级目录。路径里出现它，就从它开始算游戏根相对路径。</summary>
        public IReadOnlyList<string> RootDirectories { get; init; } = [];

        /// <summary>省掉了 <see cref="ContentPrefix"/> 的内容目录（老滚的 meshes/textures/…）：命中时补上前缀。</summary>
        public IReadOnlyList<string> ContentDirectories { get; init; } = [];
        public string ContentPrefix { get; init; } = "";

        /// <summary>放在游戏根的已知文件（通配符，只看文件名），如 SKSE 加载器、ENB 的代理 DLL。</summary>
        public IReadOnlyList<string> RootFilePatterns { get; init; } = [];

        /// <summary>没有任何目录线索的散文件，按扩展名的默认落点（相对游戏根）。</summary>
        public IReadOnlyDictionary<string, string> LooseFileDestinations { get; init; } = new Dictionary<string, string>();

        /// <summary>游戏本体加载的主要 MOD 文件扩展名：含有它们的包算"MOD"。</summary>
        public IReadOnlyList<string> PrimaryModExtensions { get; init; } = [];

        /// <summary>代码类扩展名：不含主要 MOD 文件但含这些的包算"插件"。</summary>
        public IReadOnlyList<string> PluginExtensions { get; init; } = [];

        /// <summary>游戏官方 MOD 格式里需要额外工具部署的目录（2077 的 REDmod：mods/&lt;名&gt;/info.json）。</summary>
        public string? RedModDirectory { get; init; }
    }

    public enum RootLayoutRefusal
    {
        None,
        /// <summary>带 FOMOD 安装向导（fomod/ModuleConfig.xml）：选项决定装哪些文件，不能直接全装。</summary>
        FomodInstaller,
        /// <summary>2077 官方 REDmod 格式：需要 redMod deploy，暂不支持。</summary>
        RedMod,
        /// <summary>一个文件都认不出该放哪。</summary>
        NothingRecognized
    }

    public sealed record RootLayoutFile(string SourceRelativePath, string TargetRelativePath);

    public sealed record RootLayoutImportPlan(
        RootLayoutRefusal Refusal,
        IReadOnlyList<RootLayoutFile> Files,
        IReadOnlyList<string> Skipped,
        PackageKind Kind);

    /// <summary>
    /// 按 <see cref="RootLayoutRules"/> 为一次导入（一个压缩包 / 文件夹 / 散文件）算出每个文件在游戏根下的位置。纯函数。
    /// </summary>
    public static class RootLayoutImportPlanner
    {
        /// <param name="relativePaths">相对解压根 / 文件夹根的路径，分隔符 / 或 \ 均可。</param>
        public static RootLayoutImportPlan Plan(IReadOnlyList<string> relativePaths, RootLayoutRules rules)
        {
            ArgumentNullException.ThrowIfNull(relativePaths);
            ArgumentNullException.ThrowIfNull(rules);

            var split = relativePaths
                .Select(p => (Original: p, Segments: p.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries)))
                .Where(p => p.Segments.Length > 0)
                .ToList();

            if (split.Any(p => IsFomodConfig(p.Segments)))
                return Refuse(RootLayoutRefusal.FomodInstaller);

            var files = new List<RootLayoutFile>();
            var skipped = new List<string>();
            var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var (original, segments) in split)
            {
                // fomod/ 里只剩 info.xml、截图之类的元数据，不属于游戏文件。
                if (segments.Take(segments.Length - 1).Any(s => s.Equals("fomod", StringComparison.OrdinalIgnoreCase)))
                {
                    skipped.Add(original);
                    continue;
                }

                var target = ResolveTarget(segments, rules);
                if (target == null || !targets.Add(target))
                {
                    skipped.Add(original);
                    continue;
                }
                files.Add(new RootLayoutFile(original, target));
            }

            if (rules.RedModDirectory is { } redMod && files.Any(f => IsRedModManifest(f.TargetRelativePath, redMod)))
                return Refuse(RootLayoutRefusal.RedMod);

            if (files.Count == 0)
                return new RootLayoutImportPlan(RootLayoutRefusal.NothingRecognized, [], skipped, PackageKind.Mod);

            return new RootLayoutImportPlan(RootLayoutRefusal.None, files, skipped, DetermineKind(files, rules));
        }

        private static string? ResolveTarget(string[] segments, RootLayoutRules rules)
        {
            // 从左往右找第一个锚点目录：外层的 MOD 名包装目录都在它左边。
            for (var i = 0; i < segments.Length - 1; i++)
            {
                var root = Match(rules.RootDirectories, segments[i]);
                if (root != null)
                    return Join(root, segments.Skip(i + 1));

                var content = Match(rules.ContentDirectories, segments[i]);
                if (content != null)
                    return Join(rules.ContentPrefix, segments.Skip(i));
            }

            var fileName = segments[^1];
            if (rules.RootFilePatterns.Any(p => PathGlob.IsMatch(p, fileName)))
                return fileName;

            var extension = Path.GetExtension(fileName);
            if (extension.Length > 0 && rules.LooseFileDestinations.TryGetValue(extension.ToLowerInvariant(), out var destination))
                return Join(destination, [fileName]);

            return null;
        }

        private static PackageKind DetermineKind(IReadOnlyList<RootLayoutFile> files, RootLayoutRules rules)
        {
            bool Has(IReadOnlyList<string> extensions) => files.Any(f =>
                extensions.Contains(Path.GetExtension(f.TargetRelativePath), StringComparer.OrdinalIgnoreCase));

            if (Has(rules.PrimaryModExtensions)) return PackageKind.Mod;
            if (Has(rules.PluginExtensions)) return PackageKind.Plugin;
            // 贴图、模型这类松散资源也是 MOD。
            return PackageKind.Mod;
        }

        private static bool IsFomodConfig(string[] segments)
            => segments.Length >= 2
               && segments[^2].Equals("fomod", StringComparison.OrdinalIgnoreCase)
               && segments[^1].Equals("ModuleConfig.xml", StringComparison.OrdinalIgnoreCase);

        private static bool IsRedModManifest(string target, string redModDirectory)
        {
            var parts = target.Split('/');
            return parts.Length == 3
                   && parts[0].Equals(redModDirectory, StringComparison.OrdinalIgnoreCase)
                   && parts[2].Equals("info.json", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>返回规则里的规范写法（老滚 Data 不管包里写成 data 还是 DATA，都统一）。</summary>
        private static string? Match(IReadOnlyList<string> names, string segment)
            => names.FirstOrDefault(n => n.Equals(segment, StringComparison.OrdinalIgnoreCase));

        private static string Join(string prefix, IEnumerable<string> rest)
        {
            var parts = rest.ToList();
            if (!string.IsNullOrEmpty(prefix)) parts.Insert(0, prefix);
            return string.Join('/', parts);
        }

        private static RootLayoutImportPlan Refuse(RootLayoutRefusal refusal)
            => new(refusal, [], [], PackageKind.Mod);
    }

    /// <summary>内置游戏的根布局规则。</summary>
    public static class GameRootLayouts
    {
        public static readonly RootLayoutRules Cyberpunk2077 = new()
        {
            RootDirectories = ["archive", "bin", "r6", "red4ext", "engine", "mods"],
            LooseFileDestinations = new Dictionary<string, string>
            {
                [".archive"] = "archive/pc/mod",
                [".xl"] = "archive/pc/mod",
                [".reds"] = "r6/scripts",
                [".yaml"] = "r6/tweaks",
                [".yml"] = "r6/tweaks",
                [".tweak"] = "r6/tweaks",
            },
            PrimaryModExtensions = [".archive", ".xl"],
            PluginExtensions = [".dll", ".asi", ".lua", ".reds", ".exe"],
            RedModDirectory = "mods",
        };

        public static readonly RootLayoutRules SkyrimSpecialEdition = new()
        {
            RootDirectories = ["Data", "enbseries", "reshade-shaders"],
            ContentPrefix = "Data",
            ContentDirectories =
            [
                "meshes", "textures", "scripts", "interface", "sound", "music", "seq", "skse", "strings",
                "video", "shaders", "lodsettings", "grass", "materials", "nemesis_engine", "calientetools",
                "tools", "dialogueviews", "distantlod", "lod", "trees", "terrain", "facegen", "source",
                "platform", "netscriptframework", "mcm", "fonts",
            ],
            RootFilePatterns =
            [
                "skse64_*.exe", "skse64_*.dll", "d3d11.dll", "d3dcompiler_46e.dll", "dxgi.dll", "dinput8.dll",
                "enb*.ini", "enb*.fx", "enbhost.exe", "enbseries.ini", "reshade*.ini",
            ],
            LooseFileDestinations = new Dictionary<string, string>
            {
                [".esp"] = "Data",
                [".esm"] = "Data",
                [".esl"] = "Data",
                [".bsa"] = "Data",
            },
            PrimaryModExtensions = [".esp", ".esm", ".esl", ".bsa"],
            PluginExtensions = [".dll", ".exe"],
        };
    }
}
