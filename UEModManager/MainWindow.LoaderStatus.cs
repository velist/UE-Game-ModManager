using System;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using UEModManager.Localization;
using UEModManager.Services;
using UEModManager.Services.Loaders;
using UEModManager.Models;
using UEModManager.ViewModels;
using UEModManager.Views;

namespace UEModManager
{
    /// <summary>
    /// RE 引擎游戏的 REFramework 状态条：检测 → 一键安装 / 更新。
    ///
    /// 只在当前游戏是 RE 引擎时出现。三种需要玩家处理的状态用状态条（没装、装了别的 dinput8.dll、
    /// 管理器装的版本有更新），已就绪时只在标题旁留一个小标记，不占列表空间。
    /// </summary>
    public partial class MainWindow
    {
        private enum LoaderAction { None, Install, Update, RepairPlacement, InstallUe4ss }

        private LoaderAction _loaderAction;
        private bool _loaderBusy;

        /// <summary>玩家点了「稍后」的游戏：本次运行内不再弹状态条（小标记照常）。</summary>
        private string? _loaderDismissedForGame;

        /// <summary>本次运行查到的最新版（每次运行只查一次，查不到就不提示更新）。</summary>
        private REFrameworkRelease? _latestLoaderRelease;
        private Task<REFrameworkRelease?>? _latestLoaderLookup;

        private REFrameworkService? LoaderService
            => ((App)Application.Current).ServiceProvider?.GetService<REFrameworkService>();

        private ReEnginePlacementRepairService? PlacementRepairService
            => ((App)Application.Current).ServiceProvider?.GetService<ReEnginePlacementRepairService>();

        /// <summary>
        /// 最近一次查到的"装错位置"情况，以及它属于哪个游戏。检查要读部署清单，是异步的：
        /// 状态条先按上次的结果画，查完有变化再重画一次（与查 REFramework 最新版同一个做法）。
        /// </summary>
        private PlacementRepairStatus _placementStatus = PlacementRepairStatus.None;
        private string? _placementStatusGame;
        private bool _placementInspecting;

        private async Task InspectPlacementAsync()
        {
            var service = PlacementRepairService;
            if (service == null || _placementInspecting) return;

            _placementInspecting = true;
            try
            {
                var game = _gameConfig.CurrentGameName;
                PlacementRepairStatus status;
                try
                {
                    status = await service.InspectAsync();
                }
                catch (Exception ex)
                {
                    _logger?.LogWarning(ex, "检查 MOD 安装位置失败");
                    return;
                }

                // 查的途中切了游戏：结果作废，等下一次刷新
                if (!string.Equals(game, _gameConfig.CurrentGameName, StringComparison.Ordinal)) return;
                if (status == _placementStatus && string.Equals(game, _placementStatusGame, StringComparison.Ordinal)) return;

                _placementStatus = status;
                _placementStatusGame = game;
            }
            finally
            {
                _placementInspecting = false;
            }
            RefreshLoaderStatus();
        }

        /// <summary>有装错位置的 MOD 时显示修复条，返回 true（它比 REFramework 的提示优先：位置不对，装了加载器也没用）。</summary>
        private bool ShowPlacementRepairBar()
        {
            var gameName = _gameConfig.CurrentGameName;
            if (!string.Equals(_placementStatusGame, gameName, StringComparison.Ordinal) || !_placementStatus.NeedsRepair)
                return false;

            var dismissed = string.Equals(_loaderDismissedForGame, gameName, StringComparison.Ordinal);
            ShowLoaderBar(LoaderAction.RepairPlacement, dismissed,
                UiText.Get("有 MOD 装在了游戏读不到的位置"),
                UiText.Get("旧版本把一些 MOD 的文件放错了目录，所以显示已启用却不生效。点「一键修复」：自动撤掉放错的文件，再按正确位置重新装好，已启用的 MOD 保持启用。"),
                UiText.Get("一键修复"));
            return true;
        }

