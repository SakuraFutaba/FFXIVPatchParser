# SqPack 浏览与补丁 Diff 路线图

目标是在一个工作区浏览本地 SqPack 的全部索引条目，并在打开补丁后先看到影响范围，再追到资源内容和游戏对象的具体变化。已知格式提供专用预览。路径未知的条目仍可通过索引、哈希和容器位置打开，未识别格式提供字节视图与导出。

当前「SqPack → 文件系统」已接入本地 `.index` 和 `.index2`，可预览 Excel、图片、模型、地图、音频及解包后的 Hex。Patch 用补丁清单、索引和 VCDIFF 写入区间定位目标资源候选。后续扩展路径恢复，再接入新旧内容确认与分类型比较。 [文件系统索引与预览](knowledge/sqpack-filesystem.md) · [SqPack 与媒体](knowledge/sqpack-media.md) · [表格 Diff 与关联](knowledge/table-diff.md)

## 1. 建立统一资源目录

- [x] 接入 `.index`、`.index2` 及文本碰撞项。按路径、哈希和数据分片搜索，按类别和目录展示已知路径及未知条目。文件选择后才读取内容并打开内嵌预览。
- [x] 实现按构建、类别和分片统计路径覆盖率。支持导入 ResLogger2 与本地清单，按当前索引、哈希及物理地址确认候选，保存来源、索引摘要和已验证结果。
- [x] 分批提取标准资源前 1 MiB 的完整 ASCII 路径引用，支持取消和从上次完成的批次继续。已确认的路径用于文件系统，以及原有图片、模型、音频和 Patch 扫描范围内的名称回填。
- [x] 从本地客户端 PE 数据段提取静态路径并与当前 SqPack 索引核验。 [客户端路径字符串](knowledge/sqpack-filesystem.md#从客户端静态字符串补全)
- [ ] **找齐所有资源路径。** 国服 `2026.11.03.0000.0000` 已确认 1,799,471 条，剩余 3,537 条。继续从场景布局、客户端资源格式串及新增加载日志补充路径证据。先把已确认的 PAP/TMB 格式化分支用于生成候选，再按目标构建的索引核验。对只留下共用材质引用的模型，优先反查布局或资源请求。构建更新后按新索引重新校验候选。 [覆盖率与验证方法](knowledge/sqpack-filesystem.md#从角色模型号过场特效和资源头区分同哈希路径)
- [x] 按模型编号提供角色、怪物、亚人、武器、防具和饰品目录。按资源类型浏览装备时，以 `Item.RowId` 为索引，继续支持原始模型路径。 [模型目录](knowledge/model-catalog.md#装备物品与模型编号)
- [ ] **按已命名的资源扩展图片分类。** 根据实际扩展名和目录分布补全图标、界面图集、地图、场景、角色和特效贴图分组。保留原始目录和精确路径跳转。
- [x] 文件系统支持导出完整解包文件。标准文件逐块解压写入，支持途中取消。模型和纹理沿用 Lumina，解码返回后可取消，单文件上限 256 MiB。已用 EXD、SCD、MDL 和 TEX 对照文件长度与 SHA-256。 [导出和校验](knowledge/sqpack-filesystem.md#导出完整文件)
- [x] Patch 和 SqPack 分别提供实体文件与解包素材标签。Opcode 研究表的地址可跳到实体目录中的客户端原始字节。 [地址定位](knowledge/opcode-map.md#表格字段)
- [x] Patch、原生和研究表支持输入时按列筛选。`OpcodeMap` 为有效槽位显示已核对名称或 `Unk` 暂名，`AllTextCommand` 按参数组显示词条和已核对的召唤兽名称。 [Packet 命名](knowledge/opcode-map.md#packet-命名与复核) · [文本指令](knowledge/excel.md#从本地资源核对文本指令)
- [x] Patch 素材按本地 SqPack 的预览规则打开并支持 Hex 切换。实体目录按客户端路径筛选，支持角色配置、外观存档、套装和截图预览。[实体目录与个人配置](knowledge/sqpack-filesystem.md#安装文件和个人配置)
- [ ] **补全个人配置 `.DAT` 解析。** 继续核对 `ADDON.DAT` 的界面布局、`HOTBAR.DAT` 的热键栏、`ITEMODR.DAT` 与 `ITEMFDR.DAT` 的物品记录，以及 `LOGFLTR.DAT`、`UISAVE.DAT`、`GS.DAT` 的字段与版本。用不同构建和配置变更前后的样本验证，只显示已确认的含义，未知数据保留原始值和 Hex 入口。 [现有配置读取范围](knowledge/sqpack-filesystem.md#安装文件和个人配置)

验收时按索引统计可枚举、已命名、可读取和可专用预览的条目。覆盖已知路径、未知路径、`.index2` 独有条目及同哈希冲突，核对搜索与十六进制视图定位到同一资源。

## 2. 从写入候选确认内容变化

- [x] Patch 解包素材页按目标索引与 VCDIFF 写入范围列候选，核对旧版后可比较同哈希资源的解包字节。国服 `0.0.0.30 → 0.0.0.31` 的目标侧实测 464 个候选。 [补丁解包资源](knowledge/cn-patches.md#按解包资源浏览补丁)
- [ ] 继续关联仅索引变化、新增或移除的容器，以及没有目标条目的删除资源。
- [ ] 支持提供匹配的新旧只读客户端。缺目标容器时，研究按正确的补丁链在 `tmp/` 还原所需文件，应用前校验旧容器，完成后核对清单中的目标校验值。缓存以构建、容器和校验值为键，避免本地版本变化后复用过期结果。
- [ ] 优先用经验证的路径配对，再用同索引范围内可唯一匹配的哈希信息配对。比较解包内容的摘要，确认新增、删除、内容修改或位置变化。缺少旧数据、存在冲突或还原失败时保留证据及待确认原因。有相同内容且路径变更时提示可能迁移，要求额外证据才能确认改名。

以国服 `7.57 → 7.58`（`0.0.0.30 → 0.0.0.31`）建立基线，使用两端版本、语言和校验值匹配的数据。抽查内容真正变化、仅重排、删除和缺旧数据的条目，再与两端完整枚举比对。记录冷缓存、热缓存的首批候选时间、确认耗时、读取字节数与峰值内存，随后再设性能目标。 [复现实验与验证](knowledge/verification.md)

## 3. 按资源格式提供预览与 Diff

- [ ] **Excel 和纹理。** 沿用 `RowId`、`SubrowId` 和原始列值比较，布局变动时标出字段对齐依据，保留原始列视图。纹理复用原分辨率和透明背景控制，再增加双侧同步缩放、通道和 mip 选择、尺寸及格式变化、像素差异定位。
- [ ] **模型、材质、骨骼与动作。** 对照 LOD、网格、材质槽、IMC 变体、骨架层级和 PAP 动作槽。提供同步相机及同一动作时刻对照，展示实际解析的材质、纹理和 shader 引用。以透明、裁切、染色和多材质样本检查预览。缺依赖时让几何和结构信息仍可打开。
- [x] 角色预览按 EQDP/PBD 选择并变形五个槽位的首饰，按 IMC 解析可见子网格。头部和上衣通过 EST 附加骨架保持随身体动作。 [跨体型首饰](knowledge/model-catalog.md#首饰来源与体型变形) · [装备附加骨](knowledge/models-animation.md#头部和上衣的附加骨)
- [ ] **投影前后对照。** 从保存套装显示原装备与投影外观两套图标，分别读取可染区域和染色值。
- [x] 角色预览从 `CharaMakeType` 读取各体型和部族的可选脸型与图标，切换部族时保留脸型顺序。已补齐高地之民女性的全身预览，并用 `ENpcBase`、`ENpcResident` 和 `NpcEquip` 接入可按名称查找的人形 NPC。 [角色外观核对](knowledge/models-animation.md#具名人形-npc-与高地之民女性)
- [ ] **离线角色编辑。** 已验证跨体型防具、外观 DAT 与套装快照导入，支持幻化柜 HGG 模板和 Glamourer 设计的装备字段。继续验证装备遮盖与面饰。武器及防具已核对单、双染色区的基色效果，待验证模板对高光和发光的影响。同模目录保留每个款式的 IMC、装备等级、染色区和光效编号。面纹和时尚配饰加入左侧角色外观面板并与装备槽对齐。 [幻化柜参考](knowledge/model-catalog.md#幻化柜参考)
- [ ] **场景和地图。** 已显示 LGB/SGB 实例树、共享组层级、模型引用与世界变换，可定位本地地图标记、传送范围和事件对象。选择旧安装可在场景叠加增删或移动的模型。后续用两个实际游戏构建复核配对与标记，并扩展到布局对象字段差异。 [地图目录与场景](knowledge/territories.md#本地布局树与对象变化叠加)
- [ ] **MapEffect 与共享组时间线。** 已支持 ACT 回放、逐槽查看 SGB 轨道、手动执行经验证的 `bg_on`／`bg_off`。`State` 和 `TimelineIndex` 保留原始十六进制值，单比特可独立位移试算。待验证 Director 管理项映射和 TMB 子对象的变换、显隐、碰撞、音效及特效触发。 [本地静态验证与回放](knowledge/territories.md#已验证的-mapeffect-共享组绑定)
- [ ] **AVFX 与挂点。** 已显示 TMB 的 C012 触发帧和内部演员、轨道、命令引用，点发射器可按 `CrI` 曲线调节生成间隔。用实景继续确认 C012 运行时目标、发射器继承、循环、粒子类型、深度及混合规则。 [AVFX 样本](knowledge/sqpack-media.md#avfx-调度与粒子预览)
- [x] 独立装备预览按 IMC 选取 AVFX，支持点发射器的模型粒子和静态武器挂点。安忒亚与安忒亚·改通过本地绘制对照。 [IMC 与特效样本](knowledge/sqpack-media.md#武器光效的-imc-入口与挂点)
- [ ] **角色装备光效。** 已按 IMC 加载穿戴装备的附加 AVFX，解析 MDL Element ID，应用装备自身姿势及角色挂点。手动收刀沿收纳挂点淡出。待核对客户端动作通知、材质自发光和其他装备挂点类型。 [穿戴装备实测](knowledge/sqpack-media.md#武器光效的-imc-入口与挂点)
- [x] 文件系统支持独立 `ShCd` 的结构查看，可检查 DXBC 块、输入寄存器和资源绑定。 [ShCd 样本](knowledge/shaders.md#文件系统中的独立着色器)
- [ ] **音频、UI、特效和着色器。** 先比较 SCD 音轨参数、循环点及音轨内容，再补 ULD 节点树、贴图引用和版面预览。为 AVFX 建立结构与依赖视图，沿用现有 SHPK 包读取器扩展变体、通道和字节码 Diff。 [Channeling 表与连线特效](knowledge/sqpack-media.md#channeling-表与连线特效) · [Shader 资源与预览](knowledge/shaders.md)
- [ ] **ULD 运行时状态。** 已支持每秒 30 帧播放、模式 2 插值和资源标签定位；普通快捷栏已支持只读导入角色目录、整组 HUD 定位、游戏字形、宏齿轮和套装编号，以及手动冷却时间轴。待补其他 Addon 的事件、精确颜色与字形描边合成、技能充能／替换及实时状态来源。 [快捷栏与角色设置](knowledge/uld.md#快捷栏的初始状态与角色设置) · [客户端 ULD 核对](knowledge/client-runtime.md#uld-时间线)
- [x] **客户端技能函数研究视图。** 在 SqPack 文件系统的「函数列表」打开客户端 EXE 的汇编、直接调用点、定位证据、C++、分支图和构建对照。C++ 可按需反编译当前入口，并与汇编按 RVA 联动。国服 7.58 保留技能替换、复唱与读条、充能、推荐高亮及职业量谱的人工稿。参数来源已核对时，按同构建的 `Action`、`Status`、`Trait` 显示名称和说明并打开 ULD 详情。 [函数研究视图](knowledge/action-runtime.md#客户端函数研究视图)
- [x] **FFCS 签名命名。** 用本机国服 EXE 定位函数入口、静态地址和虚表并应用到「函数列表」，保留各签名的目标、命中与来源。已在 7.58 核对全部 2,659 条有效声明。 [签名证据](knowledge/action-runtime.md#用国服-exe-定位-ffcs-符号)
- [ ] **扩展函数说明与引用核对。** 补查人工稿中字段用途仍不明的运算，并为其余 FFCS 命名函数解释参数、返回值和已知副作用，再沿调用关系补匿名函数。保留尚未确认的参数语义、间接引用和技能编号证据。客户端更新后用同一批样本复核悬停与跳表定位。 [函数研究视图](knowledge/action-runtime.md#客户端函数研究视图)
- [ ] **Benchmark 技能逻辑研究。** 收录后续 Benchmark 的构建指纹与函数定位证据，逐项核对仍未解析的职业分支。用有证据的同名函数或手工指定的 RVA 对照实现变化。 [已核对的函数与样本](knowledge/action-runtime.md)
- [ ] **其他格式。** 用目录实际扫描结果维护按构建统计的格式清单，依使用频率补字体、文本、配置、脚本及其余可识别资源。区分可解析结构与可完整预览，保留对未知区块和解析错误的原始字节查看。

每种格式先用有明确已知差异的两侧样本验收，再加入一个只有容器位置变化或无内容变化的样本。结构差异和预览都可回查到对应资源及原始内容。

## 4. 把资源变化追到游戏对象

- [ ] 在 `RelationResolver`、模型目录和地图目录上补资源依赖查询。先做 Excel 行 → 图标／模型／音频、区域 → 场景实例、模型 → 材质 → 纹理，再为每条关系支持反查。记录字段或文件引用、构建和语言，避免不同版本中的相同 ID 被直接视作同一关系。
- [ ] 对照 Sapphire 的 EXD 结构、事件对象与 NPC 工具，为区域、事件、NPC 和动作补充可验证的字段语义。先在本地国服样本确认列、类型、行 ID 和引用方向，再显示给用户。服务端脚本推导、社区映射和客户端原始字段分别携带来源。
- [ ] 在补丁工作区展示新增、删除、内容变化、仅位置变化和待确认的资源数量。支持从游戏对象跳到变化的字段、资源和证据，也可从资源反查影响的表行和场景实例。相同资源影响多个对象时保留各自引用，并在汇总中按资源去重。

验收样例覆盖「图标变了但物品行值相同」「NPC 更换模型」「场景实例移动但模型文件内容相同」。每条结论能打开两端来源，缺失证据时显示已有的一侧和缺少的数据。

## 5. 改进场景镜头与材质预览

- [x] **场景编辑镜头。** 双击可见物体可选中实例并聚焦。以利姆萨·罗敏萨的地形和小型道具验证合批实例的独立选取，以及聚焦后的平移、自由转向和环绕。 [地图实例聚焦](knowledge/territories.md#双击聚焦场景实例)
- [x] **第三人称地图预览。** 支持人物环绕、地面采样、导入外观、选择及隐藏坐骑，切换待机与前进姿势，记住每张地图的会话视角。 [地图镜头](knowledge/territories.md#预览起点与会话视角) · [坐骑动作实测](knowledge/models-animation.md#地图预览中的陆行鸟骑乘)
- [ ] **狮子王子骑姿。** 定位 Mount #322 的骑手姿态来源，核对普通骑乘目录以外的动作和装配路径。 [全体型骑乘核对](knowledge/models-animation.md#全体型骑乘动作核对)
- [ ] **骑乘与镜头碰撞。** 为人物移动接入胶囊碰撞，为镜头实现球形扫掠。遇墙缩短距离，离开障碍后恢复目标距离。用墙角和窄通道检验人物移动、镜头回缩与恢复。 [UE Spring Arm 组件](https://dev.epicgames.com/documentation/unreal-engine/API/Runtime/Engine/USpringArmComponent?lang=en-US)
- [x] **Direct3D 11 裁剪基线。** 已用 `clip(alpha - threshold)` 验证两个交叉镂空面的颜色和深度写入。用国服 `2026.11.03.0000.0000` 的格里达尼亚旧街树叶与废弃墓地贴花 Alpha 数据复验，两个视角各交换一次绘制顺序，四次读回各 65,536 个像素均符合预期。 [已验证的场景材质](knowledge/shaders.md#alpha-在场景材质中的用法)
- [x] **smsm-ff14 源码评估。** 已固定上游提交，核对 DXBC 审计、资源追踪、原版像素程序离屏绘制与本项目缺口。结论是可参考绑定与验证方法；上游合成输入和画面增强不代表本项目已还原游戏渲染。本轮只完成源码评估。 [证据范围与源码入口](knowledge/smsm-ff14.md)
- [ ] **国服 shader 身份与通道清单。** 按容器偏移和长度提取 DXBC，记录构建、语言、路径、阶段、程序索引、3DMigoto FNV-1 与 SHA-256，核对 smsm-ff14 的候选。扩展现有包级读取器，保留逐程序资源表、子视图键、节点、别名和通道；按 MTRL 覆盖值及运行时键选择实际程序。 [身份校验与接入顺序](knowledge/smsm-ff14.md#复查方法与后续验收)
- [ ] **原版像素通道的实际绘制。** 复用已执行 Sky.shcd 的独立 D3D11 通道，选一个已匹配且依赖较少的原始 ShCd，构造有独立参考值的纹理与常量，验证 Draw、浮点读回和实际目标格式。自写 VS、合成输入与完整模型绘制分别验收。 [上游离屏框架与限制](knowledge/smsm-ff14.md#本项目还需补的部分)
- [ ] **接入 SqPack 原生着色器。** 以上述树叶、贴花裁剪样本为起点，选定 SHPK 节点和通道，用真实 MDL 与原始 VS／PS 绘制。按签名校验完整顶点布局，按单程序声明绑定纹理、采样器、材质与场景常量，补齐通道依赖并设置渲染目标、深度、模板、混合与剔除状态。现有 11 个包的首个 VS／PS 创建验证继续保留；实际绘制需另验裁剪、双面、前后遮挡与交换提交顺序，并增加不镂空材质和不同构建或场景作对照。尚未实现的材质沿用简化预览。 [本项目 SHPK 实测](knowledge/shaders.md#预览与游戏渲染) · [单程序资源解析](https://github.com/Ottermandias/Penumbra.GameData/blob/main/Files/ShpkFile.cs#L733-L805) · [Microsoft 输入布局](https://learn.microsoft.com/en-us/windows/win32/api/d3d11/nf-d3d11-id3d11device-createinputlayout)
- [ ] **恢复光照与材质合成。** 本地确认 smsm-ff14 的光照 MRT → 全屏／网格材质候选后，先还原一条链路的中间目标、相机、环境常量及依赖顺序，核对坐标空间、R11G11B10／FP16 格式和曝光数值域，再扩展骨骼与透明路径。固定场景、机位、时间、天气和画质设置对照游戏截图，另测真实 GPU 耗时。 [上游链路线索](knowledge/smsm-ff14.md#光照与材质链路线索)
- [ ] **动态天空与天气。** 已读取 LVB 天气槽和环境资源。下一步以同一场景的碧空和小雨为样本，解析 ENVB 的昼夜、云层、雾与光照轨道，核对 `Sky.shcd` 的体积纹理采样和常量，再以同天气、同一游戏时间的截图验收。确认云层、雨雪粒子和过渡后逐步加入天气预览。 [天气和天空资源](knowledge/territories.md)

## 6. 全局音乐播放器

- [x] 底部播放器跨页面保留播放，支持上一首、下一首、播放／暂停、进度、音量、随机、列表循环、单曲循环和收藏。音频目录中双击曲目开始播放，来源页和底栏控制同一音轨。
- [x] 底部播放栏常驻。播放队列、曲库和收藏通过右侧列表图标在浮窗中打开，页面布局保持稳定。
- [x] 按需加载本地曲库。用 `BGM` 表把行 ID 连到 `.scd`，再以 OrchestrionPlugin 离线资料显示曲名和场景。可在播放前搜索、加入队列。进度和时长来自实际解码后的音轨。 [OrchestrionPlugin 曲目资料](https://github.com/perchbirdd/OrchestrionPlugin/tree/main/Orchestrion/Data) · [本地 BGM 路径读取](src/FFXIVPatchParser/LocalGameSource.Audio.cs)
- [x] 验证超过五分钟的 SCD 长曲完整转码及 Vorbis 循环点，见[国服样本](knowledge/sqpack-media.md#模型依赖与-scd-音轨)。
- [x] 国服 SCD 的 HCA 轨道可提取、导出，并使用 FFmpeg 转码播放。已验证单声道音效和六声道过场音乐的完整解码。 [SCD 轨道](knowledge/sqpack-media.md#模型依赖与-scd-音轨)
- [ ] 继续验证其他 SCD 编码和 HCA 循环区间。

## 上游参考

- 需要确认客户端执行逻辑时，从 [离线研究技能](skills/ffxiv-offline-research/SKILL.md) 选择源码、函数和对照样本。国服 7.58 已核对的 MapEffect、AVFX/TMB、天空、ULD 和动作路径入口集中在 [客户端执行逻辑记录](knowledge/client-runtime.md)。后续游戏更新按新构建重新定位并验收。

- **FFXIV Explorer fork** 的 `FileManagerWindow` 用目录树、索引位置和哈希组织资源，按签名或容器内容类型调用预览，提供 Raw Hex。源码有纹理、模型、EXH/EXL、SCD 和 PAP 视图。AVFX、SGB 分支只解析对象，ShCd、ShPk 和 ULD 的视图调用在所查 `develop` 源码中已注释。Unofficial 1.9.1 的发布说明记录了索引编号、同索引冲突处理、已知路径的 `.index2` 目录和索引缓存。这些行为可作为目录和预览设计的参考，实际兼容范围由本项目样本验证。 [Explorer 文件浏览器源码](https://raw.githubusercontent.com/goaaats/ffxiv-explorer-fork/develop/src/main/java/com/fragmenterworks/ffxivextract/gui/FileManagerWindow.java) · [Explorer 发布说明](https://github.com/goaaats/ffxiv-explorer-fork/releases)
- **Sapphire** 的 `master` README 将目标定为国际服 3.3（`2016.07.05.0000.0001`）。`src/world` 包含世界服务的区域、副本、住宅和任务战等对象，`src/lobby` 是大厅服务，`src/scripts` 存放游戏脚本。`src/common` 中的 `ExdData` 按类型延迟读取及缓存工作表，内部选择英文。`src/tools` 有 EXD 结构生成、事件对象、NPC 和导航数据工具。旧版字段含义和对象关系需要用当前构建的 EXH、EXD 和资源引用复核。 [Sapphire README](https://github.com/SapphireServer/Sapphire#client-version) · [源码目录](https://github.com/SapphireServer/Sapphire/tree/master/src) · [ExdData](https://github.com/SapphireServer/Sapphire/blob/master/src/common/Exd/ExdData.h) · [区域对象](https://github.com/SapphireServer/Sapphire/tree/master/src/world/Territory)
