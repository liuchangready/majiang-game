# M3-09 · M3-07 正式 L1 BC vs Basic 千局决策差异离线诊断报告（R3 返修定稿）

日期：2026-12-07
诊断版本：`m3-09-r3`
对应评估基线：[M3-07_L1_BC_PLAYING_STRENGTH_EVAL.md](M3-07_L1_BC_PLAYING_STRENGTH_EVAL.md)（R3 返修版）
独立复算与诊断脚本：[tools/ai-training/diagnose_bc_paired_eval.py](../tools/ai-training/diagnose_bc_paired_eval.py)
脱敏典型案例集：[M3-09_L1_BC_TYPICAL_CASES.json](M3-09_L1_BC_TYPICAL_CASES.json)

---

## 0. 执行摘要与核心结论

对已验收的 M3-07 正式千局原件（`125` 组 × `8` 局 = `1,000` 局，隔离评估种子）执行只读复算、四维对齐、物理实体守恒逐窗重构与分层诊断（`4,003/4,003` 文件 SHA-256 及既批清单/预登记/勘误身份校验通过、`1,000/1,000` `.save` 存档无损解码、`74,056/74,056` 条 `selected`/`Applied` 回执逐条配对、`0` 缺失、`0` 错误）：

1. **既定统计完全复现（正式统计单元为 `pairId`，`N=125`）**：按组配对净分差为 **`-720.8` 点/组**（总 `-90,100.0` 点），样本标准差 `8,599.83` 点/组，`SE = 769.19`，95% Student-$t$ 置信区间 **`[-2,243.25, +801.65]` 点/组**（`t(124) = -0.9371`，双侧 `p = 0.3505`），`40` 组正 / `44` 组零 / `41` 组负。**正式评估原件、门槛（`>= +1,000` 点/组且 95% CI 下界 `> 0`）与 `FAIL` 结论维持不变。**
2. **已证实的行为差异（仅发生于非立直弃牌与立直宣言牌选择）**：
   - **非弃牌门控无分歧**：在 `500` 个共享洗牌的配对轮换中，`49` 轮（`9.8%`, `contrib=42` 组）与 `Basic` 事件流 100% 一致；**`451/451`（`100%`）首分歧均已显式验证动作前事件前缀与目标手牌完全一致，且 100% 发生在 `targetSeat` 的弃牌选择**（`ordinary_discard__vs__ordinary_discard = 446`，`riichi_discard__vs__riichi_discard = 5`），`0` 次首分歧来自吃、碰、杠、过、立直宣言决策本身或和牌。
   - **约九成首分歧位于 `TileDisposability` 同分平局**：在 `446` 次普通弃牌首分歧（完全相同的反事实局面）中，**`405/446`（`90.8%`）** 在 `BasicAiStrategy.TileDisposability` 上与 `Basic` **得分相同**（另有 `41/446 = 9.2%` 严格更差）。在严格过滤“双方弃牌启发式同分且均为手牌单张（`same_type == 1`）”后，风牌与三元牌同分单张分歧呈现不对称：`Basic` 切役牌风而 `BC` 切三元牌 `57` 次（`contrib=49`, `mean=-96.49`）vs 反向 `7` 次（`contrib=7`, `mean=-1,071.43`）（仅报告两类同分单张的选择差异，**不归因于 `TileId` 排序规则**）。
   - **中后期/听牌与一进听/副露后阶段存在 `2.74%` 严格劣于启发式的弃牌退化**：先以候选全量 `6,606` 次非立直弃牌对比无平局歧义的最大 `TileDisposability` 集合，`BC` 达到启发式最优 **`6,425/6,606`（`97.26%`**, 组聚类 `SE=0.17%`, Bootstrap 95% CI `[96.92%, 97.57%]`），低于对照 `Basic` 的 **`6,554/6,554`（`100.00%`）**；按机械 `min(TileId)` 平局规则对比，候选仅命中 `4,960/6,606`（`75.08%`），对照也仅命中 `5,189/6,554`（`79.17%`），**`75.08%` 不得解释为对 `Basic` 的绝对偏离**。严格劣选共计 **`181/6,606`（`2.74%`**, 组聚类 Bootstrap 95% CI `[2.43%, 3.08%]`, 波及 `149/500 = 29.8%` 候选局 / `98` 组）：其中 **`149/181`（`82.3%`）拆对子**（含 `19/181 = 10.5%` 拆刻子）、**`54/181`（`29.8%`）较所有最大 `TileDisposability` 候选均掉向听**（`sh_worse_than_all_max_disp = 54/6,606 = 0.82%`；`pair_break_and_sh_worse = 70/6,606 = 1.06%`）。严格错误率在**终盘 13 巡+（`5.24%` vs 序盘 `1.33%`）**、**听牌/一进听（`sh_0: 4.39%`、`sh_1: 4.31%` vs `sh_3+: 0.69%`）**及 **副露后 `Discard`（`5.98%` vs `CheatWindow 2.68%`）**集中升高；按 `fixed_melds` 正确计入暗杠后，`closed_kan_only` 切片（`n=104`, `contrib=12`）严格错误率为 **`0/104`（`0.00%`）**。
3. **已证实的共同基线天花板（纯 BC 模仿 `Basic` 继承的战略盲区，PPO 首要改进空间）**：
   - **0% 非役牌鸣牌探索**：`Chi` **`0/1,088`（`0.00%`）**、非役牌 `Pon` **`0/895`（`0.00%`）**、大明杠 **`0/57`（`0.00%`）**、加杠 **`0/19`（`0.00%`）**（仅役牌碰 `117/117`、暗杠 `17/18`，未选的 `1` 例实为 `pair-0111 r0` 申报立直而非 `Pass`）。
   - **对立直缺乏防守避险**：至少一家他家立直且本席持有现物时，`BC` 打出非现物 **`595/901`（`66.04%`**, 组聚类 Bootstrap `[62.80%, 69.34%]`）vs `Basic` **`615/922`（`66.70%`**, `[63.75%, 69.74%]`），两腿**选择现物率差（候选 `33.96%` 减对照 `33.30%`）为 `+0.67` 百分点**（组聚类 Bootstrap `[-2.07pp, +3.32pp]`）；两腿放铳立直率分别达 `48/500`（`9.6%`, `mean=-7,737.5`）与 `49/500`（`9.8%`, `mean=-7,136.7`）。
   - **无差别立直与宝牌留存不足**：两腿均 `100%` 见立直必立（`125/125` vs `130/130`），逾半数为 1 种听牌牌型（`51.2%` vs `50.8%`，均值 `1.544` 种 / `3.928` 枚 vs `1.562` 种 / `3.885` 枚），约四分之一逆他家立直强立（`26.4%` vs `23.8%`）；按当步已翻开宝牌指示牌与红五口径，持宝牌/红五时仍打出宝牌的比率为 `272/3,710`（`7.33%`, `[6.34%, 8.43%]`）vs 对照 `255/3,669`（`6.95%`, `[5.97%, 8.01%]`），占全部非立直弃牌分别为 `4.12%` vs `3.89%`。
4. **探索性/描述性净分关联（非因果判定，组聚类不确定性）**：`-90,100` 点总差整体不显著（`p = 0.3505`）；含 `sh_worse_than_all_max_disp >= 1` 掉向听局（`n=47, contrib=41`）的配对均差为 `-1,138.30`（`[-2,497.75, +44.05]`）vs 无该类掉向听局（`n=453, contrib=125`）`-80.79`（`[-463.19, +292.35]`），组聚类 CI 均跨零。由于首分歧后牌路已分叉，且原件未记录役种/番型，分歧后净分及自摸/荣和波动仅作为探索性关联与后续 PPO 消融假设。

