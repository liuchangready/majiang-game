# M3-07 · M3-06 正式 L1 BC 模型（`mahjong-l1-bc-1m-v1`）千局无千术牌力评估报告（R3 返修版）

日期：2026-12-07（R1 原跑 2026-12-06；R2 返修 2026-12-07；R3 返修 2026-12-07）

结论：
1. **工程链路、完整网格与逐局权威对账：`PASS`**（冻结原件 `125/125` 组、`1,000/1,000` 局全完成，`0` 失败、`0` 超时、`0` 未运行、`0` 部分组；`1,000/1,000` 局通过 136 牌守恒、100,000 点含立直棒守恒、千术 0 开支、终态标记 `terminal=true` 与 `74,056` 条已应用回执深度对账；候选席 `9,220/9,220` 次模型前向全部被权威采纳、`0` 回退/`0` 软超时/`0` 权威超时；`4,003` 个运行文件及 R3 严格复算全部零误差）。终态不可变的主动拒绝保护由独立单元测试 `Mahjong.TableRuntime.Tests`（`587/587` 及终局定向 `2/2`）证实。
2. **M3 正式无千术牌力门槛（vs `baseline-basic`）：`FAIL`（未达标）**。在预登记冻结条件下（`125` 组 × `8` 局 = `1,000` 局、隔离评估主种子 `2026120601` [`0x0000000078C42599`]、四席 `octopus` 轮换、`--disable-ai-cheats`），候选 `onnx-cpu` 对照 `baseline-basic` 的按组配对净分差点估计为 **`-720.8` 点/组**（`-180.2` 点/局），样本标准差 `8,599.83` 点/组，双侧 95% 配对 Student-t 置信区间为 **`[-2,243.25, +801.65]` 点/组**（`t(124) = -0.9371`，双侧 `p = 0.3505`），未达到预登记最低有意义净分差 **`+1,000` 点/组**，且置信区间下界 **`<= 0`**。依据预登记处置条款，**保持原预登记 SHA、原跑产物、阈值与统计不变，不删组、不重选种子，如实定性牌力未达标，保留 `baseline-basic` 作为当前基线**（该结果符合 M3-06 为纯 Basic 行为克隆 `87.35%` 留出集准确率、尚未进行无千术 PPO 强化微调的技术预期）。

> **范围声明**：本报告覆盖本地 `.NET` (`CheatAiBatchRunner --run-pairs`) 下 M3-06 正式 L1 BC 模型的无千术千局牌力评估、预检与 R2/R3 证据复核返修。**Unity Editor / Windows Standalone Player 实包集成与性能、Android 构建与真机验收、无千术 PPO 微调及训练模型修改、L2/L3 千术、V5 G2 与发布上线均不在本任务范围内（`NOT_RUN`），本报告不宣称上述未执行项通过。**

---

## 0. R1 与 R2 独立复核缺陷修复映射

R1 原件（`E:/agent-space/thread_20261206_212835_bc78/m3-bc-eval-evidence/`）及 R2 证据（`E:/agent-space/thread_20261206_212835_bc78/m3-bc-eval-evidence-r2/`）全程保留未改动；R3 修复产物、5 项采集正负例及 2+12 项复算验证均位于独占目录 `E:/agent-space/thread_20261206_212835_bc78/m3-bc-eval-evidence-r3/`（本机封存路径），未重跑 1,000 局正式牌局，亦未修改任何 C# 规则或生产代码。

### 0.1 R2 独立复核新增/遗留缺陷修复映射（`D-2-01` / `D-2-02` / `D-2-03`）

