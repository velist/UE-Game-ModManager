using System.IO.Compression;
using System.Net.Http;
using Microsoft.Extensions.Logging.Abstractions;
using UEModManager.Services;

namespace UEModManager.Tests.Services;

/// <summary>
/// 真实联网：查 REFramework-nightly 最新版 → 下载 → 校验 sha256 → 压缩包里有 dinput8.dll。
/// 默认不跑（CI 与离线环境不该因为 GitHub 连不上而失败），设置环境变量 <c>REFW_NETWORK_TEST=1</c> 时启用。
/// </summary>
public sealed class REFrameworkDownloadNetworkTests
{
    [Fact]
    public async Task LatestRelease_DownloadsAndVerifies()
    {
        if (Environment.GetEnvironmentVariable("REFW_NETWORK_TEST") != "1") return;

        var root = Path.Combine(Path.GetTempPath(), "UEModManager.Tests", "RefwNet", Guid.NewGuid().ToString("N"));
        var game = new GameConfigService(NullLogger<GameConfigService>.Instance, Path.Combine(root, "config.json"));
        var store = new ObjectStore(NullLogger<ObjectStore>.Instance, Path.Combine(root, "Repository"));
        var repository = new PackageRepository(NullLogger<PackageRepository>.Instance, store, Path.Combine(root, "Data"));
        var service = new REFrameworkService(NullLogger<REFrameworkService>.Instance, game, repository, new Factory());

        var release = await service.GetLatestReleaseAsync();
        Assert.NotNull(release);
        Assert.NotNull(release!.Sha256);

        var zip = await service.DownloadAsync(release, null);
        try
        {
            using var archive = ZipFile.OpenRead(zip);
            Assert.Contains(archive.Entries, e => e.FullName.Equals("dinput8.dll", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(zip)!, recursive: true);
        }
    }

    private sealed class Factory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }
}
