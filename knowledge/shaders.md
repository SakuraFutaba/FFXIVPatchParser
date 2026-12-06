# Shader 资源、模型材质与预览

## 模型怎样引用着色器

SqPack 将 `shader` 划归 `05` 类别。模型 `.mdl` 记录网格使用的材质槽和材质名，具体 `.mtrl` 还要结合模型所在目录与材质变体定位。材质记录着色器包名、纹理路径、采样器与纹理槽的映射、材质键和常量覆盖。Windows DX11 客户端通过 `shader/sm5/shpk/<包名>` 读取 `.shpk`，所以 `chara/`、`bg/` 和 `bgcommon/` 下的材质都可以引用独立 `shader` 类别中的包。 [SqPack 类别](../src/FFXIVPatchParser/LocalGameSource.ModelPaths.cs) · [项目材质读取](../src/FFXIVPatchParser/LocalGameSource.Models.Materials.cs) · [Penumbra 的 MTRL 读取](https://raw.githubusercontent.com/Ottermandias/Penumbra.GameData/main/Files/Materials/MtrlFile.cs)

SHPK 包含各阶段的编译程序、资源声明、材质常量字段与默认字节、系统键、场景键和材质键。游戏按系统、场景、材质和子视图键的组合选择节点，再由渲染通道选择节点中的程序索引。MTRL 的材质键和常量覆盖包里的默认值。包级资源声明汇总了多个变体需要的资源，包含骨骼矩阵、光照缓冲和其他运行时资源。要确定一个通道的实际绑定，需要读取选定程序的资源表。 [Penumbra 的 SHPK 读取](https://github.com/Ottermandias/Penumbra.GameData/blob/main/Files/ShpkFile.cs#L120-L218) · [节点与通道结构](https://github.com/Ottermandias/Penumbra.GameData/blob/main/Files/ShpkFile.cs#L827-L872)

`.shcd` 是独立的已编译着色器资源。模型材质的包名解析走 `.shpk`，当前读取器针对这条依赖。 [VFXEditor 支持的文件类型](https://github.com/0ceal0t/Dalamud-VFXEditor#supported-file-types) · [项目 SHPK 读取](../src/FFXIVPatchParser/LocalGameSource.Shaders.cs)

## 本地复现

在简体中文客户端构建 `2026.11.03.0000.0000` 中，用 `ReadModelPreview` 读取 `chara/human/c0101/obj/hair/h0001/model/c0101h0001_hir.mdl`。其 `material/v0001/mt_c0101h0001_hir_a.mtrl` 同时引用 `hair.shpk` 和 `c0101h0001_hir_norm.tex`。人脸模型 `chara/human/c0101/obj/face/f0001/model/c0101f0001_fac.mdl` 则按材质槽分别引用 `skin.shpk`、`iris.shpk`、`hair.shpk` 等包。 [项目模型读取](../src/FFXIVPatchParser/LocalGameSource.Models.cs)

以同一安装的 SqPack 调用 `ReadShaderPackage("bg.shpk")`，再用返回的 `Path` 调用一次。两次取得同一份包级元数据。对下表的 11 个包重复验证，文件头均为 `ShPk`、版本 `0x0E01`、目标 `DX11`，首个顶点程序的正文带 `DXBC` 标记，程序版本为 `vs_5_0`。使用不存在的包名会报告缺失。此处的程序数和节点数来自包头。 [项目 SHPK 读取](../src/FFXIVPatchParser/LocalGameSource.Shaders.cs)

| 包名 | 顶点程序 | 像素程序 | 节点 | 材质键 | 采样器 | 纹理声明 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| `bg.shpk` | 56 | 3850 | 9244 | 4 | 12 | 15 |
| `bgprop.shpk` | 70 | 138 | 558 | 1 | 10 | 14 |
| `bguvscroll.shpk` | 22 | 202 | 206 | 2 | 12 | 15 |
| `bgcolorchange.shpk` | 9 | 12 | 13 | 1 | 7 | 7 |
| `character.shpk` | 176 | 1038 | 12560 | 4 | 15 | 30 |
| `characterlegacy.shpk` | 64 | 1740 | 3136 | 4 | 13 | 25 |
| `hair.shpk` | 192 | 200 | 1664 | 4 | 11 | 22 |
| `iris.shpk` | 72 | 96 | 288 | 3 | 10 | 22 |
| `skin.shpk` | 72 | 384 | 704 | 3 | 13 | 30 |
| `water.shpk` | 19 | 777 | 1728 | 6 | 17 | 19 |
| `river.shpk` | 4 | 79 | 144 | 7 | 13 | 13 |

`bg.shpk` 的解压数据为 90,101,224 字节。读取器从数据中取出包级声明和材质参数默认值，按路径缓存，供引用同一个包的材质复用。 [项目 SHPK 读取](../src/FFXIVPatchParser/LocalGameSource.Shaders.cs)

## Alpha 在场景材质中的用法

在同一构建读取格里达尼亚旧街（`TerritoryType#133`）的场景材质。`bg/ffxiv/fst_f1/twn/common/material/f1t0_p1_trea3_h.mtrl` 使用 `bg.shpk`，材质键 `0xA9A3EE25` 覆盖为 `0x72AAA9AE`，对应 `ApplyAlphaTestOn`。这张树叶颜色纹理包含 45,181 个 Alpha 为 0 的像素和 4,412 个 Alpha 介于 0 与 255 之间的像素。场景中使用 `bgprop.shpk` 的 `f1t0_p1_trea3_b.mtrl` 有同一键值。四个已检查的场景包 `bg`、`bgprop`、`bguvscroll` 和 `bgcolorchange` 都把该键默认设为 `0x5D146A23`，把 `g_AlphaThreshold`（`0x29AC0223`）默认设为 `0.0`。项目先查材质覆盖，再看包默认值。树叶材质和 `TerritoryType#1369` 的 `bg/ffxiv/fst_f1/dun/f1de/material/f1de_se_stk01a.mtrl` 都覆盖为阈值 `0.5`。 [Meddle 着色器符号](https://github.com/PassiveModding/Meddle/blob/main/Meddle/Meddle.Formats/Constants/Names.cs) · [项目 Alpha 材质解析](../src/FFXIVPatchParser/LocalGameSource.MaterialAlpha.cs)

Alpha test 按阈值舍弃片元，适合树叶的镂空边界。Alpha blending 按透明度混合前景与背景，仍需处理深度和绘制顺序。TexTools 将 MTRL 低 16 位标志的 `0x10` 标为 `EnableTranslucency`。同一张颜色贴图的 Alpha 也可能供着色器作为遮罩，具体用途取决于包、材质键和选定的通道。预览根据包和材质的元数据识别已验证的场景镂空材质。 [场景纹理采样器](../src/FFXIVPatchParser/LocalGameSource.TerritoryTextures.cs) · [TexTools 材质标志](https://github.com/TexTools/xivModdingFramework/blob/master/xivModdingFramework/Materials/DataContainers/XivMtrl.cs#L37-L45)

## 角色着色器的发片遮罩

在国服简中 `2026.11.03.0000.0000` 打开希瓦模型 `chara/monster/m0640/obj/body/b0001/model/m0640b0001.mdl`，选中使用 `characterlegacy.shpk` 的材质。其基色和法线贴图的 Alpha 都是 255，发片遮罩存于法线贴图的蓝色通道。该通道有 93,366 个零值和 77,805 个中间值。材质将 `g_AlphaThreshold` 覆盖为 `0.5`，两个材质的标志分别为 `0x0D` 和 `0x1D`。 [材质和采样器读取](../src/FFXIVPatchParser/LocalGameSource.MaterialAlpha.cs)

Penumbra 的 `ProcessCharacterNormalOperation` 也读取法线蓝色作为角色材质不透明度。它对 `hair.shpk` 使用不同通道，皮肤法线的 Alpha 则可用于光照和湿润效果。当前预览只在 `character.shpk` 和 `characterlegacy.shpk` 有基色和可读法线采样器时应用这一规则，避免用错其他材质的通道。原始贴图仍可查看。 [Penumbra 材质导出](https://github.com/xivdev/Penumbra/blob/testing/Penumbra/Import/Models/Export/MaterialExporter.cs)

模型和地图共用 UV 遮罩裁切。模型预览中，新顶点保存原三角形的重心坐标，播放动作时先蒙皮原顶点，再更新裁切边界。希瓦样本由 23,386 增至 26,425 个顶点，完整覆盖的三角形直接复用。`m0001` 的法线蓝色全为 255，修复前后离屏图逐像素一致。发丝轮廓仍用 64 格遮罩近似，半透明区域受 WPF 混合限制。 [预览裁切与重心映射](../src/FFXIVPatchParser.Desktop/PreviewAlphaGeometry.cs) · [模型预览](../src/FFXIVPatchParser.Desktop/ModelPreview.xaml.cs)

同一构建打开树妖 `m0027b0001.mdl`，叶片材质 `b` 的 3,549 个顶点经 64 格遮罩裁切生成 1,546,175 个顶点和 543,388 个三角面，单次裁切约 931 毫秒。动画网格的裁切顶点数超过预算时保留原网格，并用全分辨率透明纹理应用阈值。同一材质保留 3,549 个顶点、1,183 个三角面，准备耗时 30–37 毫秒，其他两个遮罩材质仍用裁切。回退网格中重叠细叶的深度遮挡可能与游戏不同。以上是网格准备时间，桌面呈现帧率需单独测量。[顶点预算与回退](../src/FFXIVPatchParser.Desktop/PreviewAlphaGeometry.cs)

亚人预览仍用最多 64 格的遮罩，裁切时把相邻行的相同覆盖区间合为矩形。国服简中同一构建中，陆行鸟 `ModelChara #1` 的五个网格从 22,482 个顶点、15,168 个三角面降到 14,779 个顶点、11,246 个三角面。`ModelChara #7` 从 18,641 个顶点、12,457 个三角面降到 11,487 个顶点、9,012 个三角面。对两种模型各取真实待机的第 0、26 帧，并在固定机位绘制 600 × 600 离屏图。以 Alpha 大于 10 作为覆盖判定，陆行鸟两帧的覆盖一致，#7 的第二帧差 1 个像素。另用无透明遮罩的 #1431 作对照，两帧的几何数量与覆盖一致。[亚人裁切入口](../src/FFXIVPatchParser.Desktop/ModelPreview.xaml.cs) · [矩形遮罩](../src/FFXIVPatchParser.Desktop/PreviewAlphaGeometry.cs)

同一组模型逐一读取真实默认待机，各连续准备 60 帧姿势并重复七次。改动前后中位耗时分别为 #1 的 74.47、52.62 毫秒，#7 的 49.18、29.66 毫秒，#1431 的 21.94、22.42 毫秒。该测量含 CPU 蒙皮与 WPF 坐标集合构造，窗口呈现帧率需单独测量。

### 暗之巫女的发片与滚动材质

国服简中 `2026.11.03.0000.0000`，`ModelChara #3057`（d1049/e0001）的头部使用 `characterlegacy.shpk`。b 材质标记 `0x1C`，Alpha cutoff 为 0.5；低分辨率遮罩的半数覆盖规则会从发片上裁掉三角区域。预览对这种混合材质保留含任何过阈 texel 的格子，原分辨率贴图仍决定像素透明度。正面、侧面、背面离屏检查中，原先的大块露头皮缺口均消失。[裁切与原法线插值](../src/FFXIVPatchParser.Desktop/ModelPreview.xaml.cs)

同一构建的 `ModelChara #4300`（d1068/e0001 的 IMC 子集 3）使用 v0002、`characterscroll.shpk`，原始 8 × 8 漫反射几乎只有棕色。国服像素程序 10 从 `g_SamplerIndex` 的 R、G 取色表行对与插值权重，从 `g_SamplerTable` 第 2 列取加到光照结果的自发光 RGB。预览现按色表第 8 至 10 个 Half 合成发光，并使用原索引图定位橙红纹路，UV 保持静止。检查路径已验证的 54 份同类怪物和亚人材质，全部可生成预览表面，52 份有自发光层。#4933 的 v0002 两份材质引用的基色、法线、遮罩指向空数据，保留本变体的现有索引和色表预览并提示缺图。[色表合成](../src/FFXIVPatchParser/LocalGameSource.CharacterSurface.cs) · [桌面自发光](../src/FFXIVPatchParser.Desktop/PreviewSurfaceMaterial.cs)

## 预览与游戏渲染

`smsm-ff14` 提供原始 DXBC 身份审计、光照／材质资源追踪和独立 WARP 像素通道实验，可参考其绑定与验证方法。它依赖游戏已有的运行时输入，完整模型渲染仍需恢复节点选择、顶点接口与多通道依赖；本次源码评估及后续顺序见 [smsm-ff14 对原生着色器复用的帮助](smsm-ff14.md)。

WPF 的 `GeometryModel3D` 提供漫反射、高光和自发光材质。`ShaderEffect` 提供单个 PS 2.0 或 PS 3.0 像素程序作为位图效果，无法挂接本地包的 DX11 顶点程序或 Shader Model 5 像素程序。 [Microsoft WPF 三维材质](https://learn.microsoft.com/en-us/dotnet/desktop/wpf/graphics-multimedia/3-d-graphics-overview) · [Microsoft WPF ShaderEffect](https://learn.microsoft.com/en-us/dotnet/api/system.windows.media.effects.shadereffect)

地图预览将 `Mask` 材质的基色 Alpha 按阈值转成 UV 区域，再裁出覆盖区的几何。剩余表面按不透明材质绘制和写入深度，孔洞可以看到后方表面。两张相互交叉的镂空面在离屏 WPF 测试中交换绘制顺序，输出逐像素相同。场景默认按最多 16 格近似遮罩宽高，细枝轮廓会简化。`Blend` 材质仍由 WPF 混合，深度和排序限制继续适用。 [裁切实现](../src/FFXIVPatchParser.Desktop/PreviewAlphaGeometry.cs) · [场景提交](../src/FFXIVPatchParser.Desktop/MapPreview.Scene.cs)

用国服 `2026.11.03.0000.0000` 打开中拉诺西亚（`TerritoryType#134`）的 3D 场景。样本有 3,873 个实例，原始 LOD 提交前约 59 万三角面，裁切后实际提交约 201 万三角面，本机两次载入用时 2.2 秒和 3.2 秒。地图底部按实际提交量计数。该样本可用于评估独立渲染器改用逐像素裁剪后的视口开销。 [地图预览取样说明](territories.md)

用 D3D11 WARP 创建设备，取得功能级别 `11_0`。分别从上表各包取首个顶点程序（跳过包内 8 字节顶点附加头）和首个像素程序，按包内偏移与长度将 DXBC 传给 `CreateVertexShader` 和 `CreatePixelShader`，22 次调用均返回 `S_OK`。这项实测验证了样本字节码可以创建 Direct3D 11 着色器对象。 [Microsoft CreateVertexShader](https://learn.microsoft.com/en-us/windows/win32/api/d3d11/nf-d3d11-id3d11device-createvertexshader) · [Microsoft CreatePixelShader](https://learn.microsoft.com/en-us/windows/win32/api/d3d11/nf-d3d11-id3d11device-createpixelshader)

复用游戏程序仍需为选定节点和通道构造顶点输入布局，绑定对应的纹理、采样状态、骨骼和常量缓冲，再按游戏所需格式组织深度、混合、渲染目标与多通道顺序。`bg.shpk` 声明了视空间位置、法线和高光等资源，`character.shpk` 还声明了当前与上一帧骨骼矩阵以及光照和 G-buffer 输入。原始程序的绘制、通道绑定及与游戏画面的比对仍待验证。 [Penumbra 的单程序资源解析](https://github.com/Ottermandias/Penumbra.GameData/blob/main/Files/ShpkFile.cs#L733-L805)

## 地图单纹理天空的原生像素通道

国服简中构建 `2026.11.03.0000.0000` 的地图预览可以直接执行本地 `shader/sm5/posteffect/Sky.shcd` 的 DXBC。选择有对应体积纹理的天气并打开「实验性游戏天空纹理」，提示中的「原生 Sky.shcd」表示已使用该通道。程序使用 Direct3D 11，硬件设备不可用时尝试 WARP。若本地包未通过已验证版本的摘要检查，或设备不支持该通道，提示显示「CPU 采样」。[程序读取](../src/FFXIVPatchParser/LocalGameSource.SkyTexture.cs) · [通道实现](../src/FFXIVPatchParser.Desktop/NativeSkyPass.cs) · [地图入口](../src/FFXIVPatchParser.Desktop/MapPreview.Environment.cs)

离屏通道将 mip0 的 BGRA8 体积纹理绑定到 t0，分别向 b0、b1、b2 写入逆投影、六个面的逆视图及预览天空参数。当前以固定世界方向、零地平线修正和单位亮度为预览值，按 24 小时循环采样纹理深度。原生像素程序输出的 Alpha 为 0，合成为背景时只使用 RGB。这样可以独立检验资源绑定，与客户端的光照常量、双天气过渡、HDR 合成仍需分别对照。

离屏复现使用 `sky_273.tex`、六个 64 × 64 视图和 256 × 128 经纬投影。分别设置一天中的 0、43,200、86,300 秒，将实际绘制结果与相同常量下的 CPU 三线性采样逐像素比较。三个时刻的 RGB 通道平均绝对误差分别为 0.045、0.556、0.045（8 位色值）。正午个别像素最大误差为 14.05，六面读回后采用最近像素投影。该检验覆盖字节码执行、纹理轴向和跨夜采样，游戏画面的一致性仍需同步的天气、时间和截图样本。

### 国服客户端怎样提交 cSkyParam

实测上述简中构建，客户端 EXE 的 SHA-256 为 `52042B60631CF2C48851B3AAEE36E9EC4FEDD6D7F2C68F0E9A8C3BEFB0AF9F98`。国际服同构建的 IDA 表给出了 Apricot 发射器类名，天空常量的国服写入位置由本地字符串交叉引用定位。复核时在只读数据段查找两个天空着色器的全路径和独立字符串 `cSkyParam`，再检查代码段对它们的 RIP 相对引用。下表均为此 EXE 的 RVA。[上游 7.58 符号表](https://github.com/aers/FFXIVClientStructs/blob/main/ida/data.yml)

| RVA | 在国服文件中看到的行为 |
| --- | --- |
| `0x355F81`、`0x355F95` | 同一组初始化条目依次引用 Sky.shcd 和 Sky2.shcd。 |
| `0x35FBC1` 至 `0x35FBEC` | 从同一运行时对象的 `+0x42B8/+0x42C0` 读取两个纹理指针，并按可用数量生成选择值。 |
| `0x360521` 至 `0x360765` | 在连续栈空间写入六个 float4。第二个向量的 xyz 来自该对象 `+0x44DC/+0x44E0/+0x44E4`，w 来自 `+0x44C0`。结合像素程序可分别确定为方向和地平线修正。 |
| `0x3606B4` 至 `0x360734` | 两个深度坐标分别为 `(0.5 + uint16索引 × 共用缩放) / 纹理深度`。索引位于 `+0x44BC/+0x44BE`，缩放位于 `+0x44B8`。两个亮度分别读取 `+0x44C4/+0x44C8` 并乘以共用浮点因子。 |
| `0x36091D` 至 `0x360959` | 遍历参数名，匹配 cSkyParam 后以栈缓冲及长度 `0x60` 调用提交函数。缓冲长度与本地 DXBC 的六个 float4 匹配。 |

对实测 8 × 32 体积纹理，客户端为第一张纹理构造的横纵偏移为 `(0.5, 31.5/32)`，尺度为 `(3.5/8, -31/32)`，与预览使用的半纹素中心一致。上述对象偏移是国服该构建运行时的字段位置；从 ENVB 到方向、索引和混合强度的上游更新过程仍待还原。游戏时间还不能直接当作实测的索引值。

### D3D11 像素裁剪与深度写入对照

本项目使用 D3D11 WARP（功能级别 `11_0`）绘制两个覆盖 64 × 60 像素的三角形。绿色面的深度固定为 0.5，红色面的深度从左向右递增，两面在画面中央相交。红色面的像素着色器按行循环输入 127、128、129，执行 `clip(float(alpha) - 128.0)`。绿色面每四列裁掉一列。使用 D32_FLOAT 深度缓冲，关闭背面剔除，分别交换两个面的提交顺序和三角形绕序，并将 RGBA8 输出复制到暂存纹理读回。

四种组合各检查 3,840 个像素的红绿通道，均与预期一致。左半边红面较近，输入 127 的行露出绿面或背景，128 和 129 的行显示红面。右半边绿面较近，保留的列显示绿色，镂空列露出红面或背景。交换顺序后，先提交的红面在被裁掉的位置仍允许后画的绿面通过深度测试。这项合成基线覆盖阈值边界、双面绘制与交叉深度。

国服简中构建 `2026.11.03.0000.0000` 的第二组试验使用上文格里达尼亚旧街树叶 `f1t0_p1_trea3_h.mtrl` 与废弃墓地贴花 `f1de_se_stk01a.mtrl`。分别读取场景预览解码的 256 × 256 颜色纹理，提取 Alpha 上传为 R8_UNORM，按像素读取 mip 0 并执行 `clip(alpha - 0.5)`。将两张纹理分别贴在交叉的测试面上，以红、绿标记可见面。从正、反两个正交视角观察同一几何，背面视角同时翻转水平方向和深度方向。两个视角各交换一次绘制顺序，四次读回均有 65,536 个像素与 CPU 按纹理阈值和面深度计算的红绿通道完全一致。同一视角的两张截图逐字节相同，正反视角的截图不同。此对照使用自写着色器与测试面，覆盖预览纹理的逐像素裁剪。

### 文件系统中的独立着色器

文件系统按文件头 `ShCd` 识别已命名和未命名条目。展开「ShCd 着色器结构」可查看包版本、DXBC 块，以及 ISGN 输入寄存器和 RDEF 绑定槽。国服简中构建 `2026.11.03.0000.0000` 的 Sky.shcd 样本在偏移 124 含 1856 字节 DXBC，依次含 RDEF、ISGN、OSGN、SHEX 和 STAT。未知布局与超过 1 MiB 的文件仍可分页查看 Hex。[结构读取](../src/FFXIVPatchParser.Desktop/ShaderInspection.cs)

### 强腕的居格斯上衣基色

桌面预览保留了 `_d` 原图的 512 × 1,024 分辨率供单独查看，三维视口使用的合成基色为 1,024 × 2,048。同坐标对照时，两个结果的 RGB 与透明度均逐像素一致。

国服简中 7.58（`2026.11.03.0000.0000`）中，通过 `ReadModelPreview` 打开 `d1009e0001_top.mdl` 的变体 1，选 `mt_d1009e0001_top_a.mtrl`。材质使用 `characterlegacy.shpk`，四个采样器分别绑定漫反射 `_d`、法线 `_n`、遮罩 `_s` 与色表索引 `id_16.tex`。32 行色表的漫反射 RGB 均为 (1,1,1)，法线蓝通道恒为 255。逐像素统计，原漫反射 RGB 均值为 (86.07,81.44,55.22)，遮罩蓝通道均值为 21.89。旧版将遮罩蓝通道作为遮蔽系数乘入基色，输出均值降至 (8.65,8.27,5.55)。保留色表、漫反射和法线透明度组合，移除基色中的遮蔽后，输出均值与原漫反射一致。这些数值度量的是光照前的预览图。Penumbra 的导出实现也标记了将遮蔽改为独立材质属性的待办。[项目合成实现](../src/FFXIVPatchParser/LocalGameSource.CharacterSurface.cs) · [Penumbra 材质导出](https://github.com/xivdev/Penumbra/blob/testing/Penumbra/Import/Models/Export/MaterialExporter.cs#L54-L76)

## 静态地图遮罩与贴地查询

国服中文客户端构建 `2026.11.03.0000.0000` 的区域 134 中，按 100 万个源三角面上限、LOD 2 和 256 像素贴图载入 3,873 个实例。52 个遮罩网格按实例展开后共有 93,715 个源三角面。沿每行实心区间合并矩形并直接裁剪四条边，提交的遮罩三角面从 1,512,194 降至 1,208,277。两种算法使用相同的遮罩采样分辨率。合成样本的中央透明带占宽度四分之一，裁剪后剩余面积均为 0.75。[地图遮罩裁剪](../src/FFXIVPatchParser.Desktop/PreviewAlphaGeometry.cs)

同一区域加载完成后，沿地图包围盒的 X、Z 方向取 120 个不同位置，从场景上方向下投射。WPF 命中测试与按 16 单位地面网格筛选三角面的查询全部命中，对应高度差均小于 0.0001。一次同进程测试中，120 次查询累计用时分别为 818.59 毫秒和 37.66 毫秒。该计时仅覆盖地面查询。[预览贴地索引](../src/FFXIVPatchParser.Desktop/MapPreview.Ground.cs)

### 发片裁剪后的光照

简体中文构建 `2026.11.03.0000.0000`，拉拉菲尔女性 `c1201` 发型 `h0008`。在 WPF 中以相同的侧前视角、纹理和方向光绘制发型，原网格的 2,059 个顶点经过遮罩裁剪后生成 15,395 个顶点。让 WPF 从裁剪后的三角面计算法线时，侧面刘海出现连续的三角形暗块。按裁剪顶点的重心权重插值 MDL 顶点法线后，暗块消失。播放动作时先用绑定骨骼的逆转置矩阵变换原始法线，再插值到裁剪顶点。[模型预览](../src/FFXIVPatchParser.Desktop/ModelPreview.xaml.cs) · [动作播放](../src/FFXIVPatchParser.Desktop/ModelPreview.Playback.cs) · [骨骼蒙皮](../src/FFXIVPatchParser/LocalGameSource.Skinning.cs)

### 发丝轮廓和初装金属

国服简中构建 `2026.11.03.0000.0000`，以相同角度和法线绘制 c1201 的 h0008。64 × 64 网格按半数覆盖裁剪时产生 15,395 个顶点。发片改为只裁掉完全透明的格子，由原分辨率贴图决定格内发丝轮廓，得到 12,405 个顶点，两次均未触发顶点数上限。[发片裁剪实现](../src/FFXIVPatchParser.Desktop/PreviewAlphaGeometry.cs)

同构建读取 e0093 的 v0002 初装，手环和上衣的 character.shpk 材质按索引贴图混合色表两行后，金属度最大值均为 1。色表每行 64 字节，金属度位于第 18 个 Half（从 0 起算）。桌面模型视口按此分布降低漫反射并添加有色镜面高光。WPF 使用固定高光指数 32，保留部分漫反射近似环境反射；目前仅覆盖未染色的现代 character.shpk 材质。[材质读取](../src/FFXIVPatchParser/LocalGameSource.CharacterSurface.cs) · [桌面光照](../src/FFXIVPatchParser.Desktop/PreviewSurfaceMaterial.cs)

### 面妆的第二组纹理坐标

国服简中构建 `2026.11.03.0000.0000`，读取 c1201 和 c0101 的 f0001 脸模型。MDL 的 UV.xy 用于肤色基图，UV.zw 独立定位面妆。c1201 的左右脸共享基色纹理区域，面妆的 U 坐标分居 0.5 两侧；模型另有 (-1, 2) 等无面妆坐标。组合预览按脸的两侧分别合成材质，在每个三角形中插值 UV.zw，跳过遮罩边界外的采样。

在 c1201 组合上，以相同肤色更换红色 10 号面妆。两个半脸材质分别改变 0 和 3,402 个像素；水平反转后分别改变 3,401 和 0 个像素。同样操作下，1 号面妆原向分别改变 6,229 和 6,227 个像素。合并 1 和 2 号后逐像素核对，反向遮罩与原向遮罩的水平镜像一致。[面妆合成与投影](../src/FFXIVPatchParser/LocalGameSource.FaceTints.cs) · [脸部形态](../src/FFXIVPatchParser/LocalGameSource.FaceShapes.cs)

### 刘海下方眉毛的透明遮挡

国服简中构建 `2026.11.03.0000.0000`，c1201、f0101、灰色 h0008，WPF 正面略偏侧视角，选 `bt_common/emote/bow.pap` 的 60 Hz 第 6 帧。相同的顶点、法线、贴图、背面设置和灯光下，先画刘海再画眉毛，右眉只剩一小块独立色斑；先画脸部半透明细节再画刘海，发丝之间露出连续的眉形。768 × 768 两图有 254 个 RGB 像素不同，全部位于眉区的 (402,230) 到 (518,245)。模型视口在组装场景时调整批次顺序，不增加顶点、绘制批数或逐帧排序。[预览绘制顺序](../src/FFXIVPatchParser.Desktop/ModelPreview.xaml.cs)

### 面妆的颜色与透明度

对同一国服构建的 `skin.shpk` 像素程序 0 调用 `D3DDisassemble`。程序取面妆纹理的 R 通道乘以 `g_DecalColor.w`，再用该权重在线性空间混合肤色与 `g_DecalColor.rgb`，输出开平方。原离线实现丢弃调色盘的 Alpha，并将面妆颜色乘到肤色底图上。在 c1201、f0101、h0008 的 1 号面妆样本中，眼皮变成明显的棕色块。浓艳色号 33 在 `human.cmp` 中是 RGBA `133,94,71,64`。离线合成现保留 Alpha，按 64/255 计算权重，并对面妆贴图作双线性采样。与同姿势、同灯光的旧版预览对照，眼周色差明显减小。国服实际上传的常量数值和角色创建场景的光照仍待验证。[调色盘](../src/FFXIVPatchParser/LocalGameSource.CharacterColors.cs) · [面妆合成](../src/FFXIVPatchParser/LocalGameSource.CharacterSurface.cs) · [Glamourer 的常量读写](https://github.com/Ottermandias/Glamourer/blob/e165910345b17b99d9aa35990005b5e0f73ae65b/Glamourer/GameData/CustomizeParameterValue.cs)

### 外眼角睫毛后的发片

国服简中构建 `2026.11.03.0000.0000`，组合 c1201、f0101 和 h0008 灰发，在 `bt_common/emote/pose01_loop.pap` 的 60 Hz 第 13 帧检查。统一先绘眉睫、后绘头发可以露出刘海下的眉毛，但眼角的透明睫毛片也会先写深度，在后方头发上留下背景色缺口。现按 32 × 32 网格从发片中提取完全通过材质 Alpha 阈值的区域，先绘这些区域，再绘眉睫和原发片。两个头发批次共用顶点、法线和骨骼插值结果。

在 768 × 768 近景以两个侧前视角绘制同一帧，再隐藏眉睫，取得后方头发的覆盖参考。眼角 175 × 165 区域内，参考图 Alpha 大于 240 而可见眉睫时 Alpha 小于 10 的像素，修复前分别为 947、810，修复后两处均为 0。第三个近正面视角中，右眉区域与隐藏眉睫相比 RGB 至少相差 13 的 658 个像素，修复前后的 RGB 全部相同。

该帧的发片顶点从 12,403 增至 15,571，新增一次包含 2,696 个三角形的绘制。两个侧前近景分别做 9 次 WPF 离屏渲染，耗时中位数从 105、108 毫秒增至 123、123 毫秒。此测量包含软件离屏绘制，不代表桌面 GPU 的播放帧率。[发片区域裁剪](../src/FFXIVPatchParser.Desktop/PreviewAlphaGeometry.cs) · [预览绘制顺序](../src/FFXIVPatchParser.Desktop/ModelPreview.xaml.cs)
