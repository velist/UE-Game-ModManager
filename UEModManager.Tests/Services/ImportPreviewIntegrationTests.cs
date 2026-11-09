using System.IO.Compression;
using Microsoft.Extensions.Logging.Abstractions;
using UEModManager.Services;
using UEModManager.Services.Conflict;

namespace UEModManager.Tests.Services;

/// <summary>
/// 导入预览 = 导入流水线的试运行：预览不写仓库；预览出来的包、目标路径、拒收原因
/// 与随后真正导入的结果一致；确认导入复用预览时解压出的目录，用完即删。
/// </summary>
public sealed class ImportPreviewIntegrationTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "UEModManager.Tests", "ImportPreview", Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task Re9FluffyArchive_PreviewMatchesImport_AndWritesNothing()
    {
        var (imports, repository, store) = await OpenAsync("生化危机9");
        var zip = CreateArchive("Leon Outfit", new()
        {
            ["Leon Outfit/modinfo.ini"] = "name=Leon Outfit",
            ["Leon Outfit/readme.txt"] = "说明",
            ["Leon Outfit/Black/modinfo.ini"] = "name=Leon Black",
            ["Leon Outfit/Black/natives/stm/leon.tex.241106027"] = "TEX:black",
            ["Leon Outfit/White/modinfo.ini"] = "name=Leon White",
            ["Leon Outfit/White/natives/stm/leon.tex.241106027"] = "TEX:white",
            ["Leon Outfit/Flashlight/re_chunk_000.pak.patch_002.pak"] = "PAK",
        });

        using var preview = await imports.PreviewAsync([zip]);

        // 预览什么都没写进仓库
        Assert.Empty(repository.GetAllPackages());
        Assert.Empty(Directory.Exists(Path.Combine(store.RepositoryRoot))
            ? Directory.GetDirectories(store.RepositoryRoot).Where(d => !Path.GetFileName(d).StartsWith('.'))
            : []);

        var item = Assert.Single(preview.Items);
        var previewed = item.Results.Select(Describe).ToList();
        Assert.Equal(3, item.Results.Count(r => r.Success));
        Assert.Contains(item.Skipped, s => s.RelativePath.EndsWith("readme.txt") || s.Reason.Contains("说明"));
        var extracted = Assert.Single(preview.ExtractedDirectories.Values);
        Assert.True(Directory.Exists(extracted));

        // 确认导入：结果与预览一致，并复用预览解压的目录（用完删除）
        var imported = await imports.ImportAsync([zip], null, preview);
        Assert.Equal(previewed, imported.Select(Describe).ToList());
        Assert.Equal(3, repository.GetAllPackages().Count);
        Assert.False(Directory.Exists(extracted));
    }

    [Fact]
    public async Task CancelledPreview_DisposeRemovesExtraction()
    {
        var (imports, repository, _) = await OpenAsync("生化危机9");
        var zip = CreateArchive("Ammo", new() { ["Ammo/x0001-ammo.pak"] = "PAK" });

        var preview = await imports.PreviewAsync([zip]);
        var extracted = Assert.Single(preview.ExtractedDirectories.Values);
        preview.Dispose();

        Assert.False(Directory.Exists(extracted));
        Assert.Empty(repository.GetAllPackages());
    }

    [Fact]
    public async Task Gta5_RejectionShowsUpInPreview()
    {
        var (imports, repository, _) = await OpenAsync("GTA5 传承版");
        var zip = CreateArchive("Replace Vehicle", new()
        {
            ["Replace Vehicle/x64e.rpf"] = "RPF",
        });

        using var preview = await imports.PreviewAsync([zip]);
        var result = Assert.Single(Assert.Single(preview.Items).Results);
        Assert.False(result.Success);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
        Assert.Empty(repository.GetAllPackages());
    }

    private static string Describe(PackageImportResult r)
        => r.Success
            ? r.Package!.DisplayName + "|" + r.Package.Kind + "|" +
              string.Join(";", r.Package.Artifacts.Select(a => a.RelativeTargetPath + "#" + a.FileHash))
            : "FAIL|" + r.ErrorMessage;

    private async Task<(PackageImportService, PackageRepository, ObjectStore)> OpenAsync(string gameName)
    {
        var data = Path.Combine(_root, "Data");
        var gameRoot = Path.Combine(_root, "game");
        Directory.CreateDirectory(gameRoot);
        var store = new ObjectStore(NullLogger<ObjectStore>.Instance, Path.Combine(_root, "Repository"));
        var repository = new PackageRepository(NullLogger<PackageRepository>.Instance, store, data);
        var game = new GameConfigService(NullLogger<GameConfigService>.Instance, Path.Combine(_root, "config.json"));
        game.Config.GameName = gameName;
        game.Config.GamePath = gameRoot;
        game.Config.ModPath = Path.Combine(gameRoot, "pak_mods");
        await repository.SetCurrentGameAsync(gameName);

        var imports = new PackageImportService(NullLogger<PackageImportService>.Instance,
            repository, store, game,
            new RepositoryReclaimService(NullLogger<RepositoryReclaimService>.Instance, store, data),
            new AssetIndexService(NullLogger<AssetIndexService>.Instance, store, data));
        return (imports, repository, store);
    }

    private string CreateArchive(string name, Dictionary<string, string> entries)
    {
        var staging = Path.Combine(_root, "staging", Guid.NewGuid().ToString("N"));
        foreach (var (rel, content) in entries)
        {
            var full = Path.Combine(staging, rel.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, content);
        }

        var zip = Path.Combine(_root, name + ".zip");
        ZipFile.CreateFromDirectory(staging, zip);
        return zip;
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); }
        catch { /* 临时目录清理失败不影响测试结论 */ }
    }
}
