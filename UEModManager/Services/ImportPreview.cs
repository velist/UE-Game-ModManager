using System;
using System.Collections.Generic;
using System.IO;
using UEModManager.Models;

namespace UEModManager.Services
{
    /// <summary>导入时不会装进游戏的文件及原因（说明、残留、预览图…）。</summary>
    /// <param name="RelativePath">相对压缩包 / 文件夹根的路径。</param>
    /// <param name="Reason">给玩家看的原因。</param>
    public sealed record ImportSkippedFile(string RelativePath, string Reason);

    /// <summary>一个输入（压缩包 / 文件夹 / 单个文件）试运行的结果。</summary>
    public sealed class ImportPreviewItem
    {
        public required string SourcePath { get; init; }

        /// <summary>
        /// 每个将生成的包（Success=true，Package 带完整的 Artifacts 与目标路径），
        /// 以及会被拒收的部分（Success=false，ErrorMessage 是原因）。
        /// 与真正导入时返回的结果同形 —— 它们出自同一条流水线。
        /// </summary>
        public List<PackageImportResult> Results { get; } = [];

        /// <summary>不会装进游戏的文件。</summary>
        public List<ImportSkippedFile> Skipped { get; } = [];
    }

    /// <summary>
    /// 导入预览：导入流水线的一次试运行，照常解压、拆包、定位、校验，只是不写仓库、不登记。
    ///
    /// 预览期间解压出的目录会保留到确认导入时复用（大压缩包不用解压两遍），
    /// 取消时由 <see cref="Dispose"/> 清理；进程崩溃留下的目录沿用 <c>uemod_import_*</c> 前缀，
    /// 由下次导入前的残留回收自动清掉。
    /// </summary>
    public sealed class ImportPreview : IDisposable
    {
        internal ImportPreview(IReadOnlyList<ImportPreviewItem> items, Dictionary<string, string> extracted)
        {
            Items = items;
            ExtractedDirectories = extracted;
        }

        public IReadOnlyList<ImportPreviewItem> Items { get; }

        /// <summary>压缩包完整路径 → 预览时解压出的目录。</summary>
        internal Dictionary<string, string> ExtractedDirectories { get; }

        public void Dispose()
        {
            foreach (var directory in ExtractedDirectories.Values)
            {
                try
                {
                    if (Directory.Exists(directory)) Directory.Delete(directory, true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // 删不掉的由下次导入前的残留回收处理
                }
            }
            ExtractedDirectories.Clear();
        }
    }

    /// <summary>导入流水线的会话状态：试运行标记、预览复用的解压目录、收集到的跳过文件。</summary>
    internal sealed class ImportSession
    {
        public bool DryRun { get; init; }

        /// <summary>压缩包完整路径 → 已解压目录（试运行时写入，确认导入时读取）。</summary>
        public Dictionary<string, string> Extracted { get; init; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>试运行中"登记"过的包键：后续同批的包据此避开重名，与真导入时仓库里已有它一致。</summary>
        public HashSet<string> ReservedKeys { get; init; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>试运行中"登记"过的包：同批内的重复内容判定也要算上它们。</summary>
        public List<Package> Registered { get; init; } = [];

        public List<ImportSkippedFile> Skipped { get; set; } = [];
    }
}
