using System.IO.Compression;
using System.Text;
using UEModManager.Services.Gta5.Rpf;

namespace UEModManager.Core.Tests.Services.Gta5;

/// <summary>
/// RPF7 读写往返。测试数据全部自己构造，不依赖真实游戏文件。
/// NG 路径用一套"可逆"的合成密钥表验证（真实密钥只在运行时从玩家 exe 里提取，绝不进仓库）。
/// </summary>
public class Rpf7ArchiveTests
{
    private static byte[] Utf8(string s) => Encoding.UTF8.GetBytes(s);

    [Fact]
    public void 新建档案写入后读回_内容与结构一致()
    {
        var archive = Rpf7Archive.CreateEmpty("test.rpf");
        var big = Utf8(string.Concat(Enumerable.Repeat("<Item>dlcpacks:/mpbeach/</Item>\n", 2000)));
        archive.WriteFile(@"common\data\dlclist.xml", big);
        archive.WriteFile("readme.txt", Utf8("hello"));
        archive.WriteFile(@"x64\empty.bin", []);
        var resource = new byte[64];
        Utf8("RSC7").CopyTo(resource, 0);
        BitConverter.GetBytes(0x12345678u).CopyTo(resource, 8);
        BitConverter.GetBytes(0x9ABCDEF0u).CopyTo(resource, 12);
        archive.WriteFile(@"x64\models\adder.yft", resource);

        var bytes = archive.Write();
        Assert.Equal(0, bytes.Length % 512);
        Assert.Equal((uint)Rpf7Encryption.Open, BitConverter.ToUInt32(bytes, 12));

        var read = Rpf7Archive.Read(bytes, "test.rpf", null);
        Assert.Equal(big, read.ReadFile("common/data/dlclist.xml"));
        Assert.Equal(Utf8("hello"), read.ReadFile("README.TXT"));
        Assert.Empty(read.ReadFile(@"x64\empty.bin"));
        var res = Assert.IsType<Rpf7File>(read.Find(@"x64\models\adder.yft"));
        Assert.True(res.IsResource);
        Assert.Equal(0x12345678u, res.SystemFlags);
        Assert.Equal(0x9ABCDEF0u, res.GraphicsFlags);
        Assert.Equal(resource, read.ReadFile(res));

        // 大文本被 deflate 压缩存放
        var xml = Assert.IsType<Rpf7File>(read.Find(@"common\data\dlclist.xml"));
        Assert.True(xml.CompressedSize > 0 && xml.CompressedSize < xml.UncompressedSize);

        Assert.Equal(
            [@"common\data\dlclist.xml", "readme.txt", @"x64\empty.bin", @"x64\models\adder.yft"],
            read.ListFiles().Order(StringComparer.OrdinalIgnoreCase));

        // 再写一遍字节完全相同（确定性）
        Assert.Equal(bytes, read.Write());
    }

    [Fact]
    public void 替换与删除_目录子项按名字排序()
    {
        var archive = Rpf7Archive.CreateEmpty("a.rpf");
        archive.WriteFile("b.txt", Utf8("1"));
        archive.WriteFile("a.txt", Utf8("2"));
        archive.WriteFile("B.TXT", Utf8("3"));
        Assert.True(archive.Delete("a.txt"));
        Assert.False(archive.Delete("missing.txt"));

        var read = Rpf7Archive.Read(archive.Write(), "a.rpf", null);
        Assert.Equal(Utf8("3"), read.ReadFile("b.txt"));
        Assert.Null(read.Find("a.txt"));

        var sorted = Rpf7Archive.CreateEmpty("s.rpf");
        foreach (var name in new[] { "z.txt", "m.txt", "a.txt" }) sorted.WriteFile(name, Utf8(name));
        var reread = Rpf7Archive.Read(sorted.Write(), "s.rpf", null);
        Assert.Equal(["a.txt", "m.txt", "z.txt"], reread.Root.Children.Select(c => c.Name));
    }

    [Fact]
    public void 嵌套档案_打开修改写回()
    {
        var outer = Rpf7Archive.CreateEmpty("update.rpf");
        var inner = outer.OpenNested(@"x64\dlcpacks\test\dlc.rpf", createIfNotExist: true)!;
        inner.WriteFile(@"content.xml", Utf8("<CDataFileMgr__ContentsOfDataFileXml/>"));
        outer.ReplaceNested(@"x64\dlcpacks\test\dlc.rpf", inner);

        var read = Rpf7Archive.Read(outer.Write(), "update.rpf", null);
        var nestedEntry = Assert.IsType<Rpf7File>(read.Find(@"x64\dlcpacks\test\dlc.rpf"));
        Assert.Equal(0u, nestedEntry.CompressedSize); // 嵌套档案未压缩存放
        var nested = read.OpenNested(@"x64\dlcpacks\test\dlc.rpf", createIfNotExist: false)!;
        Assert.Equal("<CDataFileMgr__ContentsOfDataFileXml/>", Encoding.UTF8.GetString(nested.ReadFile("content.xml")));
        Assert.Null(read.OpenNested("missing.rpf", createIfNotExist: false));
    }

