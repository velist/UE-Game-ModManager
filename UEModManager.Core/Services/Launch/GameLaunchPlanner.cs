using System;
using System.Globalization;
using UEModManager.Models;

namespace UEModManager.Services.Launch
{
    /// <summary>决定启动方式要看的全部事实（由主程序探测后传入）。</summary>
    /// <param name="SteamAppId">游戏在 Steam 库里时，从 <c>appmanifest</c> 读出的 appid；不在库里或读不出为 0。</param>
    /// <param name="SteamClientAvailable">本机能不能打开 <c>steam://</c> 链接（装了 Steam 客户端）。</param>
    /// <param name="PreferDirect">玩家为这款游戏选了「直接运行游戏程序」。</param>
    /// <param name="HasEnvironmentVariables">这次启动要给游戏进程追加环境变量（经 Steam 启动传不过去）。</param>
    /// <param name="LaunchArguments">启动参数，可为空。</param>
    public sealed record GameLaunchFacts(
        uint SteamAppId,
        bool SteamClientAvailable,
        bool PreferDirect,
        bool HasEnvironmentVariables,
        string? LaunchArguments)
    {
        /// <summary>
        /// 这次必须原样运行指定的那个程序（见 <see cref="LaunchTargetPolicy"/>）：要启动的是加载器
        /// （<c>skse64_loader.exe</c>）或游戏规定的启动入口与参数（GTA5 的 <c>-nobattleye</c>）。
        /// Steam 只会启动游戏自己登记的程序，交给它等于绕过加载器，所以这种情况不经 Steam、也不给切换入口。
        /// </summary>
        public bool MustRunExactProgram { get; init; }
    }

    /// <summary>这一次怎么启动游戏。</summary>
    /// <param name="Method">启动方式。</param>
    /// <param name="SteamAppId">Steam appid；游戏不在 Steam 库里为 0（与 <paramref name="Method"/> 无关）。</param>
    /// <param name="SteamUri">经 Steam 启动时要打开的链接；直接启动时为 null。</param>
    /// <param name="CanUseSteam">这款游戏能不能经 Steam 启动（界面据此决定是否给出切换入口）。</param>
    public sealed record GameLaunchPlan(GameLaunchMethod Method, uint SteamAppId, string? SteamUri, bool CanUseSteam)
    {
        /// <summary>
        /// 这次必须原样运行指定的程序（加载器 / 游戏规定的启动入口），所以没有走 Steam，
        /// <see cref="CanUseSteam"/> 也为 false —— 界面不给「改为通过 Steam 启动」。
        /// </summary>
        public bool ExactProgramRequired { get; init; }

        /// <summary>
        /// 游戏在 Steam 库里且本机有 Steam：直接启动的进程退出后，Steam 可能接手重新拉起游戏，观察时要多等一会儿。
        /// 与 <see cref="CanUseSteam"/> 的区别：必须原样运行加载器时不能「改走 Steam」，但 Steam 照样可能接手。
        /// </summary>
        public bool SteamMayTakeOver { get; init; }
    }

