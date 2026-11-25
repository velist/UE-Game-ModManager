using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Extensions.DependencyInjection;
using UEModManager.Localization;
using UEModManager.Models;
using UEModManager.Services;
using UEModManager.Services.Gta5;
using UEModManager.Services.Import;
using UEModManager.Services.Loaders;

namespace UEModManager.Views
{
    /// <summary>
    /// 导入预览：打开窗口后在后台把选中的输入按当前游戏的规则试运行一遍导入
    /// （<see cref="PackageImportService.PreviewAsync"/>），确认前就让玩家看到
    /// 会生成哪些包、每类文件装到哪里、哪些会被拒收或跳过、还缺什么前置。
    ///
    /// 试运行与真正导入是同一条流水线，所以这里显示的就是导入后的结果；
    /// 确认时把预览交回导入服务，复用已解压的目录。
    /// </summary>
    public partial class ImportConfirmDialog
    {
        private ImportPreview? _preview;
        private bool _previewRunning;
        private string? _previewError;
        private bool _closed;
        private bool _showSkipped;

        /// <summary>一键安装 REFramework（由主窗口提供，参数是提示框挂靠的窗口）。</summary>
        public Func<Window, Task<bool>>? InstallREFramework { get; set; }

        /// <summary>一键安装 UE4SS（由主窗口提供，参数是提示框挂靠的窗口）。</summary>
        public Func<Window, Task<bool>>? InstallUe4ss { get; set; }

        private async Task StartPreviewAsync()
        {
            Closed += (_, _) =>
            {
                _closed = true;
                _preview?.Dispose();
                _preview = null;
            };

            _previewRunning = true;
            RenderPreview();
            try
            {
                var paths = FilePaths.ToArray();
                var targetRoot = LayoutDecidesTargetPath ? null : NormalizeTargetPath(TargetPathTextBox.Text);
                // 解压与哈希都是同步文件 IO，放到后台线程，窗口照常可操作
                var preview = await Task.Run(() => _importService.PreviewAsync(paths, targetRoot));
                if (_closed)
                {
                    preview.Dispose();
                    return;
                }
                _preview = preview;
            }
            catch (Exception ex)
            {
                // 分析失败不能挡住导入：退回直接导入，结果照旧由导入后的提示报告
                _previewError = ex.Message;
                try { Console.WriteLine($"[ImportPreview] 预览失败: {ex}"); } catch { }
            }
            finally
            {
                _previewRunning = false;
            }

            if (!_closed) RenderPreview();
        }

        private void RenderPreview()
        {
            if (PreviewPanel == null) return; // InitializeComponent 期间的 TextChanged
            PreviewPanel.Children.Clear();

            if (_previewRunning)
            {
                PreviewPanel.Children.Add(Muted(UiText.Get("正在按当前游戏的规则分析，马上就好...")));
                UpdateConfirmState(hasImportable: false);
                return;
            }

            if (_preview == null)
            {
                if (_previewError != null)
                    PreviewPanel.Children.Add(Muted(UiText.Interpolate($"没能提前分析（{_previewError}），仍可以直接导入。")));
                UpdateConfirmState(hasImportable: true);
                return;
            }

            var selected = _fileEntries.Where(f => f.ShouldImport).Select(f => f.FilePath)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var items = _preview.Items.Where(i => selected.Contains(i.SourcePath)).ToList();
            var packages = items.SelectMany(i => i.Results).Where(r => r.Success && r.Package != null)
                .Select(r => r.Package!).ToList();

            PreviewPanel.Children.Add(SectionTitle(packages.Count > 0
                ? UiText.Interpolate($"导入后会得到 {packages.Count} 个包")
                : UiText.Get("导入后会得到")));

            // 前置条件放最前面：缺了它，下面的包装上也不生效
            var targets = packages
                .SelectMany(p => p.Artifacts.Select(a => (p.Kind, a.RelativeTargetPath)))
                .ToList();
            foreach (var prerequisite in ImportPreviewRules.CheckPrerequisites(BuildEnvironment(), targets))
                PreviewPanel.Children.Add(PrerequisiteCard(prerequisite));

            var targetRoot = NormalizeTargetPath(TargetPathTextBox.Text);
            foreach (var item in items)
            {
                foreach (var result in item.Results)
                {
                    PreviewPanel.Children.Add(result.Success && result.Package != null
                        ? PackageCard(result.Package, targetRoot)
                        : RejectedCard(result.ErrorMessage));
                }

                var overlapping = OverlappingPackages(item);
                if (overlapping.Count >= 2)
                {
                    PreviewPanel.Children.Add(Note(UiText.Interpolate(
                        $"「{string.Join("」「", overlapping)}」会改同一批文件，同时启用会互相覆盖——它们多半是同一个 MOD 的不同选项，选一个启用即可。")));
                }
            }

            var skipped = items.SelectMany(i => i.Skipped).ToList();
            if (skipped.Count > 0) PreviewPanel.Children.Add(SkippedSection(skipped));

            if (packages.Count == 0 && items.Count > 0)
                PreviewPanel.Children.Add(Muted(UiText.Get("选中的文件都没有能装进这个游戏的内容。")));

            UpdateConfirmState(hasImportable: packages.Count > 0);
        }

