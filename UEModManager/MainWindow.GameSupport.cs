using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using UEModManager.Infrastructure;
using UEModManager.Localization;
using UEModManager.Services;
using UEModManager.Views;

namespace UEModManager
{
    /// <summary>
    /// 上古卷轴5 / 赛博朋克2077 的专属界面：顶部体检条、侧边栏「插件顺序 / 前置框架」页、MOD 列表上的前置标记。
    /// 仓库每次刷新（启用、禁用、导入、切游戏）后重新检测，检测在后台线程跑，不卡界面。
    /// </summary>
    public partial class MainWindow
    {
        private GameSupportService? _gameSupport;
        private GameSupportReport _gameReport = GameSupportReport.None;
        private bool _gameSupportPageOpen;
        private int _gameReportGeneration;

        private void InitializeGameSupport(IServiceProvider sp)
        {
            _gameSupport = sp.GetService<GameSupportService>();
            GameHealth.ActionRequested += OnGameSupportAction;
            GameSupportPage.ActionRequested += OnGameSupportAction;
        }

        /// <summary>重新检测并刷新体检条、侧边栏角标、专属页与 MOD 标记。</summary>
        private async Task RefreshGameSupportAsync()
        {
            if (_gameSupport == null) return;
            var generation = ++_gameReportGeneration;
            var kind = _gameSupport.CurrentKind;
            if (kind == GameSupportKind.None)
            {
                ApplyGameSupport(GameSupportReport.None);
                return;
            }

            GameSupportReport report;
            try
            {
                report = await Task.Run(_gameSupport.BuildReportAsync);
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "[GameSupport] 检测失败");
                report = new GameSupportReport { Kind = kind, Error = ex.Message };
            }
            // 期间又刷新过一次（连点启用），只用最新那次的结果。
            if (generation != _gameReportGeneration) return;
            ApplyGameSupport(report);
        }

        private void ApplyGameSupport(GameSupportReport report)
        {
            _gameReport = report;
            var visible = report.Kind != GameSupportKind.None;

            GameHealthHost.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            NavGameSupport.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            if (visible)
            {
                GameHealth.Render(report);
                NavGameSupportText.Text = GameSupportPanel.PageTitle(report.Kind);
                var issues = report.IssueCount;
                NavGameSupportBadge.Visibility = issues > 0 ? Visibility.Visible : Visibility.Collapsed;
                NavGameSupportBadgeText.Text = issues.ToString();
                GameSupportPage.Render(report);
            }
            else
            {
                CloseGameSupportPage();
            }

            foreach (var mod in _vm.AllMods)
            {
                if (report.Badges.TryGetValue(mod.RealName, out var badge))
                {
                    mod.SupportBadgeText = badge.Text;
                    mod.SupportBadgeIsProblem = badge.IsProblem;
                    mod.SupportBadgeTooltip = badge.Tooltip;
                }
                else
                {
                    mod.SupportBadgeText = null;
                    mod.SupportBadgeIsProblem = false;
                    mod.SupportBadgeTooltip = null;
                }
            }
        }

