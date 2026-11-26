# 更新日志 / Changelog

本文档记录UE Mod Manager的所有版本更新内容。

## v2.2.0 - 2026-11-12

**内测版（仅内测分发，反馈后再定正式版）：新增生化危机9 / 识质存在、GTA5、上古卷轴5 特别版、赛博朋克2077 支持。**
同时合并了 v2.1.4 的容器解析与引擎接缝修复（影之刃零冲突检测、pak/utoc 旧格式、RE 引擎安装锚点与 `.lua` 落位、导入向导按引擎给扩展名等，详见下方 v2.1.4 一节）。
以及 v2.1.5 的全部修复（临时数据不再占满 C 盘、影之刃零 UE4SS 脚本 MOD 落位与一键修复、Steam 游戏交给 Steam 启动且启动结果如实显示、BepInEx / WTF 锚点大小写，详见下方 v2.1.5 一节）。

**游戏自动搜索**
- 自动搜索改读 Steam 已安装清单（`libraryfolders.vdf` + `appmanifest_*.acf`）：按 appid > 安装目录名 > 标题整段匹配，装在任何一个 Steam 库里都能找到；原来的目录名搜索保留作兜底。识质存在、死亡搁浅2、杀戮尖塔2、暗黑破坏神4 此前没有目录名可拼，只能手动选目录。
- 内置游戏定义收敛到 Core 的 `GameRegistry`（一条记录一款游戏：名字、英文名、引擎、图标、Steam appid、启动壳与本体分开时的目录约定）。新增内置游戏只在这里加一条，`GameRegistryGuardTests` 拦住第二张表。

**启动（与 v2.1.5 的「经 Steam 启动」合并后的规则）**
- 只有要启动的是游戏主程序时才交给 Steam。以下情形一律由管理器原样直接运行，启动中心也不给「改为通过 Steam 启动」：虚拟加载（老滚 / 2077 默认，由 AiVfsLauncher 拉起游戏）、要运行的是加载器（装了 SKSE 的老滚运行 `skse64_loader.exe`）、启动入口与参数由游戏规则指定（GTA5 的 `PlayGTAV.exe -nobattleye`）。判定在 Core 的 `LaunchTargetPolicy`。
- 「启动成功」同样以看到游戏进程为准；加载器拉起游戏后自己退出属于正常交接。

