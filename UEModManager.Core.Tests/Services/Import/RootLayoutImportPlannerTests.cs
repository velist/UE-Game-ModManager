using UEModManager.Models;
using UEModManager.Services.Import;

namespace UEModManager.Core.Tests.Services.Import;

public class RootLayoutImportPlannerTests
{
    private static Dictionary<string, string> Targets(RootLayoutImportPlan plan)
        => plan.Files.ToDictionary(f => f.SourceRelativePath, f => f.TargetRelativePath);

    // ─── 上古卷轴5 ───

    [Fact]
    public void Skyrim_DataFolderUnderWrapper_IsKeptFromData()
    {
        var plan = RootLayoutImportPlanner.Plan(
        [
            @"SkyUI_5_2_SE\Data\SkyUI_SE.esp",
            @"SkyUI_5_2_SE\Data\SkyUI_SE.bsa",
            @"SkyUI_5_2_SE\Data\interface\skyui\a.swf",
        ], GameRootLayouts.SkyrimSpecialEdition);

        Assert.Equal(RootLayoutRefusal.None, plan.Refusal);
        Assert.Equal(PackageKind.Mod, plan.Kind);
        var t = Targets(plan);
        Assert.Equal("Data/SkyUI_SE.esp", t[@"SkyUI_5_2_SE\Data\SkyUI_SE.esp"]);
        Assert.Equal("Data/interface/skyui/a.swf", t[@"SkyUI_5_2_SE\Data\interface\skyui\a.swf"]);
    }

    [Fact]
    public void Skyrim_ContentFoldersWithoutData_GetDataPrefix_AndCanonicalCase()
    {
        var plan = RootLayoutImportPlanner.Plan(
        [
            @"Textures\爱酱\armor\chest.dds",
            @"meshes\armor\chest.nif",
            @"data\scripts\a.pex",
        ], GameRootLayouts.SkyrimSpecialEdition);

        var t = Targets(plan);
        Assert.Equal("Data/Textures/爱酱/armor/chest.dds", t[@"Textures\爱酱\armor\chest.dds"]);
        Assert.Equal("Data/meshes/armor/chest.nif", t[@"meshes\armor\chest.nif"]);
        Assert.Equal("Data/scripts/a.pex", t[@"data\scripts\a.pex"]);
    }

    [Fact]
    public void Skyrim_LoosePluginFiles_GoToData_ReadmesAreSkipped()
    {
        var plan = RootLayoutImportPlanner.Plan(
            [@"Wrapper\Mod.esp", @"Wrapper\Mod - Textures.bsa", @"Wrapper\readme.txt", @"Wrapper\screenshot.jpg"],
            GameRootLayouts.SkyrimSpecialEdition);

        var t = Targets(plan);
        Assert.Equal("Data/Mod.esp", t[@"Wrapper\Mod.esp"]);
        Assert.Equal("Data/Mod - Textures.bsa", t[@"Wrapper\Mod - Textures.bsa"]);
        Assert.Equal([@"Wrapper\readme.txt", @"Wrapper\screenshot.jpg"], plan.Skipped);
    }

    [Fact]
    public void Skyrim_SkseDistribution_RootFilesStayAtRoot_ScriptsGoToData()
    {
        var plan = RootLayoutImportPlanner.Plan(
        [
            @"skse64_2_02_06\skse64_loader.exe",
            @"skse64_2_02_06\skse64_1_6_1170.dll",
            @"skse64_2_02_06\Data\Scripts\SKSE.pex",
            @"skse64_2_02_06\src\skse64\skse64.sln",
            @"skse64_2_02_06\skse64_readme.txt",
        ], GameRootLayouts.SkyrimSpecialEdition);

        var t = Targets(plan);
        Assert.Equal("skse64_loader.exe", t[@"skse64_2_02_06\skse64_loader.exe"]);
        Assert.Equal("skse64_1_6_1170.dll", t[@"skse64_2_02_06\skse64_1_6_1170.dll"]);
        Assert.Equal("Data/Scripts/SKSE.pex", t[@"skse64_2_02_06\Data\Scripts\SKSE.pex"]);
        Assert.Contains(@"skse64_2_02_06\src\skse64\skse64.sln", plan.Skipped);
        Assert.Equal(PackageKind.Plugin, plan.Kind);
    }

    [Fact]
    public void Skyrim_SksePluginInsideDataSkse_IsAModWhenItShipsAnEsp()
    {
        var plan = RootLayoutImportPlanner.Plan(
            [@"SKSE\Plugins\po3_Tweaks.dll", @"MyMod.esp"], GameRootLayouts.SkyrimSpecialEdition);
        Assert.Equal("Data/SKSE/Plugins/po3_Tweaks.dll", Targets(plan)[@"SKSE\Plugins\po3_Tweaks.dll"]);
        Assert.Equal(PackageKind.Mod, plan.Kind);
    }

