using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using UEModManager.Infrastructure;
using UEModManager.Localization;
using UEModManager.Services;
using UEModManager.Services.Loaders;
using UEModManager.Models;
using UEModManager.Views;

namespace UEModManager
{
    /// <summary>
    /// UE 游戏的 UE4SS 状态：检测 → 提示 → 一键安装。和 RE 引擎的 REFramework 共用同一条状态条与小标记
    /// （见 MainWindow.LoaderStatus.cs），只是出现的条件不同：
    ///
    /// REFramework 是 RE 游戏所有 MOD 的前提，没装就提示；UE4SS 只有脚本 MOD（Lua / C++）才用得上，
    /// 大多数玩家只装 pak，所以<b>方案里启用了脚本 MOD、而 UE4SS 没装或装残了</b>才出现提示。
    /// 不同游戏对 UE4SS 的版本和配置要求不一样，提示里明说「以 MOD 说明为准」，并且可以按游戏关掉。
    /// </summary>
    public partial class MainWindow
    {
        private Ue4ssService? Ue4ssLoaderService
            => ((App)Application.Current).ServiceProvider?.GetService<Ue4ssService>();

        /// <summary>刷新 UE4SS 的状态条与小标记。当前游戏不是 UE 游戏（或游戏路径没配好）时返回 false，交回给 RE 的逻辑。</summary>
        private bool RefreshUe4ssStatus()
        {
            var service = Ue4ssLoaderService;
            var detection = service?.Detect();
            if (service == null || detection == null) return false;

            if (detection.IsInstalled)
            {
                var managed = service.FindManagedPackage();
                LoaderReadyText.Text = UiText.Get("UE4SS 已就绪");
                LoaderReadyChip.ToolTip = managed == null
                    ? UiText.Get("检测到已安装的 UE4SS（不是通过管理器安装的，管理器不会改动它）")
                    : UiText.Interpolate($"UE4SS 由管理器管理：{managed.DisplayName}");
                LoaderReadyChip.Visibility = Visibility.Visible;
                HideLoaderBar();
                return true;
            }

            LoaderReadyChip.Visibility = Visibility.Collapsed;
            var gameName = _gameConfig.CurrentGameName;
            var scriptMods = service.EnabledScriptModNames();
            // 没有脚本 MOD 的玩家用不上 UE4SS，不打扰；选过「不再提示」的游戏也不再出现
            if (scriptMods.Count == 0 || UiPreferences.LoadUe4ssPromptSuppressed(gameName))
            {
                HideLoaderBar();
                return true;
            }

            var dismissed = string.Equals(_loaderDismissedForGame, gameName, StringComparison.Ordinal);
            var sample = string.Join(UiText.Get("、"), scriptMods.Take(3));
            // 兼容性的话每种情形都带上：官方通用版不是对每款游戏都合适，不能替玩家打包票
            var compatibility = UiText.Get("部分游戏需要 MOD 作者指定的 UE4SS 版本，以 MOD 说明为准。");
            switch (detection.State, detection.Problem)
            {
                case (Ue4ssInstallState.Incomplete, Ue4ssProblem.MissingCore):
                    ShowLoaderBar(LoaderAction.InstallUe4ss, dismissed,
                        UiText.Get("UE4SS 安装不完整：找不到 UE4SS.dll"),
                        UiText.Get("脚本 MOD 不会生效，游戏启动时还可能弹出报错。常见原因是 UE4SS.dll 被杀毒软件删除。点「一键安装」从 GitHub 官方重新装一份。") + compatibility,
                        UiText.Get("一键安装"));
                    break;

                case (Ue4ssInstallState.Incomplete, _):
                    ShowLoaderBar(LoaderAction.InstallUe4ss, dismissed,
                        UiText.Get("UE4SS 安装不完整：缺少代理 DLL"),
                        UiText.Get("游戏目录里有 UE4SS，但没有把它带起来的代理 DLL（如 dwmapi.dll），游戏启动时不会加载它。点「一键安装」从 GitHub 官方重新装一份。") + compatibility,
                        UiText.Get("一键安装"));
                    break;

                default:
                    ShowLoaderBar(LoaderAction.InstallUe4ss, dismissed,
                        UiText.Get("已启用的脚本 MOD 需要 UE4SS 才能生效"),
                        UiText.Interpolate($"没有检测到 UE4SS，{scriptMods.Count} 个脚本 MOD（{sample}）装好了也不会被游戏加载。点「一键安装」从 GitHub 官方下载并装好，之后可以像普通 MOD 一样停用或卸载。") + compatibility,
                        UiText.Get("一键安装"));
                    break;
            }
            LoaderNeverButton.Visibility = Visibility.Visible;
            return true;
        }

        /// <summary>「我已自行安装，不再提示」：按游戏记住，之后这款游戏不再出现安装 UE4SS 的提示条。</summary>
        private void LoaderNever_Click(object sender, RoutedEventArgs e)
            => SafeEvent.Run(this, () =>
            {
                UiPreferences.SaveUe4ssPromptSuppressed(_gameConfig.CurrentGameName, true);
                HideLoaderBar();
                ShowToast(UiText.Get("已记住：这款游戏不再提示安装 UE4SS"));
                return Task.CompletedTask;
            }, _logger, "关闭 UE4SS 安装提示");

