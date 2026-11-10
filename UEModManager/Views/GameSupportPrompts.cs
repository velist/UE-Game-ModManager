using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using UEModManager.Infrastructure;
using UEModManager.Localization;
using UEModManager.Models;
using UEModManager.Services;
using UEModManager.Services.Plugins;

namespace UEModManager.Views
{
    /// <summary>SKSE 版本不匹配时玩家的选择。</summary>
    public enum SkseMismatchChoice { Cancel, LaunchWithoutSkse, OpenedDownload }

    /// <summary>
    /// 老滚/2077 的问题处理对话：启动中心和主界面的体检条共用，保证同一个问题在哪儿点都是同一套出路。
    /// 原则是每个提示都带一个能直接解决问题的按钮，而不是只把原因告诉玩家。
    /// </summary>
    public static class GameSupportPrompts
    {
        /// <summary>
        /// 插件缺前置/超名额。库里能补上的前置直接一键启用；库里也没有的，带玩家去 N 网搜。
        /// </summary>
        /// <returns>已经修好（启用了缺的前置）时为 true，调用方可以接着重试启动。</returns>
        public static async Task<bool> OfferPluginFixAsync(Window owner, SkyrimPluginReportResult plugins,
            Func<IReadOnlyList<string>, Task<OperationResult>>? enablePackages)
        {
            var fix = plugins.Fix;
            var message = new StringBuilder();
            var problemRows = plugins.Rows.Where(r => r.MissingMasters.Count > 0).ToList();
            if (problemRows.Count > 0)
            {
                message.AppendLine(UiText.Format("{0} 个插件缺前置，这样进游戏会直接闪退：", problemRows.Count));
                foreach (var row in problemRows.Take(4))
                    message.AppendLine(UiText.Format("· {0} 需要 {1}", row.FileName, string.Join("、", row.MissingMasters)));
                if (problemRows.Count > 4)
                    message.AppendLine(UiText.Format("……还有 {0} 个", problemRows.Count - 4));
                message.AppendLine();
            }
            foreach (var p in plugins.Problems.Where(p => p.Kind is PluginProblemKind.TooManyFullPlugins or PluginProblemKind.TooManyLightPlugins))
            {
                message.AppendLine(p.Kind == PluginProblemKind.TooManyFullPlugins
                    ? UiText.Format("完整插件超过游戏上限（{0}），需要关掉一些带插件的 MOD。", p.Detail ?? "")
                    : UiText.Format("轻量插件超过游戏上限（{0}），需要关掉一些带插件的 MOD。", p.Detail ?? ""));
                message.AppendLine();
            }

            if (fix.CanFixAutomatically && enablePackages != null)
            {
                message.AppendLine(UiText.Format("缺的前置就在你的 MOD 库里，启用这些 MOD 就能补上：{0}",
                    string.Join("、", fix.PackagesToEnable.Select(p => p.DisplayName))));
                if (fix.MastersNotInLibrary.Count > 0)
                    message.AppendLine(UiText.Format("另外 {0} 库里没有，修好后还需要去下载。", string.Join("、", fix.MastersNotInLibrary)));
                var answer = CyberMessageBox.Show(owner, message.ToString().TrimEnd(), UiText.Get("插件缺前置"),
                    MessageBoxButton.YesNo, MessageBoxImage.Warning, yesText: UiText.Get("一键修好"), noText: UiText.Get("先不处理"));
                if (answer != MessageBoxResult.Yes) return false;

                var result = await enablePackages(fix.PackagesToEnable.Select(p => p.PackageKey).ToList());
                if (!result.Success)
                {
                    CyberMessageBox.Show(owner, UiText.Format("启用前置失败：{0}", result.Error ?? OperationResult.DefaultError),
                        UiText.Get("没能修好"), MessageBoxButton.OK, MessageBoxImage.Error);
                    return false;
                }
                return fix.MastersNotInLibrary.Count == 0;
            }

            if (fix.MastersNotInLibrary.Count > 0)
            {
                var first = fix.MastersNotInLibrary[0];
                message.AppendLine(UiText.Format("{0} 不在你的 MOD 库里，需要先下载对应的 MOD 再导入。",
                    string.Join("、", fix.MastersNotInLibrary)));
                var answer = CyberMessageBox.Show(owner, message.ToString().TrimEnd(), UiText.Get("插件缺前置"),
                    MessageBoxButton.YesNo, MessageBoxImage.Warning,
                    yesText: UiText.Format("去 N 网找 {0}", first), noText: UiText.Get("知道了"));
                if (answer == MessageBoxResult.Yes) ExternalLinks.Open(ExternalLinks.NexusSkyrimSearch(first));
                return false;
            }

            CyberMessageBox.Show(owner, message.ToString().TrimEnd(), UiText.Get("插件有问题"),
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        /// <summary>SKSE 与游戏版本不匹配：给"先不用 SKSE 玩"和"去下载新版 SKSE"两个出路。</summary>
        public static SkseMismatchChoice AskSkseMismatch(Window owner, SkseStatus skse)
        {
            var message = UiText.Format(
                "游戏已经更新到 {0}，但装的 SKSE 只支持 {1}。\n\n通过 SKSE 启动会报错，RaceMenu、SkyUI 这类依赖 SKSE 的 MOD 也不会生效。SKSE 作者通常几天内就会跟进新版本。\n\n可以先不用 SKSE 玩（其他 MOD 照常生效），或者去下载新版 SKSE，下载后导入替换旧版即可。",
                skse.GameVersion ?? UiText.Get("未知"), skse.SupportedText);
            var answer = CyberMessageBox.Show(owner, message, UiText.Get("SKSE 版本不匹配"),
                MessageBoxButton.YesNoCancel, MessageBoxImage.Warning,
                yesText: UiText.Get("先不用 SKSE 玩"), noText: UiText.Get("去下载新版 SKSE"), cancelText: UiText.Get("取消"));
            switch (answer)
            {
                case MessageBoxResult.Yes:
                    return SkseMismatchChoice.LaunchWithoutSkse;
                case MessageBoxResult.No:
                    ExternalLinks.Open(SkseCompatibility.DownloadUrl);
                    return SkseMismatchChoice.OpenedDownload;
                default:
                    return SkseMismatchChoice.Cancel;
            }
        }
    }
}
