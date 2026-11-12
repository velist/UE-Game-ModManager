using System;
using System.Collections.Generic;
using System.Linq;

namespace UEModManager.Services.Frameworks
{
    /// <summary>赛博朋克2077 的一个前置框架。</summary>
    /// <param name="Markers">装好后一定存在的文件（相对游戏根，正斜杠），有任意一个就算装了。</param>
    public sealed record FrameworkDefinition(
        string Id, string Name, string Description, string InstallPath, string NexusUrl, IReadOnlyList<string> Markers);

    /// <summary>库里的一个 MOD 及它要装进游戏的文件（相对游戏根）。</summary>
    /// <param name="MentionsCodeware">它的 .reds 脚本里引用了 Codeware（只能读内容判断，路径看不出来）。</param>
    public sealed record FrameworkModInput(
        string PackageKey, string DisplayName, bool IsEnabled, IReadOnlyList<string> RelativePaths, bool MentionsCodeware = false);

    public sealed record FrameworkStatus(
        FrameworkDefinition Definition,
        bool IsInstalled,
        string? ProvidedBy,
        IReadOnlyList<string> RequiredByEnabledMods,
        string? DisabledProviderKey,
        string? DisabledProviderName)
    {
        /// <summary>有启用中的 MOD 要它，它却没装：这些 MOD 进游戏会报错或不生效。</summary>
        public bool IsMissing => !IsInstalled && RequiredByEnabledMods.Count > 0;
    }

    public sealed record FrameworkReport(
        IReadOnlyList<FrameworkStatus> Frameworks,
        IReadOnlyDictionary<string, IReadOnlyList<string>> RequirementsByPackage)
    {
        public IReadOnlyList<FrameworkStatus> Missing => Frameworks.Where(f => f.IsMissing).ToList();

        /// <summary>这个 MOD 需要、但现在没装的框架。</summary>
        public IReadOnlyList<FrameworkStatus> MissingFor(string packageKey)
            => RequirementsByPackage.TryGetValue(packageKey, out var ids)
                ? Frameworks.Where(f => !f.IsInstalled && ids.Contains(f.Definition.Id)).ToList()
                : [];
    }

    /// <summary>
    /// 赛博朋克2077 前置框架检测。纯函数。
    ///
    /// 大部分 MOD 自己不能单独工作，要先装 CET / RED4ext / redscript / ArchiveXL / TweakXL / Codeware。
    /// 一个 MOD 需要哪个框架，从它的文件就能看出来：CET 的脚本目录 → CET，.reds → redscript，
    /// .xl → ArchiveXL，r6/tweaks → TweakXL，red4ext/plugins 下的 dll → RED4ext。
    /// Codeware 从路径看不出，靠 .reds 里的 import 判断。
    /// </summary>
    public static class Cp2077Frameworks
    {
        public const string Cet = "cet";
        public const string Red4ext = "red4ext";
        public const string Redscript = "redscript";
        public const string ArchiveXl = "archivexl";
        public const string TweakXl = "tweakxl";
        public const string Codeware = "codeware";

        private const string CetModsDirectory = "bin/x64/plugins/cyber_engine_tweaks/mods/";

        public static readonly IReadOnlyList<FrameworkDefinition> All =
        [
            new(Cet, "Cyber Engine Tweaks", "Lua 脚本 MOD 的运行环境，很多 MOD 的游戏内菜单靠它",
                "bin/x64/plugins/", "https://www.nexusmods.com/cyberpunk2077/mods/107",
                ["bin/x64/plugins/cyber_engine_tweaks.asi"]),
            new(Red4ext, "RED4ext", "原生插件（dll）加载器，ArchiveXL、TweakXL、Codeware 都依赖它",
                "red4ext/", "https://www.nexusmods.com/cyberpunk2077/mods/2380",
                ["red4ext/RED4ext.dll"]),
            new(Redscript, "redscript", ".reds 脚本编译器，游戏启动时自动编译",
                "engine/ · r6/scripts/", "https://www.nexusmods.com/cyberpunk2077/mods/1511",
                ["engine/tools/scc.exe", "engine/tools/scc_lib.dll"]),
            new(ArchiveXl, "ArchiveXL", "新增服装、发型类 MOD 必需",
                "red4ext/plugins/ArchiveXL/", "https://www.nexusmods.com/cyberpunk2077/mods/4198",
                ["red4ext/plugins/ArchiveXL/ArchiveXL.dll"]),
            new(TweakXl, "TweakXL", "读取 r6/tweaks 下的数值修改",
                "red4ext/plugins/TweakXL/", "https://www.nexusmods.com/cyberpunk2077/mods/4197",
                ["red4ext/plugins/TweakXL/TweakXL.dll"]),
            new(Codeware, "Codeware", "脚本扩展库，大量界面类 MOD 依赖",
                "red4ext/plugins/Codeware/", "https://www.nexusmods.com/cyberpunk2077/mods/7780",
                ["red4ext/plugins/Codeware/Codeware.dll"]),
        ];