        private void UpdateConfirmState(bool hasImportable)
        {
            ConfirmButton.IsEnabled = !_previewRunning && hasImportable;
            ConfirmButton.ToolTip = _previewRunning
                ? UiText.Get("正在分析...")
                : hasImportable ? null : UiText.Get("没有可以导入的内容，原因见上方");
        }

        /// <summary>同一个输入拆出的几个包抢同一批目标文件（典型：生化危机 MOD 的互斥选项）。</summary>
        private static List<string> OverlappingPackages(ImportPreviewItem item)
        {
            var owners = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var package in item.Results.Where(r => r.Success && r.Package is { Kind: not PackageKind.Mod })
                         .Select(r => r.Package!))
            {
                foreach (var artifact in package.Artifacts)
                {
                    if (!owners.TryGetValue(artifact.RelativeTargetPath, out var set))
                        owners[artifact.RelativeTargetPath] = set = new HashSet<string>(StringComparer.Ordinal);
                    set.Add(package.DisplayName);
                }
            }
            return owners.Values.Where(s => s.Count >= 2).SelectMany(s => s).Distinct().ToList();
        }

        private ImportEnvironment BuildEnvironment()
        {
            var gameRoot = _gameConfig.CurrentGamePath;
            var loader = (Application.Current as App)?.ServiceProvider?.GetService<REFrameworkService>();
            var library = new HashSet<string>(
                _packageRepo.GetAllPackages().SelectMany(p => p.Artifacts)
                    .Select(a => Path.GetFileName(a.RelativeTargetPath)),
                StringComparer.OrdinalIgnoreCase);

            // UE4SS：没装或装残了才提示；玩家对这款游戏选过「不再提示」就不再提
            var ue4ss = (Application.Current as App)?.ServiceProvider?.GetService<Ue4ssService>()?.Detect();
            return new ImportEnvironment(
                _gameConfig.CurrentEngineType,
                Gta5Game.TryGetEdition(_gameConfig.CurrentGameName, out var edition) && edition == Gta5Edition.Enhanced,
                loader?.Detect()?.State == REFrameworkInstallState.Installed,
                loader?.IsLooseFileLoaderDisabled() == true,
                name => library.Contains(name)
                        || (!string.IsNullOrEmpty(gameRoot) && File.Exists(Path.Combine(gameRoot, name))))
            {
                Ue4ssMissing = ue4ss is { IsInstalled: false }
                               && !UiPreferences.LoadUe4ssPromptSuppressed(_gameConfig.CurrentGameName),
                ScriptModRules = _gameConfig.CurrentInstallLayoutRules,
            };
        }

        // ─── 卡片 ───

