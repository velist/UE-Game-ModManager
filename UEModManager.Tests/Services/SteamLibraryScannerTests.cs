using UEModManager.Services;
using UEModManager.Services.Games;
using UEModManager.Services.Steam;

namespace UEModManager.Tests.Services;

/// <summary>
/// Steam 清单扫描的 IO 部分：在临时目录里摆出真实的 Steam 目录结构（主库 + libraryfolders.vdf 指向的第二个库）。
/// </summary>
public sealed class SteamLibraryScannerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "UEModManager.Tests", Guid.NewGuid().ToString("N"));
    private readonly string _steam;
    private readonly string _secondLibrary;

    public SteamLibraryScannerTests()
    {
        _root = Path.GetFullPath(_root);
        _steam = Path.Combine(_root, "Steam");
        _secondLibrary = Path.Combine(_root, "第二个 库");
        Directory.CreateDirectory(Path.Combine(_steam, "steamapps", "common"));
        Directory.CreateDirectory(Path.Combine(_secondLibrary, "steamapps", "common"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private SteamLibraryScanner Scanner(params string[] steamRoots)
        => new(null, () => steamRoots.Length == 0 ? new[] { _steam } : steamRoots);

    private static string Escape(string path) => path.Replace("\\", "\\\\");

    private void WriteLibraryFolders(params string[] libraries)
    {
        var entries = string.Join("\n", libraries.Select((path, i) =>
            "\t\"" + i + "\"\n\t{\n\t\t\"path\"\t\t\"" + Escape(path) + "\"\n\t}"));
        File.WriteAllText(
            Path.Combine(_steam, "steamapps", "libraryfolders.vdf"),
            "\"libraryfolders\"\n{\n" + entries + "\n}\n");
    }

    private static string InstallGame(string library, uint appId, string name, string installDir, bool createDirectory = true)
    {
        File.WriteAllText(
            Path.Combine(library, "steamapps", "appmanifest_" + appId + ".acf"),
            "\"AppState\"\n{\n\t\"appid\"\t\t\"" + appId + "\"\n\t\"name\"\t\t\"" + name
            + "\"\n\t\"installdir\"\t\t\"" + installDir + "\"\n}\n");
        var path = Path.Combine(library, "steamapps", "common", installDir);
        if (createDirectory) Directory.CreateDirectory(path);
        return path;
    }

    [Fact]
    public void FindInstallDirectories_GameInSecondLibrary_IsFoundByAppId()
    {
        WriteLibraryFolders(_steam, _secondLibrary);
        InstallGame(_steam, 2358720, "Black Myth: Wukong", "BlackMythWukong");
        var expected = InstallGame(_secondLibrary, 3280350, "DEATH STRANDING 2: ON THE BEACH", "DS2 目录名我们根本不知道");

        var found = Scanner().FindInstallDirectories(GameRegistry.SteamIdentityFor("死亡搁浅2"));

        Assert.Equal(new[] { expected }, found);
    }

    [Fact]
    public void FindInstallDirectories_NoAppIdOnRecord_FallsBackToInstallDirAndTitle()
    {
        WriteLibraryFolders(_steam, _secondLibrary);
        var byDir = InstallGame(_secondLibrary, 111, "不认识的标题", "Some Install Dir");
        var byTitle = InstallGame(_steam, 222, "My Custom Game™", "某个目录");

        Assert.Equal(new[] { byDir }, Scanner().FindInstallDirectories(
            new SteamGameIdentity(Array.Empty<uint>(), new[] { "some install dir" }, Array.Empty<string>())));
        Assert.Equal(new[] { byTitle }, Scanner().FindInstallDirectories(
            GameRegistry.SteamIdentityFor("My Custom Game")));
    }

    [Fact]
    public void FindInstallDirectories_ManifestWithoutDirectoryOnDisk_IsSkipped()
    {
        // Steam 卸载到一半、或移动库之后会留下清单而目录已经不在
        WriteLibraryFolders(_steam);
        InstallGame(_steam, 2868840, "Slay the Spire 2", "Slay the Spire 2", createDirectory: false);

        Assert.Empty(Scanner().FindInstallDirectories(GameRegistry.SteamIdentityFor("杀戮尖塔2")));
    }

    [Fact]
    public void ReadInstalledApps_CorruptAndUnsafeManifests_AreSkippedWithoutFailing()
    {
        WriteLibraryFolders(_steam);
        var good = InstallGame(_steam, 7, "Good", "Good");
        File.WriteAllText(Path.Combine(_steam, "steamapps", "appmanifest_8.acf"), "\0\0 乱码 {{{");
        File.WriteAllText(Path.Combine(_steam, "steamapps", "appmanifest_9.acf"),
            "\"AppState\" { \"appid\" \"9\" \"name\" \"Evil\" \"installdir\" \"..\\\\..\\\\..\" }");
        File.WriteAllText(Path.Combine(_steam, "steamapps", "appmanifest_10.acf"), "");

        var apps = Scanner().ReadInstalledApps();

        Assert.Equal(new[] { good }, apps.Select(a => a.InstallPath));
    }

    [Fact]
    public void GetLibraryRoots_MissingOrCorruptLibraryFolders_StillScansSteamRootItself()
    {
        Assert.Equal(new[] { _steam }, Scanner().GetLibraryRoots());

        File.WriteAllText(
            Path.Combine(_steam, "steamapps", "libraryfolders.vdf"),
            "\"libraryfolders\" { \"0\" { \"path\" \"Q:\\\\Ste");
        var expected = InstallGame(_steam, 7, "Good", "Good");

        Assert.Equal(new[] { expected }, Scanner().ReadInstalledApps().Select(a => a.InstallPath));
    }

    [Fact]
    public void GetLibraryRoots_DeduplicatesAndDropsRelativeEntries()
    {
        var missing = Path.Combine(_root, "不存在的库");
        WriteLibraryFolders(_steam.ToUpperInvariant() + "\\", _secondLibrary, "relative\\path", missing);

        var roots = Scanner(_steam, _steam, "", "not rooted").GetLibraryRoots();

        // 不存在的库留在名单里无害（读清单时自然跳过），相对路径与重复项不进名单
        Assert.Equal(new[] { _steam, _secondLibrary, missing }, roots);
        Assert.Empty(Scanner(_steam).ReadInstalledApps());
    }

    [Fact]
    public void FindInstallDirectories_NoSteamAtAll_ReturnsEmpty()
    {
        var scanner = new SteamLibraryScanner(null, () => new[] { Path.Combine(_root, "没装 Steam") });

        Assert.Empty(scanner.FindInstallDirectories(GameRegistry.SteamIdentityFor("黑神话·悟空")));
    }

    [Fact]
    public void FindInstallDirectories_RootsProviderThrows_ReturnsEmptyInsteadOfFailingTheSearch()
    {
        var scanner = new SteamLibraryScanner(null, () => throw new UnauthorizedAccessException("注册表读不了"));

        Assert.Empty(scanner.FindInstallDirectories(
            new SteamGameIdentity(new uint[] { 1 }, Array.Empty<string>(), Array.Empty<string>())));
    }

    [Fact]
    public void FindInstallDirectories_SameAppInTwoLibraries_ReturnsBoth()
    {
        WriteLibraryFolders(_steam, _secondLibrary);
        var first = InstallGame(_steam, 3764200, "Resident Evil Requiem", "RE9");
        var second = InstallGame(_secondLibrary, 3764200, "Resident Evil Requiem", "RE9");

        Assert.Equal(new[] { first, second }, Scanner().FindInstallDirectories(GameRegistry.SteamIdentityFor("生化危机9")));
    }

    // ─── 读清单只有一处：启动时查 appid 用的也是它 ───

    [Fact]
    public void ReadAppManifests_ReturnsEveryReadableManifest_WhetherOrNotTheGameFolderStillExists()
    {
        var steamApps = Path.Combine(_steam, "steamapps");
        InstallGame(_steam, 489830, "The Elder Scrolls V: Skyrim Special Edition", "Skyrim Special Edition");
        // 安装目录已经不在了：自动搜索不要它，但按路径查 appid 时清单本身仍然有效
        InstallGame(_steam, 1091500, "Cyberpunk 2077", "Cyberpunk 2077", createDirectory: false);
        File.WriteAllText(Path.Combine(steamApps, "appmanifest_1.acf"), "这不是清单 {{{");
        // 内容合法但文件名不是 appmanifest_*.acf：不是清单
        File.WriteAllText(Path.Combine(steamApps, "不是清单.acf"),
            "\"AppState\"\n{\n\t\"appid\"\t\t\"5\"\n\t\"installdir\"\t\t\"X\"\n}\n");

        var manifests = Scanner().ReadAppManifests(steamApps);

        Assert.Equal(new uint[] { 489830, 1091500 }, manifests.Select(m => m.AppId).OrderBy(id => id));
        Assert.Equal(new uint[] { 489830 }, Scanner().ReadInstalledApps().Select(a => a.Manifest.AppId));
        Assert.Empty(Scanner().ReadAppManifests(Path.Combine(_root, "没有这个目录", "steamapps")));
    }

    [Fact]
    public void LaunchPlatform_ReadsManifestsThroughTheSameScanner()
    {
        var steamApps = Path.Combine(_steam, "steamapps");
        InstallGame(_steam, 4115450, "Phantom Blade Zero", "PBZ");
        // Steam 运行时一直占着清单：只要对方允许共享读就读得到（自己另写一套 File.ReadAllText 的话这里会抛）
        using var held = new FileStream(
            Path.Combine(steamApps, "appmanifest_4115450.acf"), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);

        IGameLaunchPlatform platform = new WindowsGameLaunchPlatform();
        var manifest = Assert.Single(platform.ReadAppManifests(steamApps));

        Assert.Equal(4115450u, manifest.AppId);
        Assert.Equal("PBZ", manifest.InstallDir);
        // 启动链路：游戏路径 → steamapps → 清单 → appid
        var location = SteamInstallLocator.Locate(Path.Combine(steamApps, "common", "PBZ", "steam", "PBZ.exe"));
        Assert.NotNull(location);
        Assert.Equal(4115450u, SteamInstallLocator.FindOwner(location!, platform.ReadAppManifests(location!.SteamAppsDirectory))?.AppId);
        Assert.Empty(platform.ReadAppManifests(Path.Combine(_root, "没有这个目录")));
    }
}
