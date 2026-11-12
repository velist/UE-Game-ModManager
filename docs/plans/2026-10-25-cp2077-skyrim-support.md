# 赛博朋克 2077 / 上古卷轴5 特别版 支持计划

- 分支：`feat/game-support-2077-skyrim`（从 main = v2.1.2 拉出）
- 交互演示：[2026-10-25-game-support-mock.html](2026-10-25-game-support-mock.html)（双击打开，示例数据）
- 原则：面向普通玩家，**发现问题要给一键解决**；新算法先落 Core 纯函数并配单测
  （见 [writing-core-service](../playbooks/writing-core-service.md)）；复制部署、MOD 库独立这条底线不动。

---

## 0. 查证过的事实（2026-10-25）

| 事实 | 来源 |
|---|---|
| 2077 只加载 `archive/pc/mod` 下的 .archive，按文件名 ASCII 序；同一资源冲突时**先加载的生效** | redmodding wiki · Load Order |
| `archive/pc/mod/modlist.txt` 存在时按其中顺序加载，未列出的排在后面按 ASCII 序 | 同上 + Vortex 2077 扩展 PR #8 |
| 官方 REDmod 在 `mods/<名字>/`，需 `redMod deploy`，一律在 archive/pc/mod 之后加载 | 同上 |
| 社区说法：archive/pc/mod 下多套一层目录的 MOD 不生效；**未找到官方对子目录的明确说明** | Steam 社区 / wiki 推荐直接放在该目录 |
| 老滚 SE 当前 Steam 版 1.7.104，对应 SKSE 2.3.1；2026-08 两次更新都让 SKSE 失效过 | skse.silverlock.org · Nexus SKSE64 |

未查证、实现时要在真机上确认的点在各节用 **【待真机确认】** 标出。

---

## 1. 地基：两款游戏都要的改动（阶段 0）

现有部署模型有两处和这两款游戏对不上，必须先改，否则后面全白做。

### 1.1 MOD 包多了一层包名目录 ⚠️ 最关键

`DeploymentTargetPathBuilder` 把 MOD 包部署到 `{ModPath}/{PackageKey}/{文件}`。
UE 的 `~mods` 会递归所以没事；但 2077 的 `archive/pc/mod/<包名>/x.archive`（大概率）不加载，
老滚的 `Data/<包名>/x.esp` **一定**不加载。

**改法**：`EngineProfile` 加 `FlatModLayout`（bool，默认 false，只对新引擎开）。
开启时 MOD 包与"保留安装布局"的插件包同一规则：不加包名目录。

- 平铺后，两个包写同一路径就是真实的路径冲突——`ResolvedViewBuilder` 的 GroupBy 去重 +
  冲突面板已经能处理，但 `ConflictDetector.ComputeLoadConflictKey` 要与新路径同源，必须同步改。
- 回归：UE 等现有引擎的部署路径**一个字节都不能变**（快照测试锁住）。

### 1.2 "游戏路径"是 exe 所在目录，不是游戏根目录

`GamePathDialog` 把 `GamePath` 设为主 exe 的目录。2077 的 exe 在 `bin/x64/`，
而 MOD 压缩包都是相对**游戏根**打包的（`archive/`、`r6/`、`red4ext/`…）。

**改法**：`EngineProfile` 加 `GameRootFromExecutable`（相对路径，2077 = `../..`，老滚 = `.`），
部署非 MOD 包时以"游戏根"为基准。不改已存的 `Config.GamePath` 含义，避免迁移老用户配置。

### 1.3 压缩包根目录识别按引擎配置

`ArchiveTargetPathResolver.GameAnchors` 目前写死 UE 的 `Binaries/Win64`、`Content/Paks`。
改为由 `EngineProfile.InstallAnchors` 提供：

| 引擎 | 锚点（命中即视为游戏根下的一级目录） |
|---|---|
| 2077 | `archive/`、`bin/`、`r6/`、`red4ext/`、`engine/`、`mods/` |
| 老滚 | `Data/`；没有 Data 层时识别 `meshes/ textures/ scripts/ interface/ sound/ SKSE/` 与根下 `.esp/.esm/.esl/.bsa` → 自动补上 `Data/` |

导入单个散文件时的默认落点：`.archive`/`.xl` → `archive/pc/mod/`，`.reds` → `r6/scripts/`，
`.yaml` → `r6/tweaks/`；`.esp/.esm/.esl/.bsa` → `Data/`。

