namespace UEModManager.Models
{
    /// <summary>
    /// 游戏引擎类型枚举。
    /// </summary>
    public enum EngineType
    {
        UnrealEngine,
        Unity,
        REEngine,
        Godot,
        Decima,
        /// <summary>
        /// 暴雪自研引擎（暗黑破坏神 4 等）。
        /// 民间俗称"暗黑 4 引擎"，特征：MPQ 打包 + JSON/XML 数据 + .stl/.meta/.d4a 等专属二进制 + Config.wtf 启动配置。
        /// </summary>
        Diablo4Engine,
        Unknown,
        /// <summary>
        /// Rockstar 的 RAGE 引擎（GTA5）。MOD 是往游戏根新增的 ASI / ScriptHookV 脚本 / OpenIV mods 文件夹，
        /// 布局规则见 Gta5ModLayout。放在 Unknown 之后，不改动已有成员的数值。
        /// </summary>
        RageEngine,
        /// <summary>CD Projekt RED 的引擎（赛博朋克2077）。追加在末尾，不改变已有取值。</summary>
        REDengine,
        /// <summary>Bethesda 的 Creation Engine（上古卷轴5 特别版）。</summary>
        CreationEngine
    }
}
