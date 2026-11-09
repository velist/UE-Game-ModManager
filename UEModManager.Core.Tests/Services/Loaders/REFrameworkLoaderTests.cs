using UEModManager.Services.Loaders;

namespace UEModManager.Core.Tests.Services.Loaders;

/// <summary>
/// REFramework 检测、查新与配置改写。样本照 2026-11 的 REFramework-nightly 发布：
/// 通用包 REFramework.zip 只含 dinput8.dll + reframework_revision.txt。
/// </summary>
public class REFrameworkLoaderTests
{
    private const string Revision = "f00d6bee503125180621a6666779499f9a30881d";

    private static REFrameworkDetection Detect(params (string Path, string Content)[] files)
    {
        var map = files.ToDictionary(f => f.Path, f => f.Content, StringComparer.OrdinalIgnoreCase);
        return REFrameworkLoader.Detect(
            map.ContainsKey,
            dir => map.Keys.Any(k => k.StartsWith(dir + "/", StringComparison.OrdinalIgnoreCase)),
            path => map.GetValueOrDefault(path));
    }

    [Fact]
    public void 没有dinput8_未安装()
        => Assert.Equal(REFrameworkInstallState.NotInstalled, Detect(("re9.exe", "")).State);

    [Fact]
    public void 刚解压的通用包_凭revision判为已安装并读出版本()
    {
        var result = Detect(("dinput8.dll", "dll"), ("reframework_revision.txt", Revision + "\r\n"));
        Assert.Equal(REFrameworkInstallState.Installed, result.State);
        Assert.Equal(Revision, result.Revision);
    }

    [Fact]
    public void 运行过的老安装_没有revision也认reframework目录()
    {
        var result = Detect(("dinput8.dll", "dll"), ("reframework/autorun/a.lua", ""));
        Assert.Equal(REFrameworkInstallState.Installed, result.State);
        Assert.Null(result.Revision);
    }

    [Fact]
    public void 只有dinput8_判为未知加载器()
        => Assert.Equal(REFrameworkInstallState.UnknownLoader, Detect(("dinput8.dll", "dll")).State);

    private const string ReleasesJson = """
        [
          { "tag_name": "nightly-01439-aaaaaaa", "draft": true, "assets": [] },
          {
            "tag_name": "nightly-01438-f00d6bee503125180621a6666779499f9a30881d",
            "draft": false,
            "assets": [
              { "name": "csharp-api.zip", "url": "https://api.github.com/repos/praydog/REFramework-nightly/releases/assets/1",
                "browser_download_url": "https://github.com/praydog/REFramework-nightly/releases/download/x/csharp-api.zip", "size": 5 },
              { "name": "REFramework.zip", "url": "https://api.github.com/repos/praydog/REFramework-nightly/releases/assets/710871384",
                "browser_download_url": "https://github.com/praydog/REFramework-nightly/releases/download/nightly-01438-f00d6bee503125180621a6666779499f9a30881d/REFramework.zip",
                "size": 13272997,
                "digest": "sha256:9B3F82DBAD5599D3B67082BC89CA5A6B990FCF02416EA32490A630CEA2F2D9D0" }
            ]
          }
        ]
        """;

    [Fact]
    public void 发布列表_跳过草稿_挑出通用包()
    {
        var release = REFrameworkLoader.ParseLatestRelease(ReleasesJson);

        Assert.NotNull(release);
        Assert.Equal(Revision, release!.Revision);
        Assert.Equal("nightly 01438", release.DisplayVersion);
        Assert.Equal(13272997, release.Size);
        Assert.Equal("9b3f82dbad5599d3b67082bc89ca5a6b990fcf02416ea32490a630cea2f2d9d0", release.Sha256);
        Assert.EndsWith("/assets/710871384", release.AssetApiUrl);
    }

    [Fact]
    public void 发布数据把下载引到别处时不采用()
    {
        var json = ReleasesJson
            .Replace("https://api.github.com/repos/praydog/REFramework-nightly/releases/assets/710871384", "https://evil.example/x.zip")
            .Replace("https://github.com/praydog/REFramework-nightly/releases/download/nightly-01438-f00d6bee503125180621a6666779499f9a30881d/REFramework.zip", "http://github.com/praydog/x.zip");
        Assert.Null(REFrameworkLoader.ParseLatestRelease(json));
        Assert.Null(REFrameworkLoader.ParseLatestRelease("not json"));
    }

    [Fact]
    public void 版本不同才提示更新_读不到已装版本时不催()
    {
        var latest = REFrameworkLoader.ParseLatestRelease(ReleasesJson);
        Assert.False(REFrameworkLoader.IsUpdateAvailable(Revision, latest));
        Assert.False(REFrameworkLoader.IsUpdateAvailable(Revision.ToUpperInvariant(), latest));
        Assert.True(REFrameworkLoader.IsUpdateAvailable("b3b05ff5ae6da59482a07c833c987d4d17ecfd26", latest));
        Assert.False(REFrameworkLoader.IsUpdateAvailable(null, latest));
        Assert.False(REFrameworkLoader.IsUpdateAvailable(Revision, null));
    }

    [Fact]
    public void LooseFileLoader_没有配置文件时新建()
        => Assert.Equal("LooseFileLoader_Enabled=true\n", REFrameworkLoader.EnableLooseFileLoader(null));

    [Fact]
    public void LooseFileLoader_false改true_其他行原样保留()
    {
        var updated = REFrameworkLoader.EnableLooseFileLoader("FontSize=16\r\nLooseFileLoader_Enabled=false\r\nMenuKey=45\r\n");
        Assert.Equal("FontSize=16\r\nLooseFileLoader_Enabled=true\r\nMenuKey=45\r\n", updated);
    }

    [Fact]
    public void LooseFileLoader_缺键时追加_已是true时不写盘()
    {
        Assert.Equal("FontSize=16\nLooseFileLoader_Enabled=true\n", REFrameworkLoader.EnableLooseFileLoader("FontSize=16\n"));
        Assert.Null(REFrameworkLoader.EnableLooseFileLoader("LooseFileLoader_Enabled=true\n"));
    }
}
