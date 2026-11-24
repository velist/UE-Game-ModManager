using UEModManager.Localization;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using UEModManager.Services.Detection;
using UEModManager.Models;
using UEModManager.Services;
using UEModManager.Services.Import;

namespace UEModManager.Views
{
    public partial class ImportConfirmDialog : Window
    {
        private readonly PackageImportService _importService;
        private readonly PackageRepository _packageRepo;
        private readonly ProfileService _profileService;
        private readonly GameConfigService _gameConfig;
        private readonly List<FileEntry> _fileEntries = [];

        /// <summary>用户选择导入的文件路径。</summary>
        public List<string> FilePaths { get; set; } = [];

        /// <summary>导入完成后的结果列表。</summary>
        public List<PackageImportResult>? ImportResults { get; private set; }

        public ImportConfirmDialog(
            PackageImportService importService,
            PackageRepository packageRepo,
            ProfileService profileService,
            GameConfigService gameConfig)
        {
            InitializeComponent();
            _importService = importService;
            _packageRepo = packageRepo;
            _profileService = profileService;
            _gameConfig = gameConfig;
            Loaded += OnLoaded;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            LoadProfiles();
            AnalyzeFiles();
            UpdateDeployPaths();
            _ = StartPreviewAsync();
        }

        private void LoadProfiles()
        {
            var profiles = _profileService.GetProfiles();
            ProfileSelector.Items.Clear();
            foreach (var p in profiles)
            {
                ProfileSelector.Items.Add(new ComboBoxItem
                {
                    Content = p.Name,
                    Tag = p.Id,
                    IsSelected = p.IsActive
                });
            }
            if (ProfileSelector.SelectedItem == null && ProfileSelector.Items.Count > 0)
                ProfileSelector.SelectedIndex = 0;
        }

        private void AnalyzeFiles()
        {
            _fileEntries.Clear();
            FileListPanel.Children.Clear();

            if (FilePaths.Count == 0) return;

            // 判断是否为压缩包
            if (FilePaths.Count == 1)
            {
                var ext = Path.GetExtension(FilePaths[0]).ToLowerInvariant();
                if (ext is ".zip" or ".rar" or ".7z")
                {
                    ArchiveInfoCard.Visibility = Visibility.Visible;
                    ArchiveFileName.Text = Path.GetFileName(FilePaths[0]);
                    var fi = new FileInfo(FilePaths[0]);
                    ArchiveFileInfo.Text = UiText.Interpolate($"压缩包 · {UEModManager.Core.Utils.FileSizeFormatter.Format(fi.Length)}");
                }
                else
                {
                    ArchiveInfoCard.Visibility = Visibility.Collapsed;
                }
            }
            else
            {
                ArchiveInfoCard.Visibility = Visibility.Collapsed;
            }

            // 分析每个文件（逐行入场，见 AddFileRow）
            Infrastructure.MotionAssist.ArmEntrance();
            foreach (var path in FilePaths)
            {
                // 与导入流水线同一套规则，确认框里显示的类型就是导入后的类型
                var kind = PackageKindDetector.DetectByExtension(path);
                var fi = new FileInfo(path);
                var entry = new FileEntry
                {
                    FilePath = path,
                    FileName = Path.GetFileName(path),
                    Kind = kind,
                    Size = fi.Exists ? fi.Length : 0,
                    // 疑似游戏原版文件默认不导入：导入后一启用就会覆盖原版，游戏可能起不来。玩家仍可手动勾上
                    ShouldImport = !GameOriginalFileDetector.LooksLikeGameOriginal(path)
                };
                _fileEntries.Add(entry);
                AddFileRow(entry);
            }

            UpdateTargetPathPanel();
            CheckConflicts();
        }

