using System;
using System.Collections.Generic;
using System.Linq;

namespace UEModManager.Services.Plugins
{
    public enum PluginKind { Esm, Esp, Esl }

    /// <summary>一个启用中（或者游戏自带）的插件，带上它属于哪个 MOD。</summary>
    public sealed record OwnedPlugin(string FileName, BethesdaPluginHeader? Header, string? PackageKey, string? PackageDisplayName);

    /// <summary>MOD 库里没有启用的 MOD 带的插件：缺前置时从这里找能补上的 MOD。</summary>
    public sealed record LibraryPlugin(string FileName, IReadOnlyList<string> Masters, string PackageKey, string PackageDisplayName);

    public sealed record SkyrimPluginRow(
        string IndexLabel,
        string FileName,
        PluginKind Kind,
        bool IsBaseGame,
        IReadOnlyList<string> Masters,
        IReadOnlyList<string> MissingMasters,
        bool HeaderUnreadable,
        string? PackageDisplayName)
    {
        public bool HasProblem => MissingMasters.Count > 0 || HeaderUnreadable;
    }

    /// <summary>缺的前置在库里能找到时启用哪些 MOD；库里也没有的前置要玩家自己去下载。</summary>
    public sealed record SkyrimPluginFix(
        IReadOnlyList<(string PackageKey, string DisplayName)> PackagesToEnable,
        IReadOnlyList<string> MastersNotInLibrary)
    {
        public bool CanFixAutomatically => PackagesToEnable.Count > 0;
    }

    public sealed record SkyrimPluginReportResult(
        IReadOnlyList<SkyrimPluginRow> Rows,
        int FullCount,
        int LightCount,
        IReadOnlyList<PluginProblem> Problems,
        SkyrimPluginFix Fix)
    {
        public int ProblemPluginCount => Rows.Count(r => r.HasProblem);
        public bool HasBlockingProblems => Problems.Any(p => p.Kind is PluginProblemKind.MissingMaster
            or PluginProblemKind.TooManyFullPlugins or PluginProblemKind.TooManyLightPlugins);
        public bool HasMissingMasters => Problems.Any(p => p.Kind == PluginProblemKind.MissingMaster);
    }

    /// <summary>
    /// 插件顺序页要显示的内容：最终加载顺序里每个插件的序号、类型、前置和问题，
    /// 以及"一键修好"要启用哪些 MOD。纯函数。
    ///
    /// 顺序问题（前置排在后面）不会出现：<see cref="SkyrimLoadOrder"/> 每次都按前置关系重排，
    /// 能出问题的只有"前置根本不在"和"超过名额"。
    /// </summary>
    public static class SkyrimPluginReport
    {
        /// <param name="implicitPlugins">游戏自己加载、不写进 plugins.txt 的插件：本体与 Skyrim.ccc 里的创意俱乐部内容，按加载顺序。</param>
        /// <param name="modPlugins">启用的 MOD 插件，与传给 <see cref="SkyrimLoadOrder.Resolve"/> 的相同。</param>
        /// <param name="libraryPlugins">库里没启用的 MOD 带的插件。</param>
        public static SkyrimPluginReportResult Build(
            IReadOnlyList<string> implicitPlugins,
            IReadOnlyList<OwnedPlugin> modPlugins,
            IReadOnlyCollection<string> availableGamePlugins,
            IReadOnlyList<LibraryPlugin> libraryPlugins)
        {
            ArgumentNullException.ThrowIfNull(implicitPlugins);
            ArgumentNullException.ThrowIfNull(modPlugins);
            ArgumentNullException.ThrowIfNull(availableGamePlugins);
            ArgumentNullException.ThrowIfNull(libraryPlugins);

            var resolved = SkyrimLoadOrder.Resolve(
                modPlugins.Select(p => new PluginCandidate(p.FileName, p.Header)).ToList(), availableGamePlugins);
            var byName = modPlugins
                .GroupBy(p => p.FileName, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var missingByPlugin = resolved.Problems
                .Where(p => p.Kind == PluginProblemKind.MissingMaster && p.Detail != null)
                .GroupBy(p => p.Plugin, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)g.Select(p => p.Detail!).ToList(),
                    StringComparer.OrdinalIgnoreCase);
            var unreadable = resolved.Problems
                .Where(p => p.Kind == PluginProblemKind.UnreadableHeader)
                .Select(p => p.Plugin)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var rows = new List<SkyrimPluginRow>();
            var full = 0;
            var light = 0;
            string NextIndex(PluginKind kind) => kind == PluginKind.Esl
                ? $"FE:{light++:X3}"
                : $"{full++:X2}";

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var name in implicitPlugins)
            {
                if (!seen.Add(name)) continue;
                var kind = KindOf(name, null);
                rows.Add(new SkyrimPluginRow(NextIndex(kind), name, kind, true, [], [], false, null));
            }
            foreach (var name in resolved.Order)
            {
                if (!seen.Add(name)) continue;
                byName.TryGetValue(name, out var owned);
                var kind = KindOf(name, owned?.Header);
                rows.Add(new SkyrimPluginRow(
                    NextIndex(kind), name, kind, false,
                    owned?.Header?.Masters ?? [],
                    missingByPlugin.TryGetValue(name, out var missing) ? missing : [],
                    unreadable.Contains(name),
                    owned?.PackageDisplayName));
            }