| 缺陷 ID / 级别 | 问题位置与根因 | R3 批量修复内容 | 验证命令、分母、外层退出码与 R3 证据（本机封存路径） |
|---|---|---|---|
| **`[D-2-01]` MAJOR** *(R1 `D-1-01` 遗留)* | ① `verify_paired_eval_r2.py` 在正式运行声明了 `preregistrationSha256`/`Path` 但省略 `--preregistration-json` 时仍判 `evidenceValid=True, exit=0`；② `verify_sha256_manifest` 对空清单返回 `checkedFiles=0, exit=0`，未拒绝重复路径或漏索引文件；③ 证据无效分支仍输出 `PREREG_STRENGTH_VERDICT=FAIL` | 新建 `m3-bc-eval-evidence-r3/reconciliation/verify_paired_eval_r3.py`：① 当 `executionConfig` 存在预登记绑定声明时，省略 `--preregistration-json` 立即判 `prereg_binding_error` 并 `exit=1`（同时保留无绑定烟测 `smoke-run-pairs-2` 的合法复算入口）；② `verify_sha256_manifest` 强制拒绝空 `sha256.txt`、规范化路径重复条目（如 `./paired-plan.json`）、路径越界、缺少三大核心文件（`paired-plan.json` / `paired-rounds.jsonl` / `decisions.jsonl`）及磁盘漏索引文件；③ `evidence_valid=False` 时 `playing_strength_verdict` 固定输出 **`NOT_EVALUATED`**（不与真实 `FAIL` 混淆），并在 §3.2 附可复制命令与边界 | 1. 正式 1,000 局+勘误+冻结文件+洗牌隔离：`exit=0`, `checkedFiles=4003`, `evidenceValid=True`, `playingStrengthVerdict=FAIL`, `overlap=0`（`logs/03-formal-verify-r3.log`）<br>2. 原烟测 16 局（无绑定入口）：`exit=0`, `checkedFiles=67`, `evidenceValid=True`（`logs/02-smoke-verify-r3.log`）<br>3. `12 / 12` 负例全 `exit=1`（`evidenceValid=False`，涉预登记均 `NOT_EVALUATED`）：含原 `7` 项 + 新增 `formal-omit-prereg`、`empty-sha-manifest`、`omit-core-sha-entry`、`duplicate-sha-entry`、`unindexed-disk-file`（`logs/04-verifier-negative-matrix-r3.log`） |
| **`[D-2-02]` MAJOR** *(R1 `D-1-03` 遗留)* | R2 `run-captured.ps1` 在 `$ErrorActionPreference="Stop"` 下调用 `Write-Error` 导致 `exit 124`/`125` 提前抛异常退出 `1`；等待切片按 `SampleIntervalSeconds` 导致 1s 超时 5.5s 才触发；超时后无参数 `WaitForExit()`；`Process.Start()` 失败无 `first-failure.txt` 与结束元数据 | 新建 `m3-bc-eval-evidence-r3/run-captured-r3.ps1`：① 用 `[Console]::Error.WriteLine` 替代 `Write-Error`，保证精确返回 `124`（超时）、`125`（空码）、`127`（启动失败）及原样透传非零子进程码；② 从 `Process.Start()` 后单独计时 `childStopwatch`，按 `min(SampleIntervalSeconds, remainingMs)` 等待剩余时限，仅在已启动且由 `.Handle` 确认未退出时 `Kill()`，随后 `WaitForExit(2000)` + 有界异步流排空；③ `try/catch` 捕获启动失败并写入 `first-failure.txt`、`start_failed=True`、`child_elapsed_s=0` 及结束时间戳 | `run_r3_launcher_suite.ps1` 由独立 Windows PowerShell 5.1 子进程执行 `5 / 5` 通过（`logs/01-launcher-suite-r3.log`）：<br>1. `launcher3-pos` (`dotnet --info`): `outer_exit=0`, `child_elapsed_s=0.267`<br>2. `launcher3-neg-missing-dll`: `outer_exit=-2147450751`, `first-failure.txt` 已落盘<br>3. `launcher3-neg-null-exit` (`-SimulateNullExitGuardTest`): `outer_exit=125`, `child_exit_code=<NULL>`<br>4. `launcher3-neg-timeout-1s` (`-TimeoutSeconds 1 -SampleIntervalSeconds 4`): **`outer_exit=124`**, **`child_elapsed_s=1.043s`（早于 4s 采样）**<br>5. `launcher3-neg-missing-exe`: **`outer_exit=127`**, `start_failed=True`, `first-failure.txt` 已落盘 |
| **`[D-2-03]` MINOR** *(R2 更新报告后出现)* | R1 `m3-bc-eval-evidence/logs/final-evidence-sha256.txt`（`27` 项）最后一项直接指向可编辑的工作树报告 `doc/M3-07_L1_BC_PLAYING_STRENGTH_EVAL.md`，后续轮次更新报告后该项与 R1 SHA `5b935576...` 必然失配 | 不修改 R1/R2 历史索引与原件，不伪造历史副本；核查确认 `m3-bc-eval-evidence/` 与 `review-r1-f54ce19b/` 未另存 R1 报告副本；在 §7 明确对账：R1 `26` 个冻结运行/日志/预登记原件全匹配，第 `27` 项为可编辑工作树报告路径；R2 `18` 个 R2 产物全匹配，第 `19` 项同为可编辑工作树报告路径；并列明 R1 / R2 / R3 三轮报告各自独立 SHA-256 与 R3 `r3-evidence-sha256.txt` | R1 `26` 项原件 + 勘误 + R3 `r3-evidence-sha256.txt` 全量核对无误（见 §7） |

### 0.2 R1 独立复核历史缺陷修复映射（`D-1-01` / `D-1-02` / `D-1-03`）

- **`[D-1-01]`**：保留原预登记 SHA `ba67090c...` 与原跑产物不变，另存 R2 勘误 `m3_bc_eval_preregistration_erratum.v1.json` 披露 `master_seed_hex` 笔误（`0x00000000786CE829` → `0x0000000078C42599`）并澄清 1,000 点依据（1 根立直棒 / 每局起始分 `1%`），并已在 R3 `verify_paired_eval_r3.py` 补全省略预登记及空/缺/重/漏 SHA 清单校验。
- **`[D-1-02]`（R2 已关闭，R3 复跑保持）**：在复算脚本中强校验 `74,056` 条已应用回执的 `receiptStatus=="Applied"`、`replayed==False`、每局 `requestId` 唯一、选中与提交一致、`0 <= stateVersion < after <= round.stateVersion`、`eventSeq` 严格递增、`model` 归属候选目标席及每局 `totalDecisions`/`ordinarySelectedCount` 一致；终局拒绝动作与二次结算另由 `Mahjong.TableRuntime.Tests` 证实。
- **`[D-1-03]`**：保留 R1 `05-formal-run-meta.txt`（`exit_code=` 为空）原样，明确历史 runner（PID `26500`）子进程原始退出码**未采集**，与外层封装 `0` 及产物推定完成分列；补齐全部 4 项自检实测记录；仓库链接统一为相对路径；并在 R3 彻底修复采集脚本退出码透传与超时控制。

---

## 1. 基线核对、工作树隔离与只读输入身份

| 核对项 | 实测结果 |
|---|---|
| 指定基线与分支 | `refs/heads/ai_dev`（派发前核对 `d2b33b701f52f1b1a15d94f49a0a8db30b663402`） |
| 隔离任务工作树 / 分支 | `E:/agent-space/thread_20261206_212835_bc78/worktree` / `mesh/task/thread_20261206_212835_bc78` |
| 实际 HEAD（全程未执行 commit/push/merge/deploy） | `d2b33b701f52f1b1a15d94f49a0a8db30b663402`（工作树内仅新增本报告，未修改任何源码与配置） |
| 主工作区 `D:/majiang`（只读未触动） | `chore/cleanup-step1-20261110@70f0ddc0c39cfad00df2cc9f1c0117e0a5d9b9c6`（保留既改 [LONG_VALIDATION_TASK_TEMPLATE.md](LONG_VALIDATION_TASK_TEMPLATE.md)、[dotnet/Directory.Build.props](../dotnet/Directory.Build.props) 及未跟踪 `.agent_bridge/`、`default.json`） |
| 本机封存证据目录 | R1：`E:/agent-space/thread_20261206_212835_bc78/m3-bc-eval-evidence/`（只读）；R2：`.../m3-bc-eval-evidence-r2/`（只读）；R3：`.../m3-bc-eval-evidence-r3/` |
| 运行工具链与主机环境 | Windows 10.0.19045 X64、16 逻辑处理器、15.73 GiB RAM、`.NET SDK 8.0.426`（Runtime `8.0.32`、`Microsoft.ML.OnnxRuntime 1.24.4` `CPUExecutionProvider`）、Python `3.11.18`（`-B` 只读复用本机封存 `E:/agent-space/thread_20261204_103842_4dee/scratch-py/venv/Scripts/python.exe`）；无 Unity/Android 共享锁占用 |