        /// <summary>
        /// 安装位置由导入规则决定，玩家不必填安装目录。
        /// 判据在引擎档案里（<see cref="EngineProfile.LayoutDecidesInstallPath"/>）：按游戏根布局导入的游戏
        /// （上古卷轴5 / 赛博朋克2077）与自带布局规则的引擎（RE 的 natives/、reframework/，GTA5 的 Gta5ModLayout）。
        /// 这里不要按引擎枚举判断：导入服务读的是同一个值，界面再列一份名单迟早和它对不上。
        /// </summary>
        private bool LayoutDecidesTargetPath => _gameConfig.CurrentEngineProfile.LayoutDecidesInstallPath;

        private void UpdateTargetPathPanel()
        {
            var hasNonMod = !LayoutDecidesTargetPath
                && _fileEntries.Any(f => f.Kind != PackageKind.Mod && f.ShouldImport);
            TargetPathPanel.Visibility = hasNonMod ? Visibility.Visible : Visibility.Collapsed;
            if (!hasNonMod || !string.IsNullOrWhiteSpace(TargetPathTextBox.Text))
                return;

            // 引擎为某个扩展名声明了固定安装根时优先按它填：RE 的 .lua 只能落
            // reframework/autorun/，按 UE 的 Binaries/Win64 填就是装了个没人读的文件。
            var looseRoot = FirstLoosePayloadRoot();
            TargetPathTextBox.Text = looseRoot
                ?? (_fileEntries.Any(f => f.Kind == PackageKind.Plugin)
                    ? "Binaries/Win64"
                    : "Saved/Config/WindowsNoEditor");
        }

        /// <summary>
        /// 本次待导入文件里第一个"引擎声明了固定安装根"的载荷的位置；没有则 null。
        /// </summary>
        private string? FirstLoosePayloadRoot()
        {
            var roots = _gameConfig.CurrentEngineProfile.LoosePayloadRoots;
            if (roots.Count == 0) return null;

            foreach (var entry in _fileEntries)
            {
                if (!entry.ShouldImport) continue;
                var ext = Path.GetExtension(entry.FilePath).ToLowerInvariant();
                if (roots.TryGetValue(ext, out var root) && !string.IsNullOrWhiteSpace(root))
                    return root;
            }

            return null;
        }

        private void AddFileRow(FileEntry entry)
        {
            var grid = new Grid { Margin = new Thickness(0, 0, 0, 2) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42) });

