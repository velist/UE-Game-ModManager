using UEModManager.Services.Import;

namespace UEModManager.Core.Tests.Services.Import;

/// <summary>
/// GTA5 MOD 布局：只往游戏根新增文件，原版 .rpf 不碰。
/// 压缩包形状取自常见发布物：ScriptHookV（bin/ + readme）、ScriptHookVDotNet（平铺在根）、
/// Menyoo（asi + menyooStuff/）、SHVDN 脚本（裸 dll 或自带 scripts/）、LSPDFR（Grand Theft Auto V/ 下的 plugins/ lspdfr/）、
/// OpenIV mods 文件夹导出物。
/// </summary>
public class Gta5ModLayoutTests
{
    private static string P(params string[] parts) => Path.Combine(parts);

    private static Dictionary<string, string> Map(Gta5InstallPlan plan)
    {
        Assert.False(plan.IsRejected, plan.RejectionReason);
        return plan.Files.ToDictionary(f => f.SourceRelativePath, f => f.InstallPath);
    }

    [Fact]
    public void ScriptHookV发布包_bin里的文件进游戏根_说明不部署()
    {
        var map = Map(Gta5ModLayout.Plan(
        [
            P("ScriptHookV_3407.0_1.0.3407.0", "bin", "ScriptHookV.dll"),
            P("ScriptHookV_3407.0_1.0.3407.0", "bin", "dinput8.dll"),
            P("ScriptHookV_3407.0_1.0.3407.0", "bin", "NativeTrainer.asi"),
            P("ScriptHookV_3407.0_1.0.3407.0", "readme.txt"),
        ]));

        Assert.Equal(3, map.Count);
        Assert.Equal("ScriptHookV.dll", map[P("ScriptHookV_3407.0_1.0.3407.0", "bin", "ScriptHookV.dll")]);
        Assert.Equal("dinput8.dll", map[P("ScriptHookV_3407.0_1.0.3407.0", "bin", "dinput8.dll")]);
        Assert.Equal("NativeTrainer.asi", map[P("ScriptHookV_3407.0_1.0.3407.0", "bin", "NativeTrainer.asi")]);
    }

    [Fact]
    public void ScriptHookVDotNet运行时平铺_全部进游戏根()
    {
        var map = Map(Gta5ModLayout.Plan(
        [
            "ScriptHookVDotNet.asi", "ScriptHookVDotNet.ini", "ScriptHookVDotNet2.dll", "ScriptHookVDotNet3.dll",
            "ScriptHookVDotNet3.xml", "README.txt", "LICENSE",
        ]));

        Assert.Equal(["ScriptHookVDotNet.asi", "ScriptHookVDotNet.ini", "ScriptHookVDotNet2.dll", "ScriptHookVDotNet3.dll", "ScriptHookVDotNet3.xml"],
            map.Values.Order().ToArray());
    }

    [Fact]
    public void Asi带附属文件夹_剥掉包装层后原样进游戏根()
    {
        var map = Map(Gta5ModLayout.Plan(
        [
            P("Menyoo PC [SP] v1.7", "Menyoo.asi"),
            P("Menyoo PC [SP] v1.7", "menyooStuff", "Spooner", "a.xml"),
            P("Menyoo PC [SP] v1.7", "Preview.png"),
        ]));

        Assert.Equal("Menyoo.asi", map[P("Menyoo PC [SP] v1.7", "Menyoo.asi")]);
        Assert.Equal(P("menyooStuff", "Spooner", "a.xml"), map[P("Menyoo PC [SP] v1.7", "menyooStuff", "Spooner", "a.xml")]);
        Assert.False(map.ContainsKey(P("Menyoo PC [SP] v1.7", "Preview.png")));
    }

    [Fact]
    public void 裸SHVDN脚本_进scripts目录()
    {
        var map = Map(Gta5ModLayout.Plan(
        [
            P("Simple Trainer", "SimpleTrainer.dll"),
            P("Simple Trainer", "SimpleTrainer.ini"),
            P("Simple Trainer", "SimpleTrainer", "data.xml"),
            P("Simple Trainer", "readme.txt"),
        ]));

        Assert.Equal(P("scripts", "SimpleTrainer.dll"), map[P("Simple Trainer", "SimpleTrainer.dll")]);
        Assert.Equal(P("scripts", "SimpleTrainer.ini"), map[P("Simple Trainer", "SimpleTrainer.ini")]);
        Assert.Equal(P("scripts", "SimpleTrainer", "data.xml"), map[P("Simple Trainer", "SimpleTrainer", "data.xml")]);
        Assert.Equal(3, map.Count);
    }

    [Fact]
    public void 自带scripts目录的包_从scripts截取()
    {
        var map = Map(Gta5ModLayout.Plan(
        [
            P("MyScript v2", "scripts", "MyScript.cs"),
            P("MyScript v2", "scripts", "MyScript", "config.ini"),
        ]));

        Assert.Equal(P("scripts", "MyScript.cs"), map[P("MyScript v2", "scripts", "MyScript.cs")]);
        Assert.Equal(P("scripts", "MyScript", "config.ini"), map[P("MyScript v2", "scripts", "MyScript", "config.ini")]);
    }

