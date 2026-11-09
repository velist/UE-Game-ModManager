using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using UEModManager.Models;
using UEModManager.Services;
using UEModManager.Services.Backends;
using UEModManager.Services.Config;
using UEModManager.Services.Conflict;
using UEModManager.Services.DeploymentPlanning;
using UEModManager.Services.Gta5;
using UEModManager.Services.Gta5.Rpf;

namespace UEModManager.Tests.Services;

/// <summary>
/// GTA5 第二期端到端：<b>真实 zip / .oiv 导入 → 启用 → 合成 mods\update\update.rpf → 部署 → 禁用回滚</b>，不 mock 任何一层。
///
/// 原版 update.rpf 用自己构造的 OPEN 档案代替（真实原版是 NG 加密，读它需要运行时从玩家 exe 提取的密钥，
/// 那条路径由 Core 的合成 NG 测试与可选的真机测试覆盖）。断言原版档案在整个过程中一个字节都没变。
/// </summary>
public sealed class Gta5ArchiveEndToEndTests : IDisposable
{
    private const string GameName = Gta5Game.LegacyGameName;

    private const string VanillaDlcList =
        "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\r\n<SMandatoryPacksData>\r\n\t<Paths>\r\n" +
        "\t\t<Item>platform:/dlcPacks/mpBeach/</Item>\r\n\t\t<Item>dlcpacks:/mpbusiness/</Item>\r\n" +
        "\t</Paths>\r\n</SMandatoryPacksData>\r\n";

    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "UEModManager.Tests", "Gta5ArchiveE2E", Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task AddonCars_MergeIntoDlclist_AndDisablingOneRemovesOnlyItsEntry()
    {
        var gameRoot = CreateGame();
        var vanillaHash = HashOf(Path.Combine(gameRoot, "update", "update.rpf"));
        var f = await Fixture.OpenAsync(_root, gameRoot);

        var lambo = await ImportOneAsync(f, CreateArchive("Lambo Huracan", new()
        {
            ["Lambo Huracan/dlcpacks/lambo/dlc.rpf"] = "DLC:lambo",
            ["Lambo Huracan/readme.txt"] = "把 lambo 文件夹放进 dlcpacks，并在 dlclist.xml 里加一行",
        }));
        var ferrari = await ImportOneAsync(f, CreateArchive("Ferrari", new()
        {
            ["ferrari/dlc.rpf"] = "DLC:ferrari",
        }));

        // dlc.rpf 是普通文件，dlclist 登记是 update.rpf 的补丁
        var updateTarget = Path.Combine("mods", "update", "update.rpf");
        Assert.Contains(lambo.Artifacts, a => a.RelativeTargetPath == Path.Combine("mods", "update", "x64", "dlcpacks", "lambo", "dlc.rpf"));
        Assert.Contains(lambo.Artifacts, a => a.RelativeTargetPath == updateTarget && a.RelativeSourcePath.EndsWith(".gta5patch"));

        await f.EnableAsync(lambo, ferrari);
        Assert.Equal(DeploymentStatus.Committed, (await f.DeployAsync()).Status);

        var composed = Path.Combine(gameRoot, updateTarget);
        // 按加载顺序合成：优先级最高的（列表最上面的 lambo）最后应用，它的条目排在最后、最后加载
        Assert.Equal(["mpbusiness", "ferrari", "lambo"], PacksIn(composed));
        Assert.Equal("DLC:lambo", ReadDeployed(gameRoot, "mods", "update", "x64", "dlcpacks", "lambo", "dlc.rpf"));
        Assert.Equal("DLC:ferrari", ReadDeployed(gameRoot, "mods", "update", "x64", "dlcpacks", "ferrari", "dlc.rpf"));
        // 原版条目原样保留（OPEN 写回）
        Assert.Contains("platform:/dlcPacks/mpBeach/", DlcListText(composed));
        Assert.Equal(vanillaHash, HashOf(Path.Combine(gameRoot, "update", "update.rpf")));

        // 禁用 lambo：只少了它那一项，ferrari 与原版项都在 —— 不是整份覆盖
        await f.Profiles.SetPackageEnabledFlagAsync(lambo.PackageKey, false);
        Assert.Equal(DeploymentStatus.Committed, (await f.DeployAsync()).Status);
        Assert.Equal(["mpbusiness", "ferrari"], PacksIn(composed));
        Assert.False(File.Exists(Path.Combine(gameRoot, "mods", "update", "x64", "dlcpacks", "lambo", "dlc.rpf")));

        // 全部禁用：管理器生成的 update.rpf 整个移除，原版不变
        await f.Profiles.SetPackageEnabledFlagAsync(ferrari.PackageKey, false);
        Assert.Equal(DeploymentStatus.Committed, (await f.DeployAsync()).Status);
        Assert.False(File.Exists(composed));
        var mods = Path.Combine(gameRoot, "mods");
        Assert.True(!Directory.Exists(mods) || !Directory.EnumerateFiles(mods, "*", SearchOption.AllDirectories).Any());
        Assert.Equal(vanillaHash, HashOf(Path.Combine(gameRoot, "update", "update.rpf")));
    }

