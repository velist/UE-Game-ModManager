using System;
using System.Collections.Generic;
using System.Linq;
using UEModManager.Models;
using UEModManager.Services.Detection;
using UEModManager.Services.Gta5;
using UEModManager.Services.InstallLayout;
using UEModManager.Services.Steam;

namespace UEModManager.Services.Games
{
    /// <summary>
    /// 一款内置游戏的定义：一条记录描述一款游戏。
    /// </summary>
    public sealed record GameEntry
    {
        /// <summary>内置游戏名（中文）。它同时是配置、方案、仓库索引的键，不能改。</summary>
        public required string Name { get; init; }

        /// <summary>英文界面下的显示名，也是在 Steam 清单里按标题认游戏时的写法之一。</summary>
        public required string EnglishName { get; init; }

        /// <summary>游戏引擎：决定扩展名白名单、默认 MOD 目录、冲突比对策略（规则在主程序的 EngineProfile）。</summary>
        public required EngineType Engine { get; init; }

        /// <summary>随程序分发的默认图标文件名（<c>Assets/GameIcons/</c> 下）；没有默认图标为 null。</summary>
        public string? IconFile { get; init; }

        /// <summary>
        /// 取默认图标时一并认的旧写法：玩家自建的「剑星（CNS模式）」也用剑星的图标。
        /// 只影响图标，不让这些名字变成内置游戏。
        /// </summary>
        public IReadOnlyList<string> IconAliases { get; init; } = Array.Empty<string>();

        /// <summary>
        /// Steam appid。**只填有出处的**（<c>UEModManager/Assets/GameIcons/SOURCES.md</c> 记着图标取自哪个商店页）；
        /// 没有出处的留空，靠安装目录名与标题匹配，不要凭印象补。
        /// </summary>
        public IReadOnlyList<uint> SteamAppIds { get; init; } = Array.Empty<uint>();

        /// <summary>Steam 上与 <see cref="EnglishName"/> 写法不同的标题（带副标题的全称等）。</summary>
        public IReadOnlyList<string> SteamTitles { get; init; } = Array.Empty<string>();

        /// <summary>
        /// 「启动 exe 不在本体旁边」的游戏的目录约定（启动壳目录 / 本体目录，相对安装根）；
        /// 启动 exe 就是本体的游戏为 null。插件、脚本加载器要装在本体旁边才会被加载，
        /// 插件根由 <see cref="PluginRootResolver"/> 按它算出来。
        /// </summary>
        public GameInstallLayout? InstallLayout { get; init; }
    }

    /// <summary>
    /// 内置游戏名单（纯数据 + 纯查询）。**新增内置游戏 = 在 <see cref="All"/> 里加一条**：
    /// 游戏列表、是否内置、引擎、默认图标、英文显示名、Steam 识别依据都从这里派生，
    /// 不要在别处再写一份名单（<c>GameRegistryGuardTests</c> 会拦）。
    /// </summary>
    public static class GameRegistry
    {
        public const string SkyrimGameName = "上古卷轴5 特别版";
        public const string Cyberpunk2077GameName = "赛博朋克2077";
        public const string PhantomBladeZeroGameName = "影之刃零";

