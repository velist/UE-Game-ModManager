# GTA5 第二期：开源调研与实现方案

> 2026-11-09。先调研、后动手。第一期（脚本类 MOD、mods 文件夹、线上清理）没有参考任何开源项目，本期改正。
> 所有结论都来自对源码的实际阅读（`git clone --depth 1` 后逐文件看），许可证以仓库里的 LICENSE / 文件头原文为准。

## 0. 先确认我们自己的许可证

- 仓库根目录 **没有** LICENSE 文件；`Setup/LICENSE.txt`（安装包随附）是 **专有的免费软件许可协议**（爱酱工作室，免费非商业使用，禁止二次销售），不是开源许可证。
- 已有第三方声明：思源黑体按 SIL OFL 1.1 随附。没有 THIRD-PARTY 声明文件。
- 兼容性结论：
  - **MIT / Zlib / Unlicense（公有领域）**：可以移植代码进我们的闭源程序，条件是保留版权声明和许可文本 → 本期新增 `THIRD-PARTY-NOTICES.md` 登记，并在移植的源文件头保留原文。
  - **GPL-3.0**：要求衍生作品整体以 GPL 发布源码，和我们的专有许可不兼容 → **只看设计思路，不复制一行代码**。
  - **没有许可证 / "仅供教育用途"**：没有授予任何复制、修改、分发权利 → **只看设计思路，不复制代码**。

## 1. 逐项目结论