    /// <summary>
    /// 「这次要启动的是不是游戏自己的主程序」（纯函数）。
    ///
    /// 只有启动游戏主程序时才可以交给 Steam（Steam 启动的就是它）。以下两种必须由管理器原样直接运行：
    /// <list type="bullet">
    /// <item>要启动的程序不是游戏主程序 —— 加载器（上古卷轴5 的 <c>skse64_loader.exe</c>）。
    /// 交给 Steam 会启动 <c>SkyrimSE.exe</c>，SKSE 根本没加载，依赖它的 MOD 全部失效。</item>
    /// <item>启动入口与参数是游戏规则定死的 —— GTA5 一律从 <c>PlayGTAV.exe</c> 带 <c>-nobattleye</c> 启动，
    /// 参数丢了 MOD 会被带进有反作弊的模式。</item>
    /// </list>
    /// 虚拟加载（AiVfsLauncher）不经过这里：它本来就由自己的启动器拉起游戏。
    /// </summary>
    public static class LaunchTargetPolicy
    {
        /// <param name="gameExecutablePath">游戏主程序（配置里记的 / 自动检测到的）。</param>
        /// <param name="launchExecutablePath">这次实际要运行的程序；为空表示就是游戏主程序。</param>
        /// <param name="entryDictatedByGame">启动入口与参数由游戏规则指定（<c>LaunchContext.RequiresExactProgram</c>）。</param>
        public static bool MustRunExactProgram(
            string? gameExecutablePath, string? launchExecutablePath, bool entryDictatedByGame)
        {
            if (entryDictatedByGame) return true;
            if (string.IsNullOrWhiteSpace(launchExecutablePath)) return false;
            return !string.Equals(Normalize(gameExecutablePath), Normalize(launchExecutablePath),
                StringComparison.OrdinalIgnoreCase);
        }

        private static string Normalize(string? path)
            => (path ?? string.Empty).Trim().Replace('/', '\\').TrimEnd('\\');
    }

    /// <summary>
    /// 启动方式决策（纯函数）。
    ///
    /// 装在 Steam 库里的游戏默认交给 Steam 启动：带 Steam 保护或需要 Steam 引导的游戏，
    /// 直接运行它的 exe 会被 Steam 客户端接管（弹回 Steam、甚至重启 Steam），游戏并不出现。
    /// 认不出 appid、没装 Steam 客户端、或玩家明确选了直接运行时，才直接运行 exe。
    /// 要启动的不是游戏主程序（加载器等，见 <see cref="LaunchTargetPolicy"/>）时一律直接运行。
    /// </summary>
    public static class GameLaunchPlanner
    {
        public static GameLaunchPlan Decide(GameLaunchFacts facts)
        {
            ArgumentNullException.ThrowIfNull(facts);

            var steamOwnsGame = facts.SteamAppId != 0 && facts.SteamClientAvailable;

            // 加载器 / 游戏规定的启动入口：Steam 启动不了它，玩家的启动方式选择在这里也不适用
            if (facts.MustRunExactProgram)
            {
                return new GameLaunchPlan(GameLaunchMethod.DirectExecutable, facts.SteamAppId, null, CanUseSteam: false)
                {
                    ExactProgramRequired = true,
                    SteamMayTakeOver = steamOwnsGame
                };
            }

            var canUseSteam = steamOwnsGame;
            if (!canUseSteam || facts.PreferDirect || facts.HasEnvironmentVariables)
            {
                return new GameLaunchPlan(GameLaunchMethod.DirectExecutable, facts.SteamAppId, null, canUseSteam)
                {
                    SteamMayTakeOver = steamOwnsGame
                };
            }

            return new GameLaunchPlan(
                GameLaunchMethod.Steam, facts.SteamAppId,
                BuildSteamUri(facts.SteamAppId, facts.LaunchArguments), canUseSteam)
            {
                SteamMayTakeOver = steamOwnsGame
            };
        }

        /// <summary>
        /// 拼出让 Steam 启动某款游戏的链接。
        /// 没有参数用 <c>steam://rungameid/&lt;appid&gt;</c>；带参数用 <c>steam://run/&lt;appid&gt;//&lt;参数&gt;/</c>
        /// （参数按 URL 规则转义，Steam 会先向玩家确认一次）。
        /// </summary>
        public static string BuildSteamUri(uint appId, string? launchArguments = null)
        {
            if (appId == 0) throw new ArgumentOutOfRangeException(nameof(appId), "appid 不能为 0");

            var id = appId.ToString(CultureInfo.InvariantCulture);
            var arguments = launchArguments?.Trim();
            return string.IsNullOrEmpty(arguments)
                ? "steam://rungameid/" + id
                : "steam://run/" + id + "//" + Uri.EscapeDataString(arguments) + "/";
        }
    }
}
