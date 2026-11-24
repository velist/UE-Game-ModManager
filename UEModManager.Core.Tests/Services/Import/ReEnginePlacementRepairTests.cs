using UEModManager.Models;
using UEModManager.Services.Import;

namespace UEModManager.Core.Tests.Services.Import;

/// <summary>
/// 夹具取自一位生化危机9 玩家的诊断包（"导入、部署都显示成功，但 MOD 不加载"）：
/// 包名、制品路径、类型与 PreservesInstallLayout 都照抄，只去掉了与落位无关的字段。
/// </summary>
public class ReEnginePlacementRepairTests
{
    private static string P(params string[] parts) => Path.Combine(parts);

    private static Package Pkg(string key, PackageKind kind, bool layout, string? targetRoot, string? source,
        params (string Target, ArtifactType Type)[] artifacts)
    {
        var package = new Package
        {
            PackageKey = key, DisplayName = key, Kind = kind, HostGameName = "生化危机9",
            PreservesInstallLayout = layout, TargetRootPath = targetRoot, ImportSourcePath = source,
        };
        foreach (var (target, type) in artifacts)
        {
            package.Artifacts.Add(new PackageArtifact
            {
                PackageId = package.Id,
                RelativeSourcePath = P(key, "files", target),
                RelativeTargetPath = target,
                FileName = Path.GetFileName(target),
                FileHash = "h-" + target,
                FileSize = 1,
                ArtifactType = type,
            });
        }
        return package;
    }

    /// <summary>诊断包里的 13 个包（natives 的 108 个文件取 3 个代表）。</summary>
    private static List<Package> DiagnosticPackages() =>
    [
        Pkg("REFramework-13-Nightly01313-1774870406", PackageKind.Plugin, true, null, @"E:\dl\REFramework-13-Nightly01313-1774870406.zip",
            ("dinput8.dll", ArtifactType.PluginFile)),
        Pkg("reframework", PackageKind.Plugin, true, null, @"D:\Infinity-38-1-0-0-1772298135.zip",
            (P("autorun", "Infinity.lua"), ArtifactType.ModFile)),
        Pkg("1-Grace Jacket Modular Textures Only", PackageKind.Mod, false, null, @"E:\dl\GraceJacketModular-799-3-0-1774725148.zip",
            ("1-Grace Jacket Modular Textures Only.pak", ArtifactType.ModFile)),
        Pkg("GraceJacketModular-799-3-0-1774725148", PackageKind.Config, true, null, @"E:\dl\GraceJacketModular-799-3-0-1774725148.zip",
            ("modinfo.ini", ArtifactType.ConfigFile), ("ModPic.jpg", ArtifactType.PreviewImage)),
        Pkg("reframework_2", PackageKind.Plugin, true, null, @"E:\dl\GraceJacketModular-799-3-0-1774725148.zip",
            (P("autorun", "GraceModular.lua"), ArtifactType.ModFile),
            (P("data", "GraceModular_outfit_settings.json"), ArtifactType.Other),
            (P("autorun", "GraceModular", "utils.lua"), ArtifactType.ModFile),
            (P("images", "GraceModular", "ModPanel.png"), ArtifactType.PreviewImage)),
        Pkg("natives", PackageKind.Config, true, null, @"E:\dl\GraceJacketModular-799-3-0-1774725148.zip",
            (P("EGS", "UmbrellaEngineer", "Grace", "Body", "body.mdf2.51"), ArtifactType.Other),
            (P("EGS", "character", "ch", "ch02", "0200", "10", "00", "ch0200_10_77.mesh.250925211"), ArtifactType.Other),
            (P("STM", "UmbrellaEngineer", "Grace", "Outfit", "tshirt.pfb.18"), ArtifactType.Other)),
        Pkg("modinfo", PackageKind.Config, false, P("Content", "Paks", "~mods"), @"E:\dl\modinfo.ini",
            ("modinfo.ini", ArtifactType.ConfigFile)),
        Pkg("cheongsam", PackageKind.Mod, false, null, @"E:\dl\cheongsam.pak",
            ("cheongsam.pak", ArtifactType.ModFile)),
        Pkg("Transparent cheongsam", PackageKind.Mod, false, null, @"E:\dl\Transparent cheongsam.pak",
            ("Transparent cheongsam.pak", ArtifactType.ModFile)),
        Pkg("modinfo_2", PackageKind.Config, false, P("Saved", "Config", "WindowsNoEditor"), @"E:\dl\modinfo.ini",
            ("modinfo.ini", ArtifactType.ConfigFile)),
        Pkg("GA-UnwrapMe", PackageKind.Mod, false, null, @"E:\dl\GAUM-803-1-2-1775187174.zip",
            ("GA-UnwrapMe.pak", ArtifactType.ModFile)),
        Pkg("GAUM-803-1-2-1775187174", PackageKind.Config, true, null, @"E:\dl\GAUM-803-1-2-1775187174.zip",
            ("modinfo.ini", ArtifactType.ConfigFile), ("Screenshot.png", ArtifactType.PreviewImage)),
        Pkg("REFramework nightly 01451", PackageKind.Plugin, true, null, @"E:\dl\REFramework nightly 01451.zip",
            ("dinput8.dll", ArtifactType.PluginFile), ("reframework_revision.txt", ArtifactType.Other)),
    ];

