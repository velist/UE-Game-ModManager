using System.Text;
using UEModManager.Services.Gta5.Rpf;

namespace UEModManager.Core.Tests.Services.Gta5;

/// <summary>文本 / XML 编辑、dlclist 合并、补丁包往返与补丁应用。</summary>
public class Gta5PatchingTests
{
    private static byte[] Utf8(string s) => Encoding.UTF8.GetBytes(s);
    private static string Str(byte[] b) => Encoding.UTF8.GetString(b);

    private const string VanillaDlcList =
        "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\r\n<SMandatoryPacksData>\r\n\t<Paths>\r\n" +
        "\t\t<Item>platform:/dlcPacks/mpBeach/</Item>\r\n\t\t<Item>dlcpacks:/mpbusiness/</Item>\r\n\t\t<Item>dlcpacks:/patchday27ng/</Item>\r\n" +
        "\t</Paths>\r\n</SMandatoryPacksData>\r\n";

    // ─── 文本 ───

    [Fact]
    public void 文本命令_追加插入替换删除_保留换行符()
    {
        var original = Utf8("Line 1\r\nLine 2\r\nLine 3\r\nLine 4\r\n# comment\r\n");
        var warnings = new List<string>();
        var result = Str(Gta5TextEditor.Apply(original,
        [
            new() { Kind = "add", Value = "Added" },
            new() { Kind = "delete", Line = "Line 3", Condition = "Equal" },
            new() { Kind = "replace", Line = "line 4", Condition = "StartWith", Value = "NEW 4" },
            new() { Kind = "insert", Where = "Before", Line = "Line 1", Condition = "Equal", Value = "First" },
            new() { Kind = "insert", Where = "After", Line = "Line 2", Condition = "Equal", Value = "After 2" },
            new() { Kind = "delete", Line = "#*", Condition = "Mask" },
        ], warnings));

        Assert.Equal("First\r\nLine 1\r\nLine 2\r\nAfter 2\r\nNEW 4\r\nAdded\r\n", result);
        Assert.Empty(warnings);
    }

    [Fact]
    public void 文本命令匹配不到_记警告不中断()
    {
        var warnings = new List<string>();
        var result = Str(Gta5TextEditor.Apply(Utf8("a\nb\n"),
            [new() { Kind = "insert", Where = "After", Line = "zzz", Condition = "Equal", Value = "x" }], warnings));
        Assert.Equal("a\nb\n", result);
        Assert.Single(warnings);
    }

    // ─── XML ───

    [Fact]
    public void XML命令_四种追加位置_替换与删除()
    {
        var warnings = new List<string>();
        var result = Str(Gta5XmlEditor.Apply(Utf8(VanillaDlcList),
        [
            new() { Kind = "add", Append = "Last", XPath = "/SMandatoryPacksData/Paths", Content = "<Item>dlcpacks:/last/</Item>" },
            new() { Kind = "add", Append = "First", XPath = "/SMandatoryPacksData/Paths", Content = "<Item>dlcpacks:/first/</Item>" },
            new() { Kind = "add", Append = "Before", XPath = "/SMandatoryPacksData/Paths/Item[.='dlcpacks:/mpbusiness/']", Content = "<Item>dlcpacks:/before/</Item>" },
            new() { Kind = "add", Append = "After", XPath = "/SMandatoryPacksData/Paths/Item[.='dlcpacks:/mpbusiness/']", Content = "<Item>dlcpacks:/after/</Item>" },
            new() { Kind = "replace", XPath = "/SMandatoryPacksData/Paths/Item[.='dlcpacks:/patchday27ng/']", Content = "<Item>dlcpacks:/replaced/</Item>" },
            new() { Kind = "remove", XPath = "/SMandatoryPacksData/Paths/Item[1]" },
        ], warnings));

        Assert.Empty(warnings);
        Assert.Equal(["mpbeach", "before", "mpbusiness", "after", "replaced", "last"], ItemsOf(result));
    }