    [Fact]
    public void LSPDFR_plugins与lspdfr原样_RAGE运行时进游戏根()
    {
        var map = Map(Gta5ModLayout.Plan(
        [
            P("LSPDFR 0.4.9", "Grand Theft Auto V", "plugins", "LSPD First Response.dll"),
            P("LSPDFR 0.4.9", "Grand Theft Auto V", "lspdfr", "data", "stations.xml"),
            P("LSPDFR 0.4.9", "Grand Theft Auto V", "RAGENativeUI.dll"),
            P("LSPDFR 0.4.9", "Grand Theft Auto V", "RAGEPluginHook.exe"),
            P("LSPDFR 0.4.9", "Installation.txt"),
        ]));

        Assert.Equal(P("plugins", "LSPD First Response.dll"), map[P("LSPDFR 0.4.9", "Grand Theft Auto V", "plugins", "LSPD First Response.dll")]);
        Assert.Equal(P("lspdfr", "data", "stations.xml"), map[P("LSPDFR 0.4.9", "Grand Theft Auto V", "lspdfr", "data", "stations.xml")]);
        Assert.Equal("RAGENativeUI.dll", map[P("LSPDFR 0.4.9", "Grand Theft Auto V", "RAGENativeUI.dll")]);
        Assert.Equal("RAGEPluginHook.exe", map[P("LSPDFR 0.4.9", "Grand Theft Auto V", "RAGEPluginHook.exe")]);
        Assert.Equal(4, map.Count);
    }

    [Fact]
    public void 外层目录叫LSPDFR_不当成lspdfr锚点_plugins下的LSPDFR子目录保留()
    {
        var map = Map(Gta5ModLayout.Plan(
        [
            P("LSPDFR", "Grand Theft Auto V", "plugins", "LSPDFR", "Callouts.dll"),
            P("LSPDFR", "Grand Theft Auto V", "lspdfr", "audio", "a.wav"),
            P("LSPDFR", "Grand Theft Auto V", "RAGEPluginHook.exe"),
        ]));

        Assert.Equal(P("plugins", "LSPDFR", "Callouts.dll"), map[P("LSPDFR", "Grand Theft Auto V", "plugins", "LSPDFR", "Callouts.dll")]);
        Assert.Equal(P("lspdfr", "audio", "a.wav"), map[P("LSPDFR", "Grand Theft Auto V", "lspdfr", "audio", "a.wav")]);
        Assert.Equal("RAGEPluginHook.exe", map[P("LSPDFR", "Grand Theft Auto V", "RAGEPluginHook.exe")]);
    }

    [Fact]
    public void Callout插件包_只有plugins下的LSPDFR子目录()
    {
        var map = Map(Gta5ModLayout.Plan(
        [
            P("LSPDFR", "plugins", "LSPDFR", "MyCallouts.dll"),
            P("LSPDFR", "plugins", "LSPDFR", "MyCallouts.ini"),
        ]));

        Assert.Equal(P("plugins", "LSPDFR", "MyCallouts.dll"), map[P("LSPDFR", "plugins", "LSPDFR", "MyCallouts.dll")]);
        Assert.Equal(P("plugins", "LSPDFR", "MyCallouts.ini"), map[P("LSPDFR", "plugins", "LSPDFR", "MyCallouts.ini")]);
    }

    [Fact]
    public void Mods文件夹原样落到游戏根mods下()
    {
        var map = Map(Gta5ModLayout.Plan(
        [
            P("Realistic Cars", "mods", "x64v.rpf"),
            P("Realistic Cars", "mods", "update", "x64", "dlcpacks", "patchday27ng", "dlc.rpf"),
            P("Realistic Cars", "mods", "update", "update.rpf"),
        ]));

        Assert.Equal(P("mods", "x64v.rpf"), map[P("Realistic Cars", "mods", "x64v.rpf")]);
        Assert.Equal(P("mods", "update", "update.rpf"), map[P("Realistic Cars", "mods", "update", "update.rpf")]);
        Assert.Equal(P("mods", "update", "x64", "dlcpacks", "patchday27ng", "dlc.rpf"),
            map[P("Realistic Cars", "mods", "update", "x64", "dlcpacks", "patchday27ng", "dlc.rpf")]);
    }

    // ─── 拒收 ───

    [Fact]
    public void Oiv混在普通压缩包里_由导入服务先处理_布局规则不接()
    {
        var plan = Gta5ModLayout.Plan(["Car Pack.oiv", "readme.txt"]);
        Assert.Equal(Gta5ModLayout.OivRejection, plan.RejectionReason);
        Assert.Empty(plan.Files);
    }

    [Fact]
    public void 解压开的Oiv_布局规则不接()
    {
        var plan = Gta5ModLayout.Plan(["assembly.xml", P("content", "vehicles.rpf"), "icon.png"]);
        Assert.Equal(Gta5ModLayout.OivRejection, plan.RejectionReason);
    }

    [Fact]
    public void 替换原版rpf被拒收()
    {
        var plan = Gta5ModLayout.Plan([P("Better Sky", "update", "update.rpf"), P("Better Sky", "readme.txt")]);
        Assert.Equal(Gta5ModLayout.RpfReplaceRejection, plan.RejectionReason);
    }

