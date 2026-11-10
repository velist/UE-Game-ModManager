using UEModManager.Services.Plugins;

namespace UEModManager.Core.Tests.Services.Plugins;

public class SkseCompatibilityTests
{
    [Fact]
    public void MatchingRuntimeIsCompatible()
    {
        var s = SkseCompatibility.Evaluate("1.6.1170.0", ["skse64_loader.exe", "skse64_1_6_1170.dll", "SkyrimSE.exe"]);
        Assert.Equal(SkseState.Compatible, s.State);
        Assert.Equal("1.6.1170", s.GameVersion);
        Assert.Equal(["1.6.1170"], s.SupportedVersions);
    }

    [Fact]
    public void GameUpdatedPastSkseIsMismatch()
    {
        var s = SkseCompatibility.Evaluate("1.6.1179.0", ["skse64_loader.exe", "SKSE64_1_6_1170.DLL"]);
        Assert.Equal(SkseState.Mismatch, s.State);
        Assert.Equal("1.6.1170", s.SupportedText);
    }

    [Fact]
    public void NoLoaderMeansNotInstalled()
        => Assert.Equal(SkseState.NotInstalled, SkseCompatibility.Evaluate("1.6.1170.0", ["skse64_1_6_1170.dll"]).State);

    [Fact]
    public void UnreadableVersionIsUnknownAndDoesNotBlock()
        => Assert.Equal(SkseState.Unknown, SkseCompatibility.Evaluate(null, ["skse64_loader.exe", "skse64_1_6_1170.dll"]).State);

    [Theory]
    [InlineData("1.6.1170.0", "1.6.1170")]
    [InlineData("1, 5, 97, 0", "1.5.97")]
    [InlineData("01.06.0640", "1.6.640")]
    [InlineData("abc", null)]
    public void NormalizesVersions(string input, string? expected)
        => Assert.Equal(expected, SkseCompatibility.NormalizeVersion(input));
}

public class SkyrimPluginReportTests
{
    private static BethesdaPluginHeader H(bool esm = false, bool esl = false, params string[] masters) => new(esm, esl, masters);

    [Fact]
    public void RowsCarryIndexKindAndOwner()
    {
        var report = SkyrimPluginReport.Build(
            ["Skyrim.esm", "Update.esm", "ccBGSSSE001-Fish.esm"],
            [
                new OwnedPlugin("SkyUI_SE.esp", H(masters: "Skyrim.esm"), "skyui", "SkyUI"),
                new OwnedPlugin("Tiny.esp", H(esl: true, masters: "Skyrim.esm"), "tiny", "Tiny"),
                new OwnedPlugin("Lib.esm", H(esm: true), "lib", "Lib"),
            ],
            ["Skyrim.esm", "Update.esm", "ccBGSSSE001-Fish.esm"], []);

        Assert.Equal(["Skyrim.esm", "Update.esm", "ccBGSSSE001-Fish.esm", "Lib.esm", "SkyUI_SE.esp", "Tiny.esp"],
            report.Rows.Select(r => r.FileName));
        Assert.Equal(["00", "01", "02", "03", "04", "FE:000"], report.Rows.Select(r => r.IndexLabel));
        Assert.True(report.Rows[0].IsBaseGame);
        Assert.Equal(PluginKind.Esl, report.Rows[5].Kind);
        Assert.Equal("SkyUI", report.Rows[4].PackageDisplayName);
        Assert.Equal(5, report.FullCount);
        Assert.Equal(1, report.LightCount);
        Assert.False(report.HasBlockingProblems);
    }

    [Fact]
    public void MissingMasterInLibraryIsFixableIncludingItsOwnMasters()
    {
        var report = SkyrimPluginReport.Build(
            ["Skyrim.esm"],
            [new OwnedPlugin("Patch.esp", H(masters: ["Skyrim.esm", "Armors.esp", "USSEP.esp"]), "patch", "补丁")],
            ["Skyrim.esm"],
            [
                new LibraryPlugin("Armors.esp", ["Skyrim.esm"], "armors", "沉浸式盔甲"),
                new LibraryPlugin("USSEP.esp", ["Skyrim.esm", "Base.esm"], "ussep", "非官方补丁"),
                new LibraryPlugin("Base.esm", [], "base", "基础库"),
            ]);

        Assert.True(report.HasMissingMasters);
        var row = report.Rows.Single(r => r.FileName == "Patch.esp");
        Assert.Equal(["Armors.esp", "USSEP.esp"], row.MissingMasters);
        Assert.Equal(["armors", "ussep", "base"], report.Fix.PackagesToEnable.Select(p => p.PackageKey));
        Assert.Empty(report.Fix.MastersNotInLibrary);
    }

    [Fact]
    public void MissingMasterNotInLibraryNeedsDownload()
    {
        var report = SkyrimPluginReport.Build(
            [], [new OwnedPlugin("A.esp", H(masters: "Nowhere.esp"), "a", "A")], [], []);

        Assert.False(report.Fix.CanFixAutomatically);
        Assert.Equal(["Nowhere.esp"], report.Fix.MastersNotInLibrary);
        Assert.Equal(1, report.ProblemPluginCount);
    }

    [Fact]
    public void ParsesCreationClubList()
        => Assert.Equal(["ccA.esl", "ccB.esm"],
            SkyrimPluginReport.ParseCreationClubList("ccA.esl\r\n\r\n# note\nccB.esm\nreadme.txt\n"));
}