    private static string[] ItemsOf(string xml)
        => System.Xml.Linq.XDocument.Parse(xml).Descendants("Item").Select(e => e.Value.Trim('/').Split('/').Last().ToLowerInvariant()).ToArray();

    [Fact]
    public void XPath大小写不一致时_自动按不区分大小写重试()
    {
        var warnings = new List<string>();
        var result = Str(Gta5XmlEditor.Apply(Utf8(VanillaDlcList),
            [new() { Kind = "remove", XPath = "/SMandatoryPacksData/Paths/Item[.='DLCPACKS:/MPBUSINESS/']" }], warnings));
        Assert.Empty(warnings);
        Assert.DoesNotContain("mpbusiness", result);
    }

    [Fact]
    public void XPath找不到节点_记警告()
    {
        var warnings = new List<string>();
        Gta5XmlEditor.Apply(Utf8(VanillaDlcList), [new() { Kind = "remove", XPath = "/Nope" }], warnings);
        Assert.Single(warnings);
    }

    // ─── dlclist ───

    [Fact]
    public void Dlclist追加_规范写法_不重复()
    {
        var once = Gta5DlcList.AddPack(Utf8(VanillaDlcList), "Lambo");
        Assert.Contains("<Item>dlcpacks:/lambo/</Item>", Str(once));
        var twice = Gta5DlcList.AddPack(once, "LAMBO");
        Assert.Same(once, twice);
        // platform:/dlcPacks/ 是原版平台包，不是 dlcpacks: 条目
        Assert.Equal(["mpbusiness", "patchday27ng", "lambo"], Gta5DlcList.ListPacks(once));
    }

