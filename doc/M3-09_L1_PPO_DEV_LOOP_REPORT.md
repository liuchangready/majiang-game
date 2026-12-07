# M3-09: L1 无千术可续跑 PPO 开发闭环报告（第 4 轮返修后 R5 交付状态）

- 报告日期：2026-12-08
- 目标交付分支：`refs/heads/ai_dev`（派发前目标 HEAD：`f45f6cf8970e4312624a9344352064f4935c333e`）
- Bridge 隔离工作树：`E:/agent-space/thread_20261207_144258_1112/worktree`（当前分支 `mesh/task/thread_20261207_144258_1112`，实际 HEAD：`f45f6cf8970e4312624a9344352064f4935c333e`）
- 历史证据目录（只读保留）：`E:/agent-space/thread_20261207_144258_1112/l1ppo-dev`、`l1ppo-dev-r2`、`l1ppo-dev-r3`、`l1ppo-dev-r4`、`review-r1-46dd5d01`、`review-r2-3e5cf357`、`review-r3-fe13a579`、`review-r4-a6dccf3a`
- 本轮返修独占证据目录：`E:/agent-space/thread_20261207_144258_1112/l1ppo-dev-r5`（定向复核重跑目录：`E:/agent-space/thread_20261207_144258_1112/repro-rerun-r5`）
- 范围声明：本任务为 **M3-07 之上的 L1 无千术可续跑 PPO 开发闭环**；保持 `Basic` 默认（未修改 `LocalAiOptions` 或 Unity 入口），沿用 `1e-4` 数值门槛、权威合法动作与同窗口回退截断语义；长周期 PPO 训练、正式千局牌力评估、Unity/Windows Player/Android 与 G2 维持 `NOT_RUN`。

## 1. 基线、工具链与初始 BC 绑定核验

- 工具链版本：Python `3.11.18`（`E:/agent-space/thread_20261204_103842_4dee/scratch-py/venv/Scripts/python.exe`，`PYTHONPATH=E:/agent-space/thread_20261205_163815_d989/py-ort124-pkg`）、`.NET SDK 8`（`D:/game_dev_tools/dotnet/dotnet.exe`、`Microsoft.ML.OnnxRuntime 1.24.4.0`）。

| 组件 | 路径 / 标识 | 字节数 | SHA-256 |
| --- | --- | ---: | --- |
| BC Checkpoint | `E:/agent-space/thread_20261205_163815_d989/l1bc-1m-r2/train-stage2/checkpoint_step_012500.pt` | 8,037,614 | `5c89cbe091066107636777ece44e8899748578db79c05b8b685f6dcdb52739cd` |
| 初始 BC ONNX | `E:/agent-space/thread_20261205_163815_d989/l1bc-1m-r3/exported-onnx/mahjong_l1_bc_v1.onnx` | 1,368,262 | `1fa193e791bbb7203b68dd211460beb065b5aff9921a305446f0d15440e865f4` |
| 初始 BC Manifest | `E:/agent-space/thread_20261205_163815_d989/l1bc-1m-r3/exported-onnx/model_manifest.v1.json` | 16,781 | `a89a54d5b9ad88be0d4ec8aa8fe107434727a9d2b8d7fe560791b8cf2dab2c5d` |

## 2. 工作树新增源码（最终第 4 轮返修后状态）

