using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace UEModManager.Services.Gta5.Rpf
{
    /// <summary>OIV 里档案外的一个文件：<see cref="Target"/> 已重定向（相对游戏根）。</summary>
    public sealed record OivLooseFile(string Source, string Target);

    /// <summary>
    /// 解析结果。<see cref="Errors"/> 非空时整包拒收（不装一半）。
    /// 档案内的修改按目标档案汇总成 <see cref="Patches"/>，载荷编号就是 <c>content/</c> 下的 source 路径。
    /// </summary>
    public sealed record OivInstallPlan(
        string Name,
        string? Version,
        IReadOnlyList<OivLooseFile> Files,
        IReadOnlyList<Gta5ArchivePatch> Patches,
        IReadOnlyList<string> Errors)
    {
        public bool IsValid => Errors.Count == 0;
    }

    /// <summary>
    /// OpenIV Package（OIV 2.x）解析器：按 OpenIV-Team/OpenIV-PackageFormat 2.2 规范实现（规范无代码可复制）。
    ///
    /// 原版文件一个字节都不改：
    /// <list type="bullet">
    /// <item>档案操作的目标一律是 <c>mods\&lt;档案路径&gt;</c>，由合成器从原版副本重新生成；</item>
    /// <item>档案外的 <c>add</c>：游戏数据写到 <c>mods\&lt;路径&gt;</c>；<c>.asi</c> / <c>.dll</c> / 脚本这类插件文件
    /// 按原路径放游戏根（mods 里不会被加载，属于新增文件，部署层会备份 / 还原被覆盖的文件）；</item>
    /// <item>做不到的命令整包拒收并说明原因：<c>pso</c>、档案外的 <c>delete</c> / <c>text</c> / <c>xml</c>、
    /// 非 RPF7 档案、第一代 1.x 包、目标不是 GTA5。</item>
    /// </list>
    /// </summary>
    public static class OivPackageParser
    {
        public const string AssemblyFileName = "assembly.xml";
        public const string ContentDirectory = "content";

        public static OivInstallPlan Parse(string assemblyXml, Func<string, bool> sourceExists)
        {
            if (sourceExists == null) throw new ArgumentNullException(nameof(sourceExists));
            var errors = new List<string>();
            XDocument document;
            try
            {
                document = XDocument.Parse(assemblyXml, LoadOptions.None);
            }
            catch (XmlException ex)
            {
                return Fail($"assembly.xml 不是有效的 XML：{ex.Message}");
            }

            var package = document.Root;
            if (package == null || !Is(package, "package")) return Fail("assembly.xml 的根节点不是 <package>");

            var version = Attr(package, "version");
            if (version == null || !version.StartsWith("2.", StringComparison.Ordinal))
                errors.Add($"只支持第二代 OIV（2.x），这个包的版本是 {version ?? "未标注"}");
            var target = Attr(package, "target");
            if (!string.Equals(target, "Five", StringComparison.OrdinalIgnoreCase))
                errors.Add($"这个 OIV 包不是给 GTA5 的（target={target ?? "未标注"}）");

            var metadata = Child(package, "metadata");
            var name = Child(metadata, "name")?.Value.Trim();
            var versionNode = Child(metadata, "version");
            var modVersion = versionNode == null
                ? null
                : string.Join('.', new[] { Child(versionNode, "major")?.Value, Child(versionNode, "minor")?.Value }
                    .Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v!.Trim()));

            var content = Child(package, "content");
            if (content == null) errors.Add("assembly.xml 里没有 <content>");

            var files = new List<OivLooseFile>();
            var patches = new List<Gta5ArchivePatch>();
            if (content != null)
            {
                foreach (var element in content.Elements())
                {
                    switch (element.Name.LocalName.ToLowerInvariant())
                    {
                        case "add":
                        {
                            var source = Source(element, sourceExists, errors);
                            var path = Text(element);
                            if (source == null || path == null) break;
                            files.Add(new OivLooseFile(source, RedirectLoose(path)));
                            break;
                        }
                        case "archive":
                        {
                            var (archivePath, create) = ArchiveAttributes(element, errors);
                            if (archivePath == null) break;
                            var patch = patches.FirstOrDefault(p => string.Equals(p.Archive, archivePath, StringComparison.OrdinalIgnoreCase));
                            if (patch == null)
                            {
                                patch = new Gta5ArchivePatch { Archive = archivePath, CreateIfNotExist = create };
                                patches.Add(patch);
                            }
                            patch.CreateIfNotExist |= create;
                            patch.Operations.AddRange(ParseArchiveBody(element, sourceExists, errors));
                            break;
                        }
                        case "defragmentation":
                            break; // 我们每次都整体重建档案，碎片整理天然满足
                        case "delete":
                            errors.Add($"包要删除游戏文件 {Text(element)}：管理器不会删除或改动任何原版文件");
                            break;
                        case "text":
                        case "xml":
                            errors.Add($"包要直接编辑游戏目录里的 {Attr(element, "path")}（不在档案里）：这一期只支持编辑档案内的文件");
                            break;
                        case "pso":
                            errors.Add($"包要编辑 PSO 二进制元数据 {Attr(element, "path")}：这一期还不支持 PSO 编辑");
                            break;
                        default:
                            errors.Add($"assembly.xml 里有不认识的命令 <{element.Name.LocalName}>");
                            break;
                    }
                }
            }

            if (files.Count == 0 && patches.Count == 0 && errors.Count == 0)
                errors.Add("这个 OIV 包里没有任何安装内容");

            return new OivInstallPlan(string.IsNullOrWhiteSpace(name) ? "OIV" : name!, string.IsNullOrEmpty(modVersion) ? null : modVersion,
                files, patches, errors);

            OivInstallPlan Fail(string message) => new("OIV", null, [], [], [message]);
        }

        private static List<Gta5PatchOperation> ParseArchiveBody(XElement archive, Func<string, bool> sourceExists, List<string> errors)
        {
            var operations = new List<Gta5PatchOperation>();
            foreach (var element in archive.Elements())
            {
                switch (element.Name.LocalName.ToLowerInvariant())
                {
                    case "add":
                    {
                        var source = Source(element, sourceExists, errors);
                        var path = Text(element);
                        if (source != null && path != null) operations.Add(Gta5PatchOperation.Add(path, source));
                        break;
                    }
                    case "delete":
                    {
                        var path = Text(element);
                        if (path != null) operations.Add(Gta5PatchOperation.Delete(path));
                        else errors.Add("<delete> 缺少路径");
                        break;
                    }
                    case "archive":
                    {
                        var (path, create) = ArchiveAttributes(element, errors);
                        if (path == null) break;
                        operations.Add(new Gta5PatchOperation
                        {
                            Kind = "archive", Path = path, CreateIfNotExist = create,
                            Operations = ParseArchiveBody(element, sourceExists, errors),
                        });
                        break;
                    }
                    case "text":
                        operations.Add(new Gta5PatchOperation
                        {
                            Kind = "text", Path = RequiredAttr(element, "path", errors),
                            CreateIfNotExist = Bool(Attr(element, "createIfNotExist")),
                            Text = ParseTextCommands(element, errors),
                        });
                        break;
                    case "xml":
                        operations.Add(new Gta5PatchOperation
                        {
                            Kind = "xml", Path = RequiredAttr(element, "path", errors),
                            Xml = ParseXmlCommands(element, errors),
                        });
                        break;
                    case "defragmentation":
                        break;
                    case "pso":
                        errors.Add($"包要编辑 PSO 二进制元数据 {Attr(element, "path")}：这一期还不支持 PSO 编辑");
                        break;
                    default:
                        errors.Add($"<archive> 里有不认识的命令 <{element.Name.LocalName}>");
                        break;
                }
            }
            return operations;
        }

        private static List<Gta5TextCommand> ParseTextCommands(XElement text, List<string> errors)
        {
            var commands = new List<Gta5TextCommand>();
            foreach (var element in text.Elements())
            {
                var kind = element.Name.LocalName.ToLowerInvariant();
                switch (kind)
                {
                    case "add":
                        commands.Add(new Gta5TextCommand { Kind = kind, Value = element.Value });
                        break;
                    case "insert":
                        var where = Attr(element, "where");
                        if (!string.Equals(where, "Before", StringComparison.OrdinalIgnoreCase)
                            && !string.Equals(where, "After", StringComparison.OrdinalIgnoreCase))
                            errors.Add($"<insert> 的 where 只能是 Before / After，这里是 {where ?? "空"}");
                        commands.Add(new Gta5TextCommand
                        {
                            Kind = kind, Where = where, Line = Attr(element, "line"),
                            Condition = Condition(element, errors), Value = element.Value,
                        });
                        break;
                    case "replace":
                        commands.Add(new Gta5TextCommand
                        {
                            Kind = kind, Line = Attr(element, "line"), Condition = Condition(element, errors), Value = element.Value,
                        });
                        break;
                    case "delete":
                        commands.Add(new Gta5TextCommand { Kind = kind, Line = element.Value, Condition = Condition(element, errors) });
                        break;
                    default:
                        errors.Add($"<text> 里有不认识的命令 <{element.Name.LocalName}>");
                        break;
                }
            }
            return commands;
        }

        private static List<Gta5XmlCommand> ParseXmlCommands(XElement xml, List<string> errors)
        {
            var commands = new List<Gta5XmlCommand>();
            foreach (var element in xml.Elements())
            {
                var kind = element.Name.LocalName.ToLowerInvariant();
                if (kind is not ("add" or "replace" or "remove"))
                {
                    errors.Add($"<xml> 里有不认识的命令 <{element.Name.LocalName}>");
                    continue;
                }

                var xpath = RequiredAttr(element, "xpath", errors) ?? string.Empty;
                var append = Attr(element, "append");
                if (kind == "add" && append != null
                    && !new[] { "First", "Last", "Before", "After" }.Contains(append, StringComparer.OrdinalIgnoreCase))
                    errors.Add($"<add> 的 append 只能是 First / Last / Before / After，这里是 {append}");

                commands.Add(new Gta5XmlCommand
                {
                    Kind = kind,
                    Append = append,
                    XPath = xpath,
                    Content = kind == "remove" ? null : string.Concat(element.Nodes().Select(n => n.ToString(SaveOptions.DisableFormatting))),
                });
            }
            return commands;
        }

        private static string? Condition(XElement element, List<string> errors)
        {
            var condition = Attr(element, "condition") ?? "Equal";
            if (!new[] { "Equal", "StartWith", "Mask" }.Contains(condition, StringComparer.OrdinalIgnoreCase))
                errors.Add($"文本命令的 condition 只能是 Equal / StartWith / Mask，这里是 {condition}");
            return condition;
        }

        private static (string? Path, bool Create) ArchiveAttributes(XElement element, List<string> errors)
        {
            var path = RequiredAttr(element, "path", errors);
            var type = Attr(element, "type");
            if (!string.Equals(type, "RPF7", StringComparison.OrdinalIgnoreCase))
            {
                errors.Add($"档案 {path} 的类型是 {type ?? "未标注"}，GTA5 只支持 RPF7");
                return (null, false);
            }
            return (path == null ? null : Gta5ArchivePaths.Normalize(path), Bool(Attr(element, "createIfNotExist")));
        }

        /// <summary>
        /// 档案外 add 的落点：游戏数据（.rpf，或 x64 / update / common 下的文件）进 mods\，由 OpenIV.asi / OpenRPF.asi
        /// 重定向读取；其余（.asi、.dll、它们的 .ini、scripts\ 里的脚本）是新增的插件文件，mods\ 里不会被加载，按原路径放游戏根。
        /// </summary>
        public static string RedirectLoose(string gamePath)
        {
            var normalized = Gta5ArchivePaths.Normalize(gamePath);
            var top = normalized.Split('\\')[0];
            var isGameData = Path.GetExtension(normalized).Equals(".rpf", StringComparison.OrdinalIgnoreCase)
                || (normalized.Contains('\\') && GameDataDirectories.Contains(top));
            return isGameData ? Gta5ArchivePaths.ToModsPath(normalized) : normalized;
        }

        private static readonly HashSet<string> GameDataDirectories = new(StringComparer.OrdinalIgnoreCase)
        {
            "x64", "update", "common", "platform", Gta5ArchivePaths.ModsDirectory,
        };

        private static string? Source(XElement element, Func<string, bool> sourceExists, List<string> errors)
        {
            var source = Attr(element, "source");
            if (string.IsNullOrWhiteSpace(source))
            {
                errors.Add("<add> 缺少 source 属性");
                return null;
            }
            var normalized = string.Join('/', source.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries));
            if (normalized.Split('/').Any(p => p == ".."))
            {
                errors.Add($"<add> 的 source 不安全：{source}");
                return null;
            }
            if (!sourceExists(normalized))
            {
                errors.Add($"包里缺少文件 content/{normalized}");
                return null;
            }
            return normalized;
        }

        private static string? Text(XElement element)
        {
            var value = element.Value.Trim();
            if (value.Length == 0) return null;
            var normalized = Gta5ArchivePaths.Normalize(value);
            return normalized.Split('\\').Any(p => p == "..") || Path.IsPathRooted(value) ? null : normalized;
        }

        private static bool Is(XElement element, string name) => string.Equals(element.Name.LocalName, name, StringComparison.OrdinalIgnoreCase);

        private static XElement? Child(XElement? parent, string name)
            => parent?.Elements().FirstOrDefault(e => Is(e, name));

        private static string? Attr(XElement element, string name)
            => element.Attributes().FirstOrDefault(a => string.Equals(a.Name.LocalName, name, StringComparison.OrdinalIgnoreCase))?.Value;

        private static string? RequiredAttr(XElement element, string name, List<string> errors)
        {
            var value = Attr(element, name);
            if (string.IsNullOrWhiteSpace(value)) errors.Add($"<{element.Name.LocalName}> 缺少 {name} 属性");
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }

        private static bool Bool(string? value) => string.Equals(value, "True", StringComparison.OrdinalIgnoreCase);
    }
}