        private void NavGameSupport_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            OpenGameSupportPage();
        }

        private void OpenGameSupportPage()
        {
            if (_gameReport.Kind == GameSupportKind.None) return;
            _gameSupportPageOpen = true;
            CategoryList.SelectedItem = null;
            _activeNavTag = "";
            UpdateNavHighlight();

            GameSupportPage.Visibility = Visibility.Visible;
            SubHeaderBar.Visibility = Visibility.Collapsed;
            UpdateEmptyState();
            UpdateGameSupportNavHighlight();
            // 打开时顺手重新检测一次：玩家可能刚在外面装了 SKSE、或者 Steam 刚更新了游戏。
            _ = RefreshGameSupportAsync();
        }

        /// <summary>回到 MOD 列表（点侧边栏其他项时调用）。</summary>
        private void CloseGameSupportPage()
        {
            if (!_gameSupportPageOpen) return;
            _gameSupportPageOpen = false;
            GameSupportPage.Visibility = Visibility.Collapsed;
            SubHeaderBar.Visibility = Visibility.Visible;
            UpdateEmptyState();
            UpdateGameSupportNavHighlight();
        }

        /// <summary>专属页打开时，卡片/列表/空状态都让位。<see cref="UpdateEmptyState"/> 开头调用。</summary>
        private bool HideModViewsForGameSupportPage()
        {
            if (!_gameSupportPageOpen) return false;
            ModsCardView.Visibility = Visibility.Collapsed;
            ModsListViewContainer.Visibility = Visibility.Collapsed;
            EmptyStatePanel.Visibility = Visibility.Collapsed;
            return true;
        }

        private void UpdateGameSupportNavHighlight()
        {
            var active = (Color)FindResource("SurfaceHoverColor");
            MotionAssist.AnimateBackground(NavGameSupport, _gameSupportPageOpen ? active : Colors.Transparent);
            var brush = (Brush)FindResource(_gameSupportPageOpen ? "PrimaryLightBrush" : "Text500Brush");
            NavGameSupportText.Foreground = brush;
            NavGameSupportIcon.Stroke = brush;
        }

        private void OnGameSupportAction(object? sender, GameSupportActionEventArgs e)
        {
            SafeEvent.Run(this, async () =>
            {
                switch (e.Action)
                {
                    case GameSupportAction.ShowPage:
                        OpenGameSupportPage();
                        break;
                    case GameSupportAction.FixPlugins:
                        if (_gameReport.Plugins != null
                            && await GameSupportPrompts.OfferPluginFixAsync(this, _gameReport.Plugins, keys => _vm.EnablePackagesAsync(keys)))
                        {
                            ShowToast(UiText.Get("已启用缺少的前置，插件顺序已整理好"));
                        }
                        await RefreshGameSupportAsync();
                        break;
                    case GameSupportAction.SkseHelp:
                        if (_gameReport.Skse != null
                            && GameSupportPrompts.AskSkseMismatch(this, _gameReport.Skse) == SkseMismatchChoice.LaunchWithoutSkse)
                        {
                            OpenLaunchCenter(launchWithoutSkse: true);
                        }
                        break;
                    case GameSupportAction.OpenUrl:
                        if (e.Argument != null && !ExternalLinks.Open(e.Argument))
                            CyberMessageBox.Show(this, UiText.Format("没能打开浏览器，请手动访问：\n{0}", e.Argument),
                                UiText.Get("打开链接"), MessageBoxButton.OK, MessageBoxImage.Information);
                        break;
                    case GameSupportAction.EnablePackage:
                        if (e.Argument != null)
                        {
                            var result = await _vm.EnablePackagesAsync([e.Argument]);
                            if (!result.Success) ShowOperationFailure(result, UiText.Get("启用失败"));
                            else ShowToast(UiText.Get("已启用，前置框架装好了"));
                            await RefreshGameSupportAsync();
                        }
                        break;
                    case GameSupportAction.Import:
                        await OpenImportWizardAsync();
                        break;
                }
            }, _logger, UiText.Get("处理游戏问题"));
        }

        /// <summary>打开启动中心；<paramref name="launchWithoutSkse"/> 时打开即以原版主程序启动（SKSE 版本不匹配的退路）。</summary>
        private void OpenLaunchCenter(bool launchWithoutSkse = false)
        {
            var sp = ((App)Application.Current).ServiceProvider;
            if (sp == null) return;
            var launchWindow = sp.GetRequiredService<LaunchCenterWindow>();
            launchWindow.Owner = this;
            launchWindow.EnablePackagesAsync = keys => _vm.EnablePackagesAsync(keys);
            launchWindow.LaunchWithoutSkseOnOpen = launchWithoutSkse;
            launchWindow.Initialize();
            launchWindow.ShowDialog();
            // 启动中心里可能"一键修好"启用了 MOD，回来后体检条要跟上。
            _ = RefreshGameSupportAsync();
        }
    }
}