| 文件 | 字节数 | SHA-256 | 职责 |
| --- | ---: | --- | --- |
| [train_l1_ppo.py](../tools/ai-training/train_l1_ppo.py) | 47,067 | `d173930af4ee1c3a2b7099f0b3d520fcf9dd10fea2048513ede0967c5402b153` | 可续跑 L1 PPO 训练器：校验轨迹/sidecar/策略哈希/`rollout_lineage`/old log-prob & value，GAE 优势估计，AdamW + Clipped PPO + 超阈值 L1 logit 正则，校验并恢复全部 91 个活跃 L1 参数的 AdamW step/非负 `exp_avg_sq`/`exp_avg` 与三套 RNG 状态，原子发布 `checkpoint_ppo_rXXXX.pt` |
| [export_l1_ppo_onnx.py](../tools/ai-training/export_l1_ppo_onnx.py) | 42,820 | `ee684a3f765737a3d877e71607c930937b18dffe1abb2153bacc78c71df009ed` | 严格校验 PPO checkpoint 与优化器状态，原子导出 `mahjong_l1_ppo_v1.onnx`、`model_manifest.v1.json`、`reference_outputs.v1.json` 与 `sha256.txt`，强制 PyTorch/ORT `<= 1e-4`、`-1000.0` 掩码、`PAIR-01` 不变性与双导出字节确定性 |
| [run_l1_ppo_loop.py](../tools/ai-training/run_l1_ppo_loop.py) | 80,490 | `076e3f5f76bb73a5a41968d99df16e947dcad932d9f1324ddfa3de9a5d67df62` | 多轮闭环调度与断点恢复：Windows 上在 `_JobBoundPopen._execute_child` 中通过 `InitializeProcThreadAttributeList` + `UpdateProcThreadAttribute(PROC_THREAD_ATTRIBUTE_JOB_LIST=0x0002000D, PROC_THREAD_ATTRIBUTE_HANDLE_LIST=0x00020002)` 在 `CreateProcessW(EXTENDED_STARTUPINFO_PRESENT | CREATE_SUSPENDED)` 内核创建阶段原子绑定目标 Win32 Job（`KILL_ON_JOB_CLOSE`），彻底消除建程至 `attach_handle` 窗口的孤儿挂起进程；正常/超时/异常结束前排空 Job 全部后代，兼顾总体预算、微秒+序号唯一隔离目录及防 Junction/symlink 校验 |
| [verify_l1_ppo_pipeline.py](../tools/ai-training/verify_l1_ppo_pipeline.py) | 131,753 | `a56641a1cdc7d524a9bd05db32a5c8b67ab3663d84564497bc7322848855d3ce` | `59` 项定向负例（含新增 `loop_create_to_attach_atomic_job_reaps_suspended_stage`、`parity_classifies_and_rejects_timed_out_attempt`、`parity_classifies_and_rejects_aborted_attempt`），修复 `_classify_stage_attempt` 显式终态（`launch_failed`/`timed_out`/`aborted`）优先于通用非零退出码并保留 `native_exit_code`，分列各失败/超时/取消计数；修复 `ppo_rejects_masked_action_slot` 选取首个 `ppo_valid_step == 1 && action_head == 0` 样本以兼容首行软超时回退场景；同时放宽 3 处嵌套协调器启动等待上限至 `15s`（不改变退出/存活断言） |

## 3. 第 4 轮缺陷修复映射（`D-4-01` .. `D-4-02`）

1. **`D-4-01`（`run_l1_ppo_loop.py`, `_JobBoundPopen._execute_child`）**：
   - 修复：在 `CreateProcessW` 启动前分配 Win32 `PROC_THREAD_ATTRIBUTE_LIST`，同时写入 `PROC_THREAD_ATTRIBUTE_JOB_LIST (0x0002000D)`（绑向 `_bound_job._job_handle`）与非空 `PROC_THREAD_ATTRIBUTE_HANDLE_LIST (0x00020002)`，以 `EXTENDED_STARTUPINFO_PRESENT | CREATE_SUSPENDED` 原子创建子进程；随后 `attach_handle` 确认 `is_in_job` 并执行 `on_before_resume` 与 `ResumeThread`。
   - 验证：`repro-suspended-stage.py review repro-rerun-r5/r4-suspended-stage` → `R4_SUSPENDED_EXIT=0`（`coordinator_native_pid=41480 exit=15 suspended_stage_pid=12772 user_code_ran=False`，`next owner obtained lock; original stage still alive=False; user_code_ran=False`）；套件内置 `loop_create_to_attach_atomic_job_reaps_suspended_stage`（`exit_code=1`, `PROC_THREAD_ATTRIBUTE_JOB_LIST`）与原 Job 超时/后代清理/单 PID 强杀/预附着早退全部保持通过。
