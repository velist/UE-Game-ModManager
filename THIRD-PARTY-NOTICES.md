# 第三方声明 / Third-Party Notices

爱酱MOD管理器包含以下第三方作品的代码或资源。各自按其许可条款使用，原版权声明保留在对应源文件头部。

---

## RageLib（gta-toolkit）

- 来源：https://github.com/Neodymium146/gta-toolkit （项目已停更，最后提交 2017-06-17）
- 许可：MIT（各源文件头部的许可声明）
- 用于：GTA5 RPF7 档案格式读写、NG / AES 解密、文件名哈希、按 SHA1 指纹在玩家本机游戏程序里定位解密材料
- 移植到：
  - `UEModManager.Core/Services/Gta5/Rpf/Rpf7Archive.cs`
  - `UEModManager.Core/Services/Gta5/Rpf/Gta5Crypto.cs`
  - `UEModManager.Core/Services/Gta5/Rpf/Gta5KeyFingerprints.cs`（只有 SHA1 指纹，不含任何密钥）

```
Copyright(c) 2015 Neodymium

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in
all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN
THE SOFTWARE.
```

---

## 思源黑体 SC（Source Han Sans SC）

- 许可：SIL Open Font License 1.1，完整文本随安装目录附带（`Fonts\SourceHanSans-OFL.txt`）

---

## 只参考了设计、没有使用代码的项目

以下项目的许可证与本软件不兼容（GPL-3.0）或没有授予复制权利（无许可证 / 仅供教育用途），
只阅读了源码以借鉴设计思路，**没有复制任何代码**：

- CodeWalker（dexyfex/CodeWalker）—— 无许可证，"released for educational purposes only"
- CodeWalkerProjects / OIV Package Installer（crxhvrd/CodeWalkerProjects）—— 同上
- Vortex GTA5 扩展（Nexus-Mods/game-gta5）—— GPL-3.0
- vortex-gta5（KernelPryanic/vortex-gta5）—— GPL-3.0
- DLCListEditor（celediel/DLCListEditor）—— GPL-3.0

OIV 安装按 OpenIV-Team/OpenIV-PackageFormat 2.2 规范自行实现。
详见 `docs/plans/gta5-phase2-open-source-survey.md`。

**本软件不包含、不分发任何 GTA5 加密密钥或密钥材料。** 读取原版加密档案所需的数据只在运行时
从玩家本机的游戏程序里提取，只保存在内存中。
