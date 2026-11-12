using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace UEModManager.Services.Gta5
{
    /// <summary>游戏根里会被带进线上的一个 MOD 残留文件。</summary>
    /// <param name="RelativePath">相对游戏根的路径。</param>
    /// <param name="Reason">给玩家看的原因。</param>
    public sealed record Gta5Residue(string RelativePath, string Reason);

    /// <summary>
    /// GTA5 进线上前的残留检查（纯函数）。
    ///
    /// 2024-09 起 GTA 线上有 BattlEye：游戏启动时被加载进进程的东西才是封号风险 ——
    /// 代理 DLL（<c>dinput8.dll</c> 等 ASI 加载器入口）、它会去加载的 <c>.asi</c>、
    /// 以及 ScriptHookV / ScriptHookVDotNet 本体。只要加载器入口还在，
    /// 哪怕管理器已经把自己装的 MOD 全部停用，玩家手动放的文件照样会被加载。
    ///
    /// 不算残留的：<c>mods/</c> 文件夹（没有 OpenIV.asi 就不会被读取）、
    /// <c>scripts/</c> 里的 SHVDN 脚本（没有 ScriptHookVDotNet 就不会被加载）、
    /// <c>RAGEPluginHook.exe</c>（只在玩家手动运行它时才工作）。
    /// </summary>
    public static class Gta5OnlineSafety
    {
        /// <summary>
        /// 进程启动时会被 Windows 按 DLL 搜索顺序从游戏根加载的代理 DLL：ASI 加载器常用的几个名字。
        /// 原版游戏根里没有这些文件（系统版本在 System32）。
        /// </summary>
        private static readonly HashSet<string> ProxyDllNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "dinput8.dll", "dsound.dll", "version.dll", "winmm.dll", "xinput1_3.dll", "xinput1_4.dll",
            "wininet.dll", "winhttp.dll",
        };

        /// <summary>ASI 加载器除游戏根外还会扫描的子目录。</summary>
        private static readonly string[] AsiScanDirectories = ["scripts", "plugins"];

        /// <summary>
        /// 需要扫描的相对目录：游戏根本身（仅顶层）与 ASI 加载器会扫的子目录（递归）。
        /// 调用方据此枚举文件后交给 <see cref="FindResidue"/>。
        /// </summary>
        public static IReadOnlyList<string> RecursiveScanDirectories => AsiScanDirectories;

        /// <summary>
        /// 找出会被带进线上的文件。
        /// </summary>
        /// <param name="relativeFiles">游戏根顶层文件，加上 <see cref="RecursiveScanDirectories"/> 下的全部文件，均为相对游戏根的路径。</param>
        public static IReadOnlyList<Gta5Residue> FindResidue(IEnumerable<string> relativeFiles)
        {
            if (relativeFiles == null) throw new ArgumentNullException(nameof(relativeFiles));

            var result = new List<Gta5Residue>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in relativeFiles)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                var path = raw.Replace('/', Path.DirectorySeparatorChar).Trim(Path.DirectorySeparatorChar);
                if (!seen.Add(path)) continue;

                var reason = Classify(path);
                if (reason != null) result.Add(new Gta5Residue(path, reason));
            }

            return result
                .OrderBy(r => r.RelativePath.Count(c => c == Path.DirectorySeparatorChar))
                .ThenBy(r => r.RelativePath, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>单个文件是否是残留；是则返回原因。</summary>
        public static string? Classify(string relativePath)
        {
            var parts = relativePath.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) return null;

            var name = parts[^1];
            var ext = Path.GetExtension(name);
            var atRoot = parts.Length == 1;
            var inAsiDirectory = parts.Length > 1
                && AsiScanDirectories.Any(d => string.Equals(d, parts[0], StringComparison.OrdinalIgnoreCase));

            if (ext.Equals(".asi", StringComparison.OrdinalIgnoreCase) && (atRoot || inAsiDirectory))
                return "ASI 插件，会被加载器注入游戏";

            if (!atRoot) return null;

            if (name.Equals("ScriptHookV.dll", StringComparison.OrdinalIgnoreCase))
                return "ScriptHookV 本体";

            if (name.StartsWith("ScriptHookVDotNet", StringComparison.OrdinalIgnoreCase)
                && ext.Equals(".dll", StringComparison.OrdinalIgnoreCase))
                return "ScriptHookVDotNet 本体";

            if (ProxyDllNames.Contains(name))
                return "代理 DLL（ASI 加载器入口），游戏启动时会被加载";

            return null;
        }
    }
}