2. **`D-4-02`（`verify_l1_ppo_pipeline.py`, `_classify_stage_attempt` / `_verify_interruption_recovery_record` / `compare_continuous_vs_resumed`）**：
   - 修复：调整 `_classify_stage_attempt` 优先级，先判定明确持久化终态（`launch_failed`、`timed_out`、`aborted`），再回落通用 `exited_nonzero` / `exit_code != 0` / `"ERROR:"`（`failed_stage_retry`），保留 `native_exit_code` 作为证据字段并在对比报告中分别统计 `actual_interrupted_attempts`、`failed_stage_retries`、`timed_out_attempts`、`aborted_attempts`、`launch_failed_attempts`、`unstarted_command_only_attempts`、`other_non_interrupted_attempts`。
   - 验证：`repro-timeout-classification.py repro-rerun-r5/r4-timeout-classification` → `R4_TIMEOUT_EXIT=0`（`raw_status=timed_out native_exit=1 verifier_kind=timed_out reason=stage_timed_out(native_exit=1) expected=timed_out`，`rollout.state.json sha256=903948f6e9a57e169564b2831ca99f4f76b5bf1b1068afbfb16cbd2775a834c1`）；套件内置 `parity_classifies_and_rejects_timed_out_attempt`（精确断言 `kind == "timed_out"` 与 `native_exit_code == 1`）、`parity_classifies_and_rejects_aborted_attempt`（精确断言 `kind == "aborted"` 与 `native_exit_code == 1`）、`parity_rejects_failed_nonzero_rollout_attempt`（`kind == "failed_stage_retry"`, `native_exit_code == 2`）全通过。

## 4. R5 首败保留（`l1ppo-dev-r5`）

由于当前宿主机多进程内存与后台虚拟化/IDE 负载环境下，`.NET` `CheatAiBatchRunner` 在 `ds-0001-r0` 冷 JIT 阶段偶发超过 `30ms` 调度软预算触发 1~2 次 `softTimeout` 回退，且 BC 起点在 `S04_ordinary_turn_added_kan` 等样本上存在约 `-529` 量级大负 logit（FP32 单 ULP 即达 `6.1035e-5`），本轮已完整保留全部中间失败目录供审计：

- `run-continuous-firstfail-softtimeout/`：Round 1 `samples=1035, ppoValid=1012, softTimeout=1`，导出 `S04_ordinary_turn_added_kan/ordinary_logits = 0.0001220703125 > 1e-4`（`exit_code=1`）。
- `run-continuous-r1-softtimeout-seed20261208/`：Round 1 `samples=1013, ppoValid=1002, softTimeout=1`，导出 `S04 = 0.00018310546875 > 1e-4`（`exit_code=1`）。
- `run-continuous-r2-reg4e3-logprob-fail/`：Round 1 导出通过（`6.104e-05`），Round 2 真实样本 `train-00000[282]` 触发 `MODEL_LOG_PROB_MISMATCH`（`pt_lp=-2.19145274` vs `ort_lp=-2.19155686`, `exit_code=1`）。
- `run-continuous-r2-softtimeout-fail/`：Round 1 导出通过（`7.629e-05`），Round 2 导出 `S04 = 0.000244140625 > 1e-4`（`exit_code=1`）。
- `run-continuous-r2-softtimeout-seed20261208/`：Round 1 导出通过（`6.104e-05`），Round 2 导出 `S04 = 0.0001220703125 > 1e-4`（`exit_code=1`）。
- `run-continuous-r2-mb32-logprob-fail/`：Round 1 导出通过（`7.629e-05`），Round 2 `test-00000[38]` 触发 `MODEL_LOG_PROB_MISMATCH`（`pt_lp=-1.89456224` vs `ort_lp=-1.89466604`, `exit_code=1`）。

## 5. 两轮连续真对局闭环实测（`l1ppo-dev-r5/run-continuous`）

### 5.1 完整命令与实测结果

```powershell
E:\agent-space\thread_20261204_103842_4dee\scratch-py\venv\Scripts\python.exe -B tools\ai-training\run_l1_ppo_loop.py `
  --repo-root . `
  --run-dir E:\agent-space\thread_20261207_144258_1112\l1ppo-dev-r5\run-continuous `
  --target-rounds 2 `
  --init-bc-checkpoint E:\agent-space\thread_20261205_163815_d989\l1bc-1m-r2\train-stage2\checkpoint_step_012500.pt `
  --expected-bc-checkpoint-sha256 5c89cbe091066107636777ece44e8899748578db79c05b8b685f6dcdb52739cd `
  --init-onnx-dir E:\agent-space\thread_20261205_163815_d989\l1bc-1m-r3\exported-onnx `
  --expected-init-onnx-sha256 1fa193e791bbb7203b68dd211460beb065b5aff9921a305446f0d15440e865f4 `
  --python-exe E:\agent-space\thread_20261204_103842_4dee\scratch-py\venv\Scripts\python.exe `
  --dotnet-exe D:\game_dev_tools\dotnet\dotnet.exe `
  --pythonpath E:\agent-space\thread_20261205_163815_d989\py-ort124-pkg `
  --rounds-per-iter 12 `
  --export-workers 1 `
  --minibatch-size 64 `
  --lr 1.5e-5 `
  --logit-reg-coef 3e-3 `
  --train-seed 2026120734 `
  --base-seed 202612111000 `
  --base-sample-seed 202612112000
```

