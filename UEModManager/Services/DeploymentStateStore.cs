using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using UEModManager.Models;
using UEModManager.Services.Persistence;

namespace UEModManager.Services;

/// <summary>
/// Durable ownership per installation. Directory names alone never grant ownership of their contents.
/// Original files live outside transaction cleanup, so disabling a config restores the game's original file.
/// </summary>
public sealed class DeploymentStateStore
{
    private readonly string _directory;
    private readonly ILogger<DeploymentStateStore> _logger;
    /// <summary>
    /// 部署事务目录的所有位置（当前写入位置 + 旧位置）。部署备份改为跟着仓库走之后，
    /// 老版本留下的事务还在原处，认领旧文件时两边都要看。
    /// </summary>
    private readonly IReadOnlyList<string> _transactionDirectories;
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Gates = new(StringComparer.OrdinalIgnoreCase);
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    public DeploymentStateStore(ILogger<DeploymentStateStore> logger)
        : this(logger, Path.Combine(Infrastructure.AppPaths.DataDirectory, "DeploymentState"),
            Infrastructure.AppPaths.LegacyDeploymentBackupsDirectories
                .Prepend(Infrastructure.AppPaths.DeploymentBackupsDirectory)) { }

    public DeploymentStateStore(ILogger<DeploymentStateStore> logger, string stateDirectory)
        : this(logger, stateDirectory, Array.Empty<string>()) { }

    public DeploymentStateStore(ILogger<DeploymentStateStore> logger, string stateDirectory, string? legacyTransactionDirectory)
        : this(logger, stateDirectory, legacyTransactionDirectory == null ? Array.Empty<string>() : new[] { legacyTransactionDirectory }) { }

    public DeploymentStateStore(ILogger<DeploymentStateStore> logger, string stateDirectory, IEnumerable<string> transactionDirectories)
    {
        _logger = logger;
        _directory = Path.GetFullPath(stateDirectory);
        _transactionDirectories = transactionDirectories
            .Where(directory => !string.IsNullOrWhiteSpace(directory))
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<DeploymentState> ReadAsync(string hostGameName, string gameRootPath, string modRootPath)
    {
        var empty = new DeploymentState
        {
            HostGameName = hostGameName,
            GameRootPath = NormalizeRoot(gameRootPath),
            ModRootPath = NormalizeRoot(modRootPath)
        };
        var path = GetPath(empty);
        if (!File.Exists(path)) return empty;
        try
        {
            var state = JsonSerializer.Deserialize<DeploymentState>(await File.ReadAllTextAsync(path), JsonOptions)
                ?? throw new InvalidDataException("部署文件清单为空");
            if (ScopeKey(state) != ScopeKey(empty))
                throw new InvalidDataException("部署文件清单与当前游戏目录不匹配");
            Validate(state);
            return state;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "无法读取部署归属清单: {Path}", path);
            throw new InvalidDataException("部署文件清单读取失败；为保护游戏文件，已停止部署。", ex);
        }
    }

    /// <summary>
    /// 某个游戏在所有"游戏根 + MOD 目录"组合下留下的部署清单。
    ///
    /// 清单按（游戏、游戏根、MOD 目录）分开存，MOD 目录一改，旧清单就没人再读 ——
    /// 它名下的文件还留在游戏目录里，禁用、卸载都够不着。修复错位文件时要把这些都找出来。
    /// 读不出来的清单跳过（不是这次要处理的，也不该让它挡住修复）。
    /// </summary>
    internal async Task<List<DeploymentState>> ReadAllForGameAsync(string hostGameName)
    {
        var states = new List<DeploymentState>();
        if (!Directory.Exists(_directory)) return states;

        foreach (var scope in Directory.EnumerateDirectories(_directory))
        {
            var path = Path.Combine(scope, "state.json");
            if (!File.Exists(path)) continue;
            try
            {
                var state = JsonSerializer.Deserialize<DeploymentState>(await File.ReadAllTextAsync(path), JsonOptions);
                if (state == null || !string.Equals(state.HostGameName, hostGameName, StringComparison.OrdinalIgnoreCase)) continue;
                // 目录名就是范围键：对不上说明清单被挪动或改过，不认
                if (!string.Equals(ScopeKey(state), Path.GetFileName(scope), StringComparison.OrdinalIgnoreCase)) continue;
                states.Add(state);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                _logger.LogWarning(ex, "跳过读不出来的部署清单: {Path}", path);
            }
        }
        return states;
    }

    /// <summary>丢弃一份清单（名下文件已全部撤掉之后）。连同它保留的原始文件备份一起删。</summary>
    internal void Discard(DeploymentState state)
    {
        var path = GetPath(state);
        if (File.Exists(path)) File.Delete(path);
        var originals = Path.Combine(_directory, ScopeKey(state), "Originals");
        if (Directory.Exists(originals)) Directory.Delete(originals, recursive: true);
    }

