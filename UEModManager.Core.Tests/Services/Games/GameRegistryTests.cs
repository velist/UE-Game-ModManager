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
    [InlineData("  生化危机9  ", true)]
    [InlineData("gta5 传承版", true)]
    [InlineData("生化危机", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Find_MatchesWholeNameIgnoringCaseAndPadding(string? name, bool found)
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
}
