using System;
using System.IO;

namespace UEModManager.Services.Paths;

/// <summary>
/// 固定 MOD 目录规则（纯函数）。
///
/// 有的引擎只认一个目录：RE 引擎的 pak 只有在 REFramework 的 <c>pak_mods/</c> 里才会被加载。
/// 对这类引擎，"MOD 路径"不是一个可以选的设置 —— 配置里存了别的值（老配置、手填、选错文件夹）
/// 一律按"游戏根 + 固定目录"算，否则文件会被部署到加载器不看的地方，界面还显示成功。
/// </summary>
public static class FixedModDirectoryRule
{
    /// <summary>
    /// 实际使用的 MOD 目录。
    /// </summary>
    /// <param name="gamePath">游戏根目录。</param>
    /// <param name="configuredModPath">配置里存的 / 玩家选的 MOD 目录。</param>
    /// <param name="fixedDirectory">引擎规定的固定 MOD 目录（相对游戏根）；null 表示引擎不规定。</param>
    /// <returns>
    /// 引擎规定了固定目录且游戏根已知时返回"游戏根 + 固定目录"；否则原样返回配置值（null 归一成空串）。
    /// </returns>
    public static string Resolve(string? gamePath, string? configuredModPath, string? fixedDirectory)
    {
        if (string.IsNullOrWhiteSpace(fixedDirectory) || string.IsNullOrWhiteSpace(gamePath))
            return configuredModPath ?? string.Empty;

        var root = gamePath.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return Path.Combine(root, fixedDirectory.Replace('/', Path.DirectorySeparatorChar));
    }

    /// <summary>配置里存的 MOD 目录是否与实际使用的不一致（需要迁移 / 提示）。</summary>
    public static bool IsOverridden(string? gamePath, string? configuredModPath, string? fixedDirectory)
    {
        if (string.IsNullOrWhiteSpace(fixedDirectory) || string.IsNullOrWhiteSpace(gamePath)) return false;
        if (string.IsNullOrWhiteSpace(configuredModPath)) return false;

        return !string.Equals(
            Normalize(Resolve(gamePath, configuredModPath, fixedDirectory)), Normalize(configuredModPath),
            StringComparison.OrdinalIgnoreCase);
    }

    private static string Normalize(string path)
        => path.Trim().Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar)
            .TrimEnd(Path.DirectorySeparatorChar);
}
