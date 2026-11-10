using System;
using System.Diagnostics;

namespace UEModManager.Infrastructure
{
    /// <summary>用系统浏览器打开外部链接（N 网、SKSE 官网）。</summary>
    public static class ExternalLinks
    {
        public static bool Open(string url)
        {
            try
            {
                Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ExternalLinks] 打开链接失败 {url}: {ex.Message}");
                return false;
            }
        }

        /// <summary>在 N 网的上古卷轴5 特别版区搜一个前置插件名。</summary>
        public static string NexusSkyrimSearch(string query)
            => "https://www.nexusmods.com/skyrimspecialedition/search/?gsearchtype=mods&gsearch="
               + Uri.EscapeDataString(System.IO.Path.GetFileNameWithoutExtension(query));
    }
}