    [Fact]
    public void 不是RPF7时报错()
    {
        Assert.Throws<InvalidDataException>(() => Rpf7Archive.Read(new byte[64], "x.rpf", null));
    }

    // ─── NG 加密路径（合成密钥） ───

    [Fact]
    public void OpenIV风格档案_TOC不加密但旧条目仍是NG加密_用密钥读出()
    {
        var keys = SyntheticNg.Keys();
        var content = Utf8("<SMandatoryPacksData><Paths><Item>dlcpacks:/mpbeach/</Item></Paths></SMandatoryPacksData>");
        var archive = Rpf7Archive.CreateEmpty("update.rpf", keys);
        archive.Root.Children.Add(SyntheticNg.EncryptedEntry(keys, "dlclist.xml", content));

        var bytes = archive.Write();
        var read = Rpf7Archive.Read(bytes, "update.rpf", keys);
        Assert.Equal(content, read.ReadFile("dlclist.xml"));

        // 没有密钥时明确报"需要密钥"，而不是读出乱码
        var noKeys = Rpf7Archive.Read(bytes, "update.rpf", null);
        Assert.Throws<Rpf7KeysRequiredException>(() => noKeys.ReadFile("dlclist.xml"));

        // 原样搬运：再写一遍，加密条目字节不变、仍然可读
        var rewritten = Rpf7Archive.Read(read.Write(), "update.rpf", keys);
        Assert.Equal(content, rewritten.ReadFile("dlclist.xml"));
        Assert.True(Assert.IsType<Rpf7File>(rewritten.Find("dlclist.xml")).IsEncrypted);
    }

    [Fact]
    public void NG加密TOC_按档案名与长度选密钥解开()
    {
        var keys = SyntheticNg.Keys();
        var plain = Rpf7Archive.CreateEmpty("update.rpf");
        plain.WriteFile(@"common\data\dlclist.xml", Utf8("<x/>"));
        var bytes = SyntheticNg.EncryptToc(plain.Write(), "update.rpf", keys);
        Assert.Equal((uint)Rpf7Encryption.Ng, BitConverter.ToUInt32(bytes, 12));

        var read = Rpf7Archive.Read(bytes, "update.rpf", keys);
        Assert.Equal(Rpf7Encryption.Ng, read.Encryption);
        Assert.Equal(Utf8("<x/>"), read.ReadFile(@"common\data\dlclist.xml"));

        Assert.Throws<Rpf7KeysRequiredException>(() => Rpf7Archive.Read(bytes, "update.rpf", null));

        // 写回一律 OPEN，不需要加密能力
        var reopened = Rpf7Archive.Read(read.Write(), "update.rpf", null);
        Assert.Equal(Rpf7Encryption.Open, reopened.Encryption);
        Assert.Equal(Utf8("<x/>"), reopened.ReadFile(@"common\data\dlclist.xml"));
    }

    [Fact]
    public void NG解密_尾部不足16字节原样保留()
    {
        var keys = SyntheticNg.Keys();
        var key = keys.SelectNgKey("a.xml", 21);
        var data = Enumerable.Range(0, 21).Select(i => (byte)i).ToArray();
        var encrypted = SyntheticNg.Encrypt(data, key);
        Assert.Equal(data[16..], encrypted[16..]);
        Assert.Equal(data, Gta5Crypto.DecryptNg(encrypted, key, keys.NgDecryptTables));
    }

    [Fact]
    public void 指纹搜索在随机数据里找不到任何材料()
    {
        var random = new byte[3 << 20];
        new Random(1).NextBytes(random);
        var result = Gta5KeyExtractor.Extract(random);
        Assert.Null(result.Keys);
        Assert.NotEmpty(result.Missing);
    }