### 只读输入与关联样本身份校验（100% 匹配）

正式模型输入目录：`E:/agent-space/thread_20261205_163815_d989/l1bc-1m-r3/exported-onnx/`（本机封存只读输入，来源见 [M3-06_L1_BC_1M_PRODUCTION_REPORT.md](M3-06_L1_BC_1M_PRODUCTION_REPORT.md)）。

| 输入项 | 路径（仓库相对路径 / 本机封存路径） | 大小 (B) | 实测 SHA-256（与期望对照） |
|---|---|---:|---|
| 正式 ONNX 模型 | 本机封存 `E:/agent-space/thread_20261205_163815_d989/l1bc-1m-r3/exported-onnx/mahjong_l1_bc_v1.onnx` | `1,368,262` | `1fa193e791bbb7203b68dd211460beb065b5aff9921a305446f0d15440e865f4`（匹配） |
| 模型清单 | 本机封存 `E:/agent-space/thread_20261205_163815_d989/l1bc-1m-r3/exported-onnx/model_manifest.v1.json` | `16,781` | `a89a54d5b9ad88be0d4ec8aa8fe107434727a9d2b8d7fe560791b8cf2dab2c5d`（匹配） |
| PyTorch 参考输出 | 本机封存 `E:/agent-space/thread_20261205_163815_d989/l1bc-1m-r3/exported-onnx/reference_outputs.v1.json` | `66,289` | `8e9e6d9fcc7572d6934bc405fdd4b9de8f00b36a3d79f1166934a79637886ee6`（匹配） |
| 导出目录校验清单 | 本机封存 `E:/agent-space/thread_20261205_163815_d989/l1bc-1m-r3/exported-onnx/sha256.txt` | `269` | `fb4c8ae1ba1d94334c8ccaadcb0c7a70585907ef3a1a95a1d60b6e1f44f92863`（匹配） |
| 冻结张量合同清单 | [tests/ai-tensor-contract-v1/manifest.v1.json](../tests/ai-tensor-contract-v1/manifest.v1.json) | `37,246` | `3b36bb2a5e12beb61893dab118855f0e7315f1d186739ef486516f4a7fdce0a1`（清单字段匹配） |
| 清单引用固定样本 | [tests/ai-tensor-contract-v1/samples.v1.json](../tests/ai-tensor-contract-v1/samples.v1.json) | `562,774` | `dbbc53e78cadacf97f232b2fb69eb5bc390ac3a3f250de9fff4a72a43d4f4133`（`contract.samples_sha256` 匹配） |
| 上游训练 Checkpoint | 本机封存 `E:/agent-space/thread_20261205_163815_d989/l1bc-1m-r2/train-stage2/checkpoint_step_012500.pt` | `8,037,614` | `5c89cbe091066107636777ece44e8899748578db79c05b8b685f6dcdb52739cd`（`source_checkpoint.sha256` 匹配） |
| 上游训练数据集清单 | 本机封存 `E:/agent-space/thread_20261205_163815_d989/l1bc-1m-r2/datasets/basic-l1-1m-v1/dataset_manifest.json` | `1,542,601` | `e7e686f5e437731458a97f0a0b58820c065255d1786a0358f9ac70fb4e5cc611`（`dataset_manifest_sha256` 匹配） |

---

## 2. 预检：Release 构建、4 项自检、固定样本 ORT 对齐、终态保护单测与 2 组烟测

