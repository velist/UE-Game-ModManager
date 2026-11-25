using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UEModManager.Models;
using UEModManager.Services.Gta5.Rpf;

namespace UEModManager.Services.Import
{
    /// <summary>导入预览里一个"去向"分组：玩家看得懂的说明 + 落在这里的文件数。</summary>
    public sealed record ImportDestinationGroup(string Label, int FileCount);

    /// <summary>导入前要满足的前置条件（缺了 MOD 装上也不生效）。</summary>
    /// <param name="Id">稳定标识，UI 据此挂一键修复按钮。</param>
    /// <param name="Title">一句话说明缺什么。</param>
    /// <param name="Detail">怎么解决。</param>
    /// <param name="CanAutoFix">管理器能否一键解决。</param>
    public sealed record ImportPrerequisite(string Id, string Title, string Detail, bool CanAutoFix);

    /// <summary>判定前置条件时需要的游戏环境事实（由调用方探测后传入）。</summary>
    /// <param name="Engine">当前游戏引擎。</param>
    /// <param name="IsGta5Enhanced">GTA5 增强版（用 OpenRPF 而不是 OpenIV.asi）。</param>
    /// <param name="HasREFramework">游戏根里已安装 REFramework。</param>
    /// <param name="LooseFileLoaderDisabled">REFramework 配置里明确关掉了 LooseFileLoader。</param>
    /// <param name="HasFile">某个文件名是否已在游戏根，或已在管理器的 MOD 库里。</param>
    public sealed record ImportEnvironment(
        EngineType Engine, bool IsGta5Enhanced, bool HasREFramework, bool LooseFileLoaderDisabled,
        Func<string, bool> HasFile)
    {
        /// <summary>UE 游戏里 UE4SS 没装或装残了（玩家对这款游戏选过「不再提示」时由调用方传 false）。</summary>
        public bool Ue4ssMissing { get; init; }

        /// <summary>当前游戏的安装归位规则，用来认出这批文件里有没有 UE4SS 的脚本 MOD。</summary>
        public InstallLayout.InstallLayoutRules ScriptModRules { get; init; } = InstallLayout.InstallLayoutRules.Empty;
    }

    /// <summary>
    /// 导入预览的展示规则（纯函数）：每个文件"装到哪里"的白话说明，以及导入前要满足的前置条件。
    ///
    /// 预览里的包来自导入流水线的试运行，路径就是实际导入会写的路径；
    /// 这里只负责把路径翻译成玩家能理解的话，不重新推导安装位置。
    /// </summary>
    public static class ImportPreviewRules
    {
        public const string PrerequisiteREFramework = "reframework";
        public const string PrerequisiteUe4ss = "ue4ss";
        public const string PrerequisiteLooseFileLoader = "loose-file-loader";
        public const string PrerequisiteGta5ArchiveLoader = "gta5-archive-loader";
        public const string PrerequisiteScriptHookV = "gta5-scripthookv";
        public const string PrerequisiteScriptHookVDotNet = "gta5-shvdn";
        public const string PrerequisiteAsiLoader = "gta5-asi-loader";
        public const string PrerequisiteRagePluginHook = "gta5-ragepluginhook";

        /// <summary>GTA5 档案补丁的扩展名（与导入服务写的一致）。</summary>
        private const string Gta5PatchExtension = ".gta5patch";

