# 8.0 Evercold Benchmark 客户端研究

样本来自《最终幻想14：银海之天舟》性能测试工具内的 `ffxiv-evercold-bench/game`。随包 `ffxiv_dx11.exe` 是 x64 PE32+，大小 53,158,656 字节，COFF 时间戳为 2026-11-25 09:17:35 UTC，SHA-256 为 `8320F89BC824CD1A5528C6DF4F385C22B81425680EF8E2820BC320D8C34ED193`。相邻 `sqpack` 提供简体中文表页。样本缺少 `ffxivgame.ver`，项目用 EXE 指纹识别为 `8.0 Evercold Benchmark`。对照使用国服 7.59（`2026.11.25.0000.0000`）。

## 符号迁移与伪代码

新增 Action、Status、Trait 的机制审计见[咏唱、复唱与动作执行](benchmark-evercold-action-mechanics.md)、[23职业技能替换](benchmark-evercold-replacements.md)及[职业辅助与采集限制](benchmark-evercold-action-helpers.md)。这些记录补充了参数实值、条件优先级与随包空行导致的可达性限制。

1. 对目标独立扫描 2,659 条 FFCS 签名。其中 2,441 条定位、39 条多义、3 条落点未通过验证、176 条未命中。用国服目录运行 `symbols-repair`，首轮定位 15,115 个上游符号中的 12,276 个。国服人工目录的 215 个函数有 196 个自动配对。
2. 余下 19 个基线函数已逐项核对。其中 14 个用两版职业回退虚表的同槽位逐指令核对，量谱管理器初始化从同一骑士虚表的写入点回溯。四个其他入口分别用已确认调用方、查表编号、结构字段与复唱计时行为确认。
3. 依靠新样本自己的 EXH 及已定位符号批量生成 Ghidra 伪代码。215 个基线对应入口和模式字节为真时的 45 个额外回调均有输出，260 份均含可执行节上的语句锚点。项目分别保留人工核对的定位记录和自动伪代码，Benchmark 原生结构须继续按目标机器码核验。
4. 对 215 个配对入口进行首轮汇编对照。88 份通过完整函数边界、指令、内部跳转落点、外部调用和 RIP 数据引用检查，沿用国服稿并重绑每一处代码和卡片锚点。另逐段核对蝰蛇剑士 `ViperAdjustedAction`、`ActionManager.CanClassJobUseAction` 和 `AstrologianGauge.LoadInitialState`。有边界、指令或目标证据待核对的函数仍可查看生成稿。

| 基线函数 | 国服 7.59 RVA | Benchmark RVA | Benchmark 证据 |
| --- | ---: | ---: | --- |
| `GetAdjustedCastTime` | `0x8DB850` | `0x95CC60` | 区分普通技能、道具和任务道具。普通技能读取 Action `+0x14`；任务道具在 `0x95CCE2` 查行、在 `0x95CCF0` 读取 `+0x1E`。 |
| `GetAdjustedRecastTime` | `0x8DC2E0` | `0x95D930` | 独立签名和 PE 展开入口一致。 |
| `GetActionCost` | `0x8DCDE0` | `0x95E870` | 独立签名和 PE 展开入口一致。 |
| `GetAdjustedActionId` | `0x8EA610` | `0x96D6D0` | 独立签名和 PE 展开入口一致。 |
| `GetCurrentCharges` | `0x8F12F0` | `0x974E20` | 独立签名和 PE 展开入口一致。 |
| `GetMaxCharges` | `0x8F1EC0` | `0x975B20` | 独立签名和 PE 展开入口一致。替换复唱调用方在 `0x970444` 传入等级 110。 |
| `ReadEventItemByActionId` | `0x834A70` | `0x8B12D0` | 查任务道具的已知调用点；减去 2,000,000 后按 EXL 表号 124 查行。 |
| `ActionManager.CanClassJobUseAction` | `0x8E7790` | `0x969E30` | 同为 17 条指令，职业上界仍为 46，Action 职业分类字节从 `+0x33` 移到 `+0x37`。 |
| `ActionManager.CanCurrentJobUseAction` | `0x8E7730` | `0x969DD0` | 24 条指令逐条核对。职业值由 `GetPlayerClassJob` 取得，职业分类仍取 Action 的同一列。字段偏移从 `+0x33` 移到 `+0x37`，职业范围检查和布尔返回一致。 |
| `GetPlayerClassJob` | `0xBDF6D0` | `0xC35A10` | 12 条指令逐条核对。同样传入 `PlayerState::Instance` 和 0，返回的职业字节位置一致。 |
| `AstrologianGauge.LoadInitialState` | `0x8F7600` | `0x97C300` | Action 射程列从 `+0x38` 移到 `+0x3D`。技能 41507 在两包的射程都为 30，量谱保存的平方值仍为 900。 |
| `UpdateReplacementRule` | `0xBE5D60` | `0xC3BFD0` | `0xC3C00F` 调量谱替换，`0xC3C051` 调条件测试；对应旧版类型 1 和其他类型两条分支。 |
| `ActionManager.StartReplacementRecast` | `0x8ECB20` | `0x970430` | 原名 `ActionManager.sub_8ECB20`。`0xC3C1FD` 调用。由最大充能选择附加或主复唱组，写入时长并启用计时。 |
| `JobGaugeManager.InitializeForClassJob` | `0x8FC4C0` | `0x98B9B0` | 从骑士虚表写入点回溯。按模式分别走 `0x98BDF4` 或 `0x98BE60` 的分派。 |
| `ViperAdjustedAction` | `0x8FA840` | `0x97F580` | 核对三张跳表和 27 个索引。`35921` 仍从 `SerpentComboState` 选择相同的三个动作。`35920` 及另四个尾调用的原量谱分支新增管理器 `+0x59` 为零的条件。 |

