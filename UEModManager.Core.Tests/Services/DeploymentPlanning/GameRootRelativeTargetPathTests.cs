using UEModManager.Models;
using UEModManager.Services.Conflict;
using UEModManager.Services.DeploymentPlanning;

namespace UEModManager.Core.Tests.Services.DeploymentPlanning;

/// <summary>
/// 按游戏根布局导入的 MOD 包（Kind=Mod 且 PreservesInstallLayout）：路径相对游戏根、不套包目录；
/// 其余 MOD 包的路径规则保持原样。
/// </summary>
public class GameRootRelativeTargetPathTests
{
    private const string Game = @"C:\Games\Skyrim";
    private const string ModPath = @"C:\Games\Skyrim\Data";

    private static PackageArtifact Artifact(string relTarget) => new()
    {
        RelativeSourcePath = "x",
        RelativeTargetPath = relTarget,
        FileName = Path.GetFileName(relTarget),
        ArtifactType = ArtifactType.ModFile,
    };

    private static Package Mod(bool rootRelative) => new()
    {
        PackageKey = "SkyUI",
        Kind = PackageKind.Mod,
        PreservesInstallLayout = rootRelative,
    };

    [Fact]
    public void RootRelativeMod_DeploysUnderGameRoot_WithoutPackageDirectory()
    {
        var target = DeploymentTargetPathBuilder.ComputeTargetPath(
            Artifact("Data/SkyUI_SE.esp"), Mod(rootRelative: true), null, ModPath, Game);
        Assert.Equal(@"C:\Games\Skyrim\Data\SkyUI_SE.esp", Path.GetFullPath(target));
    }

    [Fact]
    public void RegularMod_StillUsesModPathAndPackageDirectory()
    {
        var target = DeploymentTargetPathBuilder.ComputeTargetPath(
            Artifact("a.pak"), Mod(rootRelative: false), null, ModPath, Game);
        Assert.Equal(@"C:\Games\Skyrim\Data\SkyUI\a.pak", Path.GetFullPath(target));
    }

    [Fact]
    public void RelativeTargetPath_IsRelativeToGameRoot()
    {
        var package = Mod(rootRelative: true);
        var artifact = Artifact("Data/textures/a.dds");
        var absolute = DeploymentTargetPathBuilder.ComputeTargetPath(artifact, package, null, ModPath, Game);
        var relative = DeploymentTargetPathBuilder.ComputeRelativeTargetPath(artifact, package, null, ModPath, Game, absolute);
        Assert.Equal(@"Data\textures\a.dds", relative);
    }

    [Fact]
    public void LoadConflictKey_MatchesDeploymentTarget()
    {
        // 两个包写同一路径必须被识别为同一个键，冲突裁决才会生效
        var package = Mod(rootRelative: true);
        var artifact = Artifact("Data/SkyUI_SE.esp");
        var key = ConflictDetector.ComputeLoadConflictKey(artifact, package, new ProfilePackageEntry(), ModPath, Game);
        var target = DeploymentTargetPathBuilder.ComputeTargetPath(artifact, package, null, ModPath, Game);
        Assert.Equal(Path.GetFullPath(target), Path.GetFullPath(key));
    }
}
