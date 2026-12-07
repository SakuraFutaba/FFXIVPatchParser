# 代码编辑器的配色与高亮

2026-12-07 核对 VS Code 1.147.0（`8a14f0cc1b08d531eb83255ea3764ae22aa932b5`）、C# 扩展 11.10.7 和 indent-rainbow 8.4.0。界面以亮底显示，采用当前 Dark 2026 对应的 **Light 2026**。这项显示逻辑不依赖游戏构建或资源语言。

## 配色来源

主题按 `2026-light.json → light_modern.json → light_plus.json → light_vs.json` 继承。选色时先核对 C# 语言服务器上报的语义类别，再用 VS Code 的 TextMate scope 回退规则解析主题；更具体的 scope 优先，具体程度相同时采用后面的规则。

C# 使用 `string` 和 `number`，分别回退到 `string` 和 `constant.numeric`。继承主题中的 `stringLiteral`、`numberLiteral` 选择器并不匹配这两个名称。字段由 C# 扩展映射为 `entity.name.variable.field.cs`，继承的 `entity.name.variable` 比 Light 2026 的 `entity.name` 更具体，因此字段保留蓝色。

| 类别 | 代表性 scope | Light 2026 前景色 |
| --- | --- | --- |
| 普通文字、标点 | 无额外分类 | `#202020` |
| 局部变量、属性 | `variable.other.readwrite`、`variable.other.property` | `#1F2328` |
| 参数 | `variable.parameter` | `#953800` |
| 字段 | `entity.name.variable.field.cs` | `#001080` |
| 常量、枚举成员 | `variable.other.constant`、`variable.other.enummember` | `#0550AE` |
| 数值 | `constant.numeric` | `#098658` |
| 关键字 | `keyword` | `#CF222E` |
| 控制流关键字 | `keyword.control` | `#AF00DB` |
| 函数、方法、扩展方法 | `entity.name.function` 及其子 scope | `#8250DF` |
| 类、结构体、接口、枚举、泛型参数、命名空间 | `entity.name.type`、`entity.name.namespace` | `#267F99` |
| 字符串 | `string` | `#0A3069` |
| 转义字符 | `constant.character.escape.cs` | `#EE0000` |
| 预处理指令 | `meta.preprocessor` | `#0000FF` |
| 运算符 | `keyword.operator` | `#000000` |
| 注释 | `comment` | `#6E7781` |

C++ 采用上述配色，通过 FFCS 类型目录补充类型识别，并在可识别的函数作用域内为参数引用延续参数色。复杂模板、函数指针、尾置限定符和局部变量遮蔽仍受词法识别限制，没有完整 C++ 语义服务器的消歧能力。汇编保留独立的编码分类，采用下述融合色板。

实现：[共用色板](../src/FFXIVPatchParser.Desktop/CodeEditorPalette.cs)、[C++ 词法规则](../src/FFXIVPatchParser.Desktop/CppCodeHighlighting.xshd)、[类型与参数补充](../src/FFXIVPatchParser.Desktop/CppSemanticColorizer.cs)、[汇编分类](../src/FFXIVPatchParser.Desktop/AssemblySyntaxText.cs)。

## 汇编配色与双向高亮

汇编采用原有编码分类与 Light 2026 的部分颜色，避免把寻址编码和数值合并成同色。

| 类别 | 颜色 |
| --- | --- |
| 操作码、普通助记符 | 深蓝 `#224D98` |
| 寄存器、ModR/M 和 SIB 编码 | 紫色 `#6B3D96` |
| 数值 | 绿色 `#097E52` |
| 地址 | 棕色 `#9C5700` |
| 跳转、调用、返回等控制流 | 亮紫 `#AF00DB` |
| 函数 | `#8250DF` |
| 类型、字段 | `#267F99`、`#001080` |
| 实例、静态数据、虚表 | `#00696C`、`#08705A`、`#842E68` |
| 字符串、注释 | `#A31515`、`#666F79` |

