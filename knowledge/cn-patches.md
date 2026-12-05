# 国服 V3 补丁

[知识库首页](README.md)

国服 V3 补丁以 ZIP 分发。ZIP 中的 `patch_delta_direct.dat` 将游戏文件路径映射到 VCDIFF 差分。安装器把差分应用到对应旧文件，生成目标 SqPack 容器和索引。EXD、TEX 和模型可从生成的容器中读取。

早期补丁实验使用 2026-11-12 查询的目录和国服简中 7.58 样本。样本构建为 `2026.11.03.0000.0000`，补丁数据版本为 `0.0.0.31`。后续客户端分析以国服简中 7.59 为基线。 [客户端基线](client-runtime.md#当前研究基线与-80-benchmark-对照)

## 追踪入口与版本身份

最初从启动器「保留补丁包」设置追到国服下载与安装代码。默认保留目录是 `%APPDATA%/XIVLauncherCN/patches/v3/<包名>`。启动器读出更新路径后，逐跳取得包文件清单。 [设置界面](https://github.com/AtmoOmen/FFXIVQuickLauncher/blob/65972f758b47615f321d4f3da509e3ade3b14489/src/XIVLauncher/Windows/SettingsWindow.xaml#L429) · [GameUpdater](https://github.com/AtmoOmen/FFXIVQuickLauncher/blob/65972f758b47615f321d4f3da509e3ade3b14489/src/XIVLauncher.GamePatchV3/Update/GameUpdater.cs) · [GamePatchMetadataClient](https://github.com/AtmoOmen/FFXIVQuickLauncher/blob/65972f758b47615f321d4f3da509e3ade3b14489/src/XIVLauncher.GamePatchV3/GamePatchMetadataClient.cs)

| 标识 | 用途 | 样本 |
| --- | --- | --- |
| 数据版本 | 补丁图的节点 | `0.0.0.31` |
| 游戏构建号 | 精确匹配客户端与历史数据 | `2026.11.03.0000.0000` |
| 展示版本 | 面向玩家的版本名称 | `7.58` |
| `versionView` | 关联构建号与展示版本 | `2026.11.03.0000.0000_7.58` |

官方目录 `ver2.dat` 的 `areas` 中，区域 `id == "0"` 的 `must` 决定更新目标。样本中 `min` 为 `0.0.0.19`，`must` 和 `max` 均为 `0.0.0.31`。启动器沿 `from → to` 图做广度优先搜索，以补丁跳数最少为目标。 [官方 ver2.dat](https://v3launcher.jijiagames.com/v3launcher/build/ver2data/100001900/8847/-1/ver2.dat)

```mermaid
flowchart LR
  A["ver2.dat 与构建映射"] --> B["每跳 FileList"]
  B --> C["一个或多个 ZIP"]
  C --> D["路径与三层文件哈希"]
  D --> E["匹配旧文件并应用 VCDIFF"]
  E --> F["目标 SqPack 与索引"]
  F --> G["内部资源读取与比较"]
```

## 增量目录与全量文件的发布时间

2026-12-02 约 13:08（北京时间），国服正式分支 8847 的增量目录有 24 条更新，区域 0 的 `must` 和 `max` 均为 `0.0.0.31`（7.58），`back` 为 `0.0.0.0`。官方全量清单当时也仍指向 CDN 构建目录 `apppc/1179` 和数据版本 `0.0.0.31`。官方公告预告的国服 7.59 构建为 `2026.11.25.0000.0000`。 [官方增量目录](https://v3launcher.jijiagames.com/v3launcher/build/ver2data/100001900/8847/-1/ver2.dat) · [官方全量清单](https://v3launcher.jijiagames.com/v3launcher/build/100001900/8847/client-all-files-list/client_all_files_list.dat) · [维护公告](https://ff.web.sdo.com/web8/index.html#/newstab/newscont/396041)

同次检查按论坛截图提供的 `apppc/1225` 和 `0.0.0.32`，使用全量清单中已知的游戏相对路径和上游的文件下载方式访问 CDN。完整读取的 `game/LocalVersion3.xml` 明确标注国服区 `zone100001900_8847_v3`、数据版本 `0.0.0.32` 和 `2026.11.25.0000.0000_7.59`，`game/ffxivgame.ver` 的构建号与之相符。完整读取 `game/sqpack/ffxiv/0a0000.win32.index` 和 `.index2`，均有 `SqPack` 文件头，MD5 和 7.58 清单中的对应文件不同。另对 7.59 的 `ffxiv_dx11.exe` 和 `0a0000.win32.dat0` 各读取起始 64 字节，均返回 HTTP 206 和正确文件头。 [论坛原帖](https://bbs.nga.cn/read.php?tid=48019468) · [上游全量文件下载](https://github.com/AtmoOmen/FFXIVQuickLauncher/blob/65972f758b47615f321d4f3da509e3ade3b14489/src/XIVLauncher.GamePatchV3/GameFileDownloader.cs)

这次实测确认，增量目录和全量清单仍指向旧版时，新版的部分完整文件已经可以读取。截图中的 CDN 构建目录编号与游戏构建号、补丁数据版本各自独立。7.58 清单可以提供候选文件路径，但 7.59 的新增、删除和全部文件校验仍需要对应版本的完整清单。软件的增量目录刷新依然以 `ver2.dat` 为准。 [补丁目录实现](../src/FFXIVPatchParser/PatchCatalog.cs)

2026-12-03，官方增量目录已经列出 `0.0.0.31 → 0.0.0.32`，全量清单也已切换到 `apppc/1225`。用三个已知目录编号读取各自的 `ffxivgame.ver`，再分段读取 EXE 文件头，都得到对应的游戏构建号和有效的 `MZ`。下表的长度取自 HTTP Range 响应，MD5 取自两次官方增量更新中该 EXE 的旧文件和结果文件校验字段。7.59 也与官方全量清单及本机完整 EXE 校验一致。 [官方增量目录](https://v3launcher.jijiagames.com/v3launcher/build/ver2data/100001900/8847/-1/ver2.dat) · [官方全量文件清单](https://v3launcher.jijiagames.com/v3launcher/build/100001900/8847/client-all-files-list/client_all_files_list.dat)

| 游戏版本 | 数据版本 | CDN 目录 | 游戏构建号 | EXE 字节数 | EXE MD5 |
| --- | --- | ---: | --- | ---: | --- |
| 7.57 | `0.0.0.30` | 1151 | `2026.10.06.0000.0000` | 51,910,400 | `9925056C9489C9CE59A7A35F7BDC3785` |
| 7.58 | `0.0.0.31` | 1179 | `2026.11.03.0000.0000` | 51,961,600 | `B5D62F5C56F87CDCE03B875469C0144B` |
| 7.59 | `0.0.0.32` | 1225 | `2026.11.25.0000.0000` | 51,916,032 | `90AD4619E7D4BF7F7338EDC2CB11D381` |

三个 CDN 目录的编号差依次为 28 和 46。检查的历史增量条目和分卷清单只公开补丁数据版本、游戏构建号与差分下载地址，未发现全量目录编号。现有证据支持按已知编号下载对应版本，尚无法从历史版本自动推算全量地址。

## 在 Patch 对比两个客户端的汇编

在「Patch → 文件系统 → 函数列表」选择旧版和新版的 `ffxiv_dx11.exe`，点击「对比」。旧版可直接从国服归档选择。程序按 Git 对象 SHA 校验归档下载，新版可从本机游戏目录或官方全量 CDN 读取。下载和缓存都存进 `tmp/client-exes`。 [国服 EXE 归档](https://github.com/decorwdyun/FFXIV-EntryPoint-Archive/tree/master/CN) · [EXE 来源实现](../src/FFXIVPatchParser/PatchExeSources.cs)

「全量 EXE」两项都留空时读取官方清单。有明确的提前发布线索时，可以提供数据版本与 CDN 目录编号，程序只核对这组输入。它交叉检查两个版本文件与 EXE 分段响应，再下载并校验格式和大小。该目录出现在官方全量清单后，下载也校验清单的 MD5。见上节的 `0.0.0.32 / 1225` 实测。 [官方全量文件清单](https://v3launcher.jijiagames.com/v3launcher/build/100001900/8847/client-all-files-list/client_all_files_list.dat)

函数按两个构建中独立定位的 FFCS 名称或项目核对名称配对。在列表里选中函数后，按指令查看两个 RVA 和汇编。能对齐的具名操作数或局部跳转目标用来识别地址重定位，未识别的目标变化仍保留在对照里。仅一侧定位到名称时，该侧指令标为「仅旧版」或「仅新版」，需要结合定位证据判断另一侧的实现。 [指令比较](../src/FFXIVPatchParser/ClientFunctionDiff.cs)

## 分卷与校验

一次更新可能对应多个 ZIP。读取 `DeltaPathSubItem` 后要在所有分卷中定位条目，才能判断更新包是否齐全。 [补丁读取](../src/FFXIVPatchParser/PatchArchive.cs) · [补丁目录](../src/FFXIVPatchParser/PatchCatalog.cs)

| 依据 | 核对对象 |
| --- | --- |
| HTTP Range 探测 | 当次资源可读，服务端报告的总长度与清单一致 |
| ZIP 大小与外部 MD5 | 完整下载的 ZIP 与清单一致 |
| `DeltaPathSubItem` | 目标游戏路径对应的差分条目 |
| `DeltaMD5SubItem` | 从 ZIP 解压出的 VCDIFF 字节 |
| `OriginMD5SubItem` | VCDIFF 要求的旧文件 |
| `ResultMD5SubItem` | 差分输出或本地目标文件 |

2026-11-12 的目录包含 24 条更新、33 个包文件。全部通过可访问性和 Range 长度探测，清单大小合计 26,072,453,676 字节。本次完整下载的是 `.30 → .31`，大小 58,179,787 字节，MD5 为 `A4C947EAABA40778B23AEE08BDE6EED5`，校验通过。三个 Excel 差分通过 DeltaMD5，当前对应 Excel 文件均匹配 ResultMD5。

补丁目录缓存稳定的资源路径，每次下载时再生成签名 URL。下载先写 `.partial`，校验大小和 MD5 后改为正式文件名。已有完整文件通过校验时直接复用。 [下载实现](../src/FFXIVPatchParser/PatchCatalog.cs) · [上游 CDN 签名](https://github.com/AtmoOmen/FFXIVQuickLauncher/blob/65972f758b47615f321d4f3da509e3ade3b14489/src/XIVLauncher.GamePatchV3/CDNLinkSigner.cs)

国服 7.59 的本机目录缓存含 25 条增量记录。早期条目的 `versionView` 有纯游戏版本（如 `7.25`）和游戏版本区间（如 `7.2_7.21`），之后采用五段构建号与游戏版本的组合（如 `2026.11.25.0000.0000_7.59`）。左侧目录统一放在默认展开的 `7.X` 下，以目标补丁数据版本的数值降序排列。右侧分别显示目标游戏版本和五段构建版本，清单没有提供构建号时显示空值。 [目录展示实现](../src/FFXIVPatchParser.Desktop/MainWindow.Catalog.cs)

## 历史补丁需要匹配的旧文件

早期检查的五个 ZIP 包含 `.19 → .20`、`.20 → .21`、`.23 → .25`、`.25 → .26`、`.27 → .29`，合计 1,860,145,418 字节。其中九个 Excel 差分合计 12,254,867 字节，9/9 通过差分 MD5。当前 Excel 文件却没有匹配这九条记录中的任何对应 OriginMD5 或 ResultMD5。

VCDIFF 用旧文件正向构造目标，被删除或覆盖的旧字节可能没有保存在差分里。要复现历史更新，先找齐匹配 `OriginMD5SubItem` 的容器及配套索引，再按版本顺序应用差分。 [VCDIFF 格式规范](https://www.rfc-editor.org/rfc/rfc3284)

上游安装器用 xdelta3 把差分写到临时文件，校验结果后替换旧文件。合并失败时，安装器可下载完整的最新目标文件来完成客户端更新。 [GamePatchInstaller](https://github.com/AtmoOmen/FFXIVQuickLauncher/blob/65972f758b47615f321d4f3da509e3ade3b14489/src/XIVLauncher.GamePatchV3/Update/GamePatchInstaller.cs) · [xdelta3 桥接](https://github.com/AtmoOmen/FFXIVQuickLauncher/blob/65972f758b47615f321d4f3da509e3ade3b14489/src/XIVLauncher.XdeltaShim/src/xdelta_bridge.c)

当前表格 Diff 使用按构建匹配的历史 CHS CSV 比较导出值。媒体 Diff 从补丁里读写入区间，在本地目标容器中筛选候选。完整的 VCDIFF 历史还原尚未实现。 [表格 Diff 与关联](table-diff.md) · [SqPack 与媒体](sqpack-media.md) · [复现实验与验证](verification.md)

## 容器级分段 Hex 查看

[分段读取器](../src/FFXIVPatchParser/PatchHexSession.cs)对每条 `PatchResource` 提供三种来源：解压并校验 DeltaMD5 后的 VCDIFF 原始字节、通过 ResultMD5 的目标文件字节，以及通过 OriginMD5 的旧文件字节。选中资源后即可查看差分和写入区间。程序随后自动校验当前游戏目录中的目标文件。新旧对照使用相同的文件偏移，文件末尾以外留空。

写入区间来自 ADD、RUN 与非原偏移 COPY 指令，相邻区间会合并。它表示差分如何构造目标，不保证区间内每个字节都改变：容器重排和复制也会命中。只有实际取得两侧经验证字节时，才能判断同一偏移是否不同。没有旧文件时旧字节保持未知；若清单 OriginMD5 是空文件摘要，则旧长度可直接确定为 0。 [指令读取](../src/FFXIVPatchParser/VcdiffRanges.cs)

此实现不反向推导被覆盖的旧值，也不复制或重建整个 DAT。VCDIFF 使用 `tmp/` 中随会话关闭删除的临时文件；文件摘要和解压采用 64 KiB 缓冲，每页最多读取 64 KiB。Hex 分析为单个窗口的指令和地址节合计设置 32 MiB 上限，并限制最多一百万个合并区间；无法解析的格式或超限样本仍保留原始 VCDIFF 查看。读取、摘要计算和区间解析支持取消。

2026-11-13 本项目实测：国服中文 7.58（构建 `2026.11.03.0000.0000`）对应 `.30 → .31` 补丁的 47 个资源全部通过 DeltaMD5 和区间解析，共得到 9,341 个合并写入区间；其中 Excel 的 DAT、index、index2 三个本地文件通过 ResultMD5，且成功读取首个写入区间。合成样本验证了旧新同偏移读取、EOF 截断、错误摘要拒绝、缺少旧版、空旧文件、目录选择、路径越界拒绝、取消和临时文件清理。旧版真实客户端尚未用于此功能验证，因此旧新对照的结论来自合成样本。

后续可按文件类型提供结构注释。对 `ffxiv_dx11.exe` 一类 PE 文件，可先标注文件偏移对应的节，只在代码节中尝试反汇编。对于数据节，保留十六进制和结构说明。

## 按解包资源浏览补丁

在「Patch → 文件系统 → SqPack 游戏素材」按路径或哈希查找资源。选中后使用与 SqPack 解包素材相同的预览，`.tex` 打开图像，也可切换到分页 Hex。扫描用补丁的目标索引和 VCDIFF 差分核对被写入的容器范围。清单没有目标索引摘要时，核对目标 DAT 的完整 MD5。标准资源用实际块头和数据长度剔除块尾对齐填充。

缺少旧版时，候选来自 ADD、RUN 或目标内复制写到的资源，排除直接从旧容器复制的范围。提供匹配旧版后，可在已校验的容器和索引内按唯一哈希配对并逐块比较解包内容，排除字节完全相同的资源。仅变更索引及删除资源目前还没有列入。

国服 `0.0.0.30 → 0.0.0.31` 的本地目标样本没有提供匹配的旧版，扫描耗时约 70 秒，列出 464 个写入候选。换用不同磁盘、补丁或本地版本时数量和耗时会变化。抽查前三个资源均可读取解包字节。[候选扫描与确认](../src/FFXIVPatchParser/PatchFileSystemScanner.cs) · [桌面资源视图](../src/FFXIVPatchParser.Desktop/PatchAssetView.xaml.cs)

## Thaliak 的版本追踪

Thaliak 跟踪国际服、韩服和国服的版本，公开补丁元数据，并支持 Discord 更新通知。仓库 README 记录了 GraphQL，v2 源码另提供 REST 接口和可下载的 SQLite 数据库。v2 的补丁路由能从起始版本查询补丁链，分析服务还会计算应用补丁后文件的 SHA-1、SHA-256 和 MD5。 [项目说明](https://github.com/CrystallineTools/Thaliak) · [补丁链路由](https://github.com/CrystallineTools/Thaliak/blob/main/v2/thaliak-api/src/routes/patches.rs) · [分析服务](https://github.com/CrystallineTools/Thaliak/blob/main/v2/thaliak-analysis/src/main.rs)

本项目已有国服 ZIP 目录、下载、MD5 校验和内容 Diff。Thaliak 可作为多地区历史版本的数据来源，优先用版本链补齐历史包和匹配基线，然后再将对应构建的资源交给 Diff。国际服 ZiPatch 与国服 ZIP/VCDIFF 的容器格式不同，接入后仍需分别解析。
