# 特色角色 AI：张量编码与候选合同（M2-01）

状态：**M2-01 冻结设计合同（待独立复核）**
更新日期：2026-11-28
合同版本：`schema_version = "ai-tensor-contract-v1"` / `layout_version = 1` / `feature_version = 1` / `capability_contract_version = 1`
计划依据：[特色角色 AI 开发计划与技术设计方案](./CHARACTER_AI_DESIGN_AND_PLAN.md)（§4.2–4.5、M2）、[候选生成与恢复设计合同（M1-01）](./CHARACTER_AI_CANDIDATE_AND_RECOVERY_CONTRACT.md)
机器可读原件：[manifest.v1.json](../tests/ai-tensor-contract-v1/manifest.v1.json)、[samples.v1.json](../tests/ai-tensor-contract-v1/samples.v1.json)

> [!NOTE]
> 本文档及配套 schema/manifest、固定样本和短校验仅构成 **M2-01（冻结张量与候选合同）** 交付，供后续 M2-02 特征编码、M2-03 宿主推理调度、M2-04 数据导出、M2-05 模型图与后端预检共用。**本文不宣称生产编码器、推理调度器、后端、数据导出、训练闭环、整个 M2、Windows/Android 平台或 V5 G2 已实现或通过验收。**

---

## 1. 基线核对、设计叙述与现行 C# API 差异

### 1.1 工作树与基线身份

| 核对项 | 实际观测结果 | 说明 |
|---|---|---|
| 当前任务隔离工作树 | `C:/Users/sncdc/.agent-mesh-bridge/tasks/thread_20261128_170137_8f31/worktree` | Bridge 独立工作树，仅写本工作树 |
| 当前任务分支 | `mesh/task/thread_20261128_170137_8f31` | 从目标基线 `ai_dev` 建立 |
| 起点 HEAD commit | `5088ddc017e3a547e7182c12f553536250edfa0f` | M1-06 验收通过的本地合入（`Merge thread_20261128_143217_be34`） |
| 起点 Git tree | `25f730d0631c2e058c3d5f4471af6e8f5afe3d56` | 与指定 `ai_dev` 源检出完全一致，启动时工作区干净 |
| 主检出工作区 | `D:/majiang`（`chore/cleanup-step1-20261110 @ 70f0ddc0c39cfad00df2cc9f1c0117e0a5d9b9c6`） | 保留既有未提交文件，保持只读未触动 |
| `Mahjong.Ai` 目标框架与依赖边界 | `netstandard2.1` / C# 9.0，仅引用 `Mahjong.Domain`（[Mahjong.Ai.csproj](../dotnet/src/Mahjong.Ai/Mahjong.Ai.csproj)） | 受 [DependencyDirectionTests.cs](../dotnet/tests/Mahjong.Architecture.Tests/DependencyDirectionTests.cs) 强制约束；本任务不改生产源码、规则、暴露面与哈希 |

### 1.2 设计历史叙述与当前 C# 实现差异清单

以 `5088ddc0` 当前 C# 捕获、投影、候选、回执与恢复代码为准，下列差异必须由后续 M2-02..M2-05 明确遵守：