### 1.4 包类型（MOD / 插件 / 配置）

扩展 `PackageKindDetector` 与 `EngineProfile.BinaryModExtensions`，界面继续走 `PackageKindText`：

| | MOD | 插件 | 配置 |
|---|---|---|---|
| 2077 | `.archive` | CET 的 `.lua`、`.reds`、`red4ext` 的 `.dll` | `r6/tweaks/*.yaml`、`.xl` |
| 老滚 | `.esp/.esm/.esl/.bsa`、松散资源 | `SKSE/Plugins/*.dll` | `.ini` |

注意 `.xl` / `.yaml` 只在对应引擎下算配置，别影响其他引擎的判定。

### 1.5 生成物路径规则

`EngineProfile` 加 `GeneratedPathRules`（glob）。命中的文件：不报"文件被外部修改"、
不随 MOD 禁用删除、登记进 `OverwriteStore`。

| 引擎 | 规则 |
|---|---|
| 2077 | `r6/cache/**`、`bin/x64/plugins/cyber_engine_tweaks/mods/*/db.sqlite3`、`…/mods/*/settings.json`、`red4ext/logs/**`、`archive/pc/mod/modlist.txt`（本工具生成） |
| 老滚 | Nemesis/Pandora 输出（`meshes/actors/character/behaviors/**` 中工具生成的部分 **【待真机确认】**）、BodySlide 输出、`SKSE/Plugins/*.log` |

**阶段 0 验收**：Core 单测覆盖 1.1–1.5 的纯函数；现有约 1450 + 730 个测试全绿；UE 部署路径快照不变。

---

## 2. 赛博朋克 2077（阶段 1）

### 2.1 注册游戏
- `EngineType.REDengine` + `EngineProfile`（FlatModLayout=true、GameRootFromExecutable=`../..`、
  DefaultModPathPatterns=`archive/pc/mod`、ConflictStrategy=FilePath）
- 按[架构总览 §6](../architecture/overview.md) 改四处；`GamePathDialog` 路径关键词加
  `Cyberpunk 2077`，exe `Cyberpunk2077.exe`；封面、`GameDisplayNames`、官网游戏列表

### 2.2 前置框架
- `SharedComponentRules` 登记 CET、RED4ext、redscript、ArchiveXL、TweakXL、Codeware——多个 MOD 各带一份时只装一份。
- Core 新增 `Cp2077DependencyDetector`（纯函数）：按包内特征推断依赖
  （`.xl` → ArchiveXL，`r6/tweaks` → TweakXL，`.reds` → redscript，CET mods 目录 → CET，`red4ext/plugins` → RED4ext）。
- 界面：缺前置时体检条标红，写清"哪几个 MOD 因此用不了"，给 N 网链接；导入已下载的框架后自动消警。

### 2.3 加载顺序（冲突面板延伸）
- 第一版冲突检测按文件路径（同名 .archive）。
- 玩家在冲突面板选"用哪个"后，Core `ModListTxtBuilder` 计算顺序：
  **默认 ASCII 序已满足玩家选择时不写文件**，否则生成 `modlist.txt`，按方案保存与切换。
- 不改 MOD 文件名（会让 MOD 库与游戏目录对不上）。

### 2.4 游戏更新提示
记录 exe 文件版本；变化后把依赖原生插件的框架（RED4ext、CET）标橙"可能需要更新"。

### 2.5 暂不做
- REDmod：只识别 `mods/*/info.json` 并提示"这是官方 REDmod 格式，暂不支持"。
- 读 .archive 内部资源哈希做资产级冲突（放到阶段 4）。

**阶段 1 验收**：真机 2077 上导入 AMM、ArchiveXL 类服装 MOD、TweakXL 配置各一个，
启用 → 游戏内生效；禁用 → 游戏目录还原且 CET/AMM 数据保留；两个贴图 MOD 互换胜者后游戏内表现跟着变。

---

## 3. 上古卷轴5 特别版 · 防闪退（阶段 2）

### 3.1 注册游戏
- `EngineType.CreationEngine` + `EngineProfile`（FlatModLayout=true、GameRootFromExecutable=`.`、
  DefaultModPathPatterns=`Data`）
- 关键词 `Skyrim Special Edition`，exe `SkyrimSE.exe`；**只做 SE/AE（Steam）**，GOG 版与 VR 版第一版不支持。

