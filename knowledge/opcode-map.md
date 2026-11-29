# 服务端封包与虚表索引

SqPack 的 `OpcodeMap` 从所选游戏目录旁的 x64 客户端读取 Opcode，每个当前 Opcode 对应一行。已核对的 Packet 名和国服原注释按当前槽位填入。名称数据与客户端文件的 SHA-256 绑定，其他构建读出槽位和地址后使用 `Unk{PacketID}`，注释留空。[国服枚举](https://github.com/SakuraFutaba/BossmodRebornCN/blob/64d015fc2e9baf6396982d0c2f82b01b7cb01180/BossMod/Network/ServerIPC.cs) · [国服调试表](https://github.com/SakuraFutaba/BossmodRebornCN/blob/64d015fc2e9baf6396982d0c2f82b01b7cb01180/BossMod/Debug/DebugOpcodes.cs) · [分支比较](https://github.com/SakuraFutaba/BossmodRebornCN/compare/461524e...64d015fc2e9baf6396982d0c2f82b01b7cb01180)

## 上游变动

7.1 与 7.2 时期两个国际服快照分别定义 222 与 225 个名称，两个快照同名项的槽位均未移动。从 7.2 时期到 2026-06-14 快照，同名项中有 209 个槽位发生变化，例如 `ActionEffect1` 从 228 移到 232。两版国服的部分槽位与国际服不同。例如旧国服槽位 14 的 `CFNotify` 在 7.58 的槽位 15 保留了相同的分发指令和处理函数，国际服快照仍记为 14。国际服槽位用作候选，须用国服 EXE 核对。[7.1 快照](https://github.com/awgil/ffxiv_bossmod/blob/334702b251662518e4ff6446bded6c5359ecfe15/BossMod/Network/ServerIPC.cs) · [7.2 时期快照](https://github.com/awgil/ffxiv_bossmod/blob/ad8fe77696bc9ef8b0fcab0eea748aef8cf41330/BossMod/Network/ServerIPC.cs) · [2026-06 快照](https://github.com/awgil/ffxiv_bossmod/blob/613692dba319f6333271d9a3bd8409296906a840/BossMod/Network/ServerIPC.cs)

## 国服离线验证

在 SqPack 表格的研究页打开 Opcode 表。国服构建 `2026.11.03.0000.0000` 的 EXE SHA-256 为 `52042B60631CF2C48851B3AAEE36E9EC4FEDD6D7F2C68F0E9A8C3BEFB0AF9F98`。跟踪分发入口 RVA 为 `0x20EE1F0`，跳表 RVA 为 `0x20F0C5C`。898 个跳表项中 123 项跳往默认分支，其余 775 项均可读出虚表槽位。以跳表序号 0 为例，Opcode 为 102，虚表偏移为 0x38，扣除开头两个虚函数后对应槽位 5。

### 表格字段

默认按 `PacketID` 升序排列。x64 虚表每项 8 字节，表中的 `PacketID = 虚表字节偏移 ÷ 8 − 2`。例如偏移 `0x0038` 对应原始虚表索引 7，表中显示 `PacketID = 5`。读取两个分发表时用 `Opcode − 最小 case 值` 计算跳表索引。

| 字段 | 读取方式与含义 |
| --- | --- |
| 分支 RVA | 跟踪分发器的跳表目标。该 case 加工参数后，按当前对象的虚表槽位跳转。 |
| Zone 虚函数 RVA | 从离线定位的默认虚表中读取该槽位指针，再换算为 RVA。7.58 样本的 775 个指针目标均为直接返回的空实现。 |
| Zone 分支 RVA | Zone 接收分发器里该 Opcode 对应的 case 入口。部分 case 在这里读取字段或调用处理函数，部分直接跳到共用退出段。 |

RVA 是相对 EXE 镜像基址的虚拟地址。两个分发表额外核对编号起点、分支数、索引宽度和目标节区。匹配不到已知分发结构时，表格显示读取失败的原因。[PE 格式](https://learn.microsoft.com/en-us/windows/win32/debug/pe-format#general-concepts) · [上游映射方法](https://github.com/SakuraFutaba/BossmodRebornCN/blob/64d015fc2e9baf6396982d0c2f82b01b7cb01180/BossMod/Network/OpcodeMap.cs) · [本项目实现](../src/FFXIVPatchParser/OpcodeResearch.cs)

「Zone 分支起始字节」最多显示 16 字节，在下一处已知分支入口或跳表前截断。右键该列或任一 RVA 可在「SqPack → 文件系统 → game 目录」中定位 `ffxiv_dx11.exe` 的原始字节。右键虚表字节偏移会定位保存指针的虚表项。程序根据 PE 节表将 RVA 换算为文件偏移，补丁的 VCDIFF 文件偏移由 Patch 页单独查看。[PE 节表](https://learn.microsoft.com/en-us/windows/win32/debug/pe-format#section-table-section-headers) · [国服调试表](https://github.com/SakuraFutaba/BossmodRebornCN/blob/64d015fc2e9baf6396982d0c2f82b01b7cb01180/BossMod/Debug/DebugOpcodes.cs)

国服 7.15 备份 EXE 的 SHA-256 为 `B4E9E6195C67068ECA218A32D9D808E2C395F1951A0B170D0FF63169871F02E5`。从旧版 IDA 数据库只读导出函数名，并与 `PacketDispatcher_OnRecvPacket_Hyper` 中 720 个分支对照。旧枚举覆盖 671 个槽位，其中 103 个槽位的首个基本块内有与旧枚举同名的处理函数。其他 IDA 标签包括共享处理函数、仅含槽号的 `ProcessPacket` 标签和辅助函数。

第一轮填入 160 个 Packet 名。其中 96 个匹配有分支与归一化处理函数指令一致的证据，其余匹配核对了调用关系、包字段访问、已有锚点或上游同名记录。比如 `SpawnNPC` 从 7.15 槽 269 迁到 7.58 槽 273，当前 Opcode 为 374。两版分支的参数传递和条件相同，三个 Spawn 分支记录的长度均增加 8 字节。`ActionEffect1` 从槽 228 迁到 232，当前 Opcode 为 400，两版分支记录的长度同为 120 字节。

第二轮核对剩余 615 行，新增 62 个旧名称，当前共填入 222 个 Packet 名和 36 条旧注释。比对时把记录 Opcode 和长度的辅助函数从业务调用指纹中分离，核对各入口的字段访问、参数传递和被调用函数。比如 `QuestRecomplete` 保留槽 0，两版分支连续调用的三个函数指纹均相同。`MapUpdate` 系列在两版分支均传递四个字段地址和一个字节参数，各变体的字段位置相同。`Invite` 从 131 迁到 134，两版读取相同位置的子命令，并按同样的 15 项分发表转发。仍有 553 行缺少足够的命名证据，其中 283 行与其他 Opcode 共用 Zone 分支入口，270 行具有单独的入口。一个回收的 IDA 数据库对应的 PE 头时间戳比 7.15 样本早，提取的 696 个分支没有提供可独立确认的新增映射。[国服 7.58 名称表](../src/FFXIVPatchParser/Definitions/OpcodeResearch.Cn758.json)

第三轮结合上下锚点的槽位偏移、区间内处理顺序、归一化函数签名及字段和调用结构，再补入 154 个名称。该轮结束时表中有 376 个已对应的包名，399 个包名留空。对于多个同族分支共享处理结构的区间，槽位顺序为额外证据，置信度低于两版唯一的函数指纹。多条旧记录竞争同一新槽位时，保留待定。

该轮临时把 119 个槽号后缀更新为当前 PacketID。另有两项结合两版共有的诊断格式串，改为 `DebugPrintAcceptedQuests` 和 `DebugPrintAcceptedLeves`，分别注释任务和理符的输出字段。现行名称使用下文的固定组内序号。[国服 7.58 名称表](../src/FFXIVPatchParser/Definitions/OpcodeResearch.Cn758.json)

### 第四轮槽位核对

按旧槽位顺序检查区间两端，独立比对中点的处理函数。偏移一致时抽查跨模块的分支与字段访问，再应用整段偏移。发现断点时，从中点递归拆分区间，直到能定位新增、移除或复用的位置。例如 `Cabinet` 的旧槽 457 对应现槽 469，两版均复制前 131 字节。紧随其后的现槽 470 读取同一对象的扩展数据，旧槽 458 对应现槽 471。旧槽 556 的独立 96 字节复制分支在当前版本消失，前后锚点分别是旧 555 → 现 569 和旧 557 → 现 570，偏移由 +14 变为 +13。[衣柜结构](https://github.com/aers/FFXIVClientStructs/blob/aad0de66f0a6b49f257d224499dd685ceba567da/FFXIVClientStructs/FFXIV/Client/Game/UI/Cabinet.cs)

共用 Zone 分支的槽位继续追到模块内部的分发器。例如跨服通讯贝的现槽 81 按 Opcode 528 分流，更新同一缓存中的成员记录。宇宙探索把 Opcode 交给各模块的第二层分发器，按专用分支区分一批沿用旧 `Null` 暂名的槽位。现槽 757 由另一个已注册的回调处理，分支按四种事件子类型执行，相关对象读取 `MassivePcContentTextData`。仅能确认模块时保留模块名加当前 PacketID 的暂名。公开的同期国服 Opcode 表用于独立交叉核对。旧槽 2 → 现槽 3 两版均进入时钟同步处理，保留历史名 `Pong`。旧槽 3 → 现槽 4 的 `Init` 则沿用历史名称和相邻槽位顺序。[同期国服 Opcode 表](https://github.com/karashiiro/FFXIVOpcodes/blob/71be022a7d9a8e8cdbdaa9780cfc29eaae176664/FFXIVOpcodes/Ipcs_cn.cs)

逐槽检查了新版 775 行，新增填充 342 个名称或暂名、订正 18 个已填名称，共 718 行有名，其中 12 行沿用 `Null` 或 `Unk` 暂名。旧枚举的 641 个描述性名称中，640 个有唯一对应，另一个是已移除的旧槽 556。当时留空的 57 行都进入两个共用 Zone 入口，40 行进入 `0x18DB6C9` 转发，17 行进入 `0x18DB6DD` 退出。其中 36 行已定位旧槽位，但历史记录也无名。现槽 396 至 407 只能确定覆盖旧槽 386 至 395 并增加了两项，各槽共用相同行为，无法逐项确定。余下 9 行尚缺可命名的处理分支。各行仍可按 PacketID、Opcode 和 Zone 分支地址查询。[国服 7.58 名称表](../src/FFXIVPatchParser/Definitions/OpcodeResearch.Cn758.json)

### Packet 命名与复核

同一功能组的暂名在首次整理时按槽位顺序分配序号。例如掉落组保留 `Loot1`、`Loot2`、`LootMessage`、`Loot4`、`Loot5`、`Loot6`，具体名称仍占用原来的组内位置。后续构建用匹配到的处理函数沿用名称，新成员使用未分配的序号。两版同一名称的实际 PacketID 相减才是槽位偏移。例如旧槽 319 和现槽 324 同为 `Loot1`，偏移为 +5。`EventPlay4` 和 `MapUpdate4` 等数字表示实际变体，继续使用原值。`Null` 保留槽号，57 个缺少名称的有效槽显示为 `Unk{PacketID}`。例如 279 为 `ActorSetPos`，两版分支采用相同的参数和条件，现槽 280 则进入同构建的通用转发。[国服 7.58 名称表](../src/FFXIVPatchParser/Definitions/OpcodeResearch.Cn758.json)

国服两版的 255–258 对应 7.15 的 251–254。现槽 255 和 257 分别复制任务管理器的 160 字节、96 字节数组，256 和 258 都按 8 位下标更新第一个数组的完整字节。上下游资料暂未确认这些数组对应的游戏功能。259 至 264 覆盖或更新采集笔记、采集物品、制作笔记和已完成配方位表。261 使用 8 位下标，264 使用 16 位下标，两者都覆写整个字节。266 只确认写入日志区的 8 位和 16 位字段，267 保存数据后通知当前的理符任务分配处理器。367 直接输出 `FREE WORK INFO` 和工作区诊断字段，因此命名为 `DebugPrintFreeWorkInfo`。[QuestManager 结构](https://github.com/aers/FFXIVClientStructs/blob/aad0de66f0a6b49f257d224499dd685ceba567da/FFXIVClientStructs/FFXIV/Client/Game/QuestManager.cs) · [事件类型定义](https://github.com/aers/FFXIVClientStructs/blob/aad0de66f0a6b49f257d224499dd685ceba567da/FFXIVClientStructs/FFXIV/Client/Game/Event/EventHandler.cs)