    [Fact]
    public async Task OivPackage_InstallsIntoModsCopy_TogetherWithAddonCar_AndUninstallsCleanly()
    {
        var gameRoot = CreateGame();
        var vanillaHash = HashOf(Path.Combine(gameRoot, "update", "update.rpf"));
        var f = await Fixture.OpenAsync(_root, gameRoot);

        var oiv = await ImportOneAsync(f, CreateOiv("Realistic Water", """
            <add source="RealWater.asi">RealWater.asi</add>
            <add source="sfx.rpf">x64\audio\sfx\water.rpf</add>
            <archive path="update\update.rpf" createIfNotExist="False" type="RPF7">
              <add source="water.xml">common\data\levels\gta5\water.xml</add>
              <xml path="common\data\dlclist.xml">
                <add append="Last" xpath="/SMandatoryPacksData/Paths"><Item>dlcpacks:/realwater/</Item></add>
              </xml>
              <text path="common\data\info.dat" createIfNotExist="True">
                <add>water=realistic</add>
              </text>
              <archive path="x64\levels\gta5\water.rpf" createIfNotExist="True" type="RPF7">
                <add source="waves.dat">waves.dat</add>
              </archive>
            </archive>
            """, new()
        {
            ["RealWater.asi"] = "ASI",
            ["sfx.rpf"] = "RPF:sfx",
            ["water.xml"] = "<water/>",
            ["waves.dat"] = "WAVES",
        }));
        var car = await ImportOneAsync(f, CreateArchive("Lambo", new() { ["lambo/dlc.rpf"] = "DLC:lambo" }));

        Assert.Equal(PackageKind.Plugin, oiv.Kind);
        Assert.Equal("Realistic Water", oiv.DisplayName);

        await f.EnableAsync(oiv, car);
        Assert.Equal(DeploymentStatus.Committed, (await f.DeployAsync()).Status);

        var composedPath = Path.Combine(gameRoot, "mods", "update", "update.rpf");
        var composed = Rpf7Archive.Read(File.ReadAllBytes(composedPath), "update.rpf", null);
        Assert.Equal("<water/>", Encoding.UTF8.GetString(composed.ReadFile(@"common\data\levels\gta5\water.xml")));
        Assert.Equal("water=realistic\n", Encoding.UTF8.GetString(composed.ReadFile(@"common\data\info.dat")).Replace("\r\n", "\n"));
        Assert.Equal("WAVES", Encoding.UTF8.GetString(composed.OpenNested(@"x64\levels\gta5\water.rpf", false)!.ReadFile("waves.dat")));
        // OIV 的 XML 编辑和追加载具的登记合并在同一份 dlclist 里
        Assert.Equal(["mpbusiness", "lambo", "realwater"], Gta5DlcList.ListPacks(composed.ReadFile(Gta5ArchivePaths.DlcListPath)));

        Assert.Equal("ASI", ReadDeployed(gameRoot, "RealWater.asi"));
        Assert.Equal("RPF:sfx", ReadDeployed(gameRoot, "mods", "x64", "audio", "sfx", "water.rpf"));
        Assert.Equal(vanillaHash, HashOf(Path.Combine(gameRoot, "update", "update.rpf")));

        // 卸载 OIV：它的修改全部消失，追加载具的登记保留
        await f.Profiles.SetPackageEnabledFlagAsync(oiv.PackageKey, false);
        Assert.Equal(DeploymentStatus.Committed, (await f.DeployAsync()).Status);
        var afterOiv = Rpf7Archive.Read(File.ReadAllBytes(composedPath), "update.rpf", null);
        Assert.Null(afterOiv.Find(@"common\data\levels\gta5\water.xml"));
        Assert.Null(afterOiv.Find(@"x64\levels\gta5\water.rpf"));
        Assert.Equal(["mpbusiness", "lambo"], Gta5DlcList.ListPacks(afterOiv.ReadFile(Gta5ArchivePaths.DlcListPath)));
        Assert.False(File.Exists(Path.Combine(gameRoot, "RealWater.asi")));
        Assert.False(File.Exists(Path.Combine(gameRoot, "mods", "x64", "audio", "sfx", "water.rpf")));
    }

