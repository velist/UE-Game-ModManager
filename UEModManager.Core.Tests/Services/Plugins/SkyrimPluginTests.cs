using System.Text;
using UEModManager.Services.Plugins;

namespace UEModManager.Core.Tests.Services.Plugins;

public class BethesdaPluginHeaderReaderTests
{
    /// <summary>手工构造一个 TES4 文件头：HEDR + 若干 MAST/DATA 子记录。</summary>
    internal static byte[] BuildPlugin(uint flags, params string[] masters)
    {
        var data = new MemoryStream();
        void Sub(string type, byte[] payload)
        {
            data.Write(Encoding.ASCII.GetBytes(type));
            data.Write(BitConverter.GetBytes((ushort)payload.Length));
            data.Write(payload);
        }
        Sub("HEDR", new byte[12]);
        foreach (var m in masters)
        {
            Sub("MAST", [.. Encoding.Latin1.GetBytes(m), 0]);
            Sub("DATA", new byte[8]);
        }

        var file = new MemoryStream();
        file.Write(Encoding.ASCII.GetBytes("TES4"));
        file.Write(BitConverter.GetBytes((uint)data.Length));
        file.Write(BitConverter.GetBytes(flags));
        file.Write(new byte[12]); // FormID + 版本控制 + 版本 + 未知
        file.Write(data.ToArray());
        file.Write(Encoding.ASCII.GetBytes("GRUP")); // 后面还有内容，读取器不应越界去读
        return file.ToArray();
    }

    [Fact]
    public void ReadsFlagsAndMastersInOrder()
    {
        var header = BethesdaPluginHeaderReader.Read(
            new MemoryStream(BuildPlugin(0x201, "Skyrim.esm", "Update.esm", "SkyUI_SE.esp")));

        Assert.NotNull(header);
        Assert.True(header!.IsMasterFlagged);
        Assert.True(header.IsLightFlagged);
        Assert.Equal(["Skyrim.esm", "Update.esm", "SkyUI_SE.esp"], header.Masters);
    }

    [Fact]
    public void PluginWithoutMasters()
    {
        var header = BethesdaPluginHeaderReader.Read(new MemoryStream(BuildPlugin(0)));
        Assert.False(header!.IsMasterFlagged);
        Assert.Empty(header.Masters);
    }

    [Fact]
    public void NotAPlugin_OrTruncated_ReturnsNull()
    {
        Assert.Null(BethesdaPluginHeaderReader.Read(new MemoryStream(Encoding.ASCII.GetBytes("PK\x03\x04 not a plugin at all"))));
        var full = BuildPlugin(0, "Skyrim.esm");
        Assert.Null(BethesdaPluginHeaderReader.Read(new MemoryStream(full[..30])));
        Assert.Null(BethesdaPluginHeaderReader.Read(new MemoryStream([])));
    }
}

public class SkyrimLoadOrderTests
{
    private static PluginCandidate P(string name, bool esmFlag = false, params string[] masters)
        => new(name, new BethesdaPluginHeader(esmFlag, false, masters));

    private static readonly string[] Base = ["Skyrim.esm", "Update.esm", "Dawnguard.esm", "HearthFires.esm", "Dragonborn.esm"];

    [Fact]
    public void KeepsPriorityOrder_WhenNothingConstrainsIt()
    {
        var r = SkyrimLoadOrder.Resolve([P("C.esp"), P("A.esp"), P("B.esp")], Base);
        Assert.Equal(["C.esp", "A.esp", "B.esp"], r.Order);
        Assert.Empty(r.Problems);
    }

    [Fact]
    public void MastersMoveBeforeDependents_OthersKeepRelativeOrder()
    {
        var r = SkyrimLoadOrder.Resolve(
        [
            P("Patch.esp", false, "Skyrim.esm", "Armor.esp", "SkyUI_SE.esp"),
            P("Other.esp"),
            P("Armor.esp"),
            P("SkyUI_SE.esp"),
        ], Base);

        Assert.Equal(["Other.esp", "Armor.esp", "SkyUI_SE.esp", "Patch.esp"], r.Order);
    }

    [Fact]
    public void EsmFlaggedAndEslFilesGoFirst()
    {
        var r = SkyrimLoadOrder.Resolve(
            [P("A.esp"), P("Flagged.esp", esmFlag: true), P("Light.esl"), P("Lib.esm")], Base);
        Assert.Equal(["Flagged.esp", "Light.esl", "Lib.esm", "A.esp"], r.Order);
    }

    [Fact]
    public void ImplicitMastersAreNeverListed()
    {
        var r = SkyrimLoadOrder.Resolve([P("Update.esm", true), P("A.esp", false, "Update.esm")], Base);
        Assert.Equal(["A.esp"], r.Order);
        Assert.Empty(r.Problems);
    }

    [Fact]
    public void MissingMaster_IsBlockingProblem_NamingBothPlugins()
    {
        var r = SkyrimLoadOrder.Resolve([P("Patch.esp", false, "SkyUI_SE.esp")], Base);
        var problem = Assert.Single(r.Problems);
        Assert.Equal(PluginProblemKind.MissingMaster, problem.Kind);
        Assert.Equal("Patch.esp", problem.Plugin);
        Assert.Equal("SkyUI_SE.esp", problem.Detail);
        Assert.True(r.HasBlockingProblems);
    }

    [Fact]
    public void MasterPresentInGameFolder_IsNotMissing()
    {
        var r = SkyrimLoadOrder.Resolve([P("A.esp", false, "ccBGSSSE001-Fish.esm")], [.. Base, "ccBGSSSE001-Fish.esm"]);
        Assert.Empty(r.Problems);
    }

    [Fact]
    public void UnreadableHeader_IsReportedButNotBlocking_AndStillListed()
    {
        var r = SkyrimLoadOrder.Resolve([new PluginCandidate("Broken.esp", null)], Base);
        Assert.Equal(["Broken.esp"], r.Order);
        Assert.Equal(PluginProblemKind.UnreadableHeader, Assert.Single(r.Problems).Kind);
        Assert.False(r.HasBlockingProblems);
    }

    [Fact]
    public void Cycle_FallsBackToStableOrder_WithoutDroppingPlugins()
    {
        var r = SkyrimLoadOrder.Resolve([P("A.esp", false, "B.esp"), P("B.esp", false, "A.esp"), P("C.esp")], Base);
        Assert.Equal(["A.esp", "B.esp", "C.esp"], r.Order);
        Assert.Contains(r.Problems, p => p.Kind == PluginProblemKind.MasterCycle);
    }

    [Fact]
    public void DuplicateNames_KeepFirst()
    {
        var r = SkyrimLoadOrder.Resolve([P("A.esp"), P("a.ESP")], Base);
        Assert.Equal(["A.esp"], r.Order);
    }

    [Fact]
    public void TooManyFullPlugins_IsBlocking()
    {
        var many = Enumerable.Range(0, 255).Select(i => P($"P{i}.esp")).ToList();
        var r = SkyrimLoadOrder.Resolve(many, Base);
        Assert.Contains(r.Problems, p => p.Kind == PluginProblemKind.TooManyFullPlugins);
        Assert.True(r.HasBlockingProblems);
    }

    [Fact]
    public void PluginsTxt_StarsEveryLine_WithCrLf()
    {
        var text = SkyrimLoadOrder.BuildPluginsTxt(["A.esp", "B.esl"]);
        Assert.EndsWith("*A.esp\r\n*B.esl\r\n", text);
        Assert.StartsWith("#", text);
    }
}
