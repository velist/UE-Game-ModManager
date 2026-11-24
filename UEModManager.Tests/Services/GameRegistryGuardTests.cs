using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Extensions.Logging.Abstractions;
using UEModManager.Models;
using UEModManager.Services;
using UEModManager.Services.Games;
using Xunit;

namespace UEModManager.Tests.Services;

/// <summary>
/// 内置游戏只有一份定义：Core 的 <see cref="GameRegistry"/>。
///
/// 事故原型：同一份名单在 <c>GameConfigService</c> 里写了四遍（游戏列表、内置名单、引擎映射、图标表），
/// 另有一份英文名表在 <c>GameDisplayNames</c>。加一款游戏要改五处，漏一处的后果各不相同且都是静默的 ——
/// 漏了引擎映射就按 UE 规则处理 MOD，漏了内置名单就能被玩家当自定义游戏删掉。
/// </summary>
public class GameRegistryGuardTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "UEModManager.sln")))
            dir = dir.Parent;

        Assert.True(dir != null, "找不到仓库根目录（UEModManager.sln）");
        return dir!.FullName;
    }

    /// <summary>名单的唯一出处。</summary>
    private const string RegistryFile = "UEModManager.Core/Services/Games/GameRegistry.cs";

    /// <summary>一个文件里出现这么多个内置游戏名的字面量，就算"又一张表"。单款或成对的规则（GTA5 两版）不算。</summary>
    private const int TableThreshold = 3;

    /// <summary>
    /// 还没收敛的旧表：文件 → 里面出现的内置游戏名个数。**只许减少**：多了少了都会红，
    /// 少了就把这里的数字改小（降到 <see cref="TableThreshold"/> 以下就删掉这一行）。
    /// </summary>
    private static readonly IReadOnlyDictionary<string, int> KnownDebt = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
    {
        // 自动搜索的目录名表、exe 匹配、各游戏的 MOD 路径字典（审查报告 P1-6）
        ["UEModManager/Views/GamePathDialog.xaml.cs"] = 10,
        // MatchByKnownGame 的 exe 命名规则（按名字片段模糊匹配，自建游戏也吃这套规则）
        ["UEModManager/Services/GameConfigService.cs"] = 3,
    };

    [Fact]
    public void 内置游戏名单不许出现第二份()
    {
        var root = RepoRoot();
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var project in new[] { "UEModManager", "UEModManager.Core" })
        {
            var files = Directory
                .EnumerateFiles(Path.Combine(root, project), "*.*", SearchOption.AllDirectories)
                .Where(f => f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
                            || f.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase));
            foreach (var file in files)
            {
                var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
                if (relative.Contains("/bin/") || relative.Contains("/obj/")) continue;
                if (string.Equals(relative, RegistryFile, StringComparison.OrdinalIgnoreCase)) continue;

                var text = File.ReadAllText(file);
                var hits = GameRegistry.Names.Count(name => text.Contains("\"" + name + "\"", StringComparison.Ordinal));
                if (hits >= TableThreshold || KnownDebt.ContainsKey(relative)) counts[relative] = hits;
            }
        }

        var problems = new List<string>();
        foreach (var (file, hits) in counts.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            if (!KnownDebt.TryGetValue(file, out var allowed))
                problems.Add($"{file}：出现了 {hits} 个内置游戏名 —— 这是又一张游戏表，请改成读 GameRegistry");
            else if (hits > allowed)
                problems.Add($"{file}：内置游戏名从 {allowed} 个涨到 {hits} 个 —— 新游戏的规则请写进 GameRegistry 的条目");
            else if (hits < allowed)
                problems.Add($"{file}：内置游戏名已从 {allowed} 个降到 {hits} 个 —— 请把 KnownDebt 里的数字同步改小");
        }
        foreach (var file in KnownDebt.Keys.Where(file => !counts.ContainsKey(file)))
            problems.Add($"{file}：KnownDebt 里登记的文件不存在了，请删掉这一行");

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void 游戏列表与内置判定都出自名单()
    {
        var service = new GameConfigService(
            NullLogger<GameConfigService>.Instance,
            Path.Combine(Path.GetTempPath(), "UEModManager.Tests", Guid.NewGuid().ToString("N"), "config.json"));

        Assert.Equal(GameRegistry.Names, service.GetAvailableGames());
        Assert.All(GameRegistry.Names, name =>
        {
            Assert.True(GameConfigService.IsBuiltInGameName(name));
            Assert.False(service.IsCustomGame(name));
        });
    }

    [Fact]
    public void 每款内置游戏的引擎出自名单且有引擎档案()
    {
        var service = new GameConfigService(
            NullLogger<GameConfigService>.Instance,
            Path.Combine(Path.GetTempPath(), "UEModManager.Tests", Guid.NewGuid().ToString("N"), "config.json"));

        Assert.All(GameRegistry.All, entry =>
        {
            Assert.Equal(entry.Engine, service.GetEngineType(entry.Name));
            Assert.NotEqual(EngineType.Unknown, entry.Engine);
            // 引擎没有自己的档案时 Get 会悄悄退回 Unknown 的通用档案
            Assert.NotSame(EngineProfile.Get(EngineType.Unknown), EngineProfile.Get(entry.Engine));
        });
    }

    [Fact]
    public void 名单里登记的默认图标随程序分发()
    {
        var icons = Path.Combine(RepoRoot(), "UEModManager", "Assets", "GameIcons");

        Assert.All(GameRegistry.All.Where(entry => entry.IconFile != null), entry =>
            Assert.True(File.Exists(Path.Combine(icons, entry.IconFile!)),
                $"{entry.Name} 登记的图标 {entry.IconFile} 不在 Assets/GameIcons 里"));
    }

    [Fact]
    public void 启动壳与本体分开的目录约定出自名单_不另开按游戏名的表()
    {
        // 名单里登记了的，GameConfigService 给出的就是那一条记录上的
        Assert.All(GameRegistry.All, entry =>
            Assert.Same(entry.InstallLayout, GameConfigService.GetInstallLayout(entry.Name)));

        // 目前只有影之刃零：启动壳 steam\PBZ.exe，本体 platform\steam\PBZ.exe
        var pbz = GameRegistry.Find(GameRegistry.PhantomBladeZeroGameName)!.InstallLayout;
        Assert.NotNull(pbz);
        Assert.Equal("steam", pbz!.LauncherDirectory);
        Assert.Equal(Path.Combine("platform", "steam"), pbz.BinaryDirectory);
        Assert.Equal([GameRegistry.PhantomBladeZeroGameName],
            GameRegistry.All.Where(entry => entry.InstallLayout != null).Select(entry => entry.Name));

        // 玩家自建的写法（与 exe 匹配规则认的是同一批名字）用的也是这条记录
        Assert.Same(pbz, GameConfigService.GetInstallLayout("影之刃零（国际版）"));
        Assert.Same(pbz, GameConfigService.GetInstallLayout("Phantom Blade Zero"));
        Assert.Same(pbz, GameConfigService.GetInstallLayout(" 影之刃零 "));
        Assert.Null(GameConfigService.GetInstallLayout("黑神话·悟空"));
        Assert.Null(GameConfigService.GetInstallLayout("我自己加的游戏"));
        Assert.Null(GameConfigService.GetInstallLayout(null));

        // 插件根按它算：游戏路径记的是启动壳目录时，落到本体目录
        var root = Path.Combine(Path.GetTempPath(), "UEModManager.Tests", Guid.NewGuid().ToString("N"), "PBZ");
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "steam"));
            Directory.CreateDirectory(Path.Combine(root, "platform", "steam"));
            var resolution = GameConfigService.ResolvePluginRoot(
                GameRegistry.PhantomBladeZeroGameName, Path.Combine(root, "steam"));
            Assert.True(resolution.Redirected);
            Assert.Equal(Path.Combine(root, "platform", "steam"), resolution.PluginRoot, ignoreCase: true);
        }
        finally
        {
            try { Directory.Delete(Path.GetDirectoryName(root)!, recursive: true); } catch { }
        }
    }
}
