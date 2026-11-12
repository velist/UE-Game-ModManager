using UEModManager.Services.Vfs;

namespace UEModManager.Core.Tests.Services.Vfs;

public class PathGlobTests
{
    [Theory]
    [InlineData("bin/x64/*.dll", @"bin\x64\version.dll", true)]
    [InlineData("bin/x64/*.dll", @"BIN\X64\VERSION.DLL", true)]
    [InlineData("bin/x64/*.dll", @"bin\x64\plugins\a.dll", false)]
    [InlineData("red4ext/**", @"red4ext\plugins\x\x.dll", true)]
    [InlineData("red4ext/**", @"red4ext", true)]
    [InlineData("red4ext/**", @"r6\scripts\a.reds", false)]
    [InlineData("**/skse64_*.dll", @"skse64_1_6_1170.dll", true)]
    [InlineData("**/skse64_*.dll", @"Data\SKSE\skse64_1_6_1170.dll", true)]
    [InlineData("**/skse64_*.dll", @"Data\SKSE\Plugins\a.dll", false)]
    [InlineData("skse64_loader.exe", @"skse64_loader.exe", true)]
    [InlineData("skse64_loader.exe", @"Data\skse64_loader.exe", false)]
    [InlineData("d3d?.dll", @"d3d9.dll", true)]
    [InlineData("d3d?.dll", @"d3d11.dll", false)]
    [InlineData("a/**/b/*.txt", @"a\b\x.txt", true)]
    [InlineData("a/**/b/*.txt", @"a\1\2\b\x.txt", true)]
    [InlineData("a/**/b/*.txt", @"a\1\2\c\x.txt", false)]
    [InlineData("*", @"a.txt", true)]
    [InlineData("*", @"dir\a.txt", false)]
    [InlineData("**", @"dir\a.txt", true)]
    [InlineData("爱酱/*.esp", @"爱酱\汉化.esp", true)]
    public void IsMatch(string pattern, string path, bool expected)
        => Assert.Equal(expected, PathGlob.IsMatch(pattern, path));
}
