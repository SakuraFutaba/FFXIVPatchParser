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
- 独立 WPF 探针成功加载 6 个纹理，展开主布局组件后绘制 123 个图片节点，另有 77 个文本、九宫格或动态节点未渲染。渲染结果可辨认出 12 格快捷栏；显示隐藏节点会叠加本应由运行时选择的状态，因此高亮可能重叠。
- `actioncontents.uld` 包含 5 个组件、64 条时间线。节点通过 `TimelineId` 关联同一 ULD 中的时间线。两个样本都包含分段的缩放和透明度轨道；部分片段只有标签或颜色轨道。

数量来自直接调用本项目使用的 Lumina 读取结果；尚未逐帧与游戏内动画画面比对。

## 当前预览范围

ULD 浏览器提供主题与原版纹理对照、切片预览、路径复制及结构字段浏览。静态合成会展开组件引用并应用父子坐标、缩放、旋转和透明度。打开「显示隐藏节点」可检查尚未激活的布局。 [数据入口](../src/FFXIVPatchParser/LocalGameSource.Uld.cs) · [ULD 控件](../src/FFXIVPatchParser.Desktop/UldBrowser.xaml.cs)

文件下拉列出当前 `ui` 容器索引中已有经过验证名称的 ULD，并补入实际存在的 ActionBar 样本。启动连接 SqPack 后在后台准备路径列表，打开页面后才读取当前 ULD。可用上一项、下一项遍历，也可直接输入尚未列出的名称。

布局预览按初始图片边界居中，拖动时间线时保留同一个视图位置。「节点边框和 ID」默认关闭，打开后可检查各节点范围。当前布局或组件包含可预览的轨道时，可以拖动滑块或用左右按钮逐帧查看。「恢复初始帧」会清除对节点位置、旋转、缩放和透明度的动画取样。无可预览轨道时，时间线保留原位并禁用。

当前按 `FrameData.StartFrame/EndFrame` 选择片段，对位移、旋转、缩放和透明度按帧取样。首键之前保留节点初始值。模式 0 保持前值，模式 1 线性插值，模式 2 对已核实的参数范围按分段速度积分。透明度按无符号字节截断。播放按钮按每秒 30 帧推进当前布局，手动拖动滑块时暂停。选择资源标签可定位到该时间线的有名关键帧。预览将同一帧位置传给该时间线的所有实例及其子树（含组件内部节点），其他分支恢复初始姿态。选择「全部时间线」可继续逐帧检查整个布局。颜色轨道、文本表引用、动态技能图标、九宫格及裁切规则仍可在结构页检查。 [Lumina 关键帧结构](https://github.com/NotAdam/Lumina/blob/master/src/Lumina/Data/Parsing/Uld/Keyframes.cs)

### 客户端时间线核对

同一国服构建的 `AtkTimeline` 按每秒 30 个帧索引采样，先根据动画标签确定活动片段，再由父时间推进子节点。客户端早于第一键时不返回新值；有下一键时按插值模式处理。已确认模式 2 的浮点关键帧按两段变速和中间的匀速段计算；`BasketBall.uld` 时间线 #15 可用来与线性插值对照。国服样本用桌面端实际取样函数复测，BasketBall #15 第 39、59 帧的 X 均为 −29，ActionBar #6 第 24 帧缩放约为 0.5、透明度为 141/255。国服 ActionBar 时间线 #1 包含标签 17、101 至 104；黑魔量谱时间线 #1 包含标签 17、101 及无名命令键。在离屏 WPF 控件上连接该构建，打开 ActionBar 主布局，选择时间线 #1 的标签 17：滑块定位第 1 帧，分支内有 12 个动画节点。切回全部时间线再拖到第 24 帧，12 个绑定 #6 的节点实际 Canvas.Opacity 均为 141/255。黑魔量谱默认布局选择同一标签时，定位第 1 帧，分支内有 21 个动画节点。桌面预览可手动选中有名标签，尚未模拟客户端事件选择、无名命令跳转及嵌套组件独立启动动画。见[反汇编结果](client-runtime.md#uld-时间线)。

### 黑魔法师元素量谱

国服简中构建 `2026.11.03.0000.0000` 的 `ui/uld/jobhudblm0.uld` 有 4 个纹理资源、43 个切片、11 个组件、97 条时间线。主布局根节点 #1 下，普通量谱是 #2 分支，简易量谱是 #33 分支。预览可以分别查看两条分支，或切到完整主布局检查所有节点。 [游戏运行时结构](https://ffxiv.wildwolf.dev/api/FFXIVClientStructs.FFXIV.Client.UI.AddonJobHudBLM0.html)

节点初始旋转用度，例如冰晶节点 #15、#16、#17 分别为 −64°、−44°、−26°。时间线 Rotation 关键帧用弧度，例如时间线 #9 从约 −1.571 过渡到 0。节点保存相对父节点的 X/Y、枢轴、缩放和初始可见标记。量谱的元素、层数和计时由游戏运行时数据选择，原始主布局与任一游戏截图的状态可能不同。 [节点和时间线读取](../src/FFXIVPatchParser.Desktop/UldBrowser.Timeline.cs)