    private static Dictionary<string, ReEnginePackageRepair> PlanDiagnostic(List<Package> packages)
        => ReEngineLegacyRepairPlanner.Plan(packages).ToDictionary(r => r.PackageKey);

    private static List<string> TargetsAfter(Package package, ReEnginePackageRepair repair)
        => ReEngineLegacyRepairPlanner.Apply(package, repair).Artifacts
            .Where(a => a.ArtifactType != ArtifactType.PreviewImage)
            .Select(a => a.RelativeTargetPath).OrderBy(p => p, StringComparer.Ordinal).ToList();

    // ─── 新导入：一个 MOD 的全部文件相对游戏根 ───

    [Fact]
    public void Fluffy格式的MOD_pak脚本资源各归其位_说明与预览图不装()
    {
        // GraceJacketModular 压缩包的真实结构：modinfo.ini + pak + reframework/ + natives/
        var plan = ReEngineModLayout.PlanInstall(
        [
            "modinfo.ini",
            "ModPic.jpg",
            "1-Grace Jacket Modular Textures Only.pak",
            P("reframework", "autorun", "GraceModular.lua"),
            P("reframework", "data", "GraceModular_outfit_settings.json"),
            P("reframework", "images", "GraceModular", "ModPanel.png"),
            P("natives", "STM", "UmbrellaEngineer", "Grace", "Outfit", "tshirt.pfb.18"),
        ], "Grace Jacket Modular");

        Assert.Equal(P("pak_mods", "Grace Jacket Modular", "1-Grace Jacket Modular Textures Only.pak"),
            plan["1-Grace Jacket Modular Textures Only.pak"]);
        Assert.Equal(P("reframework", "autorun", "GraceModular.lua"), plan[P("reframework", "autorun", "GraceModular.lua")]);
        Assert.Equal(P("reframework", "data", "GraceModular_outfit_settings.json"),
            plan[P("reframework", "data", "GraceModular_outfit_settings.json")]);
        // 脚本界面用的图在 reframework 下，是载荷
        Assert.Equal(P("reframework", "images", "GraceModular", "ModPanel.png"),
            plan[P("reframework", "images", "GraceModular", "ModPanel.png")]);
        Assert.Equal(P("natives", "STM", "UmbrellaEngineer", "Grace", "Outfit", "tshirt.pfb.18"),
            plan[P("natives", "STM", "UmbrellaEngineer", "Grace", "Outfit", "tshirt.pfb.18")]);
        Assert.False(plan.ContainsKey("modinfo.ini"));
        Assert.False(plan.ContainsKey("ModPic.jpg"));
    }

    [Fact]
    public void 只有reframework脚本的压缩包_保留reframework这一层()
    {
        // Infinity 压缩包：顶层目录就是 reframework
        var plan = ReEngineModLayout.PlanInstall([P("reframework", "autorun", "Infinity.lua")], "Infinity-38-1-0-0-1772298135");

        Assert.Equal(P("reframework", "autorun", "Infinity.lua"), plan.Values.Single());
    }