地址列可独立高亮。字节列和内容列按真实操作数及编码字段建立双向关系，例如 `FF 15 EC 95 10 02` 的四字节位移与方括号中的导入符号同时高亮。`FF /2` 的 ModR/M 同时选择 `call`，因此助记符也与相应共享编码关联。REX、ModR/M、SIB 等共享字段允许对应多个范围，两段立即数按各自的偏移和长度区分。缺少明确对应关系时保留来源侧范围。

「初值」及其后附加信息按注释着色，不参与悬停高亮或指令提示的命中。高亮边缘裁掉空白与中点，正文中的初值采用标准分号注释，引用计数前使用空白分隔。注释和选择复制仍保留原始内容。粘滞标题在实际列宽或可见范围发生变化时安排刷新，拖动分隔条、键盘调宽与重置列宽共用同一路径。

实现：[编码关系](../src/FFXIVPatchParser/ClientInstructionHighlightMap.cs)、[格式化元数据](../src/FFXIVPatchParser/ClientFunctionIndex.Formatting.cs)、[双向范围](../src/FFXIVPatchParser.Desktop/ExeFunctionResearchView.AssemblyHover.cs)、[列宽同步](../src/FFXIVPatchParser.Desktop/ExeFunctionResearchView.AssemblyColumns.cs)。

## 字符串按值显示

已识别的字符串数据行、汇编引用、C++ 符号替换和引用面板标题直接显示带引号的字符串值。反斜杠、引号、制表符和换行符转义后显示。判断依据是字符串索引中的真实地址，不根据名字是否以 `a` 开头猜测；操作数继续保留地址与编号，供汇编跳转和字节联动使用。

实现：[字符串读取](../src/FFXIVPatchParser/ClientFunctionIndex.ImageStrings.cs)、[映像字符串索引](../src/FFXIVPatchParser/ClientFunctionIndex.Image.cs)、[C++ 符号显示](../src/FFXIVPatchParser.Desktop/ExeFunctionResearchView.Symbols.cs)。

## 选区、当前行与语义范围

