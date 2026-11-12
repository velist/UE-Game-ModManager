using UEModManager.Services.Import;

namespace UEModManager.Core.Tests.Services.Import;

/// <summary>
/// RE 引擎 MOD 布局。旧实现把 pak 部署成 <c>natives/&lt;包名&gt;/xxx.pak</c>、松散文件只留裸文件名，
/// 三类 RE MOD（pak / natives 松散文件 / REFramework 脚本）装上去全都不生效。
/// </summary>
public class ReEngineModLayoutTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "re-layout");

    private static string P(params string[] parts) => Path.Combine(parts);

    private static string Abs(params string[] parts) => Path.Combine([Root, .. parts]);

    // ─── pak 文件名 ───

    [Theory]
    [InlineData("re_chunk_000.pak.patch_002.pak")]
    [InlineData("re_chunk_000.pak.sub_000.pak.patch_014.pak")]
    [InlineData("RE_CHUNK_000.PAK.PATCH_003.PAK")]
    public void 补丁式pak名被识别(string name) => Assert.True(ReEngineModLayout.IsPatchStylePakName(name));

    [Theory]
    [InlineData("re_chunk_000.pak")]
    [InlineData("re_chunk_000.pak.sub_000.pak")]
    [InlineData("x0001-Leon Outfit.pak")]
    [InlineData("")]
    public void 普通pak名不算补丁式(string name) => Assert.False(ReEngineModLayout.IsPatchStylePakName(name));

    [Fact]
    public void 补丁式pak改成包名_交给REFramework自动排号()
    {
        Assert.Equal("Better Flashlight.pak",
            ReEngineModLayout.ResolvePakFileName("re_chunk_000.pak.sub_000.pak.patch_002.pak", "Better Flashlight"));
        Assert.Equal("Better Flashlight_2.pak",
            ReEngineModLayout.ResolvePakFileName("re_chunk_000.pak.patch_003.pak", "Better Flashlight", 2));
    }

    [Fact]
    public void 包名里的非法字符不进文件名() =>
        Assert.Equal("A_B_C.pak", ReEngineModLayout.ResolvePakFileName("re_chunk_000.pak.patch_002.pak", "A:B?C."));

    [Fact]
    public void 大写扩展名改小写_REFramework比较扩展名区分大小写()
    {
        Assert.Equal("Cool.pak", ReEngineModLayout.ResolvePakFileName("Cool.PAK", "whatever"));
        Assert.Equal("x0001-Leon.pak", ReEngineModLayout.ResolvePakFileName(P("dir", "x0001-Leon.pak"), "whatever"));
    }

    // ─── 安装路径 ───

    [Theory]
    [InlineData(@"natives\stm\character\leon.tex.241106027", @"natives\stm\character\leon.tex.241106027")]
    [InlineData(@"Option A\natives\stm\a.mesh.2109108", @"natives\stm\a.mesh.2109108")]
    [InlineData(@"stm\character\leon.tex.241106027", @"natives\stm\character\leon.tex.241106027")]
    [InlineData(@"reframework\autorun\fov.lua", @"reframework\autorun\fov.lua")]
    [InlineData(@"MyScript\reframework\plugins\x.dll", @"reframework\plugins\x.dll")]
    [InlineData(@"autorun\fov.lua", @"reframework\autorun\fov.lua")]
    [InlineData(@"fov.lua", @"reframework\autorun\fov.lua")]
    [InlineData(@"dinput8.dll", @"dinput8.dll")]
    public void 安装路径按RE约定归位(string input, string expected)
    {
        var sep = Path.DirectorySeparatorChar.ToString();
        Assert.Equal(expected.Replace("\\", sep), ReEngineModLayout.ResolveInstallPath(input.Replace("\\", sep)));
    }

    [Theory]
    [InlineData("modinfo.ini", true)]
    [InlineData("screenshot.jpg", true)]
    [InlineData(@"natives\stm\ui\icon.png", false)]  // 游戏资源树里的图片是真资源
    [InlineData("dinput8.dll", false)]
    public void 元数据不部署(string path, bool expected)
        => Assert.Equal(expected, ReEngineModLayout.IsMetadata(path.Replace('\\', Path.DirectorySeparatorChar)));

    [Theory]
    [InlineData("leon.tex.241106027", true)]
    [InlineData("body.mesh.2109108", true)]
    [InlineData("foo.241106027", false)]
    [InlineData("mod.pak", false)]
    [InlineData("fov.lua", false)]
    public void 带版本号的松散资源被识别(string name, bool expected)
        => Assert.Equal(expected, ReEngineModLayout.IsVersionedLooseAsset(name));

    // ─── modinfo ───

    [Fact]
    public void modinfo读出name()
    {
        var ini = (char)0xFEFF + "name=Leon Black Outfit\r\ndescription=desc\r\nscreenshot=preview.jpg\r\n";
        Assert.Equal("Leon Black Outfit", ReEngineModLayout.ParseModInfoName(ini));
        Assert.Null(ReEngineModLayout.ParseModInfoName("description=x\nname=\n"));
        Assert.Null(ReEngineModLayout.ParseModInfoName(null));
    }

    // ─── MOD 根切分 ───

    [Fact]
    public void Fluffy多选项包_每个选项各成一个包()
    {
        var files = new[]
        {
            Abs("Leon Outfit", "modinfo.ini"),
            Abs("Leon Outfit", "screenshot.jpg"),
            Abs("Leon Outfit", "Black", "modinfo.ini"),
            Abs("Leon Outfit", "Black", "natives", "stm", "leon.tex.241106027"),
            Abs("Leon Outfit", "White", "modinfo.ini"),
            Abs("Leon Outfit", "White", "natives", "stm", "leon.tex.241106027"),
        };
        var names = new Dictionary<string, string>
        {
            [Abs("Leon Outfit", "modinfo.ini")] = "name=Leon Outfit",
            [Abs("Leon Outfit", "Black", "modinfo.ini")] = "name=Leon Black",
            [Abs("Leon Outfit", "White", "modinfo.ini")] = "name=Leon White",
        };

        var roots = ReEngineModLayout.PartitionModRoots(files, Root, "archive", p => names.GetValueOrDefault(p));

        // 顶层根只剩 modinfo 与预览图，装不出东西，不登记成空包
        Assert.Equal(["Leon Black", "Leon White"], roots.Select(r => r.Name));
        Assert.Equal(Abs("Leon Outfit", "Black"), roots[0].RootDirectory);
        Assert.Equal([Abs("Leon Outfit", "Black", "natives", "stm", "leon.tex.241106027")], roots[0].Files);
    }

    [Fact]
    public void 顶层直接是natives_整包一个MOD_用压缩包名()
    {
        var files = new[]
        {
            Abs("natives", "stm", "a.tex.241106027"),
            Abs("natives", "stm", "b.mesh.2109108"),
            Abs("reframework", "autorun", "fix.lua"),
        };

        var roots = ReEngineModLayout.PartitionModRoots(files, Root, "Cool Mod", _ => null);

        var root = Assert.Single(roots);
        Assert.Equal("Cool Mod", root.Name);
        Assert.Equal(3, root.Files.Count);
    }

    [Fact]
    public void pak所在目录是MOD根_根外说明文件不归任何包()
    {
        var files = new[]
        {
            Abs("readme.txt"),
            Abs("Flashlight", "re_chunk_000.pak.patch_002.pak"),
            Abs("Flashlight", "modinfo.ini"),
            Abs("Ammo", "x0001-ammo.pak"),
        };

        var roots = ReEngineModLayout.PartitionModRoots(files, Root, "archive",
            p => p.EndsWith("modinfo.ini") ? "name=Better Flashlight" : null);

        Assert.Equal(["Better Flashlight", "Ammo"], roots.Select(r => r.Name));
        Assert.DoesNotContain(roots, r => r.Files.Any(f => f.EndsWith("readme.txt")));
        Assert.DoesNotContain(roots, r => r.Files.Any(ReEngineModLayout.IsModInfoFile));
    }

    [Fact]
    public void 没有任何MOD根时返回空_调用方走通用切分()
    {
        var files = new[] { Abs("Scripts", "fov.lua"), Abs("Scripts", "readme.txt") };
        Assert.Empty(ReEngineModLayout.PartitionModRoots(files, Root, "archive", _ => null));
    }
}
