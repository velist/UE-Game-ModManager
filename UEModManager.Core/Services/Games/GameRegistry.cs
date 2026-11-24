using System;
using System.Collections.Generic;
using System.Linq;
using UEModManager.Services.Gta5;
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

        /// <summary>
        /// Steam appid。**只填有出处的**（<c>UEModManager/Assets/GameIcons/SOURCES.md</c> 记着图标取自哪个商店页）；
        /// 没有出处的留空，靠安装目录名与标题匹配，不要凭印象补。
        /// </summary>
        public IReadOnlyList<uint> SteamAppIds { get; init; } = Array.Empty<uint>();

        /// <summary>Steam 上与 <see cref="EnglishName"/> 写法不同的标题（带副标题的全称等）。</summary>
        public IReadOnlyList<string> SteamTitles { get; init; } = Array.Empty<string>();
    }

    /// <summary>
    /// 内置游戏名单（纯数据 + 纯查询）。新增内置游戏 = 在 <see cref="All"/> 里加一条。
    /// </summary>
    public static class GameRegistry
    {
        public const string SkyrimGameName = "上古卷轴5 特别版";
        public const string Cyberpunk2077GameName = "赛博朋克2077";

        /// <summary>全部内置游戏，顺序即界面上的展示顺序（社区热度 + 官网展示顺序）。</summary>
        public static IReadOnlyList<GameEntry> All { get; } = new[]
        {
            new GameEntry { Name = "黑神话·悟空", EnglishName = "Black Myth: Wukong", SteamAppIds = new uint[] { 2358720 } },
            new GameEntry { Name = "剑星", EnglishName = "Stellar Blade", SteamAppIds = new uint[] { 3489700 } },
            new GameEntry { Name = "剑星 (CNS)", EnglishName = "Stellar Blade (CNS)", SteamAppIds = new uint[] { 3489700 },
                SteamTitles = new[] { "Stellar Blade" } },
            new GameEntry { Name = "光与影：33号远征队", EnglishName = "Clair Obscur: Expedition 33", SteamAppIds = new uint[] { 1903340 } },
            new GameEntry { Name = "明末·渊虚之羽", EnglishName = "WUCHANG: Fallen Feathers", SteamAppIds = new uint[] { 2277560 } },
            new GameEntry { Name = "影之刃零", EnglishName = "Phantom Blade Zero", SteamAppIds = new uint[] { 4115450 } },
            new GameEntry { Name = "暗黑破坏神4", EnglishName = "Diablo IV", SteamAppIds = new uint[] { 2344520 } },
            new GameEntry { Name = "生化危机9", EnglishName = "Resident Evil Requiem", SteamAppIds = new uint[] { 3764200 } },
            new GameEntry { Name = "识质存在", EnglishName = "PRAGMATA", SteamAppIds = new uint[] { 3357650 } },
            new GameEntry { Name = "无主之地4", EnglishName = "Borderlands 4", SteamAppIds = new uint[] { 1285190 } },
            new GameEntry { Name = "死亡搁浅2", EnglishName = "Death Stranding 2", SteamAppIds = new uint[] { 3280350 },
                SteamTitles = new[] { "Death Stranding 2: On the Beach" } },
            new GameEntry { Name = "杀戮尖塔2", EnglishName = "Slay the Spire 2", SteamAppIds = new uint[] { 2868840 } },
            // 以下四款的 appid 仓库里没有出处，留空：靠安装目录名与标题匹配
            new GameEntry { Name = Gta5Game.LegacyGameName, EnglishName = "GTA V Legacy",
                SteamTitles = new[] { "Grand Theft Auto V", "Grand Theft Auto V Legacy" } },
            new GameEntry { Name = Gta5Game.EnhancedGameName, EnglishName = "GTA V Enhanced",
                SteamTitles = new[] { "Grand Theft Auto V Enhanced" } },
            new GameEntry { Name = SkyrimGameName, EnglishName = "The Elder Scrolls V: Skyrim Special Edition" },
            new GameEntry { Name = Cyberpunk2077GameName, EnglishName = "Cyberpunk 2077" },
        };

        /// <summary>按内置游戏名查（去首尾空白、不区分大小写）；不是内置游戏返回 null。</summary>
        public static GameEntry? Find(string? gameName)
        {
            var name = gameName?.Trim();
            if (string.IsNullOrEmpty(name)) return null;
            return All.FirstOrDefault(entry => string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase));
        }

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
