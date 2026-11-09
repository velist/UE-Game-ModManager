using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace UEModManager.Services.Gta5.Rpf
{
    /// <summary>
    /// OIV 文本行命令（纯函数）。语义按 OIV 2.2 规范：
    /// <c>add</c> 追加到末尾；<c>insert</c> 在第一处匹配行之前 / 之后插入；<c>replace</c>、<c>delete</c> 作用于全部匹配行。
    /// 匹配不区分大小写，<c>Mask</c> 支持 <c>*</c>、<c>?</c> 通配（与 CodeWalkerProjects 的做法一致，未复制代码）。
    /// 保留原文件的换行符与 UTF-8 BOM。
    /// </summary>
    public static class Gta5TextEditor
    {
        public static byte[] Apply(byte[] original, IEnumerable<Gta5TextCommand> commands, ICollection<string> warnings)
        {
            var bom = original.Length >= 3 && original[0] == 0xEF && original[1] == 0xBB && original[2] == 0xBF;
            var text = Encoding.UTF8.GetString(original, bom ? 3 : 0, original.Length - (bom ? 3 : 0));
            var newline = text.Contains("\r\n") ? "\r\n" : "\n";
            var endsWithNewline = text.EndsWith('\n');
            var lines = text.Length == 0
                ? new List<string>()
                : text.Split(["\r\n", "\n"], StringSplitOptions.None).ToList();
            if (endsWithNewline && lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);

            foreach (var command in commands)
            {
                switch (command.Kind.ToLowerInvariant())
                {
                    case "add":
                        lines.Add(command.Value ?? string.Empty);
                        break;
                    case "insert":
                    {
                        var index = lines.FindIndex(l => Matches(l, command.Line, command.Condition));
                        if (index < 0)
                        {
                            warnings.Add($"文本里找不到插入位置：{command.Line}");
                            break;
                        }
                        var after = string.Equals(command.Where, "After", StringComparison.OrdinalIgnoreCase);
                        lines.Insert(after ? index + 1 : index, command.Value ?? string.Empty);
                        break;
                    }
                    case "replace":
                    {
                        var hit = false;
                        for (var i = 0; i < lines.Count; i++)
                        {
                            if (!Matches(lines[i], command.Line, command.Condition)) continue;
                            lines[i] = command.Value ?? string.Empty;
                            hit = true;
                        }
                        if (!hit) warnings.Add($"文本里找不到要替换的行：{command.Line}");
                        break;
                    }
                    case "delete":
                        if (lines.RemoveAll(l => Matches(l, command.Line, command.Condition)) == 0)
                            warnings.Add($"文本里找不到要删除的行：{command.Line}");
                        break;
                    default:
                        throw new InvalidDataException($"不支持的文本命令：{command.Kind}");
                }
            }

            var result = string.Join(newline, lines) + (endsWithNewline || lines.Count > 0 ? newline : string.Empty);
            var bytes = Encoding.UTF8.GetBytes(result);
            return bom ? [0xEF, 0xBB, 0xBF, .. bytes] : bytes;
        }

        public static bool Matches(string line, string? pattern, string? condition)
        {
            pattern ??= string.Empty;
            return (condition ?? "Equal").ToLowerInvariant() switch
            {
                "startwith" => line.TrimStart().StartsWith(pattern, StringComparison.OrdinalIgnoreCase),
                "mask" => Regex.IsMatch(line,
                    "^" + Regex.Escape(pattern).Replace(@"\*", ".*").Replace(@"\?", ".") + "$",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)),
                _ => string.Equals(line, pattern, StringComparison.OrdinalIgnoreCase),
            };
        }
    }

    /// <summary>
    /// OIV XML 命令（纯函数）：XPath 选择节点后 add（First/Last/Before/After）/ replace / remove。
    /// XPath 先精确匹配；匹配不到时把字符串相等比较改写成大小写不敏感再试一次 ——
    /// GTA 数据名是 joaat 哈希、大小写不敏感，不同版本大小写写法不一（CodeWalkerProjects 的做法，未复制代码）。
    /// </summary>
    public static class Gta5XmlEditor
    {
        private const string Upper = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";
        private const string Lower = "abcdefghijklmnopqrstuvwxyz";

        // 形如 .='x'、text()="x"、@name='x'、Name="x" 的字符串相等比较
        private static readonly Regex StringEquality = new(
            @"(?<lhs>\.|text\(\)|@?[A-Za-z_][\w\-\.:]*)\s*=\s*(?<q>['""])(?<value>.*?)\k<q>",
            RegexOptions.CultureInvariant);

        public static byte[] Apply(byte[] original, IEnumerable<Gta5XmlCommand> commands, ICollection<string> warnings)
        {
            var document = Load(original);

            foreach (var command in commands)
            {
                var nodes = Select(document, command.XPath);
                if (nodes.Count == 0)
                {
                    warnings.Add($"XML 里找不到节点：{command.XPath}");
                    continue;
                }

                switch (command.Kind.ToLowerInvariant())
                {
                    case "add":
                    {
                        var target = nodes[0];
                        var fragment = Fragment(document, command.Content);
                        var append = (command.Append ?? "Last").ToLowerInvariant();
                        switch (append)
                        {
                            case "first":
                                target.PrependChild(fragment);
                                break;
                            case "before":
                                target.ParentNode!.InsertBefore(fragment, target);
                                break;
                            case "after":
                                target.ParentNode!.InsertAfter(fragment, target);
                                break;
                            default:
                                target.AppendChild(fragment);
                                break;
                        }
                        break;
                    }
                    case "replace":
                        foreach (var node in nodes)
                            node.ParentNode!.ReplaceChild(Fragment(document, command.Content), node);
                        break;
                    case "remove":
                        foreach (var node in nodes)
                            node.ParentNode?.RemoveChild(node);
                        break;
                    default:
                        throw new InvalidDataException($"不支持的 XML 命令：{command.Kind}");
                }
            }

            return Save(document);
        }

        public static XmlDocument Load(byte[] bytes)
        {
            var document = new XmlDocument { PreserveWhitespace = false, XmlResolver = null };
            using var reader = XmlReader.Create(new MemoryStream(bytes), new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
            });
            document.Load(reader);
            return document;
        }

        public static byte[] Save(XmlDocument document)
        {
            using var output = new MemoryStream();
            using (var writer = XmlWriter.Create(output, new XmlWriterSettings
            {
                Indent = true,
                IndentChars = "\t",
                Encoding = new UTF8Encoding(false),
                NewLineChars = "\r\n",
            }))
            {
                document.Save(writer);
            }
            return output.ToArray();
        }

        /// <summary>按 XPath 选节点：先精确，再大小写不敏感。</summary>
        public static IReadOnlyList<XmlNode> Select(XmlDocument document, string xpath)
        {
            var exact = document.SelectNodes(xpath)?.Cast<XmlNode>().ToList() ?? [];
            if (exact.Count > 0) return exact;

            var tolerant = StringEquality.Replace(xpath, m =>
                $"translate({m.Groups["lhs"].Value},'{Upper}','{Lower}')={m.Groups["q"].Value}{m.Groups["value"].Value.ToLowerInvariant()}{m.Groups["q"].Value}");
            return tolerant == xpath ? exact : document.SelectNodes(tolerant)?.Cast<XmlNode>().ToList() ?? [];
        }

        private static XmlDocumentFragment Fragment(XmlDocument document, string? content)
        {
            var fragment = document.CreateDocumentFragment();
            fragment.InnerXml = content ?? string.Empty;
            return fragment;
        }
    }

    /// <summary>
    /// <c>common\data\dlclist.xml</c> 的条目合并（纯函数）。条目写成原版的 <c>dlcpacks:/名字/</c>；
    /// 比较时忽略大小写与 <c>\</c> / <c>/</c>。每个 MOD 只追加自己的项、已存在不重复，
    /// 禁用 MOD 就是不再追加它的项 —— 不会整份覆盖其他 MOD 或原版的项。
    /// </summary>
    public static class Gta5DlcList
    {
        public static string ItemFor(string packName) => $"dlcpacks:/{NormalizePackName(packName)}/";

        /// <summary>DLC 名规范化：小写、只留字母数字与下划线（dlcpacks 目录名就是它）。</summary>
        public static string NormalizePackName(string name)
        {
            var chars = (name ?? string.Empty).Trim().ToLowerInvariant()
                .Select(c => char.IsAsciiLetterOrDigit(c) || c == '_' ? c : '_').ToArray();
            var normalized = new string(chars).Trim('_');
            return normalized.Length == 0 ? "addon" : normalized;
        }

        /// <summary>条目里的 DLC 名（<c>dlcpacks:\Foo\</c> → <c>foo</c>），不是 dlcpacks 条目返回 null。</summary>
        public static string? PackNameOf(string item)
        {
            var value = item.Trim().Replace('\\', '/');
            const string prefix = "dlcpacks:/";
            if (!value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
            return value[prefix.Length..].Trim('/').ToLowerInvariant();
        }

        public static IReadOnlyList<string> ListPacks(byte[] xml)
        {
            var document = Gta5XmlEditor.Load(xml);
            return Paths(document).ChildNodes.Cast<XmlNode>()
                .Where(n => n.NodeType == XmlNodeType.Element)
                .Select(n => PackNameOf(n.InnerText))
                .Where(n => n != null)
                .Select(n => n!)
                .ToList();
        }

        /// <summary>追加 DLC（已存在就原样返回）。</summary>
        public static byte[] AddPack(byte[] xml, string packName)
        {
            var document = Gta5XmlEditor.Load(xml);
            var paths = Paths(document);
            var name = NormalizePackName(packName);
            var exists = paths.ChildNodes.Cast<XmlNode>()
                .Any(n => n.NodeType == XmlNodeType.Element && PackNameOf(n.InnerText) == name);
            if (exists) return xml;

            var item = document.CreateElement("Item");
            item.InnerText = ItemFor(name);
            paths.AppendChild(item);
            return Gta5XmlEditor.Save(document);
        }

        /// <summary>移除 DLC（不存在就原样返回）。</summary>
        public static byte[] RemovePack(byte[] xml, string packName)
        {
            var document = Gta5XmlEditor.Load(xml);
            var paths = Paths(document);
            var name = NormalizePackName(packName);
            var hits = paths.ChildNodes.Cast<XmlNode>()
                .Where(n => n.NodeType == XmlNodeType.Element && PackNameOf(n.InnerText) == name)
                .ToList();
            if (hits.Count == 0) return xml;
            foreach (var hit in hits) paths.RemoveChild(hit);
            return Gta5XmlEditor.Save(document);
        }

        private static XmlNode Paths(XmlDocument document)
            => document.SelectSingleNode("/SMandatoryPacksData/Paths")
               ?? throw new InvalidDataException("dlclist.xml 里没有 <SMandatoryPacksData><Paths> 节点");
    }
}
