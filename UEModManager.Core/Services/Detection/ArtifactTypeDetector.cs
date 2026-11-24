using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UEModManager.Models;

namespace UEModManager.Services.Detection
{
    /// <summary>
    /// Artifact 类型识别（纯函数）。
    ///
    /// 不同来源的判定规则有微妙差异（迁移时已知 isPlugin 上下文，导入时按 mod 扩展名表兜底），
    /// 因此提供两个入口：<see cref="DetectForMigration"/> 和 <see cref="DetectForImport"/>，
    /// 调用方按场景选用。两者共享 <see cref="IsImageExtension"/>。
    /// </summary>
    public static class ArtifactTypeDetector
    {
        private static readonly HashSet<string> ImageExtensions = new(System.StringComparer.OrdinalIgnoreCase)
        {
            ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".webp",
        };

        /// <summary>常见配置扩展名（INI/CFG/TOML/YAML 系列）。</summary>
        private static readonly HashSet<string> ConfigExtensions = new(System.StringComparer.OrdinalIgnoreCase)
        {
            ".ini", ".cfg", ".toml", ".yaml", ".yml",
        };

        /// <summary>
        /// 常见插件载荷扩展名：二进制（DLL/EXE/SO）与"由加载器跑起来的脚本"（.lua）。
        ///
        /// .lua 与 <c>PackageKindDetector.PluginExtensions</c> 保持一致：两套判定对同一个文件
        /// 给出不同类型时，制品类型会随导入入口变化（直接拖入走前者、压缩包走后者），
        /// 部署位置与冲突语义也跟着变。REFramework / UE4SS 的脚本都属这一类。
        /// </summary>
        private static readonly HashSet<string> PluginExtensions = new(System.StringComparer.OrdinalIgnoreCase)
        {
            ".dll", ".exe", ".so", ".lua",
        };

        /// <summary>
        /// 数据迁移场景下的识别。已知该包是否插件（来自旧 ModInfo.IsPlugin）。
        ///
        /// 规则：
        /// - <paramref name="isPluginContext"/>=true → 全部归 PluginFile
        /// - .json/.ini/.cfg/.toml/.yaml/.yml → ConfigFile（迁移时 .json 不做 CNS 区分）
        /// - .dll/.exe/.so → PluginFile
        /// - 图片扩展名 → PreviewImage
        /// - 其他 → ModFile（迁移兜底假设是 MOD 内容）
        /// </summary>
        public static ArtifactType DetectForMigration(string filePath, bool isPluginContext)
        {
            if (isPluginContext) return ArtifactType.PluginFile;

            var ext = Path.GetExtension(filePath).ToLowerInvariant();

            if (ext == ".ini" || ext == ".cfg" || ext == ".json"
                || ext == ".toml" || ext == ".yaml" || ext == ".yml")
                return ArtifactType.ConfigFile;
            if (PluginExtensions.Contains(ext))
                return ArtifactType.PluginFile;
            if (ImageExtensions.Contains(ext))
                return ArtifactType.PreviewImage;
            return ArtifactType.ModFile;
        }

        /// <summary>
        /// 保留安装布局的包（布局规则逐文件给出安装位置，或整体导入时保留了目录结构）里，
        /// 带目录的图片是要装进游戏的载荷，不是包的预览图。**这条判定只在这里写一次**：
        /// 导入（<c>PackageImportService</c>）与部署前归位（<c>InstallLayoutNormalizer.EffectiveArtifactType</c>）都调它。
        ///
        /// 按扩展名识别时图片一律是 PreviewImage，而预览图不部署。对"相对游戏根记位置"的包这是错的：
        /// <c>reframework/images/GraceModular/ModPanel.png</c> 是脚本界面要读的图、
        /// <c>ue4ss/Mods/X/icon.png</c> 是 MOD 自己的资源，漏掉它们 MOD 就缺东西。
        /// 只有包根上的裸图片（<c>preview.jpg</c>、<c>screenshot.png</c>）才是预览图。
        /// </summary>
        public static ArtifactType ForInstalledPayload(ArtifactType type, string? relativeTargetPath)
        {
            if (type != ArtifactType.PreviewImage || string.IsNullOrEmpty(relativeTargetPath)) return type;
            // 按路径段数判断：连续的分隔符、首尾的分隔符都不算一层目录
            var segments = relativeTargetPath.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
            return segments.Length > 1 ? ArtifactType.Other : type;
        }

        /// <summary>
        /// 导入场景下的识别。需要调用方传入"该宿主认可的 MOD 扩展名表"
        /// （来自 <c>EngineProfile.Get(engineType).ModFileExtensions</c>）。
        ///
        /// 规则：
        /// - 图片扩展名 → PreviewImage
        /// - .dll/.exe/.so → PluginFile
        /// - .ini/.cfg/.toml/.yaml/.yml → ConfigFile（注意：不含 .json，与导入流水线对齐）
        /// - 命中 modExtensions → ModFile
        /// - 其他 → Other（导入兜底为 Other 让上层决定丢弃 vs 保留）
        /// </summary>
        public static ArtifactType DetectForImport(
            string filePath,
            IReadOnlyCollection<string> modExtensions)
        {
            if (modExtensions == null) throw new System.ArgumentNullException(nameof(modExtensions));

            var ext = Path.GetExtension(filePath).ToLowerInvariant();

            if (ImageExtensions.Contains(ext)) return ArtifactType.PreviewImage;
            if (PluginExtensions.Contains(ext)) return ArtifactType.PluginFile;
            if (ConfigExtensions.Contains(ext)) return ArtifactType.ConfigFile;
            // 注意 .json 不在这里：压缩包分支刻意不把 .json 当配置，交由包级
            // PackageKindDetector（含 IsModJsonFile 的 CNS 判据）决定它是配置还是 MOD 元数据，
            // 见 ArtifactTypeDetectorTests.Import_JsonNotInConfigList_BecomesOther_NotConfig。
            if (modExtensions.Contains(ext)) return ArtifactType.ModFile;
            return ArtifactType.Other;
        }

        /// <summary>判断扩展名是否为常见图片格式。</summary>
        public static bool IsImageExtension(string extOrPath)
        {
            if (string.IsNullOrEmpty(extOrPath)) return false;
            // 允许传入完整路径或仅扩展名
            var ext = extOrPath.StartsWith('.')
                ? extOrPath.ToLowerInvariant()
                : Path.GetExtension(extOrPath).ToLowerInvariant();
            return ImageExtensions.Contains(ext);
        }
    }
}