    [Fact]
    public async Task UnsupportedOiv_IsRejectedWhole_AndNothingIsStored()
    {
        var gameRoot = CreateGame();
        var f = await Fixture.OpenAsync(_root, gameRoot);

        var oiv = CreateOiv("Carcols Edit", """
            <add source="ok.asi">ok.asi</add>
            <archive path="update\update.rpf" createIfNotExist="False" type="RPF7">
              <pso path="x64\data\carcols.ymt"><add xpath="/CVehicleModelInfoVarGlobal/Kits"><Item/></add></pso>
            </archive>
            """, new() { ["ok.asi"] = "ASI" });

        var result = Assert.Single(await f.Imports.ImportSingleAsync(oiv));
        Assert.False(result.Success);
        Assert.Contains("PSO", result.ErrorMessage);
        Assert.Contains("装一半", result.ErrorMessage);
        Assert.Empty(f.Repository.GetAllPackages());
    }

    [Fact]
    public async Task PlayersOwnOpenIvCopy_IsUsedAsBase_AndRestoredOnDisable()
    {
        var gameRoot = CreateGame();
        // 玩家之前用 OpenIV 在 mods 里做过一份 update.rpf，里面登记了自己手动装的 DLC
        var userCopy = Path.Combine(gameRoot, "mods", "update", "update.rpf");
        Directory.CreateDirectory(Path.GetDirectoryName(userCopy)!);
        var user = Rpf7Archive.CreateEmpty("update.rpf");
        user.WriteFile(Gta5ArchivePaths.DlcListPath, Gta5DlcList.AddPack(Encoding.UTF8.GetBytes(VanillaDlcList), "usercar"));
        File.WriteAllBytes(userCopy, user.Write());
        var userHash = HashOf(userCopy);

        var f = await Fixture.OpenAsync(_root, gameRoot);
        var car = await ImportOneAsync(f, CreateArchive("Lambo", new() { ["lambo/dlc.rpf"] = "DLC:lambo" }));
        await f.EnableAsync(car);
        Assert.Equal(DeploymentStatus.Committed, (await f.DeployAsync()).Status);

        // 玩家自己的登记保留，再加上 lambo
        Assert.Equal(["mpbusiness", "usercar", "lambo"], PacksIn(userCopy));

        // 禁用：部署层把被覆盖的玩家原文件原样还原
        await f.Profiles.SetPackageEnabledFlagAsync(car.PackageKey, false);
        Assert.Equal(DeploymentStatus.Committed, (await f.DeployAsync()).Status);
        Assert.Equal(userHash, HashOf(userCopy));

        // 再启用：仍以玩家那份为基底（快照），而不是把管理器上次生成的结果当基底
        await f.Profiles.SetPackageEnabledFlagAsync(car.PackageKey, true);
        Assert.Equal(DeploymentStatus.Committed, (await f.DeployAsync()).Status);
        Assert.Equal(["mpbusiness", "usercar", "lambo"], PacksIn(userCopy));
    }

    // ─── 场景搭建 ───

    private static async Task<Package> ImportOneAsync(Fixture f, string path)
    {
        var result = Assert.Single(await f.Imports.ImportSingleAsync(path));
        Assert.True(result.Success, result.ErrorMessage);
        return result.Package!;
    }

    /// <summary>传承版游戏根，原版 update.rpf 用 OPEN 档案代替。</summary>
    private string CreateGame()
    {
        var root = Path.Combine(_root, "steamapps", "common", "Grand Theft Auto V");
        Directory.CreateDirectory(Path.Combine(root, "update"));
        foreach (var name in new[] { "GTA5.exe", "PlayGTAV.exe", "x64a.rpf" })
            File.WriteAllText(Path.Combine(root, name), "ORIGINAL:" + name);

        var vanilla = Rpf7Archive.CreateEmpty("update.rpf");
        vanilla.WriteFile(Gta5ArchivePaths.DlcListPath, Encoding.UTF8.GetBytes(VanillaDlcList));
        vanilla.WriteFile(@"common\data\levels\gta5\placeholder.xml", Encoding.UTF8.GetBytes("<keep/>"));
        File.WriteAllBytes(Path.Combine(root, "update", "update.rpf"), vanilla.Write());
        return root;
    }