Patch 的「代码」目录默认展示人工核对入口。卡片里的技能名称和图标来自 7.59。Benchmark 表的非空数值用原表核对。量谱有两套实现，基线匹配主要对应回退路径。检查 8.0 新分支时，从模式为真一侧的虚表进入。[技能表实测](benchmark-evercold-tables.md) · [量谱与技能替换](benchmark-evercold-job-gauges.md)

`CanCurrentJobUseAction` 的越界路径执行 `xor al, al` 并返回，调用方只需要 `AL` 的布尔结果。Ghidra 若先猜成 64 位整型，会试图解释 `RAX` 仍保留的高位，形成伪代码里的指针掩码。新版人工稿沿用旧版的布尔返回、`classJobId` 和字段读取表达式，差异只保留在字段布局注释中。

第二轮按两版指令、分支落点、被调函数、跳表和各自的 EXH 核对。Benchmark 目录已收录 214 份内置 C++ 稿。变动仅涉及字段布局时，沿用已确认的成员名，并在对应行注明该构建的物理偏移。`GetActionStatus`、`UseAction` 和替换检查调用链已按 Benchmark 指令复原。`UseActionLocation`、`CheckActionResources` 和 `Update` 仍使用自动生成稿。[技能机制与人工稿核对记录](benchmark-evercold-action-mechanics.md)

- `GetAdjustedCastTime` 的 Action 基础读条仍在 `+0x14`，单位 100 毫秒。Item 的读条字节从 `+0x9D` 移到 `+0x9F`，EventItem 仍从 `+0x1E` 读秒数。
- `GetAdjustedRecastTime` 保留 Action 基础复唱 `+0x16` 和 Item 复唱 `+0x90`。职业 44、45 新增按技能和 `ActionParam` 分派的路径，多处满级充能查询从 100 级改为 110 级。
- `GetActionCost` 的主要代价类型从 Action `+0x2B` 移到 `+0x2F`。主要代价值仍在 `+0x0E`，`StatusGainSelf` 仍在 `+0x1A`。
- `GetSpellIdForAction` 的类型 5 路径把副本技能槽号截成 8 位，随后尾调用 `DutyActionManager::GetDutyActionId`。两版 20 个跳表项和各目标在函数内的相对位置一致。
- `OnCastCancelled` 新增 ActionSkin 子行读取。已选择的外观有非零咏唱时间轴时优先采用，其他情况沿用 Action 的时间轴。清理时保留 ActionManager `+0x30`。

汇编和 C++ 里的已识别 ID 可直接悬停。在 SqPack 或 Patch 对仍无类型的整数右键「按 ID 查看」，可明确选择技能、状态、特性或职业。卡片优先取 7.59 文本和图标，基线缺行时查 Benchmark 的原始表和随包图标。

## 召唤兽尺寸

8.0 Benchmark 的 `/petsize` 没有透露新的召唤兽名称。单独指定和选择「全部」仍只处理国服 7.59 的六只。`PhoenixSize` 对应原有的亚灵神不死鸟，`SolBahamutSize` 对应烈日巴哈姆特。两版 EXE 的 `.rdata` 中，按 `[A-Za-z0-9_]+Size` 提取以零结尾的 ASCII 标识符，去重后均为相同的 37 个。忽略大小写检索整份 EXE，两版各有一处 ASCII `Phoenix`，都在 `PhoenixSize` 中。