**UE4SS（虚幻引擎游戏的脚本 MOD 加载器）**
- **启用了脚本 MOD 却没装 UE4SS 时会提醒，并可一键安装。** 以前脚本 MOD（Lua / C++）位置装对了、也显示部署成功，可游戏里没装 UE4SS 就完全不生效，管理器一声不吭。现在方案里启用了脚本 MOD、而 UE4SS 没装或装残了（比如 UE4SS.dll 被杀毒软件删掉）时，MOD 列表上方会出现提示条，导入预览和体检报告里也会说明；只装 pak 的玩家不会看到它。
- **一键安装 UE4SS**：从 GitHub 官方仓库（UE4SS-RE/RE-UE4SS）下载最新正式版的普通包，校验完整性后作为一个插件装进游戏本体所在的文件夹——和别的 MOD 一样可以停用、卸载。连不上 GitHub 时可以重试，或者打开官方发布页自己下载，把压缩包直接拖进管理器即可（不用解压，会被认出是 UE4SS 本体）。
- **兼容性说明**：一键安装装的是官方通用版。部分游戏需要 MOD 作者指定的 UE4SS 版本或改过的配置，请以 MOD 说明为准；提示条上可以选「我已自行安装，不再提示」，按游戏记住。装上后游戏打不开或闪退，在列表里停用「UE4SS」即可恢复。
- **认得老式的 UE4SS 目录结构**：3.0.1 及更早的 UE4SS 把 `UE4SS.dll`、`Mods\` 直接放在 exe 旁边，没有 `ue4ss` 这一层。以前管理器只认新结构，脚本 MOD 会被装进老版本根本不读的 `ue4ss\Mods`。现在按游戏里实际装的是哪一种来决定位置；你自己装的 UE4SS（两种结构、代理 DLL 改了名的都算）会显示「UE4SS 已就绪」，管理器不会改动它。之后换了 UE4SS 的版本导致位置对不上时，管理器会提示并一键把脚本 MOD 挪过去。
- **脚本 MOD 不用再手改 mods.txt**：UE4SS 只加载 `mods.txt` 里登记过的、或文件夹里带 `enabled.txt` 的 MOD，很多 MOD 压缩包两样都不带。现在启用这类 MOD 时管理器会自动补上 `enabled.txt`，停用时一起撤掉；你自己的 `mods.txt` 不会被改动。

**「MOD 装错了位置」两套修复的分工**
- RE 引擎游戏（生化危机9 / 识质存在）只走 MOD 列表上方提示条的一键修复（`ReEnginePlacementRepairService`）；其余游戏走通用的落位检测 + 启动时的修复弹窗。同一款游戏不会两套同时出现（`HealthCheckService.UsesEnginePlacementRepair`）。
- 图片归属只有一条规则：保留安装布局的包里，带目录的图片是 MOD 的资源、要装进游戏（`reframework/images/*.png`、UE4SS MOD 的贴图）；只有包根上的图片才是预览图。

**新增内置游戏：生化危机9 / 识质存在（RE 引擎）**
- 引擎 `REEngine`，布局规则见 `ReEngineModLayout`：`.pak` 进 REFramework 的 `pak_mods/`（由 REFramework 自动排在官方补丁号之后，不用改名、不用排号，游戏更新新增官方补丁也不会被 MOD 顶掉）；`natives/` 松散资源原样落游戏根；`.lua` 脚本进 `reframework/autorun/`。
- Fluffy 的 `modinfo.ini` 多选项包按 MOD 根切分（不再把互斥选项并成一个包）；带版本号的松散资源（`.tex.241106027`）不带 `natives/…` 路径时拒收。
- REFramework 加载器状态卡与一键安装 REFramework。
- **修复「导入、部署都显示成功，但 MOD 不加载」**（内测反馈）：
  - MOD 目录固定为游戏根下的 `pak_mods`（`EngineProfile.FixedModDirectory`），不再由玩家选择；老配置里填的别的目录在加载时自动改正。此前手动选游戏目录后 MOD 路径为空，玩家只能自己选，选错后 pak 落在 REFramework 不读的目录。
  - 一个 MOD 一个包：Fluffy 格式（`modinfo.ini` + pak + `reframework/` + `natives/`）不再拆成 pak 包与载荷包，所有文件相对游戏根记位置（pak 为 `pak_mods/<包名>/x.pak`），见 `ReEngineModLayout.PlanInstall`。
  - 把解压出来的 `reframework` / `natives` 文件夹本身拖进来时不再丢掉这一层；单独导入 `modinfo.ini` 改为拒收并说明；`reframework/images/` 下的脚本界面图不再被当成预览图而漏装。
  - 引擎安装锚点改为不区分大小写匹配（此前 Unity 的 `BepInEx`、暗黑4 的 `WTF` 因大小写从未匹配上，顶层目录被当成包名）。
  - **一键修复存量数据**：早期测试版装错位置的 MOD（`reframework` / `natives` 那一层被剥掉、文件留在旧 MOD 目录、只有 `modinfo.ini` 的空包）在 MOD 列表上方给出「一键修复」——撤掉放错的文件、改正安装位置、按正确位置重新部署（`ReEnginePlacementRepairService`，判定规则在 Core 的 `ReEngineLegacyRepairPlanner`）。体检不再要求玩家"先禁用全部 MOD 再去改路径"。

**新增内置游戏：GTA5 传承版 / 增强版（RAGE 引擎）**
- 引擎 `RageEngine`，布局规则见 `Gta5ModLayout`：ASI / ScriptHookV / SHVDN 脚本按相对游戏根的位置落盘（脚本进 `scripts/`、`mods/` 文件夹原样）。
- `.oiv` 按 OIV 安装；追加 DLC（`dlc.rpf` + `dlclist.xml` 登记）合成进 `update.rpf`，与其它 MOD 的登记按加载顺序合并；替换原版的 `.rpf` / 松散资源拒收。
- 启动一律带 `-nobattleye`（只能进故事模式，MOD 不会被带进线上）。

**导入预览**
- 导入确认框改为试运行预览：确认前就能看到会生成哪些包、装到哪里、缺什么。

**新增内置游戏：上古卷轴5 特别版（Steam）、赛博朋克2077（Steam）**
- 引擎 `CreationEngine` / `REDengine`；路径对话框自动找到 Steam 安装，游戏路径记游戏根（2077 的主程序在 `bin\x64`，选到子目录也能认回游戏根），MOD 路径为 `Data` / `archive\pc\mod`。
- 导入按游戏根布局识别（`RootLayoutImportPlanner`）：老滚认 `Data/`，省掉 `Data` 的 `textures/`、`meshes/` 等自动补上，散落的 `.esp/.esm/.esl/.bsa` 放进 `Data`，SKSE 加载器与 ENB 文件放游戏根；2077 认 `archive/ bin/ r6/ red4ext/ engine/`，散落的 `.archive/.xl/.reds/.yaml` 放到默认目录。说明文件、截图不进游戏。
- 带安装向导（FOMOD）的 MOD 与 2077 的 REDmod 暂不支持，导入时明确拒绝并说明原因，不装半套。
- MOD 文件按游戏根相对路径部署，不再套一层包名目录（`Data/{包名}/x.esp` 游戏不会加载）。UE 等现有游戏的路径规则不变。

**虚拟加载（基于 MO2 的 usvfs）**
- 这两款游戏默认不往游戏目录复制 MOD：由随安装包附带的 AiVfsLauncher（GPL-3.0，独立开源）在游戏进程里虚拟出 MOD 文件，游戏目录保持原样，切方案即切 MOD。必须从本程序启动游戏才有 MOD。
- 钩子生效前就加载的文件真实复制：老滚游戏根下的文件（SKSE 加载器与运行库、ENB/ReShade），2077 的 `bin/ engine/ red4ext/`（CET、RED4ext 等框架）。
- 游戏新建的文件（日志、配置、工具输出）收进新增文件区，不落进游戏目录。
- 被杀毒软件拦截等虚拟加载失败时，说明原因与加白名单的位置，并可一键改用复制方式启动；下次正常启动时自动清理复制进去的文件。

**上古卷轴5**
- 按启用的插件生成 plugins.txt：读插件文件头，ESM 在前、前置在依赖者之前，其余保持 MOD 优先级顺序；虚拟加载时按方案映射，不改玩家原文件；复制方式启动时写入原位置并先备份原文件。
- 启动前检查：缺前置、插件数量超过上限时拦下，并说清是哪个插件缺哪个前置。
- 装了 SKSE 时自动从 `skse64_loader.exe` 启动。
- 侧边栏新增「插件顺序」页：最终加载顺序里每个插件的序号、类型（ESM/ESP/ESL）、所属 MOD、前置，缺前置的标红；完整/轻量插件名额进度条。
- 缺前置可以一键修好：缺的前置在 MOD 库里（没启用）时直接启用它，连它自己的前置一起补上；库里也没有的给出 N 网搜索链接。启动中心被拦下时同样一键修好并自动重试启动。
- SKSE 卡片：比对 `SkyrimSE.exe` 版本与 SKSE 运行库（`skse64_x_y_z.dll`）。Steam 更新游戏后启动前就拦下，可选「先不用 SKSE 玩」或「去下载新版 SKSE」。

**赛博朋克2077**
- 侧边栏新增「前置框架」页：CET、RED4ext、redscript、ArchiveXL、TweakXL、Codeware 的安装状态、被几个 MOD 需要、来自哪个 MOD；缺少时写明哪些 MOD 因此用不了，给 N 网下载与导入按钮；框架已在库里但没启用时一键启用。
- 按文件判断 MOD 需要哪个框架：CET 脚本目录、`.reds`、`.xl`、`r6/tweaks`、`red4ext/plugins` 下的 dll，脚本里引用 Codeware。

**两款游戏共用**
- MOD 列表上方的体检条：SKSE / 插件顺序 / 前置框架的状态一眼可见，每张卡片带直接处理的按钮。
- MOD 列表显示专属标记：2077 是「需要 ArchiveXL」/「缺 ArchiveXL」，老滚是「缺前置 N 个」/「N 个插件」；卡片模式只显示有问题的。

## v2.1.5 - 2026-11-24

「临时数据占满 C 盘」「影之刃零 MOD 不生效」「启动游戏重启 Steam」修复版（不含新游戏）。覆盖安装即可，升级后启动约 1 分钟会自动清理一次旧数据，不需要手动操作。

**新增**
- **MOD 列表上方多了「刷新」按钮（快捷键 F5）：重新检查 MOD 文件是否还在。** 以前管理器只认自己记着的东西：你在资源管理器里把 MOD 库里某个 MOD 的文件夹删了，列表照样显示它，启用时才报错；游戏目录里装好的 MOD 被手动删掉、或者被游戏更新 / 重装清掉，列表照样显示「已启用」。现在点一下「刷新」，管理器会去磁盘上核对一遍，每种情况都给你一个能直接解决的选择：
  - **一切正常**：右上角提示「已刷新，没有发现问题」，不弹窗。
  - **MOD 库里的文件夹被删了**：列出是哪几个 MOD，问你要不要从列表里移除。
  - **MOD 库里的没了，但游戏目录里还装着完整的一份**：先问要不要「找回」——把游戏里那一份复制回 MOD 库（复制前会核对内容确实是原件）。不想找回也可以只从列表移除，游戏里的文件默认原样留下，不会被顺手删掉；要连文件一起删，得你自己另外选。
  - **MOD 库里缺了一部分文件**：告诉你是哪个 MOD、缺了几个文件，建议重新导入。不会自动删除，你选了「移除」才删。
  - **已启用的 MOD 装在游戏目录里的文件不见了**（可能是被手动删除，或被游戏更新 / 重装清掉了）：选「重新装回去」或「改为禁用」。
  - **MOD 库所在的位置或游戏目录访问不到**（移动硬盘没插好、网络盘掉线、文件夹被移走）：只提示找不到位置，不会把任何 MOD 当成丢失，也不会移除任何记录。MOD 库里的 MOD 一个都找不到时，同样先当成位置问题提醒你检查。
  - **方案里还启用着、记录却已经找不到的 MOD**：这种情况以前会让启用、禁用、启动全部失败，而列表里又看不到它。现在刷新会把它找出来，问你要不要从方案里去掉（它在游戏目录里的文件原样留下）。
  - 选「只从列表移除」留在游戏目录里的文件，管理器之后不再管理：以后想去掉，需要自己到游戏目录里删除。
- **通过管理器启动游戏时，发现 MOD 文件在游戏目录里丢了会自动装回去，并告诉你一声**（「有 N 个 MOD 的文件在游戏目录里丢了，已重新装好」）。装回去这一步以前就会做，只是悄悄发生，你不知道 MOD 刚才并没有在游戏里。注意：直接从 Steam 启动游戏不经过管理器，丢了的文件不会自动装回，请先在管理器里点「刷新」。
- 启动时的自检多了一项「MOD 文件是否都在」（`ModFiles`），导出的诊断包里能直接看到哪些 MOD 的文件丢了。
- MOD 库里缺文件的 MOD 还处于启用状态时，启用 / 禁用其他 MOD 的报错不再是一串看不懂的路径，而是直接告诉你是哪个 MOD、点「刷新」就能处理。
- **打开管理器时 MOD 库所在的盘没接上（移动硬盘没插、网络盘掉线），列表不再是空的**：以前这种时候加载会在半路悄悄中断，列表一片空白、没有任何提示，把硬盘接好还得重启管理器。现在列表照常显示，点「刷新」会告诉你找不到 MOD 库的位置；接好之后再点一次「刷新」就恢复正常，不用重启。

**修复**
- **MOD 仓库明明放在别的盘，C 盘还是越用越满**：每次启用/禁用 MOD（部署）后，管理器会在 C 盘的 `%LOCALAPPDATA%\UEModManager` 下额外留一份「部署快照」副本，而且从不清理——这些副本其实没有任何用处（撤销部署用的是另一份备份）。现在不再生成，以前攒下的会自动删掉。
- **部署备份固定写在 C 盘**：只要你把 MOD 仓库改到了别的盘，部署备份现在也跟着仓库走（仓库里的 `.deploy-backups` 文件夹），不再占系统盘。旧位置里的备份照常可用，历史记录、撤销、崩溃恢复都不受影响。
- **部署备份只按「最近 10 次」保留，不看大小和时间**：MOD 体积大时 10 次就能占几十 GB。现在同时按 10 次 / 3 天 / 总量 2 GB 清理，最近一次备份始终保留；还没完成的部署永远不会被清。
- **清理只在下一次部署后才发生**：不再部署就永远不清。现在启动 1 分钟后清一轮，之后每 6 小时清一轮。
- **导入压缩包中途被强制关闭后，解压到一半的临时文件夹留在盘上**：现在会定时清掉。
- **影之刃零：UE4SS 脚本类 MOD 导入、部署都显示成功，进游戏却不生效**。原因是管理器把这类 MOD 装进了游戏不会读取的文件夹（启动程序所在的 `PBZ\steam` 下面），而游戏只读 `PBZ\platform\steam\ue4ss\Mods`。现在：
  - 脚本类 MOD、UE4SS 本体（`dwmapi.dll` + `ue4ss` 文件夹）都会装到游戏本体旁边的正确位置。压缩包里多包了几层文件夹（`PBZ\platform\steam\…`）、或者只有一个 MOD 文件夹（里面是 `enabled.txt` 和 `Scripts\main.lua`），都能自动认出来放对地方，不用你自己整理。
  - MOD 自带的图片（地图图标、小地图贴图等）以前会被漏掉不装，现在一起装；MOD 文件夹里的 `enabled.txt` 不再被当成说明文件丢掉。
  - **已经装过的不用重新导入**：升级后打开软件，如果发现有 MOD 装错了位置，会弹出提示，点「立即修复」就自动挪到正确位置，旧位置的文件也会一并清掉。
  - 启动时的自检以前只看文件夹存不存在，装错了位置也显示一切正常；现在会检查 MOD 是不是真的装在游戏会读取的地方。
  - 导入确认窗口里显示的插件 / 配置安装位置，现在就是实际装到的位置。
  - 设置里的「MOD 路径」只管 pak 类 MOD，不需要也不应该为了脚本 MOD 去改它；改成了 `ue4ss` 文件夹的话，自检会提醒你改回来。
- **UE 游戏的脚本 MOD（UE4SS 的 Lua / C++ MOD）装了不生效的另外几种情况**，这一版一并处理：
  - **没装 UE4SS 时会告诉你**。启用了脚本 MOD 而游戏里没有 UE4SS（或者装残了，例如 `UE4SS.dll` 被杀毒软件删掉），MOD 列表上方会出现一条提示：脚本 MOD 需要 UE4SS 才能加载。点「打开 UE4SS 官方发布页」下载，下载后把压缩包直接拖进管理器即可安装，不用解压、不用自己找位置。部分游戏需要 MOD 作者指定的 UE4SS 版本，以 MOD 说明为准；已经自己装好的可以点「我已自行安装，不再提示」，管理器按游戏记住。只装 pak 类 MOD 的玩家不会看到这条提示。
  - **老版本 UE4SS 也能装对位置**。UE4SS 有两种目录结构：现在的（`ue4ss` 文件夹）和老式的（`UE4SS.dll` 与 `Mods` 文件夹直接放在游戏程序旁边）。以前只认前一种，装了老式 UE4SS 的游戏里脚本 MOD 会被放进它不读的 `ue4ss\Mods`。现在管理器会先看游戏里实际装的是哪一种，再决定脚本 MOD 放哪；把老式结构的 UE4SS 压缩包拖进来也能装对。之后换了 UE4SS 的结构，已经装好的脚本 MOD 会被「MOD 装错了位置」检查发现，点一下即可挪过去。
  - **缺 `enabled.txt` 的脚本 MOD 会自动补上**。UE4SS 只加载带 `enabled.txt`（或写进 `mods.txt`）的 MOD，很多压缩包里没带，要玩家自己去改。现在启用时管理器替你补一个，停用时一起撤掉；你的 `mods.txt` 不会被改动。UE4SS 本体和自带 MOD 列表的整合包不受影响。
  - 改了名字的 UE4SS 代理 DLL 也能认出来，不会把装得好好的 UE4SS 报成没装。
  - 管理器不会替你联网下载 UE4SS。
- **「几套配置选一套」的 MOD（例如按显卡分的三套 `Engine.ini`）以前会被整个铺进游戏文件夹并显示成功，实际上游戏一份都不读**。管理器没法替你决定用哪一套，现在不再往游戏里铺这些文件，导入时会明确告诉你需要按 MOD 作者的说明手动选一套放好。只拖了零散脚本文件（缺 MOD 文件夹）的情况同样会当场提醒。
- **点「启动游戏」后 Steam 被弹出来甚至重启，游戏却没打开，管理器还显示「启动成功」**（影之刃零等 Steam 游戏）：以前管理器是直接去运行游戏的 exe，装在 Steam 里的游戏不认这种启动方式，会交回给 Steam 处理，游戏往往就不出现了。现在装在 Steam 库里的游戏会**交给 Steam 来启动**（效果和你在 Steam 里点「开始游戏」一样），不需要任何设置。
  - 启动中心的启动按钮下面会写明这次用的是「通过 Steam 启动」还是「直接运行游戏程序」。Steam 游戏旁边有一个切换链接，想直接运行 exe 的可以点一下，管理器会按游戏分别记住。非 Steam 版照旧直接运行。
  - 「启动成功」现在是真的看到游戏在运行才显示。游戏程序刚打开就退出时会直接告诉你，并可以一键改为通过 Steam 启动再试；已经通知 Steam 但迟迟没看到游戏时，会提示你去看 Steam 窗口（可能在更新、同步云存档或等你点确认），不再假装成功。
  - 启动过程中重复点击不会再把游戏拉起好几次。
- **Unity（BepInEx）与暗黑破坏神4 的 MOD 压缩包里，`BepInEx`、`WTF` 这一层文件夹会被当成多余的包装层去掉**，文件因此装到了上一层、游戏读不到。原因是管理器按小写登记这些文件夹名，却按区分大小写去比对。现在不分大小写。

**说明**
- 2.1.0 之前留下的老备份只按「最近 10 次」处理，不按时间和大小删——升级用户找回被 MOD 替换掉的游戏原文件要靠它们。
- MOD 仓库仍在出厂默认位置时，部署备份的位置不变，只是会按上面的规则自动清理。
- v2.1.4 没有单独更新官网与在线更新提示，本版一并带上它的全部内容（影之刃零冲突检测修复等），从 2.1.3 直接升级即可。
- **顶部的推广信息**：启动后主窗口顶部可能出现一条推广信息（优惠券样式），每天最多一次，点右侧的「×」可一键关闭，2026 年 12 月 31 日之后不再出现。不联网、不统计点击：它的内容和下线日期都写在程序里，不从网上获取；管理器只在本机记下「今天已经展示过」（为了做到每天最多一次），点没点都不记录，也不上报任何数据。点击它会用你的默认浏览器打开推广页面。第一次使用、还在看新手引导时不会出现。

## v2.1.4 - 2026-11-12

影之刃零冲突检测修复版（不含新游戏）。

**修复**
- **影之刃零的 MOD 在冲突分析里读不出任何资产**（面板显示"无法分析"，玩家侧的观感就是"冲突检测没生效"）：这款游戏的 `.pak` 是空壳（索引偏移 0），`.utoc` 是 IoStore v8，旧逻辑前者要求偏移 > 0、后者只支持到 v5，两样都被判 Unsupported。现在两者都能读出资产键。
- pak 读取器支持 v3–v9 旧版布局（u4pak / 早期 UnrealPak 产出的 pak，UE5 游戏照样加载）。
- utoc 条目元数据的步长按文件尾部剩余字节推断（v8 实测 24 字节/条、v2 实测 33 字节/条）：此前固定按 33 读 v8，会让同一批资产被算成互不相同 —— 冲突**漏报**。
- 分开拖入的 `.pak/.utoc/.ucas` 三件套现在合成一个包（此前拆成三个包，游戏一个都不加载）。
- 测试主机在登录窗口用例之后偶尔崩溃、汇总却仍打印"已通过"（实际少跑约 50 个用例）：根因是测试线程没有消息循环。

**改进**
- 冲突比对策略按"这一次要分析的那个游戏"的引擎决定，而不是读"当前引擎"（切换游戏时可能慢一拍）。
- 导入向导的文件选择器按当前引擎给扩展名（Godot 的 `.pck`、暗黑4 的 `.mpq` 此前在选择框里看不到）。
- 引擎自己的安装锚点（RE 的 `natives`/`reframework`、Unity 的 `BepInEx`、暗黑4 的 `WTF`）不再被当成压缩包的包装目录剥掉。
- RE 引擎的 `.lua` 按引擎规则落到 `reframework/autorun`；`.lua` 在两条导入入口上统一按插件载荷处理。
- 添加自定义游戏时若识别不出引擎，不再默默按 Unreal Engine 处理。
- 导入后的索引预热只在"按容器比对"的引擎上读容器。
- 引擎下拉的索引映射合成一份；非 UE 引擎的 MOD 目录推导改用引擎档案规则；CNS 模式命名对齐（专用路径此前从未生效）。

**清理**
- 删除已确认无引用的死代码与空资源（旧邮件服务、ConflictQueries、TogglePlanBuilder、空网盘二维码图片等）。

## v2.1.3 - 2026-10-29

影之刃零首发适配版。

**新增内置游戏：影之刃零（Phantom Blade Zero，UE5，Steam App 4115450）**
- 内置游戏列表、英文显示名、`GameType.PhantomBladeZero`、内置图标（Steam 客户端图标）。
- 路径按 Steam 实装（buildid 26266538）核对：根目录 `PBZ`，启动壳 `steam\PBZ.exe`，本体 `platform\steam\PBZ.exe`（无 `*-Win64-Shipping.exe`），UE 工程目录 `ProjectPBZ`，MOD 目录 `ProjectPBZ\Content\Paks\~mods`，pak 无签名。
- `GameConfigService.MatchPhantomBladeZero`：两个同名 `PBZ.exe` 优先启动壳，缺失时退回本体；`GamePathDialog` 的 exe 选择复用同一规则，找游戏根目录时认 `ProjectPBZ` 子目录（兼顾 WeGame / TapTap 等非 Steam 版目录名）。
- README、官网游戏列表与图标来源表同步。

## v2.1.2 - 2026-10-23

范围：`b42c70e..ddb85c3`（10 个提交）。来源是 2026-10-22 四路审查（`.claude/audit_reports/2026-10-22-four-way-review.md`）的两轮修复，加上同日的动效三批与实测问题修复。

**包类型区分**
- MOD / 插件 / 配置三类判定收成一套：Core `PackageKindDetector`（`.dll/.exe/.so/.asi/.lua` 为插件，纯 Lua 脚本也归插件）+ `PackageKindText`（标签、白话解释、详情标题）。卡片与列表一律绑 `ModInfo.DetectedKind`（来自 `Package.Kind`），不再按扩展名猜。
- 主界面加类型切换（`ModListViewModel.KindFilter`，仓库里只有 MOD 时 `ShowKindFilter` 隐藏整排）；详情面板显示类型、解释与安装位置，「路径」改「包名」。
- 非 UE 游戏压缩包按引擎识别 MOD 本体：`EngineProfile.BinaryModExtensions`（.pck / .mpq 等），修复装错位置。

**更新检查（发布前补修）**
- `UpdateCheck.Parse` 只认扁平 `{latest}`，而 Worker 实际返回 `{code,data:{latest}}`——更新提示自上线起从未生效；单测当时用的是手写扁平样例。现兼容两种格式，新增实抓响应用例。
- 统计关闭时每次会话发一次不带标识的 `GET /app/update`（服务端该路径不落库），统计默认关闭后新用户也能收到更新提示；`MainWindow.StartTelemetry` 无条件启动循环，"未同意不上报"的守卫移到 `TelemetryService.SendAsync`。
- 「MOD 存储设置」窗口文案改为"建议选择空间充足的非系统盘"，不再写"优先游戏所在磁盘"（与不落系统盘规则矛盾）。

**行为变更**
- 切换方案即部署，失败留在原方案并回滚游戏文件（新 `ProfileSwitchService`，方案管理与整合包导入共用）。
- 启动无会话直接进主窗口，不再弹登录窗口；恢复会话不做必然失败的云端校验（修"联网被登出"）；联网探测改探自家 API，去掉 baidu。
- 新版本提示：Core `UpdateCheck` 解析心跳响应，主窗口顶部 `UpdateNoticeBar`。统计关闭时 `TelemetryService` 每次会话改走一次不带标识的 `GET /app/update`（服务端不落库），新用户也能收到提示。
- 游戏更新改写已部署文件：规划器抛 `ExternallyModifiedFilesException`，禁用/删除时提供「交给游戏（推荐）」。
- 批量「卸载」改「删除」并改写确认文案；冲突面板删除重复项加危险确认；插件导入不再自动打「插件」分类。
- 导入：单独导入说明/图片/网页文件跳过（`ImportFileKind.NotAMod`）；Core `GameOriginalFileDetector` 识别原版容器（UE pakchunkN-平台名、global.ucas/utoc，RE re_chunk），确认框默认不勾选；8e7839c 补上官方补丁容器 `pakchunkN-Windows_P`（平台名 + `_P`，自定义名 + `_P` 仍视为 MOD）。同名提示改为如实的"另存为新名字"。
- 仓库默认不落系统盘：`RepositoryDriveAdvisor` 不推荐系统盘；引导被跳过（含更新前就跳过的老用户，启动时 `EnsureDefaultOffSystemDrive`）且默认仓库为空时，自动改到推荐的非系统盘 `盘根\UEModManager\Repository`。用户亲自指定的位置不动，只在生产环境执行。
- 统计：去掉首次启动底部告知条（用户决定），新用户默认不上报；设置页开关显示实际是否上报，只有拨动过才写入（`TelemetryConsent.SettingsToggleValue`，修设置页保存绕过同意）；告知文案按 README 四项清单改写。
- 游戏 / MOD / 备份路径保存与加载时盘符大写（`VolumePaths.UppercaseDriveLetter`），部署状态键比较本就不区分大小写。

**安全与数据一致性**
- `CopyBackend` 改为临时文件 + `File.Move` 替换，复制部署不再穿透硬链接改写仓库源文件。
- 新增与系统语言无关、与顺序无关的 `PackageFingerprint`，重复分组、冲突索引、lock 比对改用它；lock 增加可选 `fingerprint` 字段，旧 lock 退回比 ContentHash（ContentHash 本身未改、未迁移）。
- `AtomicFileWriter` 每次写用独立临时文件名并刷盘（原固定 `.tmp` 并发互踩）。
- `AssetIndexService` 串行化入口，修导入后后台预热与冲突检测并发改 Dictionary。
- 设置页保存误触发仓库自迁移：新增 `RepositoryLocationValidator.ResolveForSettings`，选中即当前仓库时原样返回。
- `CyberMessageBox.ShowError` 弹窗前先写日志。

**UI 与动效**
- 新增 `Infrastructure/MotionAssist`（`Press` / `Lift` / `Enter` / `Appear` / `Shake` / `CountUp` / `AnimateBackground`），尊重 Windows「显示动画」。覆盖：开关滑动、五种按钮按压回弹、卡片悬停上浮与列表入场、导航/类型切换渐变、对话框弹出、错误轻抖、导入确认与冲突分组逐项入场、管理中心数字滚动。
- 导入成功右上角轻提示（此前无任何反馈）。
- 首次使用引导 `Views/OnboardingOverlay`：四步聚光灯，只出现一次（`UiPreferences.OnboardingGuideShown`），修首次定位尺寸为 0 的 ∞ 坐标异常。放弃 Mica 材质。
- 卡片内容圆角裁剪 `Infrastructure/RoundedClip`；卡片信息区上下分区，分类标签 / 冲突角标 / 大小固定贴底（原先被裁掉）。
- 冲突窗口在分析与处理期间显示 `LoadingOverlay`（`IsBusy` / `BusyText`）。
- `CyberSlider` 重做：轨道 BorderLight 色、已拖部分填主色、点轨道直接跳转。
- 修复：卡片边框本地值压住触发器、悬停遮罩 alpha 写反；左栏计数按筛选后列表计算；「⋯」菜单移动分类作用到错误 MOD；非左键误触部署 / 打开详情。

**其他**
- Worker 开发依赖 undici / sharp 升级修复已知漏洞（只影响本地 wrangler 链路，不进生产）。
- 官网改版（首屏宣传片、五个卖点、游戏墙）。

验收：324fc06 时 Core 1487 / 主程序 733 全部通过；后续提交各自补了测试（盘符大写、系统盘排序、`ResolveForSettings`、原子写并发等），发布前以 CI 结果为准。

## 右侧 MOD 详情面板 - 2026-10-14

本批随 v2.1.1 发布，与上一批「窗口边界、错误白话化与英文界面补齐」一起构成 2.1.1 的更新内容。

- **详情面板回归**：点击任一 MOD（卡片或列表都一样）从窗口最右侧滑出 360px 面板，✕ 或 Esc 收起，开合是宽度动画。面板自上而下是预览图、名称、文件名、分类 / 大小 / 安装日期 / 路径、描述，底部是操作区。此前 `ModDetailViewModel` 与 `MainViewModel.IsDetailPanelOpen` 整套逻辑都已写好，却没有任何 View 绑定、也没人调 `ConfigureActions`，属于“已接线但没人用”的死代码，这次把它接上了。
- **面板内整合编辑**：预览图（点图即换）、名称（输入框）、描述（`CyberInputDialog` 新增多行模式，Enter 换行、点确定提交，落盘写包仓库的 `Package.Note`）、分类（弹出菜单，与右键“移动到分类”共用同一实现）；启用 / 禁用与删除也在面板底部。旧的模态详情窗 `ModDetailWindow` 已删除，双击入口一并移除，单点即开面板。
- **修掉一个隐藏的旧实例引用问题**：仓库每次刷新都会重建全部 `ModInfo` 实例，而 `SelectedMod` 与面板的 `CurrentMod` 一直攥着重建前的旧引用，改名、分类改完后界面可能不刷新。现在刷新后按包键重新对齐，面板开合状态保持不变。
- 新增回归测试：`ModDetailViewModelTests`（六个命令转交、空选中安全、未接线抛异常、删除后收起面板、未翻译源串契约）与两条 MainWindow 源码守卫（面板必须绑定到 VM；`ConfigureActions` 只能有一处接线）。

验收：`dotnet build` Release 0 警告 0 错误；`UEModManager.Core.Tests` 1437 通过；`UEModManager.Tests` 701 通过 / 1 跳过。

## 窗口边界、错误白话化与英文界面补齐 - 2026-09-28 ~ 2026-10-11

本批来自 2026-09-28 的全面审查（前端 UX / 架构 / Core 三路）。9-29 的续作会话因模型服务 400 报错中断，在 `MainWindow.xaml.cs` 留下一处断成两行的字符串字面量（18 个编译错误），此后整条分支不可编译；2026-10-11 续完并修复。

- **窗口看不清边界**：三套自绘窗口样式把 `GlassFrameThickness` 设成 0，Windows 就不再画系统阴影，深色窗口叠在深色桌面上边界完全融掉。现改为 1 恢复 DWM 原生阴影；`WindowCorners` 扩展为 `WindowFrame`，Win11 上除圆角外再给 DWM 描一圈浅色边框（`DWMWA_BORDER_COLOR`）；窗口描边统一换成 `BorderLightBrush`。「添加游戏」对话框从透明分层窗口改为 `CyberBorderlessWindow` 样式；「MOD 存储设置」向导保留透明模式，改为外圈留 16px 自绘投影（窗口宽高各加 32，卡片可见尺寸不变）。
- **辅助文字对比度不达标**：`Text500/600/700` 提亮到 #8b8b94 / #7e7e87 / #76767f，在 Bg/Surface 底色上的对比度从 1.9~4.3:1 提到 4.3~6.1:1（原值低于 WCAG 4.5:1）。主题快照已重新生成（含随 Text500 变化的 `SetupRadioOutlineBrush` 与新增的 `CyberDangerButton`）。
- **报错直接甩异常原文**：此前失败提示都是「操作失败：{ex.Message}」，给玩家看 “Access to the path ... is denied” 这类英文和 HRESULT。Core 新增 `UserFacingErrors.Describe`：权限不足 / 文件占用 / 磁盘满 / 路径过长 / 文件缺失 / 压缩包损坏 / 网络 / 超时 / 用户取消都翻译成「发生了什么 + 该怎么办」的白话；自动剥掉 AggregateException / TargetInvocationException / 业务层包一层的 Exception 找真正原因；业务代码自己写的中文说明原样展示；其余兜底「出现了意外错误」。`CyberMessageBox.ShowError` 统一弹窗：标题「{操作}失败」，附「复制诊断信息」（原始异常 + 版本 + 系统只进剪贴板和日志），权限不足时多一个「以管理员身份重启」一键处理。App 致命错误（启动 / 主窗口 / 登录窗口 / 未处理异常）也走同一套，主题资源坏掉时退回系统弹窗但同样不展示原文。共 29 处 catch 改走 ShowError，另有 3 处经 `ShowFailure`（登录窗口，测试注入的弹窗拿到同一份文案）。管理中心操作后刷新列表失败改为「重新加载 / 稍后再说」一键重试，不再让用户「重新打开本窗口」（那等于重启）。
- **不可撤销操作容易误点**：`CyberMessageBox.Show` 新增 `danger` 参数：确认键改用新样式 `CyberDangerButton`（红色填充），默认焦点落在安全项上，Esc 等价安全项、Enter 触发默认键。删除 MOD / 批量卸载 / 删除分类 / 删除方案 / 回滚事务 / 清理未使用文件 / 删除临时文件 / 清理导入残留等 9 处确认框启用，按钮文字改成写明动作的「删除 MOD」「全部卸载」「删除分类」「删除方案」，否定项统一「保留 / 取消」。
- **英文界面缺词条**：SafeEvent 的 44 个操作名统一为中文词条（原先 “Import MOD”、“Batch enable MOD” 这类英文内部名会直接出现在中文弹窗标题里）；错误标题模板 `{0}失败` → `Could not {0}`（操作名译文为动词短语，拼进句中首字母转小写，“MOD ...” 这类缩写开头的不动）。`en-US.json` 补入 58 条并替换 1 条旧键：全部 28 个缺译操作名、按钮（重新加载 / 稍后再说 / 以管理员身份重启 / 复制诊断信息 / 全部卸载 …）、`UserFacingErrors` 的全部白话文案；UiText / SafeEvent / 按钮参数、DescribeError 操作名、XAML `loc:Text` 三路扫描均为 0 缺失。

验收：`dotnet build` 0 警告 0 错误；`UEModManager.Core.Tests` 1437 通过；`UEModManager.Tests` 693 通过 / 1 跳过（快照生成器，按设计跳过）。2026-10-14 实机验收通过，随 v2.1.1 发布。

新增回归测试：`UserFacingErrorsTests`（14 个用例：权限 / 占用 / 磁盘满 / 缺失 / 路径过长 / 损坏 / 网络 / 超时 / 包装剥离 / 兜底不含原文 / 中文说明原样 / 内层已知原因优先）。

## 第五轮实测问题修复 - 2026-09-23

- **冲突面板"一键处理 / 禁用"看起来无效**：磁盘上其实已经生效（方案文件、`~mods` 目录、日志三方印证），失效的是主窗口显示。冲突面板是独立窗口，关掉后没人通知主窗口重算左栏"已启用 / 已禁用"计数（这几个数字是 code-behind 手工算的）。现在 `MainViewModel` 在每次仓库刷新、`AllMods` 重建后于 UI 线程触发 `RepositoryRefreshed`，主窗口订阅一次即可，不再依赖各调用点自己记得重算。面板动作的异常改为写日志并在状态行显示；批量禁用时"找不到 MOD"（接线错误，报错）与"本来就是禁用"（无事可做）分开处理。
- **冲突检测弹窗右上角 × 点了没反应**：`CyberModalWindow` 自绘标题栏的关闭按钮发的是 `SystemCommands.CloseWindowCommand`，WPF 不会替窗口执行它，没有绑定时按钮的 CanExecute 为 false。只有自己在 XAML 里写了 `CommandBindings` 的窗口能关，冲突面板、输入框、消息框、捐赠、MOD 详情这 5 个都关不掉。现在 `WindowCommands.RegisterClassBindings` 在 App 启动时给所有 `Window` 注册类级绑定（关闭 / 最小化 / 最大化 / 还原），窗口自带的实例级绑定仍然优先。
- **列表模式选中样式难看**：选中态把整条描边换成主色，底部 1px 分隔线跟着变青，多选时就是一排青色横线，底色 `ItemActiveBrush` 又和表面色几乎一样。现在底色用主题已有的选中色 `SetupSelectedBrush`（悬停叠加 `SetupSelectedHoverBrush`），左侧是一根独立的圆角指示条，分隔线保持中性色。侧边栏分类的选中项同步改为与"全部 MOD"等导航项一致的青色文字。
- **列表右侧写着分类，左侧"分类目录"却是空的，也没有地方改分类**：分类的权威存储是 `Package.Tags`，侧边栏读的却是另一份分类文件，从来没有人把前者同步给后者；右键"移动到分类"的子项由目录生成，于是也是空的。现在每次仓库刷新都把列表里出现的分类补进目录（没有标签的包显示为"未分类"，目录里也会有"未分类"；内置分类按固定顺序排，内置名不标成自定义，英文界面下与列表一样显示译名）。补上同步后，改名 / 删除分类必须连包上的标签一起改，否则下一次刷新会按旧标签把旧分类补回来：`MainViewModel.RenameCategoryAsync` 就地替换标签（不改变主分类），`DeleteCategoryAsync` 从所有包上摘掉该标签（附带标签也摘，摘空即未分类），两者都只在最后刷新一次；有包写失败时保留目录条目并如实报错。"未分类"不能改名，里面还有 MOD 时不能删；改成已有的名字会被拒绝。标签变换规则落在 Core 的 `ModCategoryAssignment`（`DisplayCategoriesFor` / `SelectMissingCategories` / `RenameTag` / `RemoveTag`）。
- **测试偶发失败**：`ButtonTextFitTests` 的英文用例会把进程级界面语言切成英文，但它在可并行的主题集合里，同一时刻断言中文文案的用例（冲突模块的"找不到 MOD"）会偶发失败。已移入禁用并行的语言集合。
- 顺带修正：删除分类确认框的英文词条键名在写入时丢了单引号，英文界面下永远查不到翻译。

新增回归测试：`WindowCommandsTests`（模板里的 × 真能关掉没写绑定的窗口、实例级绑定优先、启动时注册）、`CategorySyncTests`（补齐目录落盘、刷新即同步、改名 / 删除全链路且重读仓库后不复活、改成已有名字被拒绝）、`ModCategoryAssignmentTests` 的显示规则 / 缺失分类排序 / 改名与删除标签变换九条、`ConflictModuleIntegrationTests` 的批量禁用触发刷新事件。

## 冲突检测模块重做 - 2026-09-22

**为什么重做。** 旧冲突面板的判据是"文件路径 + 胜者/败者"，对普通玩家不成立：装 20 个 MOD 报出 582 条冲突，其中 580 条是"内容完全相同的重复"（两个包各带一份同样的 UE4SS 载荷，装哪个都一样），真正的分歧只有 2 处 —— 用户会数自己的 MOD 个数然后判定软件在乱报。更要紧的是判据本身错位：两个 UE MOD 完全可以部署到不同目录、却替换**同一张** `T_WuKong_Born_Cloth_Ring_D.uasset`，只比文件路径永远看不见这种冲突。

**新定义。** 判据换成**资产**：读 `.pak` / `.utoc` 内部的资产索引，按资产键聚合所有者，内容真的不同才算冲突。呈现上：

- **一个冲突组 = 一个决策**，两成员给"禁用 X"、三成员及以上给"只保留 X"，按钮上写 MOD 名。
- 不出现"胜者""败者""覆盖规则""优先级"；不显示"当前生效的是谁"（那取决于引擎加载顺序，本程序不掌握）。
- 组按共同资源数降序；内容相同的重叠归入"重复"而不是"冲突"。
- 面板底部只有一个"关闭"，每个动作点击即生效并重新部署，**没有"应用"按钮**。
- 主列表卡片加角标（红色数字 = 冲突组数，灰色"重复"标签）与右键"查看冲突"。
- 启动中心的冲突步骤读 `ConflictReport.Groups.Count`。

**容器格式。** `PakIndexReader` 支持 v8–v11，含黑神话·悟空 pak 的 **+2 字节页脚变体**（判定方式是"校验 IndexOffset 落点是否在页脚之前"这个格式不变量，而不是匹配某版特有字段）；`IoStoreTocReader` 支持 v2–v5，路径取自末尾的 `FIoDirectoryIndexResource` 目录树、指纹直接取自 ChunkMetas 的 `ChunkHash`（因此**不读 `.ucas`**）。指纹一律先比 `Size + StoredSize + CompressionMethod`，三者有任何不同即断定内容不同，绝大多数比较不碰磁盘。

**删掉了什么。** `ConflictGrouping`、`ConflictAnalysisResult`、`ConflictResultWindow`、`ConflictAnalyzer`、`ConflictPanelLayoutTests`、`ConflictPanelRenderProbe`，以及面板上的这些入口：整组改用它 / 改用它 / 撤销决定 / 清除全部决定 / 自动解决全部 / 设为胜者。`ResolvedView` 的 `PendingConflictCount` / `DecidedConflictCount`、`EngineProfile.SupportsConflictDetection` 一并删除。**部署层的覆盖规则保留** —— 它仍是"关掉一个 MOD 之后同路径落盘哪一份"的求解器。

**导入侧三处。** ① 重复内容拦截：按"逐文件哈希的多重集"判重（不用把 `RelativeSourcePath` 也算进去的 `Package.ContentHash`），命中即清理并提示"仓库已有相同内容的 MOD：{名}"，压缩包与直接拖入 `.pak` 两条路径都拦。② 说明文件不进包：单元根上的 `readme*` / `说明*` / `*.txt` 不再被复制进游戏 Win64 根；单元被包了一层 MOD 目录时靠"是否只有一个顶层目录"识别，`ue4ss/Mods/mods.txt` 这类运行时附件不受影响。③ 导入后 `WarmUpAsync` 后台预热索引。

**探针结果（对 `D:\UEModManager\Repository` 的 20 个包 / 15 个 MOD 跑真实索引）。** 7 组冲突、2 处重复、2 个共享组件、2 处内容相同重叠被隐藏、1172 个共享组件文件不参与比对、0 个无法分析。设计文档期望的 8 对成员关系里 7 对成立（4 个披风 MOD 合并成 1 个 4 成员组，覆盖其中 4 对）；**1 处偏离**：`nezha_110` ↔ `nezha_1145` 在真实数据里**零共同资产**（前者挂载 `b1/content/xjdyz/`，后者挂载 `b1/content/00mainhz/characters`），该条期望不成立，以代码与真实数据为准。

## 第四轮实测问题修复 - 2026-09-21

针对第四轮实机复核的六条问题：

- **代理 DLL 被隔离进包子目录，插件 MOD 一个都没生效**：真缺陷，已修。UE4SS 靠 `dwmapi.dll` 代理注入、CSharpLoader 靠 `version.dll`，两者必须与 `b1-Win64-Shipping.exe` 同目录才会被 Windows 加载器拾取。旧实现给非 Mod 包的**裸文件名**一律加一层包目录隔离，于是它们落在 `.../Win64/超级筋斗云/dwmapi.dll`、`.../Win64/黑神话26年8月最新版自动闪避MOD/version.dll` —— 布局看着"有文件"，对游戏完全无效。根因是"这个包的相对路径本身就是安装位置"这件事没被记录，只靠路径里有没有斜杠猜。现在 `Package.PreservesInstallLayout` 显式记录它（目录导入 / 压缩包整体导入 / `ImportPluginAsync` 的目录分支为 true，随 manifest 一起持久化），`DeploymentTargetPathBuilder.ComputeTargetPath` 对它不再套包目录。同名冲突改由冲突检测 + 覆盖规则处理 —— 目录隔离恰恰是把代理 DLL 关进无效位置的元凶。
- **单 MOD 无包装目录时包名变成 `b1`**：真缺陷，已修。导入单元按解压根下第一段目录名命名，而"用户单独拖入解压后的「超级识破」文件夹"（内部直接是 `b1\Binaries\Win64\...`）和"压缩包内容直接是 `b1\Binaries\...`"这两种常见形状里，第一段是项目名而不是 MOD 名。现在 `ArchiveTargetPathResolver.InstallAnchors` 纳入 `b1`，新增纯函数 `ArchiveImportUnitResolver.LooksLikeSingleModLayout` 识别"整个输入就是一个 MOD 的内部结构"，命中即退回单单元、用压缩包名 / 文件夹名命名，并记一条 `LogWarning`。
- **「应用」冻结裁决后没有任何撤销入口**：真缺陷，已修。`Apply_Click` 把待处理项按当时优先级写成**显式用户覆盖**，规则一旦写下就钉在旧胜者上：用户后来调整方案优先级、或更新了某个 MOD，面板都不会跟着变。`ConflictAnalyzer` 早有 `RemoveOverrideAsync` / `ClearAllOverridesAsync`，但 UI 里一个调用方都没有 —— 想反悔只能手改方案文件。现在冲突面板补两个入口：组标题右侧的「撤销决定」（对该组 `IsUserOverride` 的路径批量移除后重算）与底部「清除全部决定」（`CyberMessageBox` 二次确认后清空本方案全部覆盖）；两者都置 `OverridesChanged`，已有的重新部署链路随即使磁盘跟上。
- **导入失败提示在对话框关闭之后才弹出**：真缺陷，已修。原实现先赋 `DialogResult = true`（赋值即关窗），再调 `ReportFailedImports`；`CyberMessageBox.Show(owner)` 只在 `owner.IsVisible` 时设 Owner，于是提示丢掉 Owner、落到主窗口后面或屏幕中央，用户根本看不到。现在改为"先报失败、再关窗"，并按 `DialogResult` 赋值即关窗的语义去掉多余的 `Close()`。
- **「整组改用它」逐条落盘**：「超级识破 ↔ 超级筋斗云」那一组有 569 个文件，旧实现循环调 `SetOverrideAsync`，每次触发一次方案文件全量序列化 + 写盘，点一次卡顿明显。新增 `ConflictAnalyzer.SetOverridesAsync` / `RemoveOverridesAsync` 批量接口（只落盘一次），`SetOverrideAsync` / `RemoveOverrideAsync` 改为其单元素形式，三处调用方（整组改用它、自动解决全部、组级撤销）全部改走批量路径。
- **`UEModManager.Core` 里出现文件系统 IO**：`ArchiveImportUnitResolver.ResolveUnitName` 曾用 `Directory.Exists` 判断"第一段是目录还是文件"。Core 层是纯函数 + 纯模型，不碰 IO。判据其实已经现成：走到那一步说明相对路径还有第二段，而文件不可能有子路径 —— 第一段必然是目录，那次 IO 纯属多余，已删除。
- **游戏根下多出一个以 MOD 命名的杂项目录**（T1 实机验收的残留项）：真缺陷，已修。压缩包的真实形状是 `MOD名/自动闪避/b1/Binaries/Win64/version.dll` 加 `MOD名/说明与事项.txt`。共有包装目录（MOD 名）原本是在**剥掉游戏根锚点之后**才算的，而剥锚点会把最短的那条路径削成裸文件名（`version.dll`），共有前缀从此算不出来：命中锚点的文件正确落到游戏根，没命中锚点的说明文档却带着 MOD 名目录一起落进游戏根，磁盘上于是留下 `Win64/黑神话26年8月最新版自动闪避MOD/说明与事项.txt`。现在把"相对解压根的原始路径"（新纯函数 `ArchiveTargetPathResolver.ResolveRelativePath`，不剥锚点）与"剥锚点后的目标路径"分开，共有前缀在**未剥锚点**的路径上算出、作为 `commonPrefix` 传回 `Resolve`，顺序固定为"先剥包装目录、再剥锚点"。

新增回归测试：`ImportFailureSummaryTests`（导入失败汇总的三种计数形态）、`ArchiveImportUnitResolverTests` 的 `LooksLikeSingleModLayout_*` 四条、`ArchiveTargetPathResolverTests` 的 `Resolve_CommonPrefixBeforeAnchor_StripsModNameFromFileWithoutAnchor` / `ResolveRelativePath_DoesNotStripGameAnchor`、`DeploymentTargetPathBuilderTests` 的 `ComputeTargetPath_LayoutPreservingPlugin_*` 与旧数据兼容三条、`FolderImportIntegrationTests` 的代理 DLL 落点、`FolderWithProxyDllAndTopLevelReadme_LeavesNoModNamedDirectoryAtGameRoot` 与"单 MOD 用文件夹名 / 压缩包名而非 `b1`"四条、`ConflictDecisionIntegrationTests` 的 `LayoutPreservingPlugins_IdenticalProxyDll_ResolvesToOneFileAtGameRoot` / `RemovingOverride_RestoresPriorityRulingAndRedeploysLoserFile` / `SetOverridesAsync_WritesAllRulesInOneSave` / `RemoveOverridesAsync_ClearsSeveralRulesAtOnce`，以及 `ConflictPanelLayoutTests` 新增的撤销入口断言（按钮真的被构造出来、无覆盖时"清除全部决定"置灰）。

## 首次实测问题修复 - 2026-09-17

针对 v2.1.0 首次实机测试反馈，逐条排查五个体感问题后的结论与修复：

- **RAR 导入失败**：设计如此，非缺陷。RAR/7z 依赖用户电脑的解压环境，可能失败或让中文文件名乱码，客户端会提示先用 WinRAR/7-Zip 手动解压。**手动解压后的文件夹现在可以直接拖入导入**（此前被 `File.Exists` 判定拒成"文件不存在"）。
- **解压后丢文件夹进去不成功**：真缺陷，已修。`ImportSingleAsync` 不接受目录，而唯一支持目录的 `ImportPluginAsync` 在生产链路上零调用方。现在文件夹按内容分流：含 `.pak` 走 MOD 分组，否则整包保留目录结构。导入面板也不再丢弃文件夹并会给出提示。
- **手动压缩后导入只保留 2% 文件**：真缺陷，已修。旧实现用引擎扩展名白名单过滤，插件载荷（`.lua`/`.dll`/`.txt`）整包丢弃且不留日志（实测 1194 个文件丢 1174 个）。现改为黑名单排除调试符号/日志/第三方可执行程序，并把丢弃数量写进日志。分流只看 `.pak/.ucas/.utoc`，其余载荷整包保留。
- **冲突检测到但"替换"不生效**：真缺陷，已修。用户覆盖规则用加载顺序键（`@mod/shared.pak`）保存，而 `ResolvedViewBuilder` 只用含包目录的实际路径比对，规则永远匹配不上候选——磁盘上两个包目录都还在。现在覆盖规则能命中候选，败者条目不再进入最终视图，部署时按托管归属移除；冲突面板新增"设为胜者"，面板关闭后自动重新部署。
- **邮件验证码发送失败**：不是 Brevo 的问题，是 Worker 从未重新部署。线上 `/api/auth/otp/request` 与 `/api/auth/otp/verify` 均返回 404，而源码早已包含这两个路由（2026-09-09 引入）。Brevo 密钥与发件授权均正常。**已重新部署 Worker**，`/api/auth/otp/request` 现已返回 200 与 challenge。客户端同时补上非 2xx 的日志（此前 404 是"正常响应"，日志里一个字都没有）。

顺带修复：拖入文件夹不再无提示失败、中国 MOD 名分类(仅 5 组关键词导致中文名全落"其他")、背景图拖动时刷 62 行日志、非 MOD 包目录结构丢失（`ue4ss/Mods/mods.json` 曾被部署成 `<gamePath>/mods.json`）。

## 第二轮实测问题修复 - 2026-09-17

针对第二轮实机测试反馈的三条体感问题：

- **导入 `0916.zip` 解压后只有一个名叫 `0916` 的条目**：真缺陷，已修。整包被并成一个包 —— 旧实现把全部 `.pak` 丢进同一分组池按基础名分组、把全部非 MOD 载荷折成一个以压缩包名命名的包，压缩包内顶层目录的边界在这一步被丢掉。现在按**顶层目录**切成多个导入单元，一个目录 = 一个 MOD（实测该压缩包由 1 个巨型包变为 20 个包），每个单元内部再按原有规则分组；单元名天然互不相同，此前被迫产生的 `_2` 后缀也不再出现。
- **导入过程无感，需要 loading 动画**：真缺陷，已修。`LoadingOverlay` 早先只是主窗口里一段没有任何消费者的 XAML（`IsLoading` / `LoadingMessage` 改了也没人听），遮罩永远停在 `Collapsed`；同时导入直接跑在 UI 线程上，解压 + 写 1189 个文件约 15 秒全程把消息泵堵死。现在抽成带转圈弧的 `LoadingOverlay` 用户控件（沿用既有主题令牌），主窗口绑定 `IsLoading` / `LoadingMessage`，导入确认对话框在导入期间显示遮罩并把导入整批搬到后台线程。
- **冲突检测没生效**：与第一条同一根因，已随之修复。所有文件同属一个 `PackageKey` 时，`ConflictDetector` 按包去重后只剩一个声称者，“两个包抢同一路径”永远不成立。按顶层目录拆包后，实测该压缩包的 **582 条冲突全部浮现**，其中 2 条 `Warning` 是内容真实分歧（`CSharpLoader/b1cs.ini`、`version.dll`），其余为内容相同的 `Info` 重复。

顺带补上 `应用冲突选择...` / `应用冲突选择失败` 的英文条目：加载提示此前从未渲染过，这类只在加载遮罩里出现的文案一直没被发现缺翻译。

### 弹窗按钮文字溢出（同批次）

第二条实测反馈：弹窗的确认按钮"样式没有显示完全，文字溢出"。根因在主题而不是某个窗口：

- `CyberPrimaryButton` / `CyberSecondaryButton` 的 `ControlTemplate` 里 Border 上既没有 `TemplateBinding Padding`、样式也没有默认 `Padding`，于是调用方写的 `Padding="16,0"` 被**静默丢弃**。`CyberMessageBox.CreateButton` 早就写了 `Padding` 与 `MinWidth=80`，一直没生效。内边距被丢掉后按钮缩到只剩内容宽度，文字直接顶到圆角上，首尾字符被切。
- 各弹窗又把按钮宽度写成固定值（60~140），长文案与英文译文进一步压边。

修复：模板消费 `Padding` 并给出默认值 `16,0`；全部固定 `Width` 改为 `MinWidth`，让按钮按内容撑开。同时修掉 `ManagementCenterWindow` 底部"说明文字与导出按钮同处一个无分列 Grid 单元格"造成的文字重叠。

新增回归测试 `ButtonTextFitTests`：对全部窗口在中文与英文下逐一检查每个可见按钮，"内容 + 内边距 + 边框"是否能被实际宽度容纳。判据刻意不重新挂载按钮 Content —— 确认按钮的内容是内联 `StackPanel`，已有父级，重新挂载会量出 0 宽度而恰好漏掉出问题的那个按钮。测试另有"至少检查到 20 个按钮"的下限断言，防止遍历失效后退化成空转。已反向验证：把主题改回修复前状态，该测试会精准报出全部被挤压的按钮。

## 第三轮实测问题修复 - 2026-09-20

针对第三轮实机测试反馈的三条问题：

- **圆角矩形按钮圆角统一 8px**：真缺陷，已修。修复前同一屏上并存 **6 / 7 / 10 / 14** 四种圆角（主工具栏 14、侧栏导航 10、视图切换 6、方案卡片"新建方案"10、存储位置向导按钮 7），视觉上像五套不同控件。主题新增 `RadiusButton = 8` 令牌，四个按钮样式与两处窗口自带模板全部改指它；主窗口、启动中心、设置的二十余个"Border 充当按钮"也统一到 8。圆形按钮（头像、圆形图标钮）与卡片/图标预览框刻意不动 —— 改成 8 会把圆变方。
- **20 个 MOD 报出 582 个冲突**：不是检测过量，是**呈现粒度**错了。检测粒度是目标路径，用户的心智模型是 MOD 之间。582 条里 580 条是"内容完全相同的重复"（两个包各带一份同样的 UE4SS 载荷，装哪个都一样），真正的分歧只有 2 处（`CSharpLoader/b1cs.ini`、`version.dll`）。把 580 和 2 加在一起报"582 个冲突"，用户只会数自己的 MOD 个数然后判定软件在乱报。现在按**当事方**（胜者 + 败者集合）折叠成"哪几个 MOD 之间有冲突"：实测该数据集由 582 条折叠为 **4 组**，徽标与说明只报待处理数（2），重复单列且默认折叠，分组标题带"· N 处待处理 / · 已决定"，路径行分三态（内容相同 / 内容不同 / 已决定）。
- **自动解决 / 应用都没能消除冲突**：真缺陷，已修，且比表面更严重 —— `AutoResolve_Click` 只做一次 `AnalyzeAsync()` 后重画界面，输入相同输出必然相同，**纯空操作**；`Apply_Click` 只设 `DialogResult` 就关窗，不写任何状态。而"设为胜者"是逐条路径写覆盖规则，面对 582 行平铺，用户点一次等于什么都没变。现在"整组改用它"把组内所有路径一次性判给某包、"自动解决全部"把每处内容分歧按优先级定案并写成显式规则，"应用"再依据 `OverridesChanged` 触发重新部署。内容相同的重复不写规则：写进去只会撑大方案文件而没有行为差异。

日志对照：修复前连续 4 次 `冲突分析完成: 20 个包, 1187 个文件, 582 个冲突 (0 个用户覆盖)` —— 用户每点一次"自动解决/应用"，用户覆盖数始终是 0，这正是"点了没用"的直接证据。

新增回归测试：`ConflictGroupingTests`（分组折叠）、`ConflictDecisionIntegrationTests`（定义胜者 → 待处理归零、败者的分歧文件不再进入最终视图、磁盘上确实写的是胜者内容）、`ButtonCornerRadiusTests`（按钮角色圆角必须为 8，并带检查数量下限；已反向验证：把侧栏导航改回 10px 会精准报出该元素）。

### 冲突面板"应用成功却看起来没成功"的剩余两处读数缺陷（同批次，紧随其后）

决策链路修好后复测，面板仍有两点在继续输出"你没点成功"的信号。它们与决策无关，只关乎读数，因此单独记：

- **标题图标写死橙色警告三角**：状态已变成"已全部决定"，标题旁照旧是黄三角 —— 文字说"已决定"、图标说"还有问题"。现在图标随状态切换（待处理橙三角 / 已全部决定绿勾）。
- **路径行溢出叠字**：路径与右侧状态徽标套在水平 `StackPanel` 里，而 `StackPanel` 以**无限宽度**测量子元素，路径 `TextBlock` 于是按全文宽度报告所需尺寸，`TextTrimming` 永不生效 —— 实测长路径右边界压过徽标左边界约 15px，糊成一团。改用两列 `Grid`（图标 `Auto` + 路径 `*`）后路径拿到确定可用宽度，省略号与完整 `ToolTip` 才真正生效。

同时改掉 `ConflictAnalyzer` 的完成日志：原来只报"582 个冲突"，正是把用户推向"软件在乱报"的那句话；现在拆成"目标路径重叠 582 处 = 内容分歧 2 处待处理 + 0 处已决定 + 580 处内容相同"，与面板一致。

新增回归测试 `ConflictPanelLayoutTests`：用**量出来的几何**断言路径右边界不越过徽标左边界（待处理/已决定两种状态都查），并断言标题图标在两种状态下的字形与颜色。已反向验证：把路径行改回水平 `StackPanel` 会报"路径右边界 562.0px，徽标左边界 547.0px"；把标题图标写死橙色会报字形不符。
## 群聊入口更新 - 2026-09-10

- 软件、中英文 README、官网与随包说明统一使用[爱酱MOD管理器交流群](https://qm.qq.com/q/5PeqQxiszC)，群号 **147223127**。
- 软件反馈页、README 和官网帮助页展示新的 QQ 入群二维码。

## 工作树改动 - 2026-09-05（未发布）

- 接续 9 月 4 日消融，删除无入口窗口、重复旧 MOD 写入服务、无效设置和闲置依赖。
- 恢复主界面仍需要的类型转换器注册，修复管理中心错误资源引用；本机账户页改为真实只读数据。
- 部署异常现在终止启动；启动中心出错时不再绕过流程直接运行游戏。
- 安装脚本改用全新 publish 暂存目录，防止打入残留 DLL；CI 纳入 Worker 自测。
- 修复审计 F01–F08：空方案部署清理、同大小内容更新、配置合并与 UserFix 部署、解压硬预算、邮件验证码协议、持久原子限流、云端账户契约、Profile 冲突规则往返与隔离。
- 新增安装范围部署清单，回滚同步归属并保留游戏原件；旧文件仅凭可靠事务记录迁移。覆盖规则采用可移植路径，旧全局规则按方案迁移。
- 修复崩溃时执行日志落后于文件写入造成的恢复遗漏，覆盖部分回滚后的重载重试；未记录的新增文件只有哈希匹配才删除。
- 旧任意内容邮件端点停用；新版客户端与 Worker 需配套发布，Worker 需新增 Durable Object 绑定及 migration。
- Debug / Release 均 0 警告、0 错误；Core 1211、应用 582 项通过，1 项手动快照生成器跳过；Worker 58 + 18 项、实际桌面协议 17 项通过。

当前实现与设计边界见[架构总览](docs/architecture/overview.md)，验证命令见[开发文档](docs/README.md)。以下记录保留各版本当时的状态。

---

## [v2.0-rc2] - 2026-04-30（数据隔离 + 三态机 + 事务回滚 全面审查 / 修复批 A）

本次发布做了一次彻底的代码库审查（数据隔离、启用/禁用/卸载状态机、事务/回滚/崩溃恢复），按"严重 / 重要 / 建议"三档识别 14 项风险，本批次完成 7 项严重 + 重要修复（修复批 A）。

### 🛡 事务安全网（S5 / S6 / S7 / W5 / W6）

| 修复点 | 之前的问题 | 修复方式 |
|--------|----------|---------|
| **S5** RollbackAsync 假成功 | 单步失败 catch 吞异常，最终仍标 `RolledBack`，CrashRecoveryScanner 永远扫不到 | 加 `DeploymentStatus.PartiallyRolledBack` + `RollbackFailure` 列表；中途失败累积失败记录，状态不再静默成功 |
| **S6** 事务消失 | 写盘前崩溃 → transaction.json 不存在 → 孤儿备份永远清不掉 | `ExecuteAsync` 创建事务后立即 `SaveTransactionLogAsync` 一次（`InProgress` 状态可见），写盘前崩溃也能被恢复扫描器拾取 |
| **S7** 备份缺失静默 | `RollbackActionPlanner` 在 BackupPath 文件不存在时返回 `None`，回滚"成功"实际未恢复 | 加 `BackupMissing` / `NoBackupRecorded` 两个动作类型，加重载 `PlanRollback(op, backupExists)` 让纯函数可注入 IO；遇到 `BackupMissing` 必冒泡为 `PartiallyRolledBack` |
| **W5** 日志写盘失败静默 | `SaveTransactionLogAsync` catch 吞异常 + 状态已是 Committed → 程序以为成功 | 写盘失败时降级为 `LogPersistenceFailed`，扫描器分类为 `VerifyAndResubmit` |
| **W6** 取消恢复死循环 | 用户取消恢复对话框 → 事务保持 InProgress → 下次启动又扫到 → 循环弹窗 | 加 `Dismissed` 状态 + `DismissedAt` / `DismissedReason`；`CrashRecoveryService.DismissTransactionAsync` / `ResetDismissedAsync` 管理 API |

### 🛡 状态机收紧（S3 / S4）

- **S3** 元数据/物理状态分离：`ProfileService.SetPackageEnabledAsync` 重命名为 `SetPackageEnabledFlagAsync`，文档明确"仅元数据，不部署"。旧名标 `[Obsolete]`，唯一调用点 `MainViewModel.DeployToggleAsync` 已切换。
- **S4** 删包污染：新增 Core 纯函数 `PackageReferenceCounter` + `PackageDeletionPlanner`。`PackageRepository.DeletePackageAsync` 新签名 `(packageKey, allProfiles, force)` 默认拒绝删除被启用包；`ManagementCenterWindow` / `RepositoryManagerWindow` 三处调用点全部切换。

### 📊 当前基线

```
dotnet build UEModManager.sln --configuration Debug    # 0 errors / 0 warnings（5 项目协同）
dotnet test UEModManager.Core.Tests/...                # 598 passed / 0 failed（~29 ms）
```

测试增量：552 → **598**（+46）。新增覆盖：`PackageReferenceCounterTests`、`PackageDeletionPlannerTests`、`DeploymentTransactionTests`，`RollbackActionPlannerTests` / `CrashRecoveryScannerTests` 扩展新状态。

### 🎨 字体优化

- 主题字体栈改为思源黑体优先：`CyberStyles.xaml:76` 把 `InterFont` 资源升级为多字体回退链 `Inter → Source Han Sans CN → Source Han Sans SC → Noto Sans CJK SC → Microsoft YaHei UI`，拉丁字符仍由嵌入 Inter 渲染，中文字符按系统字体回退。
- 修复了之前 App.xaml 外层 `<Style TargetType="TextBlock">` 覆盖 CyberDarkTheme 主题字体设置导致中文渲染落到系统默认 fallback（"处"等字显示异常）的问题。

### 📋 已识别但未在本批次修复（留给修复批 B / C）

- **S1** SQLite 单库多游戏共享，无 GameId 外键 — 需要数据库分库
- **S2** ObjectStore 全局共享，包文件不按游戏隔离 — 需要按游戏分层
- **W7** Profile 切换不触发部署 — 需要 SwitchProfileAsync 主动调度部署计划
- **S8 / W4 / N1-N4** 事务粒度、备份链、依赖图、幽灵文件检测 — v2.0.4 候选

当前数据与部署边界见[架构总览](docs/architecture/overview.md)。

---

## [v2.0-rc 候选] - 2026-04-30（Core 17 轮拆分 + Phase 13 SDK 完整化）

### 🏗 第十八轮（2026-04-30）：SDK 完整化

- **`IDeploymentBackend` 接口下沉 Core**：从 `UEModManager/Services/Backends/` 迁到 `UEModManager.Core/Services/Backends/`，与 `IHostAdapter` 同模式。三个内置后端（CopyBackend / HardLinkBackend / SymlinkBackend）保持原 namespace 无需改 using。
- **新增 `samples/UEModManager.SampleBackend/`**：独立可编译 csproj + `SampleMirrorBackend`（演示"镜像复制 + 来源记号"）+ README。仅引用 Core，无 WPF 耦合。
- **基线文档同步到 2026-04-30**：`docs/README.md`（156 → 552 测试 / 3 → 5 项目）+ `docs/architecture/overview.md` 重写 + `docs/playbooks/writing-deployment-backend.md` 加"参考实现"段落。
- **`.gitignore` 创建**：阻止误提交 bin/obj、构建日志（after_*/baseline*/build_diag/final_*/snapshot）、`.playwright-mcp/`、`recovered_20250320/`、个人简历类敏感文件、`untitled.pen` 等。