        public static FrameworkDefinition Get(string id) => All.First(f => f.Id == id);

        /// <summary>这些文件里装了哪些框架。</summary>
        public static IReadOnlySet<string> Provided(IEnumerable<string> relativePaths)
        {
            var set = new HashSet<string>(relativePaths.Select(Normalize), StringComparer.OrdinalIgnoreCase);
            return All.Where(f => f.Markers.Any(set.Contains)).Select(f => f.Id).ToHashSet();
        }

        /// <summary>这些文件需要哪些框架（不含它自己就带着的框架）。</summary>
        public static IReadOnlyList<string> Required(IEnumerable<string> relativePaths, bool mentionsCodeware = false)
        {
            var paths = relativePaths.Select(Normalize).ToList();
            var required = new HashSet<string>();
            foreach (var p in paths)
            {
                if (p.StartsWith(CetModsDirectory, StringComparison.OrdinalIgnoreCase)) required.Add(Cet);
                if (p.EndsWith(".reds", StringComparison.OrdinalIgnoreCase)) required.Add(Redscript);
                if (p.EndsWith(".xl", StringComparison.OrdinalIgnoreCase)) required.Add(ArchiveXl);
                if (p.StartsWith("r6/tweaks/", StringComparison.OrdinalIgnoreCase)) required.Add(TweakXl);
                if (p.StartsWith("red4ext/plugins/", StringComparison.OrdinalIgnoreCase)
                    && p.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) required.Add(Red4ext);
            }
            if (mentionsCodeware) required.Add(Codeware);
            required.ExceptWith(Provided(paths));
            return All.Select(f => f.Id).Where(required.Contains).ToList();
        }

        /// <summary>redscript 脚本里写了 <c>import Codeware</c> 之类的引用。</summary>
        public static bool ScriptMentionsCodeware(string scriptContent)
            => scriptContent.Contains("Codeware", StringComparison.Ordinal);

        /// <param name="mods">库里所有 MOD（启用的与没启用的）。</param>
        /// <param name="markersOnDisk">游戏目录里实际存在的框架标记文件（相对游戏根）。</param>
        public static FrameworkReport Evaluate(IReadOnlyList<FrameworkModInput> mods, IEnumerable<string> markersOnDisk)
        {
            ArgumentNullException.ThrowIfNull(mods);
            ArgumentNullException.ThrowIfNull(markersOnDisk);

            // 游戏目录里的文件，如果正好是库里某个 MOD 带的，就按那个 MOD 有没有启用算：
            // 复制方式部署过、后来禁用的 MOD，文件要到下次部署才清掉，不能把它算成"已装"。
            var ownedByLibrary = new HashSet<string>(
                mods.SelectMany(m => m.RelativePaths).Select(Normalize), StringComparer.OrdinalIgnoreCase);
            var manual = Provided(markersOnDisk.Select(Normalize).Where(p => !ownedByLibrary.Contains(p)));

            var requirements = mods.ToDictionary(
                m => m.PackageKey,
                m => Required(m.RelativePaths, m.MentionsCodeware),
                StringComparer.OrdinalIgnoreCase);

            var statuses = All.Select(def =>
            {
                var enabledProvider = mods.FirstOrDefault(m => m.IsEnabled && Provided(m.RelativePaths).Contains(def.Id));
                var disabledProvider = mods.FirstOrDefault(m => !m.IsEnabled && Provided(m.RelativePaths).Contains(def.Id));
                var installed = enabledProvider != null || manual.Contains(def.Id);
                var providedBy = enabledProvider?.DisplayName ?? (manual.Contains(def.Id) ? "游戏目录里已有" : null);
                var requiredBy = mods
                    .Where(m => m.IsEnabled && requirements[m.PackageKey].Contains(def.Id))
                    .Select(m => m.DisplayName)
                    .ToList();
                return new FrameworkStatus(def, installed, providedBy, requiredBy,
                    installed ? null : disabledProvider?.PackageKey, installed ? null : disabledProvider?.DisplayName);
            }).ToList();

            return new FrameworkReport(statuses,
                requirements.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase));
        }

        public static string Normalize(string path) => path.Replace('\\', '/').TrimStart('/');
    }
}
