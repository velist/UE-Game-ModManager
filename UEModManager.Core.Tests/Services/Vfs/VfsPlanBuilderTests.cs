using UEModManager.Models;
using UEModManager.Services.Vfs;

namespace UEModManager.Core.Tests.Services.Vfs;

public class VfsPlanBuilderTests
{
    private const string Game = @"C:\Games\Skyrim";
    private const string Repo = @"D:\Repo";

    private static ResolvedEntry Entry(string gameRelative, string packageKey, string? sourceName = null) => new()
    {
        TargetAbsolutePath = Path.Combine(Game, gameRelative),
        TargetRelativePath = gameRelative,
        DeploymentRootPath = Game,
        SourceAbsolutePath = Path.Combine(Repo, packageKey, "files", sourceName ?? Path.GetFileName(gameRelative)),
        Source = ResolvedEntrySource.Package,
        PackageKey = packageKey,
        FileHash = "h",
    };

    private static ResolvedView View(params ResolvedEntry[] entries) => new()
    {
        HostGameName = "上古卷轴5",
        ProfileId = Guid.Parse("11111111-2222-3333-4444-555555555555"),
        ProfileName = "默认",
        GameRootPath = Game,
        ModRootPath = Path.Combine(Game, "Data"),
        Entries = entries.ToList(),
        ViewHash = "full",
    };

    private static VfsPlanRequest Request(ResolvedView view) => new()
    {
        View = view,
        InstanceName = "test_instance",
        Launch = new VfsLaunchSpec(Path.Combine(Game, "skse64_loader.exe")),
    };

    [Fact]
    public void EachEntryBecomesOneFileMapping_FromRepositoryToGameTarget()
    {
        var result = VfsPlanBuilder.Build(Request(View(
            Entry(@"Data\SkyUI_SE.esp", "skyui"),
            Entry(@"Data\textures\爱酱\armor\chest.dds", "armor", "chest_v2.dds"))));

        Assert.Equal(2, result.Plan.Mappings.Count);
        Assert.All(result.Plan.Mappings, m =>
        {
            Assert.Equal(VfsMappingType.File, m.Type);
            Assert.False(m.CreateTarget);
        });
        var armor = result.Plan.Mappings.Single(m => m.Destination.EndsWith("chest.dds"));
        Assert.Equal(@"D:\Repo\armor\files\chest_v2.dds", armor.Source);
        Assert.Equal(@"C:\Games\Skyrim\Data\textures\爱酱\armor\chest.dds", armor.Destination);
        Assert.Equal(2, result.VirtualEntries.Count);
        Assert.Empty(result.RealFileView.Entries);
    }

    [Fact]
    public void MappingsAreSortedByTarget_ForReproduciblePlans()
    {
        var a = VfsPlanBuilder.Build(Request(View(Entry(@"Data\b.esp", "p1"), Entry(@"Data\a.esp", "p2"))));
        var b = VfsPlanBuilder.Build(Request(View(Entry(@"Data\a.esp", "p2"), Entry(@"Data\b.esp", "p1"))));
        Assert.Equal(VfsPlanSerializer.Serialize(a.Plan), VfsPlanSerializer.Serialize(b.Plan));
        Assert.EndsWith(@"a.esp", a.Plan.Mappings[0].Destination);
    }

    [Fact]
    public void RealFilePatterns_SplitEntriesIntoCopyDeployedView()
    {
        var request = new VfsPlanRequest
        {
            View = View(
                Entry("skse64_loader.exe", "skse"),
                Entry("skse64_1_6_1170.dll", "skse"),
                Entry(@"Data\Scripts\skse.pex", "skse"),
                Entry("d3d11.dll", "enb")),
            InstanceName = "x",
            Launch = new VfsLaunchSpec(Path.Combine(Game, "skse64_loader.exe")),
            RealFilePatterns = ["skse64_*.exe", "skse64_*.dll", "d3d11.dll"],
        };

        var result = VfsPlanBuilder.Build(request);

        Assert.Equal(3, result.RealFileView.Entries.Count);
        Assert.Single(result.Plan.Mappings);
        Assert.EndsWith(@"Data\Scripts\skse.pex", result.Plan.Mappings[0].Destination);
        // 真实部署的视图保持原视图的身份信息，哈希只按自己的条目算
        Assert.Equal(request.View.ProfileId, result.RealFileView.ProfileId);
        Assert.Equal(Game, result.RealFileView.GameRootPath);
        Assert.Equal(ResolvedView.ComputeViewHash(result.RealFileView.Entries), result.RealFileView.ViewHash);
        Assert.NotEqual("full", result.RealFileView.ViewHash);
    }

    [Fact]
    public void RealFilePatterns_MatchRelativeToGameRoot_NotModRoot()
    {
        var request = new VfsPlanRequest
        {
            View = View(Entry(@"Data\d3d11.dll", "odd")),
            InstanceName = "x",
            Launch = new VfsLaunchSpec(Path.Combine(Game, "SkyrimSE.exe")),
            RealFilePatterns = ["d3d11.dll"],
        };
        Assert.Empty(VfsPlanBuilder.Build(request).RealFileView.Entries);
    }

