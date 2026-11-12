using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Extensions.Logging;
using UEModManager.Infrastructure;
using UEModManager.Services.Gta5;
using UEModManager.Services.Security;

namespace UEModManager.Services
{
    /// <summary>把残留移出游戏目录的结果。</summary>
    /// <param name="Moved">已移走的文件（相对游戏根）。</param>
    /// <param name="Failed">移不走的文件与原因（通常是游戏正在运行、文件被占用）。</param>
    /// <param name="Destination">存放位置；没有移动任何文件时为 null。</param>
    public sealed record Gta5QuarantineResult(
        IReadOnlyList<string> Moved,
        IReadOnlyList<(string RelativePath, string Error)> Failed,
        string? Destination);

    /// <summary>
    /// GTA5 进线上前的残留扫描与清理（IO 适配器）。判定规则在 Core 的 <see cref="Gta5OnlineSafety"/>。
    ///
    /// 管理器自己装的 MOD 由"禁用"按部署清单删除、还原；这里处理的是禁用之后还留在游戏根的东西 ——
    /// 玩家手动放进去的 ScriptHookV、ASI 加载器、.asi。它们不归管理器管，所以不删除，
    /// 而是整份移到管理器的备份目录（保持相对路径），想回到单机 MOD 时可以原样放回。
    /// </summary>
    public sealed class Gta5OnlineSafetyService
    {
        /// <summary>备份根下的存放目录名。</summary>
        public const string QuarantineDirectoryName = "gta5-online-safety";

        private readonly ILogger<Gta5OnlineSafetyService> _logger;
        private readonly GameConfigService _gameConfig;
        private readonly Func<string> _quarantineRoot;

        public Gta5OnlineSafetyService(ILogger<Gta5OnlineSafetyService> logger, GameConfigService gameConfig)
            : this(logger, gameConfig, () => Path.Combine(AppPaths.BackupsRoot, QuarantineDirectoryName))
        {
        }

        /// <summary>测试用：指定存放根目录。</summary>
        public Gta5OnlineSafetyService(ILogger<Gta5OnlineSafetyService> logger, GameConfigService gameConfig, Func<string> quarantineRoot)
        {
            _logger = logger;
            _gameConfig = gameConfig;
            _quarantineRoot = quarantineRoot;
        }

        /// <summary>当前游戏是否是 GTA5。</summary>
        public bool IsRelevant => Gta5Game.IsGta5(_gameConfig.CurrentGameName);

        /// <summary>扫描当前游戏根的残留。不是 GTA5 或游戏目录不存在时返回空。</summary>
        public IReadOnlyList<Gta5Residue> ScanResidue()
        {
            var gameRoot = _gameConfig.CurrentGamePath;
            if (!IsRelevant || string.IsNullOrWhiteSpace(gameRoot) || !Directory.Exists(gameRoot)) return [];
            return ScanResidue(gameRoot);
        }

        /// <summary>扫描指定游戏根的残留。</summary>
        public static IReadOnlyList<Gta5Residue> ScanResidue(string gameRoot)
        {
            var files = new List<string>();
            files.AddRange(SafeEnumerate(gameRoot, SearchOption.TopDirectoryOnly)
                .Select(f => Path.GetRelativePath(gameRoot, f)));

            foreach (var directory in Gta5OnlineSafety.RecursiveScanDirectories)
            {
                var full = Path.Combine(gameRoot, directory);
                if (!Directory.Exists(full)) continue;
                files.AddRange(SafeEnumerate(full, SearchOption.AllDirectories)
                    .Select(f => Path.GetRelativePath(gameRoot, f)));
            }

            return Gta5OnlineSafety.FindResidue(files);
        }

        /// <summary>
        /// 把残留移出当前游戏根，存到 <c>备份根/gta5-online-safety/&lt;游戏&gt;/&lt;时间&gt;/</c>（保持相对路径）。
        /// </summary>
        public Gta5QuarantineResult Quarantine(IReadOnlyList<Gta5Residue> residue)
        {
            var gameRoot = _gameConfig.CurrentGamePath;
            if (string.IsNullOrWhiteSpace(gameRoot) || !Directory.Exists(gameRoot))
                throw new InvalidOperationException("游戏目录不存在");

            var gameSegment = PathSanitizer.SanitizeSegment(_gameConfig.CurrentGameName ?? "GTA5");
            var destination = Path.Combine(_quarantineRoot(), gameSegment, DateTime.Now.ToString("yyyyMMdd-HHmmss"));
            return Quarantine(gameRoot, destination, residue, _logger);
        }

        /// <summary>把残留从 <paramref name="gameRoot"/> 移到 <paramref name="destination"/>（保持相对路径）。</summary>
        public static Gta5QuarantineResult Quarantine(
            string gameRoot, string destination, IReadOnlyList<Gta5Residue> residue, ILogger? logger = null)
        {
            var moved = new List<string>();
            var failed = new List<(string, string)>();

            foreach (var item in residue)
            {
                try
                {
                    var relative = PathSanitizer.SanitizeRelative(item.RelativePath);
                    var source = Path.Combine(gameRoot, relative);
                    if (!File.Exists(source)) continue;

                    var target = Path.Combine(destination, relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.Move(source, target, overwrite: false);
                    moved.Add(item.RelativePath);
                    logger?.LogInformation("GTA5 线上清理：已移出 {File} → {Target}", item.RelativePath, target);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    failed.Add((item.RelativePath, ex.Message));
                    logger?.LogWarning(ex, "GTA5 线上清理：移不走 {File}", item.RelativePath);
                }
            }

            return new Gta5QuarantineResult(moved, failed, moved.Count > 0 ? destination : null);
        }

        private static IEnumerable<string> SafeEnumerate(string directory, SearchOption option)
        {
            try
            {
                return Directory.EnumerateFiles(directory, "*", new EnumerationOptions
                {
                    RecurseSubdirectories = option == SearchOption.AllDirectories,
                    IgnoreInaccessible = true,
                    AttributesToSkip = FileAttributes.System,
                }).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return [];
            }
        }
    }
}