    [Fact]
    public void Dlclist条目比较忽略大小写与斜杠方向()
    {
        Assert.Equal("addoncar", Gta5DlcList.PackNameOf(@"dlcpacks:\AddonCar\"));
        Assert.Null(Gta5DlcList.PackNameOf("platform:/dlcPacks/mpBeach/"));
        Assert.Equal("my_car_v2", Gta5DlcList.NormalizePackName("My Car v2"));
    }

    [Fact]
    public void Dlclist移除只删自己那项_其他MOD与原版不受影响()
    {
        var merged = Gta5DlcList.AddPack(Gta5DlcList.AddPack(Utf8(VanillaDlcList), "lambo"), "ferrari");
        var removed = Gta5DlcList.RemovePack(merged, "lambo");
        var packs = Gta5DlcList.ListPacks(removed);
        Assert.DoesNotContain("lambo", packs);
        Assert.Contains("ferrari", packs);
        Assert.Contains("mpbusiness", packs);
        Assert.Contains("platform:/dlcPacks/mpBeach/", Str(removed));
    }

    // ─── 补丁包与补丁应用 ───

    [Fact]
    public void 补丁包往返_相同内容得到相同字节()
    {
        var patch = new Gta5ArchivePatch { Archive = @"update\update.rpf" };
        patch.Operations.Add(Gta5PatchOperation.Add(@"common\data\x.meta", "x.meta"));
        patch.Operations.Add(Gta5PatchOperation.AddDlcPack("lambo"));
        var payloads = new Dictionary<string, byte[]> { ["x.meta"] = Utf8("<x/>") };

        var bytes = Gta5PatchBundle.Write(patch, payloads);
        Assert.Equal(bytes, Gta5PatchBundle.Write(patch, payloads));
        var (read, payload) = Gta5PatchBundle.Read(bytes);
        Assert.Equal(@"mods\update\update.rpf", read.ModsTarget);
        Assert.Equal(["add", "dlcpack"], read.Operations.Select(o => o.Kind));
        Assert.Equal(Utf8("<x/>"), payload("x.meta"));
        Assert.Throws<InvalidDataException>(() => payload("missing"));
    }

    [Fact]
    public void 多个补丁依次应用到同一档案_dlclist合并()
    {
        var archive = VanillaUpdate();
        var warnings = new List<string>();
        Gta5ArchivePatcher.Apply(archive, [Gta5PatchOperation.AddDlcPack("lambo")], _ => [], "Lambo", warnings);
        Gta5ArchivePatcher.Apply(archive, [Gta5PatchOperation.AddDlcPack("ferrari"), Gta5PatchOperation.AddDlcPack("lambo")], _ => [], "Ferrari", warnings);

        var packs = Gta5DlcList.ListPacks(Rpf7Archive.Read(archive.Write(), "update.rpf", null).ReadFile(Gta5ArchivePaths.DlcListPath));
        Assert.Equal(1, packs.Count(p => p == "lambo"));
        Assert.Contains("ferrari", packs);
        Assert.Empty(warnings);
    }

    [Fact]
    public void 补丁应用_新增删除文本XML与嵌套档案()
    {
        var archive = VanillaUpdate();
        archive.WriteFile(@"common\data\info.dat", Utf8("Line 1\nLine 2\n"));
        archive.WriteFile(@"common\data\remove_me.txt", Utf8("x"));
        var payloads = new Dictionary<string, byte[]> { ["water.xml"] = Utf8("<water/>"), ["inner.txt"] = Utf8("inner") };
        var warnings = new List<string>();

        Gta5ArchivePatcher.Apply(archive,
        [
            Gta5PatchOperation.Add(@"data\levels\gta5\water.xml", "water.xml"),
            Gta5PatchOperation.Delete(@"common\data\remove_me.txt"),
            new() { Kind = "text", Path = @"common\data\info.dat", Text = [new() { Kind = "add", Value = "Line 3" }] },
            new()
            {
                Kind = "xml", Path = Gta5ArchivePaths.DlcListPath,
                Xml = [new() { Kind = "add", XPath = "/SMandatoryPacksData/Paths", Content = "<Item>dlcpacks:/oivpack/</Item>" }],
            },
            new()
            {
                Kind = "archive", Path = @"x64\levels\test.rpf", CreateIfNotExist = true,
                Operations = [Gta5PatchOperation.Add("inner.txt", "inner.txt")],
            },
        ], id => payloads[id], "OIV", warnings);

        var read = Rpf7Archive.Read(archive.Write(), "update.rpf", null);
        Assert.Equal("<water/>", Str(read.ReadFile(@"data\levels\gta5\water.xml")));
        Assert.Null(read.Find(@"common\data\remove_me.txt"));
        Assert.Equal("Line 1\nLine 2\nLine 3\n", Str(read.ReadFile(@"common\data\info.dat")));
        Assert.Contains("oivpack", Gta5DlcList.ListPacks(read.ReadFile(Gta5ArchivePaths.DlcListPath)));
        Assert.Equal("inner", Str(read.OpenNested(@"x64\levels\test.rpf", false)!.ReadFile("inner.txt")));
    }

    [Fact]
    public void 编辑不存在的文件_报出是哪个MOD()
    {
        var archive = VanillaUpdate();
        var ex = Assert.Throws<Gta5PatchException>(() => Gta5ArchivePatcher.Apply(archive,
            [new() { Kind = "xml", Path = @"common\data\nope.xml", Xml = [] }], _ => [], "坏 MOD", new List<string>()));
        Assert.Contains("坏 MOD", ex.Message);

        Assert.Throws<Gta5PatchException>(() => Gta5ArchivePatcher.Apply(archive,
            [new() { Kind = "archive", Path = "missing.rpf", Operations = [] }], _ => [], "坏 MOD", new List<string>()));
    }

    internal static Rpf7Archive VanillaUpdate()
    {
        var archive = Rpf7Archive.CreateEmpty("update.rpf");
        archive.WriteFile(Gta5ArchivePaths.DlcListPath, Utf8(VanillaDlcList));
        return Rpf7Archive.Read(archive.Write(), "update.rpf", null);
    }
}