        /// <summary>
        /// 安装 UE4SS 的完整流程（查新 → 确认 → 下载校验 → 导入成插件包并部署）。
        /// 状态条和导入预览框都走这里；<paramref name="owner"/> 是提示框挂靠的窗口。
        /// </summary>
        /// <returns>是否装好。</returns>
        internal async Task<bool> InstallUe4ssAsync(Window owner)
        {
            var service = Ue4ssLoaderService;
            if (service == null || _loaderBusy) return false;

            _loaderBusy = true;
            LoaderInstallButton.IsEnabled = false;
            LoaderLaterButton.IsEnabled = false;
            LoaderNeverButton.IsEnabled = false;
            try
            {
                Ue4ssRelease? release;
                while (true)
                {
                    LoaderStatusNotes.Text = UiText.Get("正在查询 GitHub 上的最新版本...");
                    release = await service.GetLatestReleaseAsync();
                    if (release != null) break;
                    if (!OfferUe4ssManualDownload(owner, UiText.Get("连不上 GitHub，查不到 UE4SS 的最新版本。"))) return false;
                }

                // 下载前说清楚下的是什么、从哪来、多大，以及它不一定适合这款游戏
                var sizeText = Core.Utils.FileSizeFormatter.Format(release.Size);
                var confirm = CyberMessageBox.Show(owner,
                    UiText.Interpolate($"将下载并安装 UE4SS {release.DisplayVersion}：\n\n文件：{release.AssetName}（{sizeText}）\n来源：GitHub 官方发布 UE4SS-RE/RE-UE4SS\n\n下载后会校验文件完整性，再作为插件装进游戏本体所在的文件夹，之后可以像普通 MOD 一样停用或卸载。\n\n请注意：这是官方通用版。部分游戏需要 MOD 作者指定的版本或改过的配置，请以 MOD 说明为准；装上后如果游戏打不开或闪退，在列表里停用「UE4SS」即可恢复。"),
                    UiText.Get("安装 UE4SS"), MessageBoxButton.YesNo, MessageBoxImage.Question,
                    yesText: UiText.Get("下载并安装"), noText: UiText.Get("取消"));
                if (confirm != MessageBoxResult.Yes) return false;

                string archive;
                while (true)
                {
                    var progress = new Progress<double>(p =>
                        LoaderStatusNotes.Text = UiText.Interpolate($"正在下载 UE4SS... {p:P0}"));
                    try
                    {
                        archive = await service.DownloadAsync(release, progress);
                        break;
                    }
                    catch (InvalidOperationException ex)
                    {
                        _logger?.LogWarning(ex, "下载 UE4SS 失败");
                        if (!OfferUe4ssManualDownload(owner, UiText.Get("从 GitHub 下载 UE4SS 失败，可能是网络连不上 GitHub。"))) return false;
                    }
                }

                LoaderStatusNotes.Text = UiText.Get("正在安装...");
                OperationResult result;
                try
                {
                    result = await _vm.InstallLoaderPackageAsync(archive, null);
                }
                finally
                {
                    // 包已导进仓库（或导入失败），下载的那份不再需要，别留在系统盘的临时目录里。
                    service.DiscardDownload(archive);
                }
                if (!result.Success)
                {
                    CyberMessageBox.Show(owner, result.Error ?? UiText.Get("原因未知，详细信息请查看日志。"),
                        UiText.Get("安装 UE4SS 失败"), MessageBoxButton.OK, MessageBoxImage.Warning);
                    return false;
                }

                UpdateNavCounts();
                ShowToast(UiText.Interpolate($"UE4SS {release.DisplayVersion} 已安装"));
                return true;
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "安装 UE4SS 失败");
                CyberMessageBox.Show(owner, ex.Message, UiText.Get("安装 UE4SS 失败"),
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
            finally
            {
                _loaderBusy = false;
                LoaderInstallButton.IsEnabled = true;
                LoaderLaterButton.IsEnabled = true;
                LoaderNeverButton.IsEnabled = true;
                UpdateModCountText(); // 内部会刷新加载器状态
            }
        }

        /// <summary>
        /// 连不上 GitHub 时的出路：重试，或者打开官方发布页手动下载后把压缩包拖进来
        /// （拖进来的压缩包走同一条导入流水线，照样被识别为 UE4SS 本体、装到游戏本体旁边）。
        /// UE4SS 没有网盘备份，这里不假装有。
        /// </summary>
        /// <returns>玩家是否选了重试。</returns>
        private bool OfferUe4ssManualDownload(Window owner, string reason)
        {
            var choice = CyberMessageBox.Show(owner,
                UiText.Interpolate($"{reason}\n\n可以点「重试」再试一次；也可以手动下载：打开 UE4SS 官方发布页，下载名字形如 UE4SS_v4.0.0.zip 的压缩包（不要下 zDEV 开头的开发版），下载后直接拖进管理器窗口即可，不用解压。"),
                UiText.Get("安装 UE4SS"), MessageBoxButton.YesNoCancel, MessageBoxImage.Warning,
                yesText: UiText.Get("重试"), noText: UiText.Get("取消"), cancelText: UiText.Get("打开下载页"));
            if (choice == MessageBoxResult.Yes) return true;
            if (choice != MessageBoxResult.Cancel) return false;

            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = Ue4ssLoader.ReleasesPageUrl, UseShellExecute = true,
                });
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "打开 UE4SS 发布页失败");
                CyberMessageBox.Show(owner,
                    UiText.Interpolate($"无法打开浏览器，请手动复制此链接访问：\n\n{Ue4ssLoader.ReleasesPageUrl}"),
                    UiText.Get("安装 UE4SS"), MessageBoxButton.OK, MessageBoxImage.Information);
            }
            return false;
        }
    }
}