> **范围声明**：本报告仅基于只读复用 M3-07 既有 `.NET` 千局评估原件的离线审计、诊断与交接设计。**未改动任何生产规则、AI 策略或评估源码，未重跑千局，未等待或包含 PPO 训练、Unity Editor / Windows Player / Android 构建与设备验证及 V5 G2（均 `NOT_RUN`）。**

---

### 0.1 R1 独立复核缺陷（`D-1-01`..`D-1-04`）逐条返修映射

| 缺陷 ID | 严重级别 | R1 问题要点 | R2 实际修复（代码 / 案例 / 报告） | R2 实测与回归证据 |
|---|---|---|---|---|
| **`D-1-01`** | **BLOCKER** | 输出路径可覆写输入文件；正式模式可被 `--smoke-mode` 绕过且未绑定批准清单/预登记；缺 4D 对齐与一对一回执/顺序/高水位校验；`missing_receipts` 写死 0；未有界关联事件流与验证首分歧前缀/动作类别 | 新增 `validate_output_paths` 在 I/O 前拒绝指向 `--run-dir` 内/受保护输入文件或重复输出地址；正式模式强制绑定 `APPROVED_FORMAL_MANIFEST_SHA256`、`APPROVED_FORMAL_CORE_SHA256`、预登记与勘误哈希并禁用 `--smoke-mode`；实现 `paired-plan` ↔ `paired-rounds` ↔ `.save` ↔ `decisions.jsonl` 4D 对齐、唯一 `selected`/`accepted` 配对、capability/phase 合法性、`selected==accepted`、`save_last_event_seq` 高水位与真值 `missing_receipts`；分离 `eventSeq`（回执高水位）与 `eventOrdinal`（`RoundEvent.Ordinal`）并实施有界扫描（`<=16`）；首分歧显式校验 `events[:ord]` 前缀与手牌一致并分类动作 | R2 预检 `13/13` PASS（含 `write-to-input`、`cases-write-to-input`、`smoke-mode-on-formal`、`same-output-and-cases`、`wrong-slot-identity`、`wrong-receipt-seq`、`duplicate-selection`、`missing-applied-pass`、`selected-capabilities-mismatch` 等 `11` 个负例全非零退出且输入 SHA 不变）；R2 正式跑 `exit=0`，`451/451` 首分歧前缀与动作类型验证通过 |
| **`D-1-02`** | **MAJOR** | 逐窗物理牌重复计入导致 `vis > 4`；未计入暗杠 `fixed_melds` 使向听/听牌失真；误用局末 `rr["dora"]` 提前泄露未翻宝牌；`ClosedKan`/`AddedKan` 未细分机会口径 | 区分 `own_meld_tiles` 与 `opp_open_meld_tiles` 并对 `viewer_hand ∪ own_melds ∪ opp_open_melds ∪ rivers ∪ revealed_dora_inds` 物理 `TileId` 去重，强制断言每窗 `max(vis) <= 4`；分离 `fixed_melds`（含暗杠）与 `open_melds`，用 `fixed_melds` 计算向听/听牌及 `14 - 3*fixed_melds` 守恒；按事件时序延迟杠后翻宝（先发 `DoraRevealed` 挂起至 `KanDeclared` 应用后可见），统计当步已翻开宝牌占比与持宝牌机会分母；按 `active_pon_types` 与 V5 立直约束拆分 `closed_kan_only`、`added_kan_only` 与 `closed_or_added_ambiguous` | `self-tests`（`exit=0`）全过；R2 审计交叉复核（`targeted-formal-audit-v2.py` 适配 `fixed_melds` 后）实测 `visible_count_over_four = 0`、`missing_fixed_meld = 0`、当步宝牌 `272 / 255`（持宝牌分母 `272/3,710` vs `255/3,669`）、`closed_kan_only` 切片 `104` 窗 `0` 严格误差；`self_kan_breakdown` 消歧完毕（`ambiguous = 0`） |
| **`D-1-03`** | **MAJOR** | 混淆 `Control` 同分时按固定规则匹配 `min(TileId)`（`79.17%`）与达到最大 `TileDisposability`（`100%`）；错误解释 `57/7` 为 `TileId` 排序；未结合 `sh_worse_than_all_max_disp` 拆分无误判向听；`CASE-05`、`CASE-07` 与种子字段存在外推/残留 | `Control` 拆分为 `achieved_max_disposability = 6,554/6,554 (100%)` 与 `matched_mechanical_min_tile_id = 5,189/6,554 (79.17%)`；Candidate 区分 `achieved_max_disp = 6,425/6,606 (97.26%)` 与 `matched_min_tile_id = 4,960/6,606 (75.08%)`；`tie_singleton_category_transitions` 严格过滤 `c_disp == k_disp` 与单张并移除 `TileId` 排序因果解释；补齐无平局歧义指标 `sh_worse_than_all_max_disp`（`54/6,606`）与 `pair_break_and_sh_worse`（`70/6,606`）；`CASE-05` 绑定 `eventOrdinal=147 / ronClaimOrdinal=149 / ronWinOrdinal=150 / winnerSeat=1 / loserSeat=2` 并移除无筋/完全不防守表述；`CASE-07` 移除“倍满”；`doc/M3-09_L1_BC_TYPICAL_CASES.json` 移除所有种子十六进制与十进制字段 | 报告、JSON 与 R2 审计输出全对齐；`doc/M3-09_L1_BC_TYPICAL_CASES.json` 已验证无 `shuffleSeedHex`/`master_seed_decimal`/`wall_order` 字段 |
| **`D-1-04`** | **MAJOR** | 窗口级（`N=6,606`）与轮换级（`N=500`）混用未聚类 Wilson CI / Student-$t$ 与 `p` 值，忽视同一 `pairId` 下多局/多窗组内相关性 | 删除所有窗口/轮换级独立样本 Student-$t$ `p` 值与未聚类 Wilson CI；仅保留正式协议指定的 `pairId`（`N=125`）组级 Student-$t$ CI，其余窗口/切片/结局与候选-对照配对比例差均改用 **pair 聚类 Bootstrap（`B=2,000` 组整群重抽样）**、`cluster_se` 与 `contributing_pairs`，全部归为探索性指标 | `self-tests` 验证 `pair_cluster_bootstrap`；报告 §1–§6 全部表格与叙述更新为 R2 组聚类指标与区间 |

### 0.2 R2 独立复核缺陷（`D-2-01`..`D-2-03`）逐条返修映射

