using UEModManager.Services.Gta5.Rpf;

namespace UEModManager.Core.Tests.Services.Gta5;

/// <summary>OIV 2.2 解析：支持的命令转成补丁，做不到的整包拒收并说明原因。</summary>
public class OivPackageParserTests
{
    private static OivInstallPlan Parse(string content, params string[] sources)
        => OivPackageParser.Parse(
            $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <package version="2.2" id="BDA5F91A-EC81-45ED-A101-480E9F5928D4" target="Five">
              <metadata><name>Test Pack</name><version><major>1</major><minor>3</minor></version></metadata>
              <content>{content}</content>
            </package>
            """,
            s => sources.Contains(s, StringComparer.OrdinalIgnoreCase));

    [Fact]
    public void 完整示例_转成重定向后的文件与档案补丁()
    {
        var plan = Parse("""
            <add source="ScriptMod.asi">ScriptMod.asi</add>
            <add source="sfx/car.rpf">x64\audio\sfx\car.rpf</add>
            <archive path="update\update.rpf" createIfNotExist="False" type="RPF7">
              <add source="water.xml">common\data\levels\gta5\water.xml</add>
              <delete>common\data\old.xml</delete>
              <text path="common\data\info.dat" createIfNotExist="True">
                <add>This line is added</add>
                <insert where="After" line="Line 5" condition="Equal">After five</insert>
                <replace line="Line 4" condition="StartWith">NEW</replace>
                <delete condition="Mask">#*</delete>
              </text>
              <xml path="common\data\dlclist.xml">
                <add append="Last" xpath="/SMandatoryPacksData/Paths"><Item>dlcpacks:\mycar\</Item></add>
                <remove xpath="/SMandatoryPacksData/Paths/Item[15]" />
              </xml>
              <archive path="x64\levels\gta5\vehicles.rpf" createIfNotExist="True" type="RPF7">
                <add source="adder.yft">adder.yft</add>
              </archive>
              <defragmentation archive="x64\levels\gta5\vehicles.rpf"/>
            </archive>
            <defragmentation archive="update\update.rpf"/>
            """, "ScriptMod.asi", "sfx/car.rpf", "water.xml", "adder.yft");

        Assert.True(plan.IsValid, string.Join("\n", plan.Errors));
        Assert.Equal("Test Pack", plan.Name);
        Assert.Equal("1.3", plan.Version);
        Assert.Equal(
            [new OivLooseFile("ScriptMod.asi", "ScriptMod.asi"), new OivLooseFile("sfx/car.rpf", @"mods\x64\audio\sfx\car.rpf")],
            plan.Files);

        var patch = Assert.Single(plan.Patches);
        Assert.Equal(@"update\update.rpf", patch.Archive);
        Assert.Equal(@"mods\update\update.rpf", patch.ModsTarget);
        Assert.Equal(["add", "delete", "text", "xml", "archive"], patch.Operations.Select(o => o.Kind));

        var text = patch.Operations[2];
        Assert.True(text.CreateIfNotExist);
        Assert.Equal(["add", "insert", "replace", "delete"], text.Text!.Select(t => t.Kind));
        Assert.Equal("#*", text.Text![3].Line);

        var xml = patch.Operations[3].Xml!;
        Assert.Equal(@"<Item>dlcpacks:\mycar\</Item>", xml[0].Content);
        Assert.Null(xml[1].Content);

        var nested = patch.Operations[4];
        Assert.Equal(@"x64\levels\gta5\vehicles.rpf", nested.Path);
        Assert.Equal("adder.yft", Assert.Single(nested.Operations!).Payload);
    }

    [Fact]
    public void 同一档案的多个块合并成一个补丁()
    {
        var plan = Parse("""
            <archive path="update\update.rpf" createIfNotExist="False" type="RPF7"><add source="a.xml">a.xml</add></archive>
            <archive path="UPDATE/update.rpf" createIfNotExist="False" type="RPF7"><add source="b.xml">b.xml</add></archive>
            """, "a.xml", "b.xml");
        Assert.True(plan.IsValid);
        Assert.Equal(2, Assert.Single(plan.Patches).Operations.Count);
    }

    [Theory]
    [InlineData("""<pso path="x64\data\carcols.ymt"><add xpath="/x"><y/></add></pso>""", "PSO")]
    [InlineData("""<delete>x64a.rpf</delete>""", "不会删除")]
    [InlineData("""<text path="commandline.txt" createIfNotExist="True"><add>-x</add></text>""", "不在档案里")]
    [InlineData("""<archive path="x.img" createIfNotExist="False" type="IMG3"><add source="a.xml">a.xml</add></archive>""", "RPF7")]
    [InlineData("""<add source="missing.asi">missing.asi</add>""", "缺少文件")]
    [InlineData("""<frobnicate/>""", "不认识")]
    [InlineData("""<archive path="update\update.rpf" createIfNotExist="False" type="RPF7"><pso path="a.ymt"/></archive>""", "PSO")]
    public void 做不到的命令_整包拒收并说明原因(string content, string reasonFragment)
    {
        var plan = Parse(content, "a.xml");
        Assert.False(plan.IsValid);
        Assert.Contains(plan.Errors, e => e.Contains(reasonFragment));
    }

    [Fact]
    public void 只要有一条做不到就整包拒收_不装一半()
    {
        var plan = Parse("""
            <add source="ok.asi">ok.asi</add>
            <pso path="x64\data\carcols.ymt"/>
            """, "ok.asi");
        Assert.False(plan.IsValid);
    }

    [Theory]
    [InlineData("""<package version="1.1" target="Five"><content><add source="a.asi">a.asi</add></content></package>""", "2.x")]
    [InlineData("""<package version="2.2" target="IV"><content><add source="a.asi">a.asi</add></content></package>""", "GTA5")]
    [InlineData("""not xml""", "XML")]
    [InlineData("""<package version="2.2" target="Five"><metadata/></package>""", "content")]
    public void 包头不对_拒收(string xml, string fragment)
    {
        var plan = OivPackageParser.Parse(xml, _ => true);
        Assert.False(plan.IsValid);
        Assert.Contains(plan.Errors, e => e.Contains(fragment));
    }

    [Fact]
    public void Source路径不能跳出content()
    {
        var plan = Parse("""<add source="../../evil.asi">evil.asi</add>""", "../../evil.asi");
        Assert.False(plan.IsValid);
    }

    [Theory]
    [InlineData("NativeTrainer.asi", "NativeTrainer.asi")]
    [InlineData(@"x64\audio\sfx\a.rpf", @"mods\x64\audio\sfx\a.rpf")]
    [InlineData(@"update\x64\dlcpacks\mycar\dlc.rpf", @"mods\update\x64\dlcpacks\mycar\dlc.rpf")]
    [InlineData(@"scripts\foo.dll", @"scripts\foo.dll")]
    [InlineData("ScriptMod.ini", "ScriptMod.ini")]
    [InlineData(@"common\data\handling.meta", @"mods\common\data\handling.meta")]
    public void 档案外文件的落点(string target, string expected)
        => Assert.Equal(expected, OivPackageParser.RedirectLoose(target));
}