国服入口 `0x924DD0` 的签名在 Benchmark 找到 `0x7DE5F0`。以下地址均为 RVA。注册函数在 `0x7C8C4C` 传入 `TextCommand` 34，处理对象的虚表为 `0x22A6F68`。执行时，`0x7DE6AF` 从指定的 Pet 行号减去 10，无符号结果大于 36 就报错。依次读 `0x7DEA40` 的 37 个字节索引和 `0x7DEA24` 的目标表，仅下列六行进入配置分支。其余 31 行都转到 `0x7DE9E9`，包括国服也叫「亚灵神不死鸟」的 Pet 20。配置键的六条签名分别找到唯一引用。

| Pet 行 | 配置键 | 字符串 RVA | 引用 RVA | 分支 RVA |
| ---: | --- | ---: | ---: | ---: |
| 10 | `BahamutSize` | `0x21E7FD8` | `0x9AACD` | `0x7DE6D9` |
| 14 | `PhoenixSize` | `0x21E8008` | `0x9ACC9` | `0x7DE6E0` |
| 30 | `IfritSize` | `0x21E8038` | `0x9AFCF` | `0x7DE6E7` |
| 31 | `TitanSize` | `0x21E8028` | `0x9AECD` | `0x7DE6EE` |
| 32 | `GarudaSize` | `0x21E8018` | `0x9ADCB` | `0x7DE6F5` |
| 46 | `SolBahamutSize` | `0x21E8060` | `0x9B1CB` | `0x7DE6FC` |

「全部」比较规范化编号 70（`0x7DE68D`），随后在 `0x7DE69F` 调用虚表 `+0x18`。跟到 `0x7EEB40`，从 `0x22A70C0` 读取前四个配置编号，再补两个立即数。依上表顺序为 `0x160、0x162、0x165、0x164、0x163、0x166`，与单选一致。`0x7EEC29` 将循环次数限制为六次。跳过的 `0x161` 是 `PetMirageTypeCarbuncleSupport`。

两条路径都将尺寸参数的最低位清零，把 428/429、430/431、432/433 分别映射为 0、1、2（小、中、大）。单选对应的赋值位置依次为 `0x7DE78B`、`0x7DE783`、`0x7DE77B`。国服的中文表行与首选 VA 见 [7.59 召唤兽尺寸](excel.md#召唤兽尺寸的两组参数)。

两版命令处理范围均解出 293 条指令。`TextCommand` 228 是共用入口的旧命令 `/bahamutsize`，在 Benchmark 的 `0x7C8C14` 注册。遇到该命令，两版都取虚表 `+0x58` 返回的日志接收对象，调用 `LogMessage #3889` 后退出。国服该行提示改用 `/petsize`。三条错误路径仍写入相同的三个值，写入对象的偏移由 `+0x124C` 移到 `+0x1E7C`。六个召唤兽尺寸配置编号均增加 1。

名称取自国服 7.59。Benchmark 的 `TextCommand` 34 保留了 `/petsize`，简中别名和帮助为空，`TextCommandParam` 624 行文本也都为空。单选改动尺寸后，`0x7DE7AB` 将 Pet 行号交给 `0x8B2C60` 查询表号 260，随包 `root.exl` 确认为 Pet。两版 EXH 的第 0 列均为字符串。国服 104 行中有 90 行填写了名称，Benchmark 的 115 行名称全空。上表六行的第 1 至 19 列与国服逐列一致，新增的 104 至 114 行数值均为零，布尔值均为假。[Pet 表定义](../src/FFXIVPatchParser/Definitions/Pet.json)

在 Benchmark 简中页逐行检查 Pet（115 行）、PetAction（53 行）和 PetMirage（59 行），数值列未见 52600 至 52699。现有证据只能确认样本中的尺寸设置对象，无法把[召唤师的 526xx 技能](benchmark-evercold-replacements.md#27-召唤师)对应到某只召唤兽，也无法据此排除正式版增加新形态。

## 复现入口

先连接国服 7.59，在设置填写 Benchmark 目录并开启 Benchmark 模式，再打开「Patch → 代码」。选择下载包的外层目录时，程序沿 `ffxiv-evercold-bench/game` 找到 EXE 和配套 SqPack。普通模式可从代码工具栏获取全量 EXE；其他样本也可用基线符号目录运行 `symbols-repair`。程序内置此样本的符号和反编译缓存，配套 EXD 行类型从实际选择的 SqPack 读取。[符号迁移步骤](../.agents/skills/ffxiv-client-symbols/SKILL.md#在目标构建定位) · [Benchmark 人工核对入口](../src/FFXIVPatchParser/Definitions/ClientFunctions.EvercoldBenchmark.json) · [随包资产抽查](benchmark-evercold-assets.md)