### 🏗 Core 第十四 ~ 第十七轮（2026-04-29）：持续 ROI 拆分

| 轮次 | Core 新增 | 主项目变化 | 测试 |
|------|----------|------------|------|
| 第十四 | `MigrationStep` 枚举 + `MigrationStepCatalog` + `MigrationProgressTracker` | DataMigrationService.MigrateAsync 5 处 ReportProgress 改委托，魔法数和文案下沉 | 377 → 414 |
| 第十五 | `CompressedArchive` + `ImportFileKindClassifier` + `ModFileGrouper` + `PreviewImageSelector`（4 个 Import 模块） | PackageImportService 扩展名 if-else 链改 switch，分组算法/预览选择/嵌套压缩判定全部委托 Core | 414 → 484 |
| 第十六 | `ModCategoryClassifier`（5 类中英文关键词分类规则） | ModManagementService.DetermineModType 单行委托；删 ImageExtensions/IsImageFile 重复代码；FindPreviewInDirectory 改用 Selector | 484 → 523 |
| 第十七 | `GameNameNormalizer` + `EngineDetector`（注入 3 Func 路径探测器） | GameConfigService.AutoDetectEngine 35 行 if-else 链压缩到 6 行 + Detect 注入 lambda | 523 → 552 |

### 📊 当前基线