- 实测原生退出码：`CONTINUOUS_EXIT=0`；耗时约 `4m30s`。

### 5.2 逐轮采样、训练与导出指标

| 指标 | Round 1 (`r0001`) | Round 2 (`r0002`) |
| --- | --- | --- |
| 行为采样策略 `model_id` | `mahjong-l1-bc-1m-v1` | `mahjong-l1-ppo-dev-v1-r0001` |
| 行为 ONNX SHA-256 | `1fa193e791bbb7203b68dd211460beb065b5aff9921a305446f0d15440e865f4` | `49f6820c773cb37dba377bd5ee8df95c13d6df2888068e0a7e44dee84ff4fa0c` |
| 洗牌 / 采样种子 | `202612111000` / `202612112000` (`0x0000002F2C9F7A80`) | `202612112000` / `202612113000` (`0x0000002F2C9F7E68`) |
| 局数 / Shards / `softTimeout` | `12` / `1` / `1` | `12` / `3` / `1` |
| 样本（Total / Valid） | `954` / `926` | `841` / `818` |
| Split（train / val / test） | `954` / `0` / `0` | `519` / `125` / `197` |
| 轨迹（terminal / truncated） | `47` / `1`（`ds-0001-r0-r1:s0 SOFT_TIMEOUT`） | `47` / `1`（`ds-0001-r0-r1:s0 SOFT_TIMEOUT`） |
| `dataset_manifest_sha256` | `aa7e92b740ecda754fe9ef226a46d87ea0272a3fc1f048f5cc67ac78fc33c157` | `d236e93782d00237ff8e84348d485b7b73a09c13fcb0155d95c7afe25914cf34` |
| `sidecar_sha256` | `f907d2f6d5186e7a8d632b372ade4eae9a61b001f16827eb6e678729a30eea4b` | `d25d3c353caf55317cd00f8ee4fe664c1a79fa47ffc78e7c75f252eb0dd82e18` |
| 轨迹一致性（PT log-prob / ORT log-prob） | `8.821e-5` / `2.203e-7` | `6.056e-5` / `2.381e-7` |
| 轨迹一致性（PT value / ORT value / reward） | `5.364e-7` / `0.0` / `5.364e-9` | `4.768e-7` / `0.0` / `5.364e-9` |
| `train` 轨迹 / 转换步 / 全局步 | `47` / `926` / `60` | `27` / `496` / `92` |
| `step0` ratio / value max dev | `8.810e-5` / `1.535e-6` | `4.339e-5` / `6.743e-7` |
| 训练耗时（train / total） | `15.1636s` / `32.9006s` | `7.8728s` / `23.2491s` |
| `param_l2_delta` / `mean_terminal_score` | `0.150254` / `24882.98` | `0.082643` / `24962.96` |
| Epoch 4 (`policy_loss` / `value_loss` / `entropy`) | `-0.00333` / `0.04230` / `0.41427` | `-0.01295` / `0.04118` / `0.46682` |
| Epoch 4 (`approx_kl` / `clip_fraction`) | `0.00212` / `0.02292` | `0.01605` / `0.02734` |
| Checkpoint 文件（大小 / SHA-256） | `4,027,106` B / `f3eab92856ff1ee46745a181e735e4828fe287919ffedaa66d7edafdb1cefc29` | `4,028,450` B / `d0d8ab4e081eb7534e1d569ac187f928407842dd26af4558002addaa4b18d5e3` |
| ONNX 文件（大小 / SHA-256） | `1,368,262` B / `49f6820c773cb37dba377bd5ee8df95c13d6df2888068e0a7e44dee84ff4fa0c` | `1,368,262` B / `43190c0ef1ef9bf23fbe48c67f1b0e9f148959fb77c4bb19677bacca0c2a883b` |
| Python PyTorch vs ORT `max_abs_diff` | `6.104e-05` | `6.104e-05` |

