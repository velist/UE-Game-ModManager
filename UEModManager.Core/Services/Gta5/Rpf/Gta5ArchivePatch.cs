using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace UEModManager.Services.Gta5.Rpf
{
    /// <summary>
    /// 一个 MOD 对一个游戏档案（如 <c>update\update.rpf</c>）的声明式修改。
    ///
    /// 导入时不直接改档案，而是把修改记成补丁；部署时把当前启用的全部补丁按加载顺序依次应用到
    /// 基底档案（原版副本），生成 <c>mods\</c> 里的那一份。禁用 = 少一个补丁重新生成，
    /// 档案内部条目不需要单独记账，也就不存在"装了一半"或"整份覆盖别人的修改"。
    /// 设计参考 Vortex game-gta5 的"把所有启用 MOD 的 OIV 操作合并成一份再执行"（GPL，未复制代码）。
    /// </summary>
    public sealed class Gta5ArchivePatch
    {
        public const int CurrentVersion = 1;

        public int Version { get; set; } = CurrentVersion;

        /// <summary>目标档案相对游戏根的原版路径，如 <c>update\update.rpf</c>（部署到 <c>mods\</c> 下的同名位置）。</summary>
        public string Archive { get; set; } = string.Empty;

        /// <summary>原版不存在时是否新建空档案。</summary>
        public bool CreateIfNotExist { get; set; }

        public List<Gta5PatchOperation> Operations { get; set; } = [];

        /// <summary>部署目标（相对游戏根）：<c>mods\</c> + 原版路径。</summary>
        [JsonIgnore]
        public string ModsTarget => Gta5ArchivePaths.ToModsPath(Archive);
    }

    /// <summary>补丁里的一条操作。</summary>
    public sealed class Gta5PatchOperation
    {
        /// <summary><c>add</c> / <c>delete</c> / <c>text</c> / <c>xml</c> / <c>archive</c> / <c>dlcpack</c>。</summary>
        public string Kind { get; set; } = string.Empty;

        /// <summary>档案内路径（<c>archive</c> 时是嵌套档案路径）。</summary>
        public string? Path { get; set; }

        /// <summary><c>add</c>：载荷编号（补丁包里 <c>payload/</c> 下的条目名）。</summary>
        public string? Payload { get; set; }

        public bool CreateIfNotExist { get; set; }

        public List<Gta5TextCommand>? Text { get; set; }

        public List<Gta5XmlCommand>? Xml { get; set; }

        /// <summary><c>archive</c>：嵌套档案里的操作。</summary>
        public List<Gta5PatchOperation>? Operations { get; set; }

        /// <summary><c>dlcpack</c>：往 <c>common\data\dlclist.xml</c> 追加的 DLC 名。</summary>
        public string? DlcPack { get; set; }

        public static Gta5PatchOperation Add(string path, string payload) => new() { Kind = "add", Path = path, Payload = payload };
        public static Gta5PatchOperation Delete(string path) => new() { Kind = "delete", Path = path };
        public static Gta5PatchOperation AddDlcPack(string name) => new() { Kind = "dlcpack", DlcPack = name };
    }

    /// <summary>OIV 文本行命令。</summary>
    public sealed class Gta5TextCommand
    {
        /// <summary><c>add</c> / <c>insert</c> / <c>replace</c> / <c>delete</c>。</summary>
        public string Kind { get; set; } = string.Empty;
        /// <summary><c>insert</c>：<c>Before</c> / <c>After</c>。</summary>
        public string? Where { get; set; }
        /// <summary>要匹配的行（<c>delete</c> 时就是命令内容本身）。</summary>
        public string? Line { get; set; }
        /// <summary><c>Equal</c> / <c>StartWith</c> / <c>Mask</c>。</summary>
        public string? Condition { get; set; }
        /// <summary>新行内容。</summary>
        public string? Value { get; set; }
    }

    /// <summary>OIV XML 命令。</summary>
    public sealed class Gta5XmlCommand
    {
        /// <summary><c>add</c> / <c>replace</c> / <c>remove</c>。</summary>
        public string Kind { get; set; } = string.Empty;
        /// <summary><c>add</c>：<c>First</c> / <c>Last</c>（默认）/ <c>Before</c> / <c>After</c>。</summary>
        public string? Append { get; set; }
        public string XPath { get; set; } = string.Empty;
        /// <summary>新节点（可多个）的 XML 文本。</summary>
        public string? Content { get; set; }
    }

    /// <summary>路径换算。</summary>
    public static class Gta5ArchivePaths
    {
        public const string ModsDirectory = "mods";
        public const string UpdateArchive = @"update\update.rpf";
        public const string DlcListPath = @"common\data\dlclist.xml";

        public static string Normalize(string path)
            => string.Join('\\', path.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries));

        /// <summary>原版路径 → <c>mods\</c> 下的路径（已在 mods 下的原样）。</summary>
        public static string ToModsPath(string gamePath)
        {
            var normalized = Normalize(gamePath);
            return normalized.StartsWith(ModsDirectory + "\\", StringComparison.OrdinalIgnoreCase)
                ? normalized
                : ModsDirectory + "\\" + normalized;
        }

        /// <summary><c>mods\</c> 下的路径 → 原版路径。</summary>
        public static string FromModsPath(string modsPath)
        {
            var normalized = Normalize(modsPath);
            return normalized.StartsWith(ModsDirectory + "\\", StringComparison.OrdinalIgnoreCase)
                ? normalized[(ModsDirectory.Length + 1)..]
                : normalized;
        }
    }

    /// <summary>
    /// 补丁包（<c>.gta5patch</c>）：zip，里面是 <c>recipe.json</c> 与 <c>payload/&lt;编号&gt;</c>。
    /// 作为 MOD 包的一个 Artifact 存进仓库，部署时由合成器读取。
    /// </summary>
    public static class Gta5PatchBundle
    {
        public const string Extension = ".gta5patch";
        private const string RecipeEntry = "recipe.json";
        private const string PayloadPrefix = "payload/";

        private static readonly JsonSerializerOptions Json = new()
        {
            WriteIndented = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        };

        public static bool IsBundlePath(string? path)
            => path != null && path.EndsWith(Extension, StringComparison.OrdinalIgnoreCase);

        /// <summary>写成补丁包字节。条目顺序固定，相同内容得到相同字节（便于内容去重）。</summary>
        public static byte[] Write(Gta5ArchivePatch patch, IReadOnlyDictionary<string, byte[]> payloads)
        {
            using var output = new MemoryStream();
            using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
            {
                AddEntry(zip, RecipeEntry, Encoding.UTF8.GetBytes(JsonSerializer.Serialize(patch, Json)));
                foreach (var (id, bytes) in payloads.OrderBy(p => p.Key, StringComparer.Ordinal))
                    AddEntry(zip, PayloadPrefix + id, bytes);
            }
            return output.ToArray();
        }

        private static void AddEntry(ZipArchive zip, string name, byte[] bytes)
        {
            var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
            entry.LastWriteTime = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
            using var stream = entry.Open();
            stream.Write(bytes);
        }

        /// <summary>读补丁包：返回补丁与按编号取载荷的函数。</summary>
        public static (Gta5ArchivePatch Patch, Func<string, byte[]> Payload) Read(byte[] bundle)
        {
            using var zip = new ZipArchive(new MemoryStream(bundle), ZipArchiveMode.Read);
            var recipe = zip.GetEntry(RecipeEntry) ?? throw new InvalidDataException("补丁包缺少 recipe.json");
            Gta5ArchivePatch patch;
            using (var reader = new StreamReader(recipe.Open(), Encoding.UTF8))
                patch = JsonSerializer.Deserialize<Gta5ArchivePatch>(reader.ReadToEnd(), Json)
                    ?? throw new InvalidDataException("补丁包的 recipe.json 为空");
            if (patch.Version > Gta5ArchivePatch.CurrentVersion)
                throw new InvalidDataException($"补丁包版本 {patch.Version} 比管理器新，请升级管理器");

            var payloads = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            foreach (var entry in zip.Entries.Where(e => e.FullName.StartsWith(PayloadPrefix, StringComparison.Ordinal)))
            {
                using var stream = entry.Open();
                using var buffer = new MemoryStream();
                stream.CopyTo(buffer);
                payloads[entry.FullName[PayloadPrefix.Length..]] = buffer.ToArray();
            }

            return (patch, id => payloads.TryGetValue(id, out var bytes)
                ? bytes
                : throw new InvalidDataException($"补丁包缺少载荷 {id}"));
        }
    }
}
