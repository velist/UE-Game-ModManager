using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using UEModManager.Localization;
using UEModManager.Services;
using UEModManager.Services.Frameworks;
using UEModManager.Services.Plugins;

namespace UEModManager.Views
{
    public enum GameSupportAction
    {
        /// <summary>打开专属页（插件顺序 / 前置框架）。</summary>
        ShowPage,
        /// <summary>老滚：启用库里能补上的前置。</summary>
        FixPlugins,
        /// <summary>老滚：SKSE 版本不匹配的处理。</summary>
        SkseHelp,
        /// <summary>打开外部链接（参数为地址）。</summary>
        OpenUrl,
        /// <summary>启用库里已有的 MOD（参数为包键）。</summary>
        EnablePackage,
        /// <summary>打开导入（已下载框架，导入）。</summary>
        Import,
    }

    public sealed class GameSupportActionEventArgs(GameSupportAction action, string? argument) : EventArgs
    {
        public GameSupportAction Action { get; } = action;
        public string? Argument { get; } = argument;
    }

    /// <summary>
    /// 老滚的「插件顺序」页、2077 的「前置框架」页。布局对照 docs/plans/2026-10-25-game-support-mock.html：
    /// 老滚是 SKSE 卡片 + 名额 + 插件表（序号/类型/插件/前置/状态），2077 是三列框架卡片。
    /// 内容随 <see cref="GameSupportReport"/> 整体重画，这里不持有状态。
    /// </summary>
    public sealed class GameSupportPanel : UserControl
    {
        private readonly StackPanel _root = new() { Margin = new Thickness(6, 4, 6, 24) };

        public event EventHandler<GameSupportActionEventArgs>? ActionRequested;

        public GameSupportPanel()
        {
            Content = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = _root,
            };
        }

        /// <summary>页名（侧边栏与页头用）。</summary>
        public static string PageTitle(GameSupportKind kind) => kind switch
        {
            GameSupportKind.Skyrim => UiText.Get("插件顺序"),
            GameSupportKind.Cyberpunk2077 => UiText.Get("前置框架"),
            _ => "",
        };

        public void Render(GameSupportReport report)
        {
            _root.Children.Clear();
            if (report.Error != null)
            {
                _root.Children.Add(Ui.Callout(UiText.Format("暂时检测不了：{0}", UiText.Get(report.Error)), Ui.Tone.Bad));
                return;
            }
            switch (report.Kind)
            {
                case GameSupportKind.Skyrim when report.Plugins != null:
                    RenderSkyrim(report.Plugins, report.Skse);
                    break;
                case GameSupportKind.Cyberpunk2077 when report.Frameworks != null:
                    RenderCyberpunk(report.Frameworks);
                    break;
            }
        }

        private void Raise(GameSupportAction action, string? argument = null)
            => ActionRequested?.Invoke(this, new GameSupportActionEventArgs(action, argument));

        // ─── 老滚 ───

        private void RenderSkyrim(SkyrimPluginReportResult plugins, SkseStatus? skse)
        {
            var top = new Grid { Margin = new Thickness(0, 0, 0, 14) };
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.3, GridUnitType.Star) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var skseCard = SkseCard(skse);
            var quota = QuotaCard(plugins);
            Grid.SetColumn(quota, 2);
            top.Children.Add(skseCard);
            top.Children.Add(quota);
            _root.Children.Add(top);

            var problems = plugins.ProblemPluginCount;
            var overLimit = plugins.Problems.Any(p => p.Kind is PluginProblemKind.TooManyFullPlugins or PluginProblemKind.TooManyLightPlugins);
            if (problems > 0 || overLimit)
            {
                var text = problems > 0
                    ? UiText.Format("{0} 个插件缺前置。缺前置 = 一进游戏就闪退，启动前会被拦下。", problems)
                    : UiText.Get("插件数量超过游戏上限，启动前会被拦下。需要关掉一些带插件的 MOD。");
                var callout = Ui.Callout(text, Ui.Tone.Bad);
                if (problems > 0)
                {
                    var label = plugins.Fix.CanFixAutomatically ? UiText.Get("一键修好") : UiText.Get("怎么处理");
                    Ui.AppendAction(callout, Ui.FixButton(label, () => Raise(GameSupportAction.FixPlugins)));
                }
                _root.Children.Add(callout);
            }