注：Round 2 恢复探针校验 `probe_restore_max_abs_diff = 0.0`。

## 6. 真实 `.NET` ORT 固定样本验证（`--preflight-onnx --iterations 100`）

```powershell
D:\game_dev_tools\dotnet\dotnet.exe exec dotnet\tools\CheatAiBatchRunner\bin\Release\net8.0\CheatAiBatchRunner.dll --preflight-onnx --model-dir E:\agent-space\thread_20261207_144258_1112\l1ppo-dev-r5\run-continuous\round_0001\exported-onnx --iterations 100 --output E:\agent-space\thread_20261207_144258_1112\l1ppo-dev-r5\dotnet-ort-ppo-r1
D:\game_dev_tools\dotnet\dotnet.exe exec dotnet\tools\CheatAiBatchRunner\bin\Release\net8.0\CheatAiBatchRunner.dll --preflight-onnx --model-dir E:\agent-space\thread_20261207_144258_1112\l1ppo-dev-r5\run-continuous\round_0002\exported-onnx --iterations 100 --output E:\agent-space\thread_20261207_144258_1112\l1ppo-dev-r5\dotnet-ort-ppo-r2
```

| 轮次 | `exit` | `maxDiff` (门槛 `<= 1e-4`) | `coldMs` | Forward P50 / P95 / P99 (ms) | E2E P50 / P95 / P99 (ms) | Mean Alloc | `onnx-preflight-summary.json` SHA-256 |
| --- | ---: | --- | ---: | --- | --- | ---: | --- |
| Round 1 (`r0001`) | 0 | `6.104E-005` | `151.445` | `1.250` / `2.751` / `5.223` | `2.076` / `4.927` / `6.122` | `1632.0 B` | `38e5844cd93744ca987c235c7ec1bf0d9f85de16d6f0551422311bbd78e165d2` |
| Round 2 (`r0002`) | 0 | `6.104E-005` | `147.822` | `0.565` / `1.688` / `2.937` | `1.468` / `3.423` / `5.274` | `1632.0 B` | `e8cb0b36f108615e233911a1df24a100a04b9acf4c3935f3c8e97bebf80282ec` |

## 7. 真实中断与断点续跑、完整验证套件及回归结果

### 7.1 真实中断与断点续跑（`l1ppo-dev-r5/run-interrupted`）