| 项目 | 许可证（核实方式） | 最后更新 | 增强版 Gen9 | 我们借鉴什么 | 借鉴方式 |
|---|---|---|---|---|---|
| **dexyfex/CodeWalker** | **没有许可证**。仓库根无 LICENSE；`Readme_Src.txt` 原文：*"This source code is released for educational purposes only."*；`Notice.txt` 只有 `Copyright(c) 2017-2019 dexyfex`，并说明其中部分文件来自 Neodymium（MIT）、Cameron Berry（MIT）、Hamish Milne FbxWriter（GPL）。之前"没核实"的结论现在明确：**不可复制**。 | 2025-04-11（`485d56b`） | 部分支持（`GTA5Keys.LoadFromPath(gen9)`、Gen9Converter） | ① RPF7 读写流程：TOC 解密 → 条目树 → 按 512 字节块定位数据；**OpenIV 改过的档案 TOC 是 OPEN（不加密），但没动过的条目仍保留 NG 加密标志**（`RpfFile.ExtractFileBinary` 里"不是 AES 就按 NG 解"的注释）——这决定了我们"重建档案时原样搬运未改条目"的做法可行。② 密钥：`GenerateV2` 从玩家本机 `gta5.exe` 里按 SHA1 指纹搜 AES 密钥。③ 它自带的 `CodeWalker.ModManager` 只是骨架（每个 MOD 本地缓存 + 加载顺序，安装/重建大多是 TODO），印证了"按加载顺序从原版重新生成 mods"的思路。 | 只参考设计 |
| （同上）CodeWalker 的 `GTACrypto.cs` | 文件头是 **Neodymium 2015 的 MIT 声明**，注释 `//shamelessly stolen`——即来自下面的 RageLib。 | — | — | 同一份算法我们直接从 MIT 原出处 RageLib 移植，不经 CodeWalker。 | 从 RageLib 移植 |
| **crxhvrd/CodeWalkerProjects**（OIV Package Installer，CodeWalker 的 fork） | **没有许可证**，沿用上游 `Readme_Src.txt`（仅供教育用途）。 | 2026-07-29 | 是（Legacy 用 OpenIV.asi，Enhanced 用 OpenRPF.asi） | 安装器的完整设计：① 任何被操作的档案**先复制到 `mods\`**，原版不动；② 写回时**转成 OPEN 加密**让 mods 加载器读；③ 每次安装记录备份会话，文本 / XML 卸载做"智能回退"（只删自己加的行/节点）；④ **XPath 先精确匹配，匹配不到再大小写不敏感重试**（GTA 数据名是 joaat 哈希、大小写不敏感）；⑤ 拒绝装一半：二进制重建后回读校验，不一致就拒绝写。⑥ 加密密钥：它和上游一样依赖随程序分发的 `magic.dat`（用 AES 密钥加密的 NG 密钥/表）——**这一点我们不学**，见 §2。 | 只参考设计 |
| **Neodymium146/gta-toolkit**（RageLib） | **MIT**。仓库无 LICENSE 文件，但每个源文件头都是完整的 MIT 声明 `Copyright(c) 2015 Neodymium`（`RageArchive7.cs`、`GTA5Encryption.cs`、`GTA5Constants.cs`、`GTA5Hash.cs`、`HashSearch.cs`、`AesEncryption.cs` 均已逐个确认）。README 写明 *"THIS PROJECT IS DISCONTINUED"*。 | 2017-06-17（停更） | 否（2015 年的传承版） | ① **RPF7 格式的二进制布局**（`RageArchive7.ReadHeader/WriteHeader`：16 字节头、16 字节条目、目录 `0x7FFFFF00`、二进制条目 24 位大小/偏移、资源条目偏移最高位标记、资源大小 ≥0xFFFFFF 时真实大小藏在数据头第 2/5/7/14 字节）；② 写 TOC 时每个目录的子项按名字序排、目录子项连续；③ **写回时把 NG 档案改写为 OPEN（`0x4E45504F`）**，与 OpenIV 兼容；④ NG 解密轮函数（`GTA5Crypto.DecryptRoundA/B`）、NG 密钥选取 `(hash(name) + length + 61) % 101`、文件名哈希 `GTA5Hash.CalculateHash`；⑤ **密钥只存 SHA1 指纹**（`GTA5HashConstants` 文件头原话：*"This file contains only SHA1 hashes of all interesting values. There is NO key."*），运行时在玩家的 exe 里按指纹搜出 AES 密钥、101 把 NG 密钥、272 张解密表、哈希查找表。 | **移植代码**（保留 MIT 声明，登记 THIRD-PARTY） |
| **OpenIV-Team/OpenIV-PackageFormat** | 仓库**没有许可证**；它是格式**规范文档**，我们按规范实现解析器，不复制任何代码（仓库里本来也没有代码）。 | 2019-10-29 | 规范本身与版本无关 | OIV 2.2：zip + `assembly.xml`（`package version/target="Five"`、`metadata`、`content`）+ `content/` 载荷；命令 `add` / `delete` / `archive(path, createIfNotExist, type)` 嵌套 / `defragmentation` / `text(add, insert Before/After, replace, delete; Equal/StartWith/Mask)` / `xml(add append=First/Last/Before/After, replace, remove; XPath)` / `pso`。 | 按规范自行实现 |
| **Nexus-Mods/game-gta5**（Vortex 官方扩展） | **GPL-3.0**（`package.json` `"license": "GPL-3.0"`） | 2022-12-09 | 否 | `oiv.ts`：把所有启用 MOD 的 OIV 操作**合并成一份脚本**（`ensureArchive('update/update.rpf')` 后往同一个 `dlclist.xml` 节点追加 Item），再整体交给 OpenIV 执行；禁用 = 重新合并。这正是我们"按当前启用的 MOD 重新生成"的模型。卸载靠"移除 ScriptHookV 让 OpenIV.asi 失效"的做法我们第一期已用更可校验的方式实现。 | 只参考设计 |
| **KernelPryanic/vortex-gta5**（社区扩展） | **GPL-3.0**（LICENSE 原文） | 2026-06-24 | 有 Enhanced 相关分支 | 按压缩包原目录结构安装、按扩展名路由 asi/dll 到游戏根——与我们第一期规则一致，无新增借鉴。 | 只参考设计 |
| **SSStuart/DLCList-Helper** | **MIT**（LICENSE.txt 原文，`Copyright (c) 2024 SSStuart`） | 2025-10-26 | 未声明 | 扫描 `mods\update\x64\dlcpacks` 与原版 dlcpacks 生成 `<Item>dlcpacks:/名字/</Item>`；它最后生成一个 .oiv 交给 OpenIV。我们借鉴的是 **Item 的规范写法 `dlcpacks:/name/`**（与原版 dlclist 一致），代码很短、没有必要移植。 | 参考写法（未复制代码） |
| **celediel/DLCListEditor** | **GPL-3.0**（LICENSE 原文） | 2020-03-16 | 否 | 区分"原版 / mods / 两边都有"的 dlcpack 展示、读入已有 XML 时**追加而不是覆盖**。 | 只参考设计 |
| **alain0308t/gta5-enhanced-rpf7-ng**（Rust） | **Unlicense（公有领域）**（LICENSE 原文） | 2026-08-22 | **是**（专为增强版写的 NG 加密方向） | 关键事实：① NG 密钥按**档案基名**选，改名就解不开；② NG 只处理整 16 字节块，尾部原样；③ 增强版**没有 mods 加载器时**改过的 update.rpf 必须重新 NG 加密，否则崩溃；它同样**不附带任何密钥**。我们写 OPEN 档案、依赖 OpenIV.asi / OpenRPF.asi，所以不需要实现加密方向；这些事实写进风险。 | 只参考事实（无需代码） |
| 其他搜到的 | `VIRUXE/rpf-rs`（Rust，读写 RPF0–8）、`RatPrez/ragekit`（C++20）、`ranstar74/RageIO`（基于 CodeWalker 核心）、`spammail10q1-cloud/RpfBude`（需要 `magic.dat`）、`OpenIV-Asset-Handler/*`、`OpenIV-GTA-5-Enhanced`（关键词堆砌 + 引导下载 zip，**疑似恶意 SEO 仓库，未克隆**）。Mod Organizer 2 没有找到 GTA5 / RPF 插件。 | — | — | 语言不合（Rust/C++）或依赖 CodeWalker/magic.dat，不采用。 | 不采用 |

已在 `THIRD-PARTY-NOTICES.md` 登记：RageLib（MIT，Neodymium）。

## 2. 加密密钥：绝不打包

**硬性规则：任何密钥、密钥表、或用密钥加密过的密钥材料（例如 CodeWalker 的 `magic.dat`），都不得出现在本仓库、安装包或程序资源里。**

- 程序里只允许出现密钥的 **SHA1 指纹**（RageLib 的做法，原文 *"There is NO key"*）。指纹不可逆，只用来在玩家的 exe 里认出密钥所在位置。
- 运行时：从玩家本机游戏目录读 `GTA5.exe` / `GTA5_Enhanced.exe`，按 8 字节对齐滑窗计算 SHA1，与指纹比对，找出 AES 密钥（32 字节）、101 把 NG 密钥（每把 272 字节）、17×16 张 NG 解密表（每张 1 KB）、哈希查找表（256 字节）。
- 提取结果**只放在内存**，不写盘、不上报、不进日志；进程结束即消失。
- CodeWalker / CodeWalkerProjects 现在只从 exe 里搜 AES 密钥，其余 NG 材料来自随程序分发的 `magic.dat`——**我们不这么做**。代价：如果当前版本 exe 里搜不到 NG 材料（例如增强版换了密钥、或 exe 加壳后不再明文存放），管理器就**读不了原版加密的 update.rpf**。这时给出清楚的中文说明，并提供不需要密钥的退路（见 §4.4）。
- 写入永远用 OPEN（不加密 TOC、新写条目不加密），**写入不需要任何密钥**。

## 3. RPF7 读写（Core，`UEModManager.Core/Services/Gta5/Rpf/`）

格式（来自 RageLib MIT 源码）：

```
头 16 字节：magic 0x52504637 | 条目数 | 名字表长度 | 加密类型(0/OPEN=0x4E45504F/AES=0x0FFFFFF9/NG=0x0FEFFFFF)
条目区 16×N（可能加密）  名字区（可能加密，按 16 字节补齐）
数据：按 512 字节块，条目里存块号
目录：nameOff u32 | 0x7FFFFF00 | 子项起始下标 u32 | 子项数 u32（子项连续，按名字排序）
二进制文件：nameOff u16 | 压缩后大小 u24（0=未压缩）| 块号 u24 | 原始大小 u32 | 是否加密 u32
资源文件：nameOff u16 | 大小 u24（0xFFFFFF=见数据头）| 块号 u24|0x800000 | systemFlags u32 | graphicsFlags u32
```

- 解密：NG 档案的 TOC 用 `(档案文件名, 档案总长度)` 选密钥；加密的二进制条目用 `(条目名, 原始大小)` 选密钥；压缩是 raw deflate。
- 读：解析为内存树。每个文件保留**原始存储字节**和标志位，没改过的条目写回时**原样搬运**（包括它的 NG 加密），所以重建一个档案不需要能加密。
- 写：OPEN 头；新写/改过的二进制条目 deflate 压缩、不加密；嵌套 `.rpf` 以未压缩、不加密的二进制条目存放；目录子项按序号排序并连续。
- 嵌套档案：`OpenNested(path)` 把条目字节当作独立 RPF7 解析（NG 密钥按嵌套档案自己的名字和长度），改完序列化回父档案。
- 往返测试用自己构造的档案（含二进制/压缩/资源/嵌套/≥16MB 边界之外的常规大小），不依赖真实游戏文件；另有 `GTA5_REAL_RPF_TEST=<游戏目录>` 时才运行的真机只读测试。

## 4. 部署模型对接："原版副本 + 当前启用的 MOD 重新生成"

### 4.1 为什么不能按文件记账

`mods\update\update.rpf` 是一个几百 MB 的单文件，多个 MOD 都要往里加东西（每个追加载具都要改 `common\data\dlclist.xml`）。现有部署模型以"文件"为单位：同一目标文件只能有一个胜者。如果按文件记账，第二个 MOD 一启用就把第一个的 dlclist 条目整份覆盖掉；禁用时也只能整份还原。

### 4.2 方案

借鉴 Vortex `game-gta5` 的"合并成一份脚本"和 CodeWalkerProjects 的"先复制到 mods 再改"，并复用我们已有的 **配置合并（ConfigMerge）生成物** 管线：

1. **导入时**：档案内的修改不落成文件，而是记成一个 **档案补丁包**（`.gta5patch`，zip：`recipe.json` + `payload/*`），作为包的一个 Artifact，目标路径是 `mods\<档案路径>`（如 `mods\update\update.rpf`）。补丁是声明式的操作列表：`add` / `delete` / `text` / `xml` / 嵌套 `archive` / `dlcpack`（往 dlclist 追加一项）。
2. **构建部署视图时**（`ResolvedViewBuilder`）：同一目标档案的所有补丁按加载顺序（低优先 → 高优先，胜者最后）依次应用到 **基底档案** 上，生成一份新的 OPEN 档案，内容寻址地存进生成物目录，作为该目标的唯一部署条目（和 ConfigMerge 生成的配置文件同一机制）。
3. **基底档案**按顺序取：① 同一目标有普通文件候选（某个 MOD 自带整份 `mods\update\update.rpf`）→ 取优先级最高的那份；② 目标位置已经有一份**不是管理器生成的** `mods\...` 副本（玩家用 OpenIV 做的）→ 第一次生成时把它快照进生成物目录，以后都以快照为基底；③ 否则用原版 `update\update.rpf`（只读打开，**一个字节都不改**）。
4. **禁用 / 调整顺序 / 卸载**：只是改变参与生成的补丁集合 → 重新生成 → 部署层按内容哈希发现目标变了就替换。全部禁用时目标不再出现在视图里 → 部署层按托管清单删除生成的文件，并还原第 ② 种情况下被覆盖的玩家原文件（部署层本来就会备份/还原被覆盖的文件）。
5. **记账**：部署清单里只有"整份生成档案"这一个托管文件；档案内部条目不单独记账——它们由"补丁集合"唯一决定，随时可以从基底重算，因此回滚 = 重算，不存在"装了一半"的中间态。生成失败（XPath 找不到、密钥缺失）时整个部署计划失败，磁盘不动。
6. dlcpacks 本体（`mods\update\x64\dlcpacks\<名字>\dlc.rpf`）是普通文件，按第一期的文件模型部署/删除。

### 4.3 合成顺序

补丁按加载顺序应用：优先级低的先应用，**列表最上面（优先级最高）的 MOD 最后应用**，它对同一文件的修改覆盖前面的，它在 dlclist 里追加的条目排在最后（也就最后加载）。

### 4.4 dlclist 合并

- 条目统一写成原版的 `dlcpacks:/<名字>/`；比较时忽略大小写、`\` 与 `/`。
- 多个 MOD 各自追加自己的项，已存在就不重复加；禁用某个 MOD 后它的项因为不再参与重新生成而自然消失，其他 MOD 的项和原版项不受影响——**不会整份覆盖**。

### 4.5 没有密钥时的退路

- 基底是已经 OPEN 的副本（玩家用 OpenIV 改过的 `mods\update\update.rpf`，或某个 MOD 自带的整份副本）→ 不需要任何密钥。
- 只有原版 NG 加密档案、又从 exe 里搜不到 NG 材料 → 部署失败并说明：需要先用 OpenIV（或 OIV Package Installer）在 mods 里生成一次 update.rpf 副本，或等待后续支持。

## 5. OIV 安装

- 解析 `assembly.xml`：`version` 必须是 2.x、`target="Five"`；`content/` 里的 source 必须全部存在。
- 支持：`add`、`archive type="RPF7"`（嵌套、`createIfNotExist`）、档案内 `delete`、`text`（add / insert Before|After / replace / delete，Equal / StartWith / Mask 通配 `*` `?`）、`xml`（add First|Last|Before|After / replace / remove，XPath 先精确后大小写不敏感）、`defragmentation`（我们每次都整体重建，视为已满足）。
- **游戏数据一律重定向到 `mods\`**：档案操作的目标是 `mods\<档案路径>`；档案外的 `add` 如果是游戏数据（`.rpf`，或 `x64\` / `update\` / `common\` / `platform\` 下的文件）写到 `mods\<路径>`。例外：`.asi` / `.dll`、它们的 `.ini`、`scripts\` 里的脚本是插件文件，`mods\` 里不会被加载，按原路径放游戏根（新增文件；若覆盖了游戏根已有文件，部署层备份并在禁用时还原）。
- **拒收整包（不装一半）**：`pso`（需要 PSO 二进制编解码，未实现）、档案外的 `delete`（删除游戏原版文件，违背"原版不动"）、`archive type` 不是 RPF7、档案外的 `text`/`xml` 指向不存在的文件、规范外的未知命令、第一代 1.x 包、`target` 不是 Five。
- 校验发生在导入时；全部通过才入库，任何一条不支持就整包拒收并列出原因。

## 6. 风险与限制

- **增强版**：没有 OpenRPF.asi 时 OPEN 档案不会被读取；增强版 exe 里能否搜到 NG 材料未验证（本机没有游戏）。
- **传承版当前 exe**：NG 材料是否仍能按指纹搜到未在真机验证；提供 `GTA5_REAL_RPF_TEST` 可选测试，拿到游戏后第一时间验证。
- 资源条目（`.ytd/.yft` 等 RSC7）整体原样搬运，不解析；OIV 往档案里 `add` 资源文件时按文件里的 RSC7 头恢复资源条目标志。
- 名字表偏移是 16 位，单个档案名字表最多 64 KB（原版档案远低于此）。
- 当前实现把整个档案读进内存再写出（传承版 update.rpf 约 1 GB 级别，合成时内存占用约为其两倍），且受 .NET 单个数组 2 GB 上限约束。增强版若超出需要改成流式读写，列为后续工作。
- 每次构建部署视图都会对合成结果算一次完整哈希；合成结果本身按输入内容寻址缓存，相同输入不重复合成。
- `THIRD-PARTY-NOTICES.md` 已加到仓库根；安装包是否随附该文件需要在打包脚本里补上（后续工作）。
