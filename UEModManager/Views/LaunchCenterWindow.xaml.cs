using UEModManager.Localization;
using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.Extensions.Logging;
using UEModManager.Infrastructure;
using UEModManager.Services;
using UEModManager.Services.Conflict;
using UEModManager.Services.Launch;
using UEModManager.ViewModels;

namespace UEModManager.Views
{
    public partial class LaunchCenterWindow : Window
    {
        private readonly LaunchViewModel _vm;
        private readonly GameSupportService _gameSupport;

        /// <summary>
        /// 由主窗口注入：按包键启用 MOD（走主界面同一套部署与刷新）。老滚缺前置时"一键修好"用它。
        /// </summary>
        public Func<System.Collections.Generic.IReadOnlyList<string>, System.Threading.Tasks.Task<Models.OperationResult>>? EnablePackagesAsync { get; set; }

        /// <summary>打开即以原版主程序启动（SKSE 版本不匹配时玩家选了"先不用 SKSE 玩"）。在 <see cref="Initialize"/> 之前设置。</summary>
        public bool LaunchWithoutSkseOnOpen { get; set; }

        public LaunchCenterWindow(
            LaunchOrchestrator launcher,
            ProfileService profileService,
            GameConfigService gameConfig,
            ConflictModuleService conflictModule,
            GameSupportService gameSupport,
            ILogger<LaunchCenterWindow> logger)
        {
            InitializeComponent();
            _gameSupport = gameSupport;

            _vm = new LaunchViewModel(launcher, profileService, gameConfig, conflictModule, logger);
            _vm.PropertyChanged += Vm_PropertyChanged;
        }

        public void Initialize()
        {
            _vm.Initialize();
            UpdateUI();
            _ = _vm.RunConflictPreCheckAsync();
            if (LaunchWithoutSkseOnOpen)
                Loaded += (_, _) => SafeEvent.Run(this, () => RunLaunchAsync(skipPreferredLauncher: true), null, UiText.Get("启动游戏"));
        }

        private void UpdateUI()
        {
            TitleText.Text = _vm.StatusTitle;
            SubtitleText.Text = _vm.StatusSubtitle;
            SidebarProfileText.Text = UiText.Interpolate($"方案: {_vm.ProfileName}");
            SidebarGameInfo.Text = GameDisplayNames.For(_vm.GameName);
            LastLaunchText.Text = _vm.LastLaunchInfo;
            ModCountText.Text = _vm.ModCountInfo;
            LastEventText.Text = UiText.Interpolate($"上次事件: {_vm.LastEventInfo}");
            UpdateLaunchMethod();

            RebuildCheckList();
        }

        private void UpdateLaunchMethod()
        {
            LaunchMethodText.Text = _vm.LaunchMethodInfo;
            SwitchLaunchMethodLink.Text = _vm.SwitchLaunchMethodText;
            SwitchLaunchMethodLink.Visibility = string.IsNullOrEmpty(_vm.SwitchLaunchMethodText)
                ? Visibility.Collapsed
                : Visibility.Visible;
        }

        private void RebuildCheckList()
        {
            CheckListPanel.Children.Clear();

            for (int i = 0; i < _vm.Steps.Count; i++)
            {
                var step = _vm.Steps[i];
                if (i > 0)
                {
                    // 分隔线
                    CheckListPanel.Children.Add(new Border
                    {
                        Height = 1,
                        Background = FindResource("CyberBorderBrush") as Brush,
                        Margin = new Thickness(0, 8, 0, 8)
                    });
                }

                var row = CreateStepRow(step);
                CheckListPanel.Children.Add(row);
            }
        }

        private UIElement CreateStepRow(LaunchStepItem step)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.Margin = new Thickness(0, 2, 0, 2);

            // 状态图标
            var icon = CreateStatusIcon(step.Status);
            Grid.SetColumn(icon, 0);
            grid.Children.Add(icon);

            // 步骤名称
            var nameText = new TextBlock
            {
                Text = step.DisplayName,
                FontSize = 13,
                Foreground = (Brush)FindResource("Text200Brush"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 0)
            };
            Grid.SetColumn(nameText, 1);
            grid.Children.Add(nameText);

            // 状态标签
            var statusBadge = CreateStatusBadge(step.Status);
            Grid.SetColumn(statusBadge, 2);
            grid.Children.Add(statusBadge);

            return grid;
        }