        /// <summary>
        /// 一个文件的去向说明。
        /// </summary>
        /// <param name="engine">当前游戏引擎。</param>
        /// <param name="kind">所属包的类型（MOD 进 MOD 目录，插件/配置相对游戏根）。</param>
        /// <param name="relativeTargetPath">包内目标相对路径（Artifact.RelativeTargetPath）。</param>
        /// <param name="targetRootPath">插件/配置包的安装根（相对游戏根），没有为 null。</param>
        /// <param name="fileName">
        /// 仓库里的文件名（Artifact.FileName）。GTA5 的档案补丁目标路径就是档案本身（<c>mods\update\update.rpf</c>），
        /// 只有文件名带 <c>.gta5patch</c>，据此区分"整份副本"和"写进档案的修改"。
        /// </param>
        public static string DescribeDestination(
            EngineType engine, PackageKind kind, string relativeTargetPath, string? targetRootPath, string? fileName = null)
        {
            var parts = Split(relativeTargetPath);
            var first = parts.Length > 1 ? parts[0] : string.Empty;

            // RE 的包一律相对游戏根记位置（pak 也是 pak_mods/<包名>/x.pak），按路径说去处，不按包类型猜：
            // 一个 MOD 包里可以同时有 pak、reframework 脚本与 natives 资源。
            // 不带目录的 pak 是旧数据（相对 MOD 目录），MOD 目录对 RE 固定是 pak_mods。
            var rePak = engine == EngineType.REEngine
                && (Is(first, ReEngineModLayout.PakModsDirectory) || (kind == PackageKind.Mod && parts.Length <= 1));
            if (rePak) return "pak_mods 文件夹（由 REFramework 加载）";

            if (kind == PackageKind.Mod && engine != EngineType.REEngine)
            {
                return engine switch
                {
                    EngineType.UnrealEngine => "MOD 目录（~mods）",
                    _ => "MOD 目录",
                };
            }

            switch (engine)
            {
                case EngineType.REEngine:
                    if (Is(first, ReEngineModLayout.NativesDirectory)) return "natives 文件夹（松散文件，由 REFramework 的 LooseFileLoader 读取）";
                    if (Is(first, ReEngineModLayout.REFrameworkDirectory))
                    {
                        return parts.Length > 2 && Is(parts[1], "autorun")
                            ? "reframework\\autorun（REFramework 脚本）"
                            : "reframework 文件夹（REFramework 插件）";
                    }
                    return "游戏根目录";

                case EngineType.RageEngine:
                    if (IsArchivePatch(relativeTargetPath, fileName))
                    {
                        var archive = relativeTargetPath.EndsWith(Gta5PatchExtension, StringComparison.OrdinalIgnoreCase)
                            ? relativeTargetPath[..^Gta5PatchExtension.Length]
                            : relativeTargetPath;
                        return $"写进 {Gta5ArchivePaths.Normalize(archive)}（mods 里的副本，原版不动）";
                    }
                    if (Is(first, Gta5ModLayout.ModsDirectory)) return "mods 文件夹（OpenIV.asi / OpenRPF 加载，原版不动）";
                    if (Is(first, Gta5ModLayout.ScriptsDirectory)) return "scripts 文件夹（ScriptHookVDotNet 脚本）";
                    if (Is(first, Gta5ModLayout.PluginsDirectory) || Is(first, Gta5ModLayout.LspdfrDirectory))
                        return "plugins / lspdfr（RagePluginHook 加载）";
                    return "游戏根目录";
            }

            var root = targetRootPath?.Trim().Trim('\\', '/');
            if (!string.IsNullOrEmpty(root)) return $"游戏目录\\{root.Replace('/', '\\')}";
            return string.IsNullOrEmpty(first) ? "游戏根目录" : $"游戏目录\\{first}";
        }

        /// <summary>把一个包的文件按去向分组，保持首次出现顺序。</summary>
        public static IReadOnlyList<ImportDestinationGroup> GroupDestinations(
            EngineType engine, PackageKind kind, IEnumerable<(string RelativeTargetPath, string? FileName)> files,
            string? targetRootPath)
        {
            var order = new List<string>();
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var (path, fileName) in files)
            {
                var label = DescribeDestination(engine, kind, path, targetRootPath, fileName);
                if (!counts.ContainsKey(label))
                {
                    counts[label] = 0;
                    order.Add(label);
                }
                counts[label]++;
            }
            return order.Select(l => new ImportDestinationGroup(l, counts[l])).ToList();
        }

