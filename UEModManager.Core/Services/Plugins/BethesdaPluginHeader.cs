using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace UEModManager.Services.Plugins
{
    /// <summary>
    /// 一个 .esp / .esm / .esl 插件的文件头信息。
    /// </summary>
    /// <param name="IsMasterFlagged">TES4 记录带 ESM 标志（0x1）：不管扩展名是什么，都排在普通插件之前。</param>
    /// <param name="IsLightFlagged">TES4 记录带 ESL 标志（0x200）：占轻量插件名额。</param>
    /// <param name="Masters">前置插件（MAST 子记录），按文件中出现顺序。</param>
    public sealed record BethesdaPluginHeader(bool IsMasterFlagged, bool IsLightFlagged, IReadOnlyList<string> Masters);

    /// <summary>
    /// 读取上古卷轴5 特别版插件的 TES4 文件头。纯函数（输入是字节流）。
    ///
    /// 记录头 24 字节：类型 "TES4"、数据长度 uint32、标志 uint32、FormID、版本控制 4 字节、版本 uint16、未知 uint16；
    /// 之后是子记录：类型 4 字节、长度 uint16、数据。MAST 的数据是以 0 结尾的文件名。
    /// </summary>
    public static class BethesdaPluginHeaderReader
    {
        private const uint MasterFlag = 0x1;
        private const uint LightFlag = 0x200;
        private const int RecordHeaderSize = 24;
        // TES4 记录正常只有几 KB；限制读取量，防止损坏文件声明一个巨大的长度。
        private const int MaxHeaderDataSize = 1 << 20;

        /// <summary>不是 TES4 插件、或文件头被截断时返回 null。</summary>
        public static BethesdaPluginHeader? Read(Stream stream)
        {
            ArgumentNullException.ThrowIfNull(stream);

            var header = new byte[RecordHeaderSize];
            if (!ReadExactly(stream, header)) return null;
            if (Encoding.ASCII.GetString(header, 0, 4) != "TES4") return null;

            var dataSize = BitConverter.ToUInt32(header, 4);
            var flags = BitConverter.ToUInt32(header, 8);
            if (dataSize > MaxHeaderDataSize) return null;

            var data = new byte[dataSize];
            if (!ReadExactly(stream, data)) return null;

            var masters = new List<string>();
            var offset = 0;
            while (offset + 6 <= data.Length)
            {
                var type = Encoding.ASCII.GetString(data, offset, 4);
                int size = BitConverter.ToUInt16(data, offset + 4);
                offset += 6;
                if (offset + size > data.Length) return null;
                if (type == "MAST")
                {
                    var end = Array.IndexOf(data, (byte)0, offset, size);
                    var length = (end < 0 ? offset + size : end) - offset;
                    // 插件名按 Windows-1252 存放；英文名与常见的拉丁字母名都能正确还原。
                    masters.Add(Latin1.GetString(data, offset, length));
                }
                offset += size;
            }

            return new BethesdaPluginHeader((flags & MasterFlag) != 0, (flags & LightFlag) != 0, masters);
        }

        private static readonly Encoding Latin1 = Encoding.Latin1;

        private static bool ReadExactly(Stream stream, byte[] buffer)
        {
            var read = 0;
            while (read < buffer.Length)
            {
                var n = stream.Read(buffer, read, buffer.Length - read);
                if (n == 0) return false;
                read += n;
            }
            return true;
        }
    }
}