| 缺陷 ID | 严重级别 | R2 问题要点 | R3 实际修复（脚本 / 报告） | R3 实测与回归证据 |
|---|---|---|---|---|
| **`D-2-01`** | **BLOCKER** | 使用固定 `.<output-name>.tmp` 写入与替换，导致预先硬链接到输入的 `.tmp` 文件被直接覆写（Case A），且当 `--output-json` 形如 `.tmp-collision.json.tmp` 与 `--cases-json` 同盘碰名时前一份报告被覆盖消失（Case B）；直接硬链接到 `--run-dir` 内文件的输出目标未提前拦截 | 新增 `atomic_write_json`：使用 `tempfile.NamedTemporaryFile(..., dir=target.parent, prefix=f".m309_tmp_{os.getpid()}_", suffix=".tmp", delete=False)`（底层 `O_CREAT \| O_EXCL` 排他创建进程独占新 inode）写盘并 `os.replace`，仅清理自建临时文件；并在 `validate_output_paths` 增加针对 `--run-dir` 全文件及受保护输入文件的 `samefile`/inode 硬链接拦截 | `self-tests` PASS；独占复跑 `temporary-output-collisions.py`（`exit=0`，Case A 输入 SHA `adaadb16...` 不变，Case B 双 JSON 同时存在且通过解析校验 `m3-09-r3` + `cases=2`）；`hardlink-input.py` 退出 `1`（预期 `1`）且输入哈希不变 |
| **`D-2-02`** | **MAJOR** | 将自杠机会下未选杠的自家窗口一律记为 `"passed"` 并在报告 §3 写作“受约束/择机 Pass”；实际原件 `pair-0111 r0` 两条选择均为申报立直（`riichi-88`/`riichi-94`，能力仅 `Discard:14,Kan:1,Riichi:2` 无 `Pass`），加杠 `19/22` 未选亦为普通弃牌 | 移除 `self_kan_breakdown` 中的 `"passed"` 键，改为输出 `opportunity_windows`、`accepted`、`not_chosen` 与按实际动作分桶的 `not_chosen_by_action`；保持 `pass_in_response` 严格仅在 `optionId == "Pass"` 时计数；报告 §3 明确标注 `pair-0111 r0` 两例实为 `Riichi`（`closed_kan_only` 未选各 `1` 次），`added_kan_only` 未选 `19`/`22` 次均实际执行 `Discard` | `pair-0111 r0` 定向核对脚本（`03b-directed-d202-d203.log`, `exit=0`）：两条选择全部计入 `Riichi` 且不计入 `Pass`，`closed_kan_only` 保持 `17/18` 与 `16/17` 原分母，`added_kan_only` `not_chosen_by_action={"Discard": 19}` / `{"Discard": 22}` |
| **`D-2-03`** | **MINOR** | `pair_clustered_rate_ci` 对 `0/1,088` 等边界全 0/全 1 样本输出经验 Bootstrap `[0.0, 0.0]` / `[1.0, 1.0]`，易误导为对未知隔离种子总体率的上下界估计；§0 对 `+0.67pp` 未明写指标名称 | `pair_clustered_rate_ci` 在 `k == 0`、`k == n` 或零组间方差退化时保留真实 `k/n`、`rate`、`contributing_pairs`，并将 CI 端点置 `null` 同时标注 `ci_status`（`degenerate_boundary_all_zero`/`all_one`/`degenerate_zero_variance`）、`ci_degenerate=true` 与 `ci_note`；报告 §0/§3/§4.2/§4.3 明写退化解释与“选择现物率差” | `self-tests` 与 [formal-bc-diagnostics-r3.json](file:///E:/agent-space/thread_20261207_144255_5bb6/m3-bc-diag-evidence-r3/formal/formal-bc-diagnostics-r3.json) 均已核验；非边界聚类估计与既有正式指标保持不变 |

---

## 1. 基线核对、工作树隔离与原件身份复算

| 核对项 | 实测结果 |
|---|---|
| 指定目标基线 | `refs/heads/ai_dev`（派发核对 `f45f6cf8970e4312624a9344352064f4935c333e`） |
| Bridge 隔离工作树 / 分支 | `E:/agent-space/thread_20261207_144255_5bb6/worktree` / `mesh/task/thread_20261207_144255_5bb6` |
| 工作树实际 HEAD（未 commit/push/merge） | `f45f6cf8970e4312624a9344352064f4935c333e`（与目标基线一致） |
| 主工作区 `D:/majiang`（只读未触动） | `chore/cleanup-step1-20261110@70f0ddc0c39cfad00df2cc9f1c0117e0a5d9b9c6` |
| 只读消费正式原件目录 | `E:/agent-space/thread_20261206_212835_bc78/m3-bc-eval-evidence/formal-run-pairs-125` |
| 只读对照 R3 独立复核目录 | `E:/agent-space/thread_20261206_212835_bc78/m3-bc-eval-evidence-r3/reconciliation` |
| R3 独占外置证据目录 | `E:/agent-space/thread_20261207_144255_5bb6/m3-bc-diag-evidence-r3/` |
| Python 运行环境 | Python `3.11.18`（`-B` 只读复用 `E:/agent-space/thread_20261204_103842_4dee/scratch-py/venv/Scripts/python.exe`，仅使用标准库） |

### 1.1 原件身份与已知统计独立复算（`PASS`）

使用 [diagnose_bc_paired_eval.py](../tools/ai-training/diagnose_bc_paired_eval.py)（`--verify-sha256` + 正式身份绑定）对原件全量复核（原始日志 `m3-bc-diag-evidence-r3/logs/02-formal-diag-r3.log`，原生退出码 `0`，脚本内部耗时 `177.531 s`，外层命令耗时 `177.906 s`）：

| 复算校验项 | 分母 / 实测值 | 与 M3-07 / R3 对照 |
|---|---:|---|
| 既批清单与核心 SHA-256 绑定 | `sha256.txt` 清单哈希 `ddf40b2ee63dc9e6702277d0ff3f47f26536506763c7c2db90da9e7e6c11ab0f`、`4,003 / 4,003` 文件 `0` 失配 | 与历史封存清单一致 |
| 预登记与勘误哈希绑定 | `preregistrationSha256 = ba67090cd827...` + `erratumSha256 = 3de6eeae...`（正式模式强制校验，`0` 错误） | 一致 |
| 网格、存档与回执完整性 | `125/125` 组、`1,000/1,000` 局、`148,112` 决策行（`74,056` `selected` + `74,056` `Applied` 回执，`missing_rounds=0`, `missing_receipts=0`, `save_decode_errors=0`, `reconstruction_errors=0`） | 一致 |
| 按组配对净分差（唯一正式统计单元 $N=125, df=124$） | 均值 **`-720.8`**（总 `-90,100.0`）、`SD = 8,599.83`、`SE = 769.19`、95% Student-$t$ CI **`[-2,243.25, +801.65]`** | 与 `-720.8` 零误差 |
| 正式检验统计量与正负零分布 | `t(124) = -0.9371`，双侧 `p = 0.3505`；`40` 正 / `44` 零 / `41` 负 | 与 R3 零误差 |

---

## 2. 事件关联、分母对齐与可观测性边界

### 2.1 四维原件对齐、物理牌守恒与时序还原（`0` 缺失 / `0` 错误）

1. **输出只读保护、硬链接与排他原子写**：读写前通过 `validate_output_paths` 阻断指向 `--run-dir` 内、任一受保护输入（含清单/预登记/勘误以及通过 inode/`samefile` 识别的输入硬链接别名）或 `--output-json == --cases-json` 的路径；正式模式锁定已批准清单哈希与核心索引哈希，禁止以 `--smoke-mode` 绕过预登记。落盘通过 `atomic_write_json` 使用 `O_CREAT | O_EXCL` 在目标同目录创建本次进程独占随机临时文件并 `os.replace`，彻底避免预先存在的 `.tmp` 硬链接被覆写或 `--output-json`/`--cases-json` 临时文件碰撞。
2. **四维对齐与一对一回执核对**：沿 `paired-plan.json` ↔ `paired-rounds.jsonl` ↔ `.save` ↔ `decisions.jsonl` 绑定 `(pairId, pairIndex, rotationIndex, leg, targetSeat, roundId)`，核对同轮换内共用洗牌、唯一 `selected`/`accepted`/`requestId` 配对、`capability`/`phase` 合法性、`selected == accepted` 一致性、`stateVersion` 与 `eventSeq`（高水位 `<= save_last_event_seq`）单调递增，并对缺失回执真实计数（`missing_receipts = 0`）。
3. **`.save` 解码与物理 `TileId` 守恒逐窗重构**：对 `1,000/1,000` 个 `.save` 校验解码并以事件流重建每步决策局面：
   - **决策有界关联**：在 `ep..ep+16` 有界窗口内将决策匹配到 `RoundEvent`（`eventOrdinal`），区分回执高水位 `eventSeq` 与事件序号 `eventOrdinal`。
   - **可见牌物理去重（`vis <= 4`）**：仅合计 `viewer_hand ∪ own_melds(含暗杠) ∪ opp_open_melds(不含他家暗杠) ∪ rivers ∪ revealed_dora_inds`，全量强制断言每种牌型可见计数 `<= 4`（交叉审计实测 `visible_count_over_four = 0`）。
   - **固定面子与杠宝时序**：分离 `fixed_melds`（含暗杠，用于手牌张数 `14/13 - 3*fixed_melds` 与向听/听牌计算）与 `open_melds`；先触发的 `DoraRevealed` 挂起至对应 `KanDeclared` 应用后才纳入当步可见 `dora_inds`。
   - **自杠动作细分**：基于当步手牌、有效 `active_pon_types` 与 V5 立直禁杠后变听约束，将全部自杠机会无歧义拆分至 `closed_kan_only` 与 `added_kan_only`（`ambiguous = 0`）。

### 2.2 仍缺乏直接证据的字段与最小补采方案

即使联合 `decisions.jsonl`、`paired-rounds.jsonl` 与 `.save`，以下维度在既有正式原件中**无直接证据**（不予猜测或反推）：

| 缺失维度 | 原件现状 | 对诊断的边界限制 | 最小补采方案（使用**新隔离种子**，不改 `formal-run-pairs-125`） |
|---|---|---|---|
| **模型输出概率分布 / Top-k 边距** | `decisions.jsonl` 仅记录最终 `optionId`，不记录 `softmax(logits)`、熵或次优候选分差 | 无法直接区分同分或错判弃牌是“近均匀随机犹豫”还是“高置信度错判” | 对受关注切片（`sh_0/sh_1` 与副露后 `Discard`）用隔离种子（50 组 = 400 局）增加只读字段 `top2CandidateScores` / `chosenProb` / `entropy` |
| **未选中合法候选的内存列表序** | `decisions.jsonl` 仅记录 `legalCapabilities` 聚合计数（如 `Chi:2,Pass:1`），未记录 `LegalActions[0..k-1]` 顺序 | 对照 `Basic` 已在 `6,554/6,554 (100%)` 达到最大 `TileDisposability`，但按 `min(TileId)` 仅命中 `5,189/6,554 (79.17%)`，说明同分时的列表序随手牌构型而变 | 若需精确预测 `Basic` 在同分集合中的落点，补采时附加 `legalOptionIdsOrdered`（仅审计用） |
| **和牌役种、番数与符数明细** | `RoundResult.Outcome` 仅记录 `Ron`/`Tsumo`、赢家/放铳者与点差，未序列化役种名、番数或符数 | 无法按役种/满贯及以上结构拆分高点自摸/荣和（故报告不对 `CASE-07` 等推断“倍满”等番名） | 若需分析打点结构，在 `paired-rounds.jsonl` 或诊断插件中增加 `winningYakuCodes`, `han`, `fu` 字段 |
| **单决策窗口硬件/推理耗时** | 仅 `paired-rounds.jsonl` 记录整局 `durationMilliseconds` | 无法按阶段拆解单窗耗时（窗口级延迟由 [M3-08](M3-08_WINDOWS_L1_LATENCY_REPORT.md) 另行实测） | 无须为离线牌力诊断重采；延迟按 M3-08 口径 |

---

## 3. 按合法机会分母的分层行为审计（探索性组聚类区间）

统计覆盖全部 `9,220` 个候选目标席普通决策窗口与 `9,208` 个对照目标席普通决策窗口（非边界比率报告按 `pairId` 整群重抽样 `B=2,000` 的组聚类 95% Bootstrap CI 与贡献组数 `contrib/125`；对于 `k == 0` 或 `k == n` 的全 0/全 1 边界行为，经验 Bootstrap 退化为 `[0, 0]` / `[1, 1]` 而无法对隔离种子下未知总体率提供上下界，故保留原始 `k/n` 与 `contrib` 并统一标为**区间退化（边界全 0/全 1，经验重抽样不可估）**）：

| 动作 / 门控 | 候选 (`onnx-cpu`, 500 局) 动作 / 机会（率, 区间/动作归因, `contrib`） | 对照 (`baseline-basic`, 500 局) 动作 / 机会（率, 区间/动作归因, `contrib`） | 分层诊断结论 |
|---|---:|---:|---|
| **总普通决策窗口** | `9,220` | `9,208` | 零拒收、零回退、零超时 |
| **立直 (`Riichi`)** | **`125 / 125`** (`100.0%`) | **`130 / 130`** (`100.0%`) | 两腿均无条件立直（含 `pair-0111 r0` 各 1 例暗杠同现立直） |
| **吃 (`Chi`)** | **`0 / 1,088`** (`0.00%`, 区间退化：边界全0不可估, `contrib=125`) | **`0 / 1,058`** (`0.00%`, 区间退化：边界全0不可估, `contrib=125`) | 继承 `Basic` 的 0% 吃牌策略 |
| **役牌碰 (`Pon`, 排除与荣和并发)** | **`117 / 117`** (`100.0%`, 区间退化：边界全1不可估, `contrib=76`) | **`116 / 116`** (`100.0%`, 区间退化：边界全1不可估, `contrib=78`) | 并发荣和窗口（候选 `4`、对照 `6`）均正确优先荣和 |
| **非役牌碰 (`Pon`)** | **`0 / 895`** (`0.00%`, 区间退化：边界全0不可估, `contrib=125`) | **`0 / 910`** (`0.00%`, 区间退化：边界全0不可估, `contrib=125`) | 继承 `Basic` 0% 非役牌碰 |
| **大明杠 (`OpenKan`)** | **`0 / 57`** (`0.00%`, 区间退化：边界全0不可估, `contrib=46`) | **`0 / 60`** (`0.00%`, 区间退化：边界全0不可估, `contrib=47`) | 两腿均 0% 大明杠 |
| **仅暗杠窗口 (`closed_kan_only`)** | **`17 / 18`** (`94.4%`, `not_chosen=1`, 实际动作：`Riichi=1`) | **`16 / 17`** (`94.1%`, `not_chosen=1`, 实际动作：`Riichi=1`) | `ambiguous=0`；两腿未选暗杠各 `1` 例均出自 `pair-0111 r0`（能力 `Discard:14,Kan:1,Riichi:2` 无 `Pass`，实选 `riichi-88` / `riichi-94` 计入 `Riichi`） |
| **仅加杠窗口 (`added_kan_only`)** | **`0 / 19`** (`0.00%`, `not_chosen=19`, 实际动作：`Discard=19`) | **`0 / 22`** (`0.00%`, `not_chosen=22`, 实际动作：`Discard=22`) | 两腿均 0% 加杠；`19`/`22` 次未选加杠均实际执行普通 `Discard`（非 `Pass`） |
| **副露窗口 `Pass`（专门统计）** | **`1,897 / 2,070`** (`91.64%`) | **`1,895 / 2,070`** (`91.55%`) | **严格仅在 `optionId == "Pass"` 时计数**，与鸣牌窗口高度一致 |
| **自摸 (`Tsumo`) / 荣和 (`Ron`)** | **`12 / 12`** (`100%`) / **`56 / 56`** (`100%`) | **`13 / 13`** (`100%`) / **`59 / 59`** (`100%`) | 零漏和 |
| **九种九牌等流局 (`Other`)** | `0` 机会 | `0` 机会 | 本千局未触发 |
| **普通弃牌（`CheatWindow` / 副露后 `Discard`）** | `6,879` + `117` = `6,996`（含 `390` 次立直摸切） | `6,863` + `116` = `6,979`（含 `425` 次立直摸切） | **全部行为分歧集中于非立直弃牌与立直宣言牌** |

---

## 4. 已证实差异、共同基线天花板与探索性描述关联

> **方法论界线**：同洗牌种子仅确保**首次分歧前**双方处于同一反事实局面；一旦双方作出不同动作，后续摸牌与他家行为即进入不同牌路，因此首分歧之后的局部与结局统计均为**探索性/描述性关联**。本节除 `§1.1` 正式组级 `Student-t` 外，其余所有均值、比率与候选-对照差值均报告**组聚类 `cluster_se` 与 95% Bootstrap CI（`B=2,000`）**，不作为独立同分布假设检验。

### 4.1 已证实差异一：反事实首分歧定位（`451/500` 局，`451/451` 前缀验证一致）

在全部 `500` 个共享洗牌的配对轮换中：
- **`49/500`（`9.8%`, `contrib=42`）** 双方事件流完全一致（净分差 `0.0`）。
- **`451/500`（`90.2%`, `contrib=125`）** 发生分歧（探索性局均差 `-199.78`, `cluster_se=213.08`, 组聚类 Boot CI `[-638.86, +213.28]`）。**`451/451`（`100%`）首分歧均已验证动作前 `RoundEvent` 前缀与当步手牌相同**，动作配对分布为 **`ordinary_discard__vs__ordinary_discard = 446`** 与 **`riichi_discard__vs__riichi_discard = 5`**（`mean=+2,940.0, contrib=5, [-500.0, +7,325.0]`）。
- **启发式同分 vs 严格劣选（同一反事实状态）**：
  - **`TileDisposability` 同分平局：`405/446`（`90.8%`）**（`contrib=125`, `mean=-273.09`, `cluster_se=215.20`, Boot CI `[-711.66, +150.25]`）。在严格过滤“双方弃牌 `c_disp == k_disp` 且均为手牌单张（`same_type == 1`）”的 `tie_singleton_category_transitions` 中，常见分歧方向为：`yakuhai_wind -> dragon`（`n=57`, `contrib=49`, `mean=-96.49`, Boot `[-1,194.01, +1,030.05]`）vs 反向 `dragon -> yakuhai_wind`（`n=7`, `contrib=7`, `mean=-1,071.43`, Boot `[-4,000.0, +1,250.0]`）；近幺九 `2/8` 与老头 `1/9` 同分互换接近对称（`near_term_28 -> terminal_19: n=29, mean=-1,034.48` vs `terminal_19 -> near_term_28: n=27, mean=-1,685.19`）。注：因原件未记录 `Basic` 在多手牌同分时的内存候选顺序，以上仅报告两类同分单张的选择分布差异，不将其归因于 `TileId` 排序。
  - **`TileDisposability` 严格劣选：`41/446`（`9.2%`）**（`contrib=38`, `mean=+141.46`, `cluster_se=683.28`, Boot CI `[-1,307.76, +1,460.19]`）。
- **首分歧当步向听与当步宝牌**：按 `fixed_melds` 真实计算，`BC` 首分歧当步向听劣于 `Basic` `47` 次（`contrib=40`, `mean=+97.87`）、持平 `367` 次（其中进张增加 `92`、进张持平 `172`、进张减少 `103`）、优于 `Basic` `37` 次（`contrib=36`, `mean=-327.03`）；在首分歧当步已翻开宝牌口径下，`Basic` 切宝牌而 `BC` 保留 `26` 次，反向仅 `15` 次，双方均未显出稳定宝牌保留偏好。

### 4.2 已证实差异二：候选席全量 `6,606` 次非立直弃牌的阶段性退化

先核对**对照基准 (`control`, `6,554` 次非立直弃牌)**：
- `achieved_max_disposability = 6,554 / 6,554`（**`100.00%`**），即 `Basic` 零次选出低于最高 `TileDisposability` 的弃牌；
- `matched_mechanical_min_tile_id = 5,189 / 6,554`（`79.17%`, `cluster_se=0.58%`, Boot CI `[78.02%, 80.25%]`），其余 `20.83%` 为 `LegalActions` 构造顺序在同分处不同于 `min(TileId)`；
- 无平局约束下按纯手牌最小向听比较：`sh_worse_than_opt = 657 / 6,554`（`10.02%`, `cluster_se=0.48%`, Boot CI `[9.07%, 11.07%]`），反映启发式 `TileDisposability` 本身的固有次优比例。

将**候选席 (`candidate`, `6,606` 次非立直弃牌)** 置于当步真实手牌（含 `fixed_melds`）对比：

| 分层维度 | 切片 | 样本量 $n$ (`contrib`) | 达到最高 `TileDisposability` (`max_disp`, Boot CI) | **严格劣于启发式 (`strict_disp_worse`, Boot CI)** | **拆对子且掉向听 (`pair_break_and_sh_worse`, Boot CI)** | 劣于绝对最优向听 (`sh_worse_than_opt`) |
|---|---|---:|---:|---:|---:|---:|
| **总体** | 全部非立直弃牌 | `6,606` (`125`) | `6,425` (`97.26%`, `[96.92%, 97.57%]`) | **`181`** (**`2.74%`**, `[2.43%, 3.08%]`) | **`70`** (`1.06%`, `[0.83%, 1.28%]`) | `681` (`10.31%`, `[9.44%, 11.19%]`) |
| **对比基准** | `matched_min_tile_id` vs `tie_diff` | `6,606` (`125`) | — *(仅机械基准)* — | 命中 `min(TileId)`：`4,960` (`75.08%`, `[74.08%, 76.06%]`) | 同分异选：`1,465` (`22.18%`, `[21.24%, 23.19%]`) | 对照纯向听劣：`10.02%` |
| **巡目阶段** | 序盘 (`1–6` 巡) | `2,936` (`125`) | `2,897` (`98.67%`, `[98.23%, 99.08%]`) | **`39`** (**`1.33%`**, `[0.92%, 1.77%]`) | `18` (`0.61%`, `[0.34%, 0.92%]`) | `213` (`7.25%`) |
| | 中盘 (`7–12` 巡) | `2,353` (`125`) | `2,280` (`96.90%`) | **`73`** (**`3.10%`**, `[2.38%, 3.84%]`) | `26` (`1.10%`, `[0.69%, 1.56%]`) | `292` (`12.41%`) |
| | **终盘 (`13+` 巡)** | `1,317` (`124`) | `1,248` (`94.76%`) | **`69`** (**`5.24%`**, `[4.14%, 6.41%]`，序盘 3.9×) | **`26`** (`1.97%`, `[1.23%, 2.70%]`) | `176` (`13.36%`) |
| **当步向听** | `sh >= 3` | `1,440` (`125`) | `1,430` (`99.31%`) | **`10`** (**`0.69%`**, `[0.33%, 1.11%]`) | `2` (`0.14%`, `[0.00%, 0.35%]`) | `13` (`0.90%`) |
| | `sh == 2` | `2,869` (`125`) | `2,797` (`97.49%`) | **`72`** (**`2.51%`**, `[2.02%, 3.05%]`) | `18` (`0.63%`, `[0.36%, 0.92%]`) | `153` (`5.33%`) |
| | **`sh == 1`（一进听）** | `2,183` (`125`) | `2,089` (`95.69%`) | **`94`** (**`4.31%`**, `[3.53%, 5.17%]`) | **`45`** (`2.06%`, `[1.47%, 2.70%]`) | `468` (`21.44%`) |
| | **`sh == 0`（听牌非立）** | `114` (`42`) | `109` (`95.61%`) | **`5`** (**`4.39%`**, `[1.03%, 8.47%]`) | **`5`** (`4.39%`, `[1.03%, 8.47%]`) | `47` (`41.23%`) |
| **决策阶段** | `CheatWindow`（自摸后） | `6,489` (`125`) | `6,315` (`97.32%`, `[97.00%, 97.63%]`) | **`174`** (**`2.68%`**, `[2.37%, 3.00%]`) | `69` (`1.06%`, `[0.83%, 1.28%]`) | `667` (`10.28%`) |
| | **副露后 `Discard` 阶段** | `117` (`76`) | `110` (`94.02%`, `[90.00%, 97.94%]`) | **`7`** (**`5.98%`**, `[2.06%, 10.00%]`，2.2×) | `1` (`0.85%`, `[0.00%, 2.80%]`) | `14` (`11.97%`) |
| **副露状态** | 门清 (`menzen`) | `5,428` (`125`) | `5,282` (`97.31%`) | `146` (`2.69%`, `[2.31%, 3.07%]`) | `60` (`1.11%`, `[0.85%, 1.37%]`) | `536` (`9.87%`) |
| | 仅暗杠 (`closed_kan_only`) | `104` (`12`) | `104` (`100.00%`, 边界全1不可估) | **`0`** (`0.00%`, 边界全0不可估) | `0` (`0.00%`, 边界全0不可估) | `3` (`2.88%`) |
| | 已明副露 (`open`) | `1,074` (`76`) | `1,039` (`96.74%`) | `35` (`3.26%`, `[2.32%, 4.34%]`) | `10` (`0.93%`, `[0.44%, 1.50%]`) | `142` (`13.22%`) |
| **对手立直** | 无他家立直 | `5,487` (`125`) | `5,349` (`97.48%`) | `138` (`2.52%`, `[2.15%, 2.89%]`) | `52` (`0.95%`, `[0.70%, 1.21%]`) | `540` (`9.84%`) |
| | **对抗他家立直** | `1,119` (`117`) | `1,076` (`96.16%`) | **`43`** (**`3.84%`**, `[2.74%, 4.94%]`) | **`18`** (`1.61%`, `[0.91%, 2.35%]`) | `141` (`12.60%`) |

**`181` 例严格劣化的无平局微观机制（已证实）**：
- **`149/181`（`82.3%`）为拆对子**（`sameTypeCount >= 2`，其中含 **`19/181`（`10.5%`）拆刻子**），而手牌同时持有孤立字牌、幺九或搭外散张。
- **`54/181`（`29.8%`）较所有 `max_disp` 最优候选均严格掉向听**（`sh_worse_than_all_max_disp = 54/6,606 = 0.82%`, Boot CI `[0.60%, 1.05%]`）；在整体 `strict_and_sh_worse_than_opt` 中为 `78/6,606`（`1.18%`, `[0.94%, 1.41%]`），其中 `70/6,606`（`1.06%`）为拆对子且掉向听（集中在 `sh_1` `45` 例 / `2.06%` 与 `sh_0` `5` 例 / `4.39%`）。
- 仅 `117` 次的副露后 `Discard` 阶段严错率达 `5.98%`（`[2.06%, 10.00%]`），与多副露残手局面训练样本稀疏一致。

### 4.3 共同基线天花板：为何只靠 100% 模仿 `Basic` 也无法跨过 `+1,000` 点/组门槛

即使将上述 `2.74%` 严格误差降到 `0%`，纯 BC 最多只恢复到 `baseline-basic`（相对自身无正期望优势）。实测证实 `BC` 与 `Basic` 共有四大结构性天花板：

1. **对立直缺乏现物防守**：至少一家他家立直且本席手牌**存在至少 1 张现物**时：
   - 候选 (`BC`) 打出**非现物** **`595 / 901`（`66.04%`**, `contrib=113`, `cluster_se=1.69%`, Boot CI `[62.80%, 69.34%]`），仅 `306/901`（`33.96%`, `[30.66%, 37.20%]`）打出现物。
   - 对照 (`Basic`) 打出**非现物** **`615 / 922`（`66.70%`**, `contrib=113`, `cluster_se=1.55%`, Boot CI `[63.75%, 69.74%]`），仅 `307/922`（`33.30%`, `[30.26%, 36.25%]`）打出现物。
   - 两腿选择现物率差仅 `+0.67` 百分点（Boot CI `[-2.07%, +3.32%]`）；结果候选 `48/500`（`9.6%`）、对照 `49/500`（`9.8%`）的对局直接放铳立直（总放铳含非立直分别 `58/500 = 11.6%` vs `57/500 = 11.4%`）。
2. **完全放弃吃牌与非役牌鸣牌的速度通道**：`Chi` `0/1,088`、`non_yakuhai Pon` `0/895`、`OpenKan` `0/57`、`AddedKan` `0/19`。
3. **无差别全立直**：双方均 `100%` 见立直即立；在正确计入 `fixed_melds` 与物理去重 `vis <= 4` 后，候选 `125` 次立直中 **`51.2%`（`64/125`**, Boot `[42.4%, 60.0%]`）、对照 `130` 次立直中 **`50.8%`（`66/130`**, Boot `[42.2%, 59.3%]`）为仅 1 种听牌牌型（平均 `1.544` 种 / `3.928` 枚 vs `1.562` 种 / `3.885` 枚），且 **`26.4%`（`33/125`）** vs **`23.8%`（`31/130`）** 是在他家已立直后追立。
4. **宝牌留存不足（当步可见宝牌指示牌口径）**：占全部非立直弃牌分别为 `272/6,606`（`4.12%`, `[3.61%, 4.65%]`）vs `255/6,554`（`3.89%`, `[3.39%, 4.43%]`）；限定“手牌持有当步宝牌/红五”机会分母时，候选弃宝率 `272/3,710`（`7.33%`, `contrib=124`, `[6.34%, 8.43%]`）vs 对照 `255/3,669`（`6.95%`, `contrib=124`, `[5.97%, 8.01%]`），配对差 `+0.38pp`（`[-0.21pp, +0.96pp]`）。

### 4.4 探索性结局拆解与净分差关联（非因果，组聚类 Bootstrap CI）

| 结局 / 阶段切片 | 候选 (`onnx-cpu`) $n$ (`contrib`) / 均值 / 合计（组聚类 Boot CI） | 对照 (`baseline-basic`) $n$ (`contrib`) / 均值 / 合计（组聚类 Boot CI） | 合计点差 (`cand - ctrl`) |
|---|---|---|---:|
| **全部局 (`all`)** | `500` (`125`) / `-304.6` / `-152,300` (`[-711.4, +94.1]`) | `500` (`125`) / `-124.4` / `-62,200` (`[-563.1, +326.0]`) | **`-90,100`** |
| 庄家局 (`dealer`) | `125` (`125`) / `+62.4` / `+7,800` (`[-750.4, +1,006.6]`) | `125` (`125`) / `+416.0` / `+52,000` (`[-497.7, +1,489.7]`) | `-44,200` |
| 闲家局 (`non_dealer`) | `375` (`125`) / `-426.9` / `-160,100` (`[-872.7, +22.1]`) | `375` (`125`) / `-304.5` / `-114,200` (`[-762.7, +172.5]`) | `-45,900` |
| 自摸和牌 (`win_Tsumo`) | `12` (`12`) / `+6,700.0` / `+80,400` (`[+3,977.1, +9,600.2]`) | `13` (`13`) / **`+11,269.2`** / `+146,500` (`[+7,599.6, +14,975.2]`) | **`-66,100`** |
| 荣和和牌 (`win_Ron`) | `56` (`49`) / `+7,757.1` / `+434,400` (`[+6,636.4, +8,890.1]`) | `59` (`51`) / `+7,544.1` / `+445,100` (`[+6,431.4, +8,740.6]`) | `-10,700` |
| 立直后结局 (`declared_riichi`) | `125` (`83`) / `+2,841.6` / `+355,200` (`[+1,635.2, +4,024.1]`) | `130` (`84`) / `+3,460.0` / `+449,800` (`[+2,375.8, +4,542.9]`) | **`-94,600`** |
| └ 立直放铳 (`riichi_dealin`) | `11` (`11`) / `-8,172.7` / `-89,900` (`[-10,646.8, -6,019.9]`) | `6` (`6`) / `-7,083.3` / `-42,500` (`[-10,160.0, -4,466.7]`) | `-47,400` |
| └ 立直和牌 (`riichi_win`) | `56` (`49`) / `+8,221.4` / `+460,400` (`[+7,047.8, +9,405.1]`) | `60` (`51`) / `+8,601.7` / `+516,100` (`[+7,365.5, +9,870.0]`) | `-55,700` |
| 有副露局 (`had_open_meld`) | `109` (`76`) / `-886.2` / `-96,600` (`[-1,542.3, -257.5]`) | `109` (`78`) / `-500.0` / `-54,500` (`[-1,115.5, +183.6]`) | `-42,100` |
| 放铳给立直 (`dealin_to_riichi`) | `48` (`44`) / `-7,737.5` / `-371,400` (`[-8,970.5, -6,661.3]`) | `49` (`42`) / `-7,136.7` / `-349,700` (`[-8,331.3, -6,048.8]`) | `-21,700` |
| 荒牌听牌 / 未听 | `43` (`+58,000`) / `154` (`-95,500`) | `42` (`+58,000`) / `150` (`-97,500`) | `+2,000` |

**按候选错误次数分层的探索性配对局净分差（组聚类）**：
- 含 `>= 1` 次无平局歧义掉向听（`sh_worse_than_all_max_disp >= 1`, `n=47, contrib=41`）：合计 `-53,500`、均值 **`-1,138.30`**（`cluster_se=643.39`, Boot CI `[-2,497.75, +44.05]`）vs 无此类掉向听局（`n=453, contrib=125`）均值 **`-80.79`**（`cluster_se=189.56`, Boot CI `[-463.19, +292.35]`）。
- 含 `>= 1` 次严格 `TileDisposability` 误差局（`n=149, contrib=98`）：均值 `-325.50`（`cluster_se=313.86`, Boot CI `[-970.03, +286.39]`）；`>= 2` 次误差局（`n=30, contrib=29`）：均值 `-580.00`（`cluster_se=737.74`, Boot CI `[-2,284.90, +466.67]`）。所有组聚类区间均跨零，仅作为后续训练与消融的探索性风险信号。

---

## 5. 脱敏典型案例（附完整权威证据定位键）

完整脱敏 JSON 见 [M3-09_L1_BC_TYPICAL_CASES.json](M3-09_L1_BC_TYPICAL_CASES.json)（已隐去所有种子哈希/十进制种子、牌山顺序及对手暗牌，仅保留目标席可观测牌面及权威定位键）。

| 案例 ID | 分类属性 | 定位键 (`pairId` / `rot` / `roundId` / `decisionId` / `requestId` / `sv->after` / `eventSeq` / `eventOrdinal` / `receipt`) | 局面与实测行为要点 |
|---|---|---|---|
| **`CASE-01`** | **已证实差异** | `pair-0001` / `r0` / `pair-0001-r0-candidate-r1` / `local-ai-50-0-CheatWindow-5bdb1e58...` / `local-ai-51` / `50->51` / `seq=102` / `ord=100` / `Applied` | 第 11 巡 `sh_before=1`（手牌 5 对子 `1m1m, 8m8m, 4s4s, 5s5s, 3p3p` + `3m, 5mr, 3s, 5p`）：`max_disp_tiles = [3m, 5mr, 3s, 5p]`（`disp=-10, sh=1`），`BC` 拆对子 **`1m`**（`disp=-27, sh=2`）退回二进听 |
| **`CASE-02`** | **已证实差异** | `pair-0027` / `r2` / `pair-0027-r2-candidate-r1` / `local-ai-85-2-Discard-9e2ed9cb...` / `local-ai-86` / `85->86` / `seq=172` / `ord=170` / `Applied` | 已明副露 2 组、第 17 巡 **`Discard` 阶段**（8 张手牌 `3m,3m,4m,3s,3s,7s,9s,9s`）：`max_disp_tiles = [4m, 7s]`（`disp=-10`），`BC` 拆对子 **`3m`**（`disp=-30`），该轮净分差 `-3,000` |
| **`CASE-03`** | **已证实差异** | `pair-0005` / `r2` / `cand`: `local-ai-6-2-...-db6ebfaa` (`seq=14, ord=12`) vs `ctrl`: `...-b0b4dc24` (`seq=14, ord=12`), `sv 6->7` | 第 2 巡完全同局面，单张 `E`（役牌风）与 `Wh`（白板）启发式同分 `+5`：`BC` 先切 `Wh`，`Basic` 先切 `E`（`paired_rot_diff=0`；不归因于 `TileId` 排序） |
| **`CASE-04`** | **已证实差异** | `pair-0004` / `r2` / `cand`: `local-ai-50-2-...-de2bdd2c` (`riichi-45`) vs `ctrl`: `...-7b2a2094` (`riichi-94`), `sv 50->51, seq=104, ord=101` | 第 10 巡相同立直机会，`BC` 选 `riichi-3s`，`Basic` 选 `riichi-6p`，同局均 `-4,000`（`paired_rot_diff=0`） |
| **`CASE-05`** | **共同天花板** | `pair-0015` / `r2` / `pair-0015-r2-candidate-r1` / `local-ai-74-2-CheatWindow-c78205de...` / `local-ai-75` / `74->75` / `seq=149` / `ord=147` (`ronClaimOrdinal=149, ronWinOrdinal=150`) / `Applied` | 第 13 巡座位 1（`winnerSeat=1`）已立直，候选（`loserSeat=2`）手牌明握 4 种立直者现物（`2m, 3s, 6m, 8s`），仍打非现物 **`9s`** 于 `ord=149/150` 被座位 1 荣和（`-2,600`） |
| **`CASE-06`** | **共同天花板** | `pair-0001` / `r1` / `pair-0001-r1-candidate-r1` / `local-ai-35-1-ResponseWindow-b874e89f...` / `local-ai-36` / `35->36` / `seq=72` / `ord=70` / `Applied` | 本局累计 `5` 次合法 `Chi` 机会（含第 8 巡对 `7m` 吃牌），全部 `Pass`（全局 `0/1,088` 吃） |
| **`CASE-07`** | **描述性关联** | `pair-0004` / `r0` / `cand`: `pair-0004-r0-candidate-r1` (`Ron, winnerSeat=1, loserSeat=0, -6,200`) vs `ctrl`: `pair-0004-r0-control-r1` (`Tsumo, winnerSeat=0, +24,000`) | 首分歧后牌路分叉，对照席高点自摸 `+24,000` 形成单局 `-30,200` 点差；因未记录役种/番数不推断番名，分歧后收益差不视为同反事实比较 |

---

## 6. 待验证假设、优先训练/采集切片与验证指标

### 6.1 待验证假设（仅供下一阶段训练与隔离种子验证检验）

1. **H1（防守收益主导假设）**：当前 `BC` 与 `Basic` 对立直有 `66.0%`（vs `66.7%`）持有现物却打出非现物的倾向，且 `9.6%` 对局直接放铳立直均损 `-7,737.5` 点；若通过 L1 无千术 PPO（以局末真实净分差为终端奖励）学会对立直切现物弃和，预期可压低对立直放铳率并贡献正向净分差主体。
2. **H2（一进听拆对掉向听与副露后阶段修复假设）**：消除 `sh_1` 严格错误（`4.31%`）与拆对掉向听（`2.06%`）及副露后 `Discard`（`5.98%`）错误，配合面向速度/局收支的 PPO，有望在不损门清手牌效率的前提下打破 `0%` 吃牌/`0%` 非役牌碰天花板。
3. **H3（听牌质量与立直过滤假设）**：在单牌型听牌（`51.2%`）且无宝牌、他家已立直（`26.4%`）等高风险条件下学会默听或弃和，预期可降低立直后放铳比例（`11/125 = 8.8%` vs 对照 `6/130 = 4.6%`）。

### 6.2 优先训练与补充采集切片及验收指标

依据 [CHARACTER_AI_DESIGN_AND_PLAN.md](CHARACTER_AI_DESIGN_AND_PLAN.md) §3.1 & §5，后续训练与复评必须使用**与训练集及既有正式评估完全隔离的新主种子**；`formal-run-pairs-125` 及其 `+1,000` 点/组门禁原封保留，不删组、不调门限。

| 优先级 | 训练 / 采集切片 | 具体动作与约束 | 核心验证指标与目标方向（隔离验证种子） |
|---|---|---|---|
| **P0（首要）** | **基于 M3-06 BC Checkpoint 启动 L1 无千术 PPO 微调** | 以既有 BC checkpoint 为起点，按 §4.5 截断非法/兜底轨迹，使用真实终局净分差作终端回报；重点覆盖**对抗他家立直**、**一进听/听牌**及**副露速度权衡** | 1. 隔离种子千局配对净分差 **$\ge +1,000$ 点/组且 95% CI 下界 $> 0$**<br>2. 对立直有现物时现物弃牌率由 `33.96%` 提升（目标 `>= 65%`），`dealin_to_riichi` 率较 `9.6%` 下降 |
| **P1** | **高误判切片监控与短诊断集回归**（与本报告同口径，不改 M3-07 原件） | 构建含 `sh_0/sh_1` 拆对敏感局面、副露后 `Discard` 局面与同分局面（风 vs 三元、持宝牌留存）的隔离回归集（新种子） | 1. **`sh_1` 严格劣选率**由 **`4.31%`** 降至 **`< 1.0%`**，且 **`sh_1` 拆对且掉向听 (`pair_break_and_sh_worse`)** 由 **`2.06%`** 降至 **`< 0.5%`**<br>2. **副露后 `Discard` 严错率**由 **`5.98%`** 降至 **`< 1.5%`**<br>3. 持宝牌时弃宝率（当步宝牌/红五口径）较 **`7.33%`**（全弃牌 `4.12%`）下降 |
| **P2** | **温和探索性鸣牌与立直择机切片** | 允许探索非零 `Chi`、非役牌 `Pon` 与“有条件不立直（默听/弃和）”，不硬编码覆盖规则得分 | 1. `Chi` / 非役牌 `Pon` 率不再锁死 `0%`，且总放铳率不恶化于对照 `11.4%`<br>2. 立直单牌型占比（`51.2%`）与 `riichi_dealin`（`8.8%`）下降 |
| **P3（仅当 PPO 仍停滞时）** | **最小日志字段补采（隔离短跑 50 组 = 400 局）** | 仅在 PPO 复评未达标时记录 `top2CandidateScores` / `chosenProb` 与 `winningYakuCodes`/`han`/`fu` | 定位高置信度错判与打点结构瓶颈 |

---

## 7. R3 预检、碰撞负例、正式诊断与交叉审计执行记录

### 7.1 分阶段验证结果（遵循 `LONG_VALIDATION_TASK_TEMPLATE.md`）

| 阶段 / 用例 | 实际命令概要 | 原生退出码 | 实测结果与分母 | 外置日志 / 产物（工作树外 `m3-bc-diag-evidence-r3/`） |
|---|---|---:|---|---|
| **R3 Stage A 自检** (`self-tests`) | `diagnose_bc_paired_eval.py --run-self-tests` | **0** | `SELF_TESTS_PASS`: 物理去重 `vis<=4`、`closed_kan_fixed_melds=1`、杠宝时机、`max_disp` 集合、组聚类边界退化、排他 `O_EXCL` 原子写与硬链接保护 | `preflight/self-tests.log` |
| **R3 Stage A-C 正例预检** (`pos-smoke-2`) | `diagnose_bc_paired_eval.py --run-dir .../smoke-run-pairs-2 --verify-sha256 --smoke-mode` | **0** | `2/2` 组、`16/16` 局、`67` 文件 SHA 通过、`1,027` 回执 `0` 缺失、`mean=-3900.0`（`2.438s`） | `preflight/pos-smoke-2.log`、`preflight/pos-smoke.json` |
| **R3 预检负例矩阵 (11/11 PASS)** | 副本篡改与路径护栏：`sha-mismatch`、`receipt-rejected`、`wrong-slot-identity`、`wrong-receipt-seq`、`duplicate-selection`、`missing-applied-pass`、`selected-capabilities-mismatch`、`write-to-input`、`cases-write-to-input`、`smoke-mode-on-formal`、`same-output-and-cases` | **全部 1** | **11/11 均非零拒绝且对应只读输入文件 SHA-256 保持不变** | `preflight/*.log`、`preflight/r3-preflight-summary.json` |
| **R3 临时文件碰撞与硬链接专项 (`PASS`)** | 独占目录重跑 `temporary-output-collisions.py`（Case A 预建 `.temp-alias.json.tmp` 硬链接；Case B `--output-json .tmp-collision.json.tmp --cases-json tmp-collision.json`）及 `hardlink-input.py`（直接硬链接到 `decisions.jsonl`） | **0 / 0**（硬链接用例脚本内期望退出码 **1**、实测 **1**） | Case A 退出 `0` 且 `decisions.jsonl` 哈希 `adaadb16...` 不变；Case B 退出 `0` 且双 JSON 均存在并通过结构解析（`m3-09-r3` + `cases=2`）；直接硬链接被拒 `exit=1`（`output_path_conflict`）且输入哈希不变 | `logs/01b-collisions.log`、`logs/01c-hardlink.log`、`collisions/temporary-output-collisions.json`、`hardlink/hardlink-input.log` |
| **R3 Stage D 正式千局诊断** | `diagnose_bc_paired_eval.py --run-dir .../formal-run-pairs-125 --verify-sha256 --preregistration-json ... --preregistration-erratum-json ... --heartbeat-seconds 30` | **0** | `4,003` 文件 SHA 全过；`125/125` 组、`1,000/1,000` 局、`74,056` 回执、`1,000` `.save` 无损解码、`0` 缺失/错；`mean=-720.8`, `ci95=[-2243.25, 801.65]`, `p=0.3505`, `div_rot=451/500`, `cand_strict_err=181/6606`；含 3 次 30s 心跳（`177.906s`） | `logs/02-formal-diag-r3.log`、`formal/formal-bc-diagnostics-r3.json` |
| **R3 审计交叉复核与 `D-2-02/03` 定向断言** | 独占目录执行 `audit-review-r3.py` 及定向脚本 `03b-directed-d202-d203.log` | **0** | `manifest_files=4003`、`pairs=125`、`rounds=1000`、`accepted=74056`、`mean=-720.8`、`visible_count_over_four=0`、`missing_fixed_meld=0`、`same_pre_action_event_prefix=451/451`；`pair-0111 r0` 计入 `Riichi` 且不计入 `Pass`、`added_kan_only` 未选均 `Discard`、`degenerate_boundary` 标注完整 | `logs/03-audit-crosscheck-r3.log`、`logs/03b-directed-d202-d203.log`、`audit-check/targeted-formal-audit.json` |

### 7.2 仓库交付物与外置封存哈希

- **仓库严格限定的三项交付文件**（未提交/未推送，不含大数据、权重或原始日志）：
  - [tools/ai-training/diagnose_bc_paired_eval.py](../tools/ai-training/diagnose_bc_paired_eval.py)
  - [doc/M3-09_L1_BC_TYPICAL_CASES.json](M3-09_L1_BC_TYPICAL_CASES.json)
  - [doc/M3-09_L1_BC_DIAGNOSTIC_REPORT.md](M3-09_L1_BC_DIAGNOSTIC_REPORT.md)
- **外置 R3 证据哈希清单**：`E:/agent-space/thread_20261207_144255_5bb6/m3-bc-diag-evidence-r3/logs/r3-evidence-sha256.txt`。
- **`NOT_RUN` 声明**：C#/.NET 源码改动与重新构建、L1 PPO 训练执行、新隔离种子千局复评、L2/L3 千术、Unity Editor / Windows Player / Android 构建与真机验收及 V5 G2 验收均 **`NOT_RUN`**。