        /// <summary>
        /// 判定这批文件装上后要生效还缺什么。
        /// </summary>
        /// <param name="environment">游戏环境事实。</param>
        /// <param name="targets">将要导入的全部文件（包类型 + 目标相对路径）。</param>
        public static IReadOnlyList<ImportPrerequisite> CheckPrerequisites(
            ImportEnvironment environment, IReadOnlyCollection<(PackageKind Kind, string RelativeTargetPath)> targets)
        {
            ArgumentNullException.ThrowIfNull(environment);
            ArgumentNullException.ThrowIfNull(targets);
            var result = new List<ImportPrerequisite>();
            if (targets.Count == 0) return result;

            // 这批文件自己带了某个运行时，也算满足
            var provided = new HashSet<string>(
                targets.Select(t => Path.GetFileName(t.RelativeTargetPath)), StringComparer.OrdinalIgnoreCase);
            bool Has(string fileName) => provided.Contains(fileName) || environment.HasFile(fileName);
            bool HasAny(Func<string, bool> match) => provided.Any(match);

            switch (environment.Engine)
            {
                case EngineType.UnrealEngine:
                {
                    // 只有脚本 MOD（Lua / C++）用得上 UE4SS；pak、配置不提示。
                    // 这批文件自己带着 UE4SS 本体时 ScriptModNames 给空（整批算加载器本体），同样不提示。
                    if (environment.Ue4ssMissing
                        && Loaders.Ue4ssLoader.ScriptModNames(
                            targets.Where(t => t.Kind != PackageKind.Mod).Select(t => t.RelativeTargetPath),
                            environment.ScriptModRules).Count > 0)
                    {
                        result.Add(new(PrerequisiteUe4ss,
                            "没有安装 UE4SS，脚本 MOD 要靠它加载",
                            "点「一键安装」自动下载安装官方通用版，也可以先导入，之后在主界面安装。部分游戏需要 MOD 作者指定的版本，以 MOD 说明为准。",
                            true));
                    }
                    break;
                }

                case EngineType.REEngine:
                {
                    if (!environment.HasREFramework && !Has("dinput8.dll"))
                    {
                        result.Add(new(PrerequisiteREFramework,
                            "没有安装 REFramework，这款游戏的 MOD 都要靠它加载",
                            "点「一键安装」自动下载安装，也可以先导入，之后在主界面安装。", true));
                    }

                    // 不看包类型：带 pak 的 MOD 包里也可以有 natives 松散文件
                    var hasNatives = targets.Any(t =>
                        Is(Split(t.RelativeTargetPath).FirstOrDefault(), ReEngineModLayout.NativesDirectory));
                    if (hasNatives && environment.LooseFileLoaderDisabled)
                    {
                        result.Add(new(PrerequisiteLooseFileLoader,
                            "REFramework 的松散文件加载（LooseFileLoader）是关着的，natives 里的 MOD 不会生效",
                            "点「一键开启」改好 REFramework 的配置。", true));
                    }
                    break;
                }

                case EngineType.RageEngine:
                {
                    var toMods = targets.Any(t => Is(Split(t.RelativeTargetPath).FirstOrDefault(), Gta5ModLayout.ModsDirectory)
                        || t.RelativeTargetPath.EndsWith(Gta5PatchExtension, StringComparison.OrdinalIgnoreCase));
                    if (toMods)
                    {
                        var loader = environment.IsGta5Enhanced ? "OpenRPF.asi" : "OpenIV.asi";
                        if (!Has(loader))
                        {
                            result.Add(new(PrerequisiteGta5ArchiveLoader,
                                $"游戏目录里没有 {loader}，mods 文件夹里的修改不会被游戏读取",
                                environment.IsGta5Enhanced
                                    ? "增强版需要 OpenRPF：从 gta5-mods.com 下载 OpenRPF，把压缩包拖进管理器导入即可。"
                                    : "传承版需要 OpenIV.asi：在 OpenIV 里点「工具 → ASI 管理器」安装 OpenIV.asi，或把含 OpenIV.asi 的压缩包拖进管理器导入。",
                                false));
                        }
                    }

                    var rootAsi = targets.Any(t => Split(t.RelativeTargetPath).Length == 1
                        && t.RelativeTargetPath.EndsWith(".asi", StringComparison.OrdinalIgnoreCase));
                    if ((toMods || rootAsi) && !Has("dinput8.dll"))
                        result.Add(AsiLoaderMissing());

                    var scripts = targets.Any(t => Is(Split(t.RelativeTargetPath).FirstOrDefault(), Gta5ModLayout.ScriptsDirectory));
                    if (scripts && !HasAny(f => f.StartsWith("ScriptHookVDotNet", StringComparison.OrdinalIgnoreCase)
                                                && f.EndsWith(".asi", StringComparison.OrdinalIgnoreCase))
                        && !environment.HasFile("ScriptHookVDotNet.asi"))
                    {
                        result.Add(new(PrerequisiteScriptHookVDotNet,
                            "没有安装 ScriptHookVDotNet，scripts 里的脚本不会运行",
                            environment.IsGta5Enhanced
                                ? "增强版目前只有社区版 ScriptHookVDotNet Enhanced，下载后把压缩包拖进管理器导入。"
                                : "从 GitHub 的 scripthookvdotnet 发布页下载，把压缩包拖进管理器导入。",
                            false));
                    }

                    // OpenIV.asi / OpenRPF.asi 不依赖 ScriptHookV，其余 .asi 脚本大多依赖
                    var needsShv = scripts || targets.Any(t => Split(t.RelativeTargetPath).Length == 1
                        && t.RelativeTargetPath.EndsWith(".asi", StringComparison.OrdinalIgnoreCase)
                        && !t.RelativeTargetPath.StartsWith("Open", StringComparison.OrdinalIgnoreCase));
                    if (needsShv && !Has("ScriptHookV.dll"))
                    {
                        result.Add(new(PrerequisiteScriptHookV,
                            "没有安装 ScriptHookV，脚本类 MOD 大多需要它",
                            "从 dev-c.com 下载与当前游戏版本对应的 ScriptHookV（作者不允许转载，管理器不能代为下载），把压缩包拖进管理器导入。游戏更新后需要等它跟着更新。",
                            false));
                    }

                    if (targets.Any(t => Is(Split(t.RelativeTargetPath).FirstOrDefault(), Gta5ModLayout.PluginsDirectory)
                                         || Is(Split(t.RelativeTargetPath).FirstOrDefault(), Gta5ModLayout.LspdfrDirectory))
                        && !Has("RAGEPluginHook.exe"))
                    {
                        result.Add(new(PrerequisiteRagePluginHook,
                            "没有安装 RagePluginHook，plugins / lspdfr 里的插件不会加载",
                            "下载 LSPDFR / RagePluginHook 后导入，并用 RAGEPluginHook.exe 启动游戏。", false));
                    }
                    break;
                }
            }

            // ScriptHookV 自带 dinput8.dll：已经提示装 ScriptHookV 时，不再单独提示缺 ASI 加载器
            if (result.Any(p => p.Id == PrerequisiteScriptHookV))
                result.RemoveAll(p => p.Id == PrerequisiteAsiLoader);

            // 同一个缺项只说一次
            return result.GroupBy(p => p.Id).Select(g => g.First()).ToList();

            static ImportPrerequisite AsiLoaderMissing() => new(PrerequisiteAsiLoader,
                "游戏目录里没有 ASI 加载器（dinput8.dll），.asi 插件不会被加载",
                "ScriptHookV 自带 dinput8.dll：装上 ScriptHookV 即可。", false);
        }

        private static bool IsArchivePatch(string relativeTargetPath, string? fileName)
            => relativeTargetPath.EndsWith(Gta5PatchExtension, StringComparison.OrdinalIgnoreCase)
               || (fileName?.EndsWith(Gta5PatchExtension, StringComparison.OrdinalIgnoreCase) ?? false);

        private static bool Is(string? segment, string name)
            => string.Equals(segment, name, StringComparison.OrdinalIgnoreCase);

        private static string[] Split(string? path)
            => (path ?? string.Empty).Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
    }
}
