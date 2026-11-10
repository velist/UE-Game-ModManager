using UEModManager.Services.Frameworks;

namespace UEModManager.Core.Tests.Services.Frameworks;

public class Cp2077FrameworksTests
{
    [Fact]
    public void InfersRequirementsFromFileLayout()
    {
        var required = Cp2077Frameworks.Required([
            "archive/pc/mod/Hair.archive",
            "archive/pc/mod/Hair.xl",
            "r6/tweaks/Hair.yaml",
            "r6/scripts/Hair/Store.reds",
            @"bin\x64\plugins\cyber_engine_tweaks\mods\Hair\init.lua",
        ]);
        Assert.Equal([Cp2077Frameworks.Cet, Cp2077Frameworks.Redscript, Cp2077Frameworks.ArchiveXl, Cp2077Frameworks.TweakXl], required);
    }

    [Fact]
    public void FrameworkDoesNotRequireItself()
    {
        // TweakXL 本身带着 red4ext/plugins 下的 dll：它需要 RED4ext，但不需要它自己。
        var required = Cp2077Frameworks.Required(["red4ext/plugins/TweakXL/TweakXL.dll"]);
        Assert.Equal([Cp2077Frameworks.Red4ext], required);
    }

    [Fact]
    public void MissingFrameworkListsAffectedModsAndDisabledProvider()
    {
        var report = Cp2077Frameworks.Evaluate([
            new("hair", "霓虹发型", true, ["archive/pc/mod/Hair.archive", "archive/pc/mod/Hair.xl"]),
            new("axl", "ArchiveXL", false, ["red4ext/plugins/ArchiveXL/ArchiveXL.dll"]),
            new("red", "RED4ext", true, ["red4ext/RED4ext.dll", "bin/x64/winmm.dll"]),
        ], []);

        var axl = report.Frameworks.Single(f => f.Definition.Id == Cp2077Frameworks.ArchiveXl);
        Assert.True(axl.IsMissing);
        Assert.Equal(["霓虹发型"], axl.RequiredByEnabledMods);
        Assert.Equal("axl", axl.DisabledProviderKey);
        Assert.True(report.Frameworks.Single(f => f.Definition.Id == Cp2077Frameworks.Red4ext).IsInstalled);
        Assert.Equal([Cp2077Frameworks.ArchiveXl], report.MissingFor("hair").Select(f => f.Definition.Id));
        Assert.Single(report.Missing);
    }

    [Fact]
    public void ManuallyInstalledFrameworkCountsButDisabledModLeftoverDoesNot()
    {
        var report = Cp2077Frameworks.Evaluate([
            new("cetmod", "CET", false, ["bin/x64/plugins/cyber_engine_tweaks.asi"]),
        ], ["bin/x64/plugins/cyber_engine_tweaks.asi", "red4ext/RED4ext.dll"]);

        Assert.False(report.Frameworks.Single(f => f.Definition.Id == Cp2077Frameworks.Cet).IsInstalled);
        var red = report.Frameworks.Single(f => f.Definition.Id == Cp2077Frameworks.Red4ext);
        Assert.True(red.IsInstalled);
        Assert.Equal("游戏目录里已有", red.ProvidedBy);
    }

    [Fact]
    public void CodewareDetectedFromScriptContent()
    {
        Assert.True(Cp2077Frameworks.ScriptMentionsCodeware("import Codeware.UI.*"));
        Assert.Contains(Cp2077Frameworks.Codeware, Cp2077Frameworks.Required(["r6/scripts/a.reds"], mentionsCodeware: true));
    }
}
