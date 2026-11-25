using System;
using System.Collections.Generic;
using UEModManager.Services.Conflict;
using UEModManager.Services.Import;
using UEModManager.Services.InstallLayout;
using UEModManager.Services.Loaders;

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

        /// <summary>
        /// 本引擎额外的"安装锚点目录"名：这些名字本身就是文件该待的地方，
        /// 既不能被当成压缩包的包装目录剥掉，也不能当成"这里面装了多个 MOD"的切分依据。
        ///
        /// 通用锚点表（ue4ss / Binaries / Content / b1 / Mods …）在 Core 的
        /// <c>ArchiveTargetPathResolver</c> 里，这里只补引擎自己的：RE 引擎的 natives（松散资源由
        /// LooseFileLoader 按游戏内路径读取）、reframework（脚本与插件）、pak_mods（REFramework 挂载的 pak）、
        /// Unity 的 BepInEx、暗黑4 的 WTF。
        ///
        /// 缺了它们的后果是实打实的：<c>natives/stm/x.tex</c> 会被判成"natives 是包装目录"，
        /// 包名变成 natives、natives/ 那一层被剥掉，文件落到游戏根而不是 natives/ 下 ——
        /// 游戏永远读不到，界面还显示导入成功。
        /// </summary>
        public HashSet<string> InstallAnchors { get; init; } = new();

        /// <summary>
        /// 松散载荷的固定安装根（扩展名 → 相对游戏根的目录）。
        ///
        /// 单文件导入没有方位信息，按这里给出的位置落盘，而不是扔进 MOD 目录或玩家填的目标目录：
        /// RE 引擎的 <c>.lua</c> 是 REFramework 脚本，只在 <c>reframework/autorun/</c> 下才会被加载
        /// （见 <c>ReEngineModLayout</c> 的约定）。其它引擎没有这类固定根，留空即可。
        /// </summary>
        public IReadOnlyDictionary<string, string> LoosePayloadRoots { get; init; }
            = new Dictionary<string, string>();

        /// <summary>
        /// 加载器的安装约定（相对「插件根」= 游戏本体所在目录）：UE 的 UE4SS 目录叫什么、
        /// 脚本 MOD 文件夹放哪、怎么认出一个散装的脚本 MOD 文件夹、哪些配置游戏只读一份。
        /// 游戏自己的本体目录锚点由 <c>GameConfigService.GetInstallLayout</c> 再补进去。
        /// </summary>
        public InstallLayoutRules InstallLayout { get; init; } = InstallLayoutRules.Empty;

        /// <summary>
        /// UE 游戏的加载器约定。UE4SS（3.x 起的目录结构）整个装在游戏本体旁边：
        /// 代理 DLL（dwmapi.dll）与 <c>ue4ss/</c> 并列，脚本 MOD 在 <c>ue4ss/Mods/{MOD名}/</c>，
        /// Lua MOD 的入口是 <c>Scripts/main.lua</c>，C++ MOD 的入口是 <c>dlls/main.dll</c>。
        /// </summary>
        /// <remarks>
        /// 这里给的是默认值（现行结构）。游戏里实际装的是老式结构（<c>UE4SS.dll</c> 与 <c>Mods\</c> 直接在 exe 旁）时，
        /// <c>GameConfigService.CurrentInstallLayoutRules</c> 会按探测结果把 <see cref="InstallLayoutRules.ScriptModsDirectory"/>
        /// 换成 <c>Mods</c>；判定规则在 Core 的 <c>Ue4ssLoader</c>。
        /// </remarks>
        public static readonly InstallLayoutRules UnrealInstallLayout = new()
        {
            LoaderDirectories = [Ue4ssLoader.LoaderDirectoryName],
            ScriptModsDirectory = Ue4ssLoader.SubfolderModsDirectory,
            ScriptModsDirectoryAliases = [Ue4ssLoader.SubfolderModsDirectory, Ue4ssLoader.FlatModsDirectory],
            LoaderCoreFileNames = [Ue4ssLoader.CoreFileName],
            LoaderSettingsFileNames = [Ue4ssLoader.SettingsFileName],
            ScriptModEnableMarker = Ue4ssLoader.EnableMarkerFileName,
            ScriptModListFileNames = ["mods.txt", "mods.json"],
            ScriptModMarkers = ["Scripts/main.lua", "dlls/main.dll"],
            LoaderScriptExtensions = [".lua"],
            SingletonConfigFileNames = ["Engine.ini", "Scalability.ini", "GameUserSettings.ini", "Game.ini", "Input.ini"],
        };

        /// <summary>文件选择对话框过滤器字符串。</summary>
        public string FileDialogFilter { get; init; } = string.Empty;

        /// <summary>默认 MOD 目录模式（相对于游戏根目录）。</summary>
        public string[] DefaultModPathPatterns { get; init; } = [];

        /// <summary>
        /// MOD 目录是固定的（相对游戏根），不由玩家选。
        ///
        /// RE 引擎的 pak 只有放在 REFramework 的 <c>pak_mods/</c> 里才会被加载，别的目录一律无效 ——
        /// 让玩家填等于给了一个只有一种正确答案的输入框。现场的玩家先后把它填成下载文件夹、游戏根、
        /// <c>mods</c>，每换一次，之前部署的文件就留在旧目录里没人管（部署清单按 MOD 目录分开记）。
        /// 非 null 时 <c>GameConfigService.CurrentModPath</c> 恒为"游戏根 + 本目录"，配置里填的值不采用。
        /// </summary>
        public string? FixedModDirectory { get; init; }

        /// <summary>冲突检测策略。</summary>
        public ConflictStrategy ConflictStrategy { get; init; } = ConflictStrategy.FilePath;

        /// <summary>
        /// 部署方式。默认复制；<see cref="DeploymentMode.Vfs"/> 由 AiVfsLauncher 在游戏进程里虚拟出 MOD 文件，
        /// 游戏目录不动，必须从本程序启动游戏才有 MOD。
        /// </summary>
        public DeploymentMode DeploymentMode { get; init; } = DeploymentMode.Copy;

        /// <summary>
        /// 虚拟加载下仍须真实复制进游戏目录的文件（相对游戏根的通配符，见 PathGlob）：
        /// 钩子生效前就会被加载的文件，如代理 DLL、脚本扩展加载器本体。
        /// </summary>
        public IReadOnlyList<string> VfsRealFilePatterns { get; init; } = [];

        /// <summary>
        /// 虚拟加载下收集游戏新建文件的目录（相对游戏根，空串为游戏根），对应 MO2 的 Overwrite。
        /// </summary>
        public IReadOnlyList<string> VfsCaptureDirectories { get; init; } = [];

        /// <summary>
        /// 按游戏根布局导入（见 <see cref="RootLayoutImportPlanner"/>）。非 null 时，导入的每个文件都记相对游戏根的路径，
        /// 部署时不套包目录，导入时不再询问安装目录。
        /// </summary>
        public RootLayoutRules? RootLayout { get; init; }

        /// <summary>
        /// 本引擎的安装位置由它自己的布局规则算出（RE 的 <c>ReEngineModLayout</c>、GTA5 的 <c>Gta5ModLayout</c>）：
        /// 每个文件相对游戏根的位置都是规则给的，导入时不向玩家要安装目录，填了也不采用。
        ///
        /// 不能借 <see cref="RootLayout"/> 表达：它非 null 还会把整条导入分流到
        /// <see cref="RootLayoutImportPlanner"/>，等于给这两个引擎换了一套路径规划。
        /// 想知道"要不要填安装目录"请读 <see cref="LayoutDecidesInstallPath"/>，不要再按引擎枚举判断。
        /// </summary>
        public bool HasOwnInstallLayout { get; init; }

        /// <summary>
        /// 安装位置由导入规则决定（引擎自带布局规则，或按游戏根布局导入），玩家不必填安装目录。
        /// 导入确认框据此不显示"安装目录"，导入服务据此不采用传进来的安装目录 —— 两边读的是同一个值。
        /// </summary>
        public bool LayoutDecidesInstallPath => HasOwnInstallLayout || RootLayout != null;

        /// <summary>
        /// 游戏主程序相对游戏根的位置（如 2077 的 <c>bin/x64/Cyberpunk2077.exe</c>）。
        /// 给出时"游戏路径"记的是游戏根而不是 exe 所在目录。
        /// </summary>
        public string? GameRootExecutable { get; init; }

        /// <summary>存在时优先启动的程序（相对游戏根），如 SKSE 的加载器。</summary>
        public IReadOnlyList<string> PreferredLaunchExecutables { get; init; } = [];

        /// <summary>需要按启用的插件生成 plugins.txt（上古卷轴5 特别版）。</summary>
        public bool ManagesSkyrimPlugins { get; init; }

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
                InstallLayout = UnrealInstallLayout,
                GroupPriorityExtensions = new[] { ".pak", ".utoc", ".ucas" }
            },

            [EngineType.Unity] = new EngineProfile
            {
                DisplayName = "Unity",
                ModFileExtensions = new HashSet<string> { ".dll", ".unity3d", ".assets", ".bundle", ".assetbundle" },
                BinaryModExtensions = new HashSet<string> { ".unity3d", ".assets", ".bundle", ".assetbundle" },
                DirectImportExtensions = new HashSet<string> { ".dll", ".unity3d", ".assets", ".bundle", ".assetbundle" },
                FileDialogFilter = "MOD文件|*.zip;*.rar;*.7z;*.dll;*.unity3d;*.assets;*.bundle|所有文件|*.*",
                // BepInEx 的插件目录：压缩包少打这一层时不能当包装目录剥掉。
                InstallAnchors = new HashSet<string> { "bepinex" },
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
                // .lua 不在 ModFileExtensions：REFramework 脚本是"由加载器跑起来的载荷"，
                // 与 UE4SS 的 lua 同类，制品类型一律算插件（见 ArtifactTypeDetector.PluginExtensions）。
                // 但松散 .lua 仍要能直接拖入 —— 落在 DirectImportExtensions，由下面的
                // LoosePayloadRoots 决定它进 reframework/autorun/（与 ReEngineModLayout 一致）。
                // .tex/.mesh 不再列为直接导入：单个松散资源没有 natives/... 路径，装到哪里游戏都读不到；
                // 它们的真实扩展名还带版本号（.tex.241106027），按 .tex 本来也匹配不上。
                ModFileExtensions = new HashSet<string> { ".pak" },
                BinaryModExtensions = new HashSet<string> { ".pak" },
                DirectImportExtensions = new HashSet<string> { ".pak", ".lua" },
                FileDialogFilter = "MOD文件|*.zip;*.rar;*.7z;*.pak;*.lua|所有文件|*.*",
                // RE 的松散资源由 REFramework 的 LooseFileLoader 按游戏内路径读取，
                // natives/ 与 reframework/ 必须原样保留；pak 交给 REFramework 的 pak_mods/。
                InstallAnchors = new HashSet<string> { "natives", "reframework", "pak_mods" },
                LoosePayloadRoots = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    [".lua"] = "reframework/autorun",
                },
                // pak 进 REFramework 的 pak_mods/（MOD 目录）；详见 Core 的 ReEngineModLayout：
                // REFramework 启动时递归扫描该目录下的 .pak，依次挂到官方最后一个补丁号之后，
                // 不用改名、不用排号，游戏更新新增官方补丁也不会被 MOD 顶掉。
                DefaultModPathPatterns = new[] { UEModManager.Services.Import.ReEngineModLayout.PakModsDirectory },
                FixedModDirectory = UEModManager.Services.Import.ReEngineModLayout.PakModsDirectory,
                ConflictStrategy = ConflictStrategy.FilePath,
                GroupPriorityExtensions = new[] { ".pak" },
                HasOwnInstallLayout = true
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
                InstallAnchors = new HashSet<string> { "wtf" },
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
                GroupPriorityExtensions = new[] { ".asi", ".dll" },
                HasOwnInstallLayout = true
            },

            [EngineType.REDengine] = new EngineProfile
            {
                DisplayName = "REDengine",
                ModFileExtensions = new HashSet<string> { ".archive", ".xl", ".reds", ".lua", ".yaml", ".yml", ".dll" },
                BinaryModExtensions = new HashSet<string> { ".archive" },
                DirectImportExtensions = new HashSet<string> { ".archive", ".xl", ".reds", ".yaml", ".yml" },
                FileDialogFilter = "MOD文件|*.zip;*.rar;*.7z;*.archive;*.xl;*.reds;*.yaml|所有文件|*.*",
                DefaultModPathPatterns = new[] { "archive/pc/mod" },
                ConflictStrategy = ConflictStrategy.FilePath,
                GroupPriorityExtensions = new[] { ".archive" },
                RootLayout = GameRootLayouts.Cyberpunk2077,
                GameRootExecutable = "bin/x64/Cyberpunk2077.exe",
                DeploymentMode = DeploymentMode.Vfs,
                // CET、RED4ext 与各种代理 DLL 在钩子生效前加载，MO2 同样要求把它们真实放进游戏目录。
                VfsRealFilePatterns = ["bin/**", "engine/**", "red4ext/**"],
                VfsCaptureDirectories = [""],
            },

            [EngineType.CreationEngine] = new EngineProfile
            {
                DisplayName = "Creation Engine",
                ModFileExtensions = new HashSet<string> { ".esp", ".esm", ".esl", ".bsa", ".dds", ".nif", ".pex" },
                BinaryModExtensions = new HashSet<string> { ".esp", ".esm", ".esl", ".bsa" },
                DirectImportExtensions = new HashSet<string> { ".esp", ".esm", ".esl", ".bsa" },
                FileDialogFilter = "MOD文件|*.zip;*.rar;*.7z;*.esp;*.esm;*.esl;*.bsa|所有文件|*.*",
                DefaultModPathPatterns = new[] { "Data" },
                ConflictStrategy = ConflictStrategy.FilePath,
                GroupPriorityExtensions = new[] { ".esp", ".esm", ".esl" },
                RootLayout = GameRootLayouts.SkyrimSpecialEdition,
                GameRootExecutable = "SkyrimSE.exe",
                PreferredLaunchExecutables = ["skse64_loader.exe"],
                ManagesSkyrimPlugins = true,
                DeploymentMode = DeploymentMode.Vfs,
                // 游戏根下的文件（SKSE 加载器与运行库、ENB/ReShade 的代理 DLL 与配置）都在钩子生效前加载。
                VfsRealFilePatterns = ["*", "enbseries/**", "reshade-shaders/**"],
                VfsCaptureDirectories = ["Data"],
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
                "redengine" => EngineType.REDengine,
                "creationengine" or "creation engine" => EngineType.CreationEngine,
                _ => EngineType.Unknown
            };
        }
    }
}