| 主题 | 设计文档历史叙述 / V4 概念 | 现行 C# 实现（`5088ddc0` 实测） | 本合同冻结裁决 |
|---|---|---|---|
| **花色枚举 vs 34 维 `TypeIndex` 顺序** | §3 / §4.3 泛称“万/筒/索” | [TileId.cs#L12-L81](../dotnet/src/Mahjong.Domain/TileId.cs#L12-L81) 定义 **`TileId.TypeIndex` 为万 `0..8`、索 `9..17`、筒 `18..26`、风 `27..30`、三元 `31..33`**，而 `TileSuit` 枚举为 `Man=0, Pin=1, Sou=2`；[ScoringModels.cs#L245-L264](../dotnet/src/Mahjong.Domain/Rules/ScoringModels.cs#L245-L264) `TileFacts.DoraIndicatorTarget` 按 `TypeIndex` 计算；但 [ScoredCheatBasicAiStrategy.cs#L1105](../dotnet/src/Mahjong.Ai/ScoredCheatBasicAiStrategy.cs#L1105) 误用 `(int)indicator.Suit * 9` 导致筒/索宝牌互换（见 §7.1 已知缺陷 D-01） | **34 维牌种轴严格采用 `TileId.TypeIndex`（万 `0..8` / 索 `9..17` / 筒 `18..26` / 风 `27..30` / 三元 `31..33`）**；1D-Conv Suit-Isolated Stem 按 `[0:9]` 万、`[9:18]` 索、`[18:27]` 筒、`[27:34]` 字切分；宝牌指示牌转换严格采用 `TileFacts.DoraIndicatorTarget(typeIndex)` |
| **运行时投影类型** | §4.2 提到“复用 `AiSeatSnapshot` / `AiCheatView`” | [AiSeatSnapshot.cs](../dotnet/src/Mahjong.Ai/AiSeatSnapshot.cs) 与 [AiDecisionContext.cs](../dotnet/src/Mahjong.Ai/AiDecisionContext.cs) 仅作为 V4 迁移纯值模型存在，**未接入** [TableActor.cs](../dotnet/src/Mahjong.TableRuntime/TableActor.cs) / [LocalTableDriver.cs](../dotnet/src/Mahjong.LocalHost/LocalTableDriver.cs)；现行在线权威捕获路径为普通窗 `TableActor.CaptureAiObservationAsync` -> `AiObservation`（[TableActor.cs#L6775-L6877](../dotnet/src/Mahjong.TableRuntime/TableActor.cs#L6775-L6877)）与千术窗 `TableActor.CaptureAiCheatOpportunityAsync` -> `TableAiCheatOpportunity`（含 `AiCheatOpportunity` + `ScoredCheatVisibleContext` + `SpentThisRound`，[TableActor.cs#L6923-L7433](../dotnet/src/Mahjong.TableRuntime/TableActor.cs#L6923-L7433)） | M2-02 编码器直接消费现行权威捕获产物（`AiObservation` 及 `AiCheatOpportunity` + 补齐后的同次捕获上下文），不强行绕回未接线的 `AiSeatSnapshot` |
| **手牌与摸牌包含关系** | V4 `PlayerView.myClosedTiles` 不含 `myDrawnTile` | [TableActor.cs#L6849-L6850](../dotnet/src/Mahjong.TableRuntime/TableActor.cs#L6849-L6850) 传入 `MyHandTileIds = _round.Tiles.TilesInZone(TileZone.Hand, seat)` **已包含 `MyDrawnTileId`**；而 [AiSeatFacts](../dotnet/src/Mahjong.Ai/AiCheatView.cs#L131-L139) 将 `MyClosedTileIds` 与 `MyDrawnTileId` 分列 | 编码器对 `MyHandTileIds ∪ {MyDrawnTileId}` 按物理 `TileId (0..135)` 去重（136-bit 位图），兼容两种来源且绝不重复计入摸牌 |
| **他席暗杠隔离** | §4.3 要求他席暗杠实体不进张量 | [TableActor.BuildScoredVisibleContextForSeat](../dotnet/src/Mahjong.TableRuntime/TableActor.cs#L7411-L7416) 与 [TableVisibilityProjection.cs#L1105-L1110](../dotnet/src/Mahjong.TableRuntime/TableVisibilityProjection.cs#L1105-L1110) 正确排除了他席 `ClosedKan`；**但 [TableActor.BuildVisibleMelds(null)](../dotnet/src/Mahjong.TableRuntime/TableActor.cs#L7967-L8002) 在 `ProcessAiObservation` 中未过滤他席 `ClosedKan`**（缺口 G-01 / 缺陷 D-02） | 合同强制禁止将他席 `ClosedKan` 牌实体编码进 `meld_count_rel1..3` 与 `unseen_count_norm`，他席暗杠只允许以公开次数写入 `concealed_kan_count_rel1..3`；M2-02 必须同步修复 `BuildVisibleMelds` |
| **牌河标记（`IsRiichi`/`IsClaimed`/`IsTsumogiri`）** | §4.3 要求保留牌河顺序、被鸣标记与摸切/手切 | [AiVisibleDiscard](../dotnet/src/Mahjong.Ai/AiObservation.cs#L52-L70) 已有 `IsRiichi` 与 `IsClaimed`，但 **[TableActor.BuildVisibleDiscards](../dotnet/src/Mahjong.TableRuntime/TableActor.cs#L8004-L8017) 当前硬编码两者为 `false`、丢弃了已被鸣离开 `TileZone.Discard` 的弃牌、且不含 `IsTsumogiri`**；而 [LocalSnapshotFacts.cs#L266-L311](../dotnet/src/Mahjong.LocalHost/LocalSnapshotFacts.cs#L266-L311) 已从 `RoundEvent` 完整推导出 `RiichiDiscard` 与 `Tsumogiri`（缺口 G-02 / G-03） | 合同冻结牌河 6 通道语义（含顺序、被鸣、立直宣言、摸切、赤五），未接线前缺失标志默认 `0.0`，并在 §6 给出 M2-02 最小接线位置 |
| **墙牌 `TileMark` 授权可见性** | M1-06 验收已收紧按席授权 | [TableVisibilityProjection.cs#L1358-L1455](../dotnet/src/Mahjong.TableRuntime/TableVisibilityProjection.cs#L1358-L1455) 与 [TableProjectionContractMapper.cs#L869-L895](../dotnet/src/Mahjong.TableRuntime/TableProjectionContractMapper.cs#L869-L895)（commit `afa60c8d`）及 [TableActor.cs#L7115-L7119](../dotnet/src/Mahjong.TableRuntime/TableActor.cs#L7115-L7119) 严格按本席有效 `TileMark` 集合过滤 `BeamSwapCandidate.TileId`，未标记暗槽 `TileId = null` | 合同严格遵守 M1-06 按席 `TileMark` 授权边界：仅本席有效 `TileMark` 揭示的墙槽/他席手牌可入张量，未授权暗槽固定编码未知标记且 `tile = 0.0` |
| **普通动作与千术捕获时序** | §4.2 提到单次捕获同时带普通与千术 | [LocalTableDriver.DriveOneAsync](../dotnet/src/Mahjong.LocalHost/LocalTableDriver.cs#L487-L682) 先执行 `TryAiCheatAsync`（此时 `pending == null`，`DecisionId = null`），若跳过或完成后再 `OpenDecisionAsync` + `CaptureAiObservationAsync`；一次前向仅服务当前冻结窗口（普通窗或千术窗） | 本合同允许单模型图双头（`ordinary_logits` + `cheat_logits`），每次捕获只激活对应头及对应 mask（普通窗 `cheat_option_mask` 全 0；千术窗 `legal_action_mask` 可为全 0），与 §3 “一次前向只服务一个窗口”完全一致 |

---

## 2. 版本化张量清单、索引、序列化与兼容性合同（验收 1）

### 2.1 张量总表（7 输入 + 3 输出）

所有运行时张量采用 **IEEE-754 binary32 (`float32`)、小端（Little-Endian）、行优先连续布局（Row-Major / C-Contiguous）、严格有限值（禁止 `NaN` / `±Infinity`，零值规范化为 `+0.0f`）**。

> [!IMPORTANT]
> **为何运行时 Mask 采用 `float32` `{0.0f, 1.0f}`**：Unity Sentis 2.4.1 原生张量类型仅覆盖 `Tensor<float>` 与 `Tensor<int>`，不原生提供 `bool` / `uint8` 推理输入；将 `legal_action_mask` 与 `cheat_option_mask` 冻结为严格二值 `float32`（`1.0f` = 合法可选，`0.0f` = 屏蔽/padding/禁止）可同时满足 Sentis CPU、ONNX Runtime CPU、PyTorch 及 C# 单类型 `Span<float>` 零分配缓冲池，零类型转换开销。离线数据集分片（M2-04）可在磁盘按 `uint8` `{0,1}` 可选压缩存储，读取时无损转回 `float32` `{0.0f, 1.0f}`。

| 张量名 | 角色 | 批形状 | 单样本形状 | 单样本元素数 | 单样本字节 | Dtype | 约束 / 说明 |
|---|---|---|---|---:|---:|---|---|
| `board_features` | Input | `[B, 76, 34]` | `[76, 34]` | `2,584` | `10,336` | `float32` | 无 padding；34 维严格按 `TileId.TypeIndex` |
| `legal_action_features` | Input | `[B, 48, 24]` | `[48, 24]` | `1,152` | `4,608` | `float32` | 槽位 `0..N-1` 按捕获顺序；`N..47` 全 `0.0f` |
| `legal_action_mask` | Input | `[B, 48]` | `[48]` | `48` | `192` | `float32` | 严格 `{0.0f, 1.0f}`；padding 位必须 `0.0f` |
| `cheat_context` | Input | `[B, 20]` | `[20]` | `20` | `80` | `float32` | L1 纯普通窗全 `0.0f`（匹配零初始化残差适配器） |
| `character_style` | Input | `[B, 5]` | `[5]` | `5` | `20` | `float32` | 每维 `[0.0f, 1.0f]`；中性 `[0.5, 0.5, 0.5, 0.5, 0.5]` |
| `cheat_option_features` | Input | `[B, 65, 28]` | `[65, 28]` | `1,820` | `7,280` | `float32` | 槽 `0` 仅可选激活跳过；槽 `1..M` 按捕获顺序；其余全 `0.0f` |
| `cheat_option_mask` | Input | `[B, 65]` | `[65]` | `65` | `260` | `float32` | 严格 `{0.0f, 1.0f}`；已付费 offer 与普通窗槽 `0` 必为 `0.0f` |
| **输入合计** | — | — | — | **`5,694`** | **`22,776`** | `float32` | 单样本约 **22.2 KB**，L1 缓存友好 |
| `ordinary_logits` | Output | `[B, 48]` | `[48]` | `48` | `192` | `float32` | 解码前按 `legal_action_mask == 1.0f` 屏蔽（`-1e9` 或 `-inf`） |
| `cheat_logits` | Output | `[B, 65]` | `[65]` | `65` | `260` | `float32` | 解码前按 `cheat_option_mask == 1.0f` 屏蔽 |
| `value` | Output | `[B, 1]` | `[1]` | `1` | `4` | `float32` | 训练价值头（推理可忽略或可选导出） |

### 2.2 相对座位与 34 维牌种索引合同

- **相对座位**：`relSeat = (absSeat - viewerSeat + 4) % 4`：`0` = 自家（本席）、`1` = 下家（Shimocha）、`2` = 对家（Toimen）、`3` = 上家（Kamicha）。
- **本席自风**：`viewerSeatWind = ((viewerSeat - dealerSeat + 4) % 4) + 1`（`1`=东、`2`=南、`3`=西、`4`=北），与 [BasicAiStrategy.cs#L406](../dotnet/src/Mahjong.Ai/BasicAiStrategy.cs#L406) 一致。
- **物理牌实体（`0..135`）与 34 维牌种索引（严格匹配 [TileId.cs#L53-L109](../dotnet/src/Mahjong.Domain/TileId.cs#L53-L109)）**：
  - `typeIndex = tileId >> 2`，`copyIndex = tileId & 3`。
  - `0..8`：万子 `1m..9m`（实体 `0..35`，赤五万 `TileId = 19`, `typeIndex = 4, copyIndex = 3`）。
  - `9..17`：**索子** `1s..9s`（实体 `36..71`，赤五索 `TileId = 55`, `typeIndex = 13, copyIndex = 3`）。
  - `18..26`：**筒子** `1p..9p`（实体 `72..107`，赤五筒 `TileId = 91`, `typeIndex = 22, copyIndex = 3`）。
  - `27..30`：风牌（`27`=东、`28`=南、`29`=西、`30`=北，实体 `108..123`）。
  - `31..33`：三元牌（`31`=白、`32`=发、`33`=中，实体 `124..135`）。
- **宝牌指示牌 -> 宝牌目标牌种**（严格匹配 [ScoringModels.cs#L245-L264](../dotnet/src/Mahjong.Domain/Rules/ScoringModels.cs#L245-L264)）：
  - 数牌 `0 <= t < 27`：`suitBase = (t / 9) * 9`，`target = suitBase + ((t - suitBase + 1) % 9)`（如 `9m(8)->1m(0)`、`5p(22)->6p(23)`）。
  - 风牌 `27 <= t < 31`：`target = 27 + ((t - 27 + 1) % 4)`。
  - 三元 `31 <= t < 34`：`target = 31 + ((t - 31 + 1) % 3)`。

### 2.3 `board_features` `[76, 34]` 逐通道冻结表

| 通道范围 | 通道索引与名称 | 授权来源 | 归一化 / 单位 | 默认 / 未知值 | 现行接线状态 |
|---|---|---|---|---|---|
| **A. 本席闭手与摸牌** (`0..7`) | `0..3`: `own_hand_ge1..ge4` | `MyHandTileIds ∪ {MyDrawnTileId}` 按物理 `TileId` 去重 | 二值温度计（`count >= k ? 1 : 0`） | `0.0` | 已就绪 |
| | `4`: `own_hand_has_red_five` | 本席手牌物理 `IsRedFive`（仅 `t ∈ {4,13,22}` 可为 1） | 二值 `{0, 1}` | `0.0` | 已就绪 |
| | `5`: `own_drawn_tile` | `MyDrawnTileId.TypeIndex` | one-hot `{0, 1}` | `0.0`（响应窗/无摸牌） | 已就绪 |
| | `6`: `own_drawn_is_red_five` | `MyDrawnTileId.IsRedFive` | 二值 `{0, 1}` | `0.0` | 已就绪 |
| | `7`: `own_hand_marked_by_self` | 本席有效 `TileMarkGroups` 中 `Area == OwnHand` | `count / 4.0` | `0.0` | 普通窗缺口 **G-06** |
| **B. 四席可见副露** (`8..15`) | `8`: `meld_count_rel0` | 本席全部副露 `MyMelds`（含本席暗杠） | `count / 4.0` | `0.0` | 已就绪 |
| | `9..11`: `meld_count_rel1..rel3` | 他席**公开副露**（吃/碰/大明杠/加杠；**严禁含他席暗杠实体**） | `count / 4.0` | `0.0` | 普通窗缺口 **G-01** |
| | `12..15`: `meld_has_red_five_rel0..rel3` | 同上副露物理 `IsRedFive`（不含他席暗杠） | 二值 `{0, 1}` | `0.0` | 同 **G-01** |
| **C. 四席牌河** (`16..39`，每相对席 6 通道，`base = 16 + r*6`) | `base+0`: `river_count_rel{r}` | 相对席 `r` 全部公开弃牌（含在河与被鸣弃牌） | `count / 4.0` | `0.0` | 缺口 **G-02** |
| | `base+1`: `river_recency_rel{r}` | 牌河顺序：相对席 `r` 弃牌 0-based 序号 `idx` 取最大 | `min((idx + 1) / 24.0, 1.0)` | `0.0`（未舍此种） | 活河已就绪；被鸣见 **G-02** |
| | `base+2`: `river_claimed_rel{r}` | `AiVisibleDiscard.IsClaimed`（被鸣标记） | 二值 `{0, 1}` | `0.0` | 缺口 **G-02** |
| | `base+3`: `river_riichi_discard_rel{r}` | `AiVisibleDiscard.IsRiichi`（立直宣言牌） | 二值 `{0, 1}` | `0.0` | 缺口 **G-02** |
| | `base+4`: `river_tsumogiri_latest_rel{r}` | 相对席 `r` 最近一次舍出该牌种是否为摸切 | 二值 `{0, 1}` | `0.0`（手切或未提供） | 缺口 **G-03** |
| | `base+5`: `river_has_red_five_rel{r}` | 相对席 `r` 弃牌中该牌种含赤五 | 二值 `{0, 1}` | `0.0` | 活河已就绪 |
| **D. 宝牌、未见枚数、末弃牌与授权标牌** (`40..48`) | `40`: `dora_indicator_count` | 公开 `VisibleDoraIndicators`（最多 5 张，不含里宝） | `count / 4.0` | `0.0` | 已就绪 |
| | `41`: `dora_tile_count` | 由 `VisibleDoraIndicators` 经 `TileFacts.DoraIndicatorTarget` 推导 | `min(hits / 5.0, 1.0)` | `0.0` | 已就绪 |
| | `42`: `unseen_count_norm` | **136-bit 物理实体去重计数**（见 §2.3.1） | `(4 - seenUnique[t]) / 4.0` | `1.0`（全未见） | 已就绪（依赖 **G-01** 去暗杠） |
| | `43`: `last_discard_type` | `BasicAiContext.LastDiscard` | one-hot `{0, 1}` | `0.0` | 普通窗已就绪；千术窗见 **G-05** |
| | `44`: `last_discard_is_red_five` | `BasicAiContext.LastDiscard.IsRedFive` | 二值 `{0, 1}` | `0.0` | 同上 |
| | `45..47`: `marked_opp_hand_rel1..rel3` | 本席有效 `TileMarkGroups` 中 `Area == OpponentHand` | `count / 4.0` | `0.0` | 千术窗已就绪；普通窗见 **G-06** |
| | `48`: `marked_beam_slot_type` | 挂起 `BeamSwapOffer` 中 `Marked == true && TileId != null` 槽位 | `count / 4.0` | `0.0` | 千术窗已就绪 |
| **E. 场况与四席状态广播** (`49..75`，沿 34 轴广播常量) | `49..51`: `round_wind_east/south/west` | `RoundWind ∈ {1, 2, 3}` | one-hot `{0, 1}` | `0.0` | 已就绪 |
| | `52..55`: `seat_wind_east/south/west/north` | `viewerSeatWind ∈ {1, 2, 3, 4}` | one-hot `{0, 1}` | `0.0` | 已就绪 |
| | `56`: `round_number_norm` | `RoundNumber ∈ 0..3` | `clamp(roundNumber / 3.0, 0, 1)` | `0.0` | 千术窗缺口 **G-05** |
| | `57`: `honba_norm` | `HonbaSticks >= 0` | `clamp(honba / 8.0, 0, 1)` | `0.0` | 千术窗缺口 **G-05** |
| | `58`: `riichi_sticks_norm` | `RiichiSticks >= 0` | `clamp(riichiSticks / 8.0, 0, 1)` | `0.0` | 千术窗缺口 **G-05** |
| | `59`: `remaining_wall_norm` | `RemainingWallCount`（初始发牌后 `69`，范围 `0..70`） | `clamp(wall / 70.0, 0, 1)` | `0.0` | 已就绪 |
| | `60`: `score_self_norm` | `Scores[viewerSeat]` | `clamp((s - 25000) / 50000, -2, 2)` | `0.0` | 已就绪 |
| | `61..63`: `score_diff_rel1..rel3` | `Scores[abs(r)] - Scores[viewerSeat]` | `clamp(diff / 50000, -2, 2)` | `0.0` | 已就绪 |
| | `64..67`: `is_riichi_rel0..rel3` | 四席公开立直状态（`rel0` 自 `BasicContext.IsRiichi`） | 二值 `{0, 1}` | `0.0` | 他席立直缺口 **G-04** |
| | `68..71`: `concealed_kan_count_rel0..rel3` | 四席暗杠**次数**（`0..4`，**不含任何牌实体**） | `clamp(count / 4.0, 0, 1)` | `0.0` | 缺口 **G-01 / G-04** |
| | `72..74`: `phase_is_turn / response / chankan` | `RoundPhase`（Turn=`Draw/KanDraw/CheatWindow/Discard`） | 二值 `{0, 1}` | `0.0` | 普通窗已就绪；千术窗见 **G-05** |
| | `75`: `is_furiten_self` | 本席私有振听状态（绝不含他席振听） | 二值 `{0, 1}` | `0.0`（未提供时） | 缺口 **G-04** |

#### 2.3.1 本席可见实体去重与未见枚数规则（`channel 42`）

编码器在栈上分配 136 字节（或 `ulong[3]`）位图 `seenPhysical[0..135]`，按物理 `TileId.Value` 并集去重统计下列**且仅下列**本席可见或获授权的实体集合：
1. 本席闭手与摸牌：`MyHandTileIds ∪ {MyDrawnTileId}`；
2. 本席全部副露：`MyMelds`（含本席暗杠）；
3. 他席公开副露：仅 `Chi / Pon / OpenKan / AddedKan`（**绝不含他席 `ClosedKan`**）；
4. 四席公开弃牌：`VisibleDiscards`（若被鸣弃牌同时出现在原弃牌河历史与鸣牌者的副露中，因物理 ID 相同仅计 1 次，见样本 `S01` 中 `TileId 36` 验证）；
5. 公开宝牌指示牌：`VisibleDoraIndicators`（绝不含里宝）；
6. 本席有效 `TileMark` 追踪实体：仅 `Area != AiTileMarkArea.NotVisible`（即 `OwnHand / OpponentHand / Discard / ExposedMeld / ExposedIndicator`；停留在暗墙中的 `NotVisible` 实体不计入公开可见）；
7. 当前挂起且已授权的千术预览实体：`SleeveBloomOffer` 的 `First/Second/Third`（仅 Offer 阶段）与 `BeamSwapOffer` 中 **`Marked == true && TileId.HasValue`** 的墙槽实体（暗槽绝不计入）。

对每种牌 `t ∈ 0..33`，`seenUnique[t] = count(id ∈ [4t, 4t+3] where seenPhysical[id]) ∈ [0, 4]`，`board_features[42, t] = (4 - seenUnique[t]) / 4.0f`。

### 2.4 `legal_action_features` `[48, 24]`、`legal_action_mask` `[48]` 与容量边界证明

#### 2.4.1 普通动作容量推演与整窗回退（不把未验证容量写成规则上限）

1. **现行权威枚举器 [LocalCandidateProvider.cs](../dotnet/src/Mahjong.LocalHost/LocalCandidateProvider.cs) 实测与穷举边界**：
   - **自己回合（`DeriveTurnCandidates`，L394–560）**：`Discard <= 14`、`Tsumo <= 1`、`Riichi <= 14`（按 `(TypeIndex, IsRedFive)` 去重）、`ClosedKan <= 3`（每 1 暗杠消耗 4 同种牌并缩减 `Riichi` 键数至少 2）、`AddedKan <= 4`（需已有碰副露，此时 `Riichi == 0` 且手牌 `<= 14 - 3m`）。严格上界 **`<= 29`**（若未来开放九种九牌 `Other` 则 **`<= 30`**）。
   - **他家打牌响应（`DeriveResponseCandidates`，L562–649）**：`Ron <= 1`、`Pon <= C(c0, 2) <= 3`、`OpenKan <= 1`、`Pass = 1`；而 `FindAllChiCombinations`（L86–155）对物理拷贝做笛卡尔积 $c_{-2}c_{-1} + c_{-1}c_{+1} + c_{+1}c_{+2}$（满足 $c_{-2},c_{-1},c_{+1},c_{+2} \in [0..4]$、$c_0 \in [0..3]$、$\sum c_i \le 13$）。在 [M201RealCandidateBoundaryTests.cs](../dotnet/tests/Mahjong.LocalHost.Tests/M201RealCandidateBoundaryTests.cs) 对全部合法整数组合穷举并调用真实 `LocalCandidateProvider.DeriveResponseCandidates` 实测证明：
     - **精确最大值 = `38`**，由合法手牌 `333m 4444m 6666m 77m` 响应上家打 `5m` 实现（`1 Ron + 36 Chi + 1 Pass = 38`，见样本 `S10A`）。
2. **首版冻结容量与整窗回退**：
   - 首版冻结 **`K_ord = 48`**（严格覆盖现行 `LocalCandidateProvider` 实测最大值 `38` 并预留 10 槽余量）。**明确声明 `48` 是 v1 张量合同容量，而非普遍麻将规则或未来自定义枚举器的绝对上限。**
   - **溢出整窗回退（禁止截断）**：若捕获到 `observation.LegalActions.Count > 48`（或 `== 0`），编码器**禁止截断列表再送模型**，必须返回 `ORDINARY_CAPACITY_OVERFLOW`（`legal_action_mask` 全 `0.0f`），由宿主直接走整窗启发式回退（`BasicAiStrategy` / 配置的 `FallbackProfileId`），在全量原始 `observation.LegalActions` 上裁决（见样本 `S10B`）。

#### 2.4.2 逐特征冻结表（`legal_action_features[i, 0..23]`）

槽位 `i ∈ [0, N-1]` 严格对应 `observation.LegalActions[i]` 的**权威捕获顺序**；`legal_action_mask[i] = 1.0f`。槽位 `N..47` 全部 `legal_action_mask = 0.0f` 且 24 维特征全 `0.0f`。

| 特征索引 | 名称 | 语义、公式与可区分能力 | 默认/无牌值 |
|---:|---|---|---|
| `0..12` | 动作类型 one-hot（13 维） | `0:Pass`, `1:Discard`, `2:Tsumo`, `3:Ron`, `4:Chi`, `5:Pon`, `6:ClosedKan`, `7:OpenKan`, `8:AddedKan`, `9:Riichi`, `10:Draw`, `11:AbortiveNineTerminals`, `12:OtherNonAbortive`。**严格区分暗杠/大明杠/加杠与九种九牌**（要求 `BasicContext.CandidateFacts` 显式提供 `KanKind`/`AbortiveDraw`，缺失时 fail-closed 回退，绝不猜测） | `0.0` |
| `13` | `primary_type_norm` | `(primaryTile.TypeIndex + 1) / 34.0`（`+1` 使 `1m` 与无牌 `0.0` 区分） | `0.0` |
| `14` | `primary_is_red_five` | `primaryTile.IsRedFive ? 1.0 : 0.0`（**区分赤五打牌/立直与普通五**） | `0.0` |
| `15` | `primary_is_tsumogiri` | `Kind ∈ {Discard, Riichi} && primaryTile == MyDrawnTileId ? 1.0 : 0.0`（物理 ID 比较，**精确区分同牌种摸切与手切**） | `0.0` |
| `16` | `primary_dora_count_norm` | `clamp((doraTargetHits[typeIndex] + (isRed5 ? 1 : 0)) / 5.0, 0, 1)` | `0.0` |
| `17` | `primary_suit_group_norm` | `(suitGroup + 1) / 5.0`（万=0, 索=1, 筒=2, 风=3, 三元=4） | `0.0` |
| `18` | `consumed0_type_norm` | 鸣牌/杠消耗手牌的最小牌种 `(minType + 1) / 34.0`（加杠为手中第 4 张） | `0.0` |
| `19` | `consumed1_type_norm` | 吃/碰/大明杠/暗杠消耗手牌的最大牌种 `(maxType + 1) / 34.0`（加杠为 `0.0`） | `0.0` |
| `20` | `consumed_red_five_count_norm` | 消耗手牌中赤五枚数 `/ 2.0`（**区分含赤五吃/碰/杠与普五吃/碰/杠**） | `0.0` |
| `21` | `chi_shape_code` | 仅 `Chi` 非零：目标牌为最低 `0.25`（如 5m 吃 67m）、嵌张中位 `0.50`（5m 吃 46m）、最高 `0.75`（5m 吃 34m）；**区分同一弃牌的三种吃型** | `0.0` |
| `22` | `consumed_hand_count_norm` | 实际消耗手牌张数 `/ 4.0`：加杠 `0.25`、吃/碰 `0.50`、大明杠 `0.75`、暗杠 `1.00` | `0.0` |
| `23` | `consumed_uses_drawn_tile` | `ClosedKan` / `AddedKan` 消耗牌含 `MyDrawnTileId` 时为 `1.0` | `0.0` |

### 2.5 `cheat_context` `[20]` 与 `character_style` `[5]` 冻结表

- **`character_style` `[5]`**：直接映射 [CharacterStyle](../dotnet/src/Mahjong.Ai/CharacterAiProfile.cs#L44-L70) 五维 `[0:aggression, 1:meld_tendency, 2:flush_tendency, 3:defense, 4:cheat_aggression]`，每维 `[0.0f, 1.0f]`，中性默认值 `[0.5f, 0.5f, 0.5f, 0.5f, 0.5f]`。
- **`cheat_context` `[20]`**（普通窗 / L1 无千术模式下**全 `0.0f`**）：

| 索引 | 名称 | 授权来源与公式 | 默认值 |
|---:|---|---|---|
| `0` | `cheat_window_active` | 当前为千术评估窗 `1.0`，纯普通窗 `0.0` | `0.0` |
| `1` | `is_offer_choice` | `opportunity.IsOfferChoice ? 1.0 : 0.0` | `0.0` |
| `2..4` | `stage_activation / sleeve_offer / beam_offer` | 三阶段互斥标志（激活 / 袖里藏花 offer / 偷梁换柱 offer） | `0.0` |
| `5` | `cheat_points_norm` | `clamp(opportunity.CheatPoints / 100.0, 0, 4)` | `0.0` |
| `6` | `spent_this_round_norm` | `clamp(captured.SpentThisRound / 60.0, 0, 4)`（源自权威账本 `GetAiCheatSpentThisRound`） | `0.0` |
| `7` | `reserve_margin_norm` | `clamp((CheatPoints - policy.ReservePoints) / 100.0, -1, 4)`（负值表示跌破储备线） | `0.0` |
| `8` | `round_budget_remaining_norm` | `clamp((policy.MaxSpendPerRound - SpentThisRound) / 60.0, 0, 4)` | `0.0` |
| `9` | `active_tile_mark_groups_norm` | `clamp(ActiveTileMarkGroups.Count / 3.0, 0, 1)` | `0.0` |
| `10` | `active_marked_visible_count_norm` | `clamp(count(Area != NotVisible) / 12.0, 0, 1)` | `0.0` |
| `11` | `markable_hand_count_norm` | `clamp(MarkableHandTileIds.Count / 14.0, 0, 1)` | `0.0` |
| `12` | `char_is_octopus` | 本席权威 `CharacterId == "octopus" && TraitsVersion == 1 ? 1.0 : 0.0` | `0.0` |
| `13..14` | `sleeve_draw_is_normal / rinshan` | `SleeveDrawKind == Normal / Rinshan` | `0.0` |
| `15` | `sleeve_has_third_candidate` | **仅 `stage_sleeve_offer == 1.0 && SleeveThirdTileId.HasValue` 为 `1.0`**（激活前恒 `0.0`） | `0.0` |
| `16..17` | `beam_window_is_wall / dead_wall` | `BeamWindow == Wall / DeadWall` | `0.0` |
| `18` | `beam_marked_slot_ratio` | `stage_beam_offer == 1.0` 时 `markedSlots / max(1, BeamCandidates.Count)`（全暗槽为 `0.0`） | `0.0` |
| `19` | `is_takeover_seat` | 本席处于 `SeatControllerKind.Takeover ? 1.0 : 0.0` | `0.0` |

### 2.6 `cheat_option_features` `[65, 28]`、`cheat_option_mask` `[65]` 与槽位规则

- **65 槽固定布局**：
  - **槽位 `0`（`"none"` / 不使用）**：**仅当 `cheat_window_active == 1.0 && is_offer_choice == 0.0`（可选激活窗）时 `cheat_option_mask[0] = 1.0f`**（特征 `is_skip_none = 1.0`, `is_safe_default = 1.0`, `can_afford_within_budget = 1.0`，其余 `0.0`）。在**已付费 offer 窗**与**纯普通窗**中，`cheat_option_mask[0]` **严格为 `0.0f`** 且整行全 `0.0f`！
  - **槽位 `1..64`（最多 64 个真实候选）**：`slot = optionIndex + 1`，严格保持 `opportunity.Options` 的**权威捕获顺序**。
    - 可选激活窗受政策/能力开关/余额/储备线/本局预算/托管禁花钱门禁过滤：不满足条件者 `cheat_option_mask[slot] = 0.0f` 且该行清零（槽 `0` 保持 `1.0f` 保底）。
    - **已付费 offer 窗完全豁免** `Policy.Enabled`、能力开关、储备线、本局预算与 `TakeoverMaySpend == false` 拦截，所有已知能力候选均设 `cheat_option_mask[slot] = 1.0f`。
  - **Padding 槽位**：全部未使用槽位 `cheat_option_mask = 0.0f` 且 28 维特征严格 `0.0f`。

| 特征索引 | 名称 | 语义与归一化 | 默认/未知值 |
|---:|---|---|---|
| `0..9` | 能力与子阶段 one-hot（10 维） | `0:is_skip_none`, `1:cap_tile_mark`, `2:cap_sleeve_activate`, `3:cap_sleeve_choice_first`, `4:cap_sleeve_choice_second`, `5:cap_sleeve_choice_third`, `6:cap_beam_activate`, `7:cap_beam_keep`, `8:cap_beam_swap_wall`, `9:cap_beam_swap_dead_or_repl` | `0.0` |
| `10..13` | 费用与安全标志（4 维） | `10:clamp(Cost/10,0,4)`, `11:IsSafeDefault`, `12:IsOfferChoice`, `13:can_afford_within_budget` | `0.0` |
| `14..18` | 绑定可见实体特征（5 维） | 单牌选项（袖/梁交换换出牌）：`14:(type+1)/34`, `15:isRed5`, `16:len/4`, `17:clamp(TileValue/40,-1,2)`, `18:clamp(doraHits/4,0,1)`；四牌落汗组取均值/赤五比/总宝牌比；无绑定牌（skip/beam-activate/beam-keep）全 `0.0` | `0.0` |
| `19..24` | 偷梁换柱目标槽与暗槽未知表示（6 维） | `19:target_has_slot`, `20:clamp(SlotIndex/122,0,1)`, `21:target_is_marked`, **`22:target_is_unknown_dark_slot`**（有槽且 `!TargetMarked` 时为 `1.0`）, **`23:target_tile_type_norm`**（仅 `TargetMarked && TargetTileId!=null` 时 `(type+1)/34`，暗槽**严格 `0.0`**）, **`24:target_tile_is_red_five`**（暗槽**严格 `0.0`**） | `0.0` |
| `25` | `visible_shanten_delta_norm` | 仅结果牌可见且获授权时（袖 offer 2/3 项、已标偷梁槽）：`clamp((shBefore - shAfter)/4, -1, 1)`；**未知结果（激活前/暗槽/keep/skip）严格 `0.0`** | `0.0` |
| `26` | `visible_value_delta_norm` | 基于本席可见手牌 `AiCheatHeuristics.TileValue` 的可见价值变化 `/ 40.0`（暗槽仅依赖本席换出牌 `-TileValue(give)/40`，绝不读取暗槽） | `0.0` |
| `27` | `explicit_risk_penalty` | 对齐 [ScoredCheatBasicAiStrategy.cs](../dotnet/src/Mahjong.Ai/ScoredCheatBasicAiStrategy.cs) `AiRisk.Penalty` 的确定性可见风险（`skip/first/keep=0.0`, `tile_mark=min(1,0.09+0.045*groups)`, `sleeve_act=0.21/0.25`, `sleeve_2=0.225`, `sleeve_3=0.30`, `beam_act=0.325`, `beam_swap=0.275/0.325`） | `0.0` |

### 2.7 版本兼容与分阶段故障回退矩阵

| 异常 / 不兼容情形 | 普通动作窗回退 | 千术可选激活窗回退（`!IsOfferChoice`） | 千术已付费 Offer 窗回退（`IsOfferChoice`） |
|---|---|---|---|
| `schema_version` / `layout_version` / `feature_version` 不匹配 | 整窗回退启发式（`BasicAiStrategy` / `FallbackProfileId`） | 槽 `0` 跳过（`null`，0 费用） | **权威 `IsSafeDefault`**（`sleeve-first` / `beam-keep`，严禁跳过） |
| 未知能力 ID（不在 `none / tile_mark / sleeve_bloom / beam_swap`） | 不适用 | 槽 `0` 跳过（`null`，0 费用） | **权威 `IsSafeDefault`**（按 `IsSafeDefault == true` 原候选提交） |
| 容量溢出（普通 `> 48` / 千术真实候选 `> 64`） | **整窗回退启发式（绝不截断）** | 槽 `0` 跳过（`null`，0 费用） | **权威 `IsSafeDefault`**（全量列表查找，绝不截断丢失安全默认） |
| 模型输出含 `NaN`/`±Inf` 或选中被屏蔽槽位 / 超界索引 | 整窗回退启发式 / `TimeoutPolicy.Choose` | 槽 `0` 跳过（`null`） | **权威 `IsSafeDefault`** |
| 软超时（窗口尚未到权威 deadline） | 停止等待并走启发式兜底，原缓冲区待后端真实退出后归还 | 槽 `0` 跳过，进入普通动作 | **权威 `IsSafeDefault`**（若仍未到期） |
| 权威 deadline 已到（`now >= deadline`） | 放弃提交，交 `TableActor.TickAsync` 权威超时流程 | 放弃提交，交权威超时流程 | 放弃提交，交权威超时（`ExecuteDueTimeoutAsync` 强制 `First`/`KeepOriginal`） |

---

## 3. 捕获来源、分阶段千术授权、宿主绑定与零分配/缓冲生命周期合同（验收 2）

### 3.1 单次权威捕获、原索引还原与禁止按牌种重建

1. **同次捕获一致性**：单次模型前向所需全部张量字段**必须来自同一次 `TableActor` 串口原子捕获**（同 `RoundId`、`StateVersion`、`ControlEpoch`、`RecoveryGeneration`），禁止跨两次异步查询拼接手牌、牌河与候选列表。
2. **捕获序与原索引回查**：
   - 普通动作：模型在 `legal_action_mask == 1.0f` 集合内输出索引 `idx ∈ [0, N-1]`，解码器严格回查 **`LegalActionOption chosen = observation.LegalActions[idx]`**，原样消费 `chosen.OptionId`、`chosen.Tile`、`chosen.Tiles` 提交；**禁止根据 `TypeIndex` 或动作名反查/重拼 `RoundCommand`**（否则会破坏赤五/普五区分、多吃/多碰组合与摸切/手切身份）。
   - 千术动作：模型在 `cheat_option_mask == 1.0f` 集合内输出槽位 `slot ∈ [0, 64]`：`slot == 0` 仅允许在 `!IsOfferChoice` 时返回 `null`（跳过）；`slot >= 1` 严格回查 **`AiCheatOption chosen = opportunity.Options[slot - 1]`**，再由宿主按 `captured.PlanFor(chosen.OptionId)` 取得同次捕获冻结的 `TableAiCheatPlan` 提交；**禁止策略从牌种或槽号重建千术命令**。

### 3.2 三绝技分阶段授权、未知表示与已付费/未付费回退

| 能力 | 阶段 | 本席授权可见事实 | 严格未知 / 禁止泄露项 | 付费状态与默认回退 |
|---|---|---|---|---|
| **落汗 (`tile_mark`)** | 可选激活（单步，无二次 offer） | 余额、`SpentThisRound`、`Cost`、有效 `ActiveTileMarkGroups`（每组 4 牌及 `Area`）、`MarkableHandTileIds`、冻结 `<= 64` 组 4 牌方案 `TileIds` | 他席未标记暗手、活墙/王牌暗牌（`NotVisible` 仅知未出现在公开区，不知墙位） | **未付费**：槽 `0` 跳过（0 费用） |
| **本回合袖里藏花 (`sleeve_bloom`)** | 阶段 A：可选激活 | 余额、`Cost = 10`、`SleeveDrawKind (Normal/Rinshan)`、第 1 候选原摸牌 `DrawnTileId`、本席 `CharacterId` / `TraitsVersion` | **激活前第 2 / 第 3 候选牌面严格未知**（`sleeve_has_third_candidate = 0.0`） | **未付费**：槽 `0` 跳过（0 费用） |
| | 阶段 B：已付费 Offer 选择 | `OfferId`、`DrawKind`、`Cost = 0`、`FirstTileId`、`SecondTileId`；仅当规则授权且命中时出现 `ThirdTileId`（如 `octopus` v1 普通摸牌 10% 且 `available.Count >= 2`） | 其余暗墙/王牌未知；2 选 offer 时 `ThirdTileId == null` 且槽 `3` 严格 mask `0.0` | **已付费**：槽 `0` 严格 mask `0.0`；回退必选 **`sleeve-first`（`IsSafeDefault = true`）**，不退款 |
| **偷梁换柱 (`beam_swap`)** | 阶段 A：可选激活 | 余额、`Cost = 10`、`BeamWindow (Wall/DeadWall)`、本席可换闭手牌、已有 `TileMarkGroups` | **激活前目标墙/王牌槽位集合与槽内牌面均未知** | **未付费**：槽 `0` 跳过（0 费用） |
| | 阶段 B：已付费 Offer 选择 | `OfferId`、`BeamWindow`、`Cost = 0`、本席可换闭手牌、冻结目标槽 `Candidates`（`SlotKind` + `SlotIndex`）；**遵守 M1-06 按席 `TileMark` 授权**：仅本席有效 `TileMark` 命中时 `Marked = true, TileId = 物理实体` | **未命中 `TileMark` 的暗槽**：`Marked = false, TileId = null`，编码固定 `target_is_unknown_dark_slot = 1.0`, `target_tile_type_norm = 0.0`, `target_tile_is_red_five = 0.0`, `visible_shanten_delta_norm = 0.0`；改变暗槽隐藏牌必须产生位级一致张量 | **已付费**：槽 `0` 严格 mask `0.0`；总候选 `<= 64` 且永久保留槽 `1 = beam-keep`（`IsSafeDefault = true`）；回退必选 **`beam-keep`**，不退款 |

*(开局码牌 `Stacking` 与他家回合 `OffTurn` 袖里藏花的 AI 主动激活在 v1 继续延期；若恢复/托管遇到遗留已付费 `OffTurnOffer`，按 `IsOfferChoice = true` 走安全默认 `sleeve-first` 或由权威 `SweepExpiredCheatOffersAsync` 锁定 `First`。)*

### 3.3 张量字段 vs 宿主窗口绑定 / 对账身份严格隔离

下列字段**严禁进入任何神经网络输入张量**，由宿主在 `AiWindowBinding` / `TableAiCheatOpportunity` / 离线样本元数据中单独持有，用于异步调度、串口重验、回执对账与离线数据集分组：

| 类别 | 宿主专属身份字段（禁止入张量） | 用途 |
|---|---|---|
| **窗口与会话身份** | `sessionId`, `roundId`, `seat`（绝对席位）, `decisionId`, `offerId`, `windowId` | 回到 `TableActor` 串口重验是否仍为同一冻结窗口；防止跨局/错窗提交 |
| **状态与控制代次** | `stateVersion`, `controlEpoch`, `ownerEpoch`, `recoveryGeneration` | 防旧状态、收回控制权（`StaleControlEpoch`）、冷恢复代次失效（`StaleRecoveryGeneration`） |
| **时序与幂等对账** | `decisionDeadlineMillis`, `offerDeadlineMillis`, `requestId`, `payloadSha256` | 单调时钟计算剩余时间与软预算；未决请求按原 `(ScopeId, RequestId, Api, PayloadSha256)` 对账，防重复扣费 |
| **离线切分与可复现** | `episodeId`, `baseSeed`, `seatSeed`, `profileId`, `strategyId`, `modelVersion`, `receiptStatus` | M2-04 离线训练/验证/测试同组切分（按 episode + baseSeed），与回执/回退截断标记 |

### 3.4 稳态零托管分配编码与在途缓冲所有权合同

1. **纯托管 `Span<float>` 编码目标（M2-02 in `Mahjong.Ai`，`netstandard2.1` / C# 9）**：
   - `AiFeatureEncoder` 不创建 `float[]`、不创建 `List<T>` / `HashSet<T>` / LINQ 迭代器、不装箱、不分配临时字符串。
   - 签名直接写入调用方提供的 `Span<float>`（或由 `AiEncodedBuffers` 封装的预分配固定数组：单槽输入 `5,694` floats = `22,776` bytes，输出 `114` floats = `456` bytes）：
     ```csharp
     public readonly ref struct AiEncodedInputSpans
     {
         public Span<float> BoardFeatures { get; }       // length 2584 ([76, 34])
         public Span<float> LegalActionFeatures { get; } // length 1152 ([48, 24])
         public Span<float> LegalActionMask { get; }     // length 48
         public Span<float> CheatContext { get; }        // length 20
         public Span<float> CharacterStyle { get; }      // length 5
         public Span<float> CheatOptionFeatures { get; } // length 1820 ([65, 28])
         public Span<float> CheatOptionMask { get; }     // length 65
     }
     ```
   - 物理牌 136 实体去重、34 维计数、临时手牌替换全部使用栈上 `stackalloc byte[136]` / `stackalloc int[34]`。
2. **稳态零托管分配的验收测量边界**：
   - **测量区间**：对已捕获并驻留内存的 `AiObservation` / `AiCheatOpportunity` 与预分配 `AiEncodedBuffers`，先执行 1 次预热调用，再在单线程下连续执行 $N \ge 1,000$ 次 `AiFeatureEncoder.Encode(...)`，以 `GC.GetAllocatedBytesForCurrentThread()` 测量区间增量，**验收标准为严格 `0` 字节**。
   - **明确排除项（必须单独计量，不混入编码器零分配口径）**：`TableActor` 串口捕获与快照构造分配、ONNX Runtime / Sentis 后端张量包装与原生互操作、异步调度器 `Task`/状态机排队开销、以及冷启动模型加载与首帧预热。
3. **在途缓冲区持有直到真实推理退出合同（M2-03）**：
   - 宿主维护有界池（槽数 `<= MaxConcurrentWorkers`），每次在途推理独占租借 1 个 `InferenceBufferSlot`（输入缓冲 + 输出缓冲 + 本次调用专属取消句柄如 ONNX `RunOptions`）。
   - **软超时安全边界**：触发软超时后，调度器标记该任务 `CancelledPendingExit`、向后端发取消信号（如设置 `RunOptions.Terminate = true`），并立即在原窗口仍有效时用兜底结果提交；**严禁在后端调用真正返回前回收、清零或复用该 `InferenceBufferSlot`**。
   - 仅当底层后端调用实际退出（无论正常返回、抛取消异常或忽略取消迟到返回）后，才释放/归还槽位；迟到输出一律丢弃并计入 `LateResultDiscardedCount`，严禁触碰牌局状态。

---

## 4. 固定样本集与短校验结果（验收 3）

固定样本存于 [samples.v1.json](../tests/ai-tensor-contract-v1/samples.v1.json)，共 **14 条**可机读、可读且位级可复现样本（紧凑 1D 张量采用完整 `values` 数组，2D 张量采用无损全量 `non_zero_entries` + IEEE-754 小端 `float32` 全稠密 `dense_float32_le_sha256`，供后续 C# 编码器、Python 训练读入与推理解码共用同一份原件）。

| 样本 ID | 来源标注 | 覆盖场景与核心断言 |
|---|---|---|
| `S01_ordinary_discard_red5_tsumogiri` | `real-capture-verified` | 普通摸打区分闭手普 `5m(16)`、闭手赤 `5m(19)`、摸切普 `5m(17)`；被鸣 `1s(36)` 同时出现在河与副露时精确去重（`unseen[9] = 0.25`）；`4m` 指示牌推 `5m` 宝牌 |
| `S02_ordinary_response_multi_chi_pon_kan` | `real-capture-verified` | 响应上家 `5m(18)`：区分普五碰 `pon-16-17` vs 赤五碰 `pon-16-19`、`open-kan-4`、高/中/低 3 种吃型（`chi-8-12`/`12-20`/`20-24`）与 `Pass`；原索引回查 `pon-16-19` |
| `S03_ordinary_turn_riichi_red5_and_closed_kan` | `real-capture-verified` | 门清回合（`1111m23m5m5m_red6m123s11p`）区分普五立直 `riichi-16` vs 赤五立直 `riichi-19` 与消耗摸牌 `3` 的暗杠 `closed-kan-0` |
| `S04_ordinary_turn_added_kan` | `real-capture-verified` | 副露回合区分加杠 `added-kan-31`（`consumed=0.25`, `uses_drawn=1.0`）与打牌；验证 `5p(88)` 指示牌正确指向 `6p(23)` 而非 `6s(14)` |
| `S05_cheat_optional_activation_slot0_skip` | `real-capture-verified` | 可选激活窗：槽 `0` 跳过为 `1.0`；储备线余量 `25-20=5` 屏蔽费用 10 的袖/梁（槽 `1,2 = 0.0`），放行费用 1 的落汗（槽 `3 = 1.0`） |
| `S06_cheat_sleeve_offer_octopus_third_present` | `real-capture-verified` | 非 0 席 `octopus` 已付费袖里藏花 3 选 offer（含赤五筒 `91`）：槽 `0` 必为 `0.0`，槽 `1..3 = 1.0`，padding `4..64 = 0.0`，回查 `sleeve-third`，故障兜底 `sleeve-first` |
| `S07_cheat_sleeve_offer_third_absent_paid_safe_default` | `real-capture-verified` | `Takeover` 且 `PolicyEnabled=false`、余额 0、缺失第三候选（2 选 offer）：已付费豁免政策拦截（槽 `1..2 = 1.0`），槽 `0` 与槽 `3` 均 `0.0`，兜底 `sleeve-first` |
| `S08_cheat_beam_offer_dark_slot_and_marked_preview` | `real-capture-verified` | 已付费偷梁换柱：对比授权标记预览槽 `WallSlot(54)->赤5s(55)` 与未授权暗槽 `WallSlot(55)->unknown=1, tile=0` 及安全默认 `beam-keep` |
| `S09A` & `S09B_hidden_state_invariance_world_a/b` | `real-capture-verified` | **隐藏态不变性配对样本（`PAIR-01-HIDDEN-STATE`）**：改写他席闭手、他席暗杠 4 牌实体、暗槽 `55/56` 隐藏牌、里宝与种子，7 个输入张量 SHA-256 **100% 位级一致** |
| `S10A_ordinary_capacity_real_max_38` | `real-capture-verified` | 真实 `LocalCandidateProvider.DeriveResponseCandidates` 极值见证（`333m4444m6666m77m` 响应 `5m` = **38** 候选），合法落入 `K_ord = 48`（10 槽零填充） |
| `S10B_ordinary_capacity_overflow_49` | `synthetic-fixture` | 人工构造 49 候选溢出（`> 48`）：禁止截断，触发 `ORDINARY_CAPACITY_OVERFLOW` 整窗启发式回退 |
| `S10C_cheat_capacity_64_boundary` | `synthetic-fixture` | 65 槽千术边界：`beam-keep`（槽 1）+ 63 交换（槽 2..64），槽 0 必为 `0.0`；并冻结 `> 64` 溢出的分阶段回退规则 |
| `S11_version_and_capability_incompatibility` | `synthetic-fixture` | `layout_version = 2 != 1` 不兼容拒绝与未知能力 `"shadow_peek"` 在可选激活（槽 0 跳过）与已付费 offer（`IsSafeDefault = "shadow-keep"`）下的分阶段回退 |

*(本阶段短校验运行命令、原始退出码、计数、文件 SHA-256 及可执行拒绝负例结果见 §8 实测证据记录；**本阶段未运行未来生产 `AiFeatureEncoder`、Python 读取器或 ONNX/Sentis 推理图，不将其算作已通过**。)*

---

## 5. 后续任务（M2-02 .. M2-05）字段采用与场景验收映射（验收 4）

| 下游任务 | 直接采用的本合同资产 | 必须通过的本合同验收映射 | 尚需在实现阶段验证的事项及影响 |
|---|---|---|---|
| **M2-02 · 特征编码器 (`AiFeatureEncoder`)** | `manifest.v1.json` 全部通道/特征公式、`samples.v1.json` 14 条样本、§3.4 `Span<float>` 签名与 0 字节分配边界、§6 缺口最小接线 | (1) 14 条固定样本逐张量 `dense_float32_le_sha256` 位级一致；(2) `PAIR-01` 真 `TableActor` 捕获配对位级一致；(3) `GC.GetAllocatedBytesForCurrentThread() == 0`（预热后 $\ge 1000$ 次）；(4) 溢出/未知能力/缺失 `BasicContext` 正确回退 | 需实测纯托管 C# 9 `AiFeatureEncoder` 编码耗时与 0 字节分配；若未补齐 §6 缺口 G-01..G-05，会直接导致暗杠隐私泄露（G-01 阻断级）或牌河/立直特征失真（G-02..G-05） |
| **M2-03 · 宿主推理调度与故障桩** | `AiWindowBinding` 宿主身份分离（§3.3）、分阶段回退矩阵（§2.7）、在途缓冲池所有权合同（§3.4） | (1) `S05/S06/S07/S10B/S11` 对应软超时、不响应取消、迟到结果、队列拥塞、换局、收回控制权与到期故障桩；(2) 验证迟到结果零牌局/账本副作用；(3) 验证软超时后缓冲槽直至真实退出才归还 | 需实测 `submitReserveMs` 校准值、并发上限、熔断（连续 3 次软超时切启发式，新局复位）及 ONNX `RunOptions.Terminate` 取消语义 |
| **M2-04 · 数据导出 (`CheatAiBatchRunner --export-dataset`)** | `manifest.v1.json` 版本头、C-contiguous LE `float32` 序列化、原索引标签、宿主元数据隔离表（§3.3） | (1) C# 导出与 Python 读入同一 `samples.v1.json` 校验张量哈希 100% 一致；(2) 离线分片带齐 `schema_version/layout_version/feature_version/ruleset_version` 与分片 SHA-256；(3) 回退/拒绝/超时步标记并截断 PPO 轨迹 | 本机无 Python 训练环境；Python 端 `numpy/PyTorch` 读取与 PPO 轨迹截断待 M2-04/Colab 阶段实测 |
| **M2-05 · 代表性小图与端侧预检（ONNX / Sentis）** | 张量名、形状、dtype（含 `float32` 二值 mask）、`TypeIndex` 34 维 Suit-Isolated 分块（万/索/筒/字） | (1) `.NET` ONNX Runtime CPU、Windows Player Sentis CPU、目标 Android IL2CPP 消费同一 `samples.v1.json` 固定输入，核对固定输出误差与耗时；(2) 核对 Sentis 2.4.1 无不支持算子 | 端侧 P99 延迟、包体增量、冷启动耗时与 Android ABI 仅能在 M2-05 实测，本合同不作通过宣称 |

---

## 6. 现行权威投影缺失字段差距、复现与最小接线位置（验收 4）

> [!CAUTION]
> **严禁为补字段扩大可见范围！** 以下全部缺口均只涉及**公开桌面事实**或**本席已授权私有事实**，严禁触碰他席未标暗牌、牌山顺序、里宝或他席暗杠实体。

| 缺口 ID | 影响通道 | 现行代码差距与复现方式 | 建议的最小接线位置（M2-02 落地，不扩大可见范围） | 严重级 |
|---|---|---|---|---|
| **G-01** | `board[9..11, 13..15, 42, 68..71]` | [TableActor.cs#L6852](../dotnet/src/Mahjong.TableRuntime/TableActor.cs#L6852) 调用 `BuildVisibleMelds(null)`（L7967–8002）扫描 `TileZone.Meld` 时**未排除他席 `RoundMeldKind.ClosedKan`**，且 `AiVisibleMeld` 不含暗杠标志。复现：任一他席声明暗杠后调用 `CaptureAiObservationAsync(viewerSeat)`，观测到 `VisibleMelds` 含他席 4 张暗杠实体。 | (1) 参照 [TableActor.cs#L7404-L7417](../dotnet/src/Mahjong.TableRuntime/TableActor.cs#L7404-L7417) 改写 `BuildVisibleMelds(viewerSeat)`：按 `_round.Melds` 构建，仅包含 `meld.Seat == viewerSeat || meld.Kind != RoundMeldKind.ClosedKan`；(2) 在普通观测扩展上下文中仅传公开的 `int[4] ConcealedKanCounts`（仅计数，无牌 ID）。 | **BLOCKER（隐私红线）** |
| **G-02** | `board[16..39]`（`count / recency / claimed / riichi_discard`） | [TableActor.BuildVisibleDiscards](../dotnet/src/Mahjong.TableRuntime/TableActor.cs#L8004-L8017) 只读 `TilesInZone(TileZone.Discard, seat)` 且用默认构造 `new AiVisibleDiscard(seat, tile)`（`IsRiichi=false, IsClaimed=false`），丢失立直宣言牌、被鸣弃牌及原牌河位置。复现：立直后或被鸣牌后调用 `CaptureAiObservationAsync`，`VisibleDiscards` 中所有条目的 `IsRiichi` 和 `IsClaimed` 恒为 `false`，被鸣牌完全消失。 | 复用 [LocalSnapshotFacts.cs#L266-L311](../dotnet/src/Mahjong.LocalHost/LocalSnapshotFacts.cs#L266-L311) 的事件回扫逻辑于 `TableActor.BuildVisibleDiscards()`：按 `_round.Events`（纯公开事件流）标记 `IsRiichi`（跟随 `RiichiDeclared`）与 `IsClaimed`（当物理牌现位于 `TileZone.Meld` 时置 `true` 且保留原牌河顺序，供编码器按物理 ID 去重）。 | **MAJOR** |
| **G-03** | `board[20, 26, 32, 38]`（`river_tsumogiri_latest_rel0..3`） | [AiVisibleDiscard](../dotnet/src/Mahjong.Ai/AiObservation.cs#L52-L70) 当前仅有 4 个属性（`Seat, Tile, IsRiichi, IsClaimed`），不含 `IsTsumogiri`（[AiDiscardFlagsGoldenTests.cs#L352-L354](../dotnet/tests/Mahjong.Ai.Tests/AiDiscardFlagsGoldenTests.cs#L352-L354) 反射断言冻结了 `AiVisibleDiscard` 的 4 个属性名！）。 | **不得修改 `AiVisibleDiscard` 既有公共属性（避免破坏 `AiDiscardFlagsGoldenTests` 黄金反射测试！）**；改为在 M2-02 新增独立只读结构（如 `AiEncodingBoardContext`）携带公开的 `IReadOnlyList<bool> DiscardTsumogiriFlags`（由 `TableActor` 参照 `LocalSnapshotFacts.cs:303` 从公开摸打事件推导）；未提供时默认 `0.0`。 | **MAJOR（兼容性约束）** |
| **G-04** | `board[65..67, 68..71, 75]` | `AiObservation` / `BasicAiContext` 当前仅带本席 `IsRiichi`，未带他席公开 `SeatRiichi[4]`、`ConcealedKanCounts[4]` 及本席私有 `SelfFuriten`。 | 在 M2-02 于 `TableActor.ProcessAiObservation` 与 `BuildScoredVisibleContextForSeat` 同次串口捕获时附加只读 `AiEncodingTableContext`（仅公开的 `SeatRiichi[4]`、`ConcealedKanCounts[4]` 与本席 `IsFuriten`），不改变 `AiObservation` 旧构造签名与 `CommandIntent.AuthorityHash`。 | **MAJOR** |
| **G-05** | 千术窗 `board[43, 44, 56..58, 72..74]` | [ScoredCheatVisibleContext](../dotnet/src/Mahjong.Ai/ScoredCheatBasicAiStrategy.cs#L17-L76)（由 `TableActor.BuildScoredVisibleContextForSeat` 生成）缺少 `RoundNumber`、`HonbaSticks`、`RiichiSticks`、`Phase` 与 `LastDiscard`（虽均为公开场况）。 | 在 `TableActor.BuildScoredVisibleContextForSeat` 同次捕获补充上述公开标量（通过可选默认参数或统一 `AiEncodingTableContext`），保持既有调用向后兼容。 | **MINOR** |
| **G-06** | 普通窗 `board[7, 45..47]` | `TableActor.ProcessAiObservation` 当前不携带本席有效 `ActiveTileMarkGroups`（仅 `ProcessAiCheatCapture` 携带）。 | 在 M2-02 允许 `ProcessAiObservation` 仅当 `_cheat != null` 时附带本席 `BuildAiMarkGroups(seat, _cheat.TileMarks)`（严格按 `seat` 过滤，不含他席标牌）；无千术或未接线时默认 `0.0`。 | **MINOR** |

---

## 7. 全部已知缺陷、兼容性风险与验证边界（验收 4）

### 7.1 已知缺陷清单（现行基线 `5088ddc0` 实测发现，本任务按范围不修改生产源码）

| 缺陷 ID | 位置 | 问题描述与影响 | 建议修复任务 |
|---|---|---|---|
| **D-01** | [ScoredCheatBasicAiStrategy.cs#L1101-L1116](../dotnet/src/Mahjong.Ai/ScoredCheatBasicAiStrategy.cs#L1101-L1116) | `DoraTypeFromIndicator` 使用 `int suitBase = (int)indicator.Suit * 9`，但 `TileSuit.Pin = 1`、`TileSuit.Sou = 2` 而 `TileId.TypeIndex` 为索 `9..17`、筒 `18..26`，导致筒子与索子宝牌指示牌在启发式加分中互换（如 `5p` 指示牌误把 `6s` 算成宝牌）。本张量合同严格使用 `TileFacts.DoraIndicatorTarget(typeIndex)`（见样本 `S04`），绝不沿用该错误公式。 | 后续 M2-02 或独立缺陷修复单 |
| **D-02** | [TableActor.cs#L6852, L7967-L8002](../dotnet/src/Mahjong.TableRuntime/TableActor.cs#L7967-L8002) | 同 **G-01**：`ProcessAiObservation` 调用 `BuildVisibleMelds(null)` 未排除他席 `ClosedKan` 物理牌实体。 | M2-02 前置必修 |
| **D-03** | [TableActor.cs#L8004-L8017](../dotnet/src/Mahjong.TableRuntime/TableActor.cs#L8004-L8017) | 同 **G-02**：`BuildVisibleDiscards()` 硬编码 `IsRiichi = false`、`IsClaimed = false` 且丢弃被鸣弃牌。 | M2-02 接线修复 |
| **D-04** | [TableActor.cs#L7776-L7779](../dotnet/src/Mahjong.TableRuntime/TableActor.cs#L7776-L7779) | `BuildAiMarkGroups` 将 `TileZone.Meld` 统一标为 `AiTileMarkArea.ExposedMeld`，未区分标记牌是否处于他席暗杠中（虽本席对已标牌有追踪权限，但区分为 `ExposedMeld` 与暗杠语义略有偏差；本合同不影响隐私边界）。 | 后续复核记录 |

### 7.2 兼容性与演进风险

1. **`AiDiscardFlagsGoldenTests` 反射冻结风险**：[AiDiscardFlagsGoldenTests.cs#L352-L354](../dotnet/tests/Mahjong.Ai.Tests/AiDiscardFlagsGoldenTests.cs#L352-L354) 严格断言 `typeof(AiVisibleDiscard).GetProperties()` 必须恰好为 `["IsClaimed", "IsRiichi", "Seat", "Tile"]`，且 `AiObservation` 属性名不得包含 `Sleeve/Seed/Ura/DeadWall/ClosedTiles`。M2-02 扩展观测上下文时必须通过独立附加类型（如 `TableAiObservationResult` 伴随字段或独立编码上下文 DTO），严禁破坏黄金反射断言。
2. **`DependencyDirectionTests` 依赖边界风险**：`Mahjong.Ai` 严禁增加除 `Mahjong.Domain` 外的任何项目引用或第三方包（ONNX Runtime / Sentis 后端实现必须在宿主/组合根层通过 `IModelInferenceSession` 注入）。
3. **Sentis 2.4.1 算子与类型风险**：冻结 `float32` 输入输出（含 `{0.0f, 1.0f}` 二值 mask）已规避 Sentis 对 `bool`/`uint8` 输入与 `QuantizeLinear` 算子的限制，但具体 1D-Conv + Self-Attention + Pointer Cross-Attention 图算子集合仍须在 M2-05 经真实 Sentis CPU / ONNX Runtime CPU 导出与数值比对验证。
4. **普通动作容量扩展风险**：`K_ord = 48` 已验证覆盖 `LocalCandidateProvider` 的精确极值 `38`；若未来引入新的响应或自定义规则导致候选数超 `48`，必须依靠已冻结的整窗回退保护，不得静默截断。

### 7.3 验证边界声明

- **M2-01 本次已验证**：合同 schema/manifest 完整性、14 条固定样本的形状/类型/有限值/二值 mask/槽 0 规则/padding 归零/原候选回查/隐藏态配对位级一致/容量极值与溢出/版本与能力不兼容回退、真实 `LocalCandidateProvider` 38 候选极值与多组合枚举验证、以及可执行篡改拒绝负例。
- **M2-01 尚未验证（属后续任务范围，绝不计为通过）**：生产 `AiFeatureEncoder` 零分配实测（M2-02）、宿主异步调度与故障桩（M2-03）、Python 数据集读取与 PPO 轨迹导出（M2-04）、ONNX Runtime / Unity Sentis 模型图推理与 Windows/Android 延迟包体预检（M2-05）、以及 V5 G2 平台验收。

---

## 8. 实测验证证据记录（短校验与负例）

### 8.1 冻结原件 SHA-256

| 原件路径 | SHA-256 |
|---|---|
| [tests/ai-tensor-contract-v1/manifest.v1.json](../tests/ai-tensor-contract-v1/manifest.v1.json) | `3b36bb2a5e12beb61893dab118855f0e7315f1d186739ef486516f4a7fdce0a1` |
| [tests/ai-tensor-contract-v1/samples.v1.json](../tests/ai-tensor-contract-v1/samples.v1.json) | `dbbc53e78cadacf97f232b2fb69eb5bc390ac3a3f250de9fff4a72a43d4f4133` |

### 8.2 短校验与可执行拒绝负例实测表

| 校验项 | 执行命令 | 原始退出码 | 实际计数 / 核心输出 |
|---|---|---:|---|
| **独立 PowerShell Schema / 形状 / Mask / 哈希短校验 + 负例探针** | `powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools/verify-m201-tensor-contract.ps1 -RunNegativeProbe` | **`0`** | `STATUS=PASS checks=270 samples=14`；内置负例探针将 `S06` 已付费 offer 槽 `0` 篡改为 `1.0` 并重算摘要，成功拦截：`NEGATIVE_PROBE=PASS rejected_errors=1 first_error=SLOT0_MUST_BE_MASKED: S06_cheat_sleeve_offer_octopus_third_present cheatActive=True isOffer=True skipInf=False mask0=1` |
| **独立 CLI 可执行拒绝负例（篡改版本号 `v99`）** | 对临时副本将 `samples.v1.json` 的 `schema_version` 改为 `ai-tensor-contract-v99` 后执行 `powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools/verify-m201-tensor-contract.ps1 -SamplesPath <tmp>` | **`1`**（预期非零拒绝） | `STATUS=FAIL checks=270 samples=14 errors=2`（`ERROR: SAMPLES_SHA256_MISMATCH` + `ERROR: SAMPLES_HEADER_VERSION_MISMATCH`） |
| **`.NET` 方案构建（Release）** | `& 'D:/game_dev_tools/dotnet/dotnet.exe' build dotnet/Mahjong.sln -c Release --nologo -v q` | **`0`** | `0 个警告，0 个错误` |
| **`Mahjong.Ai.Tests`（含 `M201TensorContractFixtureTests` 独立重编码 + 2 条负例）** | `& 'D:/game_dev_tools/dotnet/dotnet.exe' test dotnet/tests/Mahjong.Ai.Tests/Mahjong.Ai.Tests.csproj -c Release --nologo` | **`0`** | `总计: 470，通过: 470，失败: 0，已跳过: 0`（含 14 条样本位级重编码 SHA-256 核对、隐藏态配对一致核对、及已付费槽 0/非二值 mask 负例拒绝） |
| **`Mahjong.LocalHost.Tests`（`M201RealCandidateBoundaryTests` 真实枚举器极值核对）** | `& 'D:/game_dev_tools/dotnet/dotnet.exe' dotnet/tests/Mahjong.LocalHost.Tests/bin/Release/net8.0/Mahjong.LocalHost.Tests.dll -class Mahjong.LocalHost.Tests.M201RealCandidateBoundaryTests` | **`0`** | `Total: 3, Errors: 0, Failed: 0, Skipped: 0, Not Run: 0`（实证 `LocalCandidateProvider.DeriveResponseCandidates` 穷举极值 = `38` 且 `333m4444m6666m77m + 5m` 真实产出 `38` 候选，并核对 `S02`/`S03` 真实候选列表） |
| **`Mahjong.Architecture.Tests`（模块依赖与 `netstandard2.1` 边界守卫）** | `& 'D:/game_dev_tools/dotnet/dotnet.exe' test dotnet/tests/Mahjong.Architecture.Tests/Mahjong.Architecture.Tests.csproj -c Release --no-build --nologo` | **`0`** | `总计: 132，通过: 132，失败: 0，已跳过: 0` |