| 检查项 | 实际命令概要（工作目录 `worktree`） | 执行时点 | 退出码 | 实测结果与计数 | 原始日志（本机封存路径） |
|---|---|---|---:|---|---|
| Release 构建 | `dotnet build dotnet/tools/CheatAiBatchRunner/CheatAiBatchRunner.csproj -c Release --nologo` | R1 (2026-12-06) | **0** | `0 warnings, 0 errors`；`CheatAiBatchRunner.dll` SHA `76044858e53c68c38e89cb0046230cf039ab7ca50254cab0dd3cf92377511dcf` | `m3-bc-eval-evidence/logs/01-build-release.log` |
| 自检 1：配对统计 | `CheatAiBatchRunner.dll --self-test-paired-statistics` | R1 (12-06) & R2 (12-07) | **0 / 0** | `PASS paired evidence tool fixtures`（`df1/3/10`、异常腿/守恒拒绝、洗牌与座位种子隔离） | R1 `.../02-self-test-paired-statistics.log`；R2 `.../logs/self-test-paired-statistics/child.stdout.log` |
| 自检 2：参考 Schema | `CheatAiBatchRunner.dll --self-test-model-reference-schema` | R1 (12-06) & R2 (12-07) | **0 / 0** | `PASS model-reference schema self-test`（`valid=1` + 6 项负例） | R1 `.../02-self-test-model-reference-schema.log`；R2 `.../logs/self-test-model-reference-schema/child.stdout.log` |
| 自检 3：ONNX 配对 | `CheatAiBatchRunner.dll --self-test-onnx-paired` | R1 (12-06) & R2 (12-07) | **0 / 0** | `PASS onnx paired self-test`（开局前负例、输出保护、故障回退、软超时丢弃、20s 默认、守恒、释放） | R1 `.../02-self-test-onnx-paired.log`；R2 `.../logs/self-test-onnx-paired/child.stdout.log` |
| 自检 4：导出协调器 | `CheatAiBatchRunner.dll --self-test-export-coordinator` | R2 (2026-12-07) | **0** | `PASS export coordinator self-test: slowHeadWaits=7 workerDrain=3/3 consumerDrain=3/3 cancelDrain=2/2` | R2 `.../logs/self-test-export-coordinator/child.stdout.log` |
| 正式模型 ORT 预检 | `CheatAiBatchRunner.dll --preflight-onnx --output .../preflight-onnx --model-dir .../exported-onnx --samples-path tests/ai-tensor-contract-v1/samples.v1.json --iterations 100` | R1 (2026-12-06) | **0** | `M205_ONNX_PREFLIGHT_PASS`：`maxDiff=9.155E-005`（`<= 1e-4`），`12` 有效 + `2` 边界、`PAIR-01` 逐位一致；`coldMs=81.715`，前向 P50/P95/P99=`0.444/0.624/1.136 ms`，E2E P50/P95/P99=`0.856/2.024/2.255 ms`（`1632.0 B/call`） | `m3-bc-eval-evidence/logs/03-preflight-onnx.log`、`preflight-onnx/onnx-preflight-summary.json` |
| 2 组已知烟测配对 | `CheatAiBatchRunner.dll --run-pairs 2 --seed 20261204 ... --disable-ai-cheats`（参考 [M3-03_L1_BC_PAIRED_SMOKE.md](M3-03_L1_BC_PAIRED_SMOKE.md)） | R1 (2026-12-06)，R3 复算 (12-07) | **0 / 0** | `2/2` 组、`16/16` 局完成（`52,910 ms`），`candidateModelAccepted=123/123`（`0` 回退/`0` 超时）、`controlSchedulerRequests=0`；R3 复算 `67` 文件 SHA、`1,027` 条已应用回执与统计 `mean=-3900.0, 95% CI=[-53454.20, 45654.20]` 零误差（不作牌力依据） | `m3-bc-eval-evidence/logs/04-smoke-run-pairs-2.log`；R3 `m3-bc-eval-evidence-r3/reconciliation/smoke-verify-r3.json` |
| 终态不可变单元测试 | `Mahjong.TableRuntime.Tests.dll` Release 全量 + 定向（[N1bCheatExecutionTests.cs](../dotnet/tests/Mahjong.TableRuntime.Tests/N1bCheatExecutionTests.cs)、[N2HostSettlementTests.cs](../dotnet/tests/Mahjong.TableRuntime.Tests/N2HostSettlementTests.cs)） | R2 (2026-12-07) | **0 / 0** | 全量 **`587 / 587` PASS**（`0` failed, `0` skipped）；定向 **`2 / 2` PASS**（`terminal_round_rejects_every_cheat_command_without_version_step` 与 `TerminalRoundRejectsASecondSettlementWithoutChangingScores` 证实终局后拒绝后续指令且拒绝二次结算） | R2 `m3-bc-eval-evidence-r2/logs/05-tableruntime-full.log`、`05-tableruntime-terminal-focused.log` |

---

## 3. 正式评估预登记、勘误披露、隔离检查与复算验证入口

在正式 125 组评估启动前（冻结时间 `2026-12-06T13:35:56Z` / `2026-12-06T21:35:56+08:00`），封存预登记原件 `m3-bc-eval-evidence/preregistration/m3_bc_eval_preregistration.v1.json`（SHA-256 `ba67090cd8271cab2d91cb60aadf17a9a263fd43cc89392dc7c91755028c2477`，保留只读不变），并通过 `--preregistration-path` 与 `--preregistration-sha256` 绑定到正式跑批配置。

### 3.1 R2 勘误披露（保持原预登记 SHA 与冻结值不变）

针对 R1 独立复核指出的笔误，R2 于 `2026-12-07` 封存勘误 `m3-bc-eval-evidence-r2/preregistration/m3_bc_eval_preregistration_erratum.v1.json`（本机封存路径，SHA-256 `3de6eeaed39484edaabb1af608d5d990711da2cae91c33e0eb6cac9e4ece2919`，显式关联原 SHA `ba67090c...`）：

1. **`design.master_seed_hex` 笔误澄清**：原预登记 JSON 将十进制 `2026120601` 错写为十六进制 `0x00000000786CE829`；正确十六进制为 **`0x0000000078C42599`**（`2026120601 = 0x78C42599`），与实际 CLI 参数 `--seed 2026120601` 及正式产物 `paired-plan.json` 中 `executionConfig.masterSeed: "0x0000000078C42599"`（`masterSeedDecimal: 2026120601`）完全一致。
2. **阈值依据表述澄清**：日麻最小点棒计分单位为 `100` 点（非 `1,000` 点）；预登记的 `+1,000` 点/组（`+250` 点/局）对应每 4 局配对组 **1 根立直棒（`1,000` 点）**，即每局 25,000 起始点的 **`1%`**（或 4 局东风战 `+1,000` 点）的实质净分差门槛，数值阈值 `+1,000` 点/组保持不变。

### 3.2 冻结参数、洗牌隔离检查与可复制 R3 复算命令