            var border = new Border
            {
                Background = (Brush)FindResource("SurfaceBrush"),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 8, 12, 8),
                Child = grid
            };

            // 文件名
            var namePanel = new StackPanel { Orientation = Orientation.Horizontal };
            namePanel.Children.Add(new TextBlock
            {
                Text = "\xE8A5",
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 14,
                Foreground = (Brush)FindResource("Text400Brush"),
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
            namePanel.Children.Add(new TextBlock
            {
                Text = entry.FileName,
                FontSize = 13,
                Foreground = (Brush)FindResource("Text200Brush"),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            Grid.SetColumn(namePanel, 0);
            grid.Children.Add(namePanel);

            // 类型标签
            var kindBadge = KindBadge(entry.Kind);
            Grid.SetColumn(kindBadge, 1);
            grid.Children.Add(kindBadge);

            // 大小
            var sizeText = new TextBlock
            {
                Text = UEModManager.Core.Utils.FileSizeFormatter.Format(entry.Size),
                FontSize = 12,
                Foreground = (Brush)FindResource("Text400Brush"),
                TextAlignment = TextAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(sizeText, 2);
            grid.Children.Add(sizeText);

            // 勾选框
            var checkbox = new CheckBox
            {
                IsChecked = entry.ShouldImport,
                Style = (Style)FindResource("CyberCheckBox"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Tag = entry
            };
            checkbox.Checked += (_, _) => { entry.ShouldImport = true; UpdateTargetPathPanel(); UpdateDeployPaths(); RenderPreview(); };
            checkbox.Unchecked += (_, _) => { entry.ShouldImport = false; UpdateTargetPathPanel(); UpdateDeployPaths(); RenderPreview(); };
            Grid.SetColumn(checkbox, 3);
            grid.Children.Add(checkbox);

            Infrastructure.MotionAssist.SetEnter(border, true);
            FileListPanel.Children.Add(border);
        }

        private static Border KindBadge(PackageKind kind)
        {
            var kindColor = kind switch
            {
                PackageKind.Plugin => Color.FromRgb(0xa8, 0x55, 0xf7),
                PackageKind.Config => Color.FromRgb(0xf5, 0x9e, 0x0b),
                _ => Color.FromRgb(0x06, 0xb6, 0xd4)
            };
            var kindLabel = kind switch
            {
                PackageKind.Plugin => UiText.Get("插件"),
                PackageKind.Config => UiText.Get("配置"),
                _ => "MOD"
            };
            return new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0x20, kindColor.R, kindColor.G, kindColor.B)),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(8, 2, 8, 2),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = kindLabel,
                    FontSize = 11,
                    FontWeight = FontWeights.Medium,
                    Foreground = new SolidColorBrush(kindColor)
                }
            };
        }

        private void CheckConflicts()
        {
            // 简单检查：已有同名包
            var existingKeys = new HashSet<string>(
                _packageRepo.GetAllPackages().Select(p => p.PackageKey),
                StringComparer.OrdinalIgnoreCase);

            var conflicts = _fileEntries
                .Where(f => existingKeys.Contains(Path.GetFileNameWithoutExtension(f.FileName)))
                .ToList();

            // 只比了名字，而导入会自动另存为新名字（EnsureUniquePackageKey）——如实说，不说"路径冲突"
            var lines = conflicts
                .Select(c => UiText.Interpolate($"已有同名 MOD「{Path.GetFileNameWithoutExtension(c.FileName)}」，导入后会另存为新名字，不会覆盖"))
                .Concat(_fileEntries
                    .Where(f => GameOriginalFileDetector.LooksLikeGameOriginal(f.FilePath))
                    .Select(f => UiText.Interpolate($"{f.FileName} 看起来是游戏自带的原版文件，不是 MOD，已默认不导入（导入后启用可能让游戏无法启动）")))
                .ToList();

            ConflictWarningPanel.Visibility = lines.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            ConflictWarningText.Text = string.Join(Environment.NewLine, lines);
        }

        // ─── 事件处理 ───

        private void ProfileSelector_SelectionChanged(object sender, SelectionChangedEventArgs e) { }

        private void BackButton_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }

        private async void ConfirmButton_Click(object sender, RoutedEventArgs e)
        {
            var selectedEntries = _fileEntries.Where(f => f.ShouldImport).ToList();
            var toImport = selectedEntries.Select(f => f.FilePath).ToArray();
            if (toImport.Length == 0) return;

            var targetRootPath = LayoutDecidesTargetPath ? null : NormalizeTargetPath(TargetPathTextBox.Text);
            if (!LayoutDecidesTargetPath
                && selectedEntries.Any(f => f.Kind != PackageKind.Mod) && string.IsNullOrWhiteSpace(targetRootPath))
            {
                CyberMessageBox.Show(this, UiText.Get("插件/配置文件需要指定安装目录。"), UiText.Get("缺少目标目录"), MessageBoxButton.OK, MessageBoxImage.Warning);
                TargetPathTextBox.Focus();
                return;
            }

            // 导入必须在后台线程跑：解压 + 落盘整段是同步文件 IO
            // （Directory.EnumerateFiles / File.Copy / SharpCompress 的解压循环都不同步让出），
            // 直接在 UI 线程 await 会把消息泵堵死，遮罩根本渲染不出来，
            // 用户看到的仍然是一个冻住的窗口 —— 只是这次连"卡住"都无从判断。
            // 导入链路（PackageImportService / ObjectStore / PackageRepository / ArchiveExtractor）
            // 里没有任何一处碰 Dispatcher，PackageImported 与 PackagesChanged 也都没有订阅者，
            // 因此整批搬离 UI 线程是安全的。
            ImportLoadingOverlay.Message = UiText.Get("正在导入 MOD...");
            ImportLoadingOverlay.Visibility = Visibility.Visible;
            ConfirmButton.IsEnabled = false;
            List<PackageImportResult>? results;
            try
            {
                // 交回预览：复用它已解压的目录；没选中的输入的解压目录在关窗时随预览一起删除
                var preview = _preview;
                results = await Task.Run(() => _importService.ImportAsync(toImport, targetRootPath, preview));
            }
            catch (Exception ex)
            {
                // 先收起遮罩再报失败：CyberMessageBox 是模态窗口，
                // 让它盖在遮罩上会变成一个点不动的对话框。
                ImportLoadingOverlay.Visibility = Visibility.Collapsed;
                ConfirmButton.IsEnabled = true;
                // 本窗口没有注入 ILogger；Console 已被 App 重定向到日志文件，原始异常只能在这里留证
                try { Console.WriteLine($"[Import] 导入失败: {ex}"); } catch { }
                CyberMessageBox.ShowError(this, "导入", ex);
                Close();
                return;
            }

            ImportLoadingOverlay.Visibility = Visibility.Collapsed;
            ConfirmButton.IsEnabled = true;
            ImportResults = results;
            // 必须在关窗之前报失败：DialogResult 一赋值窗口立刻隐藏，
            // CyberMessageBox 因 owner.IsVisible == false 拿不到 Owner，
            // 提示会落到主窗口后面或屏幕中央（用户看不到，等于没提示）。
            ReportFailedImports(results);
            ReportPlacementWarnings(results);
            DialogResult = true;   // 赋值即关窗，后面不要再 Close()
        }

        /// <summary>
        /// 逐文件的导入失败必须在这里说出来。
        ///
        /// ImportAsync 是"每个文件各自 try"的结构，任何一个文件失败都不会抛，只会在返回的
        /// PackageImportResult 里留一条 ErrorMessage。而调用方只统计 Success 的个数——
        /// 于是"仓库目录不可写导致索引写不进去"这类失败，用户看到的是对话框正常关闭、
        /// 列表里少了几个 MOD，没有任何解释。原因去重后逐行列出：一次导入 20 个文件
        /// 若都因同一个原因失败，不该弹出 20 行一模一样的文字。
        /// </summary>
        private void ReportFailedImports(List<PackageImportResult> results)
        {
            var summary = ImportFailureSummary.Build(
                results.Select(r => (r.Success, r.ErrorMessage)),
                UiText.Get("原因未知，详细信息请查看日志。"));
            if (summary == null) return;

            CyberMessageBox.Show(this,
                UiText.Format(summary.HeaderTemplate, summary.HeaderArguments)
                    + Environment.NewLine + string.Join(Environment.NewLine, summary.Reasons),
                UiText.Get("导入未全部完成"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        /// <summary>
        /// 插件 / 配置的落盘基准，与部署层同源（<see cref="GameConfigService.CurrentPluginRootPath"/>）：
        /// 显示的位置必须就是实际装到的位置，否则玩家照着界面去找文件只会找错目录。
        /// </summary>
        private string PluginRootForDisplay()
        {
            var root = _gameConfig.CurrentPluginRootPath;
            return string.IsNullOrEmpty(root) ? UiText.Get("游戏根目录") : root;
        }

        /// <summary>
        /// 导入成功但装不到有效位置的包（多选一的配置方案、零散脚本）必须当场说清楚，
        /// 不能让玩家带着「导入成功」的印象进游戏才发现不生效。
        /// </summary>
        private void ReportPlacementWarnings(List<PackageImportResult> results)
        {
            var warnings = results
                .Where(r => r.Success && !string.IsNullOrWhiteSpace(r.Warning))
                .Select(r => r.Warning!)
                .Distinct()
                .ToList();
            if (warnings.Count == 0) return;

            CyberMessageBox.Show(this,
                string.Join(Environment.NewLine + Environment.NewLine, warnings),
                UiText.Get("有 MOD 需要你手动处理"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        private void OnCloseWindow(object sender, ExecutedRoutedEventArgs e) => Close();

        // ─── 部署路径检测 ───

        private void UpdateDeployPaths()
        {
            var modPath = _gameConfig.CurrentModPath;
            ModPathText.Text = string.IsNullOrEmpty(modPath) ? UiText.Get("未配置") : modPath;

            var gameName = _gameConfig.CurrentGameName;
            var nonModTargetPath = NormalizeTargetPath(TargetPathTextBox.Text);
            PluginPathText.Text = string.IsNullOrEmpty(nonModTargetPath) ? UiText.Get("未配置") : Path.Combine(PluginRootForDisplay(), nonModTargetPath);
            ConfigPathText.Text = string.IsNullOrEmpty(nonModTargetPath) ? UiText.Get("未配置") : Path.Combine(PluginRootForDisplay(), nonModTargetPath);
            if (LayoutDecidesTargetPath)
            {
                // RE 等由布局规则定位置的引擎：插件/配置按自带的 natives/、reframework/ 路径相对游戏根安装。
                // 基准与部署层同源（CurrentPluginRootPath），显示的就是实际装到的位置。
                var pluginRoot = _gameConfig.CurrentPluginRootPath;
                var gameRoot = string.IsNullOrEmpty(pluginRoot) ? UiText.Get("未配置") : pluginRoot;
                PluginPathText.Text = gameRoot;
                ConfigPathText.Text = gameRoot;
                nonModTargetPath = pluginRoot;
            }

            bool hasMod = _fileEntries.Any(f => f.Kind == PackageKind.Mod && f.ShouldImport);
            bool hasPlugin = _fileEntries.Any(f => f.Kind == PackageKind.Plugin && f.ShouldImport);
            bool hasConfig = _fileEntries.Any(f => f.Kind == PackageKind.Config && f.ShouldImport);

            ModPathRow.Visibility = hasMod ? Visibility.Visible : Visibility.Collapsed;
            PluginPathRow.Visibility = hasPlugin ? Visibility.Visible : Visibility.Collapsed;
            ConfigPathRow.Visibility = hasConfig ? Visibility.Visible : Visibility.Collapsed;

            var warnings = new List<string>();
            if (hasMod && string.IsNullOrEmpty(modPath))
                warnings.Add("MOD");
            if ((hasPlugin || hasConfig) && string.IsNullOrEmpty(nonModTargetPath))
                warnings.Add(UiText.Get("插件/配置"));

            if (warnings.Count > 0)
            {
                PathWarningText.Text = UiText.Interpolate($"{string.Join("、", warnings)}路径未配置，启用 MOD 可能失败");
                PathWarningBorder.Visibility = Visibility.Visible;
            }
            else
            {
                PathWarningBorder.Visibility = Visibility.Collapsed;
            }
        }

        private void EditPath_Click(object sender, MouseButtonEventArgs e)
        {
            OpenGamePathDialog();
        }

        private void ConfigurePath_Click(object sender, RoutedEventArgs e)
        {
            OpenGamePathDialog();
        }

        private void TargetPathPresetBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (TargetPathPresetBox.SelectedItem is not ComboBoxItem item) return;
            var path = item.Tag?.ToString();
            if (string.IsNullOrWhiteSpace(path)) return;

            TargetPathTextBox.Text = path;
        }

        private void TargetPathTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            UpdateDeployPaths();
            if (!_previewRunning && _preview != null) RenderPreview();
        }

        private void OpenGamePathDialog()
        {
            var gameName = _gameConfig.CurrentGameName;
            if (string.IsNullOrEmpty(gameName)) return;

            var dialog = new GamePathDialog(gameName) { Owner = this };
            dialog.ShowDialog();
            UpdateDeployPaths();
        }

        // ─── 工具方法 ───

        private static string NormalizeTargetPath(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return string.Empty;
            return path.Trim().TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                .Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
        }


        private class FileEntry
        {
            public string FilePath { get; init; } = "";
            public string FileName { get; init; } = "";
            public PackageKind Kind { get; init; }
            public long Size { get; init; }
            public bool ShouldImport { get; set; } = true;
        }
    }
}