    internal async Task<IDisposable> LockAsync(DeploymentState state)
    {
        var path = GetPath(state);
        var gate = Gates.GetOrAdd(path, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            // File sharing also excludes a second manager process; a process-local semaphore alone cannot protect the manifest.
            var handle = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            return new GateLease(gate, handle);
        }
        catch
        {
            gate.Release();
            throw;
        }
    }

    internal async Task EnsureCurrentAsync(DeploymentState expected)
    {
        var current = await ReadAsync(expected.HostGameName, expected.GameRootPath, expected.ModRootPath);
        if (current.Revision != expected.Revision)
            throw new InvalidOperationException("部署状态已变化，请重新生成部署计划。");
    }

    internal Task WriteAsync(DeploymentState state)
    {
        Validate(state);
        return AtomicFileWriter.WriteAllTextAsync(GetPath(state), JsonSerializer.Serialize(state, JsonOptions));
    }

    /// <summary>
    /// 把这些包名下的文件移出清单：文件<b>原样留在游戏目录里</b>，以后不再由管理器管理。
    ///
    /// <para>
    /// 给"仓库里的 MOD 文件没了、游戏目录里那份还在"用。照常走部署计划的话，
    /// 这个包不再启用 = 它名下的文件要撤掉，游戏里仅剩的那一份就被删了。
    /// 先把它们移出清单，之后任何一次部署都不会再碰这些文件。
    /// </para>
    ///
    /// <para>
    /// 直接改清单而不是经过部署计划：计划要先构建最终视图，而别的已启用 MOD 只要有一个缺源文件，
    /// 视图就建不出来。"不删玩家的文件"这件事不能挂在一个可能失败的前置步骤后面。
    /// 这些文件替换过的游戏原文件不会被还原（备份仍留在 Originals 里）——现在放在那里的是 MOD 的文件，
    /// 而它正是要保留的那一份。
    /// </para>
    /// </summary>
    /// <returns>被移出清单的文件；清单里本来就没有这些包的文件时返回空，且不写任何东西。</returns>
    public async Task<IReadOnlyList<ManagedDeploymentFile>> ReleasePackagesAsync(
        string hostGameName, string gameRootPath, string modRootPath, IEnumerable<string> packageKeys)
    {
        var keys = new HashSet<string>(
            (packageKeys ?? []).Where(key => !string.IsNullOrWhiteSpace(key)), StringComparer.OrdinalIgnoreCase);
        if (keys.Count == 0) return [];

        // 先不加锁看一眼：没有要移出的就什么都不碰（加锁会创建锁文件）
        var current = await ReadAsync(hostGameName, gameRootPath, modRootPath);
        if (!current.Files.Any(file => keys.Contains(file.PackageKey))) return [];

        using var lease = await LockAsync(current);
        current = await ReadAsync(hostGameName, gameRootPath, modRootPath);
        var released = current.Files.Where(file => keys.Contains(file.PackageKey)).ToList();
        if (released.Count == 0) return [];

        await WriteAsync(new DeploymentState
        {
            HostGameName = current.HostGameName, GameRootPath = current.GameRootPath,
            ModRootPath = current.ModRootPath, PluginRootPath = current.PluginRootPath,
            // 换一个修订号：在此之前生成的部署计划全部作废（它们还以为这些文件归管理器管）
            Revision = Guid.NewGuid(),
            Files = current.Files.Where(file => !keys.Contains(file.PackageKey)).ToList(),
        });
        _logger.LogInformation("已把 {Count} 个文件移出部署清单（文件保留在游戏目录）: {Keys}",
            released.Count, string.Join(", ", keys));
        return released;
    }

    /// <summary>
    /// 有没有旧版本留下、还没认领进清单的部署记录。
    ///
    /// <para>
    /// 清单从没写过（修订号为空）时，部署计划会先把旧版本的已提交事务认领进来
    /// （<c>DeploymentPlanner.AdoptLegacyFilesAsync</c>）。在那之前清单是空的，
    /// 游戏目录里却可能装着这些事务留下的文件——只看清单会以为"什么都没装"。
    /// 判据比认领本身宽：只要存在一条旧格式、已提交、往游戏目录里写过东西的事务就算有。
    /// 宽一点的后果只是核对时少下一些结论，不会误动任何文件。
    /// </para>
    /// </summary>
    internal async Task<bool> HasUnadoptedLegacyDeploymentsAsync(DeploymentState state)
        => (await ReadLegacyTransactionsAsync(state)).Any(transaction =>
            transaction.Status == DeploymentStatus.Committed
            && transaction.StateBefore == null && transaction.StateAfter == null
            && transaction.ExecutedOperations.Concat(transaction.PlannedOperations)
                .Any(operation => operation.Type != DeploymentOperationType.Remove));

    internal async Task<string> PreserveOriginalAsync(DeploymentState state, string sourcePath)
    {
        ValidateTarget(state, sourcePath);
        return await PreserveFileAsync(state, sourcePath);
    }

    internal async Task<string?> PreserveLegacyOriginalAsync(DeploymentState state, string? backupPath)
    {
        if (backupPath == null
            || !_transactionDirectories.Any(directory => IsInside(directory, backupPath))
            || !File.Exists(backupPath)) return null;
        return await PreserveFileAsync(state, backupPath);
    }