- **冻结配置**：候选 `--candidate-profile onnx-cpu`（`mahjong-l1-bc-1m-v1`，`intra/inter-op=1`）vs 对照 `--control-profile baseline-basic`，三席固定对手 `--opponent-profile baseline-basic`，全四席角色 `octopus,octopus,octopus,octopus`，统一规则 `--ruleset-version 1`，强制 `--disable-ai-cheats`，每组四席轮换（`targetSeat = 0..3`），同轮换内候选与对照共享 `shuffleSeed`、隔离座位策略流（见 [PairedRunPlan.cs](../dotnet/tools/CheatAiBatchRunner/PairedRunPlan.cs)）。
- **实际洗牌种子隔离检查（`verify_paired_eval_r3.py` 实测通过）**：
  - 正式评估 `500` 个独立洗牌种子（主种子 `2026120601` / `0x0000000078C42599`）vs M3-06 百万训练集 `14,000` 个 base group 派生洗牌种子 vs 烟测 `8` 个轮换洗牌种子：**交集均为 `0`（`overlap_count = 0`）**。
- **样本量、统计单位与置信区间算法**：`125` 组 × `8` 局 = `1,000` 局；**以配对组为统计单位**（`N = 125, df = 124`），每组观测值 $D_i = \sum_{r=0}^{3} \text{CandidateFinalScore}_{i,r} - \sum_{r=0}^{3} \text{ControlFinalScore}_{i,r}$；双侧 95% 配对 Student-$t$ 置信区间 $\bar{D} \pm t_{0.975, df=N-1} \cdot \frac{s}{\sqrt{N}}$（`ddof=1`；`PairedStatistics` 在 $df>30$ 用 Cornish-Fisher 近似，R3 独立脚本用不完全 Beta 反演求精确 $t_{0.975,124} = 1.979280117$）。
- **R3 独立复算可复制命令与完整边界**（参照 [CHARACTER_AI_DESIGN_AND_PLAN.md](CHARACTER_AI_DESIGN_AND_PLAN.md) §5.1 与 [LONG_VALIDATION_TASK_TEMPLATE.md](LONG_VALIDATION_TASK_TEMPLATE.md)）：

```powershell
E:\agent-space\thread_20261204_103842_4dee\scratch-py\venv\Scripts\python.exe -B `
  E:\agent-space\thread_20261206_212835_bc78\m3-bc-eval-evidence-r3\reconciliation\verify_paired_eval_r3.py `
  --run-dir E:\agent-space\thread_20261206_212835_bc78\m3-bc-eval-evidence\formal-run-pairs-125 `
  --output-json E:\agent-space\thread_20261206_212835_bc78\m3-bc-eval-evidence-r3\reconciliation\formal-verify-r3.json `
  --preregistration-json E:\agent-space\thread_20261206_212835_bc78\m3-bc-eval-evidence\preregistration\m3_bc_eval_preregistration.v1.json `
  --preregistration-erratum-json E:\agent-space\thread_20261206_212835_bc78\m3-bc-eval-evidence-r2\preregistration\m3_bc_eval_preregistration_erratum.v1.json `
  --repo-root . `
  --verify-frozen-files `
  --train-dataset-manifest E:\agent-space\thread_20261205_163815_d989\l1bc-1m-r2\datasets\basic-l1-1m-v1\dataset_manifest.json `
  --smoke-run-dir E:\agent-space\thread_20261206_212835_bc78\m3-bc-eval-evidence\smoke-run-pairs-2
```

- **边界与判定规则**：
  - 当 `executionConfig` 存在预登记绑定字段时，必须传入并匹配 `--preregistration-json`（仅无绑定的已知烟测入口允许省略预登记参数）；
  - `sha256.txt` 拒绝空索引、重复规范化路径、路径越界、缺少三大核心文件（`paired-plan.json`、`paired-rounds.jsonl`、`decisions.jsonl`）或磁盘存在未索引文件；
  - 任意 SHA、不变量、回执、统计、洗牌隔离或预登记绑定校验失败时，`evidence_valid = False`、脚本退出码为 `1`，若存在预登记字段则 `playing_strength_verdict` 固定为 **`NOT_EVALUATED`**；
  - 仅当 `evidence_valid = True` 且绑定完整有效时退出 `0`，并按点估计 $\ge +1,000$ 且 95% 置信区间下界 $> 0$ 独立判定 **`PASS` / `FAIL`**。

---

## 4. 正式 125 组 × 8 局 = 1,000 局执行、运行窗口与逐局对账

### 4.1 执行命令、运行时段、退出码口径与资源占用

执行命令（工作目录 `worktree`，原执行脚本为本机封存 `m3-bc-eval-evidence/run-formal-125.ps1`）：

```powershell
D:\game_dev_tools\dotnet\dotnet.exe exec dotnet\tools\CheatAiBatchRunner\bin\Release\net8.0\CheatAiBatchRunner.dll `
  --run-pairs 125 --seed 2026120601 `
  --candidate-profile onnx-cpu --control-profile baseline-basic --opponent-profile baseline-basic `
  --character-ids octopus,octopus,octopus,octopus --ruleset-version 1 --disable-ai-cheats `
  --model-manifest E:\agent-space\thread_20261205_163815_d989\l1bc-1m-r3\exported-onnx\model_manifest.v1.json `
  --contract-manifest tests\ai-tensor-contract-v1\manifest.v1.json `
  --onnx-intra-op-threads 1 --onnx-inter-op-threads 1 `
  --round-timeout-seconds 60 --overall-timeout-minutes 120 `
  --preregistration-path E:\agent-space\thread_20261206_212835_bc78\m3-bc-eval-evidence\preregistration\m3_bc_eval_preregistration.v1.json `
  --preregistration-sha256 ba67090cd8271cab2d91cb60aadf17a9a263fd43cc89392dc7c91755028c2477 `
  --output E:\agent-space\thread_20261206_212835_bc78\m3-bc-eval-evidence\formal-run-pairs-125
