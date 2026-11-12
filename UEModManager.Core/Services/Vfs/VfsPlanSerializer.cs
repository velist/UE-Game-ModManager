using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UEModManager.Models;

namespace UEModManager.Services.Vfs
{
    /// <summary>
    /// 映射清单与启动器报告的 JSON 读写。纯函数。
    ///
    /// 字段名逐个手写而不用命名策略：清单格式由另一个仓库（AiVfsLauncher）定义，
    /// 启动器对未知字段一律报错，这里多一个、少一个、大小写不对都会让游戏起不来。
    /// </summary>
    public static class VfsPlanSerializer
    {
        public static string Serialize(VfsPlanDocument plan)
        {
            ArgumentNullException.ThrowIfNull(plan);

            var root = new JObject
            {
                ["schemaVersion"] = plan.SchemaVersion,
                ["instanceName"] = plan.InstanceName,
                ["logLevel"] = plan.LogLevel,
            };
            if (!string.IsNullOrEmpty(plan.LogFile)) root["logFile"] = plan.LogFile;

            root["mappings"] = new JArray(plan.Mappings.Select(m =>
            {
                var item = new JObject
                {
                    ["type"] = m.Type == VfsMappingType.Directory ? "directory" : "file",
                    ["source"] = m.Source,
                    ["destination"] = m.Destination,
                };
                if (m.CreateTarget) item["createTarget"] = true;
                return item;
            }));
            if (plan.SkipFileSuffixes.Count > 0) root["skipFileSuffixes"] = new JArray(plan.SkipFileSuffixes);

            var launch = new JObject { ["executable"] = plan.Launch.Executable };
            if (!string.IsNullOrEmpty(plan.Launch.Arguments)) launch["arguments"] = plan.Launch.Arguments;
            if (!string.IsNullOrEmpty(plan.Launch.WorkingDirectory)) launch["workingDirectory"] = plan.Launch.WorkingDirectory;
            root["launch"] = launch;

            return root.ToString(Formatting.Indented);
        }

        /// <summary>
        /// 解析启动器报告。内容不是合法报告时返回 null（例如启动器被强杀、文件为空）。
        /// </summary>
        public static VfsLaunchReport? ParseReport(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            JObject root;
            try
            {
                root = JObject.Parse(json);
            }
            catch (JsonException)
            {
                return null;
            }

            var status = (string?)root["status"] switch
            {
                "running" => VfsLaunchStatus.Running,
                "ok" => VfsLaunchStatus.Ok,
                "error" => VfsLaunchStatus.Error,
                _ => (VfsLaunchStatus?)null
            };
            if (status == null) return null;

            return new VfsLaunchReport
            {
                Status = status.Value,
                ErrorCode = ParseErrorCode((string?)root["errorCode"]),
                Message = (string?)root["message"] ?? "",
                Win32Error = (uint?)root["win32Error"] ?? 0,
                SuspectedAntivirus = (bool?)root["suspectedAntivirus"] ?? false,
                PlanErrors = (root["planErrors"] as JArray)?
                    .OfType<JObject>()
                    .Select(e => new VfsPlanError((string?)e["field"] ?? "", (string?)e["message"] ?? ""))
                    .ToList() ?? [],
                MappingsApplied = (int?)root["mappingsApplied"] ?? 0,
                MappingFailureCount = (root["mappingFailures"] as JArray)?.Count ?? 0,
                RootProcessId = (int?)root["rootProcessId"],
                RootExitCode = (uint?)root["rootExitCode"],
                ProcessIds = (root["processIds"] as JArray)?.Select(t => (int)t).ToList() ?? [],
                LauncherVersion = (string?)root["launcherVersion"] ?? "",
                UsvfsVersion = (string?)root["usvfsVersion"] ?? "",
            };
        }

        private static readonly Dictionary<string, VfsLaunchErrorCode> ErrorCodes = new()
        {
            ["none"] = VfsLaunchErrorCode.None,
            ["invalidArguments"] = VfsLaunchErrorCode.InvalidArguments,
            ["planUnreadable"] = VfsLaunchErrorCode.PlanUnreadable,
            ["invalidPlan"] = VfsLaunchErrorCode.InvalidPlan,
            ["pathCheckFailed"] = VfsLaunchErrorCode.PathCheckFailed,
            ["usvfsUnavailable"] = VfsLaunchErrorCode.UsvfsUnavailable,
            ["vfsCreateFailed"] = VfsLaunchErrorCode.VfsCreateFailed,
            ["mappingFailed"] = VfsLaunchErrorCode.MappingFailed,
            ["processCreateFailed"] = VfsLaunchErrorCode.ProcessCreateFailed,
            ["internal"] = VfsLaunchErrorCode.Internal,
            ["injectionFailed"] = VfsLaunchErrorCode.InjectionFailed,
        };

        private static VfsLaunchErrorCode ParseErrorCode(string? name)
            => name != null && ErrorCodes.TryGetValue(name, out var code) ? code : VfsLaunchErrorCode.Unknown;
    }
}