    [Fact]
    public void 追加DLC_放进mods的dlcpacks并登记名字()
    {
        var map = Map(Gta5ModLayout.Plan([P("Lambo", "dlcpacks", "Lambo", "dlc.rpf"), P("Lambo", "readme.txt")]));
        Assert.Equal(P("mods", "update", "x64", "dlcpacks", "lambo", "dlc.rpf"), map[P("Lambo", "dlcpacks", "Lambo", "dlc.rpf")]);
        Assert.Single(map);
        Assert.Equal(["lambo"], Gta5ModLayout.Plan([P("Lambo", "dlcpacks", "Lambo", "dlc.rpf")]).DlcPacks);
    }

    [Fact]
    public void 追加DLC放在压缩包根上_用压缩包名作DLC名()
    {
        var plan = Gta5ModLayout.Plan(["dlc.rpf", "readme.txt"], "Super Car 2");
        Assert.Equal(["super_car_2"], plan.DlcPacks);
        Assert.Equal(P("mods", "update", "x64", "dlcpacks", "super_car_2", "dlc.rpf"), Assert.Single(plan.Files).InstallPath);
    }

    [Fact]
    public void 一个压缩包里多个追加DLC_各自登记()
    {
        var plan = Gta5ModLayout.Plan([P("Pack", "carA", "dlc.rpf"), P("Pack", "carB", "dlc.rpf")]);
        Assert.Equal(["cara", "carb"], plan.DlcPacks);
    }

    [Fact]
    public void Mods里的dlcpacks没带dlclist_登记进合成的update_rpf()
    {
        var plan = Gta5ModLayout.Plan([P("mods", "update", "x64", "dlcpacks", "lambo", "dlc.rpf")]);
        Assert.Equal(["lambo"], plan.DlcPacks);
        Assert.Equal(P("mods", "update", "x64", "dlcpacks", "lambo", "dlc.rpf"), Assert.Single(plan.Files).InstallPath);
    }

    [Fact]
    public void 完整mods文件夹自带update_rpf_原样不登记()
    {
        var plan = Gta5ModLayout.Plan([P("mods", "update", "update.rpf"), P("mods", "update", "x64", "dlcpacks", "lambo", "dlc.rpf")]);
        Assert.Empty(plan.DlcPacks);
        Assert.Equal(2, plan.Files.Count);
    }

    [Fact]
    public void 只能替换进rpf的松散资源被拒收()
    {
        var plan = Gta5ModLayout.Plan([P("HD Police", "police.ytd"), P("HD Police", "police.yft"), P("HD Police", "readme.txt")]);
        Assert.Equal(Gta5ModLayout.LooseAssetRejection, plan.RejectionReason);
    }

    [Fact]
    public void Asi自带的资源文件不算松散资源()
    {
        var map = Map(Gta5ModLayout.Plan([P("Speedo", "Speedo.asi"), P("Speedo", "Speedo", "needle.ytd")]));
        Assert.Equal(P("Speedo", "needle.ytd"), map[P("Speedo", "Speedo", "needle.ytd")]);
    }

    [Fact]
    public void 只有说明的包被拒收()
    {
        Assert.Equal(Gta5ModLayout.EmptyRejection, Gta5ModLayout.Plan([P("x", "readme.txt"), P("x", "preview.jpg")]).RejectionReason);
    }

    [Theory]
    [InlineData("update.rpf", Gta5ModLayout.RpfReplaceRejection)]
    [InlineData("adder.yft", Gta5ModLayout.LooseAssetRejection)]
    public void 单文件拒收(string file, string reason)
        => Assert.Equal(reason, Gta5ModLayout.ClassifySingleFileRejection(file));

    [Theory]
    [InlineData("pack.oiv")]
    [InlineData("dlc.rpf")]
    public void Oiv与dlc_rpf单文件放行_由导入服务处理(string file)
        => Assert.Null(Gta5ModLayout.ClassifySingleFileRejection(file));

    [Theory]
    [InlineData("NativeTrainer.asi", "NativeTrainer.asi")]
    [InlineData("ScriptHookV.dll", "ScriptHookV.dll")]
    [InlineData("MyScript.cs", "scripts/MyScript.cs")]
    [InlineData("MyScript.vb", "scripts/MyScript.vb")]
    public void 单文件安装位置(string file, string expected)
    {
        Assert.Null(Gta5ModLayout.ClassifySingleFileRejection(file));
        Assert.Equal(expected.Replace('/', Path.DirectorySeparatorChar), Gta5ModLayout.ResolveSingleFileInstallPath(file));
    }

    [Fact]
    public void RagePluginHook本体exe被保留_其他exe照旧丢弃()
    {
        Assert.True(Gta5ModLayout.ShouldImport(P("x", "RAGEPluginHook.exe")));
        Assert.False(Gta5ModLayout.ShouldImport(P("x", "Trainer.exe")));
        Assert.False(Gta5ModLayout.ShouldImport(P("__MACOSX", "RAGEPluginHook.exe")));
    }
}
