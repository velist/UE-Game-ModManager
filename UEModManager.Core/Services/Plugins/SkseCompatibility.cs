using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace UEModManager.Services.Plugins
{
    public enum SkseState
    {
        /// <summary>游戏目录里没有 skse64_loader.exe。</summary>
        NotInstalled,
        /// <summary>SKSE 带了与游戏版本对应的运行库，可以通过加载器启动。</summary>
        Compatible,
        /// <summary>SKSE 的运行库对应的不是当前游戏版本：通过加载器启动会报错，依赖 SKSE 的 MOD 全部失效。</summary>
        Mismatch,
        /// <summary>读不到游戏版本或 SKSE 运行库，判断不了。不拦启动。</summary>
        Unknown
    }

    /// <param name="GameVersion">游戏主程序版本（如 1.6.1170），读不到时为 null。</param>
    /// <param name="SupportedVersions">SKSE 运行库对应的游戏版本，按文件名解析（skse64_1_6_1170.dll → 1.6.1170）。</param>
    public sealed record SkseStatus(SkseState State, string? GameVersion, IReadOnlyList<string> SupportedVersions)
    {
        public string SupportedText => SupportedVersions.Count == 0 ? "未知" : string.Join("、", SupportedVersions);
    }

    /// <summary>
    /// SKSE 与游戏版本是否匹配。纯函数。
    ///
    /// SKSE 每个版本只支持一个游戏版本，运行库的文件名就写着这个版本号（skse64_1_6_1170.dll）。
    /// 加载器启动时按游戏 exe 的版本找对应的 dll，找不到就弹错退出。所以对照文件名就能提前判断，
    /// 不用等玩家进游戏才发现。
    /// </summary>
    public static class SkseCompatibility
    {
        public const string LoaderFileName = "skse64_loader.exe";
        public const string DownloadUrl = "https://skse.silverlock.org/";

        private static readonly Regex RuntimeDll = new(@"^skse64_(\d+)_(\d+)_(\d+)\.dll$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <param name="gameFileVersion">SkyrimSE.exe 的文件版本（如 1.6.1170.0），读不到时为 null。</param>
        /// <param name="rootFileNames">游戏根目录下（含这次会部署进去的）文件名。</param>
        public static SkseStatus Evaluate(string? gameFileVersion, IEnumerable<string> rootFileNames)
        {
            ArgumentNullException.ThrowIfNull(rootFileNames);
            var names = rootFileNames.Select(Path.GetFileName).OfType<string>().ToList();
            var gameVersion = NormalizeVersion(gameFileVersion);

            if (!names.Any(n => n.Equals(LoaderFileName, StringComparison.OrdinalIgnoreCase)))
                return new SkseStatus(SkseState.NotInstalled, gameVersion, []);

            var supported = names
                .Select(n => RuntimeDll.Match(n))
                .Where(m => m.Success)
                .Select(m => $"{int.Parse(m.Groups[1].Value)}.{int.Parse(m.Groups[2].Value)}.{int.Parse(m.Groups[3].Value)}")
                .Distinct(StringComparer.Ordinal)
                .OrderBy(v => v, StringComparer.Ordinal)
                .ToList();

            if (gameVersion == null || supported.Count == 0)
                return new SkseStatus(SkseState.Unknown, gameVersion, supported);

            var state = supported.Contains(gameVersion, StringComparer.Ordinal) ? SkseState.Compatible : SkseState.Mismatch;
            return new SkseStatus(state, gameVersion, supported);
        }

        /// <summary>"1.6.1170.0" → "1.6.1170"。只取前三段，SKSE 运行库的命名也只有三段。</summary>
        public static string? NormalizeVersion(string? fileVersion)
        {
            if (string.IsNullOrWhiteSpace(fileVersion)) return null;
            var parts = fileVersion.Trim().Split('.', ',', ' ')
                .Where(p => p.Length > 0)
                .Take(3)
                .ToList();
            if (parts.Count < 3 || parts.Any(p => !int.TryParse(p, out _))) return null;
            return string.Join('.', parts.Select(p => int.Parse(p).ToString()));
        }
    }
}
