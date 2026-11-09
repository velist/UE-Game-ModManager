using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace UEModManager.Services.Gta5
{
    /// <summary>GTA5（PC）的两个版本：它们装在不同目录、主程序不同，是两个独立的游戏条目。</summary>
    public enum Gta5Edition
    {
        /// <summary>传承版（Legacy，2015 年的原版 PC 版），主程序 <c>GTA5.exe</c>。</summary>
        Legacy,

        /// <summary>增强版（Enhanced，2025 年的 DX12 版），主程序 <c>GTA5_Enhanced.exe</c>。</summary>
        Enhanced,
    }

    /// <summary>
    /// GTA5 的游戏识别规则（纯函数）：内置游戏名、主程序、安装目录关键词、单机启动方式。
    ///
    /// 两个版本最容易混淆的地方：
    /// <list type="bullet">
    /// <item>目录名 <c>Grand Theft Auto V</c> 是 <c>Grand Theft Auto V Enhanced</c> 的前缀，
    /// 按关键词模糊搜目录时两个版本会互相搜到，必须再按主程序区分。</item>
    /// <item>游戏根里还有 <c>PlayGTAV.exe</c>（启动器入口）与 <c>GTA5_BE.exe</c>（BattlEye 外壳），
    /// 都不是游戏本体，不能被当成主程序。</item>
    /// </list>
    /// </summary>
    public static class Gta5Game
    {
        /// <summary>传承版的内置游戏名。</summary>
        public const string LegacyGameName = "GTA5 传承版";

        /// <summary>增强版的内置游戏名。</summary>
        public const string EnhancedGameName = "GTA5 增强版";

        /// <summary>传承版主程序。</summary>
        public const string LegacyExecutable = "GTA5.exe";

        /// <summary>增强版主程序。</summary>
        public const string EnhancedExecutable = "GTA5_Enhanced.exe";

        /// <summary>增强版主程序的另一种写法（早期版本与部分平台带空格）。</summary>
        public const string EnhancedExecutableWithSpace = "GTA5 Enhanced.exe";

        /// <summary>
        /// Rockstar 启动器入口：Steam / Epic 实际启动的就是它，由它拉起 Rockstar 启动器再拉起游戏。
        /// 直接运行 GTA5.exe 会被重新交给启动器、命令行参数随之丢失，所以单机启动走它。
        /// </summary>
        public const string LauncherEntryExecutable = "PlayGTAV.exe";

        /// <summary>
        /// 关闭 BattlEye 的启动参数。带上它游戏只能进故事模式，线上模式不可用 ——
        /// 这正是 MOD 玩家要的：MOD 不会被带进有反作弊的线上。
        /// </summary>
        public const string NoBattlEyeArgument = "-nobattleye";

        /// <summary>两个内置游戏名。</summary>
        public static IReadOnlyList<string> GameNames { get; } = [LegacyGameName, EnhancedGameName];

        /// <summary>不是游戏本体的 exe（启动器入口、BattlEye 外壳、崩溃上报）。</summary>
        private static readonly HashSet<string> NonGameExecutables = new(StringComparer.OrdinalIgnoreCase)
        {
            LauncherEntryExecutable, "GTA5_BE.exe", "GTA5_Enhanced_BE.exe", "GTAVLauncher.exe",
            "GTAVLanguageSelect.exe", "Launcher.exe", "RockstarErrorHandler.exe",
        };

        /// <summary>是否是 GTA5 的某个版本。</summary>
        public static bool IsGta5(string? gameName) => TryGetEdition(gameName, out _);

        /// <summary>按内置游戏名取版本；不是 GTA5 返回 false。</summary>
        public static bool TryGetEdition(string? gameName, out Gta5Edition edition)
        {
            var name = gameName?.Trim();
            if (string.Equals(name, LegacyGameName, StringComparison.OrdinalIgnoreCase))
            {
                edition = Gta5Edition.Legacy;
                return true;
            }
            if (string.Equals(name, EnhancedGameName, StringComparison.OrdinalIgnoreCase))
            {
                edition = Gta5Edition.Enhanced;
                return true;
            }
            edition = default;
            return false;
        }

        /// <summary>该版本的主程序文件名（增强版含带空格写法）。</summary>
        public static IReadOnlyList<string> MainExecutables(Gta5Edition edition) => edition switch
        {
            Gta5Edition.Legacy => [LegacyExecutable],
            _ => [EnhancedExecutable, EnhancedExecutableWithSpace],
        };

        /// <summary>文件名是否为该版本的主程序。</summary>
        public static bool IsMainExecutable(string? path, Gta5Edition edition)
        {
            var name = Path.GetFileName(path ?? string.Empty);
            return MainExecutables(edition).Any(e => string.Equals(e, name, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>是否为游戏根里不是本体的 exe（<c>PlayGTAV.exe</c>、<c>GTA5_BE.exe</c> …）。</summary>
        public static bool IsNonGameExecutable(string? path)
            => NonGameExecutables.Contains(Path.GetFileName(path ?? string.Empty));

        /// <summary>
        /// 从候选 exe 里挑出该版本的主程序：只认主程序名，并且必须在游戏根（不收子目录里的同名文件）。
        /// 找不到返回 null —— 不能回退到"体积最大"，那会在另一个版本的目录里选中错的 exe。
        /// </summary>
        public static string? SelectMainExecutable(IEnumerable<string> candidates, Gta5Edition edition)
        {
            if (candidates == null) throw new ArgumentNullException(nameof(candidates));
            var list = candidates.Where(c => !string.IsNullOrWhiteSpace(c)).ToList();
            foreach (var name in MainExecutables(edition))
            {
                var hit = list
                    .Where(c => string.Equals(Path.GetFileName(c), name, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(c => c.Length)
                    .FirstOrDefault();
                if (hit != null) return hit;
            }
            return null;
        }

        /// <summary>
        /// 安装目录关键词：Steam installdir、Epic 目录、Rockstar 启动器目录。
        /// 用来拼 <c>steamapps/common/&lt;关键词&gt;</c> 或在常见库目录下模糊搜索；
        /// 模糊搜索会两版互相命中，调用方必须再用 <see cref="IsInstallDirectoryOf"/> 过滤。
        /// </summary>
        public static IReadOnlyList<string> InstallDirectoryKeywords(Gta5Edition edition) => edition switch
        {
            Gta5Edition.Legacy => ["Grand Theft Auto V", "Grand Theft Auto V Legacy", "GTAV", "GTA5", "GTA V"],
            _ => ["Grand Theft Auto V Enhanced", "GTAVEnhanced", "GTAV Enhanced", "GTA5 Enhanced", "GTA V Enhanced"],
        };

        /// <summary>常见的 Rockstar 启动器 / Epic 安装位置（游戏目录的上一层）。</summary>
        public static IReadOnlyList<string> CommonLibraryRoots { get; } =
        [
            @"C:\Program Files\Rockstar Games",
            @"C:\Program Files (x86)\Rockstar Games",
            @"D:\Rockstar Games",
            @"E:\Rockstar Games",
            @"D:\Program Files\Rockstar Games",
            @"C:\Program Files\Epic Games",
            @"D:\Epic Games",
            @"E:\Epic Games",
        ];

        /// <summary>目录是否是该版本的游戏根（游戏根下有它的主程序）。</summary>
        /// <param name="fileExists">按完整路径探测文件（IO 由调用方注入）。</param>
        public static bool IsInstallDirectoryOf(string directory, Gta5Edition edition, Func<string, bool> fileExists)
        {
            if (string.IsNullOrWhiteSpace(directory)) return false;
            if (fileExists == null) throw new ArgumentNullException(nameof(fileExists));
            return MainExecutables(edition).Any(e => fileExists(Path.Combine(directory, e)));
        }

        /// <summary>
        /// 单机（MOD）启动方式：有 <c>PlayGTAV.exe</c> 就从它启动并带 <c>-nobattleye</c>，
        /// 否则直接启动主程序并带同样的参数。
        /// </summary>
        /// <param name="gameRoot">游戏根。</param>
        /// <param name="mainExecutable">已识别的主程序完整路径（可为空）。</param>
        /// <param name="existingArguments">用户另外配置的启动参数，保留在后面。</param>
        /// <param name="fileExists">按完整路径探测文件（IO 由调用方注入）。</param>
        public static (string Executable, string Arguments) ResolveSinglePlayerLaunch(
            string gameRoot, string? mainExecutable, string? existingArguments, Func<string, bool> fileExists)
        {
            if (fileExists == null) throw new ArgumentNullException(nameof(fileExists));

            var launcher = string.IsNullOrWhiteSpace(gameRoot) ? null : Path.Combine(gameRoot, LauncherEntryExecutable);
            var executable = launcher != null && fileExists(launcher) ? launcher : mainExecutable ?? string.Empty;
            return (executable, WithNoBattlEye(existingArguments));
        }

        /// <summary>在启动参数里加上 <c>-nobattleye</c>（已有就不重复）。</summary>
        public static string WithNoBattlEye(string? arguments)
        {
            var args = (arguments ?? string.Empty).Trim();
            var hasFlag = args
                .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Any(a => string.Equals(a, NoBattlEyeArgument, StringComparison.OrdinalIgnoreCase));
            if (hasFlag) return args;
            return args.Length == 0 ? NoBattlEyeArgument : $"{NoBattlEyeArgument} {args}";
        }
    }
}
