using UEModManager.Models;
using UEModManager.Services.Vfs;

namespace UEModManager.Core.Tests.Services.Vfs;

public class VfsLaunchVerdictTests
{
    private static VfsLaunchReport Error(VfsLaunchErrorCode code, bool antivirus = false, uint win32 = 0) => new()
    {
        Status = VfsLaunchStatus.Error,
        ErrorCode = code,
        SuspectedAntivirus = antivirus,
        Win32Error = win32,
    };

    [Fact]
    public void Running_WhileLauncherAlive_MeansStarted()
    {
        var v = VfsLaunchVerdicts.Evaluate(new VfsLaunchReport { Status = VfsLaunchStatus.Running }, null);
        Assert.True(v.GameStarted);
        Assert.Equal("", v.PlayerMessage);
    }

    [Fact]
    public void Running_ButLauncherGone_WarnsThatModsMayBeLost()
    {
        var v = VfsLaunchVerdicts.Evaluate(new VfsLaunchReport { Status = VfsLaunchStatus.Running }, 1);
        Assert.True(v.GameStarted);
        Assert.Contains("重启游戏", v.PlayerMessage);
    }

    [Fact]
    public void Ok_IsStartedWithoutMessage()
    {
        var v = VfsLaunchVerdicts.Evaluate(new VfsLaunchReport { Status = VfsLaunchStatus.Ok }, 0);
        Assert.True(v.GameStarted);
        Assert.False(v.CanFallbackToCopy);
        Assert.Equal("", v.PlayerMessage);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(-1073741515)] // 0xC0000135：DLL 缺失导致进程起不来
    public void NoReport_CanFallBack(int? exitCode)
    {
        var v = VfsLaunchVerdicts.Evaluate(null, exitCode);
        Assert.False(v.GameStarted);
        Assert.True(v.CanFallbackToCopy);
    }

    [Theory]
    [InlineData(VfsLaunchErrorCode.UsvfsUnavailable)]
    [InlineData(VfsLaunchErrorCode.InjectionFailed)]
    public void AntivirusLikeFailures_FlagAntivirusAndAllowFallback(VfsLaunchErrorCode code)
    {
        var v = VfsLaunchVerdicts.Evaluate(Error(code), 6);
        Assert.False(v.GameStarted);
        Assert.True(v.CanFallbackToCopy);
        Assert.True(v.SuspectedAntivirus);
    }

    [Fact]
    public void ProcessCreateFailed_DependsOnAntivirusSuspicion()
    {
        var av = VfsLaunchVerdicts.Evaluate(Error(VfsLaunchErrorCode.ProcessCreateFailed, antivirus: true, win32: 5), 9);
        Assert.True(av.SuspectedAntivirus);
        Assert.True(av.CanFallbackToCopy);

        var other = VfsLaunchVerdicts.Evaluate(Error(VfsLaunchErrorCode.ProcessCreateFailed, win32: 193), 9);
        Assert.False(other.CanFallbackToCopy);
        Assert.Contains("193", other.PlayerMessage);
    }

    [Fact]
    public void MissingRepositoryFiles_DoNotFallBack()
    {
        // 复制部署同样找不到这些文件，换方式没用，应引导玩家修仓库
        var v = VfsLaunchVerdicts.Evaluate(Error(VfsLaunchErrorCode.PathCheckFailed), 5);
        Assert.False(v.CanFallbackToCopy);
        Assert.Contains("仓库", v.PlayerMessage);
    }

    [Theory]
    [InlineData(VfsLaunchErrorCode.MappingFailed)]
    [InlineData(VfsLaunchErrorCode.VfsCreateFailed)]
    [InlineData(VfsLaunchErrorCode.InvalidPlan)]
    [InlineData(VfsLaunchErrorCode.Unknown)]
    public void LauncherSideFailures_AllowFallback(VfsLaunchErrorCode code)
    {
        var v = VfsLaunchVerdicts.Evaluate(Error(code), (int)code);
        Assert.False(v.GameStarted);
        Assert.True(v.CanFallbackToCopy);
        Assert.NotEqual("", v.PlayerMessage);
    }
}