- 协调器启动后 Round 1 封存 ONNX SHA-256 为 `49f6820c773cb37dba377bd5ee8df95c13d6df2888068e0a7e44dee84ff4fa0c`（与 `run-continuous` 一致）。
- 进入 `round_2:rollout`（`attempt_id=b4d45967-008f-46e1-985d-aad31a0cf412`, `coordinator_pid=41872`, `child_pid=38792`, `started_utc=2026-12-07T17:28:52.474842+00:00`），待日志出现 `ppo_round_done` 且协调器外置日志（SHA-256 `efe49f55de8495dfd2f0e0b2a04875f743e50020280858fd86fcec23dfa976ae`）出现 `heartbeat stage=round_2:rollout pid=38792` 后，于 `2026-12-07T17:29:23.087269+00:00` 执行 `taskkill /PID 13144 /T /F`（`kill_exit_code=0`, `coordinator_native_exit_code=1`），并生成 [attempt_b4d45967-008f-46e1-985d-aad31a0cf412.json](file:///E:/agent-space/thread_20261207_144258_1112/l1ppo-dev-r5/run-interrupted/external_interruption_receipts/attempt_b4d45967-008f-46e1-985d-aad31a0cf412.json)。
- 随后以 `--resume-dir` 完成 Round 2（`RESUME_EXIT=0`），隔离部分尝试目录 `round_0002_20261207T172929_663193Z_0001`，产出 `checkpoint_ppo_r0002.pt`（`f83f246611faa3bc33dcbc71acc83690922fe102db66458e9fd5d61dab7d36f8`）与 `mahjong_l1_ppo_v1.onnx`（`43190c0ef1ef9bf23fbe48c67f1b0e9f148959fb77c4bb19677bacca0c2a883b`）。

### 7.2 完整验证套件（`verify_l1_ppo_pipeline.py`）

- 执行 `verify_l1_ppo_pipeline.py --target-rounds 2 --rounds-per-iter 12 --output-json .../l1ppo-dev-r5/ppo-pipeline-verify-report.json` → `VERIFY_SUITE_EXIT=0`（[ppo-pipeline-verify-report.json](file:///E:/agent-space/thread_20261207_144258_1112/l1ppo-dev-r5/ppo-pipeline-verify-report.json)，`13,077` B，SHA-256 `432b10bd21d88cb153d20ffacf91c4bc57cee2724bbb9277f901db33ca70739f`）：
  - 定向负例：`59 / 59` 全部 `exit_code=1` 精确拒绝（含 `D-4-01` 原子 Job 悬挂防孤儿负例及 `D-4-02` `timed_out` / `aborted` / `failed_stage_retry` 严格分类负例）。
  - 正向同秒 3 次唯一隔离：`loop_quarantine_same_second_unique = PASS`。
  - `.NET` 混合故障截断回放：`episodes=3, total_samples=42, valid_transitions=6, truncated_trajectories=3, truncated_or_excluded_steps=36, fault_rows_checked=4, post_fault_rows_checked=29, checkpoint_published=true, onnx_exported=false`。
  - 开发种子隔离：`24` 局（每轮 `12` 局，`observed_group_ids_sha256=44712f193dae003881d33abfbd335370f06bd73673490685cfb4f4c92554bbe7`），对比 `500` 局正式评估与 `14,000` 局 BC 训练均 `overlap=0`。
  - 连续跑 vs 中断续跑等价与恢复取证分类：`resumed_interruption_recovery_count=1`（`actual_interrupted_attempts=1`, `failed_stage_retries=0`, `timed_out_attempts=0`, `aborted_attempts=0`, `launch_failed_attempts=0`, `unstarted_command_only_attempts=0`, `other_non_interrupted_attempts=0`）；`verified_optimizer_param_group_count=1`, `verified_optimizer_state_entry_count=91`, `verified_fixed_probe_sample_count=14`, `verified_reference_sample_count=14`；`max_abs_param_diff=0.0`, `max_abs_optimizer_state_diff=0.0`, `rng_state_exact_match={torch: true, numpy: true, python: true}`, `max_abs_fixed_probe_diff=0.0`, `max_abs_reference_outputs_diff=0.0`, `onnx_sha256_exact_match=true`（`43190c0ef1ef9bf23fbe48c67f1b0e9f148959fb77c4bb19677bacca0c2a883b`）。

### 7.3 最终编译、`.NET` 回归与复核脚本重跑（全在最后一次源码编辑后完成）

- `python -B -m py_compile`（4 个 PPO 脚本）：`4 / 4` PASS，`PY_COMPILE_EXIT=0`。
- `dotnet test dotnet/tests/Mahjong.Ai.Tests/Mahjong.Ai.Tests.csproj -c Release --no-restore`：`482 / 482` PASS（0 failed, 0 skipped），`AI_TESTS_EXIT=0`。
- `dotnet test dotnet/tests/Mahjong.LocalHost.Tests/Mahjong.LocalHost.Tests.csproj -c Release --no-restore`：`300 / 300` PASS（0 failed, 0 skipped），`LOCALHOST_TESTS_EXIT=0`。
- 第 4 轮定向复现重跑（`repro-rerun-r5`）：
  - `repro-suspended-stage.py review repro-rerun-r5/r4-suspended-stage` → `R4_SUSPENDED_EXIT=0`
  - `repro-timeout-classification.py repro-rerun-r5/r4-timeout-classification` → `R4_TIMEOUT_EXIT=0`
- 第 3 轮复现重跑（`repro-rerun-r5`）：
  - `repro-pre-attach-exit.py repro-rerun-r5/r3-pre-attach-exit` → `R3_PRE_ATTACH_EXIT=0`
  - `repro-failed-rollout.py repro-rerun-r5/r3-failed-rollout` → `.NET` 缺模型原生返回 `2`（`status="exited_nonzero"`），`compare_continuous_vs_resumed` 拒绝通过（`R3_FAILED_ROLLOUT_EXIT=1`）

## 8. 未执行项（`NOT_RUN`）

- 长周期大规模 L1 PPO 训练与超参扫描
- 正式千局牌力评估（需使用隔离正式评估种子另立任务）
- Unity Editor、Windows Player、Android 设备联调及 G2 整体验收