    private string CreateArchive(string name, Dictionary<string, string> entries)
    {
        var staging = Path.Combine(_root, "staging", Guid.NewGuid().ToString("N"));
        foreach (var (rel, content) in entries)
        {
            var full = Path.Combine(staging, rel.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, content);
        }
        var dir = Path.Combine(_root, "zips", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var zip = Path.Combine(dir, name + ".zip");
        ZipFile.CreateFromDirectory(staging, zip);
        return zip;
    }

    private string CreateOiv(string name, string content, Dictionary<string, string> files)
    {
        var entries = files.ToDictionary(p => "content/" + p.Key, p => p.Value);
        entries["assembly.xml"] = $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <package version="2.2" id="6D501E5D-DD68-42CB-ACA4-A920DFC905E3" target="Five">
              <metadata><name>{name}</name><version><major>1</major><minor>0</minor></version><author><displayName>t</displayName></author></metadata>
              <content>{content}</content>
            </package>
            """;
        var zip = CreateArchive(name, entries);
        var oiv = Path.ChangeExtension(zip, ".oiv");
        File.Move(zip, oiv);
        return oiv;
    }

    private static string[] PacksIn(string rpf)
        => Gta5DlcList.ListPacks(Rpf7Archive.Read(File.ReadAllBytes(rpf), "update.rpf", null).ReadFile(Gta5ArchivePaths.DlcListPath)).ToArray();

    private static string DlcListText(string rpf)
        => Encoding.UTF8.GetString(Rpf7Archive.Read(File.ReadAllBytes(rpf), "update.rpf", null).ReadFile(Gta5ArchivePaths.DlcListPath));

    private static string ReadDeployed(string gameRoot, params string[] parts)
        => File.ReadAllText(Path.Combine([gameRoot, .. parts]));

    private static string HashOf(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private sealed record Fixture(
        ProfileService Profiles, PackageRepository Repository, PackageImportService Imports,
        ResolvedViewBuilder Views, DeploymentPlanner Planner, DeploymentService Deployment)
    {
        public static async Task<Fixture> OpenAsync(string root, string gamePath)
        {
            var data = Path.Combine(root, "Data");
            var store = new ObjectStore(NullLogger<ObjectStore>.Instance, Path.Combine(root, "Repository"));
            var repository = new PackageRepository(NullLogger<PackageRepository>.Instance, store, data);
            var profiles = new ProfileService(NullLogger<ProfileService>.Instance, data);
            var game = new GameConfigService(NullLogger<GameConfigService>.Instance, Path.Combine(root, "config.json"));
            game.Config.GameName = GameName;
            game.Config.GamePath = gamePath;
            game.Config.ModPath = Path.Combine(gamePath, "mods");

            await repository.SetCurrentGameAsync(GameName);
            await profiles.SetCurrentGameAsync(GameName);

            var overwrites = new OverwriteStore(NullLogger<OverwriteStore>.Instance, repository, null!,
                data, Path.Combine(root, "Overwrites"));
            await overwrites.SetCurrentGameAsync(GameName);

            var imports = new PackageImportService(NullLogger<PackageImportService>.Instance,
                repository, store, game,
                new RepositoryReclaimService(NullLogger<RepositoryReclaimService>.Instance, store, data),
                new AssetIndexService(NullLogger<AssetIndexService>.Instance, store, data));
            var composer = new Gta5ArchiveComposer(NullLogger<Gta5ArchiveComposer>.Instance,
                () => Path.Combine(root, "Overwrites", "Gta5Composed"),
                new Gta5KeyProvider(NullLogger<Gta5KeyProvider>.Instance));
            var views = new ResolvedViewBuilder(NullLogger<ResolvedViewBuilder>.Instance, repository, profiles,
                new ConfigMergeEngine(NullLogger<ConfigMergeEngine>.Instance), overwrites, game, composer);
            var state = new DeploymentStateStore(NullLogger<DeploymentStateStore>.Instance,
                Path.Combine(root, "DeploymentState"));

            return new Fixture(profiles, repository, imports, views,
                new DeploymentPlanner(NullLogger<DeploymentPlanner>.Instance,
                    repository, store, profiles, game, views, state),
                new DeploymentService(NullLogger<DeploymentService>.Instance,
                    [new CopyBackend(NullLogger<CopyBackend>.Instance)], overwrites, state,
                    Path.Combine(root, "Backups")));
        }

        public async Task EnableAsync(params Package[] packages)
        {
            await Profiles.AddPackagesToCurrentProfileAsync(packages);
            foreach (var package in packages)
                await Profiles.SetPackageEnabledFlagAsync(package.PackageKey, true);
        }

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
