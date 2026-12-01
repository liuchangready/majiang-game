# 特色角色 AI：版本化离线数据集分片格式说明（M2-04 / v1）

状态：**M2-04 冻结规范（`mahjong-ai-npz-shard-v1` / `mahjong-ai-dataset-manifest-v1`）**  
合同依赖：[M2-01 张量编码与候选合同](./CHARACTER_AI_TENSOR_AND_CANDIDATE_CONTRACT.md)（`ai-tensor-contract-v1`, `layout_version = 1`, `feature_version = 1`, `capability_contract_version = 1`）

---

## 1. 目录结构与可识别写入边界

每次由 `CheatAiBatchRunner --export-dataset --output <DIR>` 导出的目录结构如下：

```text
<DIR>/
├── dataset_manifest.json            # 仅在全部分片刷盘并核对完成后最后原子写入（write_boundary = "committed"）
├── sha256.txt                       # 全目录文件 SHA-256 清单
└── shards/
    ├── train-00000.npz              # 标准 NumPy ZIP 分片（DEFLATE 压缩，内部末尾含 _shard_commit.json）
    ├── train-00000.records.jsonl    # 逐样本离线分组与对账元数据（绝不进入模型张量）
    ├── val-00000.npz
    ├── val-00000.records.jsonl
    ├── test-00000.npz
    └── test-00000.records.jsonl
```

### 出错时可识别的写入边界

1. **目录级排他锁与 staging 发布**：导出器先获取兄弟锁文件 `.<leaf>.dataset-export.lock` 并在 `<DIR>.staging-<guid>` 中写入；任何轮次守恒失败、超时或异常都会中止提交，不发布不完整目录。导出器与读取器共享保留命名边界（拒绝 `.staging-*`、`.partial`、`.lock`、`.tmp` 结尾及 `.tmp-<32hex>` / `.tmp-aborted` 命名目标；用户常规命名如 `dataset.tmp-results` 两端均正常通过）。
2. **分片级原子落盘与内部提交尾标**：每个 `.npz` 与 `.records.jsonl` 先写入 `.tmp-<guid>`，调用 `Flush(flushToDisk: true)` 后才原子重命名；`.npz` 内部最后一个 ZIP 条目必须为 `_shard_commit.json`，记录 `write_status = "committed"`、`ruleset_version`、`ruleset_version_number`、样本数及每个 `.npy` 条目未压缩字节流的精确 SHA-256。
3. **清单最后提交**：`dataset_manifest.json`（含 `write_boundary = "committed"`、所有分片 SHA-256 及 `zero_sample_episodes`）在所有分片落盘之后写入。
4. **Python 读取器强制拒绝边界**：若存在残余写边界文件、`dataset_manifest.json` 缺失或 `write_boundary != "committed"`、ZIP 截断/损坏、`_shard_commit.json` 缺失或版本/规则/条目 SHA-256 不符、或清单统计/组/局列表与样本不匹配，读取器立即抛出 `DatasetValidationError` 并拒绝加载。

---

## 2. `.npz` 分片内张量与标注数组清单

所有 7 个输入张量严格采用 **M2-01 同名、同维、行优先 C 连续小端 IEEE-754 `float32`（`<f4`）**，禁止 `NaN` / `±Infinity`，零值规范化为 `+0.0f`：