        /// <summary>全部内置游戏，顺序即界面上的展示顺序（社区热度 + 官网展示顺序）。</summary>
        public static IReadOnlyList<GameEntry> All { get; } = new[]
        {
            new GameEntry { Name = "黑神话·悟空", EnglishName = "Black Myth: Wukong", Engine = EngineType.UnrealEngine,
                IconFile = "black-myth-wukong.png", SteamAppIds = new uint[] { 2358720 } },
            new GameEntry { Name = "剑星", EnglishName = "Stellar Blade", Engine = EngineType.UnrealEngine,
                IconFile = "stellar-blade.png", SteamAppIds = new uint[] { 3489700 } },
            new GameEntry { Name = "剑星 (CNS)", EnglishName = "Stellar Blade (CNS)", Engine = EngineType.UnrealEngine,
                IconFile = "stellar-blade.png", IconAliases = new[] { "剑星(CNS)", "剑星(CNS模式)" },
                SteamAppIds = new uint[] { 3489700 }, SteamTitles = new[] { "Stellar Blade" } },
            new GameEntry { Name = "光与影：33号远征队", EnglishName = "Clair Obscur: Expedition 33", Engine = EngineType.UnrealEngine,
                IconFile = "clair-obscur-expedition-33.png", SteamAppIds = new uint[] { 1903340 } },
            new GameEntry { Name = "明末·渊虚之羽", EnglishName = "WUCHANG: Fallen Feathers", Engine = EngineType.UnrealEngine,
                IconFile = "wuchang-fallen-feathers.png", SteamAppIds = new uint[] { 2277560 } },
            // 影之刃零（Steam 实装核对，见 docs/releases/影之刃零-首发接入清单.md）：
            // 启动壳 steam\PBZ.exe，本体 platform\steam\PBZ.exe —— UE4SS 只有装在本体旁边才会被加载
            new GameEntry { Name = PhantomBladeZeroGameName, EnglishName = "Phantom Blade Zero", Engine = EngineType.UnrealEngine,
                IconFile = "phantom-blade-zero.png", SteamAppIds = new uint[] { 4115450 },
                InstallLayout = new GameInstallLayout("steam", @"platform\steam") },
            new GameEntry { Name = "暗黑破坏神4", EnglishName = "Diablo IV", Engine = EngineType.Diablo4Engine,
                IconFile = "diablo-iv.png", SteamAppIds = new uint[] { 2344520 } },
            new GameEntry { Name = "生化危机9", EnglishName = "Resident Evil Requiem", Engine = EngineType.REEngine,
                IconFile = "resident-evil-requiem.png", SteamAppIds = new uint[] { 3764200 } },
            new GameEntry { Name = "识质存在", EnglishName = "PRAGMATA", Engine = EngineType.REEngine,
                IconFile = "pragmata.png", SteamAppIds = new uint[] { 3357650 } },
            new GameEntry { Name = "无主之地4", EnglishName = "Borderlands 4", Engine = EngineType.UnrealEngine,
                IconFile = "borderlands-4.png", SteamAppIds = new uint[] { 1285190 } },
            new GameEntry { Name = "死亡搁浅2", EnglishName = "Death Stranding 2", Engine = EngineType.Decima,
                IconFile = "death-stranding-2.png", SteamAppIds = new uint[] { 3280350 },
                SteamTitles = new[] { "Death Stranding 2: On the Beach" } },
            new GameEntry { Name = "杀戮尖塔2", EnglishName = "Slay the Spire 2", Engine = EngineType.Godot,
                IconFile = "slay-the-spire-2.png", SteamAppIds = new uint[] { 2868840 } },
            // 以下四款的 appid 仓库里没有出处，留空：靠安装目录名与标题匹配；也还没有随程序分发的默认图标
            new GameEntry { Name = Gta5Game.LegacyGameName, EnglishName = "GTA V Legacy", Engine = EngineType.RageEngine,
                SteamTitles = new[] { "Grand Theft Auto V", "Grand Theft Auto V Legacy" } },
            new GameEntry { Name = Gta5Game.EnhancedGameName, EnglishName = "GTA V Enhanced", Engine = EngineType.RageEngine,
                SteamTitles = new[] { "Grand Theft Auto V Enhanced" } },
            new GameEntry { Name = SkyrimGameName, EnglishName = "The Elder Scrolls V: Skyrim Special Edition",
                Engine = EngineType.CreationEngine },
            new GameEntry { Name = Cyberpunk2077GameName, EnglishName = "Cyberpunk 2077", Engine = EngineType.REDengine },
        };

        /// <summary>内置游戏名，顺序同 <see cref="All"/>。</summary>
        public static IReadOnlyList<string> Names { get; } = All.Select(entry => entry.Name).ToArray();

        private static readonly Dictionary<string, GameEntry> ByName =
            All.ToDictionary(entry => entry.Name, StringComparer.OrdinalIgnoreCase);

        private static readonly Dictionary<string, string> IconByNormalizedName = BuildIconTable();

        private static Dictionary<string, string> BuildIconTable()
        {
            var table = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var entry in All)
            {
                if (entry.IconFile == null) continue;
                table[GameNameNormalizer.Normalize(entry.Name)] = entry.IconFile;
                foreach (var alias in entry.IconAliases)
                    table[GameNameNormalizer.Normalize(alias)] = entry.IconFile;
            }
            return table;
        }

        /// <summary>是否是内置游戏名（整名比对、不区分大小写；不去空白，调用方自己决定要不要 Trim）。</summary>
        public static bool IsBuiltIn(string? gameName)
            => gameName != null && ByName.ContainsKey(gameName);

        /// <summary>按内置游戏名查（整名比对、不区分大小写、不去空白）；不是内置游戏返回 null。</summary>
        public static GameEntry? Find(string? gameName)
            => gameName != null && ByName.TryGetValue(gameName, out var entry) ? entry : null;

        /// <summary>
        /// 默认图标文件名。按规范化后的名字查（全角括号/冒号、间隔符 · 的写法差异不影响），
        /// 所以玩家自建的「黑神话悟空」「剑星（CNS模式）」也拿得到图标；查不到返回 null。
        /// </summary>
        public static string? IconFileFor(string? gameName)
            => IconByNormalizedName.TryGetValue(GameNameNormalizer.Normalize(gameName), out var file) ? file : null;

        /// <summary>
        /// 这款游戏在 Steam 清单里的识别依据。
        /// 内置游戏用登记的 appid 与标题；自定义游戏只有玩家起的名字，就拿名字去比安装目录名与标题。
        /// </summary>
        /// <param name="gameName">游戏名（内置或自定义）。</param>
        /// <param name="installDirs">调用方已知的安装目录名（兜底搜索用的那张目录名表）。</param>
        public static SteamGameIdentity SteamIdentityFor(string? gameName, IEnumerable<string>? installDirs = null)
        {
            var name = gameName?.Trim() ?? string.Empty;
            var dirs = (installDirs ?? Array.Empty<string>()).Where(d => !string.IsNullOrWhiteSpace(d)).ToList();
            var titles = new List<string>();
            var entry = Find(name);
            if (entry != null)
            {
                titles.Add(entry.EnglishName);
                titles.AddRange(entry.SteamTitles);
            }
            else if (name.Length > 0)
            {
                titles.Add(name);
                dirs.Add(name);
            }

            return new SteamGameIdentity(
                entry?.SteamAppIds ?? Array.Empty<uint>(),
                dirs.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                titles.Distinct(StringComparer.OrdinalIgnoreCase).ToList());
        }
    }
}