```
dotnet build UEModManager.sln --configuration Debug    # 0 errors / 0 warnings（5 个项目协同）
dotnet test UEModManager.Core.Tests/...                # 552 passed / 0 failed（~23 ms）
```

5 个项目：主项目 + Core + Tests + SampleAdapter + SampleBackend。

### 🎯 下一步候选

1. 主项目继续审视可拆纯函数（边际收益已显著下降，剩下多带 IO/CUE4Parse 依赖）
2. Phase 10 VFS 实验性 R&D（独立 spike，不进入主线发布阻塞项）
3. 仓库初始 commit + 打 v2.0-rc1 标签（用户级决策——`.gitignore` 已就位）
4. Windows 实机手动验收 v2.0 主流程

---

## [v2.0-dev] - 2026-04-28（Phase 11 工程硬化 + Phase 12 整合包 + Phase 4 修复）

### 🏗 架构重构 / Architecture

#### Core 项目"做扎实"
- **依赖瘦身**：`UEModManager.Core` PackageReference 从 7 个减到 1 个（仅 `Newtonsoft.Json`）
- **TFM 收紧**：`net8.0-windows` → **`net8.0`**（编译栏杆挡 WPF 依赖回灌）
- **Domain 模型迁移**：16 个领域模型从主项目下沉到 Core
- **纯函数 Service 下沉**：
  - `ConfigMerger` + 3 Parser（Ini/Json/Cfg）
  - `ConflictResolver` + `ConflictDetector`（含 Phase 4 修复）
  - `CrashRecoveryScanner`
  - `ProfileLockBuilder` + `ProfileLockComparator`
  - `HealthReport` + `HealthReportFormatter`
  - `StructuredLogWriter` + `LogRedactor`
  - `DiagnosticManifestBuilder`
  - `ResolvedViewLayerBuilder`（最终视图 Layer 1）
