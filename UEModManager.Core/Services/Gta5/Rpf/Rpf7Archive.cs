/*
    Copyright(c) 2015 Neodymium

    Permission is hereby granted, free of charge, to any person obtaining a copy
    of this software and associated documentation files (the "Software"), to deal
    in the Software without restriction, including without limitation the rights
    to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
    copies of the Software, and to permit persons to whom the Software is
    furnished to do so, subject to the following conditions:

    The above copyright notice and this permission notice shall be included in
    all copies or substantial portions of the Software.

    THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
    IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
    FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
    AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
    LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
    OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN
    THE SOFTWARE.
*/

// RPF7 二进制布局移植自 RageLib（Neodymium146/gta-toolkit，RageLib.GTA5/Archives/RageArchive7.cs）：
// 头 / 目录条目 / 二进制条目 / 资源条目的字段与读写方式、资源大小 ≥0xFFFFFF 时的换算、
// 写 TOC 时每个目录的子项连续且按名字序排列、写回时把档案改为 OPEN（OpenIV 兼容）。
// 按上方 MIT 许可保留原版权声明，见仓库根目录 THIRD-PARTY-NOTICES.md。
// 改动：改为纯内存模型（读入整份字节 → 条目树 → 重新序列化），未改动的条目原样搬运存储字节
// （包括其 NG 加密），只有新写入的条目以 deflate、不加密方式存放，因此重建档案不需要加密能力。

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace UEModManager.Services.Gta5.Rpf
{
    /// <summary>RPF7 头里的加密类型。</summary>
    public enum Rpf7Encryption : uint
    {
        None = 0,
        /// <summary>"OPEN"：OpenIV 风格，TOC 不加密。</summary>
        Open = 0x4E45504F,
        Aes = 0x0FFFFFF9,
        Ng = 0x0FEFFFFF,
    }

    /// <summary>读加密档案却没有提取到密钥。</summary>
    public sealed class Rpf7KeysRequiredException(string message) : Exception(message);

    /// <summary>档案内的一个条目。</summary>
    public abstract class Rpf7Entry
    {
        public string Name { get; set; } = string.Empty;
    }

    /// <summary>目录。</summary>
    public sealed class Rpf7Directory : Rpf7Entry
    {
        public List<Rpf7Entry> Children { get; } = [];

        public Rpf7Entry? Child(string name)
            => Children.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>文件：二进制文件或资源文件（RSC7）。</summary>
    public sealed class Rpf7File : Rpf7Entry
    {
        /// <summary>档案里存放的原始字节（二进制：可能 deflate 压缩、可能加密；资源：含 16 字节头）。</summary>
        public byte[] Stored { get; set; } = [];

        public bool IsResource { get; set; }

        /// <summary>二进制：压缩后大小，0 表示未压缩。</summary>
        public uint CompressedSize { get; set; }

        /// <summary>二进制：原始大小。</summary>
        public uint UncompressedSize { get; set; }

        /// <summary>二进制：存储字节是否加密（按所在档案的加密方式 / 条目名选密钥）。</summary>
        public bool IsEncrypted { get; set; }

        public uint SystemFlags { get; set; }
        public uint GraphicsFlags { get; set; }
    }

    /// <summary>
    /// RPF7 档案（GTA5 的 .rpf）的内存模型：读入 → 增删改 → 写出 OPEN 档案。
    ///
    /// 写出永远是 OPEN（TOC 不加密），由 OpenIV.asi / OpenRPF.asi 从 mods 文件夹加载；
    /// 写出不需要任何密钥。读 NG / AES 档案需要运行时从玩家 exe 里提取的 <see cref="Gta5CryptoKeys"/>。
    /// </summary>
    public sealed class Rpf7Archive
    {
        public const uint Magic = 0x52504637;
        private const int BlockSize = 512;
        private const uint DirectoryMarker = 0x7FFFFF00;
        private const uint Max24 = 0xFFFFFF;

        private readonly Gta5CryptoKeys? _keys;

        private Rpf7Archive(string name, Rpf7Encryption encryption, Rpf7Directory root, Gta5CryptoKeys? keys)
        {
            Name = name;
            Encryption = encryption;
            Root = root;
            _keys = keys;
        }

        /// <summary>档案文件名（NG 密钥按它选，嵌套档案就是条目名）。</summary>
        public string Name { get; }

        /// <summary>读入时的加密方式；写出一律为 OPEN。</summary>
        public Rpf7Encryption Encryption { get; }

        public Rpf7Directory Root { get; }

        /// <summary>新建空档案。</summary>
        public static Rpf7Archive CreateEmpty(string name, Gta5CryptoKeys? keys = null)
            => new(name, Rpf7Encryption.Open, new Rpf7Directory(), keys);

        /// <summary>是否 RPF7 文件头。</summary>
        public static bool HasRpf7Header(ReadOnlySpan<byte> data)
            => data.Length >= 16 && BitConverter.ToUInt32(data) == Magic;

        /// <summary>从整份字节读入。</summary>
        /// <param name="data">档案全部字节。</param>
        /// <param name="name">档案文件名（如 <c>update.rpf</c>），NG 档案按它和总长度选密钥。</param>
        /// <param name="keys">加密材料；读 OPEN 档案可为 null。</param>
        public static Rpf7Archive Read(byte[] data, string name, Gta5CryptoKeys? keys)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            if (!HasRpf7Header(data)) throw new InvalidDataException($"{name} 不是 RPF7 档案");

            var entryCount = BitConverter.ToUInt32(data, 4);
            var namesLength = BitConverter.ToUInt32(data, 8);
            var encryption = (Rpf7Encryption)BitConverter.ToUInt32(data, 12);
            var tocEnd = 16L + entryCount * 16L + namesLength;
            if (entryCount == 0 || tocEnd > data.Length) throw new InvalidDataException($"{name} 的目录表已损坏");

            var entries = data.AsSpan(16, (int)entryCount * 16).ToArray();
            var names = data.AsSpan(16 + (int)entryCount * 16, (int)namesLength).ToArray();

            switch (encryption)
            {
                case Rpf7Encryption.None:
                case Rpf7Encryption.Open:
                    break;
                case Rpf7Encryption.Aes:
                    if (keys?.AesKey == null) throw new Rpf7KeysRequiredException($"{name} 是 AES 加密档案，需要从游戏程序里提取的密钥");
                    entries = Gta5Crypto.DecryptAes(entries, keys.AesKey);
                    names = Gta5Crypto.DecryptAes(names, keys.AesKey);
                    break;
                default:
                    if (keys == null) throw new Rpf7KeysRequiredException($"{name} 是 NG 加密档案，需要从游戏程序里提取的密钥");
                    var key = keys.SelectNgKey(name, (uint)data.Length);
                    entries = Gta5Crypto.DecryptNg(entries, key, keys.NgDecryptTables);
                    names = Gta5Crypto.DecryptNg(names, key, keys.NgDecryptTables);
                    break;
            }

            var raw = new List<(Rpf7Entry Entry, uint Index, uint Count)>((int)entryCount);
            for (var i = 0; i < entryCount; i++)
            {
                var e = entries.AsSpan(i * 16, 16);
                var type = BitConverter.ToUInt32(e[4..]);
                if (type == DirectoryMarker)
                {
                    var dir = new Rpf7Directory { Name = ReadName(names, BitConverter.ToUInt32(e)) };
                    raw.Add((dir, BitConverter.ToUInt32(e[8..]), BitConverter.ToUInt32(e[12..])));
                    continue;
                }

                var nameOffset = BitConverter.ToUInt16(e);
                var size = (uint)(e[2] | e[3] << 8 | e[4] << 16);
                var offset = (uint)(e[5] | e[6] << 8 | e[7] << 16);
                var file = new Rpf7File { Name = ReadName(names, nameOffset) };

                if ((type & 0x80000000) == 0)
                {
                    file.CompressedSize = size;
                    file.UncompressedSize = BitConverter.ToUInt32(e[8..]);
                    file.IsEncrypted = BitConverter.ToUInt32(e[12..]) switch
                    {
                        0 => false,
                        1 => true,
                        _ => throw new InvalidDataException($"{name} 里的文件条目已损坏"),
                    };
                    var length = size != 0 ? size : file.UncompressedSize;
                    file.Stored = Slice(data, offset, length, name);
                }
                else
                {
                    offset &= 0x7FFFFF;
                    file.IsResource = true;
                    file.SystemFlags = BitConverter.ToUInt32(e[8..]);
                    file.GraphicsFlags = BitConverter.ToUInt32(e[12..]);
                    if (size == Max24)
                    {
                        // 资源大小 ≥0xFFFFFF 时真实大小藏在数据头的第 2/5/7/14 字节
                        var head = Slice(data, offset, 16, name);
                        size = (uint)(head[7] | head[14] << 8 | head[5] << 16 | head[2] << 24);
                    }
                    file.Stored = Slice(data, offset, size, name);
                }

                raw.Add((file, 0, 0));
            }

            if (raw[0].Entry is not Rpf7Directory root) throw new InvalidDataException($"{name} 的根条目不是目录");
            var visited = new HashSet<int> { 0 };
            var stack = new Stack<int>();
            stack.Push(0);
            while (stack.Count > 0)
            {
                var index = stack.Pop();
                var (entry, first, count) = raw[index];
                var dir = (Rpf7Directory)entry;
                if (first + (long)count > raw.Count) throw new InvalidDataException($"{name} 的目录结构已损坏");
                for (var i = (int)first; i < first + count; i++)
                {
                    if (!visited.Add(i)) throw new InvalidDataException($"{name} 的目录结构有环");
                    dir.Children.Add(raw[i].Entry);
                    if (raw[i].Entry is Rpf7Directory) stack.Push(i);
                }
            }

            return new Rpf7Archive(name, encryption, root, keys);
        }

        private static string ReadName(byte[] names, uint offset)
        {
            if (offset >= names.Length) return string.Empty;
            var end = Array.IndexOf(names, (byte)0, (int)offset);
            if (end < 0) end = names.Length;
            return Encoding.ASCII.GetString(names, (int)offset, end - (int)offset);
        }

        private static byte[] Slice(byte[] data, uint block, uint length, string name)
        {
            var start = (long)block * BlockSize;
            if (start + length > data.Length) throw new InvalidDataException($"{name} 里的文件数据超出档案范围");
            return data.AsSpan((int)start, (int)length).ToArray();
        }

        // ─── 路径操作 ───

        private static string[] SplitPath(string path)
            => path.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);

        /// <summary>按路径（<c>\</c> 或 <c>/</c>，大小写不敏感）找条目。</summary>
        public Rpf7Entry? Find(string path)
        {
            Rpf7Entry current = Root;
            foreach (var part in SplitPath(path))
            {
                if (current is not Rpf7Directory dir) return null;
                var next = dir.Child(part);
                if (next == null) return null;
                current = next;
            }
            return current;
        }

        public bool FileExists(string path) => Find(path) is Rpf7File;

        /// <summary>全部文件的路径（<c>\</c> 分隔）。</summary>
        public IEnumerable<string> ListFiles()
        {
            var stack = new Stack<(Rpf7Directory Dir, string Prefix)>();
            stack.Push((Root, string.Empty));
            while (stack.Count > 0)
            {
                var (dir, prefix) = stack.Pop();
                foreach (var child in dir.Children)
                {
                    var path = prefix.Length == 0 ? child.Name : prefix + "\\" + child.Name;
                    if (child is Rpf7Directory sub) stack.Push((sub, path));
                    else yield return path;
                }
            }
        }

        /// <summary>读文件内容：二进制条目解密并解压；资源条目原样返回（含头）。</summary>
        public byte[] ReadFile(string path)
        {
            if (Find(path) is not Rpf7File file) throw new FileNotFoundException($"{Name} 里没有 {path}");
            return ReadFile(file);
        }

        public byte[] ReadFile(Rpf7File file)
        {
            if (file.IsResource) return (byte[])file.Stored.Clone();

            var bytes = file.Stored;
            if (file.IsEncrypted)
            {
                // OpenIV 改过的档案 TOC 是 OPEN，但没动过的条目仍是 NG 加密：不是 AES 就按 NG 解
                if (Encryption == Rpf7Encryption.Aes)
                {
                    if (_keys?.AesKey == null) throw new Rpf7KeysRequiredException($"{Name} 里的 {file.Name} 是加密的，需要从游戏程序里提取的密钥");
                    bytes = Gta5Crypto.DecryptAes(bytes, _keys.AesKey);
                }
                else
                {
                    if (_keys == null) throw new Rpf7KeysRequiredException($"{Name} 里的 {file.Name} 是加密的，需要从游戏程序里提取的密钥");
                    bytes = Gta5Crypto.DecryptNg(bytes, _keys.SelectNgKey(file.Name, file.UncompressedSize), _keys.NgDecryptTables);
                }
            }

            if (file.CompressedSize == 0) return file.IsEncrypted ? bytes : (byte[])bytes.Clone();

            using var input = new MemoryStream(bytes);
            using var inflate = new DeflateStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream((int)file.UncompressedSize);
            inflate.CopyTo(output);
            return output.ToArray();
        }

        /// <summary>
        /// 写入（新增或替换）文件，中间目录不存在就创建。以 <c>RSC7</c> 开头的内容作为资源条目原样存放，
        /// 其余作为二进制条目 deflate 压缩、不加密存放。
        /// </summary>
        public void WriteFile(string path, byte[] content)
        {
            if (content == null) throw new ArgumentNullException(nameof(content));
            var (dir, name) = EnsureParent(path);
            var file = new Rpf7File { Name = name };

            if (content.Length >= 16 && content[0] == (byte)'R' && content[1] == (byte)'S' && content[2] == (byte)'C' && content[3] == (byte)'7')
            {
                file.IsResource = true;
                file.SystemFlags = BitConverter.ToUInt32(content, 8);
                file.GraphicsFlags = BitConverter.ToUInt32(content, 12);
                file.Stored = (byte[])content.Clone();
            }
            else
            {
                StoreBinary(file, content, compress: !name.EndsWith(".rpf", StringComparison.OrdinalIgnoreCase));
            }

            Replace(dir, file);
        }

        private static void StoreBinary(Rpf7File file, byte[] content, bool compress)
        {
            file.IsResource = false;
            file.IsEncrypted = false;
            file.UncompressedSize = (uint)content.Length;
            if (compress && content.Length > 0)
            {
                using var output = new MemoryStream();
                using (var deflate = new DeflateStream(output, CompressionLevel.Optimal, leaveOpen: true))
                    deflate.Write(content);
                var compressed = output.ToArray();
                if (compressed.Length <= Max24 && compressed.Length < content.Length)
                {
                    file.Stored = compressed;
                    file.CompressedSize = (uint)compressed.Length;
                    return;
                }
            }
            file.Stored = (byte[])content.Clone();
            file.CompressedSize = 0;
        }

        /// <summary>删除文件或目录，不存在返回 false。</summary>
        public bool Delete(string path)
        {
            var parts = SplitPath(path);
            if (parts.Length == 0) return false;
            if (Find(string.Join('\\', parts[..^1])) is not Rpf7Directory dir) return false;
            var entry = dir.Child(parts[^1]);
            return entry != null && dir.Children.Remove(entry);
        }

        /// <summary>打开嵌套档案（档案里的 .rpf 条目）。不存在且 <paramref name="createIfNotExist"/> 时返回新的空档案。</summary>
        public Rpf7Archive? OpenNested(string path, bool createIfNotExist)
        {
            if (Find(path) is Rpf7File file)
                return Read(ReadFile(file), file.Name, _keys);
            return createIfNotExist ? CreateEmpty(SplitPath(path).LastOrDefault() ?? path, _keys) : null;
        }

        /// <summary>把改过的嵌套档案写回（未压缩、不加密的二进制条目）。</summary>
        public void ReplaceNested(string path, Rpf7Archive nested)
        {
            var (dir, name) = EnsureParent(path);
            var file = new Rpf7File { Name = name };
            StoreBinary(file, nested.Write(), compress: false);
            Replace(dir, file);
        }

        private (Rpf7Directory Dir, string Name) EnsureParent(string path)
        {
            var parts = SplitPath(path);
            if (parts.Length == 0) throw new ArgumentException("路径不能为空", nameof(path));
            var dir = Root;
            foreach (var part in parts[..^1])
            {
                var next = dir.Child(part);
                if (next is Rpf7File) throw new InvalidOperationException($"{Name} 里 {part} 是文件，不能作为目录");
                if (next is not Rpf7Directory sub)
                {
                    sub = new Rpf7Directory { Name = part.ToLowerInvariant() };
                    dir.Children.Add(sub);
                }
                dir = sub;
            }
            var existing = dir.Child(parts[^1]);
            if (existing is Rpf7Directory) throw new InvalidOperationException($"{Name} 里 {path} 是目录，不能作为文件");
            return (dir, existing?.Name ?? parts[^1].ToLowerInvariant());
        }

        private static void Replace(Rpf7Directory dir, Rpf7File file)
        {
            var existing = dir.Child(file.Name);
            if (existing != null) dir.Children.Remove(existing);
            dir.Children.Add(file);
        }

        // ─── 写出 ───

        /// <summary>序列化为 OPEN 档案。没改过的条目原样搬运存储字节（包括其加密）。</summary>
        public byte[] Write()
        {
            // 条目顺序：每个目录的子项连续、按名字序（RageLib RageArchive7.WriteHeader）
            var ordered = new List<Rpf7Entry> { Root };
            var ranges = new Dictionary<Rpf7Directory, (int First, int Count)>(ReferenceEqualityComparer.Instance);
            var stack = new Stack<Rpf7Directory>();
            stack.Push(Root);
            while (stack.Count > 0)
            {
                var dir = stack.Pop();
                var children = dir.Children.OrderBy(c => c.Name, StringComparer.Ordinal).ToList();
                ranges[dir] = (ordered.Count, children.Count);
                ordered.AddRange(children);
                foreach (var sub in children.OfType<Rpf7Directory>().Reverse()) stack.Push(sub);
            }

            // 名字表：根是空名，偏移 0；同名共用
            var nameOffsets = new Dictionary<string, uint>(StringComparer.Ordinal) { [string.Empty] = 0 };
            var names = new MemoryStream();
            names.WriteByte(0);
            foreach (var entry in ordered)
            {
                if (nameOffsets.ContainsKey(entry.Name)) continue;
                nameOffsets[entry.Name] = (uint)names.Length;
                var bytes = Encoding.ASCII.GetBytes(entry.Name);
                names.Write(bytes);
                names.WriteByte(0);
            }
            if (names.Length > ushort.MaxValue) throw new InvalidOperationException($"{Name} 的名字表超过 64 KB，无法写成 RPF7");
            while (names.Length % 16 != 0) names.WriteByte(0);
            var nameBytes = names.ToArray();

            var headerLength = 16 + ordered.Count * 16 + nameBytes.Length;
            long nextBlock = (headerLength + BlockSize - 1) / BlockSize;
            var offsets = new Dictionary<Rpf7File, uint>(ReferenceEqualityComparer.Instance);
            foreach (var file in ordered.OfType<Rpf7File>())
            {
                if (nextBlock > 0x7FFFFF) throw new InvalidOperationException($"{Name} 超过 RPF7 的大小上限");
                offsets[file] = (uint)nextBlock;
                nextBlock += (file.Stored.Length + BlockSize - 1) / BlockSize;
            }

            var output = new byte[nextBlock * BlockSize];
            var toc = output.AsSpan();
            BitConverter.TryWriteBytes(toc, Magic);
            BitConverter.TryWriteBytes(toc[4..], (uint)ordered.Count);
            BitConverter.TryWriteBytes(toc[8..], (uint)nameBytes.Length);
            BitConverter.TryWriteBytes(toc[12..], (uint)Rpf7Encryption.Open);

            for (var i = 0; i < ordered.Count; i++)
            {
                var e = toc.Slice(16 + i * 16, 16);
                switch (ordered[i])
                {
                    case Rpf7Directory dir:
                        var (first, count) = ranges[dir];
                        BitConverter.TryWriteBytes(e, nameOffsets[dir.Name]);
                        BitConverter.TryWriteBytes(e[4..], DirectoryMarker);
                        BitConverter.TryWriteBytes(e[8..], (uint)first);
                        BitConverter.TryWriteBytes(e[12..], (uint)count);
                        break;
                    case Rpf7File file:
                        var offset = offsets[file];
                        var stored = file.Stored;
                        uint size;
                        if (file.IsResource)
                        {
                            size = (uint)stored.Length;
                            if (size >= Max24)
                            {
                                stored = (byte[])stored.Clone();
                                stored[7] = (byte)size; stored[14] = (byte)(size >> 8);
                                stored[5] = (byte)(size >> 16); stored[2] = (byte)(size >> 24);
                                size = Max24;
                            }
                        }
                        else
                        {
                            size = file.CompressedSize;
                        }

                        BitConverter.TryWriteBytes(e, (ushort)nameOffsets[file.Name]);
                        e[2] = (byte)size; e[3] = (byte)(size >> 8); e[4] = (byte)(size >> 16);
                        e[5] = (byte)offset; e[6] = (byte)(offset >> 8);
                        e[7] = (byte)((offset >> 16) | (file.IsResource ? 0x80u : 0u));
                        if (file.IsResource)
                        {
                            BitConverter.TryWriteBytes(e[8..], file.SystemFlags);
                            BitConverter.TryWriteBytes(e[12..], file.GraphicsFlags);
                        }
                        else
                        {
                            BitConverter.TryWriteBytes(e[8..], file.UncompressedSize);
                            BitConverter.TryWriteBytes(e[12..], file.IsEncrypted ? 1u : 0u);
                        }

                        stored.CopyTo(output.AsSpan((int)(offset * (long)BlockSize)));
                        break;
                }
            }

            nameBytes.CopyTo(output.AsSpan(16 + ordered.Count * 16));
            return output;
        }
    }
}