        private Border PackageCard(Package package, string? targetRoot)
        {
            var panel = new StackPanel();
            var header = new DockPanel { LastChildFill = true };
            var count = new TextBlock
            {
                Text = UiText.Interpolate($"{package.Artifacts.Count} 个文件"),
                FontSize = 11, Foreground = Brush("Text500Brush"), VerticalAlignment = VerticalAlignment.Center,
            };
            DockPanel.SetDock(count, Dock.Right);
            header.Children.Add(count);
            var badge = KindBadge(package.Kind);
            badge.Margin = new Thickness(0, 0, 8, 0);
            DockPanel.SetDock(badge, Dock.Left);
            header.Children.Add(badge);
            header.Children.Add(new TextBlock
            {
                Text = package.DisplayName, FontSize = 13, FontWeight = FontWeights.SemiBold,
                Foreground = Brush("Text200Brush"), VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            panel.Children.Add(header);

            var root = package.Kind == PackageKind.Mod ? null : package.TargetRootPath ?? targetRoot;
            foreach (var group in ImportPreviewRules.GroupDestinations(
                         _gameConfig.CurrentEngineType, package.Kind,
                         package.Artifacts.Select(a => (a.RelativeTargetPath, (string?)a.FileName)), root))
            {
                panel.Children.Add(new TextBlock
                {
                    Text = UiText.Interpolate($"→ {UiText.Get(group.Label)}  ·  {group.FileCount}"),
                    FontSize = 11, Foreground = Brush("Text400Brush"), Margin = new Thickness(0, 4, 0, 0),
                    TextWrapping = TextWrapping.Wrap,
                });
            }

            return Card(panel, Brush("CyberBorderBrush"));
        }

        private Border RejectedCard(string? reason)
        {
            var panel = new StackPanel();
            panel.Children.Add(new TextBlock
            {
                Text = UiText.Get("无法导入"), FontSize = 12, FontWeight = FontWeights.SemiBold,
                Foreground = Brush("DangerBrush"),
            });
            panel.Children.Add(new TextBlock
            {
                Text = reason ?? UiText.Get("原因未知，详细信息请查看日志。"), FontSize = 11, TextWrapping = TextWrapping.Wrap,
                Foreground = Brush("Text400Brush"), Margin = new Thickness(0, 3, 0, 0),
            });
            return Card(panel, Brush("DangerBrush"));
        }

        private Border PrerequisiteCard(ImportPrerequisite prerequisite)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var text = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
            text.Children.Add(new TextBlock
            {
                Text = "⚠ " + UiText.Get(prerequisite.Title), FontSize = 12, FontWeight = FontWeights.SemiBold,
                Foreground = Brush("ConfigAmberBrush"), TextWrapping = TextWrapping.Wrap,
            });
            text.Children.Add(new TextBlock
            {
                Text = UiText.Get(prerequisite.Detail), FontSize = 11, TextWrapping = TextWrapping.Wrap,
                Foreground = Brush("Text400Brush"), Margin = new Thickness(0, 3, 0, 0),
            });
            grid.Children.Add(text);

            var action = PrerequisiteAction(prerequisite);
            if (action != null)
            {
                Grid.SetColumn(action, 1);
                grid.Children.Add(action);
            }

            return Card(grid, Brush("ConfigAmberBrush"));
        }

        private Button? PrerequisiteAction(ImportPrerequisite prerequisite)
        {
            if (!prerequisite.CanAutoFix) return null;

            Func<Task>? fix = prerequisite.Id switch
            {
                ImportPreviewRules.PrerequisiteREFramework when InstallREFramework != null =>
                    async () => await InstallREFramework(this),
                ImportPreviewRules.PrerequisiteUe4ss when InstallUe4ss != null =>
                    async () => await InstallUe4ss(this),
                ImportPreviewRules.PrerequisiteLooseFileLoader => () =>
                {
                    (Application.Current as App)?.ServiceProvider?.GetService<REFrameworkService>()?.EnableLooseFileLoader();
                    return Task.CompletedTask;
                },
                _ => null,
            };
            if (fix == null) return null;

            var button = new Button
            {
                Content = prerequisite.Id is ImportPreviewRules.PrerequisiteREFramework or ImportPreviewRules.PrerequisiteUe4ss
                    ? UiText.Get("一键安装") : UiText.Get("一键开启"),
                Style = (Style)FindResource("CyberPrimaryButton"),
                Padding = new Thickness(14, 4, 14, 4), VerticalAlignment = VerticalAlignment.Center,
            };
            button.Click += async (_, _) =>
            {
                button.IsEnabled = false;
                try { await fix(); }
                finally
                {
                    button.IsEnabled = true;
                    if (!_closed) RenderPreview();
                }
            };
            return button;
        }

        private UIElement SkippedSection(List<ImportSkippedFile> skipped)
        {
            var panel = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
            var toggle = new TextBlock
            {
                Text = UiText.Interpolate($"另有 {skipped.Count} 个文件不会装进游戏（说明、预览图等）") + "  "
                       + (_showSkipped ? UiText.Get("收起") : UiText.Get("查看")),
                FontSize = 11, Foreground = Brush("Text500Brush"), Cursor = Cursors.Hand,
                TextWrapping = TextWrapping.Wrap,
            };
            toggle.MouseLeftButtonDown += (_, _) =>
            {
                _showSkipped = !_showSkipped;
                RenderPreview();
            };
            panel.Children.Add(toggle);

            if (_showSkipped)
            {
                const int limit = 100;
                foreach (var file in skipped.Take(limit))
                {
                    panel.Children.Add(new TextBlock
                    {
                        Text = $"{file.RelativePath} — {UiText.Get(file.Reason)}",
                        FontSize = 11, Foreground = Brush("Text600Brush"), TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(10, 2, 0, 0),
                    });
                }
                if (skipped.Count > limit)
                    panel.Children.Add(Muted(UiText.Interpolate($"……还有 {skipped.Count - limit} 个")));
            }

            return panel;
        }

        // ─── 小部件 ───

        private Border Card(UIElement child, Brush border) => new()
        {
            Background = Brush("SurfaceBrush"),
            BorderBrush = border,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12, 8, 12, 8),
            Margin = new Thickness(0, 0, 0, 6),
            Child = child,
        };

        private TextBlock SectionTitle(string text) => new()
        {
            Text = text, FontSize = 12, FontWeight = FontWeights.SemiBold,
            Foreground = Brush("Text200Brush"), Margin = new Thickness(0, 0, 0, 8),
        };

        private TextBlock Muted(string text) => new()
        {
            Text = text, FontSize = 12, Foreground = Brush("Text500Brush"),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 6),
        };

        private TextBlock Note(string text) => new()
        {
            Text = text, FontSize = 11, Foreground = Brush("ConfigAmberBrush"),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 0, 0, 8),
        };

        private Brush Brush(string key) => (Brush)FindResource(key);
    }
}
