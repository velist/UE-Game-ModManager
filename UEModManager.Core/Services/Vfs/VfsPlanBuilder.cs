using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using UEModManager.Models;

namespace UEModManager.Services.Vfs
{
    public sealed class VfsPlanRequest
    {
        /// <summary>冲突已裁决好的最终视图——与复制部署用的是同一份。</summary>
        public required ResolvedView View { get; init; }

        /// <summary>启动器实例名，见 <see cref="VfsPlanBuilder.MakeInstanceName"/>。</summary>
        public required string InstanceName { get; init; }

        public required VfsLaunchSpec Launch { get; init; }

        /// <summary>
        /// 必须真实复制进游戏目录的文件（相对游戏根的通配符）：钩子生效前就会被加载，
        /// 虚拟出来游戏看不见。例如代理 DLL、脚本扩展的加载器本体。
        /// </summary>
        public IReadOnlyList<string> RealFilePatterns { get; init; } = [];

        /// <summary>游戏新建文件的收集区，追加在所有映射之后。</summary>
        public IReadOnlyList<VfsCaptureRoot> CaptureRoots { get; init; } = [];

        /// <summary>额外的映射（如把方案里的 plugins.txt 映射到 %LOCALAPPDATA%），排在 MOD 文件之后、收集区之前。</summary>
        public IReadOnlyList<VfsMapping> ExtraMappings { get; init; } = [];

        public IReadOnlyList<string> SkipFileSuffixes { get; init; } = [];
        public string LogLevel { get; init; } = "warning";
        public string? LogFile { get; init; }
    }

    public sealed class VfsPlanBuildResult
    {
        public required VfsPlanDocument Plan { get; init; }

        /// <summary>只含"必须真实复制"的条目的视图，交给现有的复制部署（事务、回滚、崩溃恢复照旧）。</summary>
        public required ResolvedView RealFileView { get; init; }

        public required IReadOnlyList<ResolvedEntry> VirtualEntries { get; init; }
    }

    /// <summary>
    /// 由最终视图生成 AiVfsLauncher 的映射清单。纯函数。
    ///
    /// <para>
    /// 逐文件映射，不整目录链接：仓库按 <c>{包}/files/{相对名}</c> 存放，目录结构不一定与游戏内
    /// 目标路径一一对应；而且同一个包目录里可能还有冲突中落败的文件，整目录链接会让它们"复活"。
    /// 最终视图里每个目标路径只有一个条目（部署规划器同样以此为前提），所以逐条映射得到的
    /// 游戏视角与复制部署完全一致，冲突裁决不需要再写一套。
    /// </para>
    /// </summary>
    public static class VfsPlanBuilder
    {
        private static readonly Regex InstanceNamePattern = new("^[A-Za-z0-9_-]{1,48}$", RegexOptions.Compiled);

