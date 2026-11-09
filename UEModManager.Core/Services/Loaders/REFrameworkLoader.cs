using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace UEModManager.Services.Loaders
{
    /// <summary>游戏根里 REFramework 的安装状态。</summary>
    public enum REFrameworkInstallState
    {
        /// <summary>没有 dinput8.dll：RE 的 MOD 全都不会被加载。</summary>
        NotInstalled,

        /// <summary>已安装（不论是管理器、Fluffy 还是手动装的）。</summary>
        Installed,

        /// <summary>有 dinput8.dll，但找不到任何 REFramework 痕迹：多半是别的加载器。</summary>
        UnknownLoader,
    }

    /// <summary>检测结果。</summary>
    /// <param name="State">安装状态。</param>
    /// <param name="Revision">已安装版本的提交哈希（<c>reframework_revision.txt</c>），读不到时为 null。</param>
    public sealed record REFrameworkDetection(REFrameworkInstallState State, string? Revision);

    /// <summary>GitHub 上最新一版 REFramework 通用包。</summary>
    /// <param name="Tag">发布标签，如 <c>nightly-01438-f00d6be…</c>。</param>
    /// <param name="Revision">标签里的提交哈希，与 <c>reframework_revision.txt</c> 同形。</param>
    /// <param name="AssetApiUrl">走 api.github.com 的资产下载地址（需带 <c>Accept: application/octet-stream</c>）。</param>
    /// <param name="BrowserDownloadUrl">github.com 的直链，API 地址失败时的备选。</param>
    /// <param name="Size">字节数。</param>
    /// <param name="Sha256">GitHub 给出的 sha256（小写十六进制），没有时为 null。</param>
    public sealed record REFrameworkRelease(
        string Tag, string Revision, string AssetApiUrl, string BrowserDownloadUrl, long Size, string? Sha256)
    {
        /// <summary>给玩家看的版本号：<c>nightly 01438</c>。</summary>
        public string DisplayVersion
        {
            get
            {
                var parts = Tag.Split('-');
                return parts.Length >= 2 && parts[0].Equals("nightly", StringComparison.OrdinalIgnoreCase)
                    ? $"nightly {parts[1]}"
                    : Tag;
            }
        }
    }

    /// <summary>
    /// REFramework（praydog，MIT）的检测、版本判定与配置改写（纯函数）。
    ///
    /// 事实依据（2026-11 核对 REFramework-nightly 发布与源码）：
    /// <list type="bullet">
    /// <item>发布资产只有一个通用包 <c>REFramework.zip</c>，内容是 <c>dinput8.dll</c> + <c>reframework_revision.txt</c>（提交哈希）。
    /// <c>reframework/</c> 目录是首次运行后才生成的，所以不能只凭它判断"装没装"。</item>
    /// <item>DLL 没有版本资源，版本只能看 revision 文件；发布标签形如 <c>nightly-01438-&lt;提交哈希&gt;</c>。</item>
    /// <item>配置文件固定叫 <c>re2_fw_config.txt</c>（所有游戏同名），放在 exe 同级；启动时先读它，
    /// 键是 <c>LooseFileLoader_Enabled</c>（<c>Mod::generate_name</c> = 模块名 + "_" + 键）。</item>
    /// </list>
    /// </summary>
    public static class REFrameworkLoader
    {
        public const string LoaderFileName = "dinput8.dll";
        public const string RevisionFileName = "reframework_revision.txt";
        public const string DataDirectoryName = "reframework";
        public const string ConfigFileName = "re2_fw_config.txt";
        public const string LooseFileLoaderKey = "LooseFileLoader_Enabled";
        public const string ReleaseAssetName = "REFramework.zip";

        /// <summary>官方 nightly 发布列表（api.github.com 在国内比 github.com 通得多）。</summary>
        public const string ReleasesApiUrl = "https://api.github.com/repos/praydog/REFramework-nightly/releases?per_page=5";

        /// <summary>
        /// 判断游戏根里的安装状态。
        /// </summary>
        /// <param name="fileExists">相对游戏根的文件是否存在。</param>
        /// <param name="directoryExists">相对游戏根的目录是否存在。</param>
        /// <param name="readText">读相对游戏根的文本文件，读不到返回 null。</param>
        public static REFrameworkDetection Detect(
            Func<string, bool> fileExists, Func<string, bool> directoryExists, Func<string, string?> readText)
        {
            ArgumentNullException.ThrowIfNull(fileExists);
            ArgumentNullException.ThrowIfNull(directoryExists);
            ArgumentNullException.ThrowIfNull(readText);

            if (!fileExists(LoaderFileName))
                return new(REFrameworkInstallState.NotInstalled, null);

            var revision = fileExists(RevisionFileName) ? NormalizeRevision(readText(RevisionFileName)) : null;
            var hasTrace = revision != null
                           || fileExists(RevisionFileName)
                           || directoryExists(DataDirectoryName)
                           || fileExists(ConfigFileName);

            return hasTrace
                ? new(REFrameworkInstallState.Installed, revision)
                : new(REFrameworkInstallState.UnknownLoader, null);
        }

        /// <summary>
        /// 从 GitHub releases 列表 JSON 里挑出最新一版带通用包的发布。解析失败或没有时返回 null。
        /// </summary>
        public static REFrameworkRelease? ParseLatestRelease(string? releasesJson)
        {
            if (string.IsNullOrWhiteSpace(releasesJson)) return null;

            try
            {
                using var doc = JsonDocument.Parse(releasesJson);
                var releases = doc.RootElement.ValueKind == JsonValueKind.Array
                    ? doc.RootElement.EnumerateArray().ToList()
                    : [doc.RootElement];

                foreach (var release in releases)
                {
                    if (GetBool(release, "draft")) continue;
                    var tag = GetString(release, "tag_name");
                    if (string.IsNullOrWhiteSpace(tag)) continue;
                    if (!release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) continue;

                    foreach (var asset in assets.EnumerateArray())
                    {
                        if (!string.Equals(GetString(asset, "name"), ReleaseAssetName, StringComparison.OrdinalIgnoreCase))
                            continue;

                        var apiUrl = GetString(asset, "url");
                        var browserUrl = GetString(asset, "browser_download_url");
                        if (!IsOfficialUrl(apiUrl) && !IsOfficialUrl(browserUrl)) continue;

                        var size = asset.TryGetProperty("size", out var s) && s.TryGetInt64(out var n) ? n : 0;
                        var digest = GetString(asset, "digest");
                        var sha = digest != null && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)
                            ? digest[7..].ToLowerInvariant()
                            : null;

                        return new REFrameworkRelease(tag!, RevisionFromTag(tag!) ?? tag!,
                            IsOfficialUrl(apiUrl) ? apiUrl! : string.Empty,
                            IsOfficialUrl(browserUrl) ? browserUrl! : string.Empty,
                            size, sha);
                    }
                }
            }
            catch (JsonException)
            {
                return null;
            }

            return null;
        }

        /// <summary>标签 <c>nightly-01438-&lt;哈希&gt;</c> 里的提交哈希。</summary>
        public static string? RevisionFromTag(string? tag)
        {
            if (string.IsNullOrWhiteSpace(tag)) return null;
            var last = tag.Split('-').Last();
            return LooksLikeCommitHash(last) ? last.ToLowerInvariant() : null;
        }

        /// <summary>
        /// 已安装版本与最新版不同（且两边都读得到）时才算"有新版本"。
        /// 读不到已安装版本时不提示更新 —— 宁可不催，也不要把正常的安装说成过旧。
        /// </summary>
        public static bool IsUpdateAvailable(string? installedRevision, REFrameworkRelease? latest)
        {
            if (latest == null) return false;
            var installed = NormalizeRevision(installedRevision);
            var newest = NormalizeRevision(latest.Revision);
            return installed != null && newest != null
                && !string.Equals(installed, newest, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// 把配置文本里的 <c>LooseFileLoader_Enabled</c> 设为 true（没有就追加），其余行原样保留。
        /// 返回 null 表示已经是 true，不需要写盘。
        /// </summary>
        public static string? EnableLooseFileLoader(string? existingConfig)
        {
            var newline = existingConfig?.Contains("\r\n", StringComparison.Ordinal) == true ? "\r\n" : "\n";
            var lines = string.IsNullOrEmpty(existingConfig)
                ? new List<string>()
                : existingConfig.Replace("\r\n", "\n").Split('\n').ToList();
            if (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);

            var found = false;
            for (var i = 0; i < lines.Count; i++)
            {
                var eq = lines[i].IndexOf('=');
                if (eq <= 0 || !lines[i][..eq].Trim().Equals(LooseFileLoaderKey, StringComparison.Ordinal)) continue;

                if (lines[i][(eq + 1)..].Trim().Equals("true", StringComparison.OrdinalIgnoreCase))
                    return null;
                lines[i] = $"{LooseFileLoaderKey}=true";
                found = true;
            }

            if (!found) lines.Add($"{LooseFileLoaderKey}=true");
            return string.Join(newline, lines) + newline;
        }

        /// <summary>
        /// 下载地址是否来自 GitHub 官方（只接受 api.github.com / github.com 上 praydog 的仓库）。
        /// 发布 JSON 是网络数据，不能让它把下载引到别处。
        /// </summary>
        public static bool IsOfficialUrl(string? url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return false;
            return (uri.Host.Equals("api.github.com", StringComparison.OrdinalIgnoreCase)
                    && uri.AbsolutePath.StartsWith("/repos/praydog/", StringComparison.OrdinalIgnoreCase))
                || (uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
                    && uri.AbsolutePath.StartsWith("/praydog/", StringComparison.OrdinalIgnoreCase));
        }

        private static string? NormalizeRevision(string? revision)
        {
            var trimmed = revision?.Trim();
            return LooksLikeCommitHash(trimmed) ? trimmed!.ToLowerInvariant() : null;
        }

        private static bool LooksLikeCommitHash(string? value)
            => !string.IsNullOrEmpty(value) && value.Length is >= 7 and <= 64 && value.All(Uri.IsHexDigit);

        private static string? GetString(JsonElement element, string name)
            => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

        private static bool GetBool(JsonElement element, string name)
            => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
    }
}
