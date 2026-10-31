using UEModManager.Services.Paths;

namespace UEModManager.Core.Tests.Services.Paths;

public class GameRootLocatorTests
{
    private const string Root = @"D:\Steam\steamapps\common\Cyberpunk 2077";
    private const string Exe = Root + @"\bin\x64\Cyberpunk2077.exe";
    private static bool Disk(string path) => string.Equals(path, Exe, StringComparison.OrdinalIgnoreCase);

    [Theory]
    [InlineData(Root)]
    [InlineData(Root + @"\")]
    [InlineData(Root + @"\bin")]
    [InlineData(Root + @"\bin\x64")]
    [InlineData(Root + @"\bin\x64\plugins")]
    public void FindsGameRoot_FromRootOrSubfolders(string selected)
        => Assert.Equal(Root, GameRootLocator.Locate(selected, "bin/x64/Cyberpunk2077.exe", Disk));

    [Fact]
    public void WrongFolder_ReturnsNull()
        => Assert.Null(GameRootLocator.Locate(@"D:\Steam\steamapps\common\Other", "bin/x64/Cyberpunk2077.exe", Disk));

    [Fact]
    public void ExecutableAtRoot_AcceptsRootAndDataFolder()
    {
        static bool Skyrim(string p) => p == @"D:\Games\Skyrim Special Edition\SkyrimSE.exe";
        Assert.Equal(@"D:\Games\Skyrim Special Edition",
            GameRootLocator.Locate(@"D:\Games\Skyrim Special Edition", "SkyrimSE.exe", Skyrim));
        Assert.Equal(@"D:\Games\Skyrim Special Edition",
            GameRootLocator.Locate(@"D:\Games\Skyrim Special Edition\Data", "SkyrimSE.exe", Skyrim));
        Assert.Null(GameRootLocator.Locate(@"D:\Games\Other", "SkyrimSE.exe", Skyrim));
    }
}
