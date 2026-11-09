using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace UEModManager.Services.Gta5.Rpf
{
    /// <summary>补丁应用失败：带上是哪个 MOD 的哪条操作。</summary>
    public sealed class Gta5PatchException(string message, Exception? inner = null) : Exception(message, inner);

    /// <summary>
    /// 把补丁应用到内存中的档案（纯逻辑）。嵌套档案递归打开、修改、写回。
    /// 匹配不到的文本行 / XML 节点记为警告，不中断（与 CodeWalkerProjects 的处理一致）；
    /// 结构性错误（目标文件不存在且不允许新建、XML 无法解析）抛 <see cref="Gta5PatchException"/>。
    /// </summary>
    public static class Gta5ArchivePatcher
    {
        /// <param name="archive">要修改的档案。</param>
        /// <param name="operations">操作列表。</param>
        /// <param name="payload">按编号取载荷。</param>
        /// <param name="source">来源（MOD 名），用于错误信息。</param>
        /// <param name="warnings">收集警告。</param>
        public static void Apply(
            Rpf7Archive archive, IEnumerable<Gta5PatchOperation> operations,
            Func<string, byte[]> payload, string source, ICollection<string> warnings)
        {
            foreach (var op in operations)
            {
                try
                {
                    ApplyOne(archive, op, payload, source, warnings);
                }
                catch (Exception ex) when (ex is not Gta5PatchException and not Rpf7KeysRequiredException)
                {
                    throw new Gta5PatchException(
                        $"「{source}」修改 {archive.Name}{(op.Path != null ? "\\" + op.Path : string.Empty)} 失败：{ex.Message}", ex);
                }
            }
        }

        private static void ApplyOne(
            Rpf7Archive archive, Gta5PatchOperation op, Func<string, byte[]> payload, string source, ICollection<string> warnings)
        {
            switch (op.Kind.ToLowerInvariant())
            {
                case "add":
                    archive.WriteFile(Required(op.Path, "add"), payload(Required(op.Payload, "add")));
                    break;

                case "delete":
                    if (!archive.Delete(Required(op.Path, "delete")))
                        warnings.Add($"「{source}」：{archive.Name} 里本来就没有 {op.Path}");
                    break;

                case "text":
                {
                    var path = Required(op.Path, "text");
                    var original = ReadOrCreate(archive, path, op.CreateIfNotExist, source, isXml: false);
                    archive.WriteFile(path, Gta5TextEditor.Apply(original, op.Text ?? [], Prefix(warnings, source)));
                    break;
                }

                case "xml":
                {
                    var path = Required(op.Path, "xml");
                    if (!archive.FileExists(path))
                        throw new Gta5PatchException($"「{source}」要编辑的 {archive.Name}\\{path} 不存在");
                    archive.WriteFile(path, Gta5XmlEditor.Apply(archive.ReadFile(path), op.Xml ?? [], Prefix(warnings, source)));
                    break;
                }

                case "archive":
                {
                    var path = Required(op.Path, "archive");
                    var nested = archive.OpenNested(path, op.CreateIfNotExist)
                        ?? throw new Gta5PatchException($"「{source}」要修改的 {archive.Name}\\{path} 不存在");
                    Apply(nested, op.Operations ?? [], payload, source, warnings);
                    archive.ReplaceNested(path, nested);
                    break;
                }

                case "dlcpack":
                {
                    var name = Required(op.DlcPack, "dlcpack");
                    if (!archive.FileExists(Gta5ArchivePaths.DlcListPath))
                        throw new Gta5PatchException($"「{source}」：{archive.Name} 里没有 {Gta5ArchivePaths.DlcListPath}，无法登记追加 DLC");
                    var xml = archive.ReadFile(Gta5ArchivePaths.DlcListPath);
                    var updated = Gta5DlcList.AddPack(xml, name);
                    if (!ReferenceEquals(updated, xml)) archive.WriteFile(Gta5ArchivePaths.DlcListPath, updated);
                    break;
                }

                default:
                    throw new Gta5PatchException($"「{source}」的补丁里有不认识的操作：{op.Kind}");
            }
        }

        private static byte[] ReadOrCreate(Rpf7Archive archive, string path, bool create, string source, bool isXml)
        {
            if (archive.FileExists(path)) return archive.ReadFile(path);
            if (!create) throw new Gta5PatchException($"「{source}」要编辑的 {archive.Name}\\{path} 不存在");
            return isXml ? Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"UTF-8\"?>") : [];
        }

        private static string Required(string? value, string kind)
            => string.IsNullOrWhiteSpace(value) ? throw new InvalidDataException($"{kind} 操作缺少必要参数") : value;

        private static ICollection<string> Prefix(ICollection<string> warnings, string source)
            => new PrefixedWarnings(warnings, $"「{source}」");

        private sealed class PrefixedWarnings(ICollection<string> inner, string prefix) : List<string>, ICollection<string>
        {
            void ICollection<string>.Add(string item) => inner.Add(prefix + item);
        }
    }
}
