using System;
using System.Collections.Generic;

namespace UEModManager.Models
{
    /// <summary>
    /// 部署方式。
    ///
    /// <see cref="Copy"/>：把 MOD 文件复制进游戏目录（现有方式，UE 等游戏一律用它）。
    /// <see cref="Vfs"/>：游戏目录不动，由 AiVfsLauncher（基于 MO2 的 usvfs）在游戏进程里
    /// 虚拟出 MOD 文件；只有钩子生效前就要加载的文件（代理 DLL、脚本扩展加载器等）才真实复制。
    /// </summary>
    public enum DeploymentMode
    {
        Copy,
        Vfs
    }

    public enum VfsMappingType
    {
        Directory,
        File
    }

    /// <summary>
    /// 一条虚拟映射：让游戏在 <see cref="Destination"/> 看到 <see cref="Source"/>。
    /// <see cref="CreateTarget"/> 只用于目录：游戏在目的地新建的文件改写到 Source。
    /// </summary>
    public sealed record VfsMapping(VfsMappingType Type, string Source, string Destination, bool CreateTarget = false);

    public sealed record VfsLaunchSpec(string Executable, string Arguments = "", string WorkingDirectory = "");

    /// <summary>
    /// 游戏新建文件的收集区：游戏在 <see cref="GameRelativeDirectory"/>（相对游戏根，空串即游戏根）
    /// 下新建的文件，实际写进 <see cref="StorageDirectory"/>。对应 MO2 的 Overwrite。
    /// </summary>
    public sealed record VfsCaptureRoot(string GameRelativeDirectory, string StorageDirectory);

    /// <summary>
    /// 交给 AiVfsLauncher 的映射清单（vfs-plan.json，schemaVersion 1）。
    /// 字段语义以启动器仓库的 docs/plan-format.md 为准。
    /// </summary>
    public sealed class VfsPlanDocument
    {
        public const int CurrentSchemaVersion = 1;

        public int SchemaVersion { get; init; } = CurrentSchemaVersion;
        public string InstanceName { get; init; } = "";
        public string LogLevel { get; init; } = "warning";
        public string? LogFile { get; init; }
        /// <summary>顺序即优先级：后面的覆盖前面的同名文件。</summary>
        public IReadOnlyList<VfsMapping> Mappings { get; init; } = [];
        public IReadOnlyList<string> SkipFileSuffixes { get; init; } = [];
        public VfsLaunchSpec Launch { get; init; } = new("");
    }

    public enum VfsLaunchStatus
    {
        Running,
        Ok,
        Error
    }

    /// <summary>与启动器退出码一一对应；启动器只在末尾追加取值。</summary>
    public enum VfsLaunchErrorCode
    {
        Unknown = -1,
        None = 0,
        InvalidArguments = 2,
        PlanUnreadable = 3,
        InvalidPlan = 4,
        PathCheckFailed = 5,
        UsvfsUnavailable = 6,
        VfsCreateFailed = 7,
        MappingFailed = 8,
        ProcessCreateFailed = 9,
        Internal = 10,
        InjectionFailed = 11
    }

    public sealed record VfsPlanError(string Field, string Message);

    /// <summary>启动器写出的报告（report.json）。</summary>
    public sealed class VfsLaunchReport
    {
        public VfsLaunchStatus Status { get; init; }
        public VfsLaunchErrorCode ErrorCode { get; init; }
        public string Message { get; init; } = "";
        public uint Win32Error { get; init; }
        public bool SuspectedAntivirus { get; init; }
        public IReadOnlyList<VfsPlanError> PlanErrors { get; init; } = [];
        public int MappingsApplied { get; init; }
        public int MappingFailureCount { get; init; }
        public int? RootProcessId { get; init; }
        public uint? RootExitCode { get; init; }
        public IReadOnlyList<int> ProcessIds { get; init; } = [];
        public string LauncherVersion { get; init; } = "";
        public string UsvfsVersion { get; init; } = "";
    }
}