        private async Task RepairPlacementAsync()
        {
            var service = PlacementRepairService;
            if (service == null || _loaderBusy) return;

            _loaderBusy = true;
            LoaderInstallButton.IsEnabled = false;
            LoaderLaterButton.IsEnabled = false;
            try
            {
                LoaderStatusNotes.Text = UiText.Get("正在修复 MOD 的安装位置，请稍候...");
                var result = await service.RepairAsync();
                await _vm.RefreshFromRepositoryAsync();
                UpdateNavCounts();

                if (!result.Success)
                {
                    CyberMessageBox.Show(this, result.Error!, UiText.Get("修复没有完成"),
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                _placementStatus = PlacementRepairStatus.None;
                var summary = UiText.Interpolate(
                    $"已修复：{result.RepairedPackages} 个 MOD 换到了正确位置，清掉 {result.RemovedFiles} 个放错的文件。");
                if (result.RemovedPackages > 0)
                    summary += Environment.NewLine + Environment.NewLine + UiText.Interpolate(
                        $"另外从列表里移除了 {result.RemovedPackages} 个只有说明文件（modinfo.ini）的条目，它们装不出任何东西。");
                if (result.KeptFiles.Count > 0)
                    summary += Environment.NewLine + Environment.NewLine + UiText.Interpolate(
                        $"有 {result.KeptFiles.Count} 个文件的内容被改过，没有删除，原样留在游戏目录里。");
                CyberMessageBox.Show(this, summary, UiText.Get("修复完成"), MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "修复 MOD 安装位置失败");
                CyberMessageBox.Show(this, ex.Message, UiText.Get("修复没有完成"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                _loaderBusy = false;
                LoaderInstallButton.IsEnabled = true;
                LoaderLaterButton.IsEnabled = true;
                UpdateModCountText(); // 内部会刷新状态条
            }
        }

        private void RefreshLoaderStatus()
        {
            if (_loaderBusy) return;

            // UE 游戏：加载器是 UE4SS，状态条与小标记共用同一套控件（见 MainWindow.Ue4ssStatus.cs）
            if (RefreshUe4ssStatus()) return;

            var service = LoaderService;
            var detection = service?.Detect();
            if (service == null || detection == null)
            {
                HideLoaderUi();
                return;
            }
            LoaderReadyText.Text = UiText.Get("REFramework 已就绪");

            _ = InspectPlacementAsync();
            var placementBar = ShowPlacementRepairBar();

            var managed = service.FindManagedPackage();
            var gameName = _gameConfig.CurrentGameName;
            var dismissed = string.Equals(_loaderDismissedForGame, gameName, StringComparison.Ordinal);

            switch (detection.State)
            {
                case REFrameworkInstallState.NotInstalled:
                    LoaderReadyChip.Visibility = Visibility.Collapsed;
                    if (placementBar) break;
                    ShowLoaderBar(LoaderAction.Install, dismissed,
                        // 文案不点名游戏：RE 引擎的内置游戏不止生化危机（还有识质存在），自定义游戏也可以选 RE 引擎。
                        UiText.Get("这款游戏的 MOD 需要 REFramework 才能生效"),
                        UiText.Get("没有检测到 REFramework。点「一键安装」自动从 GitHub 官方下载并装好，之后可以像普通 MOD 一样禁用或卸载。"),
                        UiText.Get("一键安装"));
                    break;

                case REFrameworkInstallState.UnknownLoader:
                    LoaderReadyChip.Visibility = Visibility.Collapsed;
                    if (placementBar) break;
                    ShowLoaderBar(LoaderAction.Install, dismissed,
                        UiText.Get("游戏目录里有一个 dinput8.dll，但看起来不是 REFramework"),
                        UiText.Get("这款游戏的 MOD 要靠 REFramework 加载。安装后会替换这个文件，禁用 REFramework 时自动还原。"),
                        UiText.Get("安装 REFramework"));
                    break;

                default:
                    LoaderReadyChip.Visibility = Visibility.Visible;
                    LoaderReadyChip.ToolTip = managed == null
                        ? UiText.Get("检测到已安装的 REFramework（不是通过管理器安装的，管理器不会改动它）")
                        : UiText.Interpolate($"REFramework 由管理器安装：{managed.DisplayName}");

                    if (placementBar)
                    {
                        // 修复条占着状态条，更新提示等修完再说
                    }
                    // 只更新管理器自己装的那一份；Fluffy / 手动装的不接管
                    else if (managed != null && REFrameworkLoader.IsUpdateAvailable(detection.Revision, _latestLoaderRelease))
                    {
                        ShowLoaderBar(LoaderAction.Update, dismissed,
                            UiText.Interpolate($"REFramework 有新版本 {_latestLoaderRelease!.DisplayVersion}"),
                            UiText.Get("游戏更新后旧版 REFramework 常导致闪退或 MOD 失效。更新后旧版仍保留在列表里，新版有问题可以切回去。"),
                            UiText.Get("更新"));
                    }
                    else
                    {
                        HideLoaderBar();
                    }

                    if (managed != null && _latestLoaderRelease == null) _ = LookUpLatestLoaderAsync(service);

                    // 网盘下载后拖进来装的：REFramework 还没运行过（没有配置文件）时替玩家打开松散文件加载。
                    // 已有配置说明玩家运行过、可能自己关了，不去改它。
                    if (managed != null && service.ConfigMissing() && service.EnableLooseFileLoader())
                        _logger?.LogInformation("REFramework 首次安装，已打开 LooseFileLoader");
                    break;
            }
        }

        private void ShowLoaderBar(LoaderAction action, bool dismissed, string title, string notes, string buttonText)
        {
            _loaderAction = action;
            LoaderStatusTitle.Text = title;
            LoaderStatusNotes.Text = notes;
            LoaderInstallButton.Content = buttonText;
            // 「不再提示」只属于 UE4SS 的安装提示，由它自己在显示后打开
            LoaderNeverButton.Visibility = Visibility.Collapsed;
            LoaderStatusBar.BorderBrush = (System.Windows.Media.Brush)FindResource(
                action == LoaderAction.Update ? "StatusGreenBrush" : "ConfigAmberBrush");
            LoaderStatusBar.Visibility = dismissed ? Visibility.Collapsed : Visibility.Visible;
        }

        private void HideLoaderBar()
        {
            _loaderAction = LoaderAction.None;
            LoaderStatusBar.Visibility = Visibility.Collapsed;
            LoaderNeverButton.Visibility = Visibility.Collapsed;
        }

        private void HideLoaderUi()
        {
            HideLoaderBar();
            LoaderReadyChip.Visibility = Visibility.Collapsed;
        }

        private async Task LookUpLatestLoaderAsync(REFrameworkService service)
        {
            _latestLoaderLookup ??= service.GetLatestReleaseAsync();
            var release = await _latestLoaderLookup;
            if (release == null)
            {
                _latestLoaderLookup = null; // 下次刷新时再试
                return;
            }

            _latestLoaderRelease = release;
            RefreshLoaderStatus();
        }

        /// <summary>
        /// 国内网络常连不上 GitHub：备用一份放在百度网盘（REFramework 是 MIT 协议，随包附许可证）。
        /// 网盘没法程序化下载，只能打开链接让玩家下载后拖进来 —— 拖进来的压缩包走同一条导入流水线，
        /// 带着 reframework_revision.txt，照样被识别为管理器装的 REFramework。
        /// </summary>
        private const string LoaderNetdiskUrl = "https://pan.baidu.com/s/1vyP-0xwVYT1la9ksQFRC7A?pwd=6679";
        private const string LoaderNetdiskCode = "6679";

        private void OfferNetdiskFallback(Window owner, string reason)
        {
            var choice = CyberMessageBox.Show(owner,
                UiText.Interpolate($"{reason}\n\n可以改从百度网盘下载（提取码 {LoaderNetdiskCode}，已自动带上）：下载里面的 REFramework 压缩包后，直接拖进管理器窗口即可，不用解压。"),
                UiText.Get("安装 REFramework"), MessageBoxButton.YesNo, MessageBoxImage.Warning,
                yesText: UiText.Get("打开网盘"), noText: UiText.Get("取消"));
            if (choice != MessageBoxResult.Yes) return;

            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo { FileName = LoaderNetdiskUrl, UseShellExecute = true });
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "打开网盘链接失败");
                CyberMessageBox.Show(owner,
                    UiText.Interpolate($"无法打开浏览器，请手动复制此链接访问：\n\n{LoaderNetdiskUrl}"),
                    UiText.Get("安装 REFramework"), MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        private void LoaderLater_Click(object sender, RoutedEventArgs e)
        {
            _loaderDismissedForGame = _gameConfig.CurrentGameName;
            LoaderStatusBar.Visibility = Visibility.Collapsed;
        }

        private async void LoaderInstall_Click(object sender, RoutedEventArgs e)
        {
            if (_loaderAction == LoaderAction.None) return;
            if (_loaderAction == LoaderAction.RepairPlacement)
            {
                await RepairPlacementAsync();
                return;
            }
            if (_loaderAction == LoaderAction.InstallUe4ss)
            {
                await InstallUe4ssAsync(this);
                return;
            }
            await InstallREFrameworkAsync(this, update: _loaderAction == LoaderAction.Update);
        }

        /// <summary>
        /// 安装 / 更新 REFramework 的完整流程（查新 → 确认 → 下载 → 导入部署 → 开 LooseFileLoader）。
        /// 状态条和导入预览框都走这里；<paramref name="owner"/> 是提示框挂靠的窗口，
        /// 从导入预览框调用时提示框必须挂在它上面，否则会被模态框挡住。
        /// </summary>
        /// <returns>是否装好。</returns>
        internal async Task<bool> InstallREFrameworkAsync(Window owner, bool update = false)
        {
            var service = LoaderService;
            if (service == null || _loaderBusy) return false;

            _loaderBusy = true;
            LoaderInstallButton.IsEnabled = false;
            LoaderLaterButton.IsEnabled = false;
            try
            {
                LoaderStatusNotes.Text = UiText.Get("正在查询 GitHub 上的最新版本...");
                var release = _latestLoaderRelease ?? await service.GetLatestReleaseAsync();
                if (release == null)
                {
                    OfferNetdiskFallback(owner, UiText.Get("连不上 GitHub，查不到 REFramework 的最新版本。"));
                    return false;
                }
                _latestLoaderRelease = release;

                // 下载前说清楚下的是什么、从哪来、多大
                var sizeText = Core.Utils.FileSizeFormatter.Format(release.Size);
                var confirm = CyberMessageBox.Show(owner,
                    UiText.Interpolate($"将下载并安装 REFramework {release.DisplayVersion}：\n\n文件：REFramework.zip（{sizeText}）\n来源：GitHub 官方发布 praydog/REFramework-nightly\n\n下载后会校验文件完整性，再作为插件装进游戏目录，并打开松散文件加载（LooseFileLoader）。"),
                    UiText.Get("安装 REFramework"), MessageBoxButton.YesNo, MessageBoxImage.Question,
                    yesText: UiText.Get("下载并安装"), noText: UiText.Get("取消"));
                if (confirm != MessageBoxResult.Yes) return false;

                var progress = new Progress<double>(p =>
                    LoaderStatusNotes.Text = UiText.Interpolate($"正在下载 REFramework... {p:P0}"));
                string archive;
                try
                {
                    archive = await service.DownloadAsync(release, progress);
                }
                catch (InvalidOperationException ex)
                {
                    _logger?.LogWarning(ex, "下载 REFramework 失败");
                    OfferNetdiskFallback(owner, UiText.Get("从 GitHub 下载 REFramework 失败，可能是网络连不上 GitHub。"));
                    return false;
                }

                LoaderStatusNotes.Text = UiText.Get("正在安装...");
                var replaced = update ? service.FindManagedPackage()?.PackageKey : null;
                OperationResult result;
                try
                {
                    result = await _vm.InstallLoaderPackageAsync(archive, replaced);
                }
                finally
                {
                    // 包已导进仓库（或导入失败），下载的那份不再需要，别留在系统盘的临时目录里。
                    service.DiscardDownload(archive);
                }
                if (!result.Success)
                {
                    CyberMessageBox.Show(owner, result.Error ?? UiText.Get("原因未知，详细信息请查看日志。"),
                        UiText.Get("安装 REFramework 失败"), MessageBoxButton.OK, MessageBoxImage.Warning);
                    return false;
                }

                var looseEnabled = service.EnableLooseFileLoader();
                UpdateNavCounts();
                ShowToast(looseEnabled
                    ? UiText.Interpolate($"REFramework {release.DisplayVersion} 已安装，并已打开松散文件加载")
                    : UiText.Interpolate($"REFramework {release.DisplayVersion} 已安装"));
                return true;
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "安装 REFramework 失败");
                CyberMessageBox.Show(owner, ex.Message, UiText.Get("安装 REFramework 失败"),
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
            finally
            {
                _loaderBusy = false;
                LoaderInstallButton.IsEnabled = true;
                LoaderLaterButton.IsEnabled = true;
                UpdateModCountText(); // 内部会刷新加载器状态
            }
        }
    }
}