    private async Task<string> PreserveFileAsync(DeploymentState state, string sourcePath)
    {
        var directory = Path.Combine(_directory, ScopeKey(state), "Originals");
        Directory.CreateDirectory(directory);
        var temp = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            string hash;
            // Share read only while making the baseline, so its name hashes the exact bytes being preserved.
            await using (var source = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read,
                81920, FileOptions.Asynchronous | FileOptions.SequentialScan))
            await using (var copy = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
                81920, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                await source.CopyToAsync(copy);
                await copy.FlushAsync();
                copy.Position = 0;
                hash = Convert.ToHexString(await SHA256.HashDataAsync(copy));
            }
            var path = Path.Combine(directory, hash);
            File.Move(temp, path, overwrite: true);
            return path;
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    internal async Task<List<DeploymentTransaction>> ReadLegacyTransactionsAsync(DeploymentState state)
    {
        var transactions = new List<DeploymentTransaction>();
        var directories = _transactionDirectories
            .Where(Directory.Exists)
            .SelectMany(Directory.EnumerateDirectories)
            .ToList();
        foreach (var directory in directories)
        {
            if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) continue;
            var path = Path.Combine(directory, "transaction.json");
            if (!File.Exists(path)) continue;
            try
            {
                var transaction = JsonSerializer.Deserialize<DeploymentTransaction>(await File.ReadAllTextAsync(path), JsonOptions)
                    ?? throw new InvalidDataException("Empty deployment transaction");
                if (string.Equals(transaction.HostGameName, state.HostGameName, StringComparison.OrdinalIgnoreCase))
                    transactions.Add(transaction);
            }
            catch (Exception ex)
            {
                // Skipping an unreadable later transaction could incorrectly re-claim an earlier version of its files.
                _logger.LogWarning(ex, "历史部署记录不完整，保留所有无归属清单的文件: {Path}", path);
                return [];
            }
        }
        return transactions.OrderBy(t => t.CreatedAt).ThenBy(t => t.CompletedAt).ThenBy(t => t.Id).ToList();
    }

    internal void Validate(DeploymentState state)
    {
        if (state.Files == null) throw new InvalidDataException("部署文件清单缺少 Files");
        if (state.Files.Select(f => f.TargetPath).Distinct(StringComparer.OrdinalIgnoreCase).Count() != state.Files.Count)
            throw new InvalidDataException("部署文件清单包含重复路径");
        foreach (var file in state.Files)
        {
            ValidateTarget(state, file.TargetPath);
            if (string.IsNullOrEmpty(file.FileHash)) throw new InvalidDataException("部署归属记录缺少内容哈希");
            if (file.OriginalFilePath != null && !IsInside(
                Path.Combine(_directory, ScopeKey(state), "Originals"), file.OriginalFilePath))
                throw new InvalidDataException("原始文件备份路径越界");
        }
    }

    internal static void ValidateTarget(DeploymentState state, string path)
    {
        if (!IsInside(state.GameRootPath, path) && !IsInside(state.PluginRootPath, path) && !IsInside(state.ModRootPath, path))
            throw new InvalidDataException($"部署目标越出游戏目录: {path}");
        // A junction/symlink below the selected roots would turn a contained lexical path into an outside write.
        var root = NormalizeRoot(ContainingRoot(state, path));
        for (var current = Path.GetFullPath(path); !string.Equals(current, root, StringComparison.OrdinalIgnoreCase);
            current = Path.GetDirectoryName(current) ?? root)
        {
            if ((File.Exists(current) || Directory.Exists(current))
                && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new IOException($"部署目标包含链接或联接目录，已停止以保护外部文件: {current}");
        }
    }

    /// <summary>目标所属的部署根：MOD 目录优先，其次插件根（游戏本体目录），最后是记下的游戏路径。</summary>
    internal static string ContainingRoot(DeploymentState state, string path)
        => IsInside(state.ModRootPath, path) ? state.ModRootPath
            : IsInside(state.PluginRootPath, path) ? state.PluginRootPath
            : state.GameRootPath;

    internal static bool IsInside(string root, string path)
    {
        if (string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(path)) return false;
        var prefix = NormalizeRoot(root);
        if (!Path.EndsInDirectorySeparator(prefix)) prefix += Path.DirectorySeparatorChar;
        return Path.GetFullPath(path).StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    internal static string NormalizeRoot(string root)
        => string.IsNullOrWhiteSpace(root) ? "" : Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));

    private string GetPath(DeploymentState state) => Path.Combine(_directory, ScopeKey(state), "state.json");

    private static string ScopeKey(DeploymentState state)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{state.HostGameName.ToUpperInvariant()}\n{NormalizeRoot(state.GameRootPath).ToUpperInvariant()}\n{NormalizeRoot(state.ModRootPath).ToUpperInvariant()}")));

    private sealed class GateLease(SemaphoreSlim gate, FileStream handle) : IDisposable
    {
        public void Dispose()
        {
            handle.Dispose();
            gate.Release();
        }
    }
}
