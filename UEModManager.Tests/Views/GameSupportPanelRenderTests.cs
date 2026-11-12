using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using UEModManager.Services;
using UEModManager.Services.Frameworks;
using UEModManager.Services.Plugins;
using UEModManager.Tests.Infrastructure;
using UEModManager.Views;

namespace UEModManager.Tests.Views;

/// <summary>
/// 插件顺序页 / 前置框架页 / 体检条能用真实主题完整布局出来（不抛异常、有内容）。
/// 设置环境变量 GAME_SUPPORT_RENDER_DIR 时把渲染结果存成 PNG，方便对照演示稿目检。
/// </summary>
public class GameSupportPanelRenderTests
{
    private static BethesdaPluginHeader H(params string[] masters) => new(false, false, masters);

    private static GameSupportReport SkyrimReport(bool problems, SkseState skse)
    {
        var plugins = SkyrimPluginReport.Build(
            ["Skyrim.esm", "Update.esm", "Dawnguard.esm", "HearthFires.esm", "Dragonborn.esm"],
            [
                new OwnedPlugin("SkyUI_SE.esp", H("Skyrim.esm"), "skyui", "SkyUI"),
                new OwnedPlugin("RaceMenu.esp", H("Skyrim.esm"), "racemenu", "RaceMenu"),
                new OwnedPlugin("Immersive Armors.esp", H("Skyrim.esm", "Update.esm", "Dawnguard.esm"), "ia", "Immersive Armors"),
                new OwnedPlugin("Immersive Armors - USSEP Patch.esp",
                    H(problems ? ["Immersive Armors.esp", "Unofficial Skyrim Special Edition Patch.esp"] : ["Immersive Armors.esp"]),
                    "iapatch", "Immersive Armors - USSEP Patch"),
                new OwnedPlugin("AddItemMenuSE.esp", new BethesdaPluginHeader(false, true, ["Skyrim.esm"]), "aim", "AddItemMenu"),
            ],
            ["Skyrim.esm", "Update.esm", "Dawnguard.esm", "HearthFires.esm", "Dragonborn.esm"],
            [new LibraryPlugin("Unofficial Skyrim Special Edition Patch.esp", ["Skyrim.esm"], "ussep", "非官方补丁")]);
        return new GameSupportReport
        {
            Kind = GameSupportKind.Skyrim,
            Plugins = plugins,
            Skse = new SkseStatus(skse, skse == SkseState.Mismatch ? "1.6.1179" : "1.6.1170", ["1.6.1170"]),
        };
    }

    private static GameSupportReport CyberpunkReport() => new()
    {
        Kind = GameSupportKind.Cyberpunk2077,
        Frameworks = Cp2077Frameworks.Evaluate([
            new("amm", "AMM 外观菜单", true, ["bin/x64/plugins/cyber_engine_tweaks/mods/AMM/init.lua"]),
            new("hair", "霓虹发型合集", true, ["archive/pc/mod/NeonHair.archive", "archive/pc/mod/NeonHair.xl"]),
            new("loot", "战利品数值调整", true, ["r6/tweaks/BetterLoot.yaml"]),
            new("cet", "Cyber Engine Tweaks", true, ["bin/x64/plugins/cyber_engine_tweaks.asi"]),
            new("red", "RED4ext", true, ["red4ext/RED4ext.dll"]),
            new("txl", "TweakXL", true, ["red4ext/plugins/TweakXL/TweakXL.dll"]),
        ], []),
    };

    [Fact]
    public void RendersAllStates() => StaApplication.Run(() =>
    {
        EnsureTheme();
        Render("skyrim-problems", panel: true, SkyrimReport(true, SkseState.Compatible));
        Render("skyrim-ok", panel: true, SkyrimReport(false, SkseState.Mismatch));
        Render("cyberpunk", panel: true, CyberpunkReport());
        Render("strip-skyrim", panel: false, SkyrimReport(true, SkseState.Mismatch));
        Render("strip-cyberpunk", panel: false, CyberpunkReport());
        return 0;
    });

    private static void EnsureTheme()
    {
        var resources = Application.Current.Resources;
        if (resources.Contains("Text100Brush")) return;
        foreach (var name in new[] { "CyberDarkTheme", "CyberStyles" })
            resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri($"pack://application:,,,/UEModManager;component/Themes/{name}.xaml", UriKind.Absolute)
            });
    }

    private static void Render(string name, bool panel, GameSupportReport report)
    {
        FrameworkElement content;
        if (panel)
        {
            var p = new GameSupportPanel();
            p.Render(report);
            content = p;
        }
        else
        {
            var s = new GameHealthStrip();
            s.Render(report);
            content = s;
        }
        var host = new Border
        {
            Background = (Brush)Application.Current.Resources["BgBaseBrush"],
            Padding = new Thickness(24),
            Child = content,
            Width = 1100,
        };
        host.Measure(new Size(1100, panel ? 1400 : 200));
        host.Arrange(new Rect(host.DesiredSize));
        host.UpdateLayout();
        Assert.True(host.ActualHeight > 40, $"{name} 没有布局出内容");

        var dir = Environment.GetEnvironmentVariable("GAME_SUPPORT_RENDER_DIR");
        if (string.IsNullOrEmpty(dir)) return;
        Directory.CreateDirectory(dir);
        var bmp = new RenderTargetBitmap((int)Math.Ceiling(host.ActualWidth), (int)Math.Ceiling(host.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bmp.Render(host);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        using var file = File.Create(Path.Combine(dir, name + ".png"));
        encoder.Save(file);
    }
}
