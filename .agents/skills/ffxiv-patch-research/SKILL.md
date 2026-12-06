---
name: ffxiv-patch-research
description: 核对 FFXIV 国服 V3 官方补丁目录、提前可读的 CDN 全量文件、历史 EXE 或同版本补丁基线。适用于补丁和全量发布不同步、ZIP 分卷校验、历史构建取样及 VCDIFF 结果验证。
---

# FFXIV 国服补丁与构建取样

以 [国服 V3 补丁知识页](../../../knowledge/cn-patches.md) 为入口。先明确要查官方增量、官方全量文件、历史归档还是用户的本地样本。记录查询时间、地区与分支、补丁数据版本、游戏构建号、展示版本和 CDN 目录编号。四类编号各有来源。

1. **官方更新目标。** 用仓库根的 `./scripts/Get-CnPatchCatalog.ps1 -SkipProbe` 查询元数据，核对 `ver2.dat` 区域 `0` 的 `must`、`from → to` 和 `versionView`。检查可访问性时用默认参数。需要取最后一跳才加 `-DownloadLatest`，并核对该跳全部 ZIP 分卷的大小和 MD5。说明实际查询了哪个入口与时间。 [查询脚本](../../../scripts/Get-CnPatchCatalog.ps1)
2. **全量文件与提前出现的构建。** 默认以官方全量清单配对 CDN 目录和数据版本。有明确提前发布线索时，仅核对给定的一对编号。交叉读取 `game/LocalVersion3.xml`、`game/ffxivgame.ver`、EXE 的 PE 文件头和总长度。取得完整文件后保留 SHA-256，有清单时同时对 MD5。`206` 或文件头只说明该路径可读和文件类型初步正确。国服 7.59 已有全量领先增量的实测，历史样本的 CDN 编号间隔不固定。 [实测与官方入口](../../../knowledge/cn-patches.md#增量目录与全量文件的发布时间)
3. **历史基线与对照。** 从已知的本地备份、国服 EXE 归档或官方已验证地址取旧版。核对归档对象或官方哈希，同时记录本地 SHA-256。把各自客户端独立定位的同名符号交给构建对照。申请完整客户端分析时再读取对应构建的 SqPack。Benchmark 独立记录来源、语言、实际 EXE 和打包的 SqPack，避免混入在线客户端版本链。 [EXE 来源实现](../../../src/FFXIVPatchParser/PatchExeSources.cs) · [符号研究技能](../ffxiv-client-symbols/SKILL.md)
4. **差分的实际证据。** 每个目标路径在所有分卷中找 `DeltaPathSubItem`，按 DeltaMD5 → OriginMD5 → ResultMD5 校验差分、输入和输出。拿到通过 OriginMD5 的原文件后再复现正向差分或确认旧字节。写入区间包含搬移与复制。等偏移的新旧字节、解包后的内容对照和只靠写入区间筛出的候选，分别写清证据等级。 [检查脚本](../../../scripts/Inspect-CnPatch.ps1) · [容器与差分查看](../../../knowledge/cn-patches.md#容器级分段-hex-查看)

一手记录写回知识库。清单副本、归档、下载和检查报告留在 `tmp/`。需要实际下载时沿用程序的临时文件、校验和复用流程。刷新目录、检查分卷与研究 EXE 本身不需要运行补丁安装。
