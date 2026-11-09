using System.Collections.Generic;
using UEModManager.Services.Conflict;

namespace UEModManager.Models
{
    /// <summary>
    /// 冲突检测策略。
    ///
    /// <see cref="FilePath"/> 是退化路径：把包的 Artifact 目标路径当成资产键
    /// （非 UE 引擎的游戏、以及所有非 MOD 包都走这条）。
    /// <see cref="ContainerAssets"/> 要打开包里的 .pak/.utoc 读资产索引 ——
    /// 只有这样做才能发现"两个 MOD 改到了同一张贴图"，而它们在磁盘上
    /// 落到的是两个不同的 pak 文件，按文件路径永远比不出来。
    /// </summary>
    public enum ConflictStrategy
    {
        /// <summary>按部署目标文件路径比对。</summary>
        FilePath,

        /// <summary>打开容器读资产索引后比对。</summary>
        ContainerAssets
    }

    /// <summary>
    /// 引擎配置档案，定义每种引擎的 MOD 文件格式、导入过滤器、路径模式等。
    /// </summary>
    public class EngineProfile
    {
        /// <summary>引擎显示名。</summary>
        public string DisplayName { get; init; } = string.Empty;

        /// <summary>MOD 文件扩展名集合（含点号，小写）。</summary>
        public HashSet<string> ModFileExtensions { get; init; } = new();

        /// <summary>直接导入支持的扩展名（非压缩包）。</summary>
        public HashSet<string> DirectImportExtensions { get; init; } = new();

        /// <summary>
        /// 主 MOD 载荷扩展名：游戏从 MOD 目录加载的资源容器（UE 的 .pak 三件套、Godot 的 .pck…）。
        ///
        /// 压缩包 / 文件夹导入据此分流：命中的文件按 MOD 处理、进 MOD 目录；其余文件
        /// （脚本、DLL、配置、松散资源）整单元保留目录结构，作为插件或配置装进游戏目录。
        /// 必须是 <see cref="ModFileExtensions"/> 的子集，且不能含 .json / .dll / .lua 这类
        /// 插件或配置也会用到的扩展名，否则 UE4SS 的 mods.json 之类会被误当成 MOD。
        /// </summary>
        public HashSet<string> BinaryModExtensions { get; init; } = new();

        /// <summary>文件选择对话框过滤器字符串。</summary>
        public string FileDialogFilter { get; init; } = string.Empty;

        /// <summary>默认 MOD 目录模式（相对于游戏根目录）。</summary>
        public string[] DefaultModPathPatterns { get; init; } = [];

        /// <summary>冲突检测策略。</summary>
        public ConflictStrategy ConflictStrategy { get; init; } = ConflictStrategy.FilePath;

        /// <summary>
        /// 共享组件规则：多个 MOD 各带一份、而实际上带一份就够的运行时文件。
        ///
        /// 规则作用于非 MOD 包的条目 —— 那些条目本来就是相对游戏根的文件路径。
        /// pak 内部的资产不走这里：pak 里是引擎资产路径，与 MOD 自带的 ue4ss/ 目录
        /// 没有可比性。
        /// </summary>
        public IReadOnlyList<SharedComponentRule> SharedComponentRules { get; init; } = [];

        /// <summary>
        /// UE 游戏的共享组件规则。
        ///
        /// 路径前缀与文件名都要覆盖：UE4SS 有的包按 ue4ss/ 目录带，有的只把
        /// 代理 DLL 放在 Binaries/Win64 根部 —— 只认前缀会漏掉后者。
        /// </summary>
        public static readonly SharedComponentRule[] UnrealSharedComponentRules =
        [
            new("UE4SS 运行时",
                ["ue4ss/", "binaries/win64/ue4ss/"],
                ["dwmapi.dll", "ue4ss.dll", "ue4ss-settings.ini", "mods.txt", "mods.json", "vtablelayout.ini"]),
            new("CSharpLoader 运行时",
                ["csharploader/"],
                ["version.dll", "b1cs.ini"]),
            new("代理 DLL",
                [],
                ["xinput1_3.dll", "d3d11.dll", "d3d12.dll", "dinput8.dll", "winmm.dll", "dsound.dll"])
        ];
        /// <summary>
        /// GTA5 的共享组件：几乎每个 ASI / 脚本 MOD 都顺手带一份 ScriptHookV、ASI 加载器或 SHVDN，
        /// 它们是同一个运行时，不该报成 MOD 之间的冲突。
        /// </summary>
        public static readonly SharedComponentRule[] Gta5SharedComponentRules =
        [
            new("ScriptHookV 运行时",
                [],
                ["scripthookv.dll", "dinput8.dll"]),
            new("ScriptHookVDotNet 运行时",
                [],
                ["scripthookvdotnet.asi", "scripthookvdotnet.ini", "scripthookvdotnet2.dll", "scripthookvdotnet3.dll",
                 "scripthookvdotnet2.xml", "scripthookvdotnet3.xml"]),
            new("RAGENativeUI / LemonUI",
                [],
                ["ragenativeui.dll", "lemonui.shvdn2.dll", "lemonui.shvdn3.dll", "nativeui.dll"]),
            // 多个 MOD 对 mods 里 update.rpf 的修改（追加载具登记 dlclist、OIV 改档案内文件）
            // 部署时按加载顺序合成一份，不是互相覆盖
            new("按启用的 MOD 合成的 update.rpf",
                ["mods/update/update.rpf"],
                [])
        ];