    [Fact]
    public void 套了一层包装目录的脚本包_剥掉包装再按约定补回reframework()
    {
        var plan = ReEngineModLayout.PlanInstall(
            [P("FOV Slider", "autorun", "fov_slider.lua"), P("FOV Slider", "plugins", "fov.dll")], "FOV Slider");

        Assert.Equal(P("reframework", "autorun", "fov_slider.lua"), plan[P("FOV Slider", "autorun", "fov_slider.lua")]);
        Assert.Equal(P("reframework", "plugins", "fov.dll"), plan[P("FOV Slider", "plugins", "fov.dll")]);
    }

    [Fact]
    public void 少打了上级目录的包_autorun与stm不是包装_补回上级()
    {
        Assert.Equal(P("reframework", "plugins", "x.dll"),
            ReEngineModLayout.PlanInstall([P("plugins", "x.dll")], "X").Values.Single());
        Assert.Equal(P("natives", "stm", "a.tex.1"),
            ReEngineModLayout.PlanInstall([P("stm", "a.tex.1")], "X").Values.Single());
    }

    [Fact]
    public void REFramework本体_代理DLL与版本标记留在游戏根()
    {
        var plan = ReEngineModLayout.PlanInstall(["dinput8.dll", "reframework_revision.txt"], "REFramework");

        Assert.Equal("dinput8.dll", plan["dinput8.dll"]);
        Assert.Equal("reframework_revision.txt", plan["reframework_revision.txt"]);
    }

    [Fact]
    public void 补丁式pak改成包名_同名pak不互相覆盖()
    {
        var plan = ReEngineModLayout.PlanInstall(
        [
            "re_chunk_000.pak.patch_002.pak",
            "re_chunk_000.pak.sub_000.pak.patch_002.pak",
            P("a", "skin.pak"),
            P("b", "skin.pak"),
        ], "Leon: Outfit");

        Assert.Equal(P("pak_mods", "Leon_ Outfit", "Leon_ Outfit.pak"), plan["re_chunk_000.pak.patch_002.pak"]);
        Assert.Equal(P("pak_mods", "Leon_ Outfit", "Leon_ Outfit_2.pak"), plan["re_chunk_000.pak.sub_000.pak.patch_002.pak"]);
        Assert.Equal(P("pak_mods", "Leon_ Outfit", "skin.pak"), plan[P("a", "skin.pak")]);
        Assert.Equal(P("pak_mods", "Leon_ Outfit", "skin_2.pak"), plan[P("b", "skin.pak")]);
    }

    [Fact]
    public void 单个pak的位置_在pak_mods下以包名为目录()
        => Assert.Equal(P("pak_mods", "cheongsam", "cheongsam.pak"),
            ReEngineModLayout.ResolvePakInstallPath("cheongsam.PAK", "cheongsam"));

    [Fact]
    public void 带modinfo的根标记为单个MOD()
    {
        var root = Path.Combine(Path.GetTempPath(), "re-fluffy");
        var files = new[]
        {
            Path.Combine(root, "modinfo.ini"),
            Path.Combine(root, "a.pak"),
            Path.Combine(root, "b.pak"),
            Path.Combine(root, "reframework", "autorun", "x.lua"),
        };

        var single = ReEngineModLayout.PartitionModRoots(files, root, "archive", _ => "name=Grace Jacket Modular").Single();
        Assert.True(single.HasModInfo);
        Assert.Equal("Grace Jacket Modular", single.Name);

        var collection = ReEngineModLayout.PartitionModRoots(files.Skip(1).ToList(), root, "archive", _ => null).Single();
        Assert.False(collection.HasModInfo);
    }

    // ─── 旧包修复 ───

