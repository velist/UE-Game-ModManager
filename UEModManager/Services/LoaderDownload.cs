using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace UEModManager.Services
{
    /// <summary>
    /// 加载器（REFramework、UE4SS）一键安装共用的下载部分：依次试几个官方地址、校验大小与 sha256、清理临时目录。
    ///
    /// 「下的是什么、地址可不可信、压缩包里该有什么」由各自的服务决定，这里只管把字节安全地搬到磁盘上。
    /// </summary>
    internal static class LoaderDownload
    {
        /// <summary>请求 GitHub 时用的 User-Agent：通用名，不带版本、机器或玩家信息。</summary>
        public const string UserAgent = "UEModManager";

        /// <summary>查最新版用的超时。</summary>
        public static readonly TimeSpan LookupTimeout = TimeSpan.FromSeconds(20);

        /// <summary>下载用的超时（整个文件）。</summary>
        public static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(10);

        public static HttpClient CreateClient(IHttpClientFactory factory, string name, TimeSpan timeout)
        {
            var client = factory.CreateClient(name);
            client.Timeout = timeout;
            // GitHub API 要求带 User-Agent
            client.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
            return client;
        }

        /// <summary>
        /// 依次从给出的地址下载到 <paramref name="target"/>，第一个下载成功并通过 <paramref name="verify"/> 的即返回。
        /// </summary>
        /// <param name="sources">候选地址；<c>OctetStream</c> 为 true 时带 <c>Accept: application/octet-stream</c>（GitHub 资产接口要求）。</param>
        /// <param name="verify">下载完成后的校验，不通过就抛 <see cref="InvalidDataException"/>。</param>
        /// <returns>全部失败时返回最后一次的异常，成功返回 null。</returns>
        public static async Task<Exception?> TryDownloadAsync(
            IHttpClientFactory factory, string clientName,
            IEnumerable<(string Url, bool OctetStream)> sources, string target, long expectedSize,
            Action<string> verify, IProgress<double>? progress, ILogger logger, CancellationToken cancellationToken)
        {
            Exception? lastError = new HttpRequestException("没有可用的下载地址");
            foreach (var (url, octet) in sources)
            {
                try
                {
                    await DownloadFileAsync(factory, clientName, url, octet, target, expectedSize, progress, cancellationToken);
                    verify(target);
                    return null;
                }
                catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException
                                               || (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested))
                {
                    lastError = ex;
                    logger.LogWarning(ex, "从 {Url} 下载失败，尝试下一个地址", url);
                    TryDelete(target);
                }
            }
            return lastError;
        }

        /// <summary>校验文件大小与 sha256（两者都是发布接口给的；没给的那项不校验）。</summary>
        public static void VerifyDigest(string path, long expectedSize, string? expectedSha256)
        {
            var info = new FileInfo(path);
            if (expectedSize > 0 && info.Length != expectedSize)
                throw new InvalidDataException($"文件大小不符：期望 {expectedSize}，实际 {info.Length}");

            if (expectedSha256 == null) return;
            using var stream = File.OpenRead(path);
            var actual = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
            if (actual != expectedSha256)
                throw new InvalidDataException("文件校验失败（sha256 不符），下载内容可能损坏或被篡改");
        }

        /// <summary>
        /// 丢掉下载下来的压缩包（连同它那个一次性的目录）。只删 <paramref name="downloadRoot"/> 下面的东西——
        /// 传进来别处的路径一概不动。
        /// </summary>
        public static void Discard(string downloadRoot, string? archivePath, ILogger logger)
        {
            if (string.IsNullOrWhiteSpace(archivePath)) return;
            try
            {
                var dir = Path.GetDirectoryName(Path.GetFullPath(archivePath));
                var root = Path.GetFullPath(downloadRoot);
                if (dir == null
                    || !string.Equals(Path.GetDirectoryName(dir), root, StringComparison.OrdinalIgnoreCase)) return;
                TryDeleteDirectory(dir, logger);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                logger.LogDebug(ex, "清理下载临时目录失败: {Path}", archivePath);
            }
        }

        public static void TryDeleteDirectory(string dir, ILogger logger)
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogDebug(ex, "清理下载临时目录失败: {Dir}", dir);
            }
        }

        private static async Task DownloadFileAsync(
            IHttpClientFactory factory, string clientName, string url, bool octetStream, string target, long expectedSize,
            IProgress<double>? progress, CancellationToken cancellationToken)
        {
            using var client = CreateClient(factory, clientName, DownloadTimeout);
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (octetStream) request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/octet-stream"));

            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            response.EnsureSuccessStatusCode();

            var total = response.Content.Headers.ContentLength ?? expectedSize;
            await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
            await using var output = File.Create(target);

            var buffer = new byte[81920];
            long written = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                written += read;
                if (total > 0) progress?.Report(Math.Min(1.0, (double)written / total));
            }
        }

        private static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