            var table = new Ui.Table([60, 56, -1.2, -1.6, 130]);
            table.AddHeader(UiText.Get("序号"), UiText.Get("类型"), UiText.Get("插件"), UiText.Get("依赖（前置）"), UiText.Get("状态"));
            foreach (var row in plugins.Rows)
            {
                FrameworkElement status = row.MissingMasters.Count > 0
                    ? (plugins.Fix.CanFixAutomatically
                        ? Ui.FixButton(UiText.Get("启用前置"), () => Raise(GameSupportAction.FixPlugins))
                        : Ui.FixButton(UiText.Get("去下载前置"), () => Raise(GameSupportAction.OpenUrl,
                            Infrastructure.ExternalLinks.NexusSkyrimSearch(row.MissingMasters[0])), ghost: true))
                    : row.HeaderUnreadable
                        ? Ui.Status(UiText.Get("读不出文件头"), Ui.Tone.Mid)
                        : Ui.Status(UiText.Get("正常"), Ui.Tone.Ok);
                var subtitle = row.IsBaseGame ? UiText.Get("游戏本体")
                    : row.Kind == PluginKind.Esl ? UiText.Format("{0} · 轻量插件，不占 254 个名额", row.PackageDisplayName ?? "")
                    : row.PackageDisplayName ?? "";
                var masters = row.Masters.Count == 0
                    ? new[] { Ui.Chip(UiText.Get("无"), Ui.Tone.Neutral) }
                    : row.Masters.Select(m => row.MissingMasters.Contains(m, StringComparer.OrdinalIgnoreCase)
                        ? Ui.Chip(UiText.Format("缺 {0}", m), Ui.Tone.Bad)
                        : Ui.Chip(m, Ui.Tone.Neutral)).ToArray();
                table.AddRow(row.HasProblem,
                    Ui.Mono(row.IndexLabel, "Text600Brush"),
                    Ui.Kind(row.Kind),
                    Ui.NameCell(row.FileName, subtitle),
                    Ui.Chips(masters),
                    status);
            }
            _root.Children.Add(table.Element);