            return new SkyrimPluginReportResult(rows, full, light, resolved.Problems,
                PlanFix(resolved, modPlugins, availableGamePlugins, libraryPlugins));
        }

        /// <summary>
        /// 缺的前置在库里由哪个没启用的 MOD 带着，就启用它；启用后它自己的前置也一并补上（逐层找，直到补齐或库里也没有）。
        /// </summary>
        public static SkyrimPluginFix PlanFix(
            SkyrimLoadOrderResult resolved,
            IReadOnlyList<OwnedPlugin> modPlugins,
            IReadOnlyCollection<string> availableGamePlugins,
            IReadOnlyList<LibraryPlugin> libraryPlugins)
        {
            var present = new HashSet<string>(availableGamePlugins, StringComparer.OrdinalIgnoreCase);
            foreach (var m in SkyrimLoadOrder.ImplicitMasters) present.Add(m);
            foreach (var p in modPlugins) present.Add(p.FileName);

            var providers = libraryPlugins
                .GroupBy(p => p.FileName, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var toEnable = new List<(string, string)>();
            var enabledKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var notInLibrary = new List<string>();
            var queue = new Queue<string>(resolved.Problems
                .Where(p => p.Kind == PluginProblemKind.MissingMaster && p.Detail != null)
                .Select(p => p.Detail!));
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            while (queue.Count > 0)
            {
                var master = queue.Dequeue();
                if (!visited.Add(master) || present.Contains(master)) continue;
                if (!providers.TryGetValue(master, out var provider))
                {
                    notInLibrary.Add(master);
                    continue;
                }
                if (enabledKeys.Add(provider.PackageKey))
                {
                    toEnable.Add((provider.PackageKey, provider.PackageDisplayName));
                    // 同一个 MOD 带的其他插件也会一起启用。
                    foreach (var sibling in libraryPlugins.Where(l =>
                                 string.Equals(l.PackageKey, provider.PackageKey, StringComparison.OrdinalIgnoreCase)))
                    {
                        present.Add(sibling.FileName);
                        foreach (var m in sibling.Masters) queue.Enqueue(m);
                    }
                }
            }

            return new SkyrimPluginFix(toEnable, notInLibrary);
        }

        public static PluginKind KindOf(string fileName, BethesdaPluginHeader? header)
        {
            if (fileName.EndsWith(".esl", StringComparison.OrdinalIgnoreCase) || header?.IsLightFlagged == true)
                return PluginKind.Esl;
            if (fileName.EndsWith(".esm", StringComparison.OrdinalIgnoreCase) || header?.IsMasterFlagged == true)
                return PluginKind.Esm;
            return PluginKind.Esp;
        }

        /// <summary>Skyrim.ccc：每行一个创意俱乐部插件名，游戏按这个顺序在本体之后隐式加载（存在的才加载）。</summary>
        public static IReadOnlyList<string> ParseCreationClubList(string? content)
        {
            if (string.IsNullOrEmpty(content)) return [];
            return content
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .Select(l => l.Trim())
                .Where(l => l.Length > 0 && !l.StartsWith('#') && SkyrimLoadOrder.IsPluginFile(l))
                .ToList();
        }
    }
}