    [Fact]
    public void 诊断包_被剥掉的reframework与natives补回锚点层()
    {
        var packages = DiagnosticPackages();
        var repairs = PlanDiagnostic(packages);
        Package Of(string key) => packages.Single(p => p.PackageKey == key);

        Assert.Equal([P("reframework", "autorun", "Infinity.lua")], TargetsAfter(Of("reframework"), repairs["reframework"]));

        // reframework_2：脚本、data、images 都回到 reframework 下，界面图不再被当成预览图丢掉
        var script = ReEngineLegacyRepairPlanner.Apply(Of("reframework_2"), repairs["reframework_2"]);
        Assert.Equal(
        [
            P("reframework", "autorun", "GraceModular.lua"),
            P("reframework", "autorun", "GraceModular", "utils.lua"),
            P("reframework", "data", "GraceModular_outfit_settings.json"),
            P("reframework", "images", "GraceModular", "ModPanel.png"),
        ], script.Artifacts.Select(a => a.RelativeTargetPath).OrderBy(p => p, StringComparer.Ordinal));
        Assert.DoesNotContain(script.Artifacts, a => a.ArtifactType == ArtifactType.PreviewImage);
        Assert.True(script.PreservesInstallLayout);

        var natives = ReEngineLegacyRepairPlanner.Apply(Of("natives"), repairs["natives"]);
        Assert.All(natives.Artifacts, a => Assert.StartsWith("natives" + Path.DirectorySeparatorChar, a.RelativeTargetPath));
        Assert.Contains(natives.Artifacts, a => a.RelativeTargetPath
            == P("natives", "STM", "UmbrellaEngineer", "Grace", "Outfit", "tshirt.pfb.18"));
        // 标成"配置"会被键级合并；natives 载荷是由 REFramework 加载的插件
        Assert.Equal(PackageKind.Plugin, natives.Kind);
        // 看不出是什么的包名换成来源压缩包名
        Assert.Equal("GraceJacketModular-799-3-0-1774725148 (natives)", natives.DisplayName);
        Assert.Equal("natives", natives.PackageKey);
    }

    [Fact]
    public void 诊断包_pak包不用改_MOD目录固定后部署出来就在pak_mods()
    {
        var packages = DiagnosticPackages();
        var repairs = PlanDiagnostic(packages);
        var gameRoot = P("G:", "re9");
        // RE 的 MOD 目录固定是游戏根下的 pak_mods，不再是玩家填的那个
        var modPath = UEModManager.Services.Paths.FixedModDirectoryRule.Resolve(gameRoot, P("E:", "downloads"), "pak_mods");

        foreach (var key in new[] { "cheongsam", "Transparent cheongsam", "GA-UnwrapMe", "1-Grace Jacket Modular Textures Only" })
        {
            Assert.False(repairs.ContainsKey(key));
            var package = packages.Single(p => p.PackageKey == key);
            Assert.Equal(P(gameRoot, "pak_mods", key, key + ".pak"),
                UEModManager.Services.DeploymentPlanning.DeploymentTargetPathBuilder.ComputeTargetPath(
                    package.Artifacts.Single(), package, entry: null, modPath, gameRoot));
        }
    }

    [Fact]
    public void 诊断包_只有modinfo与预览图的包移出列表()
    {
        var repairs = PlanDiagnostic(DiagnosticPackages());

        foreach (var key in new[] { "GraceJacketModular-799-3-0-1774725148", "GAUM-803-1-2-1775187174", "modinfo", "modinfo_2" })
            Assert.Equal(ReEngineRepairAction.Remove, repairs[key].Action);
    }

    [Fact]
    public void 诊断包_REFramework本体不动()
    {
        var repairs = PlanDiagnostic(DiagnosticPackages());

        Assert.False(repairs.ContainsKey("REFramework-13-Nightly01313-1774870406"));
        Assert.False(repairs.ContainsKey("REFramework nightly 01451"));
        Assert.Equal(7, repairs.Count);
    }

    [Fact]
    public void 包名叫REFramework但装的是加载器本体_不补锚点()
    {
        // 从 REFramework.zip 导入的本体：dinput8.dll 本来就该在游戏根
        var package = Pkg("REFramework", PackageKind.Plugin, true, null, @"E:\dl\REFramework.zip",
            ("dinput8.dll", ArtifactType.PluginFile), ("reframework_revision.txt", ArtifactType.Other));

        Assert.Empty(ReEngineLegacyRepairPlanner.Plan([package]));
    }

    [Fact]
    public void 少打了reframework一层的脚本包_按约定补回()
    {
        var package = Pkg("Cool Script", PackageKind.Plugin, true, null, null,
            (P("autorun", "cool.lua"), ArtifactType.ModFile), ("dinput8.dll", ArtifactType.PluginFile));

        var repair = ReEngineLegacyRepairPlanner.Plan([package]).Single();

        Assert.Equal(["dinput8.dll", P("reframework", "autorun", "cool.lua")], TargetsAfter(package, repair));
        Assert.Null(repair.DisplayName);
    }