        /// <summary>文件分组优先级扩展名，靠前的优先作为组名。</summary>
        public string[] GroupPriorityExtensions { get; init; } = [];

        /// <summary>
        /// 全局引擎配置注册表。
        /// </summary>
        public static readonly Dictionary<EngineType, EngineProfile> Profiles = new()
        {
            [EngineType.UnrealEngine] = new EngineProfile
            {
                DisplayName = "Unreal Engine",
                ModFileExtensions = new HashSet<string> { ".pak", ".ucas", ".utoc", ".json" },
                BinaryModExtensions = new HashSet<string> { ".pak", ".ucas", ".utoc" },
                DirectImportExtensions = new HashSet<string> { ".pak", ".ucas", ".utoc", ".json" },
                FileDialogFilter = "MOD文件|*.zip;*.rar;*.7z;*.pak;*.ucas;*.utoc|所有文件|*.*",
                DefaultModPathPatterns = new[] { "Content/Paks/~mods", "Content/Paks/Mods" },
                ConflictStrategy = ConflictStrategy.ContainerAssets,
                SharedComponentRules = UnrealSharedComponentRules,
                GroupPriorityExtensions = new[] { ".pak", ".utoc", ".ucas" }
            },

            [EngineType.Unity] = new EngineProfile
            {
                DisplayName = "Unity",
                ModFileExtensions = new HashSet<string> { ".dll", ".unity3d", ".assets", ".bundle", ".assetbundle" },
                BinaryModExtensions = new HashSet<string> { ".unity3d", ".assets", ".bundle", ".assetbundle" },
                DirectImportExtensions = new HashSet<string> { ".dll", ".unity3d", ".assets", ".bundle", ".assetbundle" },
                FileDialogFilter = "MOD文件|*.zip;*.rar;*.7z;*.dll;*.unity3d;*.assets;*.bundle|所有文件|*.*",
                DefaultModPathPatterns = new[] { "BepInEx/plugins", "Mods" },
                ConflictStrategy = ConflictStrategy.FilePath,
                GroupPriorityExtensions = new[] { ".dll", ".unity3d", ".assets" }
            },

            // RE 引擎的布局规则见 Core 的 ReEngineModLayout：
            // pak 进 REFramework 的 pak_mods/（MOD 目录），natives/ 松散文件与 .lua 脚本按原路径进游戏根。
            // .tex/.mesh 不再列为"直接导入"：单个松散资源没有 natives/... 路径，装到哪里游戏都读不到；
            // 它们的真实扩展名还带版本号（.tex.241106027），按 .tex 本来也匹配不上。
            [EngineType.REEngine] = new EngineProfile
            {
                DisplayName = "RE Engine",
                ModFileExtensions = new HashSet<string> { ".pak" },
                BinaryModExtensions = new HashSet<string> { ".pak" },
                DirectImportExtensions = new HashSet<string> { ".pak" },
                FileDialogFilter = "MOD文件|*.zip;*.rar;*.7z;*.pak;*.lua|所有文件|*.*",
                DefaultModPathPatterns = new[] { UEModManager.Services.Import.ReEngineModLayout.PakModsDirectory },
                ConflictStrategy = ConflictStrategy.FilePath,
                GroupPriorityExtensions = new[] { ".pak" }
            },

            [EngineType.Godot] = new EngineProfile
            {
                DisplayName = "Godot",
                ModFileExtensions = new HashSet<string> { ".pck", ".gd", ".tres", ".tscn" },
                BinaryModExtensions = new HashSet<string> { ".pck" },
                DirectImportExtensions = new HashSet<string> { ".pck", ".gd", ".tres", ".tscn" },
                FileDialogFilter = "MOD文件|*.zip;*.rar;*.7z;*.pck;*.gd;*.tres;*.tscn|所有文件|*.*",
                DefaultModPathPatterns = new[] { "mods" },
                ConflictStrategy = ConflictStrategy.FilePath,
                GroupPriorityExtensions = new[] { ".pck", ".tres" }
            },

            [EngineType.Decima] = new EngineProfile
            {
                DisplayName = "Decima",
                ModFileExtensions = new HashSet<string> { ".bin", ".core", ".stream", ".pak", ".psarc" },
                BinaryModExtensions = new HashSet<string> { ".bin", ".core", ".stream", ".pak", ".psarc" },
                DirectImportExtensions = new HashSet<string> { ".bin", ".core", ".stream", ".pak", ".psarc" },
                FileDialogFilter = "MOD文件|*.zip;*.rar;*.7z;*.bin;*.core;*.stream;*.pak|所有文件|*.*",
                DefaultModPathPatterns = new[] { "Mods", "data" },
                ConflictStrategy = ConflictStrategy.FilePath,
                GroupPriorityExtensions = new[] { ".bin", ".core", ".stream" }
            },

            [EngineType.Diablo4Engine] = new EngineProfile
            {
                DisplayName = "暗黑 4 引擎",
                // MOD 主体：MPQ 打包包；数据：JSON/XML；专属二进制：.stl 字符串、.meta 索引、.d4a 动画；
                // 贴图：.dds（.png 不收，避免误识别普通图片）；启动配置：.wtf。
                ModFileExtensions = new HashSet<string> { ".mpq", ".json", ".xml", ".stl", ".meta", ".d4a", ".dds", ".wtf" },
                BinaryModExtensions = new HashSet<string> { ".mpq" },
                DirectImportExtensions = new HashSet<string> { ".mpq", ".json", ".xml", ".stl", ".meta", ".d4a", ".dds", ".wtf" },
                FileDialogFilter = "MOD文件|*.zip;*.rar;*.7z;*.mpq;*.json;*.xml;*.stl;*.meta;*.d4a;*.dds;*.wtf|所有文件|*.*",
                // mods/ 是 D4ModManager 等加载器约定目录；WTF/ 用于反和谐 Config.wtf。
                DefaultModPathPatterns = new[] { "mods", "WTF" },
                ConflictStrategy = ConflictStrategy.FilePath,
                GroupPriorityExtensions = new[] { ".mpq", ".json", ".stl" }
            },

            // GTA5 的布局规则见 Core 的 Gta5ModLayout：所有 MOD 都是相对游戏根的插件包
            // （ASI / ScriptHookV 进游戏根、SHVDN 脚本进 scripts/、mods/ 文件夹原样），不往 MOD 目录里套包目录。
            // GTA5 的导入整条绕开通用分组，扩展名表只用来标出资源容器 .rpf（只接受 mods/ 里的副本）；
            // .asi / .dll 不能列进来，否则会被标成"MOD 资源"而不是插件载荷。
            // MOD 目录取 mods（OpenIV 的 mods 文件夹），只用来满足"每个游戏都有 MOD 目录"的配置要求。
            [EngineType.RageEngine] = new EngineProfile
            {
                DisplayName = "RAGE",
                ModFileExtensions = new HashSet<string> { ".rpf" },
                BinaryModExtensions = new HashSet<string> { ".rpf" },
                DirectImportExtensions = new HashSet<string>(),
                FileDialogFilter = "MOD文件|*.zip;*.rar;*.7z;*.asi;*.dll;*.cs;*.vb|所有文件|*.*",
                DefaultModPathPatterns = new[] { UEModManager.Services.Import.Gta5ModLayout.ModsDirectory },
                ConflictStrategy = ConflictStrategy.FilePath,
                SharedComponentRules = Gta5SharedComponentRules,
                GroupPriorityExtensions = new[] { ".asi", ".dll" }
            },

            [EngineType.Unknown] = new EngineProfile
            {
                DisplayName = "通用",
                ModFileExtensions = new HashSet<string> { ".pak", ".ucas", ".utoc", ".json", ".dll", ".pck" },
                BinaryModExtensions = new HashSet<string> { ".pak", ".ucas", ".utoc", ".pck" },
                DirectImportExtensions = new HashSet<string> { ".pak", ".ucas", ".utoc", ".json", ".dll", ".pck" },
                FileDialogFilter = "MOD文件|*.zip;*.rar;*.7z;*.pak;*.dll;*.pck|所有文件|*.*",
                DefaultModPathPatterns = new[] { "Mods", "mods" },
                ConflictStrategy = ConflictStrategy.FilePath,
                GroupPriorityExtensions = new[] { ".pak", ".dll", ".pck" }
            }
        };

        /// <summary>
        /// 获取指定引擎类型的配置，不存在时返回 Unknown 配置。
        /// </summary>
        public static EngineProfile Get(EngineType type)
        {
            return Profiles.TryGetValue(type, out var profile) ? profile : Profiles[EngineType.Unknown];
        }

        /// <summary>
        /// 将字符串解析为 EngineType 枚举。
        /// </summary>
        public static EngineType Parse(string? value)
        {
            if (string.IsNullOrEmpty(value)) return EngineType.Unknown;
            return value.ToLower() switch
            {
                "unrealengine" or "unreal engine" or "ue" => EngineType.UnrealEngine,
                "unity" => EngineType.Unity,
                "reengine" or "re engine" => EngineType.REEngine,
                "godot" => EngineType.Godot,
                "decima" => EngineType.Decima,
                "diablo4engine" or "diablo4" or "d4engine" or "d4" or "暗黑4引擎" or "暗黑 4 引擎" => EngineType.Diablo4Engine,
                "rageengine" or "rage" => EngineType.RageEngine,
                _ => EngineType.Unknown
            };
        }
    }
}
