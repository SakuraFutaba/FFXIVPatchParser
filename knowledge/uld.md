# ULD 界面资源与静态合成

ULD 保存界面节点、组件定义、纹理资源、切片坐标和动画时间线。Excel 表保存文字、调色和业务数据，例如 Addon、Lobby、UIColor。运行中的界面还需要游戏逻辑设置图标、文字、可见性和数值。

## 上游源码说明

[Dalamud 的 UldWidget](https://github.com/goatcorp/Dalamud/blob/master/Dalamud/Interface/Internal/Windows/Data/Widgets/UldWidget.cs)提供纹理资源、主题预览、Parts 切片和时间线字段浏览。ULD 名称来自游戏进程中的签名扫描，不是 Excel 表目录。离线工具不能直接照搬该发现机制。

主题资源位于 `ui/uld/img01/` 至 `img05/`。资源的 `ThemeSupportBitmask` 标记主题支持；缺失主题资源时使用原始路径。切片通过 `TextureId` 找纹理，按 `U/V/W/H` 裁剪。

[Lumina UldFile](https://github.com/NotAdam/Lumina/blob/master/src/Lumina/Data/Files/UldFile.cs)读取 Assets、Parts、Components、Timelines 和 WidgetData。[UldRoot](https://github.com/NotAdam/Lumina/blob/master/src/Lumina/Data/Parsing/Uld/UldRoot.cs)定义节点父子关系、坐标、缩放、旋转、透明度及可见性；[NodeData](https://github.com/NotAdam/Lumina/blob/master/src/Lumina/Data/Parsing/Uld/NodeData.cs)定义图片、文本、九宫格和组件引用等节点。

## 本项目实测

样本为国服 7.58、构建 `2026.11.03.0000.0000` 的 `ui/uld/ActionBar.uld` 和 `ui/uld/actioncontents.uld`，游戏目录为简体中文客户端。ULD 本身没有单独的语言选择。

复现：连接该构建的游戏目录，打开 ULD 界面页，程序自动读取 `ui/uld/ActionBar.uld`。通过下拉菜单切换资源，或输入路径后按 Enter。查看资源、切片、时间线、节点与组件，再比较勾选和取消“显示隐藏节点”的静态布局。

- 6 个纹理资源、290 个切片、6 个组件、23 条时间线，主布局有 20 个节点。
- 主布局根节点尺寸为 624 × 72。Lumina 7.7.2 的 `Visible` 读取原始标记的 `0x80`，导致对该根节点的观察有误。新版读取原始标记的 `0x10` 并默认按该标记显示。 [AtkResNode 标记](https://github.com/aers/FFXIVClientStructs/blob/main/FFXIVClientStructs/FFXIV/Component/GUI/AtkResNode.cs)
- 资源包含 `IconA_ChargeIcon.tex`、`IconA_Frame.tex`、`IconA_Recast.tex`、`IconA_Recast2.tex`、`DragTargetA.tex`、`ActionBar.tex`。资源支持主题的位掩码并不一致。
- 独立 WPF 探针成功加载 6 个纹理，展开原始主布局组件后绘制 123 个图片节点，另有 77 个文本、九宫格或动态节点未渲染。这是未执行客户端控件初始化的资源状态，不能当作快捷栏的初始画面；多个高光、冷却与指示器层会重叠。现可切换「快捷栏预览」和「原始主布局」分别检查。
- `actioncontents.uld` 包含 5 个组件、64 条时间线。节点通过 `TimelineId` 关联同一 ULD 中的时间线。两个样本都包含分段的缩放和透明度轨道；部分片段只有标签或颜色轨道。

数量来自直接调用本项目使用的 Lumina 读取结果；尚未逐帧与游戏内动画画面比对。

## 当前预览范围

ULD 浏览器提供主题与原版纹理对照、切片预览、路径复制及结构字段浏览。静态合成会展开组件引用并应用父子坐标、缩放、旋转和透明度。打开「显示隐藏节点」可检查尚未激活的布局。 [数据入口](../src/FFXIVPatchParser/LocalGameSource.Uld.cs) · [ULD 控件](../src/FFXIVPatchParser.Desktop/UldBrowser.xaml.cs)

文件下拉列出当前 `ui` 容器索引中已有经过验证名称的 ULD，并补入实际存在的 ActionBar 样本。启动连接 SqPack 后在后台准备路径列表，打开页面后才读取当前 ULD。可用上一项、下一项遍历，也可直接输入尚未列出的名称。

布局预览按初始图片边界居中，拖动时间线时保留同一个视图位置。「节点边框和 ID」默认关闭，打开后可检查各节点范围。当前布局或组件包含可预览的轨道时，可以拖动滑块或用左右按钮逐帧查看。「恢复初始帧」会清除对节点位置、旋转、缩放和透明度的动画取样。无可预览轨道时，时间线保留原位并禁用。

原始布局按 `FrameData.StartFrame/EndFrame` 选择片段，对位移、旋转、缩放和透明度按帧取样。首键之前保留节点初始值。模式 0 保持前值，模式 1 线性插值，模式 2 对已核实的参数范围按分段速度积分。透明度按无符号字节截断。播放按钮按每秒 30 帧推进当前布局，手动拖动滑块时暂停。选择资源标签可定位到该时间线的有名关键帧。预览将同一帧位置传给该时间线的所有实例及其子树（含组件内部节点），其他分支恢复初始姿态。选择「全部时间线」可继续逐帧检查整个布局。颜色轨道、文本表引用、九宫格及裁切规则仍可在结构页检查。快捷栏预览另外接入了下述初始化与配置图标；其状态控制与原始时间线检查分开。 [Lumina 关键帧结构](https://github.com/NotAdam/Lumina/blob/master/src/Lumina/Data/Parsing/Uld/Keyframes.cs)

### 快捷栏的初始状态与角色设置

样本仍为国服简中 7.58、构建 `2026.11.03.0000.0000`。本项目在同一客户端 EXE 核对了普通主栏和副栏的资源加载入口：两者实际加载 `ui/uld/ActionBarCustom.uld`。旧 `ActionBar.uld` 也保留初始空栏预览，但导入角色设置时切到 Custom 资源，使布局、纹理和结构检查指向同一份文件。[客户端证据](client-runtime.md#快捷栏初始化与-hud-配置)

初始化时，图标、拖放槽、外框、指示器分别有自己的局部时钟。无普通动画片段覆盖当前父帧的节点不参与绘制，只有标签的时间线可以继续显示。空槽隐藏整个图标组件，再按角色设置决定是否保留背景与键位文字。非空槽恢复图标组件，读取实际技能纹理，保留普通态外框。鼠标高光、连击、冷却和数量另由运行时状态决定。[组件结构](https://github.com/aers/FFXIVClientStructs/blob/1aaea81f65dd7fbd2e8302fdf947aa077fbf4ff6/FFXIVClientStructs/FFXIV/Component/GUI/AtkComponentIcon.cs) · [初始化实现](../src/FFXIVPatchParser.Desktop/UldBrowser.ActionBarState.cs)

Custom 的六种排列由时间线 #24 的标签 101–106 选择，对应帧 1、11、21、31、41、51。槽位、分页按钮和锁的位置直接取资源关键帧，不按等距网格猜坐标：

| 排列 | 资源尺寸 |
| --- | --- |
| 12 × 1 | 624 × 72 |
| 6 × 2 | 331 × 121 |
| 4 × 3 | 241 × 170 |
| 3 × 4 | 162 × 260 |
| 2 × 6 | 117 × 358 |
| 1 × 12 | 72 × 618 |

上游 HUDManager 的布局枚举与尺寸也吻合。[固定版本的 HotbarOptions](https://github.com/zacharied/FFXIV-Plugin-HudManager/blob/90306c336e2622403933741b1b021cdb7beb44a0/HUDManager/Structs/Options/HotbarOptions.cs)

选择「导入角色设置」并打开一个角色目录，即可在同一视口内查看十个普通快捷栏的排布。布局、槽位、显示开关、按键和图标分别来自下列文件。配置导入全程只读。

| 文件 | 本次支持与核对 |
| --- | --- |
| ADDON.DAT v105 | 外层类型为 0。在 `ADDN` 的 `Default` 数据集中读取活动布局编号及四套 HUD。每条 32 字节元素记录按元素键识别快捷栏，保存内容页、排列、宽高、缩放、百分比坐标、九点锚点、输入模式可见位和原始 Alpha。 |
| HOTBAR.DAT v4 | 外层类型为 2，载荷从文件 `0x10` 开始逐字节 XOR `0x31`；每条 8 字节是小端命令 ID、职业组、栏、格和类型。组 0 是共享存储，保留前 10 栏的 12 格；独立 PvP 组和十字热键栏未接入。 |
| COMMON.DAT | 读取明文 `HotbarLock`、`HotbarCommon01` 至 `HotbarCommon10`。按 HUD 保存的**内容页**决定使用共享组还是所选职业组；缺失或无效共享标记时允许手动选择存储组。 |
| CONTROL0.DAT | 键鼠模式按 `HotbarDispSetNum` 显示栏号，按 `HotbarEmptyVisible` 显示空槽背景与键位文字。`HotbarDispSetChangeType` 单独控制栏页切换，本次角色样本为 0。导入其他 HUD 时，按该布局自己的键鼠可见位判断整栏可见性。 |
| KEYBIND.DAT v101 | 读取普通栏的 120 个绑定名及其主、副键位。每个绑定保存游戏键码与修饰位。从首个已绑定键生成短标签，字母、数字、功能键、鼠标侧键及标点分别按游戏取名规则处理。 |
| MACRO.DAT v2 | 读取角色个人宏的存档图标编号与图标指令参数。参数可以是明文名称，也可以是带分组及行号的自动翻译词。读取过程不执行命令。 |
| GEARSET.DAT v109／v110 | 按套装编号读取记录中的职业，取得套装快捷方式图标。另可识别存档选中的套装职业。它对应配置保存时的套装，预览职业仍可切换。 |
| 父目录 FFXIV.CFG | 读取显示模式、窗口或全屏尺寸与 `UiHighScale`，用视口尺寸限制最高可用 UI 比例。 |

解析会核对已验证版本、类型、容量、已用长度与索引边界，不声称存在或验证了额外校验和。宏和套装的命令 ID 为 0 也可能有效，只有类型 0 视为空槽。Alpha 的 0 值在客户端加载时转换为 255，其他字节直接作为 Alpha；键鼠可见位单独决定是否绘制。[DAT 解析](../src/FFXIVPatchParser/ActionBarConfiguration.cs) · [HOTBAR 类型](https://github.com/aers/FFXIVClientStructs/blob/a318c0b058f99585f2a4a559dfb7ef7e01bacb92/FFXIVClientStructs/FFXIV/Client/UI/Misc/RaptureHotbarModule.HotbarSlotType.cs)

完整 HUD 的坐标按游戏视口的像素计算。先将百分比坐标乘以对应轴的像素数，再除以 100，得到栏的锚点位置。栏尺寸取存档宽高乘以栏缩放和全局 UI 比例。九点锚点按从左上到右下的顺序编号 0–8，分别从锚点位置减去零、半栏或整栏宽高，得到左上角。两轴最终都取 `floor(坐标 + 0.5)`。槽位和图标在这个布局框中的偏移由 ULD 决定。初次导入取存档的活动 HUD，切换布局后重新使用所选布局的位置与显示状态。[HUDManager 的锚点换算](https://github.com/zacharied/FFXIV-Plugin-HudManager/blob/90306c336e2622403933741b1b021cdb7beb44a0/HUDManager/Ui/Preview.cs) · [配置与坐标解析](../src/FFXIVPatchParser/ActionBarConfiguration.cs)

普通命令按当前构建的 EXH 列布局读取名称和图标。对个人宏，预览优先解析图标指令，覆盖已核实的自动翻译分组、动作、情感动作和标记，无法解析时回退到存档图标。套装按其保存的职业显示图标。存档提供的是静止状态，实时冷却、充能进度和战斗中的技能替换需要另行指定或观察。[扩展配置解析](../src/FFXIVPatchParser/ActionBarConfiguration.Profile.cs) · [图标字段与读取](../src/FFXIVPatchParser/LocalGameSource.ActionBarIcons.cs) · [导入与预览状态](../src/FFXIVPatchParser.Desktop/UldBrowser.ActionBar.cs)

自动翻译分组 22 的动作名会同时核对 `Action` 和 `GeneralAction`，例如「精制魔晶石」对应后者第 14 行。日文情感动作名当前另核实了两项：`Emote #15`「さようなら」与 `#172`「挨拶する」，其图标分别为 246215、246336，与国服同一行一致；这是已核实的有限别名，尚未覆盖任意跨语言宏名称。[日文 Emote 固定快照](https://github.com/xivapi/ffxiv-datamining/blob/a9f3a282a0e6070fdc0469b6d4e3e7ea17e16edf/csv/ja/Emote.csv)

本项目用一个国服简中角色目录及其父目录的显示配置复测，八份文件共读出 40 个 HUD 栏布局、43 组职业／共享存储、5,160 个普通槽位，其中 1,265 个槽位有命令。复现时选择活动 HUD 1、舞者（职业 38）、1920 × 1080 视口。全局比例为 100%，快捷栏 6、7 在键鼠模式下隐藏。其余八栏按栏号排列，非空槽数量依次为 9、10、10、11、0、12、11、0。共 63 个非空槽，涉及 12 个不同的个人宏和 11 个套装。栏 5、10 已启用，但本角色关闭了栏号和空槽背景，舞者的这两栏没有内容可绘制。

独立解析测试覆盖了活动 HUD、整数坐标、主键与修饰键、宏的自动翻译词、套装编号 0，以及缺少文件、未知版本、截断、重复槽、畸形布局和无效共享标记。此前单栏 WPF 探针另核对了六种排列的节点坐标、空槽与普通态图标、共享选择、隐藏栏和标签往返，读取前后 ADDON、HOTBAR、COMMON 三份文件的哈希相同。[客户端逐项核对](client-runtime.md#快捷栏初始化与-hud-配置)

### 快捷栏图层、标记与冷却预览

同一国服简中 7.58 构建中，`UpdateDrawNodeList`（RVA `0x66AA80`）从父节点的首个子节点开始，沿运行时的上一兄弟节点收集绘制顺序。对应到磁盘 ULD 是 `ChildNodeId` 后沿 `NextSiblingId` 遍历。图标组件先画图片节点 20，再画其上层容器 6 中的外框和文字；按文件数组顺序绘制会让图片错误地遮住外框。[节点收集与预览](../src/FFXIVPatchParser.Desktop/UldBrowser.xaml.cs)

宏标记沿用图标组件的节点 2／3。客户端 `SetIsMacro`（RVA `0x690C10`）置宏标记位，`UpdateIndicator`（`0x691956`）为第一个指示器选择标签 101。节点 3 对应 `IconA_Frame.tex` 切片 14，范围 `(192, 96, 18, 18)`，应绘制在右上角。它与技能图片分层，不能用修改图片本身代替。套装快捷方式由 RVA `0x7CD77D` 读取记录的职业，`0x7CD789` 直接返回 `62800 + 职业 ID`，右下角通过文本节点 9 显示一基套装编号。普通职业图标的其他系列不适用于该快捷方式。[宏与套装绘制](../src/FFXIVPatchParser.Desktop/UldBrowser.ActionBar.cs)

国服简中 7.58 的普通快捷栏使用图标组件 1001 的节点 11 绘制悬停外发光。组件接收鼠标进入事件时选择容器节点 6 的标签 2，时间线 5 从第 10 帧开始，节点 11 的时间线 7 在第 12 帧达到完整 Alpha。纹理来自 `IconA_Frame.tex` 切片 16，范围 `(240, 0, 72, 72)`。同一时间线的离开标签 4 在两帧内淡出。桌面预览在悬停时绘制这一原生切片，保留连击与冷却的独立图层。[悬停实现](../src/FFXIVPatchParser.Desktop/UldBrowser.ActionBarVisualFeedback.cs) · [图标组件事件](https://github.com/aers/FFXIVClientStructs/blob/a318c0b058f99585f2a4a559dfb7ef7e01bacb92/FFXIVClientStructs/FFXIV/Component/GUI/AtkComponentIcon.cs)

道具的 HQ 命令在原始 Item 行号上加 1,000,000。预览用基础行读取名称及图标编号，再按质量选普通或 `hq/` 纹理。以图标 20001 为例，本构建的两种 80 × 80 纹理有 3,210 个像素不同，HQ 纹理已包含高亮。缺少 HQ 纹理时使用普通图标，槽位提示仍标明 HQ。[道具质量与图标编号](../src/FFXIVPatchParser/LocalGameSource.ActionBarIcons.cs) · [图标路径](../src/FFXIVPatchParser/LocalGameSource.CharacterCreator.cs)

键鼠模式的翻页开关 `HotbarDispSetChangeType` 与栏号开关独立。关闭翻页时，箭头组件 1003／1004 进入标签 7 的禁用片段，图片透明度为零；关闭栏号仅隐藏编号节点 5。此前直接保留箭头普通态会多画出左侧箭头。

冷却预览使用技能表的 `Recast100ms`，并按客户端的整数百分比选择原生图集。以舞者的速行 `Action #7557` 为例，冷却 50 个 100 毫秒单位，即 5 秒。经过 3 秒为 60%，选择标签 24 起始帧 61，加上单精度 `81 × 0.60` 后截断，得到第 109 帧、`IconA_Recast.tex` 第 47 切片。大号倒计时使用节点 8 的运行时布局 `(4, 7, 40, 35)`、字体 3、字号 24。到期后还有 22 帧收尾动画。冲刺 `Action #3` 的冷却是 60 秒，不能用于复现这张速行截图。[冷却采样](../src/FFXIVPatchParser.Desktop/UldBrowser.ActionBarCooldown.cs) · [冷却时间轴与透明 PNG 导出](../src/FFXIVPatchParser.Desktop/UldBrowser.ActionBarPlayback.cs)

灰态、不可用乘号、道具数量和实际冷却不保存在上述角色目录中。客户端将图标不可用时的 RGB 乘以 50%，与 Alpha 分开；不可用文字是 `Addon #1011` 的普通乘号 `×`，填色 `#DE4040`、描边 `#640000`。这些瞬时状态需要预览输入或运行时观测，不能从静止配置推定。

在预览中选「界面布局」可按原始分辨率查看全部普通栏，显示缩放与 PNG 导出尺寸分开。选择「冷却预览 → 速行」，将时间轴拖到 3 秒，可检查剩余 2 秒的遮罩与数字。右键槽位可分别设置图标变暗、不可用标记；切换标签会保留预览参数，重新导入则清除临时槽位状态。[瞬时状态输入](../src/FFXIVPatchParser.Desktop/UldBrowser.ActionBarRuntime.cs)

2026-11-30 的离屏 WPF 验证确认六个有内容栏的屏幕原点全部匹配截图；首轮逐槽比对中，43 个高相关图标的最佳位移均为 `(0, 0)`，其中 15 个截图槽位约为 50% 乘色。数字键 1、2、3 的墨迹起点一致，正常技能图标内区的典型 RGB 平均绝对误差为 0.48–0.85（满量程 255）。套装的 11 张职业图标与 `62800 + 职业 ID` 的相关系数为 0.978–0.998。宏齿轮、套装编号、关闭翻页、冷却 3 秒取样、透明 PNG、临时灰态／标记、标签往返与重导入另经控件实际状态验证；导入前后八份源文件的 SHA-256 相同。当前仍有字母键字面、字体描边和半透明合成差异，不能据此声称整张游戏截图逐像素一致。

### 客户端时间线核对

同一国服构建的 `AtkTimeline` 按每秒 30 个帧索引采样，先根据动画标签确定活动片段，再由父时间推进子节点。客户端早于第一键时不返回新值；有下一键时按插值模式处理。已确认模式 2 的浮点关键帧按两段变速和中间的匀速段计算；`BasketBall.uld` 时间线 #15 可用来与线性插值对照。国服样本用桌面端实际取样函数复测，BasketBall #15 第 39、59 帧的 X 均为 −29，ActionBar #6 第 24 帧缩放约为 0.5、透明度为 141/255。国服 ActionBar 时间线 #1 包含标签 17、101 至 104；黑魔量谱时间线 #1 包含标签 17、101 及无名命令键。在离屏 WPF 控件上连接该构建，打开 ActionBar 主布局，选择时间线 #1 的标签 17：滑块定位第 1 帧，分支内有 12 个动画节点。切回全部时间线再拖到第 24 帧，12 个绑定 #6 的节点实际 Canvas.Opacity 均为 141/255。黑魔量谱默认布局选择同一标签时，定位第 1 帧，分支内有 21 个动画节点。桌面预览可手动选中有名标签，尚未模拟客户端事件选择、无名命令跳转及嵌套组件独立启动动画。见[反汇编结果](client-runtime.md#uld-时间线)。

### 黑魔法师元素量谱

国服简中构建 `2026.11.03.0000.0000` 的 `ui/uld/jobhudblm0.uld` 有 4 个纹理资源、43 个切片、11 个组件、97 条时间线。主布局根节点 #1 下，普通量谱是 #2 分支，简易量谱是 #33 分支。预览可以分别查看两条分支，或切到完整主布局检查所有节点。 [游戏运行时结构](https://ffxiv.wildwolf.dev/api/FFXIVClientStructs.FFXIV.Client.UI.AddonJobHudBLM0.html)

节点初始旋转用度，例如冰晶节点 #15、#16、#17 分别为 −64°、−44°、−26°。时间线 Rotation 关键帧用弧度，例如时间线 #9 从约 −1.571 过渡到 0。节点保存相对父节点的 X/Y、枢轴、缩放和初始可见标记。量谱的元素、层数和计时由游戏运行时数据选择，原始主布局与任一游戏截图的状态可能不同。 [节点和时间线读取](../src/FFXIVPatchParser.Desktop/UldBrowser.Timeline.cs)

## 快捷栏的原生字形

国服简中 `Addon #1042` 的 Ctrl、Alt、Shift 前缀依次为 `c`、`a`、`s`。2026-11-30 按用户提供的国际服日语截图重新核对，同三个修饰键显示为左上角的小 C、小 A 和上箭头，小键盘按键前有 3 × 3 点阵。国服构建 `2026.11.03.0000.0000` 的共用 `MiedingerMid_12.fdt` 使用 U+00A2、U+00AA、U+00A7 和 U+00BA 绘制这四个专用字形。复现时分别导入 Ctrl、Alt、Shift 与数字键、Shift+Q/E/R、小键盘加减的配置，再用该字体绘制并与截图对应槽位比对。十个标签的灰度相关系数为 0.88–0.98，国际服截图的具体构建未核实。预览工具栏默认选择「国际服（日语）」，所有已绑定按键使用该字体，包括保留显示的空槽。切换到「国服（简中）」后，组合键使用小写 `c/a/s` 和国服 `ChnAXIS_120.fdt`（资源缺失时使用 `AXIS_12.fdt`），单键仍使用 `MiedingerMid_12.fdt`。选择在当前桌面会话内保留。技能详情使用 Ctrl、Alt、Shift 和「小键盘」等可读名称。[键位标签格式](../src/FFXIVPatchParser/ActionBarConfiguration.Profile.cs) · [字体读取](../src/FFXIVPatchParser/LocalGameSource.UiFonts.cs) · [日语快捷键指南](https://jp.finalfantasyxiv.com/uiguide/know/know-hb/hotbar_shortcut.html) · [日语 Addon 导出](https://github.com/xivapi/ffxiv-datamining/blob/master/csv/ja/Addon.csv)

国服简中 7.58、构建 `2026.11.03.0000.0000` 的普通快捷栏使用 `ActionBarCustom.uld`。主布局 #5 是栏号，#20 是锁的容器。客户端在 RVA `0x15841F3` 取 #5，在 `0x1584720` 读当前栏和共享标志。共享栏把 1 至 10 加到 U+E08F，分别得到十个带方框的完整栏号字形。独立栏把十进制的每一位转为 U+E060 至 U+E069，第十栏由两个字形组成。用本机构建逐项绘制这 20 种组合，共享栏的进宽为 18 像素，独立单数字为 14，第十栏为 28。三者行高均为 24。[栏号结构](https://github.com/aers/FFXIVClientStructs/blob/a318c0b058f99585f2a4a559dfb7ef7e01bacb92/FFXIVClientStructs/FFXIV/Client/UI/AddonActionBarX.cs) · [本项目字形读取](../src/FFXIVPatchParser/LocalGameSource.UiFonts.cs)

键位文字在组件 #1005 的 #2 节点，位置 (15, 8)，范围 50 × 20，左侧垂直居中，资源字号 12、字体 1。客户端在 RVA `0x7D9291` 取短键名，用 Addon 第 1042 行组合修饰键；`0x158225C` 将槽的最终文本写入节点。同构建截图中，数字键 1、2、3 的字形高度均为 9 像素，与 `MiedingerMid_12.fdt` 的原尺寸覆盖范围一致。字母 Q 和鼠标键 M4 的截图笔画更窄，尚未定位造成差异的运行时条件。该 FDT 实际含 Q、M、4，单凭截图不能归因于缺字。

中央大号冷却数字由客户端切换图标组件 #1001 内的 #8。在 RVA `0x1116DD2` 开始的分支，节点改为 (4, 7, 40, 35)、水平垂直居中、字体 3、字号 24，并读取槽数字数组第 10 项。复现时分别读取 `common/font/ChnAXIS_180.fdt` 的共享与独立栏号、`common/font/MiedingerMid_12.fdt` 的数字 1 和 `common/font/TrumpGothic_23.fdt` 的数字 2。后两者的图集行高分别为 16 和 30，进宽分别为 12 和 8。客户端按目标字号除以 FDT 字号计算显示比例，中央倒计时因此以 24/23 倍绘制，数字键保持原尺寸。图集每四个通道合用一页 TEX，按 R、G、B、A 读覆盖率，再应用 FDT 的纵向偏移、进宽及字偶距。当前预览的单像素描边由覆盖率生成，尚未与客户端的合成结果逐像素对齐。[FDT 字段、字距和通道顺序](https://github.com/goatcorp/Dalamud/blob/d0e93484f99fdb7d58b3a2f22152cf108f3486ff/Dalamud/Interface/GameFonts/FdtReader.cs)

## 快捷栏与职业量谱演练

导入角色设置后，点击预览画布获取焦点，再按 `KEYBIND.DAT` 中的主键位或备用键位。也可左键点击技能。普通连击和状态条件分别驱动高亮。右键菜单或停留在技能上可打开详情。「重置」清除本次演练的计时、读条和量谱状态。[技能运行规则](action-runtime.md) · [预览输入](../src/FFXIVPatchParser.Desktop/UldBrowser.ActionBarInput.cs)

随 HUD 布局读取量谱和读条的记录。记录的名字键按 `CRC32(界面名 + "_a")` 计算，例如 `JobHudDNC0` 是 `0x90EAD514`，`_CastBar` 是 `0xECB29811`。界面布局使用记录的锚点、坐标、缩放、可见位和不透明度。量谱第一项设置的低位选择普通或简易分支。国服 7.58 的离线演练接入舞者和黑魔法师，以 100 级 PvE 为条件，数值和舞步按已核对的技能、状态及量谱规则演进。其他职业的设置可读取，独立的量谱规则仍需验证。读条显示施法进度与剩余时间。[布局解析](../src/FFXIVPatchParser/ActionBarConfiguration.cs) · [量谱与读条视图](../src/FFXIVPatchParser.Desktop/UldBrowser.ActionBarGauge.cs)

技能和特性说明分别来自同号的 `ActionTransient`、`TraitTransient`，状态说明来自 `Status`。详情卡保留图标、分行和 UIColor 颜色。以预览职业及 100 级读取 SeString 全局参数 68、69、72，支持条件内嵌文本和数值。例如舞者的 `Action #16004` 包含根据等级才显示的威力和追加效果。信息卡采用本项目布局，其他依赖运行时且尚未解析的文本分支会提示。[SeString 参数约定](https://dalamud.dev/plugin-development/sestring/#global-parameters) · [说明读取](../src/FFXIVPatchParser/LocalGameSource.ActionDetails.cs)

### 详情与 ULD 来源

国服简中 7.58 的 `ui/uld/actiondetail.uld` 主布局 #4 引用图标组件 #1002。组件的 #20 给出 40×40 的动作图标区域，#18 给出原生边框，使用部件组 #4 的切片 0。预览读取节点位置、尺寸、纹理 ID 和匹配主题，再把两层交给独立详情卡。状态使用 `Status.Icon`，原始资源入口打开 `ui/uld/status.uld` 检查状态栏。技能和特性共享 `ActionDetail` 资源。 [动作与特性类型](https://github.com/aers/FFXIVClientStructs/blob/a318c0b058f99585f2a4a559dfb7ef7e01bacb92/FFXIVClientStructs/FFXIV/Client/Enums/DetailKind.cs) · [资源读取与原始 ULD 入口](../src/FFXIVPatchParser.Desktop/UldBrowser.ActionDetails.cs)

快捷栏悬停与详情页共用 `ActionDetailCard`。完整视图可跳到已验证的连击前置或关联状态。该控件接收数据记录、图标元素和可选的跨行导航回调，后续可嵌入 Benchmark 的汇编或伪代码视图。 [详情卡控件](../src/FFXIVPatchParser.Desktop/ActionDetailCard.cs) · [Benchmark 研究待办](../TODO.md)