    [Fact]
    public void 单独导入的lua_进reframework_autorun()
    {
        var package = Pkg("Infinity", PackageKind.Plugin, false, P("Binaries", "Win64"), null,
            ("Infinity.lua", ArtifactType.PluginFile));

        var repaired = ReEngineLegacyRepairPlanner.Apply(package, ReEngineLegacyRepairPlanner.Plan([package]).Single());

        Assert.Equal(P("reframework", "autorun", "Infinity.lua"), repaired.Artifacts.Single().RelativeTargetPath);
        Assert.Null(repaired.TargetRootPath);
        Assert.True(repaired.PreservesInstallLayout);
    }

    [Fact]
    public void 修过的包再跑一遍_不产生任何方案()
    {
        var packages = DiagnosticPackages();
        var repairs = PlanDiagnostic(packages);
        var repaired = packages
            .Where(p => !repairs.TryGetValue(p.PackageKey, out var r) || r.Action == ReEngineRepairAction.Retarget)
            .Select(p => repairs.TryGetValue(p.PackageKey, out var r) ? ReEngineLegacyRepairPlanner.Apply(p, r) : p)
            .ToList();

        Assert.Empty(ReEngineLegacyRepairPlanner.Plan(repaired));
    }

    [Fact]
    public void 玩家改过名的包_不改显示名()
    {
        var package = Pkg("natives", PackageKind.Config, true, null, @"E:\dl\Outfit.zip",
            (P("STM", "a.tex.1"), ArtifactType.Other));
        package.DisplayName = "我的服装";

        Assert.Null(ReEngineLegacyRepairPlanner.Plan([package]).Single().DisplayName);
    }

    // ─── 固定 MOD 目录 ───

    [Theory]
    [InlineData(@"E:\Games\RE9", @"E:\downloads", @"E:\Games\RE9\pak_mods")]
    [InlineData(@"E:\Games\RE9\", @"E:\Games\RE9\mods", @"E:\Games\RE9\pak_mods")]
    [InlineData(@"E:\Games\RE9", null, @"E:\Games\RE9\pak_mods")]
    public void 引擎规定了MOD目录_配置里填什么都不采用(string gamePath, string? configured, string expected)
    {
        Assert.Equal(expected, UEModManager.Services.Paths.FixedModDirectoryRule.Resolve(gamePath, configured, "pak_mods"));
    }

    [Fact]
    public void 引擎没规定MOD目录_或游戏根未知_用配置里的()
    {
        Assert.Equal(@"E:\x\mods", UEModManager.Services.Paths.FixedModDirectoryRule.Resolve(@"E:\x", @"E:\x\mods", null));
        Assert.Equal(@"E:\x\mods", UEModManager.Services.Paths.FixedModDirectoryRule.Resolve("", @"E:\x\mods", "pak_mods"));
        Assert.Equal(string.Empty, UEModManager.Services.Paths.FixedModDirectoryRule.Resolve(null, null, null));
    }

    [Theory]
    [InlineData(@"E:\Games\RE9\mods", true)]
    [InlineData(@"E:\Games\RE9", true)]
    [InlineData(@"e:\games\re9\PAK_MODS\", false)]
    [InlineData("", false)]
    public void 配置里的MOD目录与实际不一致时才需要迁移(string configured, bool expected)
    {
        Assert.Equal(expected,
            UEModManager.Services.Paths.FixedModDirectoryRule.IsOverridden(@"E:\Games\RE9", configured, "pak_mods"));
        Assert.False(UEModManager.Services.Paths.FixedModDirectoryRule.IsOverridden(@"E:\Games\RE9", configured, null));
    }

    // ─── 载荷图片 ───

    [Fact]
    public void 布局规则点名要装的带目录图片是载荷_包根上的图片仍是预览图()
    {
        Assert.Equal(ArtifactType.Other, UEModManager.Services.Detection.ArtifactTypeDetector.ForInstalledPayload(
            ArtifactType.PreviewImage, P("reframework", "images", "GraceModular", "ModPanel.png")));
        Assert.Equal(ArtifactType.PreviewImage, UEModManager.Services.Detection.ArtifactTypeDetector.ForInstalledPayload(
            ArtifactType.PreviewImage, "preview.jpg"));
        Assert.Equal(ArtifactType.PluginFile, UEModManager.Services.Detection.ArtifactTypeDetector.ForInstalledPayload(
            ArtifactType.PluginFile, P("reframework", "plugins", "x.dll")));
    }
}
