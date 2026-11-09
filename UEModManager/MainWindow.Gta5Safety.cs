using System;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using UEModManager.Localization;
using UEModManager.Models;
using UEModManager.Services;
using UEModManager.Services.Gta5;
using UEModManager.ViewModels;
using UEModManager.Views;

namespace UEModManager
{
    /// <summary>
    /// GTA5 的「进线上前一键清理」：停用全部 MOD → 按当前方案重新部署（清掉管理器装过的一切）→
    /// 扫描游戏根有没有会被 BattlEye 发现的 ASI / ScriptHookV / 代理 DLL → 有就一键移出游戏目录。
    ///
    /// 只在 GTA5 出现。单机启动不需要这里：启动中心对 GTA5 自动加 -nobattleye。
    /// </summary>
    public partial class MainWindow
    {
        private bool _gta5SafetyBusy;

        private Gta5OnlineSafetyService? Gta5SafetyService
            => ((App)Application.Current).ServiceProvider?.GetService<Gta5OnlineSafetyService>();

        private void RefreshGta5SafetyButton()
        {
            Gta5OnlineSafetyButton.Visibility = Gta5SafetyService?.IsRelevant == true
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        private async void Gta5OnlineSafety_Click(object sender, RoutedEventArgs e)
        {
            var service = Gta5SafetyService;
            if (service == null || _gta5SafetyBusy || !service.IsRelevant) return;

            var enabled = _vm.AllMods.Where(m => m.IsEnabled).ToList();
            var confirm = CyberMessageBox.Show(this,
                enabled.Count > 0
                    ? UiText.Interpolate($"进线上前会停用全部 {enabled.Count} 个已启用的 MOD，并检查游戏目录里有没有会被 BattlEye 发现的 ASI、ScriptHookV 或代理 DLL。\n\nMOD 只是停用，不会删除，回到单机时重新启用即可。")
                    : UiText.Get("将检查游戏目录里有没有会被 BattlEye 发现的 ASI、ScriptHookV 或代理 DLL。"),
                UiText.Get("进线上前一键清理"), MessageBoxButton.YesNo, MessageBoxImage.Question,
                yesText: UiText.Get("开始清理"), noText: UiText.Get("取消"));
            if (confirm != MessageBoxResult.Yes) return;

            _gta5SafetyBusy = true;
            Gta5OnlineSafetyButton.IsEnabled = false;
            try
            {
                if (enabled.Count > 0)
                {
                    var disabled = await _vm.ToggleModsAsync(enabled, false);
                    if (!disabled.Success)
                    {
                        ShowOperationFailure(disabled, UiText.Get("停用 MOD 失败，没有进行线上清理"));
                        return;
                    }
                }

                // 单包开关只处理自己那一个包；整体重算一次，把部署清单里还挂着的托管文件也清掉
                var redeployed = await _vm.RedeployCurrentProfileAsync();
                if (!redeployed.Success)
                {
                    ShowOperationFailure(redeployed, UiText.Get("清理已部署的 MOD 文件失败"));
                    return;
                }

                var residue = service.ScanResidue();
                if (residue.Count == 0)
                {
                    ShowGta5Clean();
                    return;
                }

                var preview = string.Join("\n", residue.Take(12).Select(r => $"• {r.RelativePath}（{UiText.Get(r.Reason)}）"));
                if (residue.Count > 12) preview += UiText.Interpolate($"\n… 等共 {residue.Count} 个");
                var move = CyberMessageBox.Show(this,
                    UiText.Interpolate($"MOD 已全部停用，但游戏目录里还有这些文件（不是管理器装的，可能是手动放进去的），进线上时会被加载，有封号风险：\n\n{preview}\n\n移出游戏目录后会保存在管理器的备份目录里，不会删除，以后可以放回。"),
                    UiText.Get("发现 MOD 残留"), MessageBoxButton.YesNo, MessageBoxImage.Warning,
                    yesText: UiText.Get("移出游戏目录"), noText: UiText.Get("先不动"));
                if (move != MessageBoxResult.Yes) return;

                var result = service.Quarantine(residue);
                var remaining = service.ScanResidue();
                if (remaining.Count == 0)
                {
                    ShowGta5Clean(result.Destination);
                    return;
                }

                var stuck = string.Join("\n", remaining.Take(12).Select(r => $"• {r.RelativePath}"));
                CyberMessageBox.Show(this,
                    UiText.Interpolate($"还有 {remaining.Count} 个文件移不走，通常是游戏或启动器正在运行、文件被占用。请关闭游戏和 Rockstar 启动器后再点一次「进线上前一键清理」：\n\n{stuck}"),
                    UiText.Get("清理没有完成"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "GTA5 线上清理失败");
                ShowOperationFailure(OperationResult.Fail(ex.Message), UiText.Get("线上清理失败"));
            }
            finally
            {
                _gta5SafetyBusy = false;
                Gta5OnlineSafetyButton.IsEnabled = true;
                UpdateNavCounts();
                UpdateModCountText();
            }
        }

        private void ShowGta5Clean(string? quarantineFolder = null)
        {
            var message = UiText.Get("游戏目录已清理干净：没有 ASI、ScriptHookV 或代理 DLL，可以从 Steam / Rockstar 启动器正常进入线上。\n\n回到单机玩 MOD 时，重新启用 MOD 后用管理器的「启动游戏」即可（会自动加 -nobattleye，只进故事模式）。");
            if (quarantineFolder == null)
            {
                CyberMessageBox.Show(this, message, UiText.Get("可以进线上了"), MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var open = CyberMessageBox.Show(this,
                message + UiText.Interpolate($"\n\n移出的文件保存在：\n{quarantineFolder}"),
                UiText.Get("可以进线上了"), MessageBoxButton.YesNo, MessageBoxImage.Information,
                yesText: UiText.Get("打开保存位置"), noText: UiText.Get("知道了"));
            if (open != MessageBoxResult.Yes) return;

            try
            {
                Process.Start(new ProcessStartInfo { FileName = quarantineFolder, UseShellExecute = true });
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "打开保存位置失败: {Path}", quarantineFolder);
            }
        }
    }
}
