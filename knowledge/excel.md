# Excel 原始结构与快照

[知识库首页](README.md)

本项目用 Lumina 7.7.2 从客户端 SqPack 读取 Excel 资源。读取一张陌生表时，先确定构建号、语言和表类型，再按 EXH 的列编号和偏移解码 EXD。字段名和引用关系可以随后叠加。 [项目依赖锁定](../src/FFXIVPatchParser/packages.lock.json) · [Lumina Excel 读取接口](https://lumina.xiv.dev/api/Lumina.Excel.ExcelModule.html)

桌面版「重置列宽」会取每列的标题与当前可见单元格所需宽度中的较大值。标题的筛选图标、文字样式和单元格图标都参与计算。自动列宽会容纳完整标题，手动可以把列宽拖到零。较宽的列可用横向滚动查看。

国服 7.59 简体中文客户端（构建 `2026.11.25.0000.0000`）的 `Action` 有 51,501 行、71 个数据列。桌面版在后台依次读取全部 EXD 行，再一次绑定给虚拟化表格。原始行保存在当前表标签页，列筛选在内存中执行，滚动时只解析视口内的关联与图标。本机 Release 实测，新建数据源后首次解码全表约 0.46 秒，再读约 0.36 秒；从打开表到离屏 WPF 窗口完成首屏布局约 2.1 秒。可以直接定位到末行（索引 51,500），首行的可视容器已回收。Godbert 的普通表在默认状态下也直接暴露整张 sheet 作为数据源。 [Godbert 行集合](https://github.com/xivapi/SaintCoinach/blob/0b22b78f97951bb66bfa78fb561aa4c7bf7af7cd/Godbert/Controls/RawDataItemsSource.cs) · [本地表读取](../src/FFXIVPatchParser/LocalGameSource.cs) · [可见行关联](../src/FFXIVPatchParser.Desktop/SqPackBrowser.Relations.cs)

## 从 EXL 到 EXD

| 资源 | 内容 | 项目里的用法 |
| --- | --- | --- |
| `exd/root.exl` | 表名目录，记录表名及其 ID | 通过 `game.Excel.SheetNames` 枚举，包括 `custom/` 等子目录下的表。 [Lumina ExcelModule](https://github.com/NotAdam/Lumina/blob/8802d66a3cb3032be2fcf998bb10e864221bdb13/src/Lumina/Excel/ExcelModule.cs) |
| `exd/<表>.exh` | 列定义、数据页、语言、表类型（Variant）、声明行数 | 每个列定义含原始类型和字节偏移。列编号取定义在数组中的顺序，从 `0` 起算。 [EXH 读取](https://github.com/NotAdam/Lumina/blob/8802d66a3cb3032be2fcf998bb10e864221bdb13/src/Lumina/Data/Files/Excel/ExcelHeaderFile.cs) |
| `exd/<表>_<StartId>[_chs].exd` | 对应数据页的行索引和行数据 | 按 EXH 的 `DataPages` 找每页的 `StartId`，用列类型和偏移解码值。 [本地表格读取](../src/FFXIVPatchParser/LocalGameSource.cs) |

语言按表选择。EXH 声明 `ChineseSimplified` 时读取 `_chs.exd`，否则有 `None` 就读取无语言后缀的 `.exd`。两种语言均缺失时，快照将表记为 `skipped-language`，本地浏览报告该表不支持。导出器逐页读取 EXH 声明的资源以检查存在性并取哈希，本地浏览首次打开该表时逐页检查。排查缺行时先核对语言和页清单，区分空表与资源缺页。 [快照导出器](../src/FFXIVPatchParser/SnapshotExporter.cs) · [本地表格读取](../src/FFXIVPatchParser/LocalGameSource.cs)

| EXH Variant | Lumina 接口 | 记录标识 |
| --- | --- | --- |
| `Default` | `GetSheet<RawRow>(language, name)` | `(RowId, null)` |
| `Subrows` | `GetSubrowSheet<RawSubrow>(language, name)` | `(RowId, SubrowId)`，一个父行可以含多条记录 |

两种读取接口都用 `ReadColumn` 按列编号读值。子行读取时，项目从 `RowOffset - 2` 取 EXD 存储的 `UInt16` 子行 ID。枚举索引描述遍历位置，CSV 和快照对齐使用实际 ID。快照的 `rowCount` 统计父行，`recordCount` 统计导出的每条记录。 [快照导出器](../src/FFXIVPatchParser/SnapshotExporter.cs) · [本地按行读取](../src/FFXIVPatchParser/LocalGameSource.Tables.cs)

## 字段名与类型的来源

| 需要确认的信息 | 使用的证据 |
| --- | --- |
| 字节如何解码 | 该构建的 EXH 提供类型、顺序和偏移。`PackedBool` 还带位号，同一字节可存多个布尔列。 |
| 列叫什么 | 同构建的 CHS CSV 表头可提供 `Name`、`Icon` 等名称。未验证的 Raw 列用 `Column0`、`Column1` 等显示。 |
| 数值指向哪里 | CSV 中的 `Image`、目标表名，或经核对的 SaintCoinach Definitions 转换规则，提供图标与引用语义。 |

比较两个构建的原始类型和字节偏移时，各取一份对应构建的 SqPack 或 Raw schema。CSV 的类型行可能写 `Image` 或目标表名，读取物理类型时回到 EXH。匹配 CSV 与外部定义的检查见 [表格 Diff 与关联](table-diff.md#关联字段怎样验证)。 [原始列模型](../src/FFXIVPatchParser/TableDiff.cs) · [关联解析器](../src/FFXIVPatchParser/RelationResolver.cs)

### 阵营与敌对关系

国服 7.59 与 8.0 Benchmark 的 [Battalion](../src/FFXIVPatchParser/Definitions/Battalion.json) 均为 15 行、15 个 `Bool` 列，列偏移 0–14。按本方有效阵营选行，按目标有效阵营选列。`IsHostileTo[n]` 表示本方是否视阵营 n 为敌对。两版 225 个值逐一核对相同。[客户端读表位置与适用范围](benchmark-evercold-action-mechanics.md#骑士的目标分派)

[TerritoryType](../src/FFXIVPatchParser/Definitions/TerritoryType.json) 第 2 列 `BattalionMode` 在两版均为 `UInt8`、偏移 `+0x2E`。[BNpcBase](../src/FFXIVPatchParser/Definitions/BNpcBase.json) 第 1 列 `Battalion` 同为 `UInt8`，偏移从国服的 `+0x18` 变为 Benchmark 的 `+0x1A`。这两张表的完整列布局不同，国服内置定义只匹配国服的布局。

### 参考工具从哪里读起

- **SaintCoinach** 按 EXH 中的类型和偏移读原值。`RelationalColumn` 用列索引在对应表的 Definitions JSON 里找字段名和 `converter`。 [原始列](https://github.com/xivapi/SaintCoinach/blob/0b22b78f97951bb66bfa78fb561aa4c7bf7af7cd/SaintCoinach/Ex/Column.cs) · [关系列](https://github.com/xivapi/SaintCoinach/blob/0b22b78f97951bb66bfa78fb561aa4c7bf7af7cd/SaintCoinach/Ex/Relational/RelationalColumn.cs)
- **Alpha** 把 Lumina Raw 读取与外部定义结合。核对的版本从 SaintCoinach `master` 或 EXDSchema `schemas/latest` 取定义。分析国服旧构建时，要另外对照该构建的列布局。 [SaintCoinachResolver](https://github.com/NotNite/Alpha/blob/d09167974abe2e5c1274cff8f022ca4037c8f59d/Alpha/Services/Excel/SaintCoinach/SaintCoinachResolver.cs) · [EXDSchemaResolver](https://github.com/NotNite/Alpha/blob/d09167974abe2e5c1274cff8f022ca4037c8f59d/Alpha/Services/Excel/ExdSchema/ExdSchemaResolver.cs)
- **HaselDebug** 使用 Lumina.Excel 的生成类型或插件自己的实验表类型。`ExcelTable` 通过公开属性显示字段，`RowRef` 类型提供引用目标。找不到可用的生成类型时，Raw 分支按列号显示 `RawRow`。 [ExcelTab](https://github.com/Haselnussbomber/HaselDebug/blob/6dd2f0a12dccf3f496c69d9ad96fbc89644f6178/HaselDebug/Tabs/Excel/ExcelTab.cs) · [ExcelTable](https://github.com/Haselnussbomber/HaselDebug/blob/6dd2f0a12dccf3f496c69d9ad96fbc89644f6178/HaselDebug/Tabs/Excel/ExcelTable.cs) · [ExcelSheetColumn](https://github.com/Haselnussbomber/HaselDebug/blob/6dd2f0a12dccf3f496c69d9ad96fbc89644f6178/HaselDebug/Tabs/Excel/ExcelSheetColumn.cs)

国服 7.58 的 `BNpcBase` 有 27 个 EXH 列。同构建 CSV 和 SaintCoinach 都为其中 14 列给出相同字段名。第 0 列是 `Behavior`，第 1 列是 `Battalion`。第 4 列 `Scale` 的 EXH 类型是 `Float32`，SaintCoinach 导出的类型名为 `single`。校验时需识别这个别名，其余 13 列仍显示 `ColumnN`。 [BNpcBase 定义](https://github.com/xivapi/SaintCoinach/blob/0b22b78f97951bb66bfa78fb561aa4c7bf7af7cd/SaintCoinach/Definitions/BNpcBase.json) · [字段校验](../src/FFXIVPatchParser/RelationResolver.cs)

同构建表的列数和编号对齐后，程序逐列校验类型。`ClassJob` 第 30 列在 EXH 中是字符串，CSV 却标为 `Item`，本地浏览只保留这一列的 Raw 名称。`Item` 和 `ENpcBase` 的模型字段则是 64 位打包值，CSV 用 `int64` 表示，EXH 用 `UInt64`。程序采用核对过的字段名，读取和显示仍保留 EXH 的原始类型。 [字段校验](../src/FFXIVPatchParser/RelationResolver.cs)

## Raw 快照如何保存数据

快照 v1 包含 `manifest.json`，以及每张表的 `sheets/<表>.schema.json` 和 `sheets/<表>.rows.jsonl.gz`。schema 记录语言、Variant、列编号、类型、偏移及来源 EXH/EXD 的 SHA256。行文件每行一条 JSON，字段为 `rowId`、`subrowId` 和按列顺序排列的 `values`。 [快照导出器](../src/FFXIVPatchParser/SnapshotExporter.cs) · [值序列化](../src/FFXIVPatchParser/SnapshotValue.cs)

| 值 | 快照表示 | 比较依据 |
| --- | --- | --- |
| SeString | `text` 保存可见文本，`raw` 保存原始 SeString 字节的 Base64 | `raw`。两个字符串可以显示相同文本，同时包含不同控制载荷。 |
| Float32 | `value` 供展示，`bits` 为八位十六进制 IEEE 754 位模式 | `bits`。可区分正负零、不同 NaN 位模式，并保留无穷。 |
| Int64、UInt64 | 十进制字符串 | 完整字符串。JavaScript `Number` 对大整数会舍入。 |
| 其他整数、布尔 | JSON 数字或布尔值 | 对应类型的原值。 |

`manifest.json` 记录构建号、Lumina 版本、各表状态、行数、压缩行文件 SHA256 和 Excel pack 指纹。导出前后检查 `0a*.win32.*` 的相对路径、长度和 SHA256。输入变化或表读取错误时 `complete` 为 `false`。主动筛表和语言跳过单独记在清单里，核对覆盖范围时同时查看表计数和状态。 [快照导出器](../src/FFXIVPatchParser/SnapshotExporter.cs) · [快照读取器](../src/FFXIVPatchParser/TableSources.cs)

## 基准样本

CHS 7.58，构建 `2026.11.03.0000.0000`。项目全量导出 7,912 张表，共 1,801,427 条记录。语言分布为 7,126 张 CHS 表、786 张无语言表。表类型分布为 7,780 张普通表、132 张子行表。该样本有 21 张空表、24 张超过 100 列的表，最宽的 `CharaMakeType` 有 3,536 列。此次导出错误和语言跳过均为 0。 [快照验证器](../scripts/Verify-Snapshot.py) · [CHS 7.58 提交](https://github.com/InfSein/ffxiv-datamining-mixed/commit/9e2c05c0ed8205d5397031152f62a34900355de4)

| 同构建 CSV 抽查 | 记录数 | 列数 | 结果 |
| --- | ---: | ---: | --- |
| `Stain` | 129 | 9 | 全表单元格一致 |
| `ClassJob` | 46 | 51 | 全表单元格一致 |
| `GilShopItem` | 16,157 | 10 | 全表单元格和子行 ID 一致 |

复验时按列编号和完整行键对齐这三张表。CSV 的字符串检查以显示文本为准，SeString 字节和浮点位模式可用快照自测复验。导出命令、全量校验及记录方式见 [验证与复现](verification.md)。 [快照验证器](../scripts/Verify-Snapshot.py) · [快照自测](../src/FFXIVPatchParser/SnapshotTests.cs)

## 从本地资源核对文本指令

国服 7.58，构建 `2026.11.03.0000.0000`。在 SqPack 的 `AllTextCommand` 中筛选 `/petsize`，可以找到 `TextCommand` 第 34 行。研究表按帮助的段落显示「参数词条」，每组一行。通用参数与 `TextCommandParam` 核对，例如 `/partycmd` 的「加入 / add」和「移除 / kick」。召唤兽专名用本地 `Pet.Name` 核对，尺寸继续使用通用词表。展开该单元格可查看两组完整内容。[读取实现](../src/FFXIVPatchParser/LocalGameSource.CommandResearch.cs) · [TextCommand 定义](../src/FFXIVPatchParser/Definitions/TextCommand.json)

含双斜线形式的行归入「开发者指令」。`AllTextCommand` 共 542 行，包括原生表的 `//setGearset`、`//eventReset`，以及从客户端补入的 `//gm`。设置键已移除。国服 7.15 的 `//gm` 字符串位于 `0x1F7BE20`，由 `0x8753E5` 引用，7.58 则为 `0x2199650` 和 `0x911E05`。两版都在指令初始化函数中把该拼写注册到字符串映射。[FFXIVClientStructs 调试指令接口](https://ffxiv.wildwolf.dev/api/FFXIVClientStructs.FFXIV.Component.Shell.ShellCommands.html)

7.58 注册对象的虚表位于 `0x219AC40`，首级分派入口为 `0x936530`。沿控制流查找比较第一个子命令的调用，排除后续参数和输出文本后，318 处比较对应 315 个不同拼写。其中 30 个也见于 Sapphire 文档。程序按 EXE 指纹载入这些词条，归到 `//gm` 行的「参数词条」列。核对范围是客户端的一级分支，国服服务端实际支持的命令及参数层级仍待验证。[Sapphire GM 指令](https://sapphire.xiv.dev/commands/gm-commands) · [7.58 子命令目录](../src/FFXIVPatchParser/Definitions/DeveloperCommands.Cn758.json)

### 定位文本指令表的初始化

国服 7.58 同一个程序内有三份以零结尾的 ASCII 字符串 `TextCommand`。在 IDA 的 Strings 视图查找此名，选取与 `TextCommandParam` 交叉引用到同一个函数的那份。本机两份字符串的 RVA 分别为 `0x2199398`、`0x21993B8`，引用点分别为 `0x90F337`、`0x90F3CD`，根据 PE 异常目录，二者均在起点为 `0x90F1E0` 的函数范围内。

在该函数中，RVA `0x90F3B8` 的调用传入列号 5 和 8。目标函数 `0xD9840` 把表名写到对象的 `+0x1E0`，把这两个列号分别写到 `+0x248`、`+0x249`。这三个字段与上游的 `CommandSheetName`、`CommandColumn`、`AliasColumn` 一致，也和国服 EXH 的指令、地区别名列一致。另一处 `0x92D753` 的引用使用行号和列号 7 查询帮助。这些地址均为该构建的 RVA。上游给出的 `EvaluateTextCommand` 调用点签名在此构建命中数为零，跨版本定位应重新核对两条表名引用和列号。[上游 ShellCommandModule](https://github.com/aers/FFXIVClientStructs/blob/a318c0b058f99585f2a4a559dfb7ef7e01bacb92/FFXIVClientStructs/FFXIV/Component/Shell/ShellCommandModule.cs)

### 召唤兽尺寸的两组参数

7.58 客户端在 `0x9118EC` 注册 `TextCommand` 第 34 行，处理对象虚表为 `0x219DA58`，执行函数为 `0x925E80`。`0x925F3F` 的分派只接受 `Pet` 行号 10、14、30、31、32、46，分别对应亚灵神巴哈姆特、亚灵神不死鸟、红宝石伊弗利特、黄宝石泰坦、绿宝石迦楼罗、烈日巴哈姆特。「全部」使用 `TextCommandParam` 70/71。`0x925FDE` 把第二个参数的行号归到 428/429、430/431、432/433 三组，分别对应小、中、大。省略尺寸会循环切换单个召唤兽的尺寸，选择「全部」时需要指定尺寸。[官方英文指令说明](https://na.finalfantasyxiv.com/lodestone/playguide/db/text_command/ded8f6e43d6/) · [Pet 表定义](../src/FFXIVPatchParser/Definitions/Pet.json)

六个允许的 `Pet` 行号由 EXE 的分支限定，显示名称在 `Pet` 第 0 列。7.15 的执行入口 `0x880A70` 在 `0x880B2F` 对同一组行号分派，两版的配置索引相差 3。`SolBahamutSize` 在两版 `.rdata` 中分别位于 `0x1EFF458`、`0x211D548`，是烈日巴哈姆特的尺寸设置键。比较新旧客户端时，可以用新增设置键发现候选，再沿第 34 行的执行函数核对支持的 `Pet` 行号及本地化名称。7.0 Benchmark 的结论仍需对应样本复验。[Dalamud 配置项定义](https://dalamud.dev/api/Dalamud.Game.Config/Enums/UiConfigOption/#solbahamutsize)

国服 7.59（构建 `2026.11.25.0000.0000`，简中）逐行读取 Pet、TextCommandParam，并核对同构建 EXE 的间接跳转表。下表给出首选 VA，镜像基址为 `0x140000000`。中文词条按表名和行号定位。配置键栏是 EXE 内以零结尾的英文字符串，引用栏是装入该字符串地址的指令。

| 名称 | Pet 行号 | 配置键 | 配置键 VA | 引用 VA | 选择配置项的分支 VA |
| --- | ---: | --- | --- | --- | --- |
| 亚灵神巴哈姆特 | 10 | BahamutSize | 14211C360 | 14009D5FD | 140924EB9 |
| 亚灵神不死鸟 | 14 | PhoenixSize | 14211C390 | 14009D7F9 | 140924EC0 |
| 红宝石伊弗利特 | 30 | IfritSize | 14211C3C8 | 14009DAFF | 140924EC7 |
| 黄宝石泰坦 | 31 | TitanSize | 14211C3B0 | 14009D9FD | 140924ECE |
| 绿宝石迦楼罗 | 32 | GarudaSize | 14211C3A0 | 14009D8FB | 140924ED5 |
| 烈日巴哈姆特 | 46 | SolBahamutSize | 14211C3F8 | 14009DCFB | 140924EDC |

| 尺寸指令参数 | TextCommandParam 英文 / 简中行号 | 7.59 首选 VA | 对应行为 |
| --- | --- | --- | --- |
| 全部 | 70 / 71 | 140924E6D | 校验解析结果为 70，在 140924E7F 调用虚表 +0x18 的批量处理方法 |
| 大 | 432 / 433 | 140924F5B | 写入尺寸枚举 2 |
| 中 | 430 / 431 | 140924F63 | 写入尺寸枚举 1 |
| 小 | 428 / 429 | 140924F6B | 写入尺寸枚举 0 |

迁移时先扫描人工目录中 `TextCommand.PetSize.Execute` 的入口签名。在 7.58 和 7.59 的可执行节各唯一命中一次，对应 VA 为 `140925E80`、`140924DD0`。7.59 的入口指针存放在 `14219C3A0`，注册 TextCommand 34 的指令在 `14091083C`。由执行入口找到 `140924E8F` 的两级跳转表，按 Pet 行号读取索引，再跟到配置项和 `140924EEC` 的查询调用。尺寸参数分派的局部字节在当前构建出现两次，须结合函数边界确认。复核新构建时，分别检查配置键引用、指令注册行与分派表，重新读取键名、行号和枚举值。[人工函数目录](../src/FFXIVPatchParser/Definitions/ClientFunctions.Cn759.json)

## ActionSetting 的技能引用

国服 7.59 与 8.0 benchmark 的无语言表 `ActionSetting` 各有 36 行。两版 EXH 均将第 0、1 列定义为偏移 0、4 的 Int32。导出同构建的 ActionSetting、Action 和 ReplaceAction 后，将前两列分别连接 Action 行号，再以有序技能对核对 ReplaceAction 的 Action 和各候选替换技能。

国服 7.59 有 33 对非零值，全部命中同构建的 Action 行和 ReplaceAction 有序对，包括「跳跃 → 幻象冲」（92 → 7399）和「大宇宙 → 小宇宙」（25874 → 25875）。8.0 Benchmark 有 35 对非零值，全部命中 Action 行，其中 33 对也命中 ReplaceAction。[ActionSetting 定义](../src/FFXIVPatchParser/Definitions/ActionSetting.json)将前两列分别命名为 Action、ReplaceAction，均链接到 Action。

另两对由[采集事件专用逻辑](benchmark-evercold-action-helpers.md#采集与理智同兴)处理。第 34 行是采矿工的「石工之理 → 理智同兴」（232 → 26521），第 35 行是园艺工的「农夫之智 → 理智同兴」（215 → 26522）。两行在 7.59 的前两列都为零。8.0 Benchmark 要求进入对应采集点、学会特性 242 或 243、拥有状态 2765，并且原技能的设置记录允许替换。目标编号写在两个事件处理函数中。表中有序对与程序分支吻合，尚未发现这两个分支直接读取 ActionSetting 第 1 列。

### 替换开关与替换后的计时

8.0 Benchmark 的 `exd/root.exl` 中，ActionSetting 表号为 1204。设置模块在 `0x873B20` 经 `0x8AF5B0` 取行数，随后经 `0x8AF570` 从第 1 行开始读取。它按原技能编号建立设置记录，也用替换技能编号建立反向索引。两版 EXH 均为 12 字节定长区，后五列的布局和用途如下。

| 列 | EXH 位置 | 字段 | 设置记录中的用途 |
| ---: | --- | --- | --- |
| 2 | +9 位 0 | `SupportsReplacement` | 写入 +0，控制是否允许启用替换。 |
| 3 | +9 位 1 | `ReplacementEnabledByDefault` | 第 2、3 列同时为真时，+1 默认开启。 |
| 4 | +9 位 2 | `SupportsReplacementDelay` | 写入 +2，控制是否允许启用替换后的计时。 |
| 5 | +9 位 3 | `ReplacementDelayEnabledByDefault` | 第 4、5 列同时为真时，+3 默认开启。 |
| 6 | +8，UInt8 | `ReplacementDelay100ms` | 乘 100 转为毫秒，写入 +0x0C 的 16 位整数。 |

按 `0x873C2C–0x873C84` 可复核以上位掩码和乘数。读取已保存的两项设置时，`0x874134` 和 `0x874178` 仍分别检查第 2、4 列对应的开关，再更新 +1、+3。因此，采集的第 34、35 行默认启用替换、禁用附加计时。即使第 6 列为 10，也不能据此给这两招加 1 秒。

通用替换规则在 `0xC3C7FF` 按技能查找设置，只有 +3 已开启才读取 +0x0C。`0xC3BFD0` 在技能编号改变时优先采用量谱给出的非零时长，再考虑规则时长。客户端先检查是否可跳过计时及目标技能是否正在恢复充能，随后才可能调用 `0x970430` 写入计时组。技能编号在本轮更新中就会切换。该时长不能当作技能的常规复唱时间。

## ClassJobActionUI 的技能与分组

国服 7.59 和 8.0 Benchmark 的无语言子行表 [ClassJobActionUI](../src/FFXIVPatchParser/Definitions/ClassJobActionUI.json) 共用七列布局。分别导出两版的 EXH 和子行，用同一构建的 Action、CraftAction 和简体中文 [ClassJobActionUICategory](../src/FFXIVPatchParser/Definitions/ClassJobActionUICategory.json) 逐行查找。下表列号从 0 开始，名称为项目根据样本标注的字段名。

| 列 | 类型与偏移 | 字段 | 核对结果 |
| --- | --- | --- | --- |
| 0 | UInt32 +0 | Action | 两版分别有 1,321 和 1,610 条子行。非零编号中分别有 1,008 和 1,326 条指向 Action，232 和 240 条指向 CraftAction，均只命中一张表。 |
| 1 | UInt8 +10 | GroupOrder | 两版各 43 行非零。召唤师按召唤阶段分别从 1 排起，暂按组内显示次序理解，不能由此推断施放顺序。 |
| 2 | UInt8 +11 | CategoryOrder | 仅在部分生产、采集分类内非零。同一分类中可以重复。 |
| 3 | UInt32 +4 | ActionGroupRoot | 分别有 210 和 372 条非零引用，指向 93 和 168 个分组的代表技能。每组恰有一条记录指向自身。 |
| 4 | UInt16 +8 | ComboPosition | 技能列表中的连段位置码。例如技能 9、15、21 分别为 100、110、111。多个技能可以处于同一位置。 |
| 5 | PackedBool0 +13 | IsFormAction | 两版均只有拳术师、武僧的 13 项身形战技为真，对应位置码 1、2、3。 |
| 6 | UInt8 +12 | ClassJobActionUICategory | 分类 10～12 对应采矿工、园艺工，13～17 对应捕鱼人，18～21 对应生产职业。例如子行 8.0 的技能 100001 指向 CraftAction，分类 18 为「制作」。 |

### 用组根还原特性升级

国服 7.59 简中基线的 93 组中，**117 个非根成员全部对应特性升级**，共涉及 94 个不同特性。先对照 [ReplaceAction](../src/FFXIVPatchParser/Definitions/ReplaceAction.json) 和职业回调找出特性，再核对 `Action.ClassJobLevel` 和 `Trait.Level`（第 12 列与第 5 列）。每项成员的习得等级都高于根技能，且与相应特性同级。同组成员之间没有同级项。13 个高阶技能的编号小于根技能，按数字大小判断会把升级方向弄反。

| 核对方式 | 成员数 | 例子 |
| --- | ---: | --- |
| 类型 3，按特性直接替换 | 85 | 战士 49 → 3549，特性 265。51 → 3550，特性 266 |
| 类型 1，进入组根的职业回调 | 23 | 白魔 119 的五个升级目标分别查 179、181、182、308、487 |
| 采集职业的特性判断 | 2 | 4073 → 272 查 333，4087 → 273 查 336 |
| 武僧必杀技与贤者均衡注药 | 5 | 武僧从组合结果分支查 512、513、577。贤者均衡开启时，检查 374、376 升级 24293 |
| 贤者均衡预后 | 1 | 第 19 组第 2 子行按均衡和技能可用性选择 24292 或 37034。两行的附加条件均指向 637，均衡预后精通 |
| 机工召唤物攻击 | 1 | 特性 294 升级召唤物及指令。对照 7415、16502 的技能说明，实际攻击分别为 7416、16503 |

同一基线中，筛选替换表里类型非零且源、目标都在职业目录中有 Action 记录的分支。85 条类型 3 分支全部同根，其余 148 条都没有共用非零根。由此，在缺少替换表时，可以优先按「根技能是基础档，同根成员随特性升档」还原技能组。实际热键、回调入口与组根可以不同，如均衡注药的组根 24293 由注药入口 24283 选出。

### 联合检查连段位置

按职业和 `ComboPosition` 对齐同一段，按 `ActionGroupRoot` 识别同一招的各档。国服 7.59 按 Action 编号去重后，有 48 个位置码非零的动作在第 36 列 `ActionCombo` 填有前技。100 接 110、110 接 111 各 14 项，另有 2 项从 110 直接接 112。战士 42、45 都接 37，忍者 2255、3563 都接 2242。因此 111 与 112 可以并列，不能把位置码递增当成连续出招的证明。特殊放行、额外前技和临时替换还要查[量谱及连击回调](benchmark-evercold-replacements.md)。

### 8.0 Benchmark 的目录增量

保留真实子行号，用「职业号、技能号」匹配两版目录。226 条保留记录的子行号变化。按非零根编号跨基础职业和特职合并，原有 93 组成员不变。新增 350 条非零技能记录，去重得到 331 个编号，均无 7.59 名称。其中 292 个原本是空行，另有 7 个 Action、32 个 CraftAction 在旧表缺行。新增涉及战斗职业的 315 条记录中，有 162 个技能组成 75 个新组，41 个技能有连段位置，其中 11 个未填组根。另有生产 32 条、采集 3 条，均无组根和位置码。

对照[职业回调](benchmark-evercold-replacements.md)，87 个非根成员中有 17 个能直接核对到新版特性。骑士 685 对应 4 招，白魔 695、698、701、704 对应 4 招，龙骑 715、719 对应 2 招，诗人 728、735 对应 3 招，忍者 777、780 对应 4 招。龙骑的坠星冲候选 45243 自身的位置码为 0，按特性 719 的起手分支放在 45244、45245、45246、45248 之前，后四招的位置码仍为 200、210、211、212。

| 职业 | 新增记录 | 升级组 | 非零位置码 |
| --- | ---: | ---: | ---: |
| 骑士 | 49 | 10 | 11 |
| 战士 | 34 | 9 | 4 |
| 龙骑士 | 39 | 9 | 12 |
| 吟游诗人 | 37 | 7 | 6 |
| 白魔法师 | 36 | 10 | 2 |
| 黑魔法师 | 39 | 10 | 0 |
| 学者 | 42 | 11 | 2 |
| 忍者 | 39 | 9 | 4 |

战士 `21.32` 的 45320 指向自身，成员 45326 在 `21.38`。紧邻的 `21.33–21.36` 分别指向 45314、45317、45315、45316。黑魔 `25.45`、`25.46` 的成员反而排在根技能 50497、50498 之前。忍者 47332、47364 同根且位置同为 111，优先按同一个第三段的两档推测。白魔 45163 虽无组根，位置 110 与高阶主攻 45158 的 100 对应，回调也确认上一招为 45158 时可以接 45163。
