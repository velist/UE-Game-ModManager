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

// 移植自 RageLib（Neodymium146/gta-toolkit）：
//   RageLib.GTA5/Cryptography/GTA5Encryption.cs（NG 解密轮函数）
//   RageLib.GTA5/Cryptography/GTA5Hash.cs（文件名哈希）
//   RageLib/Cryptography/AesEncryption.cs（AES-256 ECB，尾部不足 16 字节原样）
//   RageLib/Helpers/HashSearch.cs + GTA5Constants.Generate（按 SHA1 指纹在 exe 里找加密材料）
//   RageLib.GTA5/ArchiveWrappers/RageArchiveWrapper7.cs（NG 密钥选取 (hash + length + 61) % 101）
// 按上方 MIT 许可保留原版权声明，见仓库根目录 THIRD-PARTY-NOTICES.md。
// 改动：去掉全局静态密钥（改为显式传入的 Gta5CryptoKeys 实例），去掉把密钥写盘 / 读盘的代码，
// 指纹搜索改为 8 字节对齐（与 CodeWalker 的实测做法一致）并只做一遍扫描。

using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace UEModManager.Services.Gta5.Rpf
{
    /// <summary>
    /// 从玩家本机游戏 exe 里提取出的加密材料。只存在于内存，绝不写盘、不打包、不进日志。
    /// </summary>
    public sealed class Gta5CryptoKeys
    {
        /// <summary>NG 密钥数量。</summary>
        public const int NgKeyCount = 101;

        /// <param name="aesKey">AES-256 密钥（32 字节），可为 null（只有 AES 档案才需要）。</param>
        /// <param name="ngKeys">101 把 NG 密钥，每把 272 字节（17 轮 × 16 字节）。</param>
        /// <param name="ngDecryptTables">NG 解密表 [17 轮][16][256]。</param>
        /// <param name="hashLut">文件名哈希查找表（256 字节）。</param>
        public Gta5CryptoKeys(byte[]? aesKey, byte[][] ngKeys, uint[][][] ngDecryptTables, byte[] hashLut)
        {
            if (ngKeys is not { Length: NgKeyCount } || ngKeys.Any(k => k is not { Length: 272 }))
                throw new ArgumentException("NG 密钥必须是 101 把、每把 272 字节", nameof(ngKeys));
            if (ngDecryptTables is not { Length: 17 } || ngDecryptTables.Any(r => r is not { Length: 16 } || r.Any(t => t is not { Length: 256 })))
                throw new ArgumentException("NG 解密表必须是 17×16×256", nameof(ngDecryptTables));
            if (hashLut is not { Length: 256 }) throw new ArgumentException("哈希查找表必须是 256 字节", nameof(hashLut));
            if (aesKey != null && aesKey.Length != 32) throw new ArgumentException("AES 密钥必须是 32 字节", nameof(aesKey));

            AesKey = aesKey;
            NgKeys = ngKeys;
            NgDecryptTables = ngDecryptTables;
            HashLut = hashLut;
        }

        public byte[]? AesKey { get; }
        public byte[][] NgKeys { get; }
        public uint[][][] NgDecryptTables { get; }
        public byte[] HashLut { get; }

        /// <summary>GTA5 文件名哈希（RageLib GTA5Hash.CalculateHash）。名字按原样参与（档案里都是小写）。</summary>
        public uint NameHash(string text)
        {
            uint result = 0;
            foreach (var c in text)
            {
                var temp = 1025 * (HashLut[c & 0xFF] + result);
                result = (temp >> 6) ^ temp;
            }
            return 32769 * ((9 * result >> 11) ^ 9 * result);
        }

        /// <summary>按名字与长度选 NG 密钥：档案 TOC 用（档案文件名, 档案总长度），加密条目用（条目名, 原始大小）。</summary>
        public byte[] SelectNgKey(string name, uint length)
            => NgKeys[(NameHash(name) + length + (101 - 40)) % NgKeyCount];
    }

    /// <summary>GTA5 的 NG / AES 解密（纯函数）。</summary>
    public static class Gta5Crypto
    {
        /// <summary>NG 解密：只处理整 16 字节块，尾部原样保留。</summary>
        public static byte[] DecryptNg(byte[] data, byte[] key, uint[][][] tables)
        {
            var result = new byte[data.Length];
            var keyWords = new uint[key.Length / 4];
            Buffer.BlockCopy(key, 0, keyWords, 0, key.Length);

            var block = new byte[16];
            for (var blockIndex = 0; blockIndex < data.Length / 16; blockIndex++)
            {
                Buffer.BlockCopy(data, blockIndex * 16, block, 0, 16);
                var decrypted = DecryptNgBlock(block, keyWords, tables);
                Buffer.BlockCopy(decrypted, 0, result, blockIndex * 16, 16);
            }

            var left = data.Length % 16;
            if (left != 0) Buffer.BlockCopy(data, data.Length - left, result, data.Length - left, left);
            return result;
        }

        private static byte[] DecryptNgBlock(byte[] data, uint[] key, uint[][][] tables)
        {
            var buffer = RoundA(data, key, 0, tables[0]);
            buffer = RoundA(buffer, key, 1, tables[1]);
            for (var k = 2; k <= 15; k++) buffer = RoundB(buffer, key, k, tables[k]);
            return RoundA(buffer, key, 16, tables[16]);
        }

        // 第 1、2、17 轮
        private static byte[] RoundA(byte[] d, uint[] key, int round, uint[][] t)
        {
            var k = round * 4;
            return Pack(
                t[0][d[0]] ^ t[1][d[1]] ^ t[2][d[2]] ^ t[3][d[3]] ^ key[k],
                t[4][d[4]] ^ t[5][d[5]] ^ t[6][d[6]] ^ t[7][d[7]] ^ key[k + 1],
                t[8][d[8]] ^ t[9][d[9]] ^ t[10][d[10]] ^ t[11][d[11]] ^ key[k + 2],
                t[12][d[12]] ^ t[13][d[13]] ^ t[14][d[14]] ^ t[15][d[15]] ^ key[k + 3]);
        }

        // 第 3–16 轮
        private static byte[] RoundB(byte[] d, uint[] key, int round, uint[][] t)
        {
            var k = round * 4;
            return Pack(
                t[0][d[0]] ^ t[7][d[7]] ^ t[10][d[10]] ^ t[13][d[13]] ^ key[k],
                t[1][d[1]] ^ t[4][d[4]] ^ t[11][d[11]] ^ t[14][d[14]] ^ key[k + 1],
                t[2][d[2]] ^ t[5][d[5]] ^ t[8][d[8]] ^ t[15][d[15]] ^ key[k + 2],
                t[3][d[3]] ^ t[6][d[6]] ^ t[9][d[9]] ^ t[12][d[12]] ^ key[k + 3]);
        }

        private static byte[] Pack(uint x1, uint x2, uint x3, uint x4)
        {
            var r = new byte[16];
            BitConverter.TryWriteBytes(r.AsSpan(0), x1);
            BitConverter.TryWriteBytes(r.AsSpan(4), x2);
            BitConverter.TryWriteBytes(r.AsSpan(8), x3);
            BitConverter.TryWriteBytes(r.AsSpan(12), x4);
            return r;
        }

        /// <summary>AES-256 ECB 解密，尾部不足 16 字节原样保留。</summary>
        public static byte[] DecryptAes(byte[] data, byte[] key)
        {
            var buffer = (byte[])data.Clone();
            var length = data.Length - data.Length % 16;
            if (length == 0) return buffer;

            using var aes = Aes.Create();
            aes.Key = key;
            var plain = aes.DecryptEcb(buffer.AsSpan(0, length), PaddingMode.None);
            Buffer.BlockCopy(plain, 0, buffer, 0, length);
            return buffer;
        }
    }

    /// <summary>
    /// 在玩家本机的游戏 exe 里按 SHA1 指纹找出加密材料（RageLib GTA5Constants.Generate 的做法）。
    /// 结果只返回给调用方放在内存里，本类不写盘、不缓存到文件。
    /// </summary>
    public static class Gta5KeyExtractor
    {
        private const int Alignment = 8;

        /// <summary>提取结果；<see cref="Keys"/> 为 null 时 <see cref="Missing"/> 说明缺了什么。</summary>
        public sealed record Result(Gta5CryptoKeys? Keys, IReadOnlyList<string> Missing);

        /// <summary>在 exe 字节里搜索。耗时与 exe 大小成正比（几十 MB 的 exe 约数秒），调用方应放后台线程。</summary>
        public static Result Extract(byte[] exeData)
        {
            if (exeData == null) throw new ArgumentNullException(nameof(exeData));

            // 按长度分组：同一窗口长度只算一次 SHA1
            var wanted = new List<(int Length, byte[] Hash, Action<byte[]> Found)>();
            byte[]? aes = null, lut = null;
            var ngKeys = new byte[Gta5CryptoKeys.NgKeyCount][];
            var tables = new byte[Gta5KeyFingerprints.PC_NG_DECRYPT_TABLE_HASHES.Length][];

            wanted.Add((0x20, Gta5KeyFingerprints.PC_AES_KEY_HASH, b => aes = b));
            wanted.Add((0x100, Gta5KeyFingerprints.PC_LUT_HASH, b => lut = b));
            for (var i = 0; i < ngKeys.Length; i++)
            {
                var index = i;
                wanted.Add((0x110, Gta5KeyFingerprints.PC_NG_KEY_HASHES[i], b => ngKeys[index] = b));
            }
            for (var i = 0; i < tables.Length; i++)
            {
                var index = i;
                wanted.Add((0x400, Gta5KeyFingerprints.PC_NG_DECRYPT_TABLE_HASHES[i], b => tables[index] = b));
            }

            // 指纹的前 8 字节作键：扫描时不分配内存，命中后再比完整 20 字节
            var byLength = wanted.GroupBy(w => w.Length)
                .Select(g => (Length: g.Key, Targets: g.ToLookup(w => BitConverter.ToUInt64(w.Hash, 0))))
                .ToArray();
            var gate = new object();

            const int chunk = 1 << 20;
            var chunks = (exeData.Length + chunk - 1) / chunk;
            Parallel.For(0, chunks, k =>
            {
                Span<byte> digest = stackalloc byte[20];
                var start = k * chunk;
                var end = Math.Min(exeData.Length, start + chunk);
                for (var position = start; position < end; position += Alignment)
                {
                    foreach (var (length, targets) in byLength)
                    {
                        if (position + length > exeData.Length) continue;
                        SHA1.HashData(exeData.AsSpan(position, length), digest);
                        var head = BitConverter.ToUInt64(digest);
                        if (!targets.Contains(head)) continue;
                        foreach (var target in targets[head])
                        {
                            if (!digest.SequenceEqual(target.Hash)) continue;
                            var bytes = exeData.AsSpan(position, length).ToArray();
                            lock (gate) target.Found(bytes);
                        }
                    }
                }
            });

            var missing = new List<string>();
            if (lut == null) missing.Add("文件名哈希表");
            if (ngKeys.Any(k => k == null)) missing.Add($"NG 密钥（找到 {ngKeys.Count(k => k != null)}/101）");
            if (tables.Any(t => t == null)) missing.Add($"NG 解密表（找到 {tables.Count(t => t != null)}/{tables.Length}）");
            if (missing.Count > 0) return new Result(null, missing);

            var decryptTables = new uint[17][][];
            for (var round = 0; round < 17; round++)
            {
                decryptTables[round] = new uint[16][];
                for (var j = 0; j < 16; j++)
                {
                    decryptTables[round][j] = new uint[256];
                    Buffer.BlockCopy(tables[j + 16 * round], 0, decryptTables[round][j], 0, 1024);
                }
            }

            return new Result(new Gta5CryptoKeys(aes, ngKeys, decryptTables, lut!), []);
        }
    }
}