- **端口接口**：`IPackageQuery` / `IProfileQuery` / `IObjectStoreQuery`（只读契约）
- **测试体系**：xUnit 项目 `UEModManager.Core.Tests`，**166 个单测，~14 ms 跑完**

### ✨ Phase 11 工程硬化 / Engineering Hardening

#### 半结构化日志
- 新增 `StructuredLogWriter` 包装 Console，零业务代码改动给 153+ 处日志加：
  - ISO-8601 时间戳
  - LEVEL（INFO/WARN/ERROR/FATAL/DEBUG/TRACE）
  - Category（从原 `[Tag]` 前缀提取）

#### 诊断包导出
- 管理中心底部新增 **"导出诊断包"** 按钮
- 一键打包：`metadata.txt` + `health-report.txt` + `logs/` + `data/` + `transactions/`
- `LogRedactor` 自动脱敏：JWT、Bearer Token、API key、邮箱本地部分

#### 崩溃恢复
- 启动时自动扫描未完成事务（`Status = InProgress / Pending / Failed`）
- 弹窗显示候选项 + 推荐动作（回滚 / 标记失败 / 忽略）
- 用户确认后自动批量处理

#### 健康检查
- 启动时跑 7 项检查：游戏路径 / MOD 路径 / 备份路径 / 包仓库 / 当前 Profile / SQLite DB / 备份目录可写性
- 结果写入 `console.log` 并并入诊断包