### 3.2 读插件文件头（Core 纯函数 `PluginHeaderReader`）
- 解析 TES4 记录：记录标志（ESM 0x1、ESL 0x200）+ 全部 `MAST` 子记录（前置列表）。
- 输入是字节流，单测用手工构造的字节，不依赖真实游戏文件。

### 3.3 加载顺序（Core 纯函数 `LoadOrderResolver`）
- 检查：缺前置（前置没启用或不存在）、顺序反了（前置排在后面）。
- 一键整理：稳定拓扑排序——ESM（含带 ESM 标志的 .esp）在前、前置在依赖者之前，其余保持玩家原有相对顺序。
- 名额统计：完整插件 254 个、轻量插件 4096 个，超了直接拦。
- 游戏本体 5 个 ESM 和创意俱乐部内容是隐式加载的，不写进 plugins.txt **【待真机确认 Skyrim.ccc 的处理】**。

### 3.4 plugins.txt 跟方案走
- 读写 `%LOCALAPPDATA%\Skyrim Special Edition\plugins.txt`（启用行前缀 `*`），切换方案时一起换。
- 写入走 `AtomicFileWriter`；写前备份玩家原文件，第一次接管时导入它的现有顺序。

### 3.5 SKSE
- 识别 `skse64_loader.exe`；版本匹配用 SKSE 自带的 `skse64_<游戏版本>.dll` 文件名与 `SkyrimSE.exe` 文件版本比对。
- 匹配 → 启动按钮走 loader；不匹配 → 启动前拦下，说明原因，给"去下载新版 SKSE"和"先不用 SKSE 玩"两个出路。
- 扩展 `LaunchPipelineBuilder`：新增"插件顺序检查"步骤，有缺前置时阻止启动。

### 3.6 界面
插件顺序页（序号、类型、前置、状态、一键修好）、SKSE 卡片——按演示稿做。

**阶段 2 验收**：真机老滚上制造"缺前置"与"顺序反"两种情况，管理器都能在启动前拦住并一键修好；
方案切换后 plugins.txt 正确切换；Steam 更新导致版本不匹配时有明确提示。

---

## 4. 上古卷轴5 特别版 · 完整体验（阶段 3）

- **FOMOD 安装向导**：Core 解析 `fomod/ModuleConfig.xml`（步骤、选项组、条件安装），WPF 向导按演示稿做；
  选择结果存进包元数据，MOD 更新时自动沿用。先支持最常见的 SelectExactlyOne / SelectAny，
  脚本型（C# 脚本）安装器不支持并明确提示。
- **生成物**：Nemesis/Pandora、BodySlide 输出纳入生成物区；装卸相关 MOD 后提示"需要重新生成"。
- **BSA**：识别 BSA 随同名插件加载的关系，冲突面板里说明"松散文件优先于 BSA"。

---

## 5. 以后再说（阶段 4，需单独立项）

| 事项 | 说明 |
|---|---|
| 老滚"省空间模式" | 整合包上百 GB，复制部署多占一倍。老滚游戏本身几乎不就地改 MOD 文件，风险比 8 月下线硬链接时的评估小。**需要你拍板** |
| LOOT 级智能排序 | 先确认 LOOT 规则库许可证能否随商用免费软件分发 |
| 2077 资产级冲突 | 读 .archive（RDAR）资源哈希表，接入 `ConflictStrategy.ContainerAssets` |
| REDmod 支持 | 需要调用 `redMod deploy` 与 `-modded` 启动参数 |

---

## 6. 风险

1. **平铺部署改动面最大**（§1.1）：碰到部署、冲突、回滚、崩溃恢复。只对新引擎开启，并用快照测试锁住现有引擎。
2. **没有真机就没法验收**：两款游戏的真实安装与几个典型 MOD 是阶段 1、2 的硬前提。
3. **plugins.txt 被别的工具改**：玩家同时用 MO2/Vortex 时会互相覆盖。检测到外部修改时提示，不静默覆盖。
4. **游戏更新节奏**：老滚 2026-08 一个月内更新两次，SKSE 版本对照不能写死，只认 dll 文件名。

## 7. 顺序与估算

| 阶段 | 内容 | 粗估 |
|---|---|---|
| 0 | 地基（平铺部署、游戏根、根目录识别、类型、生成物） | 3–4 天 |
| 1 | 2077 | 3 天 + 真机验收 |
| 2 | 老滚防闪退 | 4–5 天 + 真机验收 |
| 3 | FOMOD、生成物、BSA | 4–5 天 |

每个阶段单独提交、单独可回退；阶段 0 合入前不做游戏侧 UI。
