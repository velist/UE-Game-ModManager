using UEModManager.Models;
using UEModManager.Services.Games;
using UEModManager.Services.Steam;

namespace UEModManager.Core.Tests.Services.Games;

public class GameRegistryTests
{
    [Fact]
    public void All_NamesAreUniqueAndNonEmpty()
    {
        Assert.All(GameRegistry.All, entry =>
        {
            Assert.False(string.IsNullOrWhiteSpace(entry.Name));
            Assert.False(string.IsNullOrWhiteSpace(entry.EnglishName));
        });
        Assert.Equal(
            GameRegistry.All.Count,
            GameRegistry.All.Select(e => e.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Theory]
    [InlineData("生化危机9", true)]
    [InlineData("  生化危机9  ", false)]
    [InlineData("gta5 传承版", true)]
    [InlineData("生化危机", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Find_MatchesWholeNameIgnoringCase(string? name, bool found)
    {
        Assert.Equal(found, GameRegistry.Find(name) != null);
    }

    [Theory]
    [InlineData("暗黑破坏神4")]
    [InlineData("生化危机9")]
    [InlineData("识质存在")]
    [InlineData("死亡搁浅2")]
    [InlineData("杀戮尖塔2")]
    public void NonUnrealBuiltIns_AreLocatableOnSteamWithoutAnyDirectoryName(string gameName)
    {
        // 这五款以前没有任何 Steam 目录名可搜；现在凭 appid 就能在清单里认出来
        var identity = GameRegistry.SteamIdentityFor(gameName);
        var manifest = new SteamAppManifest(identity.AppIds.Single(), "随便什么标题", "随便什么目录");

        Assert.Equal(new[] { manifest }, SteamGameMatcher.Match(identity, new[] { manifest }));
    }

    [Fact]
    public void SteamIdentityFor_BuiltIn_UsesRegisteredIdsTitlesAndCallerDirectories()
    {
        var identity = GameRegistry.SteamIdentityFor("死亡搁浅2", new[] { "DS2", "", "ds2" });

        Assert.Equal(new uint[] { 3280350 }, identity.AppIds);
        Assert.Equal(new[] { "DS2" }, identity.InstallDirs);
        Assert.Equal(new[] { "Death Stranding 2", "Death Stranding 2: On the Beach" }, identity.Titles);
    }

    [Fact]
    public void SteamIdentityFor_CustomGame_UsesItsOwnNameAsDirectoryAndTitle()
    {
        var identity = GameRegistry.SteamIdentityFor(" Elden Ring ");

        Assert.Empty(identity.AppIds);
        Assert.Equal(new[] { "Elden Ring" }, identity.InstallDirs);
        Assert.Equal(new[] { "Elden Ring" }, identity.Titles);

        var manifest = new SteamAppManifest(99, "ELDEN RING", "ELDEN RING");
        Assert.Equal(new[] { manifest }, SteamGameMatcher.Match(identity, new[] { manifest }));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void SteamIdentityFor_BlankName_MatchesNothing(string? name)
    {
        var identity = GameRegistry.SteamIdentityFor(name);

        Assert.Empty(SteamGameMatcher.Match(identity, new[] { new SteamAppManifest(1, "", "x") }));
    }

    [Fact]
    public void Gta5Editions_DoNotShareSteamTitles()
    {
        var legacy = GameRegistry.SteamIdentityFor("GTA5 传承版");
        var enhanced = GameRegistry.SteamIdentityFor("GTA5 增强版");
        var enhancedManifest = new SteamAppManifest(0, "Grand Theft Auto V Enhanced", "Grand Theft Auto V Enhanced");

        Assert.Empty(SteamGameMatcher.Match(legacy, new[] { enhancedManifest }));
        Assert.Single(SteamGameMatcher.Match(enhanced, new[] { enhancedManifest }));
    }

    // 收敛前 GameConfigService 里的四张表（游戏列表、内置名单、引擎映射、图标表）原样抄在这里当对照：
    // 这 16 款的顺序、引擎、图标不许因为重构而变。新增游戏不用改这张表。
    [Theory]
    [InlineData(0, "黑神话·悟空", EngineType.UnrealEngine, "black-myth-wukong.png")]
    [InlineData(1, "剑星", EngineType.UnrealEngine, "stellar-blade.png")]
    [InlineData(2, "剑星 (CNS)", EngineType.UnrealEngine, "stellar-blade.png")]
    [InlineData(3, "光与影：33号远征队", EngineType.UnrealEngine, "clair-obscur-expedition-33.png")]
    [InlineData(4, "明末·渊虚之羽", EngineType.UnrealEngine, "wuchang-fallen-feathers.png")]
    [InlineData(5, "影之刃零", EngineType.UnrealEngine, "phantom-blade-zero.png")]
    [InlineData(6, "暗黑破坏神4", EngineType.Diablo4Engine, "diablo-iv.png")]
    [InlineData(7, "生化危机9", EngineType.REEngine, "resident-evil-requiem.png")]
    [InlineData(8, "识质存在", EngineType.REEngine, "pragmata.png")]
    [InlineData(9, "无主之地4", EngineType.UnrealEngine, "borderlands-4.png")]
    [InlineData(10, "死亡搁浅2", EngineType.Decima, "death-stranding-2.png")]
    [InlineData(11, "杀戮尖塔2", EngineType.Godot, "slay-the-spire-2.png")]
    [InlineData(12, "GTA5 传承版", EngineType.RageEngine, null)]
    [InlineData(13, "GTA5 增强版", EngineType.RageEngine, null)]
    [InlineData(14, "上古卷轴5 特别版", EngineType.CreationEngine, null)]
    [InlineData(15, "赛博朋克2077", EngineType.REDengine, null)]
    public void ExistingBuiltIns_KeepOrderEngineAndIcon(int index, string name, EngineType engine, string? icon)
    {
        Assert.Equal(name, GameRegistry.Names[index]);
        Assert.True(GameRegistry.IsBuiltIn(name));
        Assert.Equal(engine, GameRegistry.Find(name)!.Engine);
        Assert.Equal(icon, GameRegistry.IconFileFor(name));
    }

    [Theory]
    [InlineData("黑神话悟空", "black-myth-wukong.png")]
    [InlineData("剑星（CNS）", "stellar-blade.png")]
    [InlineData("剑星(CNS)", "stellar-blade.png")]
    [InlineData("剑星（CNS模式）", "stellar-blade.png")]
    [InlineData("光与影:33号远征队", "clair-obscur-expedition-33.png")]
    [InlineData("  明末渊虚之羽 ", "wuchang-fallen-feathers.png")]
    [InlineData("剑星2", null)]
    [InlineData("Stellar Blade", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void IconFileFor_AcceptsSpellingVariantsButNotOtherGames(string? name, string? icon)
    {
        Assert.Equal(icon, GameRegistry.IconFileFor(name));
    }

    [Fact]
    public void IconAliases_DoNotBecomeBuiltInGames()
    {
        Assert.False(GameRegistry.IsBuiltIn("剑星(CNS模式)"));
        Assert.False(GameRegistry.IsBuiltIn("黑神话悟空"));
        Assert.False(GameRegistry.IsBuiltIn(null));
    }
}