        public static VfsPlanBuildResult Build(VfsPlanRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            var view = request.View;

            if (!InstanceNamePattern.IsMatch(request.InstanceName))
                throw new ArgumentException("实例名只能用 1-48 个英文字母、数字、下划线或连字符", nameof(request));
            if (string.IsNullOrEmpty(view.GameRootPath) || !Path.IsPathFullyQualified(view.GameRootPath))
                throw new InvalidOperationException("最终视图缺少游戏根目录");
            RequireAbsolute(request.Launch.Executable, "启动程序");

            var gameRoot = NormalizeDirectory(view.GameRootPath);
            var seenTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var real = new List<ResolvedEntry>();
            var virtualEntries = new List<ResolvedEntry>();

            foreach (var entry in view.Entries)
            {
                RequireAbsolute(entry.SourceAbsolutePath, "源文件");
                RequireAbsolute(entry.TargetAbsolutePath, "目标文件");
                var target = Path.GetFullPath(entry.TargetAbsolutePath);
                if (!target.StartsWith(gameRoot, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"目标路径不在游戏目录内: {entry.TargetAbsolutePath}");
                if (!seenTargets.Add(target))
                    throw new InvalidOperationException($"最终视图里同一目标路径出现了两次: {entry.TargetAbsolutePath}");

                var relative = target[gameRoot.Length..];
                if (request.RealFilePatterns.Any(p => PathGlob.IsMatch(p, relative)))
                    real.Add(entry);
                else
                    virtualEntries.Add(entry);
            }

            // 目标路径互不相同，顺序不影响结果；排序只为清单可复现、便于比对。
            var mappings = virtualEntries
                .OrderBy(e => e.TargetAbsolutePath, StringComparer.OrdinalIgnoreCase)
                .Select(e => new VfsMapping(VfsMappingType.File, e.SourceAbsolutePath, Path.GetFullPath(e.TargetAbsolutePath)))
                .ToList();

            foreach (var extra in request.ExtraMappings)
            {
                RequireAbsolute(extra.Source, "额外映射的源");
                RequireAbsolute(extra.Destination, "额外映射的目的地");
                mappings.Add(extra);
            }

            var captureDestinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var capture in request.CaptureRoots)
            {
                RequireAbsolute(capture.StorageDirectory, "新增文件区");
                var destination = ResolveInsideGame(gameRoot, capture.GameRelativeDirectory);
                if (!captureDestinations.Add(destination))
                    throw new InvalidOperationException($"同一个目录只能有一个新增文件区: {capture.GameRelativeDirectory}");
                mappings.Add(new VfsMapping(VfsMappingType.Directory, capture.StorageDirectory, destination, CreateTarget: true));
            }

            return new VfsPlanBuildResult
            {
                Plan = new VfsPlanDocument
                {
                    InstanceName = request.InstanceName,
                    LogLevel = request.LogLevel,
                    LogFile = request.LogFile,
                    Mappings = mappings,
                    SkipFileSuffixes = request.SkipFileSuffixes,
                    Launch = request.Launch,
                },
                RealFileView = new ResolvedView
                {
                    HostGameName = view.HostGameName,
                    ProfileId = view.ProfileId,
                    ProfileName = view.ProfileName,
                    GameRootPath = view.GameRootPath,
                    ModRootPath = view.ModRootPath,
                    Entries = real,
                    Conflicts = view.Conflicts,
                    ConfigMergeResults = view.ConfigMergeResults,
                    BuiltAt = view.BuiltAt,
                    ViewHash = ResolvedView.ComputeViewHash(real),
                },
                VirtualEntries = virtualEntries,
            };
        }

        /// <summary>
        /// 由游戏名与方案生成实例名。游戏名多为中文，不能直接进共享内存名，取哈希；
        /// 同一游戏的不同方案得到不同实例名，可以同时运行。
        /// </summary>
        public static string MakeInstanceName(string gameName, Guid profileId)
        {
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(gameName.ToLowerInvariant()));
            return $"g{Convert.ToHexString(hash)[..8].ToLowerInvariant()}_{profileId:N}";
        }

        private static string ResolveInsideGame(string gameRoot, string relative)
        {
            if (Path.IsPathRooted(relative))
                throw new InvalidOperationException($"新增文件区的游戏内位置必须是相对路径: {relative}");
            var full = Path.GetFullPath(Path.Combine(gameRoot, relative));
            var withSeparator = NormalizeDirectory(full);
            if (!withSeparator.StartsWith(gameRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"新增文件区不在游戏目录内: {relative}");
            return full.TrimEnd(Path.DirectorySeparatorChar);
        }

        private static string NormalizeDirectory(string path)
        {
            var full = Path.GetFullPath(path);
            return full.EndsWith(Path.DirectorySeparatorChar) ? full : full + Path.DirectorySeparatorChar;
        }

        private static void RequireAbsolute(string path, string what)
        {
            if (string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path))
                throw new InvalidOperationException($"{what}必须是绝对路径: {path}");
        }
    }
}