### ✨ Phase 12 整合包 / Profile Lock & Bundle

ProfileManagerWindow 操作栏新增 4 个按钮：

#### 导出 / 导入 `.profile.lock.json`
- 轻量元数据快照：方案设置 + 包列表 + 优先级 + 冲突 override
- 接收方需自行确保已导入对应 MOD
- 不含包文件，体积小（KB 级）

#### 导出 / 导入 `.profile.bundle.zip`
- **整合包**：lock JSON + 所有引用包的物理文件
- 接收方导入即可立即使用，无需单独导 MOD
- 内部结构 `profile.lock.json` + `packages/{key}/manifest.json + files/`

### 🐛 Phase 4 设计漏洞修复 / Phase 4 Design Fix

**问题：** `ConflictAnalyzer` 在当前部署模型下永不触发 ——
`ComputeTargetPath` 公式 `modPath/{PackageKey}/{file}` 让两个不同包永远不会落同一路径。
设计说明见[部署路径与加载顺序冲突](docs/architecture/overview.md#load-order-conflicts)。

**修复（方案 B）：**
- 新增 `ConflictDetector.ComputeLoadConflictKey`：归一化路径忽略 PackageKey 子目录
- 字典 key 改用 LoadConflictKey；多个包声明同名 RelativeTargetPath → 同 key → 冲突候选
- `ConflictRecord.Type` 由 `Path` 改为 **`LoadOrder`**（语义更准）
- `ResolvedViewBuilder` 同步采用相同语义
- 部署路径不变（`DeploymentPlanner.ComputeTargetPath` 仍含 PackageKey）—— 不影响备份/回滚

### 📚 Phase 13 起步 / Developer Docs

新增文档：
- [`docs/README.md`](docs/README.md) — 文档索引
- [`docs/architecture/overview.md`](docs/architecture/overview.md) — 架构总览（30 秒理解）
- 旧 Host Adapter 指南已随对应扩展点移除；当前扩展方式见[架构总览](docs/architecture/overview.md)。
- [`docs/playbooks/writing-core-service.md`](docs/playbooks/writing-core-service.md) — 写 Core 纯函数 Service

### 🧹 清理 / Cleanup

- 删除 `UEModManager.Core/Class1.cs`（VS 默认空模板）
- 删除 `UEModManager.Core/DummyClasses.cs`（无引用的旧 Mod 类）
- 删除 `Package.ToModInfo()` / `HostDefinition.FromGameProfile()`（死代码）
- `Package.FromModInfo()` → 移到主项目 `PackageMappers.cs`

### ✅ 编译/测试状态

```
dotnet build UEModManager.sln                  # 0 errors / 0 warnings
dotnet test UEModManager.Core.Tests/...        # 166 passed / 0 failed
```

---

## [v1.7.38] - 2025-10-07

### 🔧 重要修复 / Critical Fixes

#### Brevo SMTP认证失败问题
- **问题**: 邮件验证码发送失败，用户无法注册或使用邮箱登录
- **原因**: Brevo使用系统分配的专用SMTP登录账户，配置文件中的"apikey"只是占位符
- **解决**: 智能检测"apikey"占位符并自动替换为正确的SMTP账户 (984a39001@smtp-brevo.com)
- **影响**: 修复后邮件发送功能恢复正常，支持API和SMTP双通道fallback

#### 分类配置文件路径错误
- **问题**: 分类重命名、删除、拖拽排序功能失效
- **原因**: 配置文件路径错误导致无法正确保存分类数据
- **解决**: 修正配置文件路径逻辑
- **影响**: 分类管理功能完全恢复

### ✨ 新功能 / New Features

- **点击头像打开账户设置**: 统一用户体验，头像点击与账户设置按钮功能一致
- **移除重复菜单项**: 删除"更换头像"菜单项，避免功能重复

### ⚡ 性能优化 / Performance Improvements

- **API超时优化**: Brevo API超时从30秒减少到10秒，快速fallback到SMTP
- **SMTP参数验证**: 构造函数增加邮箱格式验证，提前发现配置错误
- **详细日志输出**: 增强SMTP认证调试日志，便于问题排查

### 🙏 鸣谢 / Thanks

- 新增捐赠感谢：**枪王**

### 📝 技术细节 / Technical Details

**修改文件**:
- `App.xaml.cs`: 智能SMTP_LOGIN修正逻辑
- `BrevoEmailService.cs`: 增强构造函数日志和参数验证
- `BrevoApiEmailService.cs`: 减少超时时间
- `MainWindow.xaml.cs`: 头像点击事件统一
- `installer_clean.iss`: 版本号更新到1.7.38

**新增文件**:
- `故障排查_Brevo_SMTP认证问题.md`: 详细的问题排查文档
- `UEModManager/Security/SecretFileProtector.cs`: 配置文件加密保护

---

## [v1.7.37] - 2025-10-04

### 🔧 修复 / Fixes

- 修复分类配置文件路径问题
- 修复MOD重命名、删除、排序功能
- 优化邮件发送服务稳定性

### ✨ 新功能 / New Features

- 为使用说明文档添加完整的中英文双语支持
- 增强网站SEO自动化
- 完善项目文档结构

### 🙏 鸣谢 / Thanks

- 捐赠感谢：胖虎、YUki、Tarnished、春告鳥、蘭、虎子、神秘不保底男、文铭、阪、林墨、Daisuke、虎子哥
- 特别感谢：爱酱MOD管理器交流群全体群友

---

## [v1.7.36] - 2025-10-02

### ✨ 新功能 / New Features

- 集成Cloudflare Workers API网关
- 实现云端认证服务
- 添加离线模式支持
- 完善用户认证流程

### 🔧 优化 / Improvements

- 重构项目结构，清理冗余文件
- 优化数据库连接管理
- 增强错误处理机制

---

## [v1.7.35] - 2025-09-30

### 🎮 游戏支持 / Game Support

- 支持剑星/Stellar Blade MOD管理
- 支持黑神话悟空 MOD管理
- 支持明末无双 MOD管理

### ✨ 核心功能 / Core Features

- MOD自动备份与恢复
- MOD分类管理系统
- 批量操作支持
- 云端同步功能

---

## 版本说明 / Version Notes

### 版本号格式
- **主版本号**: 重大功能变更或架构升级
- **次版本号**: 新功能添加或重要修复
- **修订号**: Bug修复和小幅优化

### 更新频率
- **稳定版**: 每月1-2次重大更新
- **修复版**: 根据问题严重程度随时发布
- **测试版**: 内部测试，不公开发布

---

## 贡献者 / Contributors

感谢所有为本项目做出贡献的开发者和用户！

### 核心开发
- **主要维护者**: 爱酱工作室

### 技术支持
- AI助手 (Claude Code)

### 社区贡献
- 所有提交Bug报告的用户
- 所有提供功能建议的用户
- 所有捐赠支持的用户

---

## 支持与反馈 / Support

- **项目主页**: https://github.com/velist/UE-Game-ModManager
- **官方网站**: https://www.modmanger.com
- **问题反馈**: GitHub Issues
- **技术支持**: mr.xzuo@foxmail.com

---

**最后更新**: 2026-04-30
**当前版本**: v2.0-rc 候选（Phase 0-13 + Core 17 轮拆分 + 第十八轮 SDK 完整化）