| 数组名 | 形状 | NumPy Dtype | 语义与验证约束 |
|---|---|---|---|
| `board_features` | `[N, 76, 34]` | `<f4` | 34 维按 `TileId.TypeIndex`（万 `0..8`、索 `9..17`、筒 `18..26`、风 `27..30`、三元 `31..33`） |
| `legal_action_features` | `[N, 48, 24]` | `<f4` | 槽位严格对应 `AiObservation.LegalActions` 权威捕获顺序；`mask == 0` 行全 `0.0f` |
| `legal_action_mask` | `[N, 48]` | `<f4` | 严格 `{0.0f, 1.0f}` |
| `cheat_context` | `[N, 20]` | `<f4` | 普通窗全 `0.0f` |
| `character_style` | `[N, 5]` | `<f4` | `[0.0f, 1.0f]` 五维角色风格 |
| `cheat_option_features` | `[N, 65, 28]` | `<f4` | 槽 `0` 仅可选激活跳过；槽 `1..M` 对应 `AiCheatOpportunity.Options[slot-1]`；`mask == 0` 行全 `0.0f` |
| `cheat_option_mask` | `[N, 65]` | `<f4` | 严格 `{0.0f, 1.0f}`；已付费 offer 与普通窗槽 `0` 必为 `0.0f` |
| `encoded_inputs_valid` | `[N]` | `\|u1` | `1` = 生产编码器成功编码；`0` = 容量溢出/版本不符/权威超时等故障样本（张量全 `0.0f`） |
| `window_kind` | `[N]` | `\|u1` | `0=Ordinary`, `1=CheatOptionalActivation`, `2=CheatPaidOffer` |
| `action_head` | `[N]` | `\|u1` | `0=ordinary`, `1=cheat` |
| `selected_index` | `[N]` | `<i4` | 选中的原候选/槽位索引（普通 `0..47`，千术 `0..64`，无有效选择为 `-1`） |
| `bc_label_index` | `[N]` | `<i4` | 仅当 `bc_eligible == 1` 时等于 `selected_index`，否则严格 `-1` |
| `bc_eligible` | `[N]` | `\|u1` | `1` 仅当：有效编码、非兜底/非拒绝/非超时、`policy_kind == "teacher"`、对应 mask 位为 `1.0f`，且获得真实权威采纳与回执（`authoritative_accepted == 1`）；无提交的 `slot == 0` `optional_skip` 保留为诊断行，`bc_eligible == 0`、`bc_label_index == -1` |
| `authoritative_accepted` | `[N]` | `\|u1` | `1` 仅当权威 `TableActor` 接受本次提交并返回回执（`Accepted` 或重放对账成功 `Replayed`） |
| `is_rejected` | `[N]` | `\|u1` | 权威/预检终局拒绝标注（非终局 `MailboxFull` 等未决态标 `pending`，不标永久拒绝） |
| `is_fallback` | `[N]` | `\|u1` | 任意策略异常兜底、容量溢出、版本不符、安全默认或软预算/调度兜底标注 |
| `is_soft_timeout` | `[N]` | `\|u1` | 宿主软超时标注 |
| `is_authoritative_timeout` | `[N]` | `\|u1` | 权威 deadline 超时（`timeout-default`）标注 |
| `is_replayed` | `[N]` | `\|u1` | 原请求重放/对账（导出器已按 `(roundId, seat, windowKey, requestId)` 去重） |
| `decision_status_code` | `[N]` | `<i4` | `0=accepted, 1=optional_skip, 2=rejected, 3=fallback, 4=soft_timeout, 5=authoritative_timeout, 6=invalidated, 7=capacity_overflow_fallback, 8=pending, 9=reconciled_sourceless` |
| `round_terminal_score` | `[N]` | `<f4` | 局终态本席得分；未正常终局或守恒失败为 `0.0f` 且 `has_terminal_settlement == 0` |
| `round_score_delta_norm` | `[N]` | `<f4` | `clamp((finalScore - 25000) / 50000, -2, 2)` |
| `has_terminal_settlement` | `[N]` | `\|u1` | `1` 仅当 136 张实体与 100,000 点数守恒通过且终局 |
| `cheat_cost` | `[N]` | `<i4` | 本动作消耗千术点数 |
| `ppo_has_behavior_log_prob` | `[N]` | `\|u1` | `1` 仅当真实模型行为策略在同一 mask 下返回有限 `log_prob <= 0.0f` |
| `ppo_behavior_log_prob` | `[N]` | `<f4` | 真实采样旧对数概率（缺少时为 `0.0f` 且 `ppo_has_behavior_log_prob == 0`） |
| `ppo_has_value_estimate` | `[N]` | `\|u1` | `1` 仅当真实模型行为策略返回有限 `value_estimate` |
| `ppo_value_estimate` | `[N]` | `<f4` | 真实价值估计（缺少时为 `0.0f`） |
| `ppo_reward` | `[N]` | `<f4` | 非终局步 `0.0f`，终局净胜步为 `round_score_delta_norm` |
| `ppo_done` | `[N]` | `\|u1` | `1` 仅当该步为清洁终局最后一步 |
| `ppo_truncated` | `[N]` | `\|u1` | `1` 表示自该步或紧随其后发生拒绝/回退/超时/缺证据截断 |
| `ppo_next_obs_index` | `[N]` | `<i4` | 同分片内同 `(episode_id, seat)` 下一本席观测行号（无下一观测/截断/终局为 `-1`） |
| `ppo_bootstrap_value` | `[N]` | `<f4` | `ppo_done == 1` 时为 `0.0f`；连续步为下一本席观测的 `value_estimate` |
| `ppo_has_bootstrap_value` | `[N]` | `\|u1` | `1` 表示终止或有真实下一观测价值作为 bootstrap |
| `ppo_valid_step` | `[N]` | `\|u1` | `1` 仅当全部 PPO 证据完整且未受本席先发或当前故障截断；任何故障步及之后本席所有步均严格 `0` |
| `step_index_in_seat_episode` | `[N]` | `<i4` | 本局本席决策序号 `0, 1, 2, ...` |
| `episode_local_id` | `[N]` | `<i4` | 分片内 episode 局部编号 |
| `seat` | `[N]` | `\|u1` | 本席位号 `0..3` |

---

## 3. 分组切分与隐私红线

1. **确定性同组切分**：配对模式、单轮模式（含 `--paired-rotations`）与短 PPO 夹具统一使用规范基础种子组键 `base-0x{baseSeed:X16}`（`0x` + 16 位大写十六进制 `u64`）作为 `group_id`（同一基础种子的四席轮换与对照双腿同组）。使用 `SHA-256(group_id)` 前 4 字节映射到 `[0, 1)`，严格保证同一 `group_id`、`base_seed_hex`（禁大小写或零填充别名）与同一 `episode_id` 的所有样本只进入 `train` / `val` / `test` 之一，绝对不可交叉。
2. **终局结算与多故障诊断**：终局行在 `.records.jsonl` 中同时记录四席 `final_scores`、`remaining_riichi_sticks` 与 `seat_final_score`/`seat_score_delta_norm`，满足 `sum(final_scores) + remaining_riichi_sticks * 1000 == 100000`。同一行允许多维独立故障标志共存（例如 `is_soft_timeout=1`、`is_fallback=1` 且兜底提交被权威拒绝 `is_rejected=1`），主 `decision_status` 按共享优先级输出且所有故障行 `bc_eligible=0`、`ppo_valid_step=0`。
3. **请求重放去重**：同一 `(roundId, seat, windowKey, requestId)` 在线提交及后续 `ReconcileAiRequestAsync` 回执对账合并为单条记录，保留 `is_replayed` 与 `replay_dedup_count` 对账字段。
4. **隐私隔离**：张量数组、离线元数据与控制台日志均不包含他席未标暗牌、牌山顺序或里宝；`seed`、`session_id`、`request_id`、`decision_id`、`offer_id` 仅写入 `.records.jsonl` 作分组与对账，绝不进入 `.npz` 模型输入张量。