    [Fact]
    public void 可选_读本机真实update_rpf()
    {
        // 设置 GTA5_REAL_RPF_TEST=<游戏目录> 时才运行：从玩家 exe 里提取密钥，读原版 update.rpf 的 dlclist.xml
        var gameRoot = Environment.GetEnvironmentVariable("GTA5_REAL_RPF_TEST");
        if (string.IsNullOrWhiteSpace(gameRoot)) return;

        var exe = new[] { "GTA5.exe", "GTA5_Enhanced.exe" }.Select(n => Path.Combine(gameRoot, n)).First(File.Exists);
        var extracted = Gta5KeyExtractor.Extract(File.ReadAllBytes(exe));
        Assert.True(extracted.Keys != null, "没能从 exe 提取：" + string.Join("、", extracted.Missing));

        var archive = Rpf7Archive.Read(File.ReadAllBytes(Path.Combine(gameRoot, "update", "update.rpf")), "update.rpf", extracted.Keys);
        var packs = Gta5DlcList.ListPacks(archive.ReadFile(Gta5ArchivePaths.DlcListPath));
        Assert.Contains("mpbeach", packs);
    }
}

/// <summary>
/// 测试用的合成 NG 材料：每张表把输入字节原样放到输出字的固定位置，于是每一轮都是"字节置换 + 异或子密钥"，
/// 可以写出逆运算来构造密文。只用于验证解密管线（选密钥、TOC/条目解密、尾部处理），与真实密钥无关。
/// </summary>
internal static class SyntheticNg
{
    private static readonly int[] RoundBPermutation = [0, 13, 10, 7, 4, 1, 14, 11, 8, 5, 2, 15, 12, 9, 6, 3];

    public static Gta5CryptoKeys Keys()
    {
        var random = new Random(42);
        var ngKeys = Enumerable.Range(0, 101).Select(_ =>
        {
            var k = new byte[272];
            random.NextBytes(k);
            return k;
        }).ToArray();

        var tables = new uint[17][][];
        for (var round = 0; round < 17; round++)
        {
            tables[round] = new uint[16][];
            for (var j = 0; j < 16; j++)
            {
                tables[round][j] = new uint[256];
                for (var b = 0; b < 256; b++) tables[round][j][b] = (uint)b << (8 * (j % 4));
            }
        }

        var lut = Enumerable.Range(0, 256).Select(i => (byte)((i * 7 + 3) & 0xFF)).ToArray();
        return new Gta5CryptoKeys(null, ngKeys, tables, lut);
    }

    public static byte[] Encrypt(byte[] plain, byte[] key)
    {
        var result = (byte[])plain.Clone();
        for (var block = 0; block < plain.Length / 16; block++)
        {
            var b = plain.AsSpan(block * 16, 16).ToArray();
            b = Xor(b, key, 16);                     // 撤销第 17 轮（A）
            for (var round = 15; round >= 2; round--) // 撤销第 3–16 轮（B）
            {
                var x = Xor(b, key, round);
                var y = new byte[16];
                for (var i = 0; i < 16; i++) y[RoundBPermutation[i]] = x[i];
                b = y;
            }
            b = Xor(b, key, 1);                      // 撤销第 2 轮（A）
            b = Xor(b, key, 0);                      // 撤销第 1 轮（A）
            b.CopyTo(result, block * 16);
        }
        return result;
    }

    private static byte[] Xor(byte[] data, byte[] key, int round)
    {
        var r = new byte[16];
        for (var i = 0; i < 16; i++) r[i] = (byte)(data[i] ^ key[round * 16 + i]);
        return r;
    }

    public static Rpf7File EncryptedEntry(Gta5CryptoKeys keys, string name, byte[] content)
    {
        using var output = new MemoryStream();
        using (var deflate = new DeflateStream(output, CompressionLevel.Optimal, leaveOpen: true)) deflate.Write(content);
        var compressed = output.ToArray();
        return new Rpf7File
        {
            Name = name,
            CompressedSize = (uint)compressed.Length,
            UncompressedSize = (uint)content.Length,
            IsEncrypted = true,
            Stored = Encrypt(compressed, keys.SelectNgKey(name, (uint)content.Length)),
        };
    }

    public static byte[] EncryptToc(byte[] openArchive, string name, Gta5CryptoKeys keys)
    {
        var bytes = (byte[])openArchive.Clone();
        var entries = BitConverter.ToInt32(bytes, 4) * 16;
        var names = BitConverter.ToInt32(bytes, 8);
        var key = keys.SelectNgKey(name, (uint)bytes.Length);
        Encrypt(bytes.AsSpan(16, entries).ToArray(), key).CopyTo(bytes, 16);
        Encrypt(bytes.AsSpan(16 + entries, names).ToArray(), key).CopyTo(bytes, 16 + entries);
        BitConverter.GetBytes((uint)Rpf7Encryption.Ng).CopyTo(bytes, 12);
        return bytes;
    }
}
