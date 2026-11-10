using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json.Linq;
using UEModManager.Models;
using UEModManager.Services;
using UEModManager.Services.Vfs;

namespace UEModManager.Tests.Services;

/// <summary>
/// 只在设置了 <c>AIVFS_LAUNCHER_DIR</c> 时运行，否则显示为跳过。
/// 该目录是 AiVfsLauncher 的构建输出（含 AiVfsLauncher.exe、usvfs 与测试用的 aivfs_probe.exe）。
/// </summary>
public sealed class RequiresVfsLauncherFactAttribute : FactAttribute
{
    public RequiresVfsLauncherFactAttribute()
    {
        var dir = Environment.GetEnvironmentVariable(VfsLauncherContractTests.EnvironmentVariable);
        if (string.IsNullOrWhiteSpace(dir) || !File.Exists(Path.Combine(dir, "AiVfsLauncher.exe")))
            Skip = $"未设置 {VfsLauncherContractTests.EnvironmentVariable}（AiVfsLauncher 构建输出目录）";
    }
}

/// <summary>
/// 契约测试：本仓库生成的清单 → 真实的 AiVfsLauncher → 假游戏 aivfs_probe 看到的文件。
/// 锁住两个仓库之间的格式与语义，任何一边改了都会在这里暴露。
/// </summary>
public sealed class VfsLauncherContractTests : IDisposable
{
    public const string EnvironmentVariable = "AIVFS_LAUNCHER_DIR";

    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "UEModManager.Tests", "VfsContract 测试", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    [RequiresVfsLauncherFact]
    public async Task PlanFromResolvedView_IsAcceptedByLauncher_AndGameSeesModsWithoutTouchingGameDirectory()
    {
        var launcherDir = Environment.GetEnvironmentVariable(EnvironmentVariable)!;
        var game = Path.Combine(_root, "上古卷轴5");
        var data = Path.Combine(game, "Data");
        var repo = Path.Combine(_root, "仓库");
        var capture = Path.Combine(_root, "新增文件", "Data");
        var resultFile = Path.Combine(_root, "probe-result.json");
        Directory.CreateDirectory(data);
        Directory.CreateDirectory(capture);
        await File.WriteAllTextAsync(Path.Combine(data, "Skyrim.esm"), "base");

        ResolvedEntry Mod(string gameRelative, string packageKey, string content)
        {
            var source = Path.Combine(repo, packageKey, "files", Path.GetFileName(gameRelative));
            Directory.CreateDirectory(Path.GetDirectoryName(source)!);
            File.WriteAllText(source, content);
            return new ResolvedEntry
            {
                TargetAbsolutePath = Path.Combine(game, gameRelative),
                TargetRelativePath = gameRelative,
                SourceAbsolutePath = source,
                PackageKey = packageKey,
                FileHash = "x",
            };
        }

        var view = new ResolvedView
        {
            HostGameName = "上古卷轴5",
            ProfileId = Guid.NewGuid(),
            GameRootPath = game,
            ModRootPath = data,
            Entries =
            [
                Mod(@"Data\爱酱汉化.esp", "hanhua", "plugin"),
                Mod(@"Data\textures\爱酱\armor\chest.dds", "armor", "texture"),
            ],
        };

        var deepDir = Path.Combine(data, "textures", "爱酱", "armor");
        string Q(string p) => $"\"{p}\"";
        var built = VfsPlanBuilder.Build(new VfsPlanRequest
        {
            View = view,
            InstanceName = VfsPlanBuilder.MakeInstanceName(view.HostGameName, view.ProfileId),
            Launch = new VfsLaunchSpec(Path.Combine(launcherDir, "aivfs_probe.exe"),
                $"--out {Q(resultFile)} --list {Q(data)} --list {Q(deepDir)} " +
                $"--read {Q(Path.Combine(data, "爱酱汉化.esp"))} --read {Q(Path.Combine(deepDir, "chest.dds"))} " +
                $"--write {Q(Path.Combine(data, "SKSE.log"))}"),
            CaptureRoots = [new VfsCaptureRoot("Data", capture)],
        });

        var service = new VfsLaunchService(NullLogger<VfsLaunchService>.Instance,
            Path.Combine(launcherDir, "AiVfsLauncher.exe"), new ProcessVfsLauncherRunner(),
            TimeSpan.FromSeconds(30), TimeSpan.FromMilliseconds(100));
        var handle = await service.StartAsync(built.Plan, Path.Combine(_root, "work"));
        var result = await handle.Completion.WaitAsync(TimeSpan.FromSeconds(60));

        Assert.True(handle.Verdict.GameStarted, handle.Verdict.PlayerMessage);
        Assert.Equal(VfsLaunchStatus.Ok, result.Report!.Status);
        Assert.Equal(0u, result.Report.RootExitCode);

        var probe = JObject.Parse(await File.ReadAllTextAsync(resultFile));
        var listed = probe["lists"]![data]!.Values<string>().ToList();
        Assert.Contains("Skyrim.esm", listed);
        Assert.Contains("爱酱汉化.esp", listed);
        Assert.Contains("textures", listed);
        Assert.Equal("plugin", (string?)probe["reads"]![Path.Combine(data, "爱酱汉化.esp")]);
        Assert.Equal("texture", (string?)probe["reads"]![Path.Combine(deepDir, "chest.dds")]);

        // 游戏写的日志落进新增文件区，游戏目录保持原样
        Assert.True(File.Exists(Path.Combine(capture, "SKSE.log")));
        Assert.Equal(["Skyrim.esm"], Directory.EnumerateFileSystemEntries(data).Select(Path.GetFileName));
    }
}
