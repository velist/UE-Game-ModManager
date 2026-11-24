using UEModManager.Services.Steam;

namespace UEModManager.Core.Tests.Services.Steam;

public class SteamGameMatcherTests
{
    private static SteamGameIdentity Identity(uint[]? ids = null, string[]? dirs = null, string[]? titles = null)
        => new(ids ?? Array.Empty<uint>(), dirs ?? Array.Empty<string>(), titles ?? Array.Empty<string>());

    [Fact]
    public void Match_ByAppId_WinsEvenWhenNameAndDirectoryAreUnknown()
    {
        var target = new SteamAppManifest(3280350, "某个我们没见过的写法", "SomeUnknownDir");
        var other = new SteamAppManifest(1, "Other", "Other");

        var hits = SteamGameMatcher.Match(Identity(ids: new uint[] { 3280350 }), new[] { other, target });

        Assert.Equal(new[] { target }, hits);
    }

    [Fact]
    public void Match_ByInstallDir_IsWholeNameAndIgnoresCase()
    {
        var legacy = new SteamAppManifest(0, "", "grand theft auto v");
        var enhanced = new SteamAppManifest(0, "", "Grand Theft Auto V Enhanced");

        var hits = SteamGameMatcher.Match(Identity(dirs: new[] { "Grand Theft Auto V" }), new[] { enhanced, legacy });

        // 前缀关系的两个目录名不能互相命中
        Assert.Equal(new[] { legacy }, hits);
    }

    [Theory]
    [InlineData("Diablo® IV", "Diablo IV")]
    [InlineData("Black Myth: Wukong", "black myth wukong")]
    [InlineData("WUCHANG: Fallen Feathers", "Wuchang - Fallen Feathers")]
    [InlineData("Stellar Blade™", "Stellar Blade")]
    public void Match_ByTitle_IgnoresCaseSpacesAndPunctuation(string steamName, string knownTitle)
    {
        var target = new SteamAppManifest(5, steamName, "dir");

        var hits = SteamGameMatcher.Match(Identity(titles: new[] { knownTitle }), new[] { target });

        Assert.Equal(new[] { target }, hits);
    }

    [Fact]
    public void Match_ByTitle_DoesNotMatchDemoOrSequel()
    {
        var demo = new SteamAppManifest(6, "Stellar Blade™ Demo", "StellarBladeDemo");
        var sequel = new SteamAppManifest(7, "Stellar Blade 2", "StellarBlade2");

        Assert.Empty(SteamGameMatcher.Match(Identity(titles: new[] { "Stellar Blade" }), new[] { demo, sequel }));
    }

    [Fact]
    public void Match_OrdersByEvidence_AppIdThenInstallDirThenTitle()
    {
        var byTitle = new SteamAppManifest(1, "My Game", "x");
        var byDir = new SteamAppManifest(2, "", "MyGameDir");
        var byId = new SteamAppManifest(3, "", "y");

        var hits = SteamGameMatcher.Match(
            Identity(ids: new uint[] { 3 }, dirs: new[] { "MyGameDir" }, titles: new[] { "My Game" }),
            new[] { byTitle, byDir, byId });

        Assert.Equal(new[] { byId, byDir, byTitle }, hits);
    }

    [Fact]
    public void Match_ManifestMatchingSeveralWays_IsReturnedOnce()
    {
        var target = new SteamAppManifest(3, "My Game", "MyGameDir");

        var hits = SteamGameMatcher.Match(
            Identity(ids: new uint[] { 3 }, dirs: new[] { "MyGameDir" }, titles: new[] { "My Game" }),
            new[] { target });

        Assert.Single(hits);
    }

    [Fact]
    public void Match_UnknownAppIdZero_NeverMatchesById()
    {
        // 清单里读不出 appid 记为 0；名单里也不该有 0，但万一有也不能把所有"读不出"的清单都认成这款游戏
        var unknown = new SteamAppManifest(0, "Something", "Something");

        Assert.Empty(SteamGameMatcher.Match(Identity(ids: new uint[] { 0 }), new[] { unknown }));
    }

    [Fact]
    public void Match_EmptyIdentityOrBlankFields_MatchesNothing()
    {
        var blank = new SteamAppManifest(0, "", "dir");

        Assert.Empty(SteamGameMatcher.Match(Identity(), new[] { blank }));
        Assert.Empty(SteamGameMatcher.Match(Identity(dirs: new[] { "", "  " }, titles: new[] { "", "™®" }), new[] { blank }));
    }

    [Fact]
    public void Match_NullArguments_Throw()
    {
        Assert.Throws<ArgumentNullException>(() => SteamGameMatcher.Match(null!, Array.Empty<SteamAppManifest>()));
        Assert.Throws<ArgumentNullException>(() => SteamGameMatcher.Match(Identity(), null!));
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("  ", "")]
    [InlineData("Death Stranding 2: On the Beach", "deathstranding2onthebeach")]
    [InlineData("黑神话：悟空", "黑神话悟空")]
    public void NormalizeTitle_KeepsOnlyLettersAndDigits(string? title, string expected)
    {
        Assert.Equal(expected, SteamGameMatcher.NormalizeTitle(title));
    }
}