    [Fact]
    public void FomodInstaller_IsRefused()
    {
        var plan = RootLayoutImportPlanner.Plan(
            [@"fomod\ModuleConfig.xml", @"fomod\info.xml", @"00 Core\Mod.esp", @"01 Option\textures\a.dds"],
            GameRootLayouts.SkyrimSpecialEdition);
        Assert.Equal(RootLayoutRefusal.FomodInstaller, plan.Refusal);
        Assert.Empty(plan.Files);
    }

    [Fact]
    public void FomodInfoOnly_IsNotAnInstaller_MetadataIsSkipped()
    {
        var plan = RootLayoutImportPlanner.Plan(
            [@"Mod\fomod\info.xml", @"Mod\Data\Mod.esp"], GameRootLayouts.SkyrimSpecialEdition);
        Assert.Equal(RootLayoutRefusal.None, plan.Refusal);
        Assert.Single(plan.Files);
        Assert.Contains(@"Mod\fomod\info.xml", plan.Skipped);
    }

    [Fact]
    public void NothingRecognized_IsRefused()
    {
        var plan = RootLayoutImportPlanner.Plan([@"a\readme.txt", @"a\b.pdf"], GameRootLayouts.SkyrimSpecialEdition);
        Assert.Equal(RootLayoutRefusal.NothingRecognized, plan.Refusal);
        Assert.Equal(2, plan.Skipped.Count);
    }

    [Fact]
    public void DuplicateTargetsWithinOneImport_KeepFirst()
    {
        var plan = RootLayoutImportPlanner.Plan([@"Data\Mod.esp", @"Mod.esp"], GameRootLayouts.SkyrimSpecialEdition);
        Assert.Single(plan.Files);
        Assert.Equal([@"Mod.esp"], plan.Skipped);
    }

    // ─── 赛博朋克2077 ───

    [Fact]
    public void Cyberpunk_GameRootLayout_UnderWrapper()
    {
        var plan = RootLayoutImportPlanner.Plan(
        [
            @"AMM\bin\x64\plugins\cyber_engine_tweaks\mods\AppearanceMenuMod\init.lua",
            @"AMM\archive\pc\mod\AMM.archive",
            @"AMM\r6\scripts\AMM\a.reds",
        ], GameRootLayouts.Cyberpunk2077);

        var t = Targets(plan);
        Assert.Equal("bin/x64/plugins/cyber_engine_tweaks/mods/AppearanceMenuMod/init.lua",
            t[@"AMM\bin\x64\plugins\cyber_engine_tweaks\mods\AppearanceMenuMod\init.lua"]);
        Assert.Equal("archive/pc/mod/AMM.archive", t[@"AMM\archive\pc\mod\AMM.archive"]);
        Assert.Equal("r6/scripts/AMM/a.reds", t[@"AMM\r6\scripts\AMM\a.reds"]);
        Assert.Equal(PackageKind.Mod, plan.Kind);
    }

    [Fact]
    public void Cyberpunk_LooseFiles_UseDefaultDestinations()
    {
        var plan = RootLayoutImportPlanner.Plan(
            ["outfit.archive", "outfit.archive.xl", "fix.reds", "balance.yaml", "notes.lua"],
            GameRootLayouts.Cyberpunk2077);

        var t = Targets(plan);
        Assert.Equal("archive/pc/mod/outfit.archive", t["outfit.archive"]);
        Assert.Equal("archive/pc/mod/outfit.archive.xl", t["outfit.archive.xl"]);
        Assert.Equal("r6/scripts/fix.reds", t["fix.reds"]);
        Assert.Equal("r6/tweaks/balance.yaml", t["balance.yaml"]);
        // 散落的 .lua 不知道属于哪个 CET MOD，不猜
        Assert.Equal(["notes.lua"], plan.Skipped);
    }

    [Fact]
    public void Cyberpunk_FrameworkWithoutArchives_IsPlugin()
    {
        var plan = RootLayoutImportPlanner.Plan(
            [@"red4ext\RED4ext.dll", @"bin\x64\winmm.dll"], GameRootLayouts.Cyberpunk2077);
        Assert.Equal(PackageKind.Plugin, plan.Kind);
        Assert.Equal("bin/x64/winmm.dll", Targets(plan)[@"bin\x64\winmm.dll"]);
    }

    [Fact]
    public void Cyberpunk_RedMod_IsRefused()
    {
        var plan = RootLayoutImportPlanner.Plan(
            [@"MyRedMod\mods\MyRedMod\info.json", @"MyRedMod\mods\MyRedMod\archives\a.archive"],
            GameRootLayouts.Cyberpunk2077);
        Assert.Equal(RootLayoutRefusal.RedMod, plan.Refusal);
    }
}