C++ 引用计数采用 CodeLens 的位置规则，放在函数声明上方，与声明的第一个非空白字符对齐。引用计数随正文滚动，不占源码行号。函数签名滚出视口后，粘滞标题只显示声明，滚回原声明时收起。标题使用实际显示的代码与数字格式，并随编辑器水平滚动。[VS Code CodeLens 源码](https://github.com/microsoft/vscode/blob/main/src/vs/editor/contrib/codelens/browser/codelensWidget.ts) · [本项目的引用显示](../src/FFXIVPatchParser.Desktop/CppCodeEditor.ReferenceLens.cs)

文档注释与悬停卡片中的 `@param`、`@return` 标签为蓝色 `#0550AE`，参数名沿用代码中的棕色 `#953800`。普通注释和说明正文沿用各自的配色。

C++ 的 `Ctrl+F` 和 EXE 的 `Alt+T` 复用查找输入框的样式。区分大小写、全字匹配和正则使用 Codicons，放在 C++ 的输入框内。前后导航与关闭使用同一套图标按钮，EXE 的文本查找另外提供查找图标。[查找框源码](https://github.com/microsoft/vscode/blob/main/src/vs/base/browser/ui/findinput/findInput.ts) · [Codicons](https://github.com/microsoft/vscode-codicons/tree/main/src/icons)

- 范围选中使用 3 DIP 的连续圆角轮廓，选区内保留语法前景。Light 2026 的活动、非活动选区分别为 `#0069CC40`、`#0069CC1A`。颜色写法为 VS Code 的 `RRGGBBAA`，转换为 WPF 时须调整为 `AARRGGBB`。
- 只有空选区显示当前行。Light 2026 设置了 `#EAEAEA40` 背景、没有显式指定当前行边框，VS Code 在这种情况下不绘制默认边框。
- 鼠标提示对应范围使用 `#00000015`。与光标所在标识符命中同一范围时，保留光标高亮。范围裁掉两侧的空格、制表符等空白，保留文字内部的空白。滚动、隐藏或替换文本时清除旧的指针范围。
- 光标紧邻括号时高亮配对括号，处于括号内部时高亮最近包围它的一对。C++ 支持 `Ctrl+Shift+\` 跳到配对括号。注释、字符和字符串中的括号不参与配对。
- 汇编选区只计算已实现的可见行，背景绘在字形下方。滚动列的高亮按单元格可见边界裁剪，避免盖住冻结的地址列。

实现：[C++ 高亮层](../src/FFXIVPatchParser.Desktop/CppCodeEditor.Visuals.cs)、[括号索引](../src/FFXIVPatchParser.Desktop/CppBracketIndex.cs)、[汇编选区](../src/FFXIVPatchParser.Desktop/ExeFunctionResearchView.TextSelection.cs)、[语义范围](../src/FFXIVPatchParser.Desktop/ExeFunctionResearchView.EditorVisuals.cs)。

## 汇编与 C++ 导航

在 SqPack 代码工作区按 `Tab`，用当前标签判断函数。焦点在 C++ 正文时，根据当前行已有的指令地址跳到汇编。一个伪代码行可以对应多条机器码，从汇编进入时保留原指令地址，光标仍在同一行就可以往返。焦点在标签栏或目录等处、或当前没有对应指令时，定位函数声明。从汇编选中的函数声明按 `Tab`，定位同一函数的 C++ 声明。文本输入框和 C++ 查找框保留原有 Tab 行为。[Tab 切换](../src/FFXIVPatchParser.Desktop/ExeFunctionResearchView.Cpp.cs)

代码工具栏的前进、后退共用一组位置历史，记录 EXE 构建、汇编地址或 C++ 函数和指令位置。双击汇编普通指令时，在目录里显示所属函数，同时保留右侧位置。双击跳转行或明确的地址操作数时跳到目标。节和函数的折叠箭头在收起时朝右，展开时朝下。[代码位置历史](../src/FFXIVPatchParser.Desktop/ExeFunctionResearchView.CodeHistory.cs)

## 同名高亮与行距

C++ 伪代码和类型定义使用同一套标识符高亮。空选区按完整标识符和大小写匹配。光标所在片段用活动选区色 `#0069CC40` 突出，其他同名位置用 `#0069CC26`。VS Code 在有语言服务时可消歧符号；项目按文本匹配伪代码，同名的不同成员也会一起高亮。[VS Code 文本匹配](https://github.com/microsoft/vscode/blob/8a14f0cc1b08d531eb83255ea3764ae22aa932b5/src/vs/editor/contrib/wordHighlighter/browser/textualHighlightProvider.ts) · [Light 2026 色板](https://github.com/microsoft/vscode/blob/8a14f0cc1b08d531eb83255ea3764ae22aa932b5/extensions/theme-defaults/themes/2026-light.json)

单行选区最长处理 200 个 UTF-16 单元，跳过纯空白。其他匹配使用 `#0069CC15`，沿用查找框的大小写和全字匹配选项，选区始终按原文匹配。只匹配并绘制当前可见行，滚动后补绘新进入视口的行。[VS Code 选区匹配](https://github.com/microsoft/vscode/blob/8a14f0cc1b08d531eb83255ea3764ae22aa932b5/src/vs/editor/contrib/multicursor/browser/multicursor.ts) · [项目实现](../src/FFXIVPatchParser.Desktop/CppCodeEditor.WordHighlights.cs)

C++ 正文的自动行高使用 VS Code 的 Windows 规则，按字号的 1.35 倍取整。同步 VS Code 设置时读取 `editor.lineHeight` 及 `[cpp]` 覆盖。小于 8 的正数按字号倍率计算，至少 8 的值直接用作行高。遇到字体的自然行高更大时，WPF 保留足够空间显示字形。本机设置下，Fira Code 16 的正文行高从约 19.7 DIP 增至 22 DIP。[VS Code 行高计算](https://github.com/microsoft/vscode/blob/8a14f0cc1b08d531eb83255ea3764ae22aa932b5/src/vs/editor/common/config/fontInfo.ts) · [项目行距计算](../src/FFXIVPatchParser.Desktop/FontPreferences.cs)

## 跨构建 C++ 对照

在设置中连接国服 7.59、填写 Benchmark 目录并开启 Benchmark 模式后，从「Patch → 代码」查看两侧 C++ 或汇编。各侧 EXE 与其配套 SqPack 用于符号和反编译。两侧的 Action、Status、Trait、ClassJob 和 LogMessage 提示使用国服 7.59 数据，例如 `RaptureLogModule::ShowLogMessage(this, 3889)` 会显示 `/petsize` 的说明。右键可打开对应的 ULD 详情。判断 Benchmark 行是否增删或编号是否改变时，检查其实际表和 EXE。[双构建数据源](../src/FFXIVPatchParser.Desktop/ClientComparisonSources.cs) · [卡片与 ULD 入口](../src/FFXIVPatchParser.Desktop/ComparisonActionCards.cs)

`ActionManager::GetActionParamValue(176)` 的实参按 ActionParam 行号解释。悬停显示当前构建的 Value、ValuePvP 与回退说明，调用处同时显示默认注释。界面把行ID放在第一列，因此第二列 Value 对应 EXH 原始第0列。参数的单位由调用点决定：乘100可能换算为毫秒，用于除100的比例计算时是百分数，不能给整张表统一标为时间。Patch两侧各用自己的SqPack，某侧缺行时保留缺失状态。定义见[ActionParam](../src/FFXIVPatchParser/Definitions/ActionParam.json)，构建参数实值见[Benchmark动作机制](benchmark-evercold-action-mechanics.md#参数与表的证据)。

默认先看左侧人工核验的函数。两侧各自优先显示人工稿，缺少人工稿时可按已定位入口用 Ghidra 生成。右侧地址尚未定位时保留左侧内容，并提供「指定 RVA」。双栏独立编号和水平滚动，垂直滚动同步。差异行、行内范围、空白对齐行分别对应 VS Code 的行装饰、文本装饰和 view zone。Light 2026 行内色为删除 `#AD070726`、新增 `#587C0C26`，整行和斜纹沿用亮色默认值。右沿标出差异位置，点击可跳转。汇编对照仍可通过工具栏切换。[VS Code 装饰](https://github.com/microsoft/vscode/blob/8a14f0cc1b08d531eb83255ea3764ae22aa932b5/src/vs/editor/browser/widget/diffEditor/components/diffEditorDecorations.ts) · [行对齐和滚动](https://github.com/microsoft/vscode/blob/8a14f0cc1b08d531eb83255ea3764ae22aa932b5/src/vs/editor/browser/widget/diffEditor/components/diffEditorViewZones/diffEditorViewZones.ts) · [Light 2026](https://github.com/microsoft/vscode/blob/8a14f0cc1b08d531eb83255ea3764ae22aa932b5/extensions/theme-defaults/themes/2026-light.json)

## 彩虹括号与缩进

彩虹括号固定开启，按嵌套层级轮换 `#0431FA`、`#319331`、`#7B3814`。设置页只提供「彩虹缩进」开关，默认开启，切换后立即刷新并持久保存。

缩进背景沿用 indent-rainbow 的 classic 默认四色：`rgba(255,255,64,0.07)`、`rgba(127,255,127,0.07)`、`rgba(255,127,255,0.07)`、`rgba(79,236,236,0.07)`。按实际字符布局计算色块宽度，并跟随水平滚动。代码装载时根据代码块缩进推断 2、4 或 8 空格，缺少证据时使用 4；绘制时只处理可见行。

这四种颜色由插件自身提供，Light 2026 只定义了 VS Code 自带的缩进参考线。插件默认的 `errorColor` 是 `rgba(128,32,32,0.6)`，在白底上约为 `#B37979`。国服 7.59 的 `GetSpellIdForAction` 有一行 `&&` 后的续行缩进了 11 个空格，基础缩进为 2，旧版因此给整段行首留白加上了褐红色。本项目的只读伪代码和类型视图只用四色提示缩进深度，制表符按实际制表位绘制，最后一组只画到行首留白的末尾。[插件默认设置](https://github.com/oderwat/vscode-indent-rainbow/blob/master/package.json#L64-L109) · [插件缩进判定](https://github.com/oderwat/vscode-indent-rainbow/blob/master/src/extension.ts#L199-L258)

Ghidra 伪代码在编辑器中每层显示 4 个空格。块内续行保留相对于语句的对齐距离。原始行和汇编地址用于匹配已有行注释与跳转。[Ghidra 伪代码显示](../src/FFXIVPatchParser.Desktop/ExeFunctionResearchView.Cpp.cs)

实现：[缩进背景](../src/FFXIVPatchParser.Desktop/CppCodeEditor.IndentRainbow.cs)、[缩进设置](../src/FFXIVPatchParser.Desktop/EditorVisualPreferences.cs)。

## 复核方式与验证范围

在同一函数的 C++ 与汇编间切换，分别检查空选区、多行拖选、失焦、括号旁与括号内部、函数或游戏数据提示；在汇编中再检查横向滚动和跨冻结列选区。类型预览使用同一 C++ 控件，检查类型提示、字段和枚举声明。关闭彩虹缩进后，缩进底色应消失，括号颜色与配对高亮继续存在。

融合汇编色板的正文色在白底上的对比度均大于 4.5。使用项目现有 Iced 1.21 解码库核对过导入调用、两段立即数、同名基址与索引、REX 低字节寄存器、重复前缀和 VEX 寄存器的字段信息。

同名高亮与行高已通过 Windows WPF 控件回归，覆盖大小写、标识符边界、部分选区、滚动后的匹配、普通与中文行、空行、行尾光标和引用计数定位。10,002 行测试文档在首尾和多处中间行的定位均成功，每屏只生成 17–18 行。

## 上游参考

- [VS Code Light 2026](https://github.com/microsoft/vscode/blob/main/extensions/theme-defaults/themes/2026-light.json)
- [VS Code 标准语义类别](https://github.com/microsoft/vscode/blob/main/src/vs/platform/theme/common/tokenClassificationRegistry.ts)
- [Roslyn 语义 token 映射](https://github.com/dotnet/roslyn/blob/ce55309b0350c82e1b16db4d0468e151d2c7cf0e/src/LanguageServer/Protocol/Handler/SemanticTokens/SemanticTokensSchema.cs)
- [VS Code 选区轮廓](https://github.com/microsoft/vscode/blob/main/src/vs/editor/browser/viewParts/selections/selections.ts)与[圆角样式](https://github.com/microsoft/vscode/blob/main/src/vs/editor/browser/viewParts/selections/selections.css)
- [VS Code 当前行高亮](https://github.com/microsoft/vscode/blob/main/src/vs/editor/browser/viewParts/currentLineHighlight/currentLineHighlight.ts)
- [VS Code 括号配对](https://github.com/microsoft/vscode/blob/main/src/vs/editor/contrib/bracketMatching/browser/bracketMatching.ts)与[悬停范围](https://github.com/microsoft/vscode/blob/main/src/vs/editor/contrib/hover/browser/contentHoverRendered.ts)
- [indent-rainbow](https://github.com/oderwat/vscode-indent-rainbow)
