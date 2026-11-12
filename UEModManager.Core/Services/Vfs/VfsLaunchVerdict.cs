using UEModManager.Models;

namespace UEModManager.Services.Vfs
{
    /// <summary>
    /// 启动器结果对玩家意味着什么。
    /// </summary>
    /// <param name="GameStarted">游戏进程已经拉起（运行中或已正常结束）。</param>
    /// <param name="CanFallbackToCopy">改用复制部署有望解决：问题出在虚拟加载本身，而不是游戏或 MOD 文件。</param>
    /// <param name="SuspectedAntivirus">多半是杀毒软件拦截，提示里要教玩家加白名单。</param>
    /// <param name="PlayerMessage">给玩家看的一句话；成功时为空。</param>
    public sealed record VfsLaunchVerdict(bool GameStarted, bool CanFallbackToCopy, bool SuspectedAntivirus, string PlayerMessage);

    /// <summary>
    /// 把启动器报告翻译成玩家能看懂的结论。纯函数。
    /// </summary>
    public static class VfsLaunchVerdicts
    {
        /// <param name="report">读到的报告；读不到或内容无效时为 null。</param>
        /// <param name="launcherExitCode">启动器已退出时的退出码；仍在运行时为 null。</param>
        public static VfsLaunchVerdict Evaluate(VfsLaunchReport? report, int? launcherExitCode)
        {
            if (report == null)
            {
                return launcherExitCode == null
                    ? new(false, true, false, "MOD 加载组件没有响应，游戏没有启动。")
                    : new(false, true, false, $"MOD 加载组件意外退出（代码 {launcherExitCode}），游戏没有启动。");
            }

            if (report.Status == VfsLaunchStatus.Running)
            {
                // 启动器退出了报告却还停在 running：它是被强行结束的，游戏可能还在跑但已失去 MOD。
                return launcherExitCode == null
                    ? new(true, false, false, "")
                    : new(true, false, false, "MOD 加载组件被意外关闭，游戏里的 MOD 可能已经失效，建议重启游戏。");
            }

            if (report.Status == VfsLaunchStatus.Ok)
                return new(true, false, false, "");

            return report.ErrorCode switch
            {
                VfsLaunchErrorCode.UsvfsUnavailable => new(false, true, true,
                    "MOD 加载组件无法运行：可能被杀毒软件隔离了，或者电脑缺少 VC++ 运行库。"),
                VfsLaunchErrorCode.InjectionFailed => new(false, true, true,
                    "杀毒软件可能拦住了 MOD 加载，游戏没有启动。"),
                VfsLaunchErrorCode.ProcessCreateFailed => report.SuspectedAntivirus
                    ? new(false, true, true, "杀毒软件可能拦住了游戏启动。")
                    : new(false, false, false, $"游戏没能启动（系统错误 {report.Win32Error}）。"),
                VfsLaunchErrorCode.PathCheckFailed => new(false, false, false,
                    "有 MOD 文件在仓库里找不到了，请先在设置里检查 MOD 仓库。"),
                VfsLaunchErrorCode.VfsCreateFailed or VfsLaunchErrorCode.MappingFailed => new(false, true, false,
                    "MOD 加载准备失败，游戏没有启动。"),
                _ => new(false, true, false, "MOD 加载组件出错，游戏没有启动。"),
            };
        }
    }
}
