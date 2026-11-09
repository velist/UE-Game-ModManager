using UEModManager.Services.Gta5;

namespace UEModManager.Core.Tests.Services.Gta5;

/// <summary>GTA5 两个版本的识别、单机启动方式与进线上前的残留判定。</summary>
public class Gta5GameTests
{
    private static string P(params string[] parts) => Path.Combine(parts);

    [Theory]
    [InlineData(Gta5Game.LegacyGameName, Gta5Edition.Legacy)]
    [InlineData(Gta5Game.EnhancedGameName, Gta5Edition.Enhanced)]
    public void 内置游戏名对应版本(string name, Gta5Edition edition)
    {
        Assert.True(Gta5Game.TryGetEdition(name, out var actual));
        Assert.Equal(edition, actual);
    }

    [Fact]
    public void 其他游戏不是GTA5() => Assert.False(Gta5Game.IsGta5("生化危机9"));

    [Fact]
    public void 传承版只选GTA5exe_不选启动器和BattlEye外壳()
    {
        var root = P("C:", "Steam", "steamapps", "common", "Grand Theft Auto V");
        var exes = new[] { P(root, "PlayGTAV.exe"), P(root, "GTA5_BE.exe"), P(root, "GTA5.exe"), P(root, "GTAVLauncher.exe") };
        Assert.Equal(P(root, "GTA5.exe"), Gta5Game.SelectMainExecutable(exes, Gta5Edition.Legacy));
        Assert.True(Gta5Game.IsNonGameExecutable(P(root, "PlayGTAV.exe")));
        Assert.True(Gta5Game.IsNonGameExecutable(P(root, "GTA5_BE.exe")));
    }

    [Fact]
    public void 增强版兼容带空格写法_找不到时不回退到别的exe()
    {
        var root = P("D:", "Games", "Grand Theft Auto V Enhanced");
        Assert.Equal(P(root, "GTA5_Enhanced.exe"),
            Gta5Game.SelectMainExecutable([P(root, "PlayGTAV.exe"), P(root, "GTA5_Enhanced.exe")], Gta5Edition.Enhanced));
        Assert.Equal(P(root, "GTA5 Enhanced.exe"),
            Gta5Game.SelectMainExecutable([P(root, "GTA5 Enhanced.exe")], Gta5Edition.Enhanced));
        // 传承版目录里找增强版：不能选中 GTA5.exe 或体积最大的 PlayGTAV.exe
        Assert.Null(Gta5Game.SelectMainExecutable([P(root, "PlayGTAV.exe"), P(root, "GTA5.exe")], Gta5Edition.Enhanced));
    }

    [Fact]
    public void 目录前缀相同的两个版本按主程序区分()
    {
        var legacy = P("C:", "lib", "Grand Theft Auto V");
        var enhanced = P("C:", "lib", "Grand Theft Auto V Enhanced");
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { P(legacy, "GTA5.exe"), P(enhanced, "GTA5_Enhanced.exe") };

        Assert.True(Gta5Game.IsInstallDirectoryOf(legacy, Gta5Edition.Legacy, files.Contains));
        Assert.False(Gta5Game.IsInstallDirectoryOf(enhanced, Gta5Edition.Legacy, files.Contains));
        Assert.True(Gta5Game.IsInstallDirectoryOf(enhanced, Gta5Edition.Enhanced, files.Contains));
        Assert.False(Gta5Game.IsInstallDirectoryOf(legacy, Gta5Edition.Enhanced, files.Contains));
    }

    [Fact]
    public void 关键词覆盖Steam_Epic目录名()
    {
        Assert.Contains("Grand Theft Auto V", Gta5Game.InstallDirectoryKeywords(Gta5Edition.Legacy));
        Assert.Contains("GTAV", Gta5Game.InstallDirectoryKeywords(Gta5Edition.Legacy));
        Assert.Contains("Grand Theft Auto V Enhanced", Gta5Game.InstallDirectoryKeywords(Gta5Edition.Enhanced));
        Assert.Contains("GTAVEnhanced", Gta5Game.InstallDirectoryKeywords(Gta5Edition.Enhanced));
    }

    [Fact]
    public void 单机启动走PlayGTAV并加nobattleye()
    {
        var root = P("C:", "GTAV");
        var (exe, args) = Gta5Game.ResolveSinglePlayerLaunch(root, P(root, "GTA5.exe"), "", p => p == P(root, "PlayGTAV.exe"));
        Assert.Equal(P(root, "PlayGTAV.exe"), exe);
        Assert.Equal("-nobattleye", args);
    }

    [Fact]
    public void 没有PlayGTAV时直接启动主程序_参数不重复()
    {
        var root = P("C:", "GTAV");
        var (exe, args) = Gta5Game.ResolveSinglePlayerLaunch(root, P(root, "GTA5.exe"), "-windowed -nobattleye", _ => false);
        Assert.Equal(P(root, "GTA5.exe"), exe);
        Assert.Equal("-windowed -nobattleye", args);
        Assert.Equal("-nobattleye -windowed", Gta5Game.WithNoBattlEye("-windowed"));
    }

    // ─── 进线上前的残留 ───

    [Fact]
    public void 游戏根的加载器与asi是残留()
    {
        var residue = Gta5OnlineSafety.FindResidue(
        [
            "GTA5.exe", "PlayGTAV.exe", "x64a.rpf", "bink2w64.dll", "steam_api64.dll",
            "dinput8.dll", "ScriptHookV.dll", "ScriptHookVDotNet3.dll", "NativeTrainer.asi", "version.dll",
            P("scripts", "OpenCamera.asi"), P("plugins", "x.asi"),
            P("scripts", "SimpleTrainer.dll"), P("mods", "update", "update.rpf"), "RAGEPluginHook.exe",
            P("menyooStuff", "fake.asi"),
        ]);

        Assert.Equal(
            ["dinput8.dll", "NativeTrainer.asi", "ScriptHookV.dll", "ScriptHookVDotNet3.dll", "version.dll",
             P("plugins", "x.asi"), P("scripts", "OpenCamera.asi")],
            residue.Select(r => r.RelativePath).ToArray());
    }

    [Fact]
    public void 原版游戏根没有残留()
    {
        Assert.Empty(Gta5OnlineSafety.FindResidue(
        [
            "GTA5.exe", "PlayGTAV.exe", "GTA5_BE.exe", "x64a.rpf", "common.rpf", "bink2w64.dll",
            "d3dcompiler_46.dll", "GFSDK_ShadowLib.win64.dll", "steam_api64.dll", P("update", "update.rpf"),
        ]));
    }
}