    [Fact]
    public void ExtraMappingsThenCaptureRoots_AreAppendedAfterModFiles()
    {
        var request = new VfsPlanRequest
        {
            View = View(Entry(@"Data\a.esp", "p")),
            InstanceName = "x",
            Launch = new VfsLaunchSpec(Path.Combine(Game, "SkyrimSE.exe")),
            ExtraMappings = [new VfsMapping(VfsMappingType.File, @"D:\Profiles\默认\plugins.txt",
                @"C:\Users\me\AppData\Local\Skyrim Special Edition\plugins.txt")],
            CaptureRoots = [new VfsCaptureRoot("Data", @"D:\Overwrites\上古卷轴5\vfs\Data")],
        };

        var mappings = VfsPlanBuilder.Build(request).Plan.Mappings;

        Assert.Equal(3, mappings.Count);
        Assert.EndsWith("plugins.txt", mappings[1].Destination);
        var capture = mappings[2];
        Assert.Equal(VfsMappingType.Directory, capture.Type);
        Assert.True(capture.CreateTarget);
        Assert.Equal(@"C:\Games\Skyrim\Data", capture.Destination);
    }

    [Fact]
    public void CaptureRootAtGameRoot_UsesEmptyRelativePath()
    {
        var request = Request(View(Entry(@"archive\pc\mod\a.archive", "p")));
        var withCapture = new VfsPlanRequest
        {
            View = request.View,
            InstanceName = "x",
            Launch = request.Launch,
            CaptureRoots = [new VfsCaptureRoot("", @"D:\Overwrites\2077\vfs")],
        };
        Assert.Equal(@"C:\Games\Skyrim", VfsPlanBuilder.Build(withCapture).Plan.Mappings[^1].Destination);
    }

    [Theory]
    [InlineData(@"..\outside")]
    [InlineData(@"C:\elsewhere")]
    public void CaptureRootOutsideGame_Throws(string relative)
    {
        var request = new VfsPlanRequest
        {
            View = View(),
            InstanceName = "x",
            Launch = new VfsLaunchSpec(Path.Combine(Game, "a.exe")),
            CaptureRoots = [new VfsCaptureRoot(relative, @"D:\Overwrites\x")],
        };
        Assert.Throws<InvalidOperationException>(() => VfsPlanBuilder.Build(request));
    }

    [Fact]
    public void DuplicateCaptureRoots_Throw()
    {
        var request = new VfsPlanRequest
        {
            View = View(),
            InstanceName = "x",
            Launch = new VfsLaunchSpec(Path.Combine(Game, "a.exe")),
            CaptureRoots = [new VfsCaptureRoot("Data", @"D:\o1"), new VfsCaptureRoot(@"data\", @"D:\o2")],
        };
        Assert.Throws<InvalidOperationException>(() => VfsPlanBuilder.Build(request));
    }

    [Fact]
    public void DuplicateTargets_Throw_SameInvariantAsDeploymentPlanner()
    {
        var view = View(Entry(@"Data\a.esp", "p1"), Entry(@"DATA\A.ESP", "p2"));
        Assert.Throws<InvalidOperationException>(() => VfsPlanBuilder.Build(Request(view)));
    }

    [Fact]
    public void TargetOutsideGameRoot_Throws()
    {
        var entry = Entry(@"Data\a.esp", "p");
        var outside = new ResolvedEntry
        {
            TargetAbsolutePath = @"C:\Games\SkyrimOther\a.esp",
            SourceAbsolutePath = entry.SourceAbsolutePath,
        };
        Assert.Throws<InvalidOperationException>(() => VfsPlanBuilder.Build(Request(View(outside))));
    }

    [Theory]
    [InlineData("")]
    [InlineData("老滚")]
    [InlineData("a b")]
    public void InvalidInstanceName_Throws(string name)
    {
        var request = new VfsPlanRequest
        {
            View = View(),
            InstanceName = name,
            Launch = new VfsLaunchSpec(Path.Combine(Game, "a.exe")),
        };
        Assert.Throws<ArgumentException>(() => VfsPlanBuilder.Build(request));
    }

    [Fact]
    public void MakeInstanceName_IsLauncherSafe_StableAndDistinctPerProfile()
    {
        var p1 = Guid.NewGuid();
        var name = VfsPlanBuilder.MakeInstanceName("上古卷轴5 特别版", p1);
        Assert.Matches("^[A-Za-z0-9_-]{1,48}$", name);
        Assert.Equal(name, VfsPlanBuilder.MakeInstanceName("上古卷轴5 特别版", p1));
        Assert.NotEqual(name, VfsPlanBuilder.MakeInstanceName("上古卷轴5 特别版", Guid.NewGuid()));
        Assert.NotEqual(name, VfsPlanBuilder.MakeInstanceName("赛博朋克2077", p1));
    }
}