        private UIElement CreateStatusIcon(StepItemStatus status)
        {
            var color = status switch
            {
                StepItemStatus.Passed => (Color)ColorConverter.ConvertFromString("#22c55e"),
                StepItemStatus.Warning => (Color)ColorConverter.ConvertFromString("#f97316"),
                StepItemStatus.Failed => (Color)ColorConverter.ConvertFromString("#ef4444"),
                StepItemStatus.Running => (Color)ColorConverter.ConvertFromString("#06b6d4"),
                _ => (Color)ColorConverter.ConvertFromString("#71717a")
            };

            if (status == StepItemStatus.Passed)
            {
                // 勾号图标
                var canvas = new Canvas { Width = 16, Height = 16 };
                var path = new System.Windows.Shapes.Path
                {
                    Data = Geometry.Parse("M3 8.5L6.5 12L13 4"),
                    Stroke = new SolidColorBrush(color),
                    StrokeThickness = 2,
                    StrokeLineJoin = PenLineJoin.Round,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round
                };
                canvas.Children.Add(path);
                return new Viewbox { Width = 16, Height = 16, Child = canvas, VerticalAlignment = VerticalAlignment.Center };
            }

            if (status == StepItemStatus.Warning)
            {
                // 警告三角
                var canvas = new Canvas { Width = 16, Height = 16 };
                var path = new System.Windows.Shapes.Path
                {
                    Data = Geometry.Parse("M8 1L15 14H1L8 1Z M8 6V9 M8 11V12"),
                    Stroke = new SolidColorBrush(color),
                    StrokeThickness = 1.5,
                    Fill = Brushes.Transparent,
                    StrokeLineJoin = PenLineJoin.Round
                };
                canvas.Children.Add(path);
                return new Viewbox { Width = 16, Height = 16, Child = canvas, VerticalAlignment = VerticalAlignment.Center };
            }

            if (status == StepItemStatus.Failed)
            {
                // X 图标
                var canvas = new Canvas { Width = 16, Height = 16 };
                var path = new System.Windows.Shapes.Path
                {
                    Data = Geometry.Parse("M4 4L12 12M12 4L4 12"),
                    Stroke = new SolidColorBrush(color),
                    StrokeThickness = 2,
                    StrokeLineJoin = PenLineJoin.Round,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round
                };
                canvas.Children.Add(path);
                return new Viewbox { Width = 16, Height = 16, Child = canvas, VerticalAlignment = VerticalAlignment.Center };
            }

            // Running / Pending: 圆点
            var dot = new Ellipse
            {
                Width = 8, Height = 8,
                Fill = new SolidColorBrush(color),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            return new Border { Width = 16, Height = 16, Child = dot, VerticalAlignment = VerticalAlignment.Center };
        }

        private UIElement CreateStatusBadge(StepItemStatus status)
        {
            var (text, bgColor, fgColor) = status switch
            {
                StepItemStatus.Passed => (UiText.Get("通过"), "#1a22c55e", "#22c55e"),
                StepItemStatus.Warning => (UiText.Get("警告"), "#1af97316", "#f97316"),
                StepItemStatus.Failed => (UiText.Get("失败"), "#1aef4444", "#ef4444"),
                StepItemStatus.Running => (UiText.Get("运行中"), "#1a06b6d4", "#06b6d4"),
                _ => (UiText.Get("等待"), "#1a71717a", "#71717a")
            };

            return new Border
            {
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(bgColor)),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(8, 3, 8, 3),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = text,
                    FontSize = 11,
                    FontWeight = FontWeights.Medium,
                    Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(fgColor))
                }
            };
        }

        private void Vm_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            Dispatcher.Invoke(() =>
            {
                switch (e.PropertyName)
                {
                    case nameof(LaunchViewModel.StatusTitle):
                        TitleText.Text = _vm.StatusTitle;
                        break;
                    case nameof(LaunchViewModel.StatusSubtitle):
                        SubtitleText.Text = _vm.StatusSubtitle;
                        break;
                    case nameof(LaunchViewModel.IsLaunching):
                        ProgressArea.Visibility = _vm.IsLaunching ? Visibility.Visible : Visibility.Collapsed;
                        LaunchButton.IsEnabled = !_vm.IsLaunching;
                        LaunchButton.Opacity = _vm.IsLaunching ? 0.5 : 1.0;
                        break;
                    case nameof(LaunchViewModel.CanLaunch):
                        LaunchButton.IsEnabled = _vm.CanLaunch;
                        LaunchButton.Opacity = _vm.CanLaunch ? 1.0 : 0.5;
                        break;
                    case nameof(LaunchViewModel.ConflictGroupCount):
                        RebuildCheckList();
                        break;
                    case nameof(LaunchViewModel.LaunchMethodInfo):
                    case nameof(LaunchViewModel.SwitchLaunchMethodText):
                        UpdateLaunchMethod();
                        break;
                    // 预检失败同样要重画：失败时 ConflictGroupCount 停在 0 不会触发上面那条，
                    // 清单就会一直显示预置的"无 MOD 冲突"
                    case nameof(LaunchViewModel.ConflictPreCheckError):
                        RebuildCheckList();
                        break;
                }
            });
        }

        private void LaunchButton_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            SafeEvent.Run(this, () => RunLaunchAsync(skipPreferredLauncher: false), null, UiText.Get("启动游戏"));
        }

        /// <summary>
        /// 点一次「启动」的完整流程。每种拦路的情况最多替玩家处理一次再重试，免得来回弹框：
        /// 虚拟加载失败 → 可改用复制方式；老滚缺前置 → 一键补上；SKSE 版本不匹配 → 可先不用 SKSE；
        /// 游戏程序秒退且装在 Steam 里 → 可改为通过 Steam 启动。
        ///
        /// 最后一种只会出现在"直接运行游戏主程序"时：走虚拟加载、运行加载器（skse64_loader）或
        /// 游戏规定入口（GTA5）的启动不能交给 Steam，VM 不会给出 <see cref="LaunchAdvice.SwitchToSteam"/>。
        /// </summary>
        private async System.Threading.Tasks.Task RunLaunchAsync(bool skipPreferredLauncher)
        {
            if (_vm.IsLaunching) return;

            var forceCopy = false;
            ProgressText.Text = skipPreferredLauncher ? UiText.Get("正在不通过 SKSE 启动...") : UiText.Get("正在启动...");
            var session = await _vm.LaunchGameAsync(skipPreferredLauncher: skipPreferredLauncher);

            if (session is { Success: false, UsedVirtualDeployment: true, CanFallbackToCopy: true }
                && OfferCopyFallback(session))
            {
                forceCopy = true;
                ProgressText.Text = UiText.Get("正在用复制方式启动...");
                session = await _vm.LaunchGameAsync(forceCopyDeployment: true, skipPreferredLauncher: skipPreferredLauncher);
            }

            // 老滚启动前被拦下：给能直接解决的出路，处理完自动重试一次。
            if (session is { Success: false, Blocker: Models.LaunchBlocker.SkyrimPlugins })
            {
                var report = await System.Threading.Tasks.Task.Run(_gameSupport.BuildReportAsync);
                if (report.Plugins != null
                    && await GameSupportPrompts.OfferPluginFixAsync(this, report.Plugins, EnablePackagesAsync))
                {
                    ProgressText.Text = UiText.Get("前置已补上，正在重新启动...");
                    session = await _vm.LaunchGameAsync(forceCopyDeployment: forceCopy, skipPreferredLauncher: skipPreferredLauncher);
                }
            }
            if (session is { Success: false, Blocker: Models.LaunchBlocker.SkseVersionMismatch })
            {
                var report = await System.Threading.Tasks.Task.Run(_gameSupport.BuildReportAsync);
                if (report.Skse != null
                    && GameSupportPrompts.AskSkseMismatch(this, report.Skse) == SkseMismatchChoice.LaunchWithoutSkse)
                {
                    skipPreferredLauncher = true;
                    ProgressText.Text = UiText.Get("正在不通过 SKSE 启动...");
                    session = await _vm.LaunchGameAsync(forceCopyDeployment: forceCopy, skipPreferredLauncher: true);
                }
            }

            // 游戏程序秒退且这款游戏装在 Steam 里：一键改为通过 Steam 启动并重试一次。
            // "已通知 Steam 但还没看到游戏"不弹框 —— 游戏很可能马上就出现，说明留在窗口里即可。
            if (session is { Success: false } && _vm.LastAdvice == LaunchAdvice.SwitchToSteam)
            {
                RebuildCheckList();
                RefreshAfterLaunch();

                var answer = CyberMessageBox.Show(this,
                    "游戏程序刚打开就自己退出了。这款游戏装在 Steam 里，通常需要由 Steam 来启动。\n\n要改为通过 Steam 启动并再试一次吗？",
                    "游戏没有启动起来", MessageBoxButton.YesNo, MessageBoxImage.Warning,
                    yesText: "通过 Steam 启动", noText: "暂不");
                if (answer != MessageBoxResult.Yes) return;

                await _vm.ApplyAdviceAsync(LaunchAdvice.SwitchToSteam);
                ProgressText.Text = UiText.Get("正在启动...");
                session = await _vm.LaunchGameAsync(forceCopyDeployment: forceCopy, skipPreferredLauncher: skipPreferredLauncher);
            }

            if (session == null) return;

            RebuildCheckList();
            RefreshAfterLaunch();

            if (session.Success)
            {
                // 启动成功后短暂显示状态，然后关闭窗口
                await System.Threading.Tasks.Task.Delay(1500);
                Close();
            }
        }

        /// <summary>
        /// 虚拟加载失败时问玩家要不要这次改用复制方式启动。疑似被杀毒软件拦截时，同时说明怎么加白名单，
        /// 免得玩家以后每次都只能走复制。
        /// </summary>
        private bool OfferCopyFallback(Models.LaunchSession session)
        {
            var message = new System.Text.StringBuilder();
            message.AppendLine(session.Steps.LastOrDefault(s => s.Status == Models.LaunchStepStatus.Failed)?.Message
                               ?? session.FailureReason ?? UiText.Get("MOD 加载失败。"));
            message.AppendLine();
            if (session.SuspectedAntivirus)
            {
                var vfsFolder = System.IO.Path.Combine(AppContext.BaseDirectory, "vfs");
                message.AppendLine(UiText.Get(
                    "MOD 加载组件需要注入游戏进程，部分杀毒软件会误拦。可以把这个文件夹加入杀毒软件的信任区（白名单）后重试："));
                message.AppendLine(vfsFolder);
                message.AppendLine();
            }
            message.AppendLine(UiText.Get(
                "也可以这次改用复制方式启动：MOD 文件会复制进游戏目录，占用更多空间，游戏目录也不再保持原样。下次正常启动时会自动清理。"));
            message.AppendLine();
            message.Append(UiText.Get("要改用复制方式启动吗？"));

            return CyberMessageBox.Show(this, message.ToString(), UiText.Get("MOD 加载被拦住了"),
                MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;
        }

        /// <summary>启动结束后刷新底部状态与启动方式；标题和说明已由 VM 的属性变更写好，不要用 UpdateUI 重写。</summary>
        private void RefreshAfterLaunch()
        {
            LastEventText.Text = UiText.Interpolate($"上次事件: {_vm.LastEventInfo}");
            UpdateLaunchMethod();
        }

        private void SwitchLaunchMethod_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            SafeEvent.Run(this, async () => await _vm.ToggleLaunchMethodAsync(),
                null, UiText.Get("切换启动方式"));
        }

        private void ShowHistory_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            // 显示启动历史（简单消息框，后续可升级为独立面板）
            var history = _vm.Steps;
            var launcher = (LaunchOrchestrator)typeof(LaunchViewModel)
                .GetField("_launcher", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                .GetValue(_vm)!;

            if (launcher.SessionHistory.Count == 0)
            {
                CyberMessageBox.Show(this, UiText.Get("暂无启动记录。"), UiText.Get("启动历史"), MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var lines = new System.Text.StringBuilder();
            lines.AppendLine(UiText.Get("最近启动记录：\n"));
            foreach (var s in launcher.SessionHistory.Take(10))
            {
                var status = s.Success ? UiText.Get("成功")
                    : s.Outcome == UEModManager.Models.LaunchOutcome.NotConfirmed ? UiText.Get("未确认")
                    : UiText.Get("失败");
                lines.AppendLine($"  [{s.LaunchedAt:MM/dd HH:mm}] {s.GameName}/{s.ProfileName} — {status}");
                if (!s.Success && !string.IsNullOrEmpty(s.FailureReason))
                    lines.AppendLine(UiText.Interpolate($"    原因: {s.FailureReason}"));
            }

            CyberMessageBox.Show(this, lines.ToString(), UiText.Get("启动历史"), MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void OnCloseWindow(object sender, ExecutedRoutedEventArgs e)
        {
            Close();
        }

        private void OnMinimizeWindow(object sender, ExecutedRoutedEventArgs e)
        {
            WindowState = WindowState.Minimized;
        }
    }
}
