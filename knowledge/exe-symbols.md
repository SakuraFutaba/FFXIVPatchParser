# 客户端符号迁移与重定位

国服 7.59 与国际服 7.58h 的版本字符串均为 `2026.11.25.0000.0000`，但函数和数据地址不同。迁移时先在国际服 EXE 中核对上游坐标，再从国服 EXE 中定位。以 `ActionManager.GetActionRange` 为例，国际服 RVA 为 `0x8DDE40`，国服 7.59 为 `0x8DACD0`。

- 名称来源是 FFXIVClientStructs 的固定提交 `bb140c7624b0ef3ab97ae5ab2359ff4f5f274a22`。[ida/data.yml](https://github.com/Dalamud-DailyRoutines/FFXIVClientStructs/blob/bb140c7624b0ef3ab97ae5ab2359ff4f5f274a22/ida/data.yml)
- 国际服样本的 SHA-256 为 `7CD1FED8AC63EEF70C9E1B0F112527D05CEAE39A5DAD747FE1112C98A44E9BE6`。[国际服 7.58h 存档](https://github.com/decorwdyun/FFXIV-EntryPoint-Archive/blob/541bb14a0f7f2e6a2a30ce419e7e64c4a922eb92/Global/ffxiv_dx11_GLOBAL_7.58h.exe)
- 国服 7.59 样本的 SHA-256 为 `15A24E8E26491B0CD0CB210897B8CC3540B786CF9D982E4102F6681FEFDB3FB4`。桌面版按 SHA-256 选取对应目录。

## 匹配与复核

国服 7.59 的 benchmark 准备基线包含 2,659 条 FFCS 签名定义，项目证据目录另有 14,139 个地址、21,302 个经过基线回扫的签名描述。215 个本轮人工目录函数中，160 个已有可独立定位的入口或引用点签名，另外 55 个均保存了完整归一化函数指纹和静态引用，集中在职业量谱的初始化、计时器和状态更新等重复实现。相同字节的短函数可由上下已确认的入口、虚表槽与调用点共同区分。仅靠旧地址次序的候选保留待复核。

用国服 7.58 归档 EXE 执行 `symbols-repair` 回归，合并目标构建已有名称后，215 个函数均有目标地址。召唤兽尺寸命令回到 RVA `0x925E80`，六种配置键的代码签名均还原到对应配置字符串，其中烈日巴哈姆特回到 `0x211D548`。8.0 benchmark 的实际命中率须用它自己的 EXE 测量。[7.59 证据目录](../src/FFXIVPatchParser/Definitions/ClientSymbols.15A24E8E26491B0CD0CB210897B8CC3540B786CF9D982E4102F6681FEFDB3FB4.json.gz) · [修复实现](../src/FFXIVPatchParser/ClientFunctionIndex.SymbolEvidence.cs)

1. 先匹配两份 EXE 中各自通过 FFCS 签名或人工核对确认的同名入口。函数体指纹保留指令、内部跳转和长度，屏蔽 RIP 相对数据地址及外部跳转位移。目录入口之外，也检查已知调用或虚表所指向、没有展开记录的短函数。
2. 根据已匹配函数的交叉引用、已核实虚表的槽位置扩展匹配。比较相邻锚点的顺序和偏移时，还需要函数体、引用或虚表槽结构吻合。跨构建均唯一指向相应符号的调用点签名也可作为证据。
3. 每轮将新增匹配用作下一轮锚点。同一地址的别名一并保留，有冲突或证据不足的候选留在「需复核」。44 条仅声明槽号的抽象虚方法没有来源实体地址。

国服 7.59 定位了 15,115 条来源记录中的 14,000 条。补查在来源和目标两端都唯一的函数入口前缀及同名节中的常量字节后，新定位 162 条，既有地址均一致。符号列表会合并同名同址的重复记录。证据库覆盖 13,621 个地址，其中有 21,212 条可用原始字节反查的签名和 529,598 处静态引用。这里的引用包括可识别的直接调用、跳转、RIP 相对访问和 PE 重定位指针。

抽查第三轮结果时，直接读取两份 EXE 的虚表，两边 2,336 张可比表的 30,381 个已知函数槽均吻合。另外使用 Capstone 比较 222 对含可读字符串引用的函数，221 对字符串集合相同，另一对 `Framework.GetBuildRevision` 分别引用各自构建的版本文本。

## 后续构建

打开已连接游戏目录中的较新客户端 EXE 时，桌面版会在后台从国服 7.59 基线重新定位，并按新 EXE 的 SHA-256 保存结果。可组合筛选来源、符号类型和「需复核」。最新版的独立 FFCS 签名可以和基线的入口签名、对应调用点、函数体指纹、邻接偏移和虚表槽互相佐证。

用 7.59 基线对国服 7.58 执行重定位，得到 13,509 条结果。抽查 `GetActionRange`、`GetMaxCharges` 和 `ActionManager.Instance`，分别命中 RVA `0x8DBD80`、`0x8F2F70` 和 `0x28BBEC0`。

命令行可显式迁移或重定位任意样本。省略输出文件时，结果写入 `tmp/client-symbols/`，桌面版下次打开对应 EXE 时会读取。输出支持 JSON 或 gzip 压缩的 JSON。

```powershell
python scripts/Export-ClientStructsData.py data.yml entries.json --commit bb140c7624b0ef3ab97ae5ab2359ff4f5f274a22
dotnet FFXIVPatchParser.dll symbols-transfer global.exe entries.json cn759.exe
dotnet FFXIVPatchParser.dll symbols-repair baseline.json.gz new.exe
```

## C++ 类型与常量

「类型」目录使用 FFCS 提交 `6ca4097df6c3934749ff6f143f780a4ca23eb545` 的布局，共 3,199 个结构体、34 个联合体和 402 个枚举。导出时关联同一提交的 C# 文档。布局视图用偏移、字节数、数组长度、位域或虚表槽说明缺少上游文档的成员。[FFCS 布局](https://github.com/Dalamud-DailyRoutines/FFXIVClientStructs/blob/6ca4097df6c3934749ff6f143f780a4ca23eb545/ida/ffxiv_structs.yml) · [布局导出器](../scripts/Export-ClientStructsLayouts.py)

FFCS 从 `ffxiv_structs.yml` 导入客户端类型，从 `ffxiv_exdgetters.py` 导入 Excel 表类型。后者读取本地 `root.exl` 和各表 EXH，生成 `Component::Exd::SheetsEnum` 及 `Component::Exd::Sheets::<表名>`。项目使用当前连接的 SqPack 生成完整固定区，包含实际大小、列偏移、打包位和未覆盖的字节。字段名取布局校验通过的本项目定义或当前表源已绑定的定义，其余列保留 `ColumnN`。国服与国际服即使列数相同，也可能有不同的列顺序。类型目录和伪代码跳转使用当前数据源的同一份布局。[FFCS Excel 生成入口](https://github.com/Dalamud-DailyRoutines/FFXIVClientStructs/blob/6ca4097df6c3934749ff6f143f780a4ca23eb545/ida/ffxiv_exdgetters.py#L511) · [本地 Excel 类型生成](../src/FFXIVPatchParser/ClientExcelSheetStructs.cs)

国服简体中文 7.59 构建 `2026.11.25.0000.0000` 读出 7,912 份表行布局，`root.exl` 中有 1,198 个非负表号。Action 有 71 列，固定区 64 字节，包括同一字节内的多个布尔位。生成后逐表检查字段和填充从偏移 0 覆盖到固定区末尾。

汇编标量读取和 C++ 浮点字面量按精度比对数学常量的 IEEE 754 位模式。国服 7.59 的 `0x1408DAC89` 用 `movss` 读到 `0x4016CBE4`，按单精度显示 `2.3561945 · 3π/4（135°）`。切换数字显示格式时仍保留注解。[常量映射](../src/FFXIVPatchParser/ClientFloatingConstants.cs)

## .rdata 字符串

EXE 视图按 NUL 终止符拆分可读 ASCII 和有效 UTF-8 文本，遵循已知符号和重定位项的边界。字符串后的短零段若恰好补齐到下一已识别对象的对齐边界，且其中没有已知符号、重定位或引用，就并入前一行的字节范围。文本仍在第一个 NUL 处结束，制表符和换行用转义显示。[C++ 字符串字面量](https://learn.microsoft.com/en-us/cpp/cpp/string-and-character-literals-cpp)

国服 7.59 中 `nvapi64.dll`（RVA `0x22D6260`）的终止符后还有四个补齐字节，整行由 12 字节扩为 16 字节，下一行从 `0x22D6270` 开始。`GamepadSettings` 后的零字节 `0x211C2D3` 被 `0xA4BB7` 引用，因此仍可作为独立一行定位。`MKDLORE.DAT`（RVA `0x2190F50`）前面紧接着无效 UTF-8 字节 `FF`，按编码边界起行。

已识别字符串的起始地址会生成 `a` 前缀的标签，例如 `aSolbahamutsize`。同名字符串用 RVA 后缀区分，已有符号名优先。IDA 也会在创建字符串字面量时根据内容生成这类名称，`ffxiv_idarename.py` 则处理 `data.yml` 中的符号并沿用分析数据库已有的命名。[IDA 字符串命名](https://hex-rays.com/blog/igors-tip-of-the-week-34-dummy-names) · [上游重命名脚本](https://github.com/Dalamud-DailyRoutines/FFXIVClientStructs/blob/main/ida/ffxiv_idarename.py)

### SeString 与二进制数据

SeString 可在 UTF-8 文本中夹带二进制宏。每个宏依次包含 `02`、宏编号、变长编码的载荷长度、指定长度的载荷与结束字节 `03`。整个字符串可由 `00` 结束。国服 7.59 的 `.rdata` RVA `0x2345704` 实际为 `02 03 02 00 00`。第三个字节 `02` 表示载荷长度 1，因此第五个字节的位置必须是 `03`。Lumina 能将样本 `02 19 02 02 03` 解成 `<bold(1)>`，在截图样本上枚举出无效载荷。邻近指令 `0x19B1D49` 和 `0x19B1D67` 分别取 `0x2345710` 和 `0x2345750` 的地址，并存入数量 6 与 8。现有证据支持按带计数的二进制数据阅读，具体结构字段仍待确认。[Dalamud 编码说明](https://dalamud.dev/plugin-development/sestring/)

本项目已用 Lumina 读取表格 SeString，技能详情也能按主题渲染 `UIColor`、换行和部分条件表达式。Dalamud 将解码、结合参数求值与 ImGui 绘制拆开。HaselDebug 同时展示宏文本、参数、载荷树和预览。Godbert 所用 SaintCoinach 的 `XivStringDecoder` 则将颜色、点击链接等标签解析为文本节点。[本项目技能文本读取](../src/FFXIVPatchParser/LocalGameSource.ActionDetails.cs) · [Dalamud 绘制接口](https://dalamud.dev/plugin-development/sestring/#rendering-sestrings-in-imgui) · [HaselDebug 预览实现](https://github.com/Haselnussbomber/HaselDebug/blob/6dd2f0a12dccf3f496c69d9ad96fbc89644f6178/HaselDebug/Windows/SeStringInspectorWindow.cs) · [SaintCoinach 解码器](https://github.com/xivapi/SaintCoinach/blob/0b22b78f97951bb66bfa78fb561aa4c7bf7af7cd/SaintCoinach/Text/XivStringDecoder.cs)

EXE 预览可以在调用参数类型或手动选择给出可信边界后校验宏帧，再并排显示渲染效果和原始字节，宏树同步高亮对应字段。颜色、图标和换行可沿用现有离线资源。依赖玩家、时间或运行时参数的表达式需要保留原宏，提供已知参数时再求值。当前依赖的 Lumina 7.7.2 中，`ReadOnlySeStringSpan.Validate()` 遍历成功后仍返回 `false`。预览前应检查长度、结束位置和枚举出的无效载荷，待依赖更新后再复验验证接口。[Lumina 7.7.2 验证与帧解析源码](https://github.com/NotAdam/Lumina/blob/8802d66a3cb3032be2fcf998bb10e864221bdb13/src/Lumina/Text/ReadOnly/ReadOnlySeStringSpan.cs)

## EXE 视图中的虚表和引用

命名虚表使用虚表颜色显示表头。槽行优先使用已命名目标和声明中的成员名，再用 `Class.vfN` 表示未知成员。次级表的槽归属写成 `Class___Base.vfN`。两种行都能双击跳到所指入口。主表长度优先采用构建对应的声明上限，并逐槽验证 PE 重定位、目标代码及相邻边界。推断长度同时检查新的命名或静态引用边界。次级表也可用已定位的基类主表校对。

国服 7.59 的 `JobQueueListData.VirtualTable` 从 RVA `0x2110240` 开始，含 3 槽，共 24 字节。三个槽依次指向 `0x5FD00`、`0x5FCD0` 和 `0x60050`，两个方法名可从主基类 `Task` 取得。行尾的「引用」按目标地址统计直接调用、RIP 相对访问和 DIR64 指针，点击可查看来源。直接分支单列为「跳转」。未识别类型的原始数据行合计其地址范围内的静态引用。

同址名称优先显示 FFCS 签名解析出的符号，其他名称保留在定位证据。数据指针命中已识别字符串的起点时直接显示该字符串。例如 RVA `0x28A6A70` 指向 `0x2140E08`，内容为 `shader/sm5/shpk/bguvscroll.shpk`。

## 上游 IDA 脚本如何使用这些证据

此处对照上游提交 `0900f9d23b1a8fd074cfbb90fbc9d16267e672e5`。其中跨客户端配置的目标为国服 7.58；更新配置引用本地生成的报告与缓存。标题为「国服 7.59」的提交修改了两个 C# 声明文件。核验国服 7.59 时仍应读取目标 EXE，将上游函数签名和声明与目标字节逐项配对。[跨客户端配置](https://github.com/Dalamud-DailyRoutines/FFXIVClientStructs/blob/0900f9d23b1a8fd074cfbb90fbc9d16267e672e5/ida/client-update.global-to-cn.json) · [国服更新配置](https://github.com/Dalamud-DailyRoutines/FFXIVClientStructs/blob/0900f9d23b1a8fd074cfbb90fbc9d16267e672e5/ida/client-update.cn.json) · [7.59 提交](https://github.com/Dalamud-DailyRoutines/FFXIVClientStructs/commit/6ca4097df6c3934749ff6f143f780a4ca23eb545)

- **虚表长度。** `ffxiv_idarename.py` 优先读取主虚表声明的 `size`，单位为槽。未填时从第二个槽开始每次前进八字节，遇到已有名称、非指针数据或槽地址自身有入引用时结束。上游先为所有虚表入口命名，以便相邻两张表都能被识别。次级虚表按对应基类的主虚表长度遍历。离线 PE 缺少 IDA 的类型和引用标记，只统计连续代码指针时，容易把紧邻的表连在一起。[虚表边界和重命名实现](https://github.com/Dalamud-DailyRoutines/FFXIVClientStructs/blob/0900f9d23b1a8fd074cfbb90fbc9d16267e672e5/ida/ffxiv_idarename.py)
- **槽位命名。** 主表入口取名 `vtbl_Class`，次级表为 `vtbl_Class___Base`。先处理基类，再按槽号继承名称，派生类的显式声明优先。没有声明的槽使用从零起算的 `vfN`。多个槽共用同一段机器码时，槽位所属的类和函数实际入口应分别记录；上游保留已命名的继承实现和 `_purecall`。[继承与槽命名](https://github.com/Dalamud-DailyRoutines/FFXIVClientStructs/blob/0900f9d23b1a8fd074cfbb90fbc9d16267e672e5/ida/ffxiv_idarename.py#L843-L942)
- **跨客户端匹配。** `ffxiv_crossclient.py` 以两端唯一的归一化函数体为锚点，归一化时保留函数内跳转，屏蔽影响跨构建比较的地址操作数。随后检查同一指令偏移的引用；重复函数体最多再做四轮引用图筛选。虚表匹配读取最多 64 个槽，需要至少两个不同的已定位目标函数、全部已知槽吻合、且候选唯一。64 只限制此次匹配的采样量。相同源地址出现相互冲突的映射时，脚本撤销该映射，写入冲突集合。[跨客户端匹配器](https://github.com/Dalamud-DailyRoutines/FFXIVClientStructs/blob/0900f9d23b1a8fd074cfbb90fbc9d16267e672e5/ida/ffxiv_crossclient.py)

### 脚本覆盖核对

`ffxiv_fullrun_ida.py` 依次执行符号重命名、EXD 表与读取函数导入、原生结构体和函数原型导入。最后为 IDA 数据库设置可选镜像基址名称，并安排各节重新分析。`ida_wrapper.py` 为这些步骤适配 IDA 的 API。下表按三个阶段及专项入口对照项目实现。[完整运行入口](https://github.com/Dalamud-DailyRoutines/FFXIVClientStructs/blob/0900f9d23b1a8fd074cfbb90fbc9d16267e672e5/ida/ffxiv_fullrun_ida.py#L9-L32)

| 上游脚本 | 本项目覆盖与待补项 |
| --- | --- |
| `ffxiv_idarename.py` | 已有函数、静态地址、虚表槽及其来源。离线视图会从字符串内容生成 `a…` 名称，上游重命名脚本主要消费 `data.yml` 及分析数据库已有名称。可继续核对别名冲突和共享虚函数槽，保留入口、槽位和继承关系各自的证据。 [重命名脚本](https://github.com/Dalamud-DailyRoutines/FFXIVClientStructs/blob/0900f9d23b1a8fd074cfbb90fbc9d16267e672e5/ida/ffxiv_idarename.py) |
| `ffxiv_exdgetters.py`、`luminapie/` | 已从本地 `root.exl` 和 EXH 生成表类型。`.text` 中的查行、查子行、按索引查行、获取表和计数入口也与表 ID 自动绑定，并标注内联表号。Getter 的返回类型需要核对，计数入口返回整数，行读取入口才适合声明为行指针。SqPack 读取由 Lumina 提供。上游默认拉取 `latest` 的 EXDSchema，跨地区绑定字段名时仍以目标 EXH 布局为依据。 [EXD 扫描与表号注释](https://github.com/Dalamud-DailyRoutines/FFXIVClientStructs/blob/0900f9d23b1a8fd074cfbb90fbc9d16267e672e5/ida/ffxiv_exdgetters.py#L484-L537) · [上游表定义来源](https://github.com/Dalamud-DailyRoutines/FFXIVClientStructs/blob/0900f9d23b1a8fd074cfbb90fbc9d16267e672e5/ida/luminapie/exdschema.py#L41-L75) |
| `ffxiv_structimporter.py` | 已有类型目录、成员偏移、函数原型和人工稿。Ghidra 导出器会在只读会话中导入被引用的结构体、枚举、函数原型和静态成员类型。按已匹配的虚表槽应用可确认的函数原型，保留重叠位域的原始值及指针层级。 [原生类型导入入口](https://github.com/Dalamud-DailyRoutines/FFXIVClientStructs/blob/0900f9d23b1a8fd074cfbb90fbc9d16267e672e5/ida/ffxiv_structimporter.py#L2326-L2418) · [本地 Ghidra 导出器](../src/FFXIVPatchParser/Decompiler/ExportFunction.java) |
| `ffxiv_crossclient.py`、`ffxiv_crossclient_ida.py` | 已有目标指纹、函数体和引用匹配、虚表槽迁移。上游还以独立声明签名复核已迁移的入口，发生地址冲突时撤回该候选。导入器会核对主基类、虚表函数指针原型和静态成员的指针层级。应分别记录同址别名与同名异址冲突。 [独立签名复核](https://github.com/Dalamud-DailyRoutines/FFXIVClientStructs/blob/0900f9d23b1a8fd074cfbb90fbc9d16267e672e5/ida/ffxiv_crossclient.py#L746-L792) · [原生类型配置](https://github.com/Dalamud-DailyRoutines/FFXIVClientStructs/blob/0900f9d23b1a8fd074cfbb90fbc9d16267e672e5/ida/ffxiv_crossclient_ida.py#L186-L412) |
| `ffxiv_client_update.py`、`ffxiv_client_update_apply.py` | 已能为新 EXE 重定位旧符号。尚未形成跨构建字段偏移、访问宽度和对象大小的自动复核。上游追踪 `this` 派生地址，对照同一方法里的字段读写，并用相同分配路径调用的构造函数核对对象大小。最大已访问偏移只给出大小下界。 [字段变化核对](https://github.com/Dalamud-DailyRoutines/FFXIVClientStructs/blob/0900f9d23b1a8fd074cfbb90fbc9d16267e672e5/ida/ffxiv_client_update.py#L384-L468) · [回写前的签名复扫](https://github.com/Dalamud-DailyRoutines/FFXIVClientStructs/blob/0900f9d23b1a8fd074cfbb90fbc9d16267e672e5/ida/ffxiv_client_update_apply.py#L60-L97) |
| `ffxiv_data_struct_matcher.py` | 检查 `data.yml` 实例地址和 FFCS 静态成员是否一致，并核验 `instance.pointer` 与 `static_member.is_pointer`。项目目前可定位实例槽，反编译定型时还需要验证它指向对象本身还是另一层指针。 [实例核对](https://github.com/Dalamud-DailyRoutines/FFXIVClientStructs/blob/0900f9d23b1a8fd074cfbb90fbc9d16267e672e5/ida/ffxiv_data_struct_matcher.py#L194-L212) |
| `ffxiv_addonmagic.py`、`ffxiv_extract_uld_names.py` | 已能解析和预览 ULD，并人工核对部分 Addon。还可从 `LoadUldResourceHandle` 调用、引用它的虚表槽及 RIP 相对字符串，批量建立 Addon 类与 ULD 路径的关系。旧脚本使用 6.1 的固定地址和槽号 43，所查 FFCS 布局为槽 46。每个构建需自行验证。 [Addon 发现](https://github.com/Dalamud-DailyRoutines/FFXIVClientStructs/blob/0900f9d23b1a8fd074cfbb90fbc9d16267e672e5/ida/ffxiv_addonmagic.py#L59-L106) · [ULD 路径提取](https://github.com/Dalamud-DailyRoutines/FFXIVClientStructs/blob/0900f9d23b1a8fd074cfbb90fbc9d16267e672e5/ida/ffxiv_extract_uld_names.py#L39-L74) |
| `ffxiv_luafuncs_ida.py` | 尚无对应的自动发现。从 `SetStringField` 和 `SetFunctionField` 的公共调用者识别类注册函数，再用传入的方法名字串与回调地址给 Lua 绑定命名。 [Lua 绑定脚本](https://github.com/Dalamud-DailyRoutines/FFXIVClientStructs/blob/0900f9d23b1a8fd074cfbb90fbc9d16267e672e5/ida/ffxiv_luafuncs_ida.py#L49-L108) |
| `ffxiv_sigmaker.py`、`old/`、`classinformer*.csv` | `sigmaker` 属于停止维护的 IDA 辅助工具，本项目已有离线签名提取。旧脚本、地址表和历史 RTTI 导出可用于核对旧布局及继承线索。 [脚本目录与说明](https://github.com/Dalamud-DailyRoutines/FFXIVClientStructs/blob/0900f9d23b1a8fd074cfbb90fbc9d16267e672e5/ida/README.md) |
| `data-validator.js`、`data_schema.py`、`structs_schema.py`、`test_ffxiv_*.py` | 上游检查地址字段、指针标记、基类和虚表尺寸的格式，并用合成镜像和 IDA 替身覆盖迁移、继承与回写。项目的对应验收应仍在当前 PE 上验证命中字节、槽位和布局。 [数据校验](https://github.com/Dalamud-DailyRoutines/FFXIVClientStructs/blob/0900f9d23b1a8fd074cfbb90fbc9d16267e672e5/ida/data-validator.js) · [跨构建测试](https://github.com/Dalamud-DailyRoutines/FFXIVClientStructs/blob/0900f9d23b1a8fd074cfbb90fbc9d16267e672e5/ida/test_ffxiv_crossclient.py) |

在国服 7.59 的 `.text` 试扫上游 13 条 EXD getter 模式，再用同一客户端的 `root.exl` 核验表号，得到 993 个候选 RVA，涉及 789 张有表号的表。按入口类型分为查行 726、查子行 56、按索引查行 14、获取表 6、计数 191。另有 3 次字节命中的表号不在目录中。已人工定位的 Action `0x8329E0`、Trait `0x833AA0`、ReplaceAction `0x832CA0`、EventItem `0x834A70` 均命中。项目逐项核对表号、指令边界和可执行调用目标后接入这 993 个入口。Ghidra 12.2 的实测中，`GetActionCost` 自动生成了 `PrimaryCostType`、`StatusGainSelf` 和 `PrimaryCostValue` 成员访问，Action 计数入口返回整数。

### 国服 7.59 批量伪代码

在指纹为 `15A24E8E26491B0CD0CB210897B8CC3540B786CF9D982E4102F6681FEFDB3FB4` 的 EXE 上，Ghidra 12.2 生成了 1,387 个入口的 C++，覆盖人工目录的 214 个入口、ActionManager、22 张职业量谱虚表下的回调、职业技能替换和相关 HUD 入口。批量结果按 EXE 指纹加载。阅读器优先显示已有人工稿，其他入口使用对应的生成结果。逐条检查已有地址映射都落在可执行节。65 个入口只有入口级定位，其中包括展开成共享实现的包装函数。[批量反编译入口](../src/FFXIVPatchParser/ClientFunctionIndex.Decompiler.cs) · [内置伪代码读取](../src/FFXIVPatchParser/ClientFunctionIndex.DecompiledCatalog.cs)

对照上游声明补查时，50 个忍者 `JobHudNIN1` 方法名由同一 `jobhudnin1.uld` 路径和目标虚表核对为国服已有实现的别名。`JobGaugeManager.ChangeGauge` 也映射到已复核的国服 `InitializeForClassJob` 入口 `0x8FC4C0`，两项单例声明则按数据符号处理。共有 53 项初始未归位的声明成员得到分类。[职业量谱分派](job-gauge-dispatch.md)

另外从 1,283 个有 PE 重定位的虚表槽核对了 507 个原来未单列的机器码入口。符号目录保存槽号和共享关系，以及这批入口的 25,237 处静态引用、56 条在目标 EXE 中唯一命中的签名。重复的短实现可以用槽和引用继续区分。[符号证据生成](../src/FFXIVPatchParser/ClientFunctionIndex.SymbolEvidence.cs)

## NvAPI 查询槽与返回报告

国服 7.59 的 `g_NvAPI_Query_0xE04F3D86` 位于 RVA `0x2AF0B60`。从 `0x2103` 开始的三条指令先传入编号 `0xE04F3D86`，再调用 `g_NvAPI_QueryInterface`，最后把返回的函数指针写入该槽。国际服 7.58h 中相同的指令序列写入 `0x2B00140`。屏蔽两处 RIP 相对位移后，该序列在两个样本的可执行节中各匹配一次。界面按已验证的查询编号命名；对应接口的 NVIDIA 名称仍待确认。

国服函数在 `0x219D` 调用查询所得的指针，保存返回值后，在 `0x21BE` 调用诊断回调 `g_NvAPI_Diag_ReportCallReturn`，把接口编号和返回值交给它。该回调使用单独的槽 `0x2AF0AB8`；初始化时查询的接口编号为 `0x593E8644`。上游记录的国际服回调槽为 `0x2B00098`。[FFCS 对应构建的全局名称](https://github.com/Dalamud-DailyRoutines/FFXIVClientStructs/blob/bb140c7624b0ef3ab97ae5ab2359ff4f5f274a22/ida/data.yml#L140-L144)

`GetOrLoadModule` 中 RVA `0x1379` 的机器码保存相对于下一条指令的 32 位位移 `0x02AEF789`，解码后的目标为 RVA `0x2AF0B09`，首选 VA 为 `0x142AF0B09`。`byte ptr` 从该处读取一字节，映像初值为 `0`。普通静态内存按操作数宽度显示初值，PE 重定位、导入表等能证实地址含义时才显示为指针或 RVA。

同一函数在 `0x13AB` 通过 `KERNEL32.dll!Sleep` 的 IAT 槽（RVA `0x210A570`）间接调用。槽里初始的 `0x289D882` 是本 EXE 的 Hint/Name 记录 RVA，加载器会把槽改写为 DLL 函数的进程地址。`0x13E5` 和 `0x140C` 则分别命中 `GetModuleHandleA` 和 `EnterCriticalSection`。[PE 导入表](https://learn.microsoft.com/en-us/windows/win32/debug/pe-format#the-idata-section)

国服 7.59 的 `g_NvAPI_ModuleRefCount`（RVA `0x2AF0AE8`）为 32 位模块引用计数。取得模块时在 `0x13CF` 读取并递增，释放本次引用时在 `0x1028` 读取并递减。`g_NvAPI_ModuleCriticalSection`（RVA `0x2AF0A68`）则是临界区对象，`0x105F` 和 `0x1405` 直接取其地址交给 Windows 的临界区初始化和进入函数。这两个名称依据用途由项目命名。两条签名在国服 7.59 和国际服对照样本的代码节均唯一命中。国服的诊断返回回调槽为 `0x2AF0AB8`，观战管理器的实例指针槽为 `0x2AF0988`。
