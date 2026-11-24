using System.IO.Compression;
using Microsoft.Extensions.Logging.Abstractions;
using UEModManager.Models;
using UEModManager.Services;
using UEModManager.Services.Backends;
using UEModManager.Services.Config;
using UEModManager.Services.Conflict;

namespace UEModManager.Tests.Services;

/// <summary>
/// 生化危机9"导入、部署都显示成功，但 MOD 不加载"的端到端回归。
///
/// 压缩包结构、包名、错位路径都取自一位玩家的诊断包：
/// <list type="bullet">
/// <item>Fluffy 格式的 GraceJacketModular（modinfo.ini + pak + reframework/ + natives/）被拆成 4 个包；</item>
/// <item>顶层就是 <c>reframework/</c>、<c>natives/</c> 的包，那一层被当成包装目录剥掉，
/// 文件落到 <c>&lt;游戏根&gt;\autorun\</c>、<c>&lt;游戏根&gt;\EGS\</c>；</item>
/// <item>pak 落到 <c>&lt;MOD 路径&gt;\&lt;包名&gt;\</c>，而 MOD 路径先后被填成下载文件夹、游戏根、<c>mods</c>；</item>
/// <item>单独导入的 modinfo.ini 被装到 <c>Content\Paks\~mods</c>。</item>
/// </list>
/// 两条用例：新导入各归其位；已经装错的存量数据一键修好。真实服务全链路，不 mock。
/// </summary>
public sealed class ResidentEvilRequiemPlacementEndToEndTests : IDisposable
{
    private const string GameName = "生化危机9";

    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "UEModManager.Tests", "Re9Placement", Guid.NewGuid().ToString("N"));

    private static string P(params string[] parts) => Path.Combine(parts);

    // ─── 新导入 ───

    [Fact]
    public async Task 诊断包里的压缩包结构_导入后各归其位_且不依赖配置里的MOD路径()
    {
        var gameRoot = CreateGameRoot();
        // 配置里的 MOD 路径故意填错（现场最后一次是 <游戏根>\mods）：不该再影响落点
        var f = await Fixture.OpenAsync(_root, gameRoot, Path.Combine(gameRoot, "mods"));
        Assert.Equal(Path.Combine(gameRoot, "pak_mods"), f.Game.CurrentModPath);

        // ① Fluffy 格式：一个 MOD = 一个包，pak、脚本、资源一起启用一起禁用
        var graceZip = CreateArchive("GraceJacketModular-799-3-0-1774725148", new()
        {
            ["modinfo.ini"] = "name=Grace Jacket Modular\r\nversion=3.0\r\nscreenshot=ModPic.jpg\r\n",
            ["ModPic.jpg"] = "JPEG",
            ["1-Grace Jacket Modular Textures Only.pak"] = "PAK:grace",
            ["reframework/autorun/GraceModular.lua"] = "-- main",
            ["reframework/autorun/GraceModular/utils.lua"] = "-- utils",
            ["reframework/data/GraceModular_outfit_settings.json"] = "{}",
            ["reframework/images/GraceModular/ModPanel.png"] = "PNG:panel",
            ["natives/STM/UmbrellaEngineer/Grace/Outfit/tshirt.pfb.18"] = "PFB",
            ["natives/EGS/character/ch/ch02/0200/10/00/ch0200_10_77.mesh.250925211"] = "MESH",
        });

        // 预览说的去处必须与真正导入的一致
        string Describe(PackageImportResult r) => r.Success
            ? r.Package!.DisplayName + "|" + r.Package.Kind + "|" + string.Join(";",
                r.Package.Artifacts.Select(a => a.RelativeTargetPath).OrderBy(p => p, StringComparer.Ordinal))
            : "FAIL|" + r.ErrorMessage;
        List<string> previewed;
        using (var preview = await f.Imports.PreviewAsync([graceZip]))
        {
            previewed = Assert.Single(preview.Items).Results.Select(Describe).ToList();
            Assert.Empty(f.Repository.GetAllPackages());
        }

        var graceResults = await f.Imports.ImportSingleAsync(graceZip);
        Assert.Equal(previewed, graceResults.Select(Describe).ToList());
        var grace = Assert.Single(graceResults, r => r.Success).Package!;
        Assert.Single(graceResults);
        Assert.Equal("Grace Jacket Modular", grace.DisplayName);
        Assert.Equal(PackageKind.Mod, grace.Kind);
        Assert.True(grace.PreservesInstallLayout);
        Assert.Equal(new[]
        {
            P("natives", "EGS", "character", "ch", "ch02", "0200", "10", "00", "ch0200_10_77.mesh.250925211"),
            P("natives", "STM", "UmbrellaEngineer", "Grace", "Outfit", "tshirt.pfb.18"),
            P("pak_mods", "Grace Jacket Modular", "1-Grace Jacket Modular Textures Only.pak"),
            P("reframework", "autorun", "GraceModular.lua"),
            P("reframework", "autorun", "GraceModular", "utils.lua"),
            P("reframework", "data", "GraceModular_outfit_settings.json"),
            P("reframework", "images", "GraceModular", "ModPanel.png"),
        }.OrderBy(p => p, StringComparer.Ordinal),
            grace.Artifacts.Select(a => a.RelativeTargetPath).OrderBy(p => p, StringComparer.Ordinal));
        // 脚本界面要读的图是载荷，不能当成预览图不部署
        Assert.DoesNotContain(grace.Artifacts, a => a.ArtifactType == ArtifactType.PreviewImage);

        // ② 顶层就是 reframework/ 的脚本包：这一层不能被剥掉，包名用压缩包名
        var infinity = Assert.Single(await f.Imports.ImportSingleAsync(CreateArchive("Infinity-38-1-0-0-1772298135", new()
        {
            ["reframework/autorun/Infinity.lua"] = "-- infinity",
        }))).Package!;
        Assert.Equal("Infinity-38-1-0-0-1772298135", infinity.DisplayName);
        Assert.Equal([P("reframework", "autorun", "Infinity.lua")], infinity.Artifacts.Select(a => a.RelativeTargetPath));

        // ③ 只有 pak 的 Fluffy 包
        var gaum = Assert.Single(await f.Imports.ImportSingleAsync(CreateArchive("GAUM-803-1-2-1775187174", new()
        {
            ["modinfo.ini"] = "name=GA-UnwrapMe\r\n",
            ["Screenshot.png"] = "PNG",
            ["GA-UnwrapMe.pak"] = "PAK:gaum",
        }))).Package!;
        Assert.Equal([P("pak_mods", "GA-UnwrapMe", "GA-UnwrapMe.pak")], gaum.Artifacts.Select(a => a.RelativeTargetPath));

        // ④ 直接拖一个 pak
        var cheongsamFile = WriteDrop("cheongsam.pak", "PAK:cheongsam");
        var cheongsam = Assert.Single(await f.Imports.ImportSingleAsync(cheongsamFile)).Package!;
        Assert.Equal([P("pak_mods", "cheongsam", "cheongsam.pak")], cheongsam.Artifacts.Select(a => a.RelativeTargetPath));

        // ⑤ 单独拖 modinfo.ini：拒收并说明，不再按 UE 的目录装进 Content\Paks\~mods
        var modInfo = Assert.Single(await f.Imports.ImportSingleAsync(WriteDrop("modinfo.ini", "name=x"), "Content/Paks/~mods"));
        Assert.False(modInfo.Success);
        Assert.Contains("modinfo.ini", modInfo.ErrorMessage);

        // ⑥ 把解压出来的 natives / reframework 文件夹本身拖进来：那一层是安装位置，不是包装
        var nativesFolder = WriteFolder(P("Short Skirt", "natives"), new()
        {
            ["EGS/character/skirt.mesh.250925211"] = "MESH:skirt",
            ["STM/character/skirt.tex.241106027"] = "TEX:skirt",
        });
        var skirt = Assert.Single(await f.Imports.ImportSingleAsync(nativesFolder)).Package!;
        Assert.Equal("Short Skirt", skirt.DisplayName);
        Assert.Equal(new[]
        {
            P("natives", "EGS", "character", "skirt.mesh.250925211"),
            P("natives", "STM", "character", "skirt.tex.241106027"),
        }, skirt.Artifacts.Select(a => a.RelativeTargetPath).OrderBy(p => p, StringComparer.Ordinal));

        var scriptFolder = WriteFolder(P("Free Camera", "reframework"), new()
        {
            ["autorun/free_camera.lua"] = "-- cam",
            ["data/free_camera.json"] = "{}",
        });
        var camera = Assert.Single(await f.Imports.ImportSingleAsync(scriptFolder)).Package!;
        Assert.Equal(new[]
        {
            P("reframework", "autorun", "free_camera.lua"),
            P("reframework", "data", "free_camera.json"),
        }, camera.Artifacts.Select(a => a.RelativeTargetPath).OrderBy(p => p, StringComparer.Ordinal));

        // ⑦ 部署：每个文件都在游戏 / REFramework 会读的位置
        var all = new[] { grace, infinity, gaum, cheongsam, skirt, camera };
        var originals = SnapshotRoot(gameRoot);
        await f.Profiles.AddPackagesToCurrentProfileAsync(all);
        foreach (var package in all)
            await f.Profiles.SetPackageEnabledFlagAsync(package.PackageKey, true);
        var deployed = await f.DeployAsync();
        Assert.Equal(DeploymentStatus.Committed, deployed.Status);

        var expected = all.SelectMany(p => p.Artifacts.Select(a => Path.Combine(gameRoot, a.RelativeTargetPath))).ToList();
        Assert.All(expected, path => Assert.True(File.Exists(path), $"没有部署: {path}"));
        Assert.Equal("PAK:grace", await File.ReadAllTextAsync(
            Path.Combine(gameRoot, "pak_mods", "Grace Jacket Modular", "1-Grace Jacket Modular Textures Only.pak")));
        Assert.Equal("-- infinity", await File.ReadAllTextAsync(Path.Combine(gameRoot, "reframework", "autorun", "Infinity.lua")));

        // 游戏根下只多出这三棵树，没有 autorun、EGS、STM、<包名>、modinfo.ini、截图
        Assert.Equal(new[] { "natives", "pak_mods", "reframework" },
            Directory.GetDirectories(gameRoot).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal));
        Assert.Equal(originals, SnapshotRoot(gameRoot));

        // ⑧ 冲突检测认新位置：再来一个改同一个 natives 文件的 MOD
        var rival = Assert.Single(await f.Imports.ImportSingleAsync(CreateArchive("Other Skirt", new()
        {
            ["natives/STM/character/skirt.tex.241106027"] = "TEX:other",
        }))).Package!;
        await f.Profiles.AddPackagesToCurrentProfileAsync([rival]);
        await f.Profiles.SetPackageEnabledFlagAsync(rival.PackageKey, true);
        var view = await f.Views.BuildAsync();
        Assert.Contains(view.Conflicts, c => c.TargetPath.EndsWith("skirt.tex.241106027", StringComparison.OrdinalIgnoreCase));
        await f.Profiles.SetPackageEnabledFlagAsync(rival.PackageKey, false);

        // ⑨ 回滚：撤销最近一次部署后，它放进去的文件全部消失
        await f.Profiles.SetPackageEnabledFlagAsync(camera.PackageKey, false);
        var withoutCamera = await f.DeployAsync();
        Assert.False(File.Exists(Path.Combine(gameRoot, "reframework", "autorun", "free_camera.lua")));
        await f.Deployment.RollbackAsync(withoutCamera);
        Assert.True(File.Exists(Path.Combine(gameRoot, "reframework", "autorun", "free_camera.lua")));

        // ⑩ 全部禁用：游戏目录回到原样
        foreach (var package in all)
            await f.Profiles.SetPackageEnabledFlagAsync(package.PackageKey, false);
        var removed = await f.DeployAsync();
        Assert.Equal(DeploymentStatus.Committed, removed.Status);
        Assert.All(expected, path => Assert.False(File.Exists(path), $"禁用后仍残留: {path}"));
        Assert.Equal(originals, SnapshotRoot(gameRoot));
    }

    [Fact]
    public async Task 没有modinfo的合集包_每个有名字的pak各成一个包()
    {
        var gameRoot = CreateGameRoot();
        var f = await Fixture.OpenAsync(_root, gameRoot, Path.Combine(gameRoot, "pak_mods"));

        var results = await f.Imports.ImportSingleAsync(CreateArchive("Outfit Pack", new()
        {
            ["cheongsam.pak"] = "PAK:a",
            ["Transparent cheongsam.pak"] = "PAK:b",
        }));

        Assert.Equal(["cheongsam", "Transparent cheongsam"], results.Select(r => r.Package!.DisplayName));
        Assert.Equal(
            [P("pak_mods", "cheongsam", "cheongsam.pak"), P("pak_mods", "Transparent cheongsam", "Transparent cheongsam.pak")],
            results.SelectMany(r => r.Package!.Artifacts).Select(a => a.RelativeTargetPath));
    }

    // ─── 存量修复 ───

    [Fact]
    public async Task 诊断包里的错位现场_一键修复后各归其位()
    {
        var gameRoot = CreateGameRoot();
        var downloads = Path.Combine(_root, "downloads");          // 玩家第一次填的"MOD 路径"：放压缩包的文件夹
        Directory.CreateDirectory(downloads);
        await File.WriteAllTextAsync(Path.Combine(downloads, "别的东西.zip"), "KEEP");

        var f = await Fixture.OpenAsync(_root, gameRoot, Path.Combine(gameRoot, "mods"));

        // 旧版本留下的包（字段照抄诊断包）
        var legacy = new LegacyBuilder(f, _root);
        var pak = await legacy.AddAsync("cheongsam", PackageKind.Mod, false, null,
            [("cheongsam.pak", "PAK:cheongsam", ArtifactType.ModFile)]);
        var pak2 = await legacy.AddAsync("GA-UnwrapMe", PackageKind.Mod, false, null,
            [("GA-UnwrapMe.pak", "PAK:gaum", ArtifactType.ModFile)]);
        var script = await legacy.AddAsync("reframework", PackageKind.Plugin, true, null,
            [(P("autorun", "Infinity.lua"), "-- infinity", ArtifactType.ModFile)]);
        var script2 = await legacy.AddAsync("reframework_2", PackageKind.Plugin, true, null,
        [
            (P("autorun", "GraceModular.lua"), "-- main", ArtifactType.ModFile),
            (P("data", "GraceModular_outfit_settings.json"), "{}", ArtifactType.Other),
            (P("images", "GraceModular", "ModPanel.png"), "PNG:panel", ArtifactType.PreviewImage),
        ]);
        var natives = await legacy.AddAsync("natives", PackageKind.Config, true, null,
        [
            (P("EGS", "character", "ch0200_10_77.mesh.250925211"), "MESH", ArtifactType.Other),
            (P("STM", "UmbrellaEngineer", "Grace", "Outfit", "tshirt.pfb.18"), "PFB", ArtifactType.Other),
        ]);
        var fluffyInfo = await legacy.AddAsync("GraceJacketModular-799-3-0-1774725148", PackageKind.Config, true, null,
            [("modinfo.ini", "name=Grace", ArtifactType.ConfigFile), ("ModPic.jpg", "JPEG", ArtifactType.PreviewImage)]);
        var looseInfo = await legacy.AddAsync("modinfo", PackageKind.Config, false, P("Content", "Paks", "~mods"),
            [("modinfo.ini", "name=x", ArtifactType.ConfigFile)], enabled: false);
        var loader = await legacy.AddAsync("REFramework-13-Nightly01313-1774870406", PackageKind.Plugin, true, null,
            [("dinput8.dll", "REFRAMEWORK", ArtifactType.PluginFile)]);

        // 旧版本在两个"MOD 路径"下各留了一份部署清单，文件都还在盘上
        // 第一份：MOD 路径 = 下载文件夹
        await legacy.WriteStateAsync(gameRoot, downloads,
        [
            legacy.Deployed(Path.Combine(downloads, "cheongsam", "cheongsam.pak"), "PAK:cheongsam", pak),
            legacy.Deployed(Path.Combine(gameRoot, "autorun", "Infinity.lua"), "-- infinity", script),
        ]);
        // 第二份：MOD 路径 = 游戏根。换路径时旧版本把自己早先放的文件当成"原有文件"备份了一份
        await legacy.WriteStateAsync(gameRoot, gameRoot,
        [
            legacy.Deployed(Path.Combine(gameRoot, "cheongsam", "cheongsam.pak"), "PAK:cheongsam", pak),
            legacy.Deployed(Path.Combine(gameRoot, "GA-UnwrapMe", "GA-UnwrapMe.pak"), "PAK:gaum", pak2),
            legacy.Deployed(Path.Combine(gameRoot, "autorun", "Infinity.lua"), "-- infinity", script),
            legacy.Deployed(Path.Combine(gameRoot, "autorun", "GraceModular.lua"), "-- main", script2),
            legacy.Deployed(Path.Combine(gameRoot, "data", "GraceModular_outfit_settings.json"), "{}", script2),
            legacy.Deployed(Path.Combine(gameRoot, "EGS", "character", "ch0200_10_77.mesh.250925211"), "MESH", natives),
            legacy.Deployed(Path.Combine(gameRoot, "STM", "UmbrellaEngineer", "Grace", "Outfit", "tshirt.pfb.18"), "PFB", natives),
            legacy.Deployed(Path.Combine(gameRoot, "modinfo.ini"), "name=Grace", fluffyInfo),
            legacy.Deployed(Path.Combine(gameRoot, "Content", "Paks", "~mods", "modinfo.ini"), "name=x", looseInfo),
            legacy.Deployed(Path.Combine(gameRoot, "dinput8.dll"), "REFRAMEWORK", loader),
        ], selfBackups: [Path.Combine(gameRoot, "autorun", "Infinity.lua")]);

        // 清单里有一个文件后来被玩家自己换过：不是我们放的那个了，不能删
        var tampered = Path.Combine(gameRoot, "data", "GraceModular_outfit_settings.json");
        await File.WriteAllTextAsync(tampered, "{\"player\":\"edited\"}");

        var service = f.RepairService();

        var status = await service.InspectAsync();
        Assert.True(status.NeedsRepair);
        Assert.Equal(3, status.MisplacedPackages);   // reframework、reframework_2、natives（pak 包本身不用改）
        Assert.Equal(2, status.JunkPackages);        // 两个只有 modinfo.ini 的包
        Assert.True(status.StrandedFiles >= 10);

        var result = await service.RepairAsync();
        Assert.True(result.Success, result.Error);
        Assert.Equal(3, result.RepairedPackages);
        Assert.Equal(2, result.RemovedPackages);
        Assert.Equal([tampered], result.KeptFiles);

        // 放错的文件都撤了，空目录也清了
        Assert.False(Directory.Exists(Path.Combine(downloads, "cheongsam")));
        Assert.Equal("KEEP", await File.ReadAllTextAsync(Path.Combine(downloads, "别的东西.zip")));
        foreach (var gone in new[] { "cheongsam", "GA-UnwrapMe", "autorun", "EGS", "STM", "Content" })
            Assert.False(Directory.Exists(Path.Combine(gameRoot, gone)), $"还留着错位目录: {gone}");
        Assert.False(File.Exists(Path.Combine(gameRoot, "modinfo.ini")));
        // 被玩家改过的那个原样留下
        Assert.Equal("{\"player\":\"edited\"}", await File.ReadAllTextAsync(tampered));

        // 重新装到了正确位置
        Assert.Equal("PAK:cheongsam", await File.ReadAllTextAsync(Path.Combine(gameRoot, "pak_mods", "cheongsam", "cheongsam.pak")));
        Assert.Equal("PAK:gaum", await File.ReadAllTextAsync(Path.Combine(gameRoot, "pak_mods", "GA-UnwrapMe", "GA-UnwrapMe.pak")));
        Assert.Equal("-- infinity", await File.ReadAllTextAsync(Path.Combine(gameRoot, "reframework", "autorun", "Infinity.lua")));
        Assert.Equal("-- main", await File.ReadAllTextAsync(Path.Combine(gameRoot, "reframework", "autorun", "GraceModular.lua")));
        Assert.Equal("{}", await File.ReadAllTextAsync(
            Path.Combine(gameRoot, "reframework", "data", "GraceModular_outfit_settings.json")));
        Assert.Equal("PNG:panel", await File.ReadAllTextAsync(
            Path.Combine(gameRoot, "reframework", "images", "GraceModular", "ModPanel.png")));
        Assert.Equal("MESH", await File.ReadAllTextAsync(
            Path.Combine(gameRoot, "natives", "EGS", "character", "ch0200_10_77.mesh.250925211")));
        Assert.Equal("PFB", await File.ReadAllTextAsync(
            Path.Combine(gameRoot, "natives", "STM", "UmbrellaEngineer", "Grace", "Outfit", "tshirt.pfb.18")));
        Assert.Equal("REFRAMEWORK", await File.ReadAllTextAsync(Path.Combine(gameRoot, "dinput8.dll")));

        // 列表：空包没了，其余还在、仍然启用
        var keys = f.Repository.GetAllPackages().Select(p => p.PackageKey).ToHashSet();
        Assert.DoesNotContain("GraceJacketModular-799-3-0-1774725148", keys);
        Assert.DoesNotContain("modinfo", keys);
        var entries = f.Profiles.CurrentProfile!.Packages.ToDictionary(p => p.PackageKey);
        Assert.Equal(6, entries.Count);
        Assert.All(entries.Values, e => Assert.True(e.IsEnabled));
        Assert.Equal(PackageKind.Plugin, entries["natives"].Kind);
        Assert.Equal(PackageKind.Plugin, f.Repository.GetByKey("natives")!.Kind);
        // 重启后读回来的也是修过的（manifest 与索引都落盘了）
        var reopened = new PackageRepository(NullLogger<PackageRepository>.Instance, f.Store, Path.Combine(_root, "Data"));
        await reopened.SetCurrentGameAsync(GameName);
        Assert.Equal([P("natives", "EGS", "character", "ch0200_10_77.mesh.250925211"),
                P("natives", "STM", "UmbrellaEngineer", "Grace", "Outfit", "tshirt.pfb.18")],
            reopened.GetByKey("natives")!.Artifacts.Select(a => a.RelativeTargetPath));

        // 修过之后不再提示，再点一次也不会动任何东西
        Assert.False((await service.InspectAsync()).NeedsRepair);
        var again = await service.RepairAsync();
        Assert.True(again.Success);
        Assert.Equal(0, again.RepairedPackages + again.RemovedPackages + again.RemovedFiles);

        // 之后的禁用走正常流程，能把文件收干净（"把自己的文件当原有文件放回去"的坑没有带过来）
        foreach (var key in entries.Keys)
            await f.Profiles.SetPackageEnabledFlagAsync(key, false);
        var disabled = await f.DeployAsync();
        Assert.Equal(DeploymentStatus.Committed, disabled.Status);
        Assert.False(File.Exists(Path.Combine(gameRoot, "reframework", "autorun", "Infinity.lua")));
        Assert.False(File.Exists(Path.Combine(gameRoot, "pak_mods", "cheongsam", "cheongsam.pak")));
        Assert.False(File.Exists(Path.Combine(gameRoot, "dinput8.dll")));
    }

    [Fact]
    public async Task 文件被占用时_修复停下并说明_关掉游戏后再点能接着修完()
    {
        var gameRoot = CreateGameRoot();
        var f = await Fixture.OpenAsync(_root, gameRoot, Path.Combine(gameRoot, "mods"));
        var legacy = new LegacyBuilder(f, _root);
        var pak = await legacy.AddAsync("cheongsam", PackageKind.Mod, false, null,
            [("cheongsam.pak", "PAK:cheongsam", ArtifactType.ModFile)]);
        var stale = Path.Combine(gameRoot, "cheongsam", "cheongsam.pak");
        await legacy.WriteStateAsync(gameRoot, gameRoot, [legacy.Deployed(stale, "PAK:cheongsam", pak)]);

        var service = f.RepairService();
        PlacementRepairResult blocked;
        using (new FileStream(stale, FileMode.Open, FileAccess.Read, FileShare.Read))
            blocked = await service.RepairAsync();

        Assert.False(blocked.Success);
        Assert.True(File.Exists(stale));
        // 没修完就不动包：列表与磁盘保持一致，提示也还在
        Assert.Equal(["cheongsam.pak"], f.Repository.GetByKey("cheongsam")!.Artifacts.Select(a => a.RelativeTargetPath));
        Assert.True((await service.InspectAsync()).NeedsRepair);

        var retried = await service.RepairAsync();
        Assert.True(retried.Success, retried.Error);
        Assert.False(File.Exists(stale));
        Assert.True(File.Exists(Path.Combine(gameRoot, "pak_mods", "cheongsam", "cheongsam.pak")));
    }

    // ─── 与通用「装错位置」修复的分工 ───

    /// <summary>
    /// 两套修复不能在同一款游戏上同时出现：RE 游戏只走提示条的专用修复，
    /// 通用的落位检测（启动弹窗 + 体检 InstallPlacement 项）对它恒报"无"。
    ///
    /// 这里特意造一个通用检测**本来会报**的现场（同一个包托管着一个文件、该装的位置却没装），
    /// 先确认它确实构成通用意义上的"装错位置"，再确认体检把它交给了专用修复。
    /// </summary>
    [Fact]
    public async Task RE游戏的装错位置只归专用修复_通用检测与启动弹窗让路()
    {
        var gameRoot = CreateGameRoot();
        var f = await Fixture.OpenAsync(_root, gameRoot, Path.Combine(gameRoot, "pak_mods"));
        var legacy = new LegacyBuilder(f, _root);
        // 旧版本把 reframework 这一层剥掉了的脚本包
        var script = await legacy.AddAsync("reframework", PackageKind.Plugin, true, null,
            [(P("autorun", "Infinity.lua"), "-- infinity", ArtifactType.ModFile)]);
        // 当前 MOD 路径名下的清单里，它的文件在另一个位置
        await legacy.WriteStateAsync(gameRoot, f.Game.CurrentModPath,
            [legacy.Deployed(Path.Combine(gameRoot, "old-place", "Infinity.lua"), "-- infinity", script)]);

        // 前提：按通用规则这就是"装错位置"（不让路的话启动时会弹通用的修复框）
        var state = await f.State.ReadAsync(GameName, f.Game.CurrentGamePath, f.Game.CurrentModPath);
        var rawDrift = UEModManager.Services.InstallLayout.DeploymentDriftDetector.Detect(
            state.Files.Select(file => new UEModManager.Services.InstallLayout.OwnedTarget(file.TargetPath, file.PackageKey)),
            f.Views.DescribePlacement().ExpectedTargets);
        Assert.True(rawDrift.HasDrift);

        var repair = f.RepairService();
        var health = new HealthCheckService(NullLogger<HealthCheckService>.Instance,
            f.Game, f.Profiles, f.Repository, f.Views, f.State, repair);

        // 通用检测让路：启动弹窗（OfferInstallPlacementRepairAsync 看的就是这个结果）不会出现
        var generic = await health.CheckInstallPlacementAsync();
        Assert.False(generic.Drift.HasDrift);
        Assert.Empty(generic.Issues);

        // 体检里只有专用修复那一项，指向提示条的「一键修复」
        var checks = (await health.CheckAsync()).Checks;
        Assert.DoesNotContain(checks, c => c.Name == HealthCheckService.InstallPlacementCheckName);
        var item = Assert.Single(checks, c => c.Name == HealthCheckService.ReEnginePlacementCheckName);
        Assert.Equal(UEModManager.Health.HealthStatus.Warning, item.Status);
        Assert.True((await repair.InspectAsync()).NeedsRepair);

        // 专用修复修完，两边都安静
        var result = await repair.RepairAsync();
        Assert.True(result.Success, result.Error);
        Assert.Equal("-- infinity",
            await File.ReadAllTextAsync(Path.Combine(gameRoot, "reframework", "autorun", "Infinity.lua")));
        Assert.False(File.Exists(Path.Combine(gameRoot, "old-place", "Infinity.lua")));
        Assert.False((await repair.InspectAsync()).NeedsRepair);
        Assert.DoesNotContain((await health.CheckAsync()).Checks,
            c => c.Name is HealthCheckService.InstallPlacementCheckName or HealthCheckService.ReEnginePlacementCheckName);
    }

    /// <summary>反过来：不是 RE 引擎的游戏，专用修复不出声（提示条不显示），装错位置归通用检测。</summary>
    [Fact]
    public async Task 非RE游戏_专用修复不出声_由通用检测负责()
    {
        Assert.All(Enum.GetValues<EngineType>(), engine =>
            Assert.Equal(engine == EngineType.REEngine, HealthCheckService.UsesEnginePlacementRepair(engine)));

        var gameRoot = CreateGameRoot();
        var f = await Fixture.OpenAsync(_root, gameRoot, Path.Combine(gameRoot, "pak_mods"));
        var legacy = new LegacyBuilder(f, _root);
        await legacy.AddAsync("reframework", PackageKind.Plugin, true, null,
            [(P("autorun", "Infinity.lua"), "-- infinity", ArtifactType.ModFile)]);
        var repair = f.RepairService();
        Assert.True((await repair.InspectAsync()).NeedsRepair);

        // 同样的包换到一款 UE 游戏名下：专用修复既不提示、也不动任何东西
        f.Game.Config.GameName = "黑神话·悟空";
        Assert.Equal(PlacementRepairStatus.None, await repair.InspectAsync());
        var untouched = await repair.RepairAsync();
        Assert.True(untouched.Success);
        Assert.Equal(0, untouched.RepairedPackages + untouched.RemovedPackages + untouched.RemovedFiles);

        // 体检里出现的是通用那一项
        var health = new HealthCheckService(NullLogger<HealthCheckService>.Instance,
            f.Game, f.Profiles, f.Repository, f.Views, f.State, repair);
        var checks = (await health.CheckAsync()).Checks;
        Assert.Contains(checks, c => c.Name == HealthCheckService.InstallPlacementCheckName);
        Assert.DoesNotContain(checks, c => c.Name == HealthCheckService.ReEnginePlacementCheckName);
    }

    [Fact]
    public async Task 老配置里填错的MOD路径_加载时改成pak_mods()
    {
        var gameRoot = CreateGameRoot();
        var configPath = Path.Combine(_root, "legacy-config.json");
        var seed = new GameConfigService(NullLogger<GameConfigService>.Instance, configPath);
        seed.Config.GameName = GameName;
        seed.Config.GamePath = gameRoot;
        seed.Config.ModPath = Path.Combine(gameRoot, "mods");
        await seed.SaveConfigAsync();

        var loaded = new GameConfigService(NullLogger<GameConfigService>.Instance, configPath);
        await loaded.LoadConfigAsync();

        var expected = Path.Combine(gameRoot, "pak_mods");
        Assert.Equal(expected, loaded.CurrentModPath, ignoreCase: true);
        Assert.Equal(expected, loaded.Config.ModPath, ignoreCase: true);

        // 其它引擎的 MOD 路径仍由玩家决定
        loaded.Config.GameName = "杀戮尖塔2";
        loaded.Config.ModPath = Path.Combine(gameRoot, "anything");
        Assert.Equal(Path.Combine(gameRoot, "anything"), loaded.CurrentModPath);
    }

    // ─── 场景搭建 ───

    private string CreateGameRoot()
    {
        var root = Path.Combine(_root, "steamapps", "common", "RESIDENT EVIL requiem BIOHAZARD requiem");
        foreach (var rel in new[] { "re9.exe", "re_chunk_000.pak", "re_chunk_000.pak.sub_000.pak" })
        {
            Directory.CreateDirectory(root);
            File.WriteAllText(Path.Combine(root, rel), "ORIGINAL:" + rel);
        }
        return root;
    }

    private string CreateArchive(string name, Dictionary<string, string> entries)
    {
        var staging = WriteFolder(Path.Combine("staging", Guid.NewGuid().ToString("N")), entries);
        var zip = Path.Combine(_root, name + ".zip");
        ZipFile.CreateFromDirectory(staging, zip);
        return zip;
    }

    private string WriteFolder(string relativeFolder, Dictionary<string, string> entries)
    {
        var folder = Path.Combine(_root, "drops", relativeFolder);
        foreach (var (rel, content) in entries)
        {
            var full = Path.Combine(folder, rel.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, content);
        }
        return folder;
    }

    private string WriteDrop(string fileName, string content)
    {
        var folder = Path.Combine(_root, "drops", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, fileName);
        File.WriteAllText(path, content);
        return path;
    }

    /// <summary>游戏根顶层原有文件的名字、大小、时间，用来证明没碰游戏本体。</summary>
    private static string SnapshotRoot(string gameRoot)
        => string.Join("\n", Directory.GetFiles(gameRoot, "*", SearchOption.TopDirectoryOnly)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .Select(p => new FileInfo(p))
            .Select(i => $"{i.Name}|{i.Length}|{i.LastWriteTimeUtc.Ticks}"));

    /// <summary>按旧版本的样子造包、造部署清单。</summary>
    private sealed class LegacyBuilder(Fixture f, string root)
    {
        public async Task<Package> AddAsync(string key, PackageKind kind, bool layout, string? targetRoot,
            (string Target, string Content, ArtifactType Type)[] files, bool enabled = true)
        {
            var package = new Package
            {
                PackageKey = key, DisplayName = key, Kind = kind, HostGameName = GameName,
                PreservesInstallLayout = layout, TargetRootPath = targetRoot,
                ImportSourcePath = Path.Combine(root, "downloads", key + ".zip"),
            };
            foreach (var (target, content, type) in files)
            {
                var temp = Path.Combine(root, "legacy-src", Guid.NewGuid().ToString("N"), Path.GetFileName(target));
                Directory.CreateDirectory(Path.GetDirectoryName(temp)!);
                await File.WriteAllTextAsync(temp, content);
                var (relPath, hash, size) = await f.Store.StoreFileAsync(key, temp, target);
                package.Artifacts.Add(new PackageArtifact
                {
                    PackageId = package.Id, RelativeSourcePath = relPath, RelativeTargetPath = target,
                    FileName = Path.GetFileName(target), FileHash = hash, FileSize = size, ArtifactType = type,
                });
            }

            await f.Repository.RegisterPackageAsync(package);
            await f.Profiles.AddPackagesToCurrentProfileAsync([package]);
            await f.Profiles.SetPackagePlacementAsync(key, kind, targetRoot);
            await f.Profiles.SetPackageEnabledFlagAsync(key, enabled);
            return package;
        }

        /// <summary>把一个"已部署"的文件写到盘上，并返回它在清单里的记录（哈希稍后算）。</summary>
        public (string Path, string Content, Package Owner) Deployed(string path, string content, Package owner)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
            return (path, content, owner);
        }

        public async Task WriteStateAsync(string gameRoot, string modRoot,
            (string Path, string Content, Package Owner)[] files, string[]? selfBackups = null)
        {
            var state = new DeploymentState
            {
                HostGameName = GameName,
                GameRootPath = DeploymentStateStore.NormalizeRoot(gameRoot),
                ModRootPath = DeploymentStateStore.NormalizeRoot(modRoot),
                Revision = Guid.NewGuid(),
            };
            foreach (var (path, _, owner) in files)
            {
                // 旧版本换 MOD 路径时的行为：目标位置上已有的文件（其实是它自己早先放的）被存成"原有文件"
                var original = selfBackups?.Contains(path, StringComparer.OrdinalIgnoreCase) == true
                    ? await f.State.PreserveOriginalAsync(state, path)
                    : null;
                state.Files.Add(new ManagedDeploymentFile
                {
                    TargetPath = path,
                    RelativeTargetPath = Path.GetFileName(path),
                    PackageKey = owner.PackageKey, PackageDisplayName = owner.DisplayName, Kind = owner.Kind,
                    FileHash = await ObjectStore.ComputeFileHashAsync(path),
                    FileSize = new FileInfo(path).Length,
                    OriginalFilePath = original,
                });
            }
            await f.State.WriteAsync(state);
        }
    }

    private sealed record Fixture(
        GameConfigService Game, ObjectStore Store, PackageRepository Repository, ProfileService Profiles,
        PackageImportService Imports, ResolvedViewBuilder Views, DeploymentStateStore State,
        DeploymentPlanner Planner, DeploymentService Deployment)
    {
        public static async Task<Fixture> OpenAsync(string root, string gamePath, string configuredModPath)
        {
            var data = Path.Combine(root, "Data");
            var store = new ObjectStore(NullLogger<ObjectStore>.Instance, Path.Combine(root, "Repository"));
            var repository = new PackageRepository(NullLogger<PackageRepository>.Instance, store, data);
            var profiles = new ProfileService(NullLogger<ProfileService>.Instance, data);
            var game = new GameConfigService(NullLogger<GameConfigService>.Instance, Path.Combine(root, "config.json"));
            game.Config.GameName = GameName;
            game.Config.GamePath = gamePath;
            game.Config.ModPath = configuredModPath;

            await repository.SetCurrentGameAsync(GameName);
            await profiles.SetCurrentGameAsync(GameName);

            var overwrites = new OverwriteStore(NullLogger<OverwriteStore>.Instance, repository, null!,
                data, Path.Combine(root, "Overwrites"));
            await overwrites.SetCurrentGameAsync(GameName);

            var imports = new PackageImportService(NullLogger<PackageImportService>.Instance,
                repository, store, game,
                new RepositoryReclaimService(NullLogger<RepositoryReclaimService>.Instance, store, data),
                new AssetIndexService(NullLogger<AssetIndexService>.Instance, store, data));
            var views = new ResolvedViewBuilder(NullLogger<ResolvedViewBuilder>.Instance, repository, profiles,
                new ConfigMergeEngine(NullLogger<ConfigMergeEngine>.Instance), overwrites, game);
            var state = new DeploymentStateStore(NullLogger<DeploymentStateStore>.Instance,
                Path.Combine(root, "DeploymentState"));

            return new Fixture(game, store, repository, profiles, imports, views, state,
                new DeploymentPlanner(NullLogger<DeploymentPlanner>.Instance,
                    repository, store, profiles, game, views, state),
                new DeploymentService(NullLogger<DeploymentService>.Instance,
                    [new CopyBackend(NullLogger<CopyBackend>.Instance)], overwrites, state,
                    Path.Combine(root, "Backups")));
        }

        public ReEnginePlacementRepairService RepairService()
            => new(NullLogger<ReEnginePlacementRepairService>.Instance, Game, Repository, Profiles, State, Planner, Deployment);

        public async Task<DeploymentTransaction> DeployAsync()
        {
            var view = await Views.BuildAsync();
            var plan = await Planner.CreatePlanForViewAsync(view);
            return await Deployment.ExecuteAsync(plan);
        }
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); }
        catch { /* 临时目录清理失败不影响测试结论 */ }
    }
}
