# smsm-ff14 对原生着色器复用的帮助

## 研究结论与适用范围

**有帮助，优先参考字节码审计、资源绑定、光照到材质的依赖关系和离屏验证方法。** 它能缩小我们查找渲染输入的范围，也给出了执行原版像素程序的实验框架；完整地图和角色渲染仍需本项目实现节点选择、真实顶点输入、场景常量及多通道调度。还原基线应执行目标客户端的原始 DXBC，再单独比较效果修改。

本次于 **2026-12-06** 审查 [AinaSnow/smsm-ff14](https://github.com/AinaSnow/smsm-ff14)，固定提交 [`75e7ce94168cec2228b8ed3a3d31eba36b33c9d8`](https://github.com/AinaSnow/smsm-ff14/commit/75e7ce94168cec2228b8ed3a3d31eba36b33c9d8)。该分支源自 Silent 的 SMSM，通过 3DMigoto 按程序内容哈希替换游戏内着色器，主要提供像素阶段的修改和研究工具。[README](https://github.com/AinaSnow/smsm-ff14/blob/75e7ce94168cec2228b8ed3a3d31eba36b33c9d8/README.md)

证据范围分开记录：

- **本次源码核对：** 阅读上游实现、实验记录和本项目调用链；没有运行上游程序、安装注入 DLL、重新提取客户端或新增游戏画面对照。
- **上游实验：** 适配记录以国际服 `2026.09.15.0000.0000` 为起点，客户端语言未注明；报告扫描 shader 类别的 319 个资源，提取 34,309 份 DXBC，去重后 31,018 份。r11.1 发布记录称国际服 `2026.10.06`、`2026.11.03` 的程序集合与该样本一致。这些数量和跨版本结论尚未在本项目复测。[适配记录](https://github.com/AinaSnow/smsm-ff14/blob/75e7ce94168cec2228b8ed3a3d31eba36b33c9d8/docs/PORTING.md#L17-L39) · [r11.1 构建范围](https://github.com/AinaSnow/smsm-ff14/blob/75e7ce94168cec2228b8ed3a3d31eba36b33c9d8/docs/RELEASE-r11.md#L92-L100)
- **本项目已有实测：** 国服简中 `2026.11.03.0000.0000` 的 11 个 SHPK 各取首个 VS、PS，22 次创建成功；树叶、贴花的裁剪和深度试验使用自写着色器。另有单纹理 `Sky.shcd` 原生 PS 的实际绘制和读回，搭配自写 VS 与预览常量。模型 SHPK 通道的原始绘制仍待完成。[创建与绘制边界](shaders.md#预览与游戏渲染) · [原生天空通道](shaders.md#地图单纹理天空的原生像素通道)

两侧构建号相同也不能代替字节码、资源布局和运行时参数核对。上游原生灯光支线已有归档标记，应按历史实验引用；r11.1 的色调、锐化、散景和法线阴影属于画面修改。[灯光研究状态](https://github.com/AinaSnow/smsm-ff14/blob/75e7ce94168cec2228b8ed3a3d31eba36b33c9d8/docs/NATIVE-LIGHTING-PLAN.md#L1-L7) · [发布效果](https://github.com/AinaSnow/smsm-ff14/blob/75e7ce94168cec2228b8ed3a3d31eba36b33c9d8/docs/RELEASE-r11.md#L3-L21)

## 可复用的源码入口

| 入口 | 对本项目的用途 | 使用边界 |
| --- | --- | --- |
| [ShaderAudit/Program.cs](https://github.com/AinaSnow/smsm-ff14/blob/75e7ce94168cec2228b8ed3a3d31eba36b33c9d8/tools/ShaderAudit/Program.cs) | 扫描 DXBC 标记，校验自报长度、区块边界与程序版本，记录来源、阶段、FNV-1 与 SHA-256。 | 哈希覆盖完整 DXBC 容器，包括头、区块表和各区块，不含外层 ShCd/ShPk；本项目仍应按包内偏移和长度提取，并保留同程序的多个来源。 |
| [compare_shaders.py](https://github.com/AinaSnow/smsm-ff14/blob/75e7ce94168cec2228b8ed3a3d31eba36b33c9d8/tools/compare_shaders.py) · [build_preview.py](https://github.com/AinaSnow/smsm-ff14/blob/75e7ce94168cec2228b8ed3a3d31eba36b33c9d8/tools/build_preview.py#L38-L80) | 用反汇编和接口缩小候选范围；核对资源槽、类型、输入输出签名及常量缓冲访问上限。 | 相似度只生成候选。接口一致还需核对成员偏移、坐标空间、数值含义和采样状态。 |
| [offline/render_ps.cpp](https://github.com/AinaSnow/smsm-ff14/blob/75e7ce94168cec2228b8ed3a3d31eba36b33c9d8/tools/offline/render_ps.cpp) · [offline_render.py](https://github.com/AinaSnow/smsm-ff14/blob/75e7ce94168cec2228b8ed3a3d31eba36b33c9d8/tools/offline_render.py) | 参考独立 D3D11 WARP 通道的资源创建、实际绘制、暂存纹理读回和浮点结果比较。 | 这是受控像素阶段实验框架；真实 MDL、原版蒙皮和完整帧调度需要另外接入。 |
| [validate_material_light.py](https://github.com/AinaSnow/smsm-ff14/blob/75e7ce94168cec2228b8ed3a3d31eba36b33c9d8/tools/validate_material_light.py#L18-L95) · [validate_forward_light.py](https://github.com/AinaSnow/smsm-ff14/blob/75e7ce94168cec2228b8ed3a3d31eba36b33c9d8/tools/validate_forward_light.py#L18-L59) | 演示如何给完整原版 PS 提供纹理、结构化缓冲、立方体数组和常量；主要以 CPU 灯光贡献加到输入后执行原版 PS 生成参考，部分简化材质另对照独立 CPU 公式。 | 材质色块、相机和顶点数据为合成输入；网格实验的 VS 也是自写程序。 |
| [trace_light_resources.py](https://github.com/AinaSnow/smsm-ff14/blob/75e7ce94168cec2228b8ed3a3d31eba36b33c9d8/tools/trace_light_resources.py) · [光照资源追踪记录](https://github.com/AinaSnow/smsm-ff14/blob/75e7ce94168cec2228b8ed3a3d31eba36b33c9d8/docs/LIGHT-INJECTION-AND-PRECISION.md#L5-L24) | 结合资源对象身份、持续绑定、原始 PS 反汇编中静态引用的 t 槽及读写冲突，追踪潜在生产者与消费者。 | 同一对象可能被再次写入；复制、计算着色器和命令列表等缺口须保留，也未证明动态分支或单像素贡献。 |
| [audit_camera_bindings.py](https://github.com/AinaSnow/smsm-ff14/blob/75e7ce94168cec2228b8ed3a3d31eba36b33c9d8/tools/audit_camera_bindings.py) · [重投影记录](https://github.com/AinaSnow/smsm-ff14/blob/75e7ce94168cec2228b8ed3a3d31eba36b33c9d8/docs/CAPTURE-REPROJECTION.md) | 核对相机、视空间位置和深度是否来自同帧、同绘制和同阶段，检查矩阵、视口与精度。 | 矩阵往返成功还需独立位置／深度证据；历史捕获的数值视口和网格插值位置仍有采集缺口。 |

上游的跨版本复核以 `(Hash, Profile, Sha256)` 比较程序集合，并逐项确认被替换的原始 PS 仍存在；可参考这一身份校验方法，另外核对本地容器、节点与通道映射。[retarget_client_build.py](https://github.com/AinaSnow/smsm-ff14/blob/75e7ce94168cec2228b8ed3a3d31eba36b33c9d8/tools/retarget_client_build.py#L16-L37)

## 光照与材质链路线索

上游国际服历史捕获中有两条值得在国服重新定位的链路。表中的哈希均是 **3DMigoto 对完整原始 DXBC 容器计算的 64 位 FNV-1**，初值为 0、先乘后异或；它们不是 SqPack 路径哈希或 SHPK 节点编号。

| 上游程序身份 | 观察到的输入／输出 | 对还原的意义 |
| --- | --- | --- |
| `e9f57e0834b642f5` → `415a922293923fa4` | 前者的两路光照输出在后者绑定到 t3／t4，名称为漫反射光／镜面光；后者为全屏材质合成。 | 需要先生成光照中间目标，再执行材质合成；仅给基色贴图无法替代整条链路。 |
| `415a922293923fa4` | t10 为视空间位置，t5 为编码法线和材质索引，b1 的前三个向量用于法线坐标变换；实验还构造结构化材质表、环境立方体数组及环境常量。 | 可据此列出待核对资源，并研究 AO、环境反射、自发光和曝光的组合顺序。 |
| `8b384acd7a03c836` → `980154264a89fba1` | 光照在网格材质 PS 中绑定到 t0／t1；v6（TEXCOORD4）有视空间位置证据，v3／v4／v5 构成法线与切线基。 | 需要恢复 VS→PS 接口；该样本不能直接推广到所有皮肤、头发或透明材质。 |

来源：[两组光照的消费者](https://github.com/AinaSnow/smsm-ff14/blob/75e7ce94168cec2228b8ed3a3d31eba36b33c9d8/docs/LIGHT-INJECTION-AND-PRECISION.md#L5-L24) · [全屏材质输入与计算](https://github.com/AinaSnow/smsm-ff14/blob/75e7ce94168cec2228b8ed3a3d31eba36b33c9d8/docs/MATERIAL-LIGHT.md#L5-L34) · [网格材质接口证据](https://github.com/AinaSnow/smsm-ff14/blob/75e7ce94168cec2228b8ed3a3d31eba36b33c9d8/docs/MESH-MATERIAL-LIGHT.md#L7-L35)

上游还记录两组光照目标为 `R11G11B10_FLOAT`，材质阶段存在平方、开方和曝光缩放。目标格式和数值域会影响输出，后续应同时核对浮点参考与实际目标格式。旧 HLSL 中部分注释直接标为猜测，颜色空间应以原始指令、纹理视图格式和实测数据为准。[格式与精度实验](https://github.com/AinaSnow/smsm-ff14/blob/75e7ce94168cec2228b8ed3a3d31eba36b33c9d8/docs/LIGHT-INJECTION-AND-PRECISION.md#L50-L69) · [色调源码及原始指令](https://github.com/AinaSnow/smsm-ff14/blob/75e7ce94168cec2228b8ed3a3d31eba36b33c9d8/ShaderFixes/72a656dfd52149ad-ps_replace.txt)

## 本项目还需补的部分

[SHPK 读取器](../src/FFXIVPatchParser/LocalGameSource.Shaders.cs) 当前返回包级资源、参数和系统／场景／材质键，逐程序资源表被跳过，子视图默认值被跳过，节点只保留数量。[模型着色器面板](../src/FFXIVPatchParser.Desktop/ModelPreview.Shader.cs) 展示这些信息及 MTRL 覆盖；[ShCd 检查器](../src/FFXIVPatchParser.Desktop/ShaderInspection.cs) 展示 DXBC 结构和槽位。它们尚未形成节点选择器、逐程序绑定计划或 MDL 的 D3D11 输入布局。

模型和地图仍通过 WPF 提交几何。可从已有 [NativeSkyPass](../src/FFXIVPatchParser.Desktop/NativeSkyPass.cs) 扩展独立 D3D11 验证通道，参考上游的资源与读回实现；模型还需要原始顶点声明、第二组 UV、顶点色、切线、骨骼，以及正确的深度、模板、混合和剔除状态。[模型提交](../src/FFXIVPatchParser.Desktop/ModelPreview.xaml.cs) · [地图提交](../src/FFXIVPatchParser.Desktop/MapPreview.Scene.cs)

上游 `render_ps.cpp` 固定执行 `Draw(3, 0)`，允许替换 VS，但没有绑定真实顶点／索引缓冲或 VS 常量；深度测试关闭、无背面剔除，PS 采样器统一使用 point／clamp。它支持最多八个同格式 MRT，以及 RGBA32F、RGBA16F、R11G11B10_FLOAT 读回，可用于隔离像素阶段。接入模型前须补相应管线能力，不能照搬这些固定状态。[设备、输入与状态](https://github.com/AinaSnow/smsm-ff14/blob/75e7ce94168cec2228b8ed3a3d31eba36b33c9d8/tools/offline/render_ps.cpp#L64-L106) · [绘制与读回](https://github.com/AinaSnow/smsm-ff14/blob/75e7ce94168cec2228b8ed3a3d31eba36b33c9d8/tools/offline/render_ps.cpp#L151-L173)

3DMigoto 替换继承了游戏已经准备的相机、灯光、环境、骨骼与中间纹理。离线渲染必须从资源或客户端逻辑恢复这些输入。仓库中的替换 BIN、增强效果和额外控制资源也应与游戏原始接口分开；例如材质单灯的 b13 动态控制只用于离线 helper，游戏候选烘焙了参数。[单灯控制范围](https://github.com/AinaSnow/smsm-ff14/blob/75e7ce94168cec2228b8ed3a3d31eba36b33c9d8/docs/MATERIAL-LIGHT.md#L30-L34)

## 复查方法与后续验收

1. **先匹配程序身份。** 在目标国服安装记录构建和语言，按包内长度提取原始 DXBC，生成路径、阶段、程序索引、FNV-1 与 SHA-256 清单。查询上表哈希，逐项核对 RDEF、签名和反汇编；缺失时保留候选状态。SHPK 再补系统、场景、材质、子视图键及节点、别名、通道映射。
2. **验证一个原版像素通道。** 优先选已匹配、依赖较少的独立 ShCd，例如色调映射候选；沿用天空通道的独立设备与读回方式，构造有独立参考值的纹理和常量，验证真实绘制及目标格式。使用自写 VS 和合成输入时，结果只验收该 PS 与绑定。
3. **绘制真实模型材质。** 以已记录的格里达尼亚树叶 `f1t0_p1_trea3_h.mtrl` 为样本，选定实际 SHPK 节点／通道，使用真实 MDL 和原始 VS／PS。补齐通道依赖后，对照裁剪阈值、前后遮挡、双面及交换提交顺序；再加入不镂空材质和不同构建或场景作对照。[现有裁剪样本](shaders.md#alpha-在场景材质中的用法)
4. **逐步恢复场景光照。** 从上表两条路径选一条，核对中间缓冲的生产者、尺寸、格式、坐标空间和依赖顺序，再恢复环境、天气、骨骼及透明路径。固定场景、相机、时间、天气、曝光和画质设置与游戏截图比较；画面一致性及真实 GPU 耗时分别记录。

原始字节码、捕获、下载和实验产物留在 `tmp/`，公开记录保留可复现步骤与摘要。复用上游代码时保留对应许可说明；仓库分别说明项目代码的 MIT 与 3DMigoto 的 GPLv3，游戏 shader 也有单独的权利说明。[LICENSE](https://github.com/AinaSnow/smsm-ff14/blob/75e7ce94168cec2228b8ed3a3d31eba36b33c9d8/LICENSE) · [COPYING](https://github.com/AinaSnow/smsm-ff14/blob/75e7ce94168cec2228b8ed3a3d31eba36b33c9d8/COPYING)

实际开发进度见 [TODO：场景镜头与材质预览](../TODO.md#5-改进场景镜头与材质预览)。本次完成的是源码评估，以上接入步骤均待实现和验证。
