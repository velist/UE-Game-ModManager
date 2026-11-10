using System;
using System.IO;

namespace UEModManager.Services.Paths
{
    /// <summary>
    /// 主程序不在游戏根的游戏（赛博朋克2077 的 <c>bin/x64/Cyberpunk2077.exe</c>），从玩家选的目录定位游戏根。纯函数。
    ///
    /// 玩家可能选游戏根，也可能直接选到 exe 所在的 <c>bin\x64</c>、老滚的 <c>Data</c> 这类子目录；都要认出来，
    /// 否则"游戏路径"会被记成 exe 目录，按游戏根打包的 MOD（<c>archive/</c>、<c>r6/</c>）就全部放错。
    /// </summary>
    public static class GameRootLocator
    {
        // 判据是"那个相对位置上有主程序"，比主程序所在深度再往上多找几层也不会认错游戏。
        private const int ExtraLevels = 3;

        /// <param name="selectedFolder">玩家选的目录或自动搜到的目录。</param>
        /// <param name="rootExecutable">主程序相对游戏根的路径，分隔符 / 或 \ 均可。</param>
        /// <param name="fileExists">判断文件是否存在（测试可注入）。</param>
        /// <returns>游戏根；向上找不到主程序时返回 null。</returns>
        public static string? Locate(string selectedFolder, string rootExecutable, Func<string, bool> fileExists)
        {
            ArgumentNullException.ThrowIfNull(fileExists);
            if (string.IsNullOrWhiteSpace(selectedFolder) || string.IsNullOrWhiteSpace(rootExecutable)) return null;

            var relative = rootExecutable.Replace('/', Path.DirectorySeparatorChar);
            var depth = relative.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries).Length - 1
                        + ExtraLevels;

            var candidate = Path.GetFullPath(selectedFolder).TrimEnd(Path.DirectorySeparatorChar);
            for (var up = 0; up <= depth && !string.IsNullOrEmpty(candidate); up++)
            {
                if (fileExists(Path.Combine(candidate, relative)))
                    return candidate;
                candidate = Path.GetDirectoryName(candidate) ?? "";
            }
            return null;
        }
    }
}
