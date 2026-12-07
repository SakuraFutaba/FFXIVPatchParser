# 技能替换、冷却与职业量谱

技能表给出基础值，客户端再根据职业、特性、状态和量谱计算当前动作。研究新版本时，可以从改动过的 `Action`、`Status`、`Trait` 行反查调用，也可以从已定位的函数提取 ID，再用同一构建的表格解释这些分支。

8.0 Benchmark 相对国服7.59的新增分支已单独整理：[咏唱、复唱、消耗与动作执行](benchmark-evercold-action-mechanics.md)、[23职业的技能替换及追踪登记](benchmark-evercold-replacements.md)、[职业量谱辅助与采集动作限制](benchmark-evercold-action-helpers.md)。空白占位行中的新代码引用也纳入核对，静态分支与随包数据能够触发的行为分别记录。

## 样本与历史线索

- 本机主样本为国服简中 7.58，构建 `2026.11.03.0000.0000`，EXE SHA-256 见[客户端执行逻辑记录](client-runtime.md#样本身份与地址来源)。另用国服 7.15 的备份 EXE 对照，SHA-256 为 `B4E9E6195C67068ECA218A32D9D808E2C395F1951A0B170D0FF63169871F02E5`。除标明 VA 的历史地址外，下文都用 RVA。两份 EXE 的首选映像基址为 `0x140000000`。
- 7.0 Benchmark 的历史研究从代码中明确检查的技能、状态、特性 ID 入手。例如黑魔检查两个特性 ID 分别返回通晓上限 2、3，因此即使未知特性的名称尚不可读，也能从已有 80 级特性的行为推断新增上限。历史记录给出的 VA 包括 `0x140AA6D90` 技能替换分派、`0x140B42F90` 召唤师替换、`0x140B28AA0` 调整复唱时间、`0x140B41F00` 通晓上限、`0x141E6CBC8` 字符串 `SolBahamutSize`。本轮按作者所附截图和文字记录这些入口，尚未拿到原始 Benchmark EXE 核对。两个网页分别返回 403 和不可访问。 [技能挖掘记录](https://bbs.nga.cn/read.php?tid=40319195) · [同期记录](https://bbs.nga.cn/read.php?tid=40207217)
- 国服 7.15、7.58 的 `SolBahamutSize` 已分别核对到 `.rdata` RVA `0x1EFF458`、`0x211D548`。游戏指令的两级参数和允许的召唤兽行号另见[召唤兽尺寸](excel.md#召唤兽尺寸的两组参数)。

## 入口与行为

以下入口通过固定提交的成员签名定位，再核对调用和字段。相对调用签名匹配到的是调用点，需要读取 `rel32` 获取目标。含链式展开信息的函数可能跨多段 `.pdata`，例如 7.58 的 `GetCurrentCharges` 入口记录只覆盖第一段序言，冷却计算继续在后续段内。 [ActionManager 结构声明](https://github.com/aers/FFXIVClientStructs/blob/a318c0b058f99585f2a4a559dfb7ef7e01bacb92/FFXIVClientStructs/FFXIV/Client/Game/ActionManager.cs) · [国服分支](https://github.com/Dalamud-DailyRoutines/FFXIVClientStructs/blob/5eaa6f7e7dc5132b3c3938a6646bc2fbd229c1ae/FFXIVClientStructs/FFXIV/Client/Game/ActionManager.cs)

| 功能 | 国服 7.15 RVA | 国服 7.58 RVA | 7.58 静态核对 |
| --- | --- | --- | --- |
| `GetAdjustedActionId` | `0xADA420` | `0x8EB6C0` | 先处理直接写在入口中的少量例外。默认通过 `0xBE79D0` 查询替换映射，查不到时返回原 ID。 |
| `GetRecastGroup` | `0xACF800` | `0x8E0370` | 普通技能读取 `Action` 的主组。表 58 对应运行时索引 57（公共复唱），未定义一般返回 `-1`。特殊动作类型还有独立分支。 |
| `GetAdditionalRecastGroup` | 待核对 | `0x8EDF70` | 读取 `Action` 附加组并减一。部分附加组依赖最大充能和现有主组状态。 |
| `GetAdjustedRecastTime` | `0xACC8D0` | `0x8DD390` | 从基础复唱与运行时条件计算毫秒数。实际读条和复唱可因等级、特性、职业机制及状态而与 EXD 基础值不同。 |
| `GetRecastTime` | 待核对 | `0x8EE130` | 读取当前复唱组保存的时间，处理同步后最大充能只有一层的边界情况。 |
| `GetMaxCharges` | `0xAE1420` | `0x8F2F70` | 按技能与指定等级计算最大充能。调用者以 0 表示当前有效等级，以 100 读取当前版本上限。 |
| `GetCurrentCharges` | `0xAE08C0` | `0x8F23A0` | 结合当前等级上限、100 级上限和复唱组记录计算可用层数，无活动复唱时返回当前等级上限。 |
| `GetAdjustedCastTime` | `0xACBF10` | `0x8DC900` | 在 `Action.Cast100ms` 基础上应用相应条件。运行时入口以毫秒返回。 |
| `OpenCastBar` | 待核对 | `0x8F3BB0` | 根据动作类别读名称和图标，提交给读条界面。`ui/uld/castbar.uld` 在国服 SqPack 可打开，Addon 名 `_CastBar`。 |
| `IsActionHighlighted` | 待核对 | `0x8EA8F0` | 有技能、状态、职业量谱和资源条件的单独判断。该结果还可能叠加普通连击窗口。 |

`Action` 的实读 EXH 短签名为 `c5217018`。第 38 列 `UInt16@0x14` 是基础咏唱时间，第 40 列 `UInt16@0x16` 是基础复唱时间，单位均为 100 毫秒。第 41、42 列 `UInt8@0x2E`、`UInt8@0x2F` 分别为主、附加复唱组。例：黑魔 `Action #141` 火炎和 `#142` 冰结的主组都是 58，基础读条 2.0 秒、基础复唱 2.5 秒。舞者 `#15998` 技巧舞步是主组 20、附加组 58，主组的基础复唱为 120 秒。直接用任一技能的复唱秒数作为公共组时长会混淆这两种冷却。 [读条结构](https://github.com/aers/FFXIVClientStructs/blob/a318c0b058f99585f2a4a559dfb7ef7e01bacb92/FFXIVClientStructs/FFXIV/Client/UI/AddonCastBar.cs)

两个可用来验收 ID 注释的样本是即刻咏唱与神名。7.58 在 `0x8DD785` 检查 `Action #7561`，再检查 `Trait #644`「即刻咏唱效果提高」（94 级）。特性数据 `Int16@0x0C` 为 `-200`，乘 100 毫秒后叠加到 60 秒的基础复唱，得到 40 秒。`0x8F3177` 则在 `Action #3570` 神名的充能分支读取 `Trait #625`「神名效果提高」（98 级）。同位置的值为 `2`，作为充能上限直接返回。相同 `Trait` 字段在两条代码路径上的单位不同，应按调用点注释。

普通连击由前置技能和计时状态确定。`ActionManager.Combo` 的 `+0x60` 是剩余时间，`+0x64` 是动作 ID。7.58 的更新分支 `0x8E7A63` 按帧扣减时间，到期清空两个字段。离线操作用 30 秒模拟普通连击窗口。状态触发的推荐高亮另按状态的持续时间和条件判断，例如舞步参考下一步和量谱状态。单键连击路由 `ActionComboRoute` 与普通技能连击也应分别记录。每种动作对倒计时的实际影响仍需同一次动作序列的状态或截图对照。

实读 `Action` 第 36 列 `UInt16@0x12` 是前置技能，第 37 列为保留连击位 `0x3C:7`。例如「喷泉」15990 以前置「瀑泻」15989 触发。「扇舞·急」16009 的前置列为 0，第 46 列 `UInt16@0x18` 则指向 `ActionProcStatus` 第 29 行，后者第 0 列指向状态 1820。两种高亮共享图标组件 #1001 的边框，边框通过组件数据的第六个节点 ID 指向 #12，子节点 #13 从标签 26 取样。[技能表定义](../src/FFXIVPatchParser/Definitions/Action.json) · [条件状态定义](../src/FFXIVPatchParser/Definitions/ActionProcStatus.json)

`StartCooldown`（`0x8EDC50`）分别写主组与附加组计时器。附加组的时长函数（`0x8DDC80`）对标准、技巧舞步的公共组读取 `ActionParam #64` 的 15 个 100 毫秒单位，因此按下技巧舞步会同时启动本身的 120 秒和公共组的 1.5 秒。舞步技能及结束技的主组分派分别从 `ActionParam #63`、`#65` 取 1.0、1.5 秒。第 51、52、71、72、73 附加组的多充能按钮使用 1 秒间隔。舞者前冲步的 `GetMaxCharges` 分支依次检查 `Trait #256`（78 级，3 层）和 `#254`（68 级，2 层），低等级沿用表里的 1 层。防守之桑巴的 88 级特性把基础复唱下调 30 秒。离线预览按 100 级读取已核实的这些修正，其他分支沿用表值。[时长与充能读取](../src/FFXIVPatchParser/LocalGameSource.ActionRuntime.cs) · [计时状态](../src/FFXIVPatchParser.Desktop/ActionBarCombatState.cs)

## ReplaceAction 表和职业回调

7.58 的默认替换结果来自全局映射 `0x2ADFCD0`。多个职业更新器调用 `0xBE71A0`，按 `ClassJob` 的普通第 23 列 `Int32@0x24` 或 PvP 第 24 列 `Int32@0x28` 选规则组，然后由 `0x833C00` 逐个读取 `ReplaceAction` 子行。`0xBE73A0` 保存规则并准备状态检查缓存，其中类型 2 走状态查询 `0x8A5C90`，类型 3 走职业与等级特性检查 `0xBE6470`。类型 1 有职业专用逻辑，应沿对应职业回调继续追。7.15 的对应职业更新入口和子行读取链已经存在，例如样本职业更新器 `0xAE2580` 调用 `0x976F90` 读取规则。

`ReplaceAction` 是子行表，7.58 的 EXH 短签名 `fdfdd803`。第 0 列是源技能。第 1–12 列是四组「类型 `Int8`、参数 `Int16`、目标技能 `Int32`」，第 13 列 `Int8@0x20` 和第 14 列 `PackedBool0@0x21` 保留原始字段。历史版的三组定义不能直接套用。样本 `1.5` 的源技能为 16460，第一组 `Type=2, Param=3827` 对应「祈告剑预备」，第二组检查状态 3828。样本 `1.7` 则先列出 `Type=3, Param=565` 对应「安魂祈祷精通」。在 SqPack 原生表打开 `ReplaceAction` 可浏览条件，`ReadActionReplacementRules` 还可逐职业读取有类型的规则。规则带上原始参数和目标，类型 1 的目标可以为 0。 [兼容定义](../src/FFXIVPatchParser/Definitions/ReplaceAction.json) · [只读规则读取](../src/FFXIVPatchParser/LocalGameSource.ReplaceAction.cs)

### 舞者样本

国服 `ClassJob #38` 舞者的普通组是 `ReplaceAction #17`。子行 `17.2–17.9` 采用 `Type=8, Param=1`，表示舞步活动条件。单体和范围的两组基础舞技都按相同颜色转换。

| 源技能 ID | 舞步技能 ID | 舞步 |
| --- | --- | --- |
| 15989、15993 | 15999 | 蔷薇曲脚步 |
| 15990、15994 | 16000 | 小鸟交叠跳 |
| 15991、15995 | 16001 | 绿叶小踢腿 |
| 15992、15996 | 16002 | 金冠趾尖转 |

子行 `17.0`、`17.1` 使用类型 1 调职业回调 `0x8F9E20`。普通舞步 #15997 在普通舞步模式中按成功步数 0、1、2 分别返回 16003、16191、16192，状态 3868 优先返回 36984。技巧舞步 #15998 在技巧舞步模式中按成功步数 0–4 分别返回 16004、16193–16196，状态 2698 优先返回 25790。回调从量谱对象读 `+0x0A` 开始舞步状态、`+0x0D` 技巧分支和 `+0x0E` 成功步数。国服 Addon 名 `JobHudDNC0`、`JobHudDNC1` 在 EXE 和 SqPack 的 ULD 均已核对。光有静态布局无法得出实时舞步序列，离线预览必须给出明确的输入样本。

本项目的快捷栏与量谱预览按当前职业读取角色 `ADDON.DAT` 保存的量谱布局和通用显示设置。舞者的 PvE 离线演示以习得 100 级以内特性为假设，输入范围为玩家自己施放的技能和状态，用舞步序列、成功步数及结束状态验证界面切换。角色存档提供位置、比例和模式，预览时按技能输入产生演示状态。

#### 舞者量谱的界面节点

国服简中 7.58（构建 `2026.11.03.0000.0000`）从 `JobHudDNC0` 注册项定位到普通和简易舞步更新函数，RVA 分别为 `0x15C9810`、`0x15C9E10`。二步与四步分别选择容器标签 101、102。每个已有舞步还用自身编号选择局部颜色标签，待执行的下一步使用组件标签 102，完成后的步骤使用标签 104。普通量谱的节点 22 和简易量谱的节点 10 都显示标准舞结束效果的剩余秒数，计算时将毫秒数加 500 再除以 1000。无此效果时隐藏计时组。[上游舞者量谱结构](https://github.com/aers/FFXIVClientStructs/blob/a318c0b058f99585f2a4a559dfb7ef7e01bacb92/FFXIVClientStructs/FFXIV/Client/UI/AddonJobHudDNC.cs)

`JobHudDNC1` 的普通量谱初始化函数 `0x15CA620` 把节点 22–25 绑定到四根幻扇，把节点 19 内的三个子容器绑定到伶俐当前值、增加和减少的图层。普通样式的外框 17、底图 26 各存左半张图，宽度 84 像素，ULD 通过 `Wrap=3` 镜像铺满 168 像素。简易样式用节点 4–7 显示幻扇、节点 8 显示数值、节点 10 显示进度。离屏导入角色、选择舞者，在普通和简易模式分别复测闲置、标准舞两步、完成两步、结束效果和技巧舞四步，另以两根幻扇及 55 伶俐检查图层、颜色和读数。预览采样各状态的代表帧，未复现进出场和循环闪光的逐帧过渡。[量谱取样与纹理渲染](../src/FFXIVPatchParser.Desktop/UldBrowser.DancerGauge.cs)

### 黑魔法师样本

7.58 RVA `0x8F5760` 和 7.15 RVA `0xAE3C20` 都确认了 7.0 Benchmark 历史线索中的两次判断。`Trait #615`「通晓效果提高II」（98 级）满足时返回 3，`Trait #297`「通晓效果提高」（80 级）满足时返回 2，普通模式其余返回 1，PvP 返回 2。7.58 还能从调用者 `0x102AA7E` 跟踪到该上限。`ui/uld/jobhudblm0.uld` 与 `jobhudblm1.uld` 均可在本机 SqPack 打开。量谱字段与 ULD 分支可以对照，其他黑魔资源变化需要各自核对。 [JobGaugeManager 结构](https://github.com/aers/FFXIVClientStructs/blob/a318c0b058f99585f2a4a559dfb7ef7e01bacb92/FFXIVClientStructs/FFXIV/Client/Game/JobGaugeManager.cs) · [ULD 量谱布局样本](uld.md#黑魔法师元素量谱)

100 级 PvE 黑魔的离线状态用本机 `Action` 和 `ActionTransient` 核对动作 ID 与说明。星极火和灵极冰从 7.2 起没有过期计时，保持天语时每 30 秒获得通晓，最多三档。用冰封 #154、冰澈 #3576、爆炎 #152 可触发由满档灵极冰和三档灵极心切换到星极火的悖论。在星极火 III 直接切回灵极冰也可获得悖论。炽炎 #3577 与核爆 #162 分别增加一档或三档星极魂，满六档后消耗全部发动耀星 #36989。离线状态在技能执行完成时更新这些状态。火苗由星极火下的悖论确定性触发，灵极魂按战斗内的一档方式演示。测试覆盖两种悖论触发方向、灵极心消耗、通晓计时及上限、星极魂满档与清空。 [7.2 更新说明](https://na.finalfantasyxiv.com/lodestone/topics/detail/3c4910f373e497acd3428c37f6358e341e4cc06d/) · [黑魔职业指南](https://na.finalfantasyxiv.com/jobguide/blackmage/) · [离线状态实现](../src/FFXIVPatchParser.Desktop/BlackMageHudState.cs)

## 技能、状态与特性说明

技能名称、图标、基础读条和复唱由 `Action` 提供，完整描述由 `ActionTransient` 同行提供。状态名称、描述和图标同在 `Status`。特性的名称、图标、职业和习得等级来自 `Trait`，描述在 `TraitTransient`。国服实际短签名依次为 `c5217018`、`debb20e3`、`d66a51d6`、`e8360975`、`debb20e3`。文本内嵌 SeString 换行和颜色，解析时应按 `UIColor` 与主题保留格式。技能详情的 `ui/uld/actiondetail.uld` 在 SqPack 已确认可打开。图中显示的实际动作和冷却需结合上文当前动作替换与时间计算，不能只用基础字段拟合。 [本项目说明读取](../src/FFXIVPatchParser/LocalGameSource.ActionDetails.cs)

ULD 的详情预览使用项目内的卡片样式。快捷栏悬停按当前动作 ID 查看说明，也可在详情页选择技能、状态或特性并手动输入 ID。读条取表值，复唱和多充能数量沿用快捷栏按 100 级计算的已验证修正。描述颜色随当前选择的主题读取。[详情数据](../src/FFXIVPatchParser/LocalGameSource.ActionDetails.cs) · [详情预览界面](../src/FFXIVPatchParser.Desktop/UldBrowser.ActionDetails.cs)

使用国服 7.58 简体中文数据读取详情，落幕舞 `Action #36983` 为舞者 92 级技能，瞬发，复唱 2.5 秒。`ActionProcStatus #174` 指向落幕舞预备 `Status #3867`。喷泉 `Action #15990` 的前置连击指向瀑泻 `Action #15989`。前冲步 `Action #16010` 在 100 级有 3 层充能，即刻咏唱 `Action #7561` 在 100 级复唱为 40 秒。详情中的前置技能和触发状态只读取这两条已验证的外键。[技能表定义](../src/FFXIVPatchParser/Definitions/Action.json) · [状态外键定义](../src/FFXIVPatchParser/Definitions/ActionProcStatus.json)

快捷栏的充能数字来自 `ui/uld/actionbar.uld` 组件 `#1001` 的图像节点 `#10`，相对父节点位于 `(28,28)`，大小 `20×20`。国服 7.58 的槽位刷新函数 `0x1117300` 读取槽位数字数组的第 13 项，负数时隐藏，非负时将该值直接写入图块编号。部件列表 `#2` 从 `ui/uld/IconA_ChargeIcon.tex` 提供 `0` 至 `9` 的十个图块。`0` 为红色，`1` 至 `9` 为白芯橙边。用国服资源图块对照两张国际服日文截图中的一处 `1` 和两处 `2`，三处的图块编号和 20 像素尺寸均匹配。[充能图块渲染](../src/FFXIVPatchParser.Desktop/UldBrowser.ActionBarCombat.cs)
## 客户端函数研究视图

进入「SqPack → 文件系统 → 函数列表」，或在 game 目录打开 `ffxiv_dx11.exe`，都可进入连续的 EXE 视图。视图按地址显示 PE 结构字段、代码、具名静态数据、零填充及文件附加数据。目录高亮跟随顶部指令或显式选中的行。右键地址可分别复制 VA、RVA 或文件偏移，`G` 可按这三类坐标跳转。前进和后退记录显式跳转。定位证据和分支图从标签右侧打开，调用关系位于右键菜单。分支图保留条件跳转的两条边和未解析的间接目标。

在汇编位置按 Tab 打开对应的 C++ 预览标签。双击可以固定，再按 Tab 可返回对应指令。C++ 优先使用当前构建的人工稿，把已核函数说明、参数和返回值放在代码上方。其余函数按需使用 Ghidra，自动结果按 EXE 指纹、反编译器版本和函数入口缓存。以「按职业载入替换规则」为例，国服 7.58 的人工稿记录了读取 `ReplaceAction` 子行、选取条件和提交规则的指令。未知分支、字段和函数签名仍待核对。[国服 7.58 人工稿](../src/FFXIVPatchParser/Definitions/ClientFunctions.Cn758.json)

默认目录从 x64 PE 展开记录和已核目录取候选入口。缺少展开记录的叶函数可在函数列表按 Ctrl+P，输入带 `0x` 前缀的 RVA 打开。新工作区可运行 [反编译工具安装脚本](../scripts/Install-ClientDecompiler.ps1)，将 Ghidra 12.2 与 JDK 25 放在 `tmp/decompiler-tools`。也支持通过 `GHIDRA_INSTALL_DIR` 和 `JAVA_HOME` 指向本机工具。反编译读取本地 EXE，函数、符号和类型以编译产物中可恢复的信息为准。[Ghidra 发布](https://github.com/NationalSecurityAgency/ghidra/releases/tag/Ghidra_12.2_build) · [指令地址接口](https://ghidra.re/ghidra_docs/api/ghidra/app/decompiler/ClangToken.html)

国服 7.58 的 173,151 个展开区间按链式记录归入 100,079 个目录入口。17 个有人工稿的入口也全部通过 Ghidra 自动生成验证。从 `0x8F5760` 自动生成 23 行代码，15 个指令 RVA 可定位到对应语句，包括黑魔通晓上限的两次特性检查。未命名入口 `0x35C50` 的三段展开区间合并后生成 32 行，覆盖 20 个指令地址。从其中的 `0x35D12` 进入也识别为同一函数。主复唱组 `0x8E0370` 根据 Ghidra 恢复的跳表分支把已解码指令从 119 条补到 189 条，130 行伪代码中的 111 个指令锚点均可在汇编定位。新 EXE 首次使用 C++ 时初始化本地项目，已读取过的函数直接从缓存打开。[反编译读取](../src/FFXIVPatchParser/ClientFunctionIndex.Decompiler.cs)

国服简中 7.58 样本构建为 `2026.11.03.0000.0000`，客户端 SHA-256 和 PE 标识见[样本身份](client-runtime.md#样本身份与地址来源)。17 个函数条目覆盖技能替换、共享复唱组、复唱与读条修正、当前与最大充能、推荐高亮和舞者／黑魔量谱。条目固定到实际 EXE 指纹，保留入口、结尾、调用或数据流证据、已核对的伪代码，以及职业专用逻辑中的待核对分支。直接调用点以可解码的 PE x64 展开范围为扫描范围，间接调度仍需沿汇编追查。[国服 7.58 函数目录](../src/FFXIVPatchParser/Definitions/ClientFunctions.Cn758.json)

国服 7.58 目录人工核对了 28 处 `Action`、`Status`、`Trait` 引用，共对应 27 个表行，包括已知的比较操作和职业技能替换返回值。同构建另核对了 9 个函数的 ID 参数。浏览汇编时，从调用点向前追踪同一基本块内对参数寄存器的完整赋值及寄存器间复制，遇到其他调用、内存取值、部分覆盖或条件写入即停止。含有未解析间接跳转的函数只采用人工记录。本机 EXE 指纹与 SqPack 构建均吻合时，可以查看引用对应的技能、状态或特性详情。[引用识别](../src/FFXIVPatchParser/ClientFunctionIndex.InstructionReferences.cs) · [表项与详情读取](../src/FFXIVPatchParser/LocalGameSource.ActionDetails.cs)

在国服简中 7.58 的函数列表按 RVA 打开 `0x8F5920`，其 `0x8F5937` 的 ECX 立即数为 7419，随后调用 Action 行读取器。打开 `0x8F5B60`，其 `0x8F5B7F` 的 EDX 立即数为 3222，随后调用状态检查。在已收录的 17 个函数中，这种追踪在 `GetMaxCharges` 新增确认 26 处 Trait 引用，例如 `0x8F301B` 的特性 436。参数位置、调用目标和用途证据随 EXE 指纹保存。[国服函数与参数记录](../src/FFXIVPatchParser/Definitions/ClientFunctions.Cn758.json)

从「Patch → 代码」进入构建对照。Benchmark 模式自动使用国服 7.59 和设置中的 Benchmark EXE，按已核名称和签名证据配对，也可分别输入两侧函数的 RVA。新增、移除和修改在对应一侧标色，两侧同步滚动。双击某侧指令可打开对应构建和地址。此前用离屏界面复核的 `ActionManager.GetCurrentCharges` 在国服 7.58 和 7.59 的入口分别为 `0x8F23A0` 和 `0x8F12F0`，对照共 83 行。[构建对照实现](../src/FFXIVPatchParser.Desktop/PatchFunctionDiffView.xaml.cs)

### 汇编操作数与游戏数据

EXE 视图按地址、字节、内容显示，地址列使用首选 VA。指令与机器码按解码后的字段着色，机器码保留字节间空格。汇编和 C++ 默认将地址和大常量显示为十六进制，将可识别的位掩码显示为二进制，其余整数使用十进制。右键数字可通过 `HEX`、`DEC`、`BIN` 预览和切换当前数字的进制。可确认的地址优先显示函数、虚表和静态数据的名称，如国服 7.58 的 `0x66BF01` 引用 `AtkComponentDropDownList.VirtualTable`。解析依据包括直接分支、RIP 相对寻址及 PE 重定位。[指令格式化](../src/FFXIVPatchParser/ClientFunctionIndex.Formatting.cs)

国服 7.59 的整映像索引包含 9,499,091 个可见逻辑行。先从函数目录、PE 展开记录和可解析的分支确定指令边界，再顺序补解 `.text` 中剩余区间。扫描在指令边界跳过未被入口、分支或符号占用的连续 `CC`，保留控制流可达的 `INT3` 和指令内部字节。明确的函数间对齐也可省略单个 `CC`。无法解码或会覆盖已知指令的字节保留原始显示。输入填充区的 RVA 或文件偏移会定位到下一可见行，签名搜索仍读取原始字节。`DIR64` 重定位用于确认静态指针，已定位的虚表和静态符号按实际地址起行。索引按 EXE 指纹和解析模块版本缓存，WPF 只生成视口附近的行控件。[整映像索引](../src/FFXIVPatchParser/ClientFunctionIndex.Image.cs)

在国服 7.59 实测，VA `0x1420013C4–0x1420013CF`、`0x1420013E6–0x1420013EF`、`0x1420013F5–0x1420013FF` 是三段 `jmp` 后的连续填充。`0x1420013D0` 起的跳板在 `0x1420013E1` 转到 `0x141F69230`。同一策略省略 `0x141DB5336` 和 `0x141DB5342` 的两组填充，并恢复 `0x141DB5344` 起的跳板，同时保留可达的 `0x141DB5335 INT3`。[顺序补解](../src/FFXIVPatchParser/ClientFunctionIndex.Image.cs)

`Alt+B` 查找字节签名，`Alt+T` 查找显示文本，`Alt+I` 查找解码后的数值。搜索范围可设为整份文件或可执行节，搜索方向可选当前位置向上或向下。文本支持大小写、正则和增量显示，搜索任务可以取消并直接跳到匹配位置。[搜索实现](../src/FFXIVPatchParser.Desktop/ExeFunctionResearchView.Search.cs)

国服简中 7.59 的 EXE 在文件偏移 `0x40` 包含 14 字节的 16 位 DOS 程序。它用 `push cs / pop ds` 设置数据段，将 DX 置为 14，调用 DOS 的 09h 服务输出从 `0x4E` 开始、以 `$` 结束的提示，再以退出码 1 调用 4Ch 服务。七个零字节后，`0x80` 至 `0x187` 为 Rich 头，末尾的 XOR 密钥 `0x7AF5E030` 可还原 DanS 标记和 30 条工具记录。每条包含工具编号、构建号和计数。`0x188` 至 `0x197` 均为零，PE 签名在 `0x198`。节表结束于 `0x3B8`。界面将其后 72 字节的磁盘文件头填充和 RVA `0x400–0xFFF` 的 3,072 字节映像对齐空间合为一行，共 3,144 字节。查询 `RVA:0x400` 会选中合并行，查询 `OFF:0x400` 会选中首条代码指令。[微软 PE 格式](https://learn.microsoft.com/en-us/windows/win32/debug/pe-format) · [pefile 的 Rich 头解析](https://github.com/erocarrera/pefile/blob/master/pefile.py)

同一 EXE 的 DOS 入口文件偏移为 `e_cparhdr × 16 + e_cs × 16 + e_ip = 4 × 16 + 0 + 0 = 0x40`。`e_ss:e_sp` 为 `0x0000:0x00B8`，`e_crlc` 为 0，`e_lfarlc` 仍记录了名义重定位表偏移 `0x40`。`e_csum` 为传统 MZ 校验字段，实测值为 0。界面以 16 位模式逐条反汇编已经识别的标准 DOS Stub，显示各条指令的文件位置、机器码和中文注释。可在 EXE 视图按 `G` 输入 `OFF:0x40` 验证。偏移 `0x1A0` 的 COFF `TimeDateStamp` 原始值为 `0x6B05C74F`，在 EXE 视图直接显示为北京时间 `2026-11-25 01:20:15`。[DOS 加载器与 MZ 字段](https://fd.lod.bz/rbil/interrup/dos_kernel/214b.html)

同一构建的 30 条 Rich 记录包含 15 个非零构建号。偏移 `0x178` 的 CompID `0x010275C4` 是 MSVC `14.29.30148` 链接器，VS 版本范围为 `16.11.24–16.11.26`。17 条记录可在上游按完整 CompID 对照，其中构建 `24210` 和 `31101` 的部分条目由上游插值。其余 13 条在界面按 Product ID 标识工具类型和已知的 VS 系列，精确版本留空。用 DanS 之前的字节和解码后的记录重算校验和，结果为 `0x7AF5E030`。在 EXE 视图按 `G` 输入 `OFF:0x80` 可直接查看。[richprint CompID 对照](https://github.com/dishather/richprint/blob/787e9abe64e3a0c56947a4388e9c3a351b35a158/comp_id.txt) · [Rich Header 校验和研究](https://www.virusbulletin.com/virusbulletin/2020/01/vb2019-paper-rich-headers-leveraging-mysterious-artifact-pe-format/)

国服 7.59 构建 `2026.11.25.0000.0000` 使用 Iced 从 PE 入口及 `.pdata` 展开记录入口跟随直接调用和分支，按 RVA 去重后得到 7,492,540 条指令。6 字节以内占 87.921%，7 字节以内占 96.092%，所以机器码默认列宽按 7 字节计算。对整个 `.text` 节的线性解码也得到 7 字节的第 95 百分位，其中可能混入内联数据和填充。[机器码列宽](../src/FFXIVPatchParser.Desktop/ExeFunctionResearchView.MachineCode.cs)

同一批样本中有 7,352,976 条指令带显式操作数。按 Iced 的 Intel 格式统计含前缀的助记符，4 个字符以内占 89.797%，5 个字符以内占 96.069%，第 95 百分位为 5 个字符。普通操作数从第 7 个字符位开始，超过 5 个字符的助记符后留一个空格。[汇编排版](../src/FFXIVPatchParser/ClientFunctionIndex.Formatting.cs)

函数内的直接跳转在地址左侧连到目标行，直接调用显示已知函数名或 `sub_<RVA>`。悬停指令可查看操作说明、操作数读写及控制流。RVA 是相对模块加载基址的位置，文件偏移是磁盘字节的位置。对于 PE 节内落在原始数据中的字节，`RVA − 文件偏移 = 节 VirtualAddress − 节 PointerToRawData`。国服 7.58 的指令 `0xBE7335` 对应文件偏移 `0xBE6735`，差值为 `0xC00`。用 `G` 输入任一坐标可在同一视图定位。虚拟补零区有 RVA，文件附加数据按文件偏移定位。[微软 PE 格式](https://learn.microsoft.com/en-us/windows/win32/debug/pe-format#section-table-section-headers) · [Intel 指令参考](https://www.intel.com/content/www/us/en/developer/articles/technical/intel-sdm.html)

国服 7.59 中有 755,081 条直接跳转的目标落在已解码指令的起点。同一目标的合流线按源与目标的闭区间统计。函数内连线和相距 50 个逻辑行以内的跨函数连线原可同时占 51 条轨道，峰值从 `sub_1D9EDC0` 的 VA `0x141D9F6C7` 开始。把远距离跳转也算作连续线时，峰值为 1,674 条，位于 `0x140C535F8`。界面最多绘制 10 条轨道，优先保留选中行的跳转和两端可见的短连线。超出轨道或跨越远距离的跳转使用源行方向标记，双击源行可定位到目标。已确认 `0x1400450C8 → 0x140045119` 和 `0x14050E615 → 0x14050E667` 跳入另一函数内部。`jmp` 用实线，条件跳转用虚线，共用路径时实线覆盖无条件跳转经过的部分。[箭头绘制](../src/FFXIVPatchParser.Desktop/AssemblyBranchGutter.cs)

游戏数据卡片使用该构建人工核对的引用，也能从已确认的直接调用回溯参数赋值。自动回溯限于同一基本块内能证明的寄存器写入。间接跳转目标未解析或参数来源不明确时，保留已有的人工记录。卡片从对应构建的本地简中 SqPack 读取名称、说明和可用图标。右键关联指令或 C++ 行可打开相应的 ULD 详情。[参数回溯](../src/FFXIVPatchParser/ClientFunctionIndex.InstructionReferences.cs)

`C++` 页面使用 VS Code 浅色主题的 C++ 色板。匹配构建且已有人工稿时直接显示人工稿和核对注释，其余函数按需使用 Ghidra。合并页面后，已有的人工稿行注释仍按原标识读取。按 Tab 在汇编与 C++ 之间跳转，按 X 查看目标引用，按 N 为函数或可解析的地址设置本地名称，按 `/` 编辑当前行注释。PE 头字段也可编辑注释，打开时填入字段默认说明，清空自定义注释可恢复默认。注释和名称按 EXE 指纹写入 `tmp/ui/function-comments`。C++ 注释还核对原始代码行及汇编对应关系。自动生成结果会隐藏开头的 Ghidra 全局符号重叠提示。[注释与名称保存](../src/FFXIVPatchParser.Desktop/FunctionCommentStore.cs)

查找签名支持 `?`、`??` 和半字节通配符，匹配项可跳转到 EXE 视图中的对应位置。X 会核对直接调用、跳转、RIP 相对数据引用及可确认的重定位指针。目标为 `0x217D9E8` 时可找到组件工厂内 `0x66BF01` 的虚表引用，定位由指令解码和该构建的签名位移共同核验。[查找与引用](../src/FFXIVPatchParser/ClientFunctionIndex.Lookup.cs)

在「设置」可分别选择代码与界面是否沿用 VS Code 字体。默认读取本机用户的 `settings.json`，也可指定另一个设置文件。代码字号、字重、字体候选及连字使用 VS Code 编辑器设置，C++ 专用设置优先。[VS Code 设置](https://code.visualstudio.com/docs/configure/settings)

### 用国服 EXE 定位 FFCS 符号

「函数列表」读取 Dalamud-DailyRoutines 分支源码声明中的签名，在当前客户端的可执行节匹配。函数签名在入口匹配或跟随直接相对调用，静态地址和虚表按声明指定的相对位移链计算。当前实现以本机 PE 的节类型、函数入口和候选目标作为证据，采用唯一可解析的目标。用 Ctrl+P 可按英文名称或别名查找。展开左侧函数目录底部的「签名」，可筛选函数、静态变量、虚表及需复核条目。选择签名后，右侧显示定位证据和匹配字节入口。

签名来自固定提交 `6ca4097df6c3934749ff6f143f780a4ca23eb545` 的有效 `MemberFunction`、`StaticAddress`、`VirtualTable` 声明。源码注释中的旧签名、内联位置和没有独立命名的模式不进入自动命名。上游 `data.yml` 地址未用于计算。目标位于未初始化数据区时，可以跳到 EXE 视图的虚拟补零行。存在磁盘字节的行另提供文件偏移。[固定的 FFCS 提交](https://github.com/Dalamud-DailyRoutines/FFXIVClientStructs/commit/6ca4097df6c3934749ff6f143f780a4ca23eb545)

国服简中 7.58 构建 `2026.11.03.0000.0000` 的 2,659 条签名均在 `.text` 唯一命中。2,410 个函数名对应 2,405 个入口，其中 660 个入口缺少独立 PE 展开记录。另有 136 个静态地址和 113 张虚表，共 2,654 个不同目标 RVA。114 个静态地址没有对应的磁盘字节。发布配置的 Core 探针首次打开 EXE 并生成 100,739 项函数目录耗时约 0.79 秒，在同进程重开同一指纹约 0.35 秒。[签名清单](../src/FFXIVPatchParser/Definitions/ClientStructs.Signatures.json) · [签名清单生成器](../scripts/ClientStructsSignatureCatalog/Program.cs)

其中 `AtkComponentDropDownList.VirtualTable` 的第二次相对位移由该构建的指令证据校正。匹配点 `0x666E26` 跟随调用到 `0x66B920`。上游位移 1514 会读到 `0x66BF08` 起始的 `mov` 内部，实际操作数是 `0x66BF01` 起始的 RIP 相对 `lea` 所用的 1508。该指令取出 `0x217D9E8`，构造分支把它写入对象首槽，虚表首项指向可执行的 `0x6EC380`。两组偏移都留在界面证据中，修正按本机 EXE SHA-256 和原声明匹配。[国服构建修正记录](../src/FFXIVPatchParser/Definitions/ClientFunctions.Cn758.json)

`README.crossclient.md` 的迁移需要参考端、目标端 EXE 和与参考端匹配的命名数据。缺少国际服 EXE 时，国际服 `data.yml` 不能为国服地址提供这个验证链。`README.client-update.md` 的离线分析可用两份国服 EXE 比较已对齐函数、字段和虚表槽位。它的签名修复计划另需 IDA 9 和 MCP。当前已有的单端条件可先稳定命名可解析的符号，并保留冲突、未命中和异常目标。后续留存一份已核国服 EXE 和命名结果，即可作为下一次更新的同地区参考。[跨客户端说明](https://github.com/Dalamud-DailyRoutines/FFXIVClientStructs/blob/6ca4097df6c3934749ff6f143f780a4ca23eb545/ida/README.crossclient.md) · [客户端更新说明](https://github.com/Dalamud-DailyRoutines/FFXIVClientStructs/blob/6ca4097df6c3934749ff6f143f780a4ca23eb545/ida/README.client-update.md)

用同一签名清单扫描国服 7.15 备份，1,958 条定位成功、630 条未命中、63 条有多个不同候选目标、8 条目标未通过校验。7.58 专用位移修正未应用。这个差异可用来筛选值得对照的声明。更新签名清单时，从固定且干净的上游 Git 工作区运行 `dotnet run --project scripts/ClientStructsSignatureCatalog -- <上游工作区> <输出 JSON>`，然后用本机构建复扫。

函数目录保留 WPF 虚拟化，快速连续选中时只分析停留项。整份 EXE 的调用者扫描在请求后后台运行，游戏数据卡片在悬停时读取。用国服 7.58 的十万项目录在同一机器离屏测试，60 次连续选择的主线程布局耗时 p95 从 7.1 毫秒降到 3.4 毫秒。进入 `GetRecastGroup` 的「调用」页可读取 24 个直接调用点。

## 国服 7.59 的人工函数目录

国服构建 `2026.11.25.0000.0000` 的人工目录收录 214 个入口。原目录覆盖固定版本 FFCS 的 38 个 ActionManager 函数签名、7.58 人工目录的对应功能，以及技能替换与量谱辅助函数。93 个职业量谱相关入口覆盖 22 张职业虚表的初始化、同步、计时、技能替换条件刷新及管理器分派。目录按 EXE 指纹加载，函数调用悬停可看参数与返回值说明。 [7.59 人工目录](../src/FFXIVPatchParser/Definitions/ClientFunctions.Cn759.json) · [职业量谱分派](job-gauge-dispatch.md)

同一 EXE 的批量反编译覆盖人工目录、ActionManager、职业量谱回调和技能替换及其 HUD 入口，共 1,387 个。对照生成结果重新核对人工稿时，技能代价、咏唱、复唱、充能、目标范围、是否高亮和职业条件均改用已证实的同构建表行或客户端成员。生成结果也可用于核对 `GetMaxCharges` 的 `Trait->Value`，以及赤魔量谱的 `ManaStacks`、`WhiteMana` 和 `BlackMana`。 [生成范围与验证](exe-symbols.md#国服-759-批量伪代码)

整理稿保留每个函数的主体和可恢复分支。短函数和已确认的规则按汇编重写，较长函数以完整反编译结果为底稿，按原型、寄存器、数据字段和具体分支逐处校订。还无法确认含义的调用、字段和间接目标仍带地址或原偏移。代码行记录代表指令的 RVA，恢复出的基本块可直接在汇编页查看。

技能替换的条件分发在 RVA `0xBE5F90`。职业替换路径沿 RVA `0x8FC710` 的职业分发表及虚表的 `+0x58` 槽定位，补齐了 18 个唯一回调，包括召唤师、忍者、武士、舞者、蝰蛇剑士和绘灵法师的替换入口。黑魔量谱的数据写入入口为 `0x1029B60`，相邻量谱函数可追踪元素层数、天语、通晓、悖论和星极魂。舞者的普通和简易舞步量谱分别记录节点初始化、更新和结束计时。

`ActionManager::GetMaxCharges` 的入口为 RVA `0x8F1EC0`，是返回 `uint16_t` 的静态成员。入口从 ECX 取得 `actionId`，从 EDX 取得 `level`，等级传 0 时使用当前等级。首次调用将 ECX 交给 Action 行读取器。后续分派混用了直接比较和连续减法，恢复出 38 个特殊技能和 29 处特性检查调用点。检查成功时读取 Trait 行 `+0x0C` 的有符号 16 位字段。若同一技能对应两项特性，按原顺序检查，例如前冲步先查 256，再查 254。黑魔通晓上限入口 `0x8F46B0` 使用另一条特性查询路径，依次检查 615 和 297。 [FFCS ActionManager 声明](https://github.com/Dalamud-DailyRoutines/FFXIVClientStructs/blob/6ca4097df6c3934749ff6f143f780a4ca23eb545/FFXIVClientStructs/FFXIV/Client/Game/ActionManager.cs#L234)
在同一构建，FFCS 的 JobGaugeManager.Instance 静态签名唯一命中，解析到 RVA `0x2A9D428`。其字节字段 `ClassJobId` 位于 +0x58，即 RVA `0x2A9D480`。技能高亮函数内的 `0x8E9D5F`、`0x8E9DB7`、`0x8E9E52` 均以 RIP 相对寻址直接比较该字段，对应机工士 31、舞者 38、暗黑骑士 32。[JobGaugeManager 字段声明](https://github.com/Dalamud-DailyRoutines/FFXIVClientStructs/blob/6ca4097df6c3934749ff6f143f780a4ca23eb545/FFXIVClientStructs/FFXIV/Client/Game/JobGaugeManager.cs)

人工排查可先按量级筛选。Action 常见于 1 到约 50,000，Status 为 1 到约 5,000，Trait 为 1 到约 700。三段区间有重叠，最终类型以参数或字段来源为准。7.59 的反汇编悬浮卡片根据经过验证的 `ClassJobId` 字段比较读取对应 ClassJob 行和职业图标。舞者 38 的卡片已用同构建的 `062038` 图标核对。

国服 7.59 的 `Action` 第 50 列是 `ClassJobCategory`，在 EXH 中为 `UInt8@0x33`。第 10 列未指定职业时，技能卡片用第 50 列查所属职业分类。回返五剑（16485）对应分类 111「武士」，爆裂脚（25882）对应分类 21。 [Action 兼容定义](../src/FFXIVPatchParser/Definitions/Action.json)

人工代码用 `action->ClassJobCategory` 表示原先的 `ReadU8(action, 51)`，即 Action 行偏移 `0x33` 的一个无符号字节。读出的值交给 `ReadClassJobCategory` 查职业分类。C++ 页可 Ctrl+单击或右键打开表。静态引用包含行 ID 时一并定位到行，运行时才算出的 ID 只定位表或已知字段。职业编号上界 46 在同版 `ClassJob` 没有对应行，44 和 45 的名称为空。该位置显示边界说明，确认实际职业编号时才显示职业图标。

战斗日志参数按 FFCS 函数签名和原指令核对。`BattleLog::AddActionLogMessage` 的首参数是 `LogMessage` 行 ID，国服 EXH 短签名为 `8a9fe863`，第 5 列为消息文本，例如 9306「技能复唱中，无法替换。」。`GetAgentByInternalId` 的编号使用同一固定提交的 `AgentId` 枚举，例如 4 为 `Hud`。状态来源参数 `0xE0000000` 以原始掩码形式显示。 [BattleLog 参数说明](https://github.com/Dalamud-DailyRoutines/FFXIVClientStructs/blob/6ca4097df6c3934749ff6f143f780a4ca23eb545/FFXIVClientStructs/FFXIV/Client/Game/BattleLog.cs) · [AgentId 枚举](https://github.com/Dalamud-DailyRoutines/FFXIVClientStructs/blob/6ca4097df6c3934749ff6f143f780a4ca23eb545/FFXIVClientStructs/FFXIV/Client/UI/Agent/AgentModule.cs)

C++ 与汇编沿用该构建已验证的符号。以国服 7.59 的 `GetMaxCharges` 为例，RVA `0xBE5770` 显示为 `CheckTraitRequirements`，其状态参数指向经 FFCS 签名确认的 `PlayerState::Instance`。人工稿将 ECX 和 EDX 对应到 `actionId` 和 `level`，保留特性行和基础充能行的读取关系。指令映射可用于 C++ 与汇编之间跳转。

汇编和 C++ 的卡片按光标下的数字触发。代码行有明确的机器指令映射时，按匹配的 Action、Status、Trait 或 ClassJob 引用取卡片。同一条 C++ 语句可关联多条指令。国服 7.59 的 `GetAdjustedActionId` 在 `0x8EA633` 判断技能 23267，在 `0x8EA7B5` 查询状态 2494，并在 `0x8EA7CC` 载入替换技能 23268。三项各自触发对应卡片。制作技能 100355–100362 均在 `CraftAction` 表，名称为「仓促」，图标为 1989，说明来自第 1 列。 [CraftAction 兼容定义](../src/FFXIVPatchParser/Definitions/CraftAction.json)

国服简体中文 7.59 的 `GetExtraParamForSummonAction`（`0xB2B7F0`）有八个 Action 分支。把输入编号逐次减去常量再比零，可以共享查找逻辑。例如 `0xB2B801` 的汇编用 `0x2187` 作差，C++ 还原为宝石兽召唤 25798。C++ 的悬停、右键和跳表使用同一个解析结果，汇编只在操作数直接写出对应编号时显示该编号的卡片。类型已经确认但客户端缺少可显示资料时，卡片仍显示已核对的类别和 ID。范围上界、掩码、偏移、配置号和其他动作类别的编号按原义显示。 [7.59 人工函数目录](../src/FFXIVPatchParser/Definitions/ClientFunctions.Cn759.json)

### 施放距离、作用范围与魔元化

国服简体中文构建 `2026.11.25.0000.0000` 的 `Action` 第 15 列为施放距离，`Int8@0x38`。`ActionManager.GetActionRange`（`0x8DACD0`）读取该字段，`-1` 时改为读取角色主手武器提供的射程。状态 433「水镜」会缩短射程，累计 16 档时返回 0。第 29 列 `EffectRange` 是 `UInt8@0x29`，描述效果覆盖范围。穿裂尖齿（34607）的两列为 `-1 / 0`，离线卡片在同一行显示距离由主手武器决定、范围 0 米。冰冻（146）的 `0 / 5` 表示以自身为中心的 5 米范围。 [Action 兼容定义](../src/FFXIVPatchParser/Definitions/Action.json)

双掌打（61）的习得职业来自 `Action` 第 10 列的职业 2「格斗家」，第 50 列则指向职业分类 41。分类中偏移 `+0x06` 和 `+0x18` 分别启用格斗家和武僧。卡片的等级前使用习得职业图标，适用职业按分类列出两项。 [Action 兼容定义](../src/FFXIVPatchParser/Definitions/Action.json) · [ClassJob 兼容定义](../src/FFXIVPatchParser/Definitions/ClassJob.json)

`ReplaceAction` 通过两组 Type 8 职业条件选择赤魔法师的替换目标。规则从高索引向低索引检查，参数 3 的远距版本优先于参数 1 的常规版本。

| 基础技能 | 参数 1 的替换 ID | 参数 3 的替换 ID |
| --- | ---: | ---: |
| 回刺 7504 | 魔回刺 7527 | 魔回刺 45960 |
| 交击斩 7512 | 魔交击斩 7528 | 魔交击斩 45961 |
| 连攻 7516 | 魔连攻 7529 | 魔连攻 45962 |

Type 8 经职业量谱虚表 `+0x50` 进入 `RedMageGauge.CheckReplacementCondition`（`0x8F8290`）。参数 3 在 `0x8F82AF` 载入状态 1971「魔元化」，检查通过后于 `0x8F82D2` 对同一个目标再次调用该虚槽，参数为 1。状态 3875「魔法剑术」使三连通过常规可用性检查。没有该状态时，回调比较黑白魔元是否分别达到 `Action` 第 33 列 `UInt16@0x0E` 的消耗值。基础魔法剑三连的消耗依次为 20、15、15。远距三连的 `Range` 均为 25，最终射程取自被选中的技能行。一般目标距离检查在 `0x8DB21A` 读取射程，在 `0x8DB23E` 与纳入碰撞半径的距离上限比较。参数 2 检查魔元集是否达到三档。 [ReplaceAction 兼容定义](../src/FFXIVPatchParser/Definitions/ReplaceAction.json) · [7.59 人工函数目录](../src/FFXIVPatchParser/Definitions/ClientFunctions.Cn759.json) · [官方 7.4 更新说明](https://na.finalfantasyxiv.com/lodestone/topics/detail/06944d892fd98cc00b2a28ff77edbafa4f7eef54/)

### 国服 7.59 的基础咏唱时间

国服简体中文构建 `2026.11.25.0000.0000` 的 `ActionManager.GetAdjustedCastTime` 对三个分支使用不同单位。用客户端 SqPack 读取对应 EXH，再核对 EXE 取值指令和乘数，可复现下表。

| 表字段 | EXH 列（从 0 起） | 行内偏移 | 计算 |
| --- | ---: | ---: | --- |
| Item.CastTimeSeconds | 31 | `0x9D` | 无符号 8 位秒数 × 1000 |
| EventItem.CastTime | 15 | `0x1E` | 无符号 8 位秒数 × 1000 |
| Action.Cast100ms | 38 | `0x14` | 无符号 16 位数 × 100 |

RVA `0x834A70` 的查询函数从动作编号减去 2000000，并传入表号 124。客户端的 `exd/root.exl` 将表号 124 映射至 EventItem。物品行缺失时此分支返回 2000 毫秒，任务道具行缺失时返回 0。字段见 [Item](../src/FFXIVPatchParser/Definitions/Item.json)、[EventItem](../src/FFXIVPatchParser/Definitions/EventItem.json) 和 [Action](../src/FFXIVPatchParser/Definitions/Action.json)。

### 国服 7.59 的技能消耗字段

`GetActionCost` 的 RVA `0x8DCE3E`、`0x8DCE44` 和 `0x8DCE63` 读取 Action 行的 `+0x2B`、`+0x1A` 和 `+0x0E`。同构建 EXH 短签名 `c5217018` 分别给出第 32 列 `UInt8`（`PrimaryCostType`）、第 48 列 `UInt16`（`StatusGainSelf`）和第 33 列 `UInt16`（`PrimaryCostValue`）。`arg5` 开启且角色已有动作行指定的状态时，前置分支直接返回零消耗。随后按 `PrimaryCostType` 选择计算路径。Action 141、142、152 的主消耗类型均为 3，基础值依次是 8、4、20。人工 C++ 使用从真实 EXH 生成的 `Component::Exd::Sheets::Action`，状态查询返回的 `Client::Game::Status` 则保留独立类型。[Action 表定义](../src/FFXIVPatchParser/Definitions/Action.json) · [国服 7.59 人工稿](../src/FFXIVPatchParser/Definitions/ClientFunctions.Cn759.json)

### 动作权限、配饰与日志

在国服 7.59 构建 `2026.11.25.0000.0000`，`UseAction` 对 Action 20061「时尚配饰」在 `0x8EADFF` 取角色的 `OrnamentData`（`+0x960`），`HasOrnament` 从容器的 `+0x18` 检查 `OrnamentId` 是否非零。随后在 `0x8EAE16` 取得 `Conditions::Instance`（VA `0x142AEE310`），并用 Permission 193 管理本次配饰操作。RVA `0xE12B80` 至 `0xE12BBA` 对照当前 112 个状态与该权限行，实参末尾的两个 `0` 表示没有额外排除的条件。193 行没有名称字段，47 个条件允许。其中 `UsingFashionAccessory` 与 `InCombat` 被允许，`Mounted`、`Dead` 和 `Casting` 被拦截。另一个条件 `Casting87` 被允许。[Permission 表定义](../src/FFXIVPatchParser/Definitions/Permission.json)

同一函数在 `0x8EBBF2` 将 `ActionType` 设为 1，在 `0x8EBBFC` 将 Action 10001「怒火冲天」放入第三个实参，调用点为 `0x8EBC0A`。未满足对应条件会在 `0x8EBC56` 传入 LogMessage 572「没有满足发动条件。」。AgentId 148 为 `RelicSphere`，248 为 `GcArmyOrder`（冒险者分队）。对于按动作类别动态选择的日志，`UseActionLocation` 在 `0x8E03B9` 使用 501、502 或 503，运行时填入动作名。[国服 7.59 人工稿](../src/FFXIVPatchParser/Definitions/ClientFunctions.Cn759.json)

Permission 表在该样本使用 204 行、112 个布尔字段。通过 EXH 指纹使用本地定义，匹配布局时直接填充列头，字段解析后复用现有 DataGrid。沿 SqPack 表格入口到首屏绘制各实测三次，中位数由 1.60 秒降至 0.88 秒。[原生布局与权限字段](../src/FFXIVPatchParser/Definitions/Permission.json)

### 贤者均衡与注药替换

职业 40 共用的量谱替换入口 `ResolveJobGaugeReplacement` 从贤者虚表 `0x2196D68 + 0x58` 跳到 `SageAdjustedAction`（RVA `0x8F9C40`）。它先识别注药（24283），在 `0x8F9C50` 测试 `SageGauge::Eukrasia`（字节偏移 `0x0C`）的位 0。开启均衡时先检查特性 376「攻击魔法精通II」，通过后返回 24314「均衡注药III」。未通过则检查特性 374「攻击魔法精通」。`0x8F9C87` 和 `0x8F9C8C` 分别装入 24293「均衡注药」和 24308「均衡注药II」，`0x8F9C91` 按特性 374 的结果选择，最后从 EAX 返回。未开启均衡时按相同特性优先顺序选择注药 III、注药 II 或原技能。[国服 7.59 人工稿](../src/FFXIVPatchParser/Definitions/ClientFunctions.Cn759.json) · [职业量谱分派](job-gauge-dispatch.md)
