using System;
using System.Collections.Generic;
using System.Text;

namespace UEModManager.Services.Steam
{
    /// <summary>
    /// 一款游戏在 Steam 上的"长相"：用来在已安装清单里认出它。
    /// </summary>
    /// <param name="AppIds">Steam appid（最可靠；没有证据的游戏留空）。</param>
    /// <param name="InstallDirs">已知的安装目录名（<c>steamapps/common/</c> 下那一段），整段比对、不区分大小写。</param>
    /// <param name="Titles">游戏标题的各种写法，与清单里的 <c>name</c> 比对（忽略大小写、空格与标点）。</param>
    public sealed record SteamGameIdentity(
        IReadOnlyList<uint> AppIds,
        IReadOnlyList<string> InstallDirs,
        IReadOnlyList<string> Titles);

    /// <summary>
    /// 「Steam 已安装清单 → 这款游戏」的匹配规则（纯函数）。
    ///
    /// 三档证据，可靠的排前面：appid 相同 &gt; 安装目录名相同 &gt; 标题相同。
    /// 全部是**整段相等**，不做包含匹配：<c>Grand Theft Auto V</c> 是 <c>Grand Theft Auto V Enhanced</c> 的前缀，
    /// 试玩版的标题也只是在正式版后面多一个 Demo，包含匹配会把它们认成同一款。
    /// </summary>
    public static class SteamGameMatcher
    {
        /// <summary>从清单里挑出属于这款游戏的条目，按证据强弱排序，同一条不重复。</summary>
        public static IReadOnlyList<SteamAppManifest> Match(
            SteamGameIdentity identity, IEnumerable<SteamAppManifest> manifests)
        {
            ArgumentNullException.ThrowIfNull(identity);
            ArgumentNullException.ThrowIfNull(manifests);

            var appIds = new HashSet<uint>(identity.AppIds ?? Array.Empty<uint>());
            appIds.Remove(0);
            var installDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var dir in identity.InstallDirs ?? Array.Empty<string>())
            {
                if (!string.IsNullOrWhiteSpace(dir)) installDirs.Add(dir.Trim());
            }
            var titles = new HashSet<string>(StringComparer.Ordinal);
            foreach (var title in identity.Titles ?? Array.Empty<string>())
            {
                var key = NormalizeTitle(title);
                if (key.Length > 0) titles.Add(key);
            }

            var byAppId = new List<SteamAppManifest>();
            var byInstallDir = new List<SteamAppManifest>();
            var byTitle = new List<SteamAppManifest>();
            foreach (var manifest in manifests)
            {
                if (manifest == null) continue;
                if (appIds.Contains(manifest.AppId)) byAppId.Add(manifest);
                else if (installDirs.Contains(manifest.InstallDir)) byInstallDir.Add(manifest);
                else if (titles.Contains(NormalizeTitle(manifest.Name))) byTitle.Add(manifest);
            }

            byAppId.AddRange(byInstallDir);
            byAppId.AddRange(byTitle);
            return byAppId;
        }

        /// <summary>
        /// 标题归一化：只留字母与数字并转小写。Steam 的标题带 ™ ® 和各种冒号/连字符
        /// （<c>Diablo® IV</c>、<c>Black Myth: Wukong</c>），玩家和我们的名单里一般不带。
        /// </summary>
        public static string NormalizeTitle(string? title)
        {
            if (string.IsNullOrWhiteSpace(title)) return string.Empty;
            var builder = new StringBuilder(title.Length);
            foreach (var c in title)
            {
                if (char.IsLetterOrDigit(c)) builder.Append(char.ToLowerInvariant(c));
            }
            return builder.ToString();
        }
    }
}