```

- **运行时段**：`2026-12-06 21:39:15+08:00`（`13:39:15Z`）至 `2026-12-06 22:49:21+08:00`（`14:49:21Z`）。封装总墙钟 `4,205.35 s`（`1h 10m 06s`），`CheatAiBatchRunner` 内部 `totalWallClockMilliseconds = 4,178,621 ms`（`1h 09m 38.62s`）。
- **退出码与完成状态区分（`D-1-03` / `D-2-02` 口径）**：
  - **历史 runner 子进程（PID `26500`）原始退出码**：**未采集**（R1 `run-formal-125.ps1` 在 `Start-Process` 退出后未预先引用 `.Handle`，导致 `m3-bc-eval-evidence/logs/05-formal-run-meta.txt` 中 `exit_code=` 为空；原日志保持未改动）。
  - **历史外层封装进程退出码**：`0`（`task-101` 记录 `Command exited with code 0`）。
  - **由封存产物推定的运行完成状态**：`05-formal-run-pairs-125.stdout.log` 末行完整打印 `paired_run_done ... completePairs=125 failedPairs=0 timeoutPairs=0 notRunPairs=0 partialPairs=0 completeRounds=1000 reconciliationPassed=True`，`stderr` `0` 字节，`sha256.txt` `4,003` 个文件与 R3 严格复算 `0` 失配。
  - **R3 通用采集脚本修复与五项独立外层验证（`m3-bc-eval-evidence-r3/run-captured-r3.ps1`）**：修复了 R2 `run-captured.ps1`（因 `Write-Error` 抛终止异常导致 `124/125` 错退 `1`、按采样间隔等待及启动失败缺失收尾的问题；R2 旧脚本及 `01-launcher-checks.log` 原样保留）。R3 由独立 Windows PowerShell 5.1 进程（`powershell.exe -NoProfile -ExecutionPolicy Bypass -Command "& ...; exit $LASTEXITCODE"`）实测 5 项短跑全部按真实约定退出（`m3-bc-eval-evidence-r3/logs/01-launcher-suite-r3.log`）：
    1. `launcher3-pos`（`dotnet --info`）：`outer_exit = 0`，`child_exit_code = 0`，`child_elapsed_s = 0.267`；
    2. `launcher3-neg-missing-dll`（`dotnet exec E:\missing-r3-negative-test.dll`）：`outer_exit = -2147450751`，`child_exit_code = -2147450751`，`first-failure.txt` 记录 `child_nonzero_exit=-2147450751`；
    3. `launcher3-neg-null-exit`（`dotnet --info` + `-SimulateNullExitGuardTest`）：`outer_exit = 125`，`child_exit_code = <NULL>`，`first-failure.txt` 记录 `child_exit_code_uncaptured`；
    4. `launcher3-neg-timeout-1s`（`Start-Sleep -Seconds 20` + `-TimeoutSeconds 1 -SampleIntervalSeconds 4`）：`outer_exit = 124`，`timed_out = True`，`child_elapsed_s = 1.043`（`1` 秒超时早于 `4` 秒采样，不计主进程启动），`first-failure.txt` 记录 `child_timed_out`；
    5. `launcher3-neg-missing-exe`（`E:\nonexistent-exe-r3.exe`）：`outer_exit = 127`，`start_failed = True`，`child_exit_code = <START_FAILED>`，`child_elapsed_s = 0`，`first-failure.txt` 记录 `process_start_failed`。
- **同机 Windows 性能采样**（30s 间隔共 `134` 次，本机封存 `m3-bc-eval-evidence/logs/05-resource-sampling.csv`）：整机 CPU `14.0% – 100.0%`（均值 `62.6%`）、可用 RAM `165.4 – 6,915.0 MB`（均值 `3,497.2 MB`）；本单 `dotnet.exe`（PID `26500`）工作集 `41.9 – 97.7 MB`（均值 `62.5 MB`）、峰值私有内存 `56.2 MB`、累计进程 CPU `984.72 s`；单局耗时候选 P50/P95/Max = `4.35 / 7.84 / 15.27 s`，对照 `3.98 / 7.30 / 11.13 s`（0 超时）。

### 4.2 网格完成度、逐局对账与模型采纳汇总（R3 严格复算通过）

经 R3 `verify_paired_eval_r3.py` 对 `paired-plan.json`、`paired-rounds.jsonl`（`1,000` 行）、`decisions.jsonl`（`148,112` 行）及 `sha256.txt`（`4,003` 个文件）独立全量复算（`m3-bc-eval-evidence-r3/reconciliation/formal-verify-r3.json`，`exit=0`）：

| 核查项目 | 候选组 (`onnx-cpu`, 500 局) | 对照组 (`baseline-basic`, 500 局) | 合计 / 核对结果 |
|---|---:|---:|---|
| 组数分母（完成 / 失败 / 超时 / 未运行 / 部分） | — | — | **`125 / 0 / 0 / 0 / 0`** |
| 局数分母（完成 / 失败 / 超时 / 未运行） | `500 / 0 / 0 / 0` | `500 / 0 / 0 / 0` | **`1,000 / 0 / 0 / 0`** |
| 136 实体牌守恒（`wallAssigned=136`, `errors=[]`） | `500 / 500` PASS | `500 / 500` PASS | **`1,000 / 1,000` PASS** |
| 全桌点数 + 立直棒×1000 = `100,000` 守恒 | `500 / 500` PASS | `500 / 500` PASS | **`1,000 / 1,000` PASS** |
| 千术账本 0 开支（`balances=[120,120,120,120]`, `accepted=0`） | `500 / 500` PASS | `500 / 500` PASS | **`1,000 / 1,000` PASS**（`148,112` 行中 `0` 千术接受） |
| 逐局终态标记 & 已应用回执深度对账（`terminal=true`、`receiptStatus="Applied"`、`replayed=false`、每局 `requestId` 唯一、选中与提交一致、`stateVersion < after <= 局末版本`、`eventSeq` 严格递增、局决策总数对账） | `500 / 500` PASS | `500 / 500` PASS | **`1,000 / 1,000` PASS**（共核对 **`74,056`** 条已应用回执，`decisionErrors=0`；终局拒绝动作与二次结算保护另由 `Mahjong.TableRuntime.Tests` `587/587` 及定向 `2/2` 覆盖） |
| 同种子洗牌 & 四席独立策略种子流核对 | `500 / 500` PASS | `500 / 500` PASS | **`1,000 / 1,000` PASS**（`invariantErrors=0`） |
| 目标席普通决策窗口数 | `9,220` | `9,208` | 与 `behaviorAggregate` 完全一致 |
| 模型前向请求 / 成功 / 权威采纳 (`model-inference`) | **`9,220 / 9,220 / 9,220`** | `0 / 0 / 0`（全启发式 `9,208`） | 目标席 100% 模型采纳，对手席 `0` 模型绑定 |
| 推理拒绝 / 普通回退 / 软超时 / 后端错 / 编码失败 / 超时默认 | **`0 / 0 / 0 / 0 / 0 / 0`** | `0 / 0 / 0 / 0 / 0 / 0` | 正式运行零兜底；`sessionsCreated=1`, `sessionsDisposed=1` |
| SHA-256 清单、预登记（+勘误）绑定与复算一致性 | — | — | `4,003` 文件 `0` 失配（无重复/漏索引）；`statMismatches=0`, `preregErrors=0`, `shuffleErrors=0` |

---

## 5. 牌力统计结果与行为对照（`FAIL`：未达 M3 牌力门槛）

### 5.1 主指标（按组为统计单位，$N = 125, df = 124$）

| 统计量 | `CheatAiBatchRunner` 输出 (`paired-plan.json`) | 独立 Python R3 复算 (`formal-verify-r3.json`) | 预登记门槛与判定 |
|---|---:|---:|---|
| 净分差 $>0$ / $=0$ / $<0$ 组数 | — | `40 / 44 / 41`（合计 `125` 组） | 同盘面高一致率导致 `44` 组完全同分 |
| **点估计（均值净分差）** | **`-720.8` 点/组** | **`-720.8` 点/组**（`-180.2` 点/局） | 要求 $\ge +1,000$ 点/组 → **`FAIL`** |
| 样本标准差 / 标准误 | — | `SD = 8,599.83` / `SE = 769.19` | — |
| **双侧 95% Student-t 置信区间** | `[-2243.247485, +801.647485]` | **`[-2,243.25, +801.65]` 点/组**（精确 $t_{0.975,124}=1.979280$） | 要求下界 $> 0$ → **`FAIL`** |
| 双侧配对 $t$ 检验 | — | `t(124) = -0.9371`, `p = 0.3505` | 与 `baseline-basic` 无显著差异 |
| 最小 / 中位 / 最大单组净分差 | — | `-32,700` / `0` / `+25,600` | 无异常极值或计算溢出 |

### 5.2 逐局描述性行为对比（`500` 候选局 vs `500` 对照局，无千术）

| 行为 / 局末指标 | 候选 (`onnx-cpu`, 500 局) | 对照 (`baseline-basic`, 500 局) | 差值 (`cand - ctrl`) |
|---|---:|---:|---:|
| 单局平均终分 | `24,695.4` | `24,875.6` | `-180.2` |
| 顺位分布 `[1st, 2nd, 3rd, 4th]`（平均顺位） | `[113, 133, 134, 120]`（`2.522`） | `[117, 121, 142, 120]`（`2.530`） | `-0.008` |
| 和牌率（自摸 / 荣和） | `13.6%`（`68/500`: `12` 自摸 / `56` 荣和） | `14.4%`（`72/500`: `13` 自摸 / `59` 荣和） | `-0.8%` |
| 放铳率（荣和放铳） | `11.6%`（`58/500`） | `11.4%`（`57/500`） | `+0.2%` |
| 荒牌流局 | `39.4%`（`197/500`） | `38.4%`（`192/500`） | `+1.0%` |
| 立直执行 / 合法机会（率） | `125 / 125`（`100.0%`） | `130 / 130`（`100.0%`） | `0.0%` |
| 副露执行 / 合法机会（率） | `134 / 2,055`（`6.52%`） | `132 / 2,057`（`6.42%`） | `+0.10%` |
| 和牌执行 / 合法机会（率） | `68 / 68`（`100.0%`） | `72 / 72`（`100.0%`） | `0.0%` |

---

## 6. R3 定向负例矩阵（12 / 12 严格拒绝，均非零退出且涉预登记标 `NOT_EVALUATED`）

所有负例均在独占副本目录执行，确保原始证据零修改且全部在 `verify_paired_eval_r3.py` 以 `exit=1`、`evidenceValid=False` 拒绝（摘要：`E:/agent-space/thread_20261206_212835_bc78/m3-bc-eval-evidence-r3/negatives/negative-matrix-summary.json`，本机封存路径）：

| 负例编号 | 注入条件 | 退出码 | `evidenceValid` / 门禁状态 | 实测拒绝原因 |
|---|---|---:|---|---|
| `smoke-with-formal-prereg` | 16 局烟测绑定正式预登记+勘误 | **1** | `False` / `NOT_EVALUATED` | `ERROR[prereg_binding_error]: executionConfig.preregistrationSha256 is missing` |
| `unlinked-new-prereg` | 1,000 局正式运行绑定未关联新预登记 | **1** | `False` / `NOT_EVALUATED` | `ERROR[prereg_binding_error]: executionConfig.preregistrationSha256 mismatch` |
| `config-contradiction` | SHA/种子一致但 `control_profile` 改为 `random-cheat-basic` | **1** | `False` / `NOT_EVALUATED` | `ERROR[prereg_binding_error]: executionConfig.controlProfileId='baseline-basic' != preregistered 'random-cheat-basic'` |
| `missing-erratum-historical-sha` | 原预登记 `ba67090c...` 未传 `--preregistration-erratum-json` | **1** | `False` / `NOT_EVALUATED` | `ERROR[prereg_binding_error]: Historical preregistration design.master_seed_hex ... requires explicit --preregistration-erratum-json` |
| `formal-omit-prereg` *(R3 新增)* | 已声明预登记的正式运行省略 `--preregistration-json` | **1** | `False` / `NOT_EVALUATED` | `ERROR[prereg_binding_error]: Run executionConfig declares preregistration binding ..., so --preregistration-json is required` |
| `empty-sha-manifest` *(R3 新增)* | 烟测副本清空 `sha256.txt` | **1** | `False` / `None` | `ERROR[sha_error]: sha256.txt is empty (0 entries)` |
| `omit-core-sha-entry` *(R3 新增)* | 烟测副本从 `sha256.txt` 删去 `decisions.jsonl` 行 | **1** | `False` / `None` | `ERROR[sha_error]: Core run artifact missing from sha256.txt: decisions.jsonl` |
| `duplicate-sha-entry` *(R3 新增)* | 烟测副本追加 `./paired-plan.json` 重复索引行 | **1** | `False` / `None` | `ERROR[sha_error]: Duplicate sha256.txt entry for path: paired-plan.json` |
| `unindexed-disk-file` *(R3 新增)* | 烟测副本目录新增未写入 `sha256.txt` 的文件 | **1** | `False` / `None` | `ERROR[sha_error]: Unindexed files present on disk (1 total, e.g. extra-rogue.txt)` |
| `corrupt-receipt-version` | 烟测带正确 SHA 副本将已应用回执改为 `Rejected` + `after=-1` | **1** | `False` / `None` | `ERROR[decision_error]: Line 2: accepted row has receiptStatus='Rejected' != 'Applied'` |
| `duplicate-request-id` | 烟测带正确 SHA 副本同局重复 `requestId` | **1** | `False` / `None` | `ERROR[decision_error]: Line 4: duplicate requestId 'local-ai-1'` |
| `mismatched-selection-commit` | 烟测带正确 SHA 副本已接受行 `decisionSource` 改为 `fallback` | **1** | `False` / `None` | `ERROR[decision_error]: Line 2: accepted (optionId, source)=('Discard', 'fallback') != selected ('Discard', 'model')` |

---

## 7. 跨轮索引对账、本机封存证据与交接结论

### 7.1 R1 / R2 / R3 索引及报告版本对账（`D-2-03`）

- **R1 原索引 `m3-bc-eval-evidence/logs/final-evidence-sha256.txt`（`27` 项，保留未改动）**：其中 **`26` 项**不可变运行原件、日志与原预登记文件 SHA-256 全部与当前磁盘一致；第 `27` 项（`5b93557600a1e35a534664363914837fe50134bc9257eab73292efcf0d320e4e`）指向可编辑的工作树报告路径 `doc/M3-07_L1_BC_PLAYING_STRENGTH_EVAL.md`。核查确认 `m3-bc-eval-evidence/` 与 `review-r1-f54ce19b/` 未另存 R1 版报告副本（不重造历史原版），该工作树路径已随 R2/R3 返修更新。
- **R2 索引 `m3-bc-eval-evidence-r2/logs/r2-evidence-sha256.txt`（`19` 项，保留未改动）**：其中 **`18` 项** R2 封存产物 SHA-256 全部匹配；第 `19` 项（`32bddffd02ec7fa020d260c83c099c27347643cfa8f053afbdacb596489383ef`）同样指向可编辑工作树报告路径。
- **三轮报告 SHA-256 分列**：
  - R1 工作树报告 SHA-256：`5b93557600a1e35a534664363914837fe50134bc9257eab73292efcf0d320e4e`（历史记录）
  - R2 工作树报告 SHA-256：`32bddffd02ec7fa020d260c83c099c27347643cfa8f053afbdacb596489383ef`（历史记录）
  - R3 当前工作树报告 SHA-256：见本机封存 `E:/agent-space/thread_20261206_212835_bc78/m3-bc-eval-evidence-r3/logs/r3-evidence-sha256.txt` 末行。

### 7.2 本机封存证据路径与交接声明

- **R1 原跑封存目录**（本机封存路径，只读未改动）：`E:/agent-space/thread_20261206_212835_bc78/m3-bc-eval-evidence/`
- **R2 封存目录**（本机封存路径，只读未改动）：`E:/agent-space/thread_20261206_212835_bc78/m3-bc-eval-evidence-r2/`
- **R3 返修与复算封存目录**（本机封存路径，总索引 `logs/r3-evidence-sha256.txt`）：`E:/agent-space/thread_20261206_212835_bc78/m3-bc-eval-evidence-r3/`
  - R3 修正通用采集脚本与 5 项测试：`run-captured-r3.ps1`、`negatives/run_r3_launcher_suite.ps1`、`logs/01-launcher-suite-r3.log`、`negatives/launcher3-*/`
  - R3 严格复算脚本与正例输出：`reconciliation/verify_paired_eval_r3.py`、`reconciliation/formal-verify-r3.json`、`reconciliation/smoke-verify-r3.json`、`logs/02-smoke-verify-r3.log`、`logs/03-formal-verify-r3.log`
  - R3 12 项负例矩阵：`negatives/run_r3_verifier_negatives.py`、`negatives/negative-matrix-summary.json`、`logs/04-verifier-negative-matrix-r3.log`
- **未覆盖与另列项（`NOT_RUN`）**：Unity Editor / Windows Standalone Player 集成与性能、Android 构建与真机验收、无千术 PPO 微调及训练模型修改、L2/L3 千术、V5 G2 与发布上线均 `NOT_RUN`。
- **交接结论**：工作树保持 `d2b33b701f52f1b1a15d94f49a0a8db30b663402`，仅保留本报告未跟踪文件（未提交、未推送、未合并或部署）；依据 [CHARACTER_AI_DESIGN_AND_PLAN.md](CHARACTER_AI_DESIGN_AND_PLAN.md) §5.1，当前保留 `baseline-basic` 作为基线，后续须基于 M3-06 BC checkpoint 完成无千术 PPO 微调后再行千局复评。