            _root.Children.Add(Ui.Callout(UiText.Get(
                "顺序由管理器自动排：主文件（ESM）在最前，前置排在依赖它的插件前面，其余按 MOD 优先级。每个方案保存自己的插件列表，启动时写到游戏读取的 plugins.txt；你原来的 plugins.txt 会先备份。"),
                Ui.Tone.Neutral, top: 14));
        }

        private FrameworkElement SkseCard(SkseStatus? skse)
        {
            var state = skse?.State ?? SkseState.Unknown;
            var (statusText, tone) = state switch
            {
                SkseState.Compatible => (UiText.Get("可用"), Ui.Tone.Ok),
                SkseState.Mismatch => (UiText.Get("版本不匹配"), Ui.Tone.Bad),
                SkseState.NotInstalled => (UiText.Get("未安装"), Ui.Tone.Neutral),
                _ => (UiText.Get("无法判断"), Ui.Tone.Mid),
            };
            var card = Ui.Card(UiText.Get("SKSE 脚本扩展"), statusText, tone);
            var body = (StackPanel)card.Child;
            body.Children.Add(Ui.KeyValue(UiText.Get("游戏版本"), skse?.GameVersion ?? UiText.Get("未知")));
            if (state != SkseState.NotInstalled)
                body.Children.Add(Ui.KeyValue(UiText.Get("SKSE 支持"), skse?.SupportedText ?? UiText.Get("未知")));
            body.Children.Add(Ui.KeyValue(UiText.Get("启动方式"), state == SkseState.Compatible || state == SkseState.Unknown && skse?.SupportedVersions.Count > 0
                ? UiText.Get("通过 skse64_loader.exe") : UiText.Get("原版启动")));

            switch (state)
            {
                case SkseState.Mismatch:
                    body.Children.Add(Ui.Paragraph(UiText.Get(
                        "Steam 刚更新了游戏，SKSE 作者通常几天内跟进。在那之前依赖 SKSE 的 MOD（RaceMenu、SkyUI 等）不能用，启动时会让你选择先不用 SKSE 玩。"),
                        "StatusRedBrush"));
                    body.Children.Add(Ui.ButtonRow(
                        Ui.FixButton(UiText.Get("去下载新版 SKSE"), () => Raise(GameSupportAction.OpenUrl, SkseCompatibility.DownloadUrl)),
                        Ui.FixButton(UiText.Get("先不用 SKSE 玩"), () => Raise(GameSupportAction.SkseHelp), ghost: true)));
                    break;
                case SkseState.NotInstalled:
                    body.Children.Add(Ui.Paragraph(UiText.Get(
                        "没装 SKSE 也能玩，但 SkyUI、RaceMenu 等大量 MOD 需要它。下载后像普通 MOD 一样导入即可，启动时会自动走 SKSE。")));
                    body.Children.Add(Ui.ButtonRow(
                        Ui.FixButton(UiText.Get("去下载 SKSE"), () => Raise(GameSupportAction.OpenUrl, SkseCompatibility.DownloadUrl), ghost: true)));
                    break;
                case SkseState.Compatible:
                    body.Children.Add(Ui.Paragraph(UiText.Get("每次启动前都会比对游戏和 SKSE 的版本；Steam 更新游戏后会提前拦下，不用进游戏才发现 MOD 全失效。")));
                    break;
                default:
                    body.Children.Add(Ui.Paragraph(UiText.Get("没读到游戏或 SKSE 的版本号，启动时不做版本检查。")));
                    break;
            }
            return card;
        }

        private static FrameworkElement QuotaCard(SkyrimPluginReportResult plugins)
        {
            var overFull = plugins.FullCount > SkyrimLoadOrder.MaxFullPlugins;
            var overLight = plugins.LightCount > SkyrimLoadOrder.MaxLightPlugins;
            var card = Ui.Card(UiText.Get("插件名额"), overFull || overLight ? UiText.Get("超出上限") : UiText.Get("够用"),
                overFull || overLight ? Ui.Tone.Bad : Ui.Tone.Ok);
            var body = (StackPanel)card.Child;
            body.Children.Add(Ui.Meter(UiText.Get("完整插件"), plugins.FullCount, SkyrimLoadOrder.MaxFullPlugins));
            body.Children.Add(Ui.Meter(UiText.Get("轻量插件"), plugins.LightCount, SkyrimLoadOrder.MaxLightPlugins));
            body.Children.Add(Ui.Paragraph(UiText.Get("ESL 和带轻量标记的插件另算名额。数量含游戏本体与创意俱乐部内容。")));
            return card;
        }

        // ─── 2077 ───

        private void RenderCyberpunk(FrameworkReport report)
        {
            _root.Children.Add(Ui.SectionTitle(UiText.Get("前置框架"), UiText.Get("很多 MOD 本身不能单独工作，要先装这些")));

            var grid = new UniformGrid { Columns = 3, Margin = new Thickness(0, 0, -12, 0) };
            foreach (var f in report.Frameworks)
            {
                var (statusText, tone) = f.IsInstalled
                    ? (UiText.Get("已安装"), Ui.Tone.Ok)
                    : f.IsMissing ? (UiText.Get("缺少"), Ui.Tone.Bad) : (UiText.Get("未安装"), Ui.Tone.Neutral);
                var card = Ui.Card(f.Definition.Name, statusText, tone);
                card.Margin = new Thickness(0, 0, 12, 12);
                var body = (StackPanel)card.Child;
                body.Children.Add(Ui.Paragraph(UiText.Get(f.Definition.Description)));
                var need = f.RequiredByEnabledMods.Count;
                body.Children.Add(Ui.KeyValue(
                    need > 0 ? UiText.Format("被 {0} 个 MOD 需要", need) : UiText.Get("目前没有 MOD 需要"),
                    f.Definition.InstallPath, mono: true));
                if (f.IsInstalled && f.ProvidedBy != null)
                    body.Children.Add(Ui.Paragraph(UiText.Format("来自：{0}", UiText.Get(f.ProvidedBy))));
                if (f.IsMissing)
                {
                    body.Children.Add(Ui.Paragraph(UiText.Format("{0} 需要它，不装进游戏会报错或不生效。",
                        string.Join("、", f.RequiredByEnabledMods.Take(3)) + (need > 3 ? UiText.Format(" 等 {0} 个", need) : "")),
                        "StatusRedBrush"));
                }
                if (!f.IsInstalled)
                {
                    body.Children.Add(f.DisabledProviderKey != null
                        ? Ui.ButtonRow(
                            Ui.FixButton(UiText.Format("启用库里的 {0}", f.DisabledProviderName ?? f.Definition.Name),
                                () => Raise(GameSupportAction.EnablePackage, f.DisabledProviderKey)))
                        : Ui.ButtonRow(
                            Ui.FixButton(UiText.Get("去 N 网下载"), () => Raise(GameSupportAction.OpenUrl, f.Definition.NexusUrl), ghost: !f.IsMissing),
                            Ui.FixButton(UiText.Get("已下载，导入"), () => Raise(GameSupportAction.Import), ghost: true)));
                }
                grid.Children.Add(card);
            }
            _root.Children.Add(grid);

            _root.Children.Add(Ui.Callout(UiText.Get(
                "怎么判断 MOD 需要哪个框架：CET 脚本目录 → CET，.reds 脚本 → redscript，.xl 文件 → ArchiveXL，r6/tweaks → TweakXL，red4ext/plugins 下的 dll → RED4ext，脚本里引用了 Codeware → Codeware。游戏更新后 RED4ext、CET 这类框架通常也要跟着更新。"),
                Ui.Tone.Neutral, top: 2));
        }
    }

    /// <summary>
    /// 主界面顶部的体检条：一眼看出这款游戏有没有要处理的问题，每张卡片都带直接处理的按钮。
    /// </summary>
    public sealed class GameHealthStrip : UserControl
    {
        private readonly UniformGrid _cards = new() { Rows = 1 };

        public event EventHandler<GameSupportActionEventArgs>? ActionRequested;

        public GameHealthStrip() => Content = _cards;

        public void Render(GameSupportReport report)
        {
            _cards.Children.Clear();
            if (report.Kind == GameSupportKind.None) return;
            if (report.Error != null)
            {
                Add(Ui.Tone.Mid, UiText.Get("暂时检测不了"), UiText.Get(report.Error), null, default);
                return;
            }

            if (report.Kind == GameSupportKind.Skyrim && report.Plugins != null)
            {
                var skse = report.Skse;
                switch (skse?.State)
                {
                    case SkseState.Mismatch:
                        Add(Ui.Tone.Bad, UiText.Get("SKSE 版本不匹配"),
                            UiText.Format("游戏 {0} · SKSE 只支持 {1}", skse.GameVersion ?? "?", skse.SupportedText),
                            UiText.Get("怎么办"), GameSupportAction.ShowPage);
                        break;
                    case SkseState.Compatible:
                        Add(Ui.Tone.Ok, UiText.Format("SKSE 可用 · 游戏 {0}", skse.GameVersion ?? ""),
                            UiText.Get("版本匹配，将通过 SKSE 启动"), null, default);
                        break;
                    case SkseState.NotInstalled:
                        Add(Ui.Tone.Neutral, UiText.Get("未安装 SKSE"), UiText.Get("SkyUI、RaceMenu 等 MOD 需要它"),
                            UiText.Get("查看"), GameSupportAction.ShowPage, ghost: true);
                        break;
                    default:
                        Add(Ui.Tone.Mid, UiText.Get("SKSE 版本无法判断"), UiText.Get("启动时不做版本检查"), null, default);
                        break;
                }

                var p = report.Plugins;
                if (p.ProblemPluginCount > 0)
                    Add(Ui.Tone.Bad, UiText.Get("缺前置，进游戏会闪退"),
                        UiText.Format("{0} 个插件需要处理", p.ProblemPluginCount),
                        p.Fix.CanFixAutomatically ? UiText.Get("一键修好") : UiText.Get("怎么处理"), GameSupportAction.FixPlugins);
                else if (p.HasBlockingProblems)
                    Add(Ui.Tone.Bad, UiText.Get("插件超过游戏上限"),
                        UiText.Format("完整插件 {0} / {1}", p.FullCount, SkyrimLoadOrder.MaxFullPlugins),
                        UiText.Get("查看"), GameSupportAction.ShowPage);
                else
                    Add(Ui.Tone.Ok, UiText.Get("插件顺序正常"),
                        UiText.Format("前置齐全 · 完整插件 {0} / {1}", p.FullCount, SkyrimLoadOrder.MaxFullPlugins),
                        UiText.Get("查看"), GameSupportAction.ShowPage, ghost: true);
            }
            else if (report.Kind == GameSupportKind.Cyberpunk2077 && report.Frameworks != null)
            {
                var missing = report.Frameworks.Missing;
                if (missing.Count > 0)
                {
                    var affected = missing.SelectMany(m => m.RequiredByEnabledMods).Distinct().ToList();
                    Add(Ui.Tone.Bad, UiText.Format("缺少前置：{0}", string.Join("、", missing.Select(m => m.Definition.Name))),
                        UiText.Format("{0} 需要它，不装进游戏会报错",
                            string.Join("、", affected.Take(3)) + (affected.Count > 3 ? UiText.Format(" 等 {0} 个 MOD", affected.Count) : "")),
                        UiText.Get("去处理"), GameSupportAction.ShowPage);
                }
                else
                {
                    var installed = report.Frameworks.Frameworks.Count(f => f.IsInstalled);
                    Add(Ui.Tone.Ok, UiText.Get("前置框架齐全"),
                        UiText.Format("已启用的 MOD 需要的框架都在 · 已装 {0} 个", installed),
                        UiText.Get("查看"), GameSupportAction.ShowPage, ghost: true);
                }
            }
        }

        private void Add(Ui.Tone tone, string title, string subtitle, string? actionText, GameSupportAction action, bool ghost = false)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var dot = new Border
            {
                Width = 8, Height = 8, CornerRadius = new CornerRadius(4),
                Background = Ui.ToneBrush(tone), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0),
            };
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock
            {
                Text = title, Foreground = Ui.Res("Text100Brush"), FontSize = 13, FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            text.Children.Add(new TextBlock
            {
                Text = subtitle, Foreground = Ui.Res("Text500Brush"), FontSize = 11.5, Margin = new Thickness(0, 2, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = subtitle,
            });
            Grid.SetColumn(text, 1);
            grid.Children.Add(dot);
            grid.Children.Add(text);
            if (actionText != null)
            {
                var button = Ui.FixButton(actionText, () => ActionRequested?.Invoke(this, new GameSupportActionEventArgs(action, null)), ghost);
                button.Margin = new Thickness(12, 0, 0, 0);
                Grid.SetColumn(button, 2);
                grid.Children.Add(button);
            }

            _cards.Children.Add(new Border
            {
                Child = grid,
                Padding = new Thickness(14, 12, 14, 12),
                Margin = new Thickness(0, 0, _cards.Children.Count == 0 ? 0 : 0, 0),
                CornerRadius = new CornerRadius(12),
                BorderThickness = new Thickness(1),
                BorderBrush = Ui.ToneBorder(tone),
                Background = Ui.ToneBackground(tone),
            });
            // 卡片之间留 10px：给除最后一张外的卡片加右边距。
            for (var i = 0; i < _cards.Children.Count; i++)
                ((Border)_cards.Children[i]).Margin = new Thickness(0, 0, i < _cards.Children.Count - 1 ? 10 : 0, 0);
        }
    }

    /// <summary>上面两个控件共用的小部件，颜色全部取自 CyberDarkTheme。</summary>
    internal static class Ui
    {
        public enum Tone { Ok, Mid, Bad, Neutral }

        public static Brush Res(string key) => Application.Current?.TryFindResource(key) as Brush ?? Brushes.Gray;

        public static Brush ToneBrush(Tone tone) => tone switch
        {
            Tone.Ok => Res("StatusGreenBrush"),
            Tone.Mid => Res("StatusOrangeBrush"),
            Tone.Bad => Res("StatusRedBrush"),
            _ => Res("Text500Brush"),
        };

        private static Color ToneColor(Tone tone) => tone switch
        {
            Tone.Ok => Color.FromRgb(0x22, 0xC5, 0x5E),
            Tone.Mid => Color.FromRgb(0xF9, 0x73, 0x16),
            Tone.Bad => Color.FromRgb(0xEF, 0x44, 0x44),
            _ => Color.FromRgb(0x27, 0x27, 0x2A),
        };

        public static Brush ToneBorder(Tone tone) => tone is Tone.Mid or Tone.Bad
            ? Frozen(Color.FromArgb(0x66, ToneColor(tone).R, ToneColor(tone).G, ToneColor(tone).B))
            : Res("CyberBorderBrush");

        public static Brush ToneBackground(Tone tone) => tone is Tone.Mid or Tone.Bad
            ? Frozen(Color.FromArgb(0x0E, ToneColor(tone).R, ToneColor(tone).G, ToneColor(tone).B))
            : Res("SurfaceBrush");

        private static Brush Frozen(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        public static Border Card(string title, string status, Tone tone)
        {
            var body = new StackPanel();
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 8), LastChildFill = true };
            var statusText = Status(status, tone);
            DockPanel.SetDock(statusText, Dock.Right);
            head.Children.Add(statusText);
            head.Children.Add(new TextBlock
            {
                Text = title, Foreground = Res("Text100Brush"), FontSize = 14, FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            body.Children.Add(head);
            return new Border
            {
                Child = body,
                Padding = new Thickness(16),
                CornerRadius = new CornerRadius(12),
                BorderThickness = new Thickness(1),
                BorderBrush = tone == Tone.Bad ? ToneBorder(tone) : Res("CyberBorderBrush"),
                Background = Res("SurfaceBrush"),
            };
        }

        public static TextBlock Status(string text, Tone tone) => new()
        {
            Text = text, Foreground = ToneBrush(tone), FontSize = 11.5, FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };

        public static FrameworkElement KeyValue(string key, string value, bool mono = false)
        {
            var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
            var v = new TextBlock
            {
                Text = value, Foreground = Res(mono ? "Text600Brush" : "Text300Brush"), FontSize = 12,
                FontFamily = mono || value.Any(char.IsDigit) ? MonoFont : SystemFonts.MessageFontFamily,
                TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = value, Margin = new Thickness(12, 0, 0, 0),
            };
            DockPanel.SetDock(v, Dock.Right);
            row.Children.Add(v);
            row.Children.Add(new TextBlock { Text = key, Foreground = Res("Text400Brush"), FontSize = 12 });
            return row;
        }

        public static TextBlock Paragraph(string text, string brush = "Text500Brush") => new()
        {
            Text = text, Foreground = Res(brush), FontSize = 12, LineHeight = 19, TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 0),
        };

        public static readonly FontFamily MonoFont = new("Cascadia Code, Consolas");

        public static TextBlock Mono(string text, string brush) => new()
        {
            Text = text, Foreground = Res(brush), FontFamily = MonoFont, FontSize = 12, VerticalAlignment = VerticalAlignment.Center,
        };

        public static FrameworkElement Meter(string label, int value, int max)
        {
            var panel = new StackPanel { Margin = new Thickness(0, 4, 0, 4) };
            var line = new DockPanel();
            var count = new TextBlock
            {
                Text = $"{value} / {max}", FontFamily = MonoFont, FontSize = 12,
                Foreground = value > max ? ToneBrush(Tone.Bad) : Res("Text100Brush"),
            };
            DockPanel.SetDock(count, Dock.Right);
            line.Children.Add(count);
            line.Children.Add(new TextBlock { Text = label, Foreground = Res("Text400Brush"), FontSize = 12 });
            panel.Children.Add(line);
            var track = new Grid { Height = 4, Margin = new Thickness(0, 6, 0, 0) };
            track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Min(value, max), GridUnitType.Star) });
            track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(max - value, 0), GridUnitType.Star) });
            track.Children.Add(new Border { Background = Res("CyberBorderBrush"), CornerRadius = new CornerRadius(2) });
            Grid.SetColumnSpan(track.Children[0], 2);
            var fill = new Border { Background = value > max ? ToneBrush(Tone.Bad) : Res("PrimaryBrush"), CornerRadius = new CornerRadius(2) };
            track.Children.Add(fill);
            panel.Children.Add(track);
            return panel;
        }

        public static Border Chip(string text, Tone tone)
        {
            var color = tone == Tone.Bad ? ToneColor(Tone.Bad) : tone == Tone.Ok ? ToneColor(Tone.Ok) : Color.FromRgb(0x3F, 0x3F, 0x46);
            return new Border
            {
                Child = new TextBlock
                {
                    Text = text, FontSize = 11,
                    Foreground = tone switch
                    {
                        Tone.Bad => Frozen(Color.FromRgb(0xFC, 0xA5, 0xA5)),
                        Tone.Ok => Frozen(Color.FromRgb(0x86, 0xEF, 0xAC)),
                        Tone.Mid => Frozen(Color.FromRgb(0xFD, 0xBA, 0x74)),
                        _ => Res("Text400Brush"),
                    },
                },
                Padding = new Thickness(7, 2, 7, 2),
                Margin = new Thickness(0, 2, 5, 2),
                CornerRadius = new CornerRadius(5),
                BorderThickness = new Thickness(1),
                BorderBrush = Frozen(Color.FromArgb(tone == Tone.Neutral ? (byte)0xFF : (byte)0x77, color.R, color.G, color.B)),
                Background = tone == Tone.Bad ? Frozen(Color.FromArgb(0x12, color.R, color.G, color.B)) : Brushes.Transparent,
            };
        }

        public static FrameworkElement Chips(IEnumerable<Border> chips)
        {
            var wrap = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
            foreach (var c in chips) wrap.Children.Add(c);
            return wrap;
        }

        public static Border Kind(PluginKind kind)
        {
            var (fg, bg) = kind switch
            {
                PluginKind.Esm => (Color.FromRgb(0x93, 0xC5, 0xFD), Color.FromArgb(0x22, 0x3B, 0x82, 0xF6)),
                PluginKind.Esl => (Color.FromRgb(0x86, 0xEF, 0xAC), Color.FromArgb(0x1F, 0x22, 0xC5, 0x5E)),
                _ => (Color.FromRgb(0x22, 0xD3, 0xEE), Color.FromArgb(0x20, 0x06, 0xB6, 0xD4)),
            };
            return new Border
            {
                Child = new TextBlock { Text = kind.ToString().ToUpperInvariant(), FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Frozen(fg) },
                Background = Frozen(bg),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(7, 2, 7, 2),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
            };
        }

        public static FrameworkElement NameCell(string name, string subtitle)
        {
            var panel = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            panel.Children.Add(new TextBlock
            {
                Text = name, Foreground = Res("Text100Brush"), FontWeight = FontWeights.SemiBold, FontSize = 13,
                TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = name,
            });
            if (!string.IsNullOrEmpty(subtitle))
                panel.Children.Add(new TextBlock
                {
                    Text = subtitle, Foreground = Res("Text500Brush"), FontSize = 11.5,
                    TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = subtitle,
                });
            return panel;
        }

        /// <summary>演示稿里的白底黑字处理按钮；ghost 为描边次要按钮。</summary>
        public static Border FixButton(string text, Action onClick, bool ghost = false)
        {
            var button = new Border
            {
                Child = new TextBlock
                {
                    Text = text, FontSize = 12, FontWeight = ghost ? FontWeights.Normal : FontWeights.SemiBold,
                    Foreground = ghost ? Res("Text300Brush") : Res("BgBaseBrush"),
                    VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
                },
                Height = 28,
                Padding = new Thickness(12, 0, 12, 0),
                CornerRadius = new CornerRadius(7),
                Background = ghost ? Brushes.Transparent : Res("Text100Brush"),
                BorderBrush = ghost ? Res("BorderLightBrush") : Brushes.Transparent,
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Focusable = true,
            };
            var normal = button.Background;
            button.MouseEnter += (_, _) => button.Background = ghost ? Res("SurfaceHoverBrush") : Brushes.White;
            button.MouseLeave += (_, _) => button.Background = normal;
            button.MouseLeftButtonUp += (_, e) => { e.Handled = true; onClick(); };
            button.KeyDown += (_, e) =>
            {
                if (e.Key is Key.Enter or Key.Space) { e.Handled = true; onClick(); }
            };
            return button;
        }

        public static FrameworkElement ButtonRow(params FrameworkElement[] buttons)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
            foreach (var b in buttons)
            {
                b.Margin = new Thickness(0, 0, 8, 0);
                row.Children.Add(b);
            }
            return row;
        }

        public static Border Callout(string text, Tone tone, double top = 0)
        {
            var dock = new DockPanel();
            dock.Children.Add(new TextBlock
            {
                Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 12.5, LineHeight = 21,
                Foreground = tone == Tone.Bad ? Frozen(Color.FromRgb(0xFC, 0xA5, 0xA5)) : Res("Text400Brush"),
                VerticalAlignment = VerticalAlignment.Center,
            });
            return new Border
            {
                Child = dock,
                Padding = new Thickness(16, 12, 16, 12),
                Margin = new Thickness(0, top, 0, 14),
                CornerRadius = new CornerRadius(12),
                BorderThickness = new Thickness(1),
                BorderBrush = ToneBorder(tone),
                Background = tone == Tone.Bad ? ToneBackground(tone) : Frozen(Color.FromRgb(0x0B, 0x0B, 0x0D)),
            };
        }

        /// <summary>在提示框右侧加一个处理按钮。</summary>
        public static void AppendAction(Border callout, FrameworkElement button)
        {
            var dock = (DockPanel)callout.Child;
            button.Margin = new Thickness(14, 0, 0, 0);
            DockPanel.SetDock(button, Dock.Right);
            dock.Children.Insert(0, button);
        }

        public static FrameworkElement SectionTitle(string title, string subtitle)
        {
            var panel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 12) };
            panel.Children.Add(new TextBlock { Text = title, Foreground = Res("Text100Brush"), FontSize = 15, FontWeight = FontWeights.SemiBold });
            panel.Children.Add(new TextBlock
            {
                Text = subtitle, Foreground = Res("Text500Brush"), FontSize = 12, Margin = new Thickness(10, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Bottom,
            });
            return panel;
        }

        /// <summary>演示稿的 .table：圆角外框、表头深色、行间分隔线、问题行淡红底。</summary>
        public sealed class Table
        {
            private readonly double[] _columns;
            private readonly StackPanel _rows = new();
            public Border Element { get; }

            /// <param name="columns">正数为固定像素宽，负数为按比例分配（-1.2 = 1.2*）。</param>
            public Table(double[] columns)
            {
                _columns = columns;
                Element = new Border
                {
                    Child = _rows,
                    CornerRadius = new CornerRadius(12),
                    BorderThickness = new Thickness(1),
                    BorderBrush = Res("CyberBorderBrush"),
                    Background = Res("SurfaceBrush"),
                    ClipToBounds = true,
                };
            }

            private Grid NewGrid()
            {
                var grid = new Grid();
                for (var i = 0; i < _columns.Length; i++)
                {
                    grid.ColumnDefinitions.Add(new ColumnDefinition
                    {
                        Width = _columns[i] > 0 ? new GridLength(_columns[i]) : new GridLength(-_columns[i], GridUnitType.Star),
                    });
                }
                return grid;
            }

            public void AddHeader(params string[] titles)
            {
                var grid = NewGrid();
                for (var i = 0; i < titles.Length; i++)
                {
                    var t = new TextBlock { Text = titles[i], Foreground = Res("Text600Brush"), FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
                    Grid.SetColumn(t, i);
                    grid.Children.Add(t);
                }
                _rows.Children.Add(new Border
                {
                    Child = grid, MinHeight = 36, Padding = new Thickness(16, 0, 16, 0),
                    Background = Frozen(Color.FromRgb(0x0B, 0x0B, 0x0D)),
                });
            }

            public void AddRow(bool problem, params FrameworkElement[] cells)
            {
                var grid = NewGrid();
                for (var i = 0; i < cells.Length; i++)
                {
                    cells[i].Margin = new Thickness(0, 0, 12, 0);
                    Grid.SetColumn(cells[i], i);
                    grid.Children.Add(cells[i]);
                }
                var row = new Border
                {
                    Child = grid, MinHeight = 48, Padding = new Thickness(16, 6, 16, 6),
                    BorderThickness = new Thickness(0, 1, 0, 0), BorderBrush = Res("CyberBorderBrush"),
                    Background = problem ? Frozen(Color.FromArgb(0x0E, 0xEF, 0x44, 0x44)) : Brushes.Transparent,
                };
                var normal = row.Background;
                row.MouseEnter += (_, _) => { if (!problem) row.Background = Frozen(Color.FromRgb(0x14, 0x14, 0x17)); };
                row.MouseLeave += (_, _) => row.Background = normal;
                _rows.Children.Add(row);
            }
        }
    }
}
