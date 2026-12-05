# M3-04 · L1 数据与训练扩容预检报告

日期：2026-12-04（第 4 轮返修封存）  
结论：**M3-04 · L1 无千术骨架（Basic 教师）数据导出、Python v1 契约读取、CPU BC 初训与恢复、ONNX 导出及 `.NET` ORT 对齐的中规模扩容预检 PASS（绑定 R3 修复版 `CheatAiBatchRunner` 重导的 `384` 局 / `28,207` 个 BC 资格样本 / `8` 分片；第 4 轮针对 R3 复核 `D-1-01` MAJOR 及 `D-3-02`/`D-3-03` MINOR 修复并通过全部定向探针与受影响重验，生成的 `200`/`240` 步 checkpoint 与 R3 逐字节一致），给出百万级正式作业的资源估算、可执行命令与开跑条件。**

> **范围声明**：本报告仅覆盖 **L1 数据与训练扩容预检**（在有界中规模 Basic 教师数据上实测全链路并推算百万级预算）。**正式百万级导出与训练、PPO 微调、千局牌力评估、Unity Editor / Windows Player / Android 真机验证及 V5 G2 / 上线验收均另行处理，本报告不宣称上述未执行项通过。**

---

## 1. 基线核对、工作树隔离与任务卡边界

| 核对项 | 实测结果 |
|---|---|
| 指定基线 | 本地 `ai_dev@245173a811a874e3314b6e3109007a72e00a461a`（检出 `D:/majiang-wt/ai_dev-m1-03-integrated-20261127`，实测分支 `ai_dev`、HEAD `245173a811a874e3314b6e3109007a72e00a461a`，工作区干净，一致） |
| 隔离任务工作树 | `E:/agent-space/thread_20261204_201203_e1c8/worktree` |
| 任务分支 / 起点 HEAD | `mesh/task/thread_20261204_201203_e1c8` / `245173a811a874e3314b6e3109007a72e00a461a` |
| 主工作区 `D:/majiang` | `chore/cleanup-step1-20261110@70f0ddc0c39cfad00df2cc9f1c0117e0a5d9b9c6`（含既改 `doc/LONG_VALIDATION_TASK_TEMPLATE.md`、`dotnet/Directory.Build.props` 及未跟踪 `.agent_bridge/`、`default.json`；全程只读未触动） |
| M3-01 已封存原件 | `E:/agent-space/thread_20261204_103842_4dee/` 未修改或写入；仅以只读 `-B`（不写 `__pycache__`）复用其 Python 3.11.18 虚拟环境 `scratch-py/venv/Scripts/python.exe` |
| 独占输出根与任务卡 | R1 原件与首败保留：`E:/agent-space/thread_20261204_201203_e1c8/m304-evidence/`（含 `task-card.md`）；R2 保留：`m304-evidence-r2/`；R3（C# 重跑 384 局数据及 `.NET` ORT 闭包）：`m304-evidence-r3/`；**R4 受影响 Python 链重验与探针独占证据**：`E:/agent-space/thread_20261204_201203_e1c8/m304-evidence-r4/` |
| 宿主机硬件与工具链 | Windows 10.0.19045 X64、16 逻辑处理器、物理内存 `16,890,716,160 B`（`~15.73 GiB`）、`E:` 盘可用 `>300 GiB`；`.NET SDK 8.0.426`（Runtime `8.0.32`）、`Microsoft.ML.OnnxRuntime 1.24.4`；`Python 3.11.18`、`torch 2.15.0+cpu`、`onnx 1.23.2`、`onnxruntime 1.32.0`、`numpy 2.4.6` |
| 锁、超时与心跳边界 | 无 Unity/Android 设备锁占用（累计共享锁等待 `0s <= 600s`）；`CheatAiBatchRunner` 使用排他锁 `.<leaf>.dataset-export.lock` 与 staging 原子发布（单局 `60s` / 总计 `10m`）；`train_l1_bc.py` `--overall-timeout-seconds` 与 `verify_m204_dataset.py` `--timeout-seconds` 为**协作式全流程截止守卫**（覆盖读取、评估、负例测试、清理及独占 staging 发布前复核；如需抢占式进程硬杀请外包监控），训练与验证均支持 30s 心跳，且验证器心跳固定写 `stderr` 以保持 `stdout` 纯 JSON 合同 |

---

## 2. 缺陷修复映射与第 3 轮回归验收

所有修复均限于批跑工具与训练/验证脚本，**未修改任何麻将规则、候选生成、权威状态机语义或 `mahjong-ai-npz-shard-v1` / `ai-tensor-contract-v1` 数据合同**；既有 R1 首败原件保留于 `m304-evidence/logs/`。

### 2.1 阶段 A/B、R1 与第 2 轮待关闭缺陷修复映射

| 来源 / 缺陷 ID | 位置与问题摘要 | R3 最终修复内容 | 最终源码 SHA-256 |
|---|---|---|---|
| 阶段 A/B 与 R1 既有修复 (`D-1-02`/`D-1-03`/`D-1-05`) | 串行导出慢、`Int32` 乘积环绕溢出、NumPy 与纯 Python 掩码首错顺序不一致、`NpyArray` 急切解包 `MemoryError` | `NpyArray.data` 惰性化 + `row_values`；`dataset_reader` 行优先 `(row, slot)` 错码对称；`Program.cs` `long` + `checked` 溢出守卫；`verify_l1_bc_pipeline` 动态 `pre_gap` 与 `_cross_leak` | [dataset_reader.py](../tools/ai-training/dataset_reader.py): `daab209cf68c5051871b5c61edb695635430c5f201973e885124d5fba2e86fa2`；[verify_l1_bc_pipeline.py](../tools/ai-training/verify_l1_bc_pipeline.py): `96a22f5e207d6f3bded5c53d19be489d78a25f16de82ef2945f2e3e0f7a326f4` |
| **`[D-2-01]` BLOCKER** | `Program.cs:3556-3599`（R2 新调度回归）：`totalItems > 2*workers` 且 `index 0` 慢头阻塞时，循环先按满窗口跳过派发、随后消费占满窗口的结果、再因 `activeTasks.Count == 0 && completedResults.Count == 0` 误判 `ExportOrderCoordinator stalled`（`7` 项 `workers=2` 在 `index 4/7` 崩溃） | 在 `ExportOrderCoordinator.RunOrderedAsync` 主循环内**先**顺序 flush `completedResults[nextFlush]`，**再**在 `nextLaunch < totalItems && activeTasks.Count < workers && (nextLaunch - nextFlush) < workers * 2` 下补派新任务，保持严格有序消费、`2*workers` 有界窗口、零自旋及异常 `Cancel()+WhenAll` 全 drain；同步更新 `--self-test-export-coordinator` 增加 `totalItems=7, maxWorkers=2`（`idx=0` 阻塞至 `idx=3` 完成、`maxActiveObserved<=2`、`consumed=[0..6]`）回归；并使用该 DLL 全量重跑固定 `384` 局中规模导出 | [Program.cs](../dotnet/tools/CheatAiBatchRunner/Program.cs): `af5399a52fc58f7c5e2e23dd22eaf635307fbe4c141d657d0102e4a053cced26` / [DatasetExporter.cs](../dotnet/tools/CheatAiBatchRunner/DatasetExporter.cs): `90fe6d53e57abf85613c38810d7473aaec0f6ca10d3385fec4ff86768e278f5b` |
| **`[D-1-04]` MAJOR 遗留** | 预分配前校验与 memmap 句柄归属清理（已在 R3 通过） | 见上 R3：`train_l1_bc.py` 通过 `_verify_shard_physical_bounds` 绑定物理分片与清单三重校验，`owned_memmaps` 失败即关闭并删除 `.mmap`；R4 在复核 `alloc-probe-v2` 基础上保持全过 | — |
| **`[D-1-01]` MAJOR 遗留（最终发布与验证器全命令截止）** | R3 修复后仍存在：① `train_l1_bc.py` 写 checkpoint/summary/`sha256.txt` 前先建目录且保存后不复查 deadline（`probe-save-deadline.py` 11s 迟到仍 `exit=0`）；② `verify_m204_dataset.py --timeout-seconds` 仅覆盖 `verify_bc_dataset`，未覆盖合同、PPO 与 `--run-negative-tests` | ① 在 `train_l1_bc.py` 抽取共享 `_publish_staged_artifacts` 事务：在独占 `.staging-*` 目录写 checkpoint/hash/summary/`sha256.txt`，在清理 memmap 后、写后、hash 后及发布前四点复用 `_check_deadline`，超时/失败立即清理 staging 且不触碰目标输出目录，通过后单次 `os.replace` 原子发布；② `verify_m204_dataset.py` 将单一协作式 `deadline` 传入 `verify_contract_samples`、`verify_bc_dataset`、`verify_ppo_fixture`、`run_negative_tests`、`run_ppo_negative_tests` 及输出前检查，明确声明协作式截止与外部硬超时的分工 | [train_l1_bc.py](../tools/ai-training/train_l1_bc.py): `c1201cce540dbbb0c0c2a4a9489376c4398519313a8a2d172189d9a75ad2d5fd`；[verify_m204_dataset.py](../tools/ai-training/verify_m204_dataset.py): `b66d32e206a09db2c2f2d26a6866d7c11fe66e403375bae98eda2d763d51ac42` |
| **`[D-3-02]` MINOR** | `verify_m204_dataset.py` 快速心跳输出至 `stdout`，破坏纯 JSON 结果合同 | 将 `_check_deadline_and_heartbeat` 全阶段心跳统一输出至 `sys.stderr`（`flush=True`），`stdout` 严格只输出单个 JSON 对象（超时不输出半截 JSON） | 同上 [verify_m204_dataset.py](../tools/ai-training/verify_m204_dataset.py) |
| **`[D-3-03]` MINOR** | `train_l1_bc.py` `_verify_shard_physical_bounds` 读取损坏的 `_shard_commit.json` 时抛出原始 `JSONDecodeError` traceback，掩盖 v1 `CORRUPT_SHARD_COMMIT` 合同代码 | 捕获 `_shard_commit.json` 解码错误与非 dict/未提交状态，规范抛出 `DatasetValidationError("CORRUPT_SHARD_COMMIT" / "PARTIAL_WRITE_BOUNDARY")`，并对 NPY 头部解析/ZIP 读取保留 `CORRUPT_NPY_ARRAY`/`CORRUPT_SHARD_ARCHIVE`/`MISSING_SHARD_ARRAY` | 同上 [train_l1_bc.py](../tools/ai-training/train_l1_bc.py) |

*(注：`npy_io.py` 与 `export_l1_bc_onnx.py` 自第 1 轮后未修改，SHA-256 分别为 `a6fcc50d6420be1392d25cfeea078b822f7a32a5f63351be1d02927429ce1838` 与 `33d7154f9d401203b1b0409e36c9a629b274dfcbbd2bd9b15494d0fb0c0ad7b3`。)*

### 2.2 第 3 轮定向探针与受影响回归汇总（全部基于 R3 最终源码运行，无 skip）

| 检查项目 | 实际命令 / 脚本 | 退出码 | 实测结果与断言 | 原始证据路径 (`m304-evidence-r3/`) |
|---|---|---:|---|---|
| Release 构建 | `dotnet build dotnet/tools/CheatAiBatchRunner/CheatAiBatchRunner.csproj -c Release --nologo` | **0** | 0 warnings, 0 errors；`CheatAiBatchRunner.dll` SHA `9067a3a6100be6966fc06406a521e51df648fe892da16de48f0fb49df3696dfe` | `logs/build-release.log`、`logs/dll-sha256.txt` |
| `D-2-01` 协调器自测与 R2 探针 | `CheatAiBatchRunner.dll --self-test-export-coordinator`；`--self-test-onnx-paired`；及独立探针 `m304-review-r2-.../coordinator-probe/probe.csproj -- <R3 DLL>` | **0 / 0 / 0** | `PASS export coordinator self-test: slowHeadWaits=7 workerDrain=3/3 consumerDrain=3/3 cancelDrain=2/2`；`PASS onnx paired self-test`；R2 探针 `consumed=0,1,2,3,4,5,6` (`7` 项 `workers=2` 慢头无卡死) | `logs/self-test-export-coordinator.log`、`logs/self-test-onnx-paired.log`、`logs/d201-probe.log` |
| .NET 全量受影响单测 | `Mahjong.Ai.Tests` & `Mahjong.LocalHost.Tests` (`-c Release`) | **0 / 0** | **`482/482` PASS** & **`295/295` PASS**（0 failed, 0 skipped） | `logs/mahjong-ai-tests.log`、`logs/mahjong-localhost-tests.log` |
| `D-1-04` 同步夸大与部分映射失效探针 | `run_r4_probes.py` 复跑 R2 `alloc-probe-v2/alloc-probe.py` | **0** | `inflated` (`fresh`/`resume`) **`exit=1, mappings=0, residue=0, permission_error=False`**；`partial` (`fresh`/`resume`) **`exit=1, mappings=1, residue=0, permission_error=False`** | `m304-evidence-r4/r4-targeted-probes.json`、`m304-evidence-r4/logs/d104-alloc-probe-v2-rerun.log` |
| `D-1-01` 迟到保存与早期超时取消 | 复跑 R3 `probe-save-deadline.py` (`fresh`/`resume`，注入 `+11s`、`deadline=10s`) 及早期 `0.02s` 超时；小样本正常 staged 发布；组合 `verify_m204 --bc-dataset --run-negative-tests --timeout-seconds 0.35` | **1 / 1 / 0 / 1** | 迟到保存双模式均 **`exit=1, output=False, checkpoints=0, cache_entries=0, staging_residue=[]`**（`OVERALL_TIMEOUT_EXCEEDED`）；早期超时无残留；小样本正常 `checkpoint`/`summary`/`sha256.txt` 一致；组合校验 `0.35s` 在负例阶段 `exit=1` (`TIMEOUT`) 且 `stdout=""` | `m304-evidence-r4/r4-targeted-probes.json`、`m304-evidence-r4/logs/d101-*.log` |
| `D-3-02` 纯 JSON `stdout` 与 `stderr` 心跳 | `verify_m204_dataset.py --bc-dataset .../smoke-small/dataset --timeout-seconds 60 --heartbeat-seconds 0.001`；及 384 局 + 16 负例组合 | **0 / 0** | `stdout` 为单一可解析 JSON（`PASS`, `episodes=16` / `384`, `neg=16`）；`stderr` 含 `8` 条小样本心跳及 384 局 `heartbeat stage=pre_stdout_emit elapsed_s=32.5` | `m304-evidence-r4/logs/d302-verify-hb.*`、`m304-evidence-r4/logs/medium-verify-m204.*` |
| `D-3-03` 损坏 commit 合同保留 | 复跑 R3 `probe-corrupt-commit.py`（`_shard_commit.json` 改为 `{` 并刷新大小/哈希） | **0** | `verify` 与 `train` 均以 `CORRUPT_SHARD_COMMIT` 非零退出，无 raw `Traceback`，无输出目录与 `.mmap` 残留 | `m304-evidence-r4/logs/d303-corrupt-commit-probe.log` |

*(注：R3 中 C# `CheatAiBatchRunner.dll` / `.NET` ORT / `export_l1_bc_onnx.py` / `dataset_reader.py` / `verify_l1_bc_pipeline.py` 源码及 384 局中规模数据集均未改动；R4 受影响 Python 重跑复用 R3 数据与 ONNX 导出并重新生成/绑定 checkpoint 与 21 项 L1 负例报告。)*

---

## 3. R3 重跑：固定中规模分母与数据导出（绑定 `D-2-01` 修复后程序集）

使用 R3 修复并重建的 `CheatAiBatchRunner.dll`（`9067a3a6...`），在全新独占目录 `m304-evidence-r3/datasets/basic-l1-medium-v1/` 全量重跑固定 `384` 局中规模导出，并与 R1 导出数据集核验一致性：

- **冻结参数**：`--rounds 384`（约 M3-01 `48` 局 / `3,408` 样本的 `8.0× / 8.28×`）、四席 `baseline-basic`、`--character-ids octopus,octopus,octopus,octopus`、`--disable-ai-cheats`、`--authorized-seats all`、`--seed 20261204`、`--shard-max-samples 4096`、`--split-ratios 0.8,0.1,0.1`、`--export-workers 16`、`--round-timeout-seconds 60`、`--overall-timeout-minutes 10`。
- **R3 导出实测结果**：`exit=0`，耗时 **`202,310 ms`（`3m 22.31s`）**，内置 30s 心跳正常输出 `6` 次（`66/128/188/241/294/347 of 384`）；吞吐 **`1.898 局/秒`**（`0.527 s/局`）、**`139.42 有效样本/秒`**（局均 `73.46` 样本）。（R1 同期实测峰值工作集 `570.79 MB`。）
- **R3 vs R1 数据集一致性**：`8` 个分片的 `.npz` 内所有 `.npy` 张量条目 **`npy_entry_diffs=[]`（逐字节完全一致）**，`counts` 与 `split_counts` 完全相同，仅 `records.jsonl` 中的运行会话 GUID（`decision_id`、`window_key`）按当次执行生成。
- **计数与分母**（`dataset_manifest.json` `48,248 B` SHA-256 `52c8f42b04bf17a954052b7b569b2ef8009d057c77b539c34a939206d032b499`、`sha256.txt` `1,586 B` SHA-256 `7b4815f080d0cb2846e63daa107277b2127c1210b0930aa8bb7ea11d50e81e10`）：

| Split | 组数 / 局数 / 基础种子 | 样本总数 / BC 资格 / 排除 | 分片清单与样本数 | `.npz` 大小 (B) | `.records.jsonl` 大小 (B) |
|---|---|---:|---|---:|---:|
| `train` | `299 / 299 / 299` | `21,687 / 21,687 / 0` | `train-00000..00004`（各 `4,096`）+ `train-00005`（`1,207`） | `4,246,354` | — |
| `val` | `40 / 40 / 40` | `2,933 / 2,933 / 0` | `val-00000`（`2,933`） | `577,634` | — |
| `test` | `45 / 45 / 45` | `3,587 / 3,587 / 0` | `test-00000`（`3,587`） | `707,594` | — |
| **合计** | **`384 / 384 / 384`** | **`28,207 / 28,207 / 0`** | **`8` 分片**（全目录 `59,800,480 B`） | **`5,531,582`（`196.11 B/样本`）** | **`54,219,064`（`1,922.18 B/样本`）** |

- 全部 `28,207` 行均满足 `bc_eligible=1`、`authoritative_accepted=1`、`policy_kind="teacher"`、`teacher_or_model_versions=["baseline-basic@heuristic-v1"]`、`ai_cheats_enabled=false`、`ppo_valid_steps=0`、各类拒绝/兜底/超时/跳窗排除均为 `0`。

---

## 4. 第 4 轮受影响链重验：流式校验、CPU BC 训练/恢复与 L1 负例（绑定 `m304-evidence-r4/`）

针对第 4 轮最终源码与 R3 384 局数据集 `m304-evidence-r3/datasets/basic-l1-medium-v1`，在独占目录 `m304-evidence-r4/` 重跑全部受 `train_l1_bc.py` 与 `verify_m204_dataset.py` 改动影响的环节；**生成的新 200 步与 240 步 checkpoint 与 R3 逐字节完全一致（SHA-256 不变），从而无改动复用 R3 `mahjong_l1_bc_v1.onnx` 与 `.NET --preflight-onnx` 闭包，并在 R4 重跑 `verify_l1_bc_pipeline.py` 绑定新产物**：

### 4.1 阶段实测、吞吐与哈希绑定

| 阶段 | 核心命令（工作目录 `worktree`，Python 使用 `...103842_4dee\scratch-py\venv\Scripts\python.exe -B`） | 退出码 | 实测耗时与吞吐 | 实测峰值 RSS / 产物 SHA-256（未注明均在 `m304-evidence-r4/`） |
|---|---|---:|---|---|
| 流式 BC 校验 + M2-04 负例 (`verify_m204_dataset.py`, R4 重跑) | `verify_m204_dataset.py --bc-dataset .../basic-l1-medium-v1 --run-negative-tests --timeout-seconds 600 --heartbeat-seconds 30` | **0** | 全命令 **`32.5 s`**（R3 单轮纯校验 **`4.311 s`**，`6,543 样本/s`，峰值 RSS `479.09 MB`）；`stdout` 单 JSON 解析 PASS（384 局 / 28,207 样本 + 16 负例） | `stderr` 心跳正常；`logs/medium-verify-m204.stdout.json` SHA **`375e5274beefc8116373826704d1787db7ae0be5cb00f336c63c622e6f8b13d3`** |
| CPU BC 初训 (`train_l1_bc.py`, R4 重跑) | `--dataset-dir .../basic-l1-medium-v1 --output-dir .../train-run1 --model-id mahjong-l1-bc-medium-preflight-v1 --seed 20261204 --max-steps 200 --batch-size 256 --eval-batch-size 512 --lr 0.001 --weight-decay 0.0001 --num-threads 4 --memmap-dir .../tmp-memmap --overall-timeout-seconds 3600 --heartbeat-seconds 30` | **0** | 总 **`38.80 s`**（加载 **`5.00 s`**、初/终评估 **`5.35 s` / `3.88 s`**、训练 **`22.81 s`** = **`8.77 步/s`**、**`2,244.93 样本/s`**） | 峰值 RSS **`1,104.72 MB`**；`param_l2_delta=10.185816`；`checkpoint_step_000200.pt` SHA **`d454f96a7b058112cd4dd1d0829bd31a02b5e9bc37cc0a86a42ef4eaa6de4453`**（与 R3 逐字节一致）；`train_summary.json` SHA `1badc497...` |
| CPU BC 断点恢复 (`train_l1_bc.py --resume`, R4 重跑) | `--resume .../checkpoint_step_000200.pt --output-dir .../train-run2-resume --additional-steps 40 --eval-batch-size 512 --num-threads 4 --memmap-dir .../tmp-memmap --overall-timeout-seconds 3600 --heartbeat-seconds 30` | **0** | 总 **`21.66 s`**（加载 **`4.84 s`**、评估 **`3.80 s` / `5.33 s`**、训练 **`6.14 s`** = **`6.52 步/s`**、**`1,668.42 样本/s`**） | 峰值 RSS **`1,105.86 MB`**；探针恢复漂移 **`0.0e+00`**；`param_delta=4.425337`；`checkpoint_step_000240.pt` (`4,086,638 B`) SHA **`643d53a2b2a2a1f0fdb3e2b197be91f81525fde3b9101b83536eb445c1fe239b`**（与 R3 逐字节一致）；`resume_summary.json` SHA `76259648...` |
| ONNX 导出 (`export_l1_bc_onnx.py`, R3 闭包未改复用) | `--checkpoint .../checkpoint_step_000240.pt --output-dir .../exported-onnx-step240 --expected-model-id mahjong-l1-bc-medium-preflight-v1` | **0** | 源码及 `240` 步 ckpt 均逐字节未变（`opset=17`） | `m304-evidence-r3/`: `mahjong_l1_bc_v1.onnx` (`1,368,262 B`) SHA **`112878e903e31154ed0707e94ca0c76a3f0ce8d4f18eff2b5d5c0bf073042df9`**；PyTorch vs ORT `max_diff=1.192e-06` |
| `.NET` ORT 预检 (`--preflight-onnx`, R3 闭包未改复用) | `CheatAiBatchRunner.dll --preflight-onnx --output .../dotnet-ort-medium --model-dir .../exported-onnx-step240 --iterations 100` | **0** | `coldLoadMs=331.864`；前向 P50/P99=`1.923/19.188 ms`；E2E P50/P99=`2.394/14.508 ms`（`1,632 B/call`） | `m304-evidence-r3/`: `maxDiff=9.537E-07`；12 有效 + 2 边界 + 19 解码负例 + `PAIR-01` + 实桌（136 牌守恒）全过；报告 SHA `5ac971f1...` |
| L1 负例套件 (`verify_l1_bc_pipeline.py`, R4 重跑绑定) | `--dataset-dir m304-evidence-r3/... --checkpoint m304-evidence-r4/.../checkpoint_step_000240.pt --exported-model-dir m304-evidence-r3/...` | **0** | **`21 / 21` PASS** | `negative-suite-report.json` SHA **`9e0bff698958b466e12675bc27884a076997bdff2129873a95043662a34a918e`** |

### 4.2 留出集 Loss 与准确率（真实分母）

| Split（分母） | 初训前 (`step 0`) | 初训后 (`step 200`, `51,200` 样本) | 恢复续训后 (`step 240`, `61,440` 样本) |
|---|---:|---:|---:|
| `train` (`21,687`) | loss `2.0915` / acc **`23.73%`** (`5,146`) | loss `1.3701` / acc **`61.41%`** (`13,317`) | loss `1.2957` / acc **`62.86%`** (`13,632`) |
| `val` (`2,933`) | loss `2.0751` / acc **`24.11%`** (`707`) | loss `1.3832` / acc **`61.10%`** (`1,792`) | loss `1.3098` / acc **`62.77%`** (`1,841`) |
| `test` (`3,587`) | loss `2.1050` / acc **`22.55%`** (`809`) | loss `1.3474` / acc **`62.84%`** (`2,254`) | loss `1.2683` / acc **`64.29%`** (`2,306`) |

---

## 5. 百万级样本正式作业资源估算、分段方案与可执行命令

> **口径区分**：下表基于上述中规模实测数据按样本量线性外推至 **`1,000,000` BC 样本**（不含百万级实跑；并显式纳入初/末两次全量 `train/val/test` 评估与加载开销）。

### 5.1 实测 vs 百万级（`1,000,000` BC 样本）端到端资源预算

| 阶段 / 指标 | 中规模实测（`384` 局 / `28,207` 样本） | 百万级外推（`1,000,000` 样本，`35.45×`） | 外推假设、超时与心跳方案 |
|---|---|---|---|
| **对局数与分片方案** | `384` 局（`73.46` 有效样本/局），`8` 分片 | **`~13,614` 局**（建议预算 **`14,000` 局** ≈ `1.03M` 样本）；`--shard-max-samples 8192` 约 `126` 分片 | 单次执行（不重复同 `--seed` 拆批，因 `--seed` 固定从第 `1` 局起算会造成跨批重复 `group_id`；分批需另行支持非重叠 seed 偏移与 manifest 合并，当前保持单次导出） |
| **C# 数据导出** | R3 `202.31 s`（R1 `232.79 s`，`16` workers，`121.2–139.4 样本/s`），WS `570.79 MB` | **`~7,173–8,253 s`（`~2.0–2.3 小时`）**；`14,000` 局 **`~2.05–2.36 小时`**；峰值 WS **`~650–850 MB`** | 设 `--overall-timeout-minutes 240`（`4 小时`，留足 `1.7×` 余量）；内置 30s 心跳；单个 `SplitBuffer` 满 `8,192` 即落盘 |
| **数据集磁盘占用** | `59.80 MB`（`.npz` `196.11 B/样本` + `.records.jsonl` `1,922.18 B/样本`） | **`~2.12 GB`**（`.npz` `~196 MB` + `.records.jsonl` `~1.92 GB` + manifest `~3.5 MB`） | 同磁盘留 `>= 2.2 GB` 原子发布目录 |
| **流式契约校验 (`verify_m204_dataset.py`)** | `4.311 s`（`6,543 样本/s`），峰值 RSS **`479.09 MB`**（仅持单片） | **`~153–240 s`（`~2.6–4.0 分钟`）**；峰值 RSS **`~0.6–0.9 GB`**（含 `1M` 去重键索引） | 已改用流式 `retain_arrays=False`（百万行输入裸张量 `22.78 GB` 不再全驻留 RAM）；传入 `--timeout-seconds 600 --heartbeat-seconds 30` |
| **Stage 1：初训（2 Epochs = `6,250` 步，`bs=256`）** | R2/R3 实测：加载 `6.11–7.41s` + 初/终评估 `16.04–22.55s` + 训练 `586.6–1,075.2 样本/s`（`peak_rss_mb=1,105.1`） | 加载写 memmap **`~3.6–5.5 min`** + 初/末两次全量 3-split 评估 **`~9.5–13.3 min`** + 训练（`1.6M` 样本）**`~24.8–45.5 min`** = 合计 **`~38–64 分钟`**（无负载下约 `38–42 分钟`） | 临时 memmap 盘占用 **`~22.78 GB`**（16 GiB 主机必开 `--memmap-dir`），RSS 预计 **`~1.4–2.2 GB`**；传入 `--overall-timeout-seconds 3600 --heartbeat-seconds 30`（含加载/全量评估/训练全阶段 30s 心跳及超时清理） |
| **Stage 2：恢复续训（2 Epochs = `+6,250` 步）** | R2/R3 实测：加载 `10.55–13.05s` + 前/后评估 `16.58–35.00s` + 训练 `347.7–1,116.0 样本/s` | 无竞争 CPU 条件下合计 **`~32–42 分钟`**（负载下按实测余量需分段调小 `--additional-steps` 或放宽超时至 `5400s`） | 若需训练 10 Epochs（5 段各 2 Epochs），总 CPU 墙钟约 **`~2.9–3.5 小时`**；传入 `--overall-timeout-seconds 3600 --heartbeat-seconds 30`，确保每阶段心跳与探针 `restore_diff=0.0` 核验；迁移 Colab TPU/GPU 前须另行完成 XLA 预检 |
| **Checkpoint 与 ONNX** | `checkpoint` `4.09 MB`；ONNX `1.37 MB` | 单 Checkpoint **`~10.5–12 MB`**（含 `800K` `order_perm`）；ONNX 仍 **`1.37 MB`**（`< 6 MB` 门限） | 分段保留约 5–10 个 ckpt 占用 `< 150 MB`；`export_l1_bc_onnx.py` 与 `.NET --preflight-onnx` 耗时与样本总量无关（`< 30s`） |

### 5.2 可直接执行的百万级命令（内建超时与 30s 心跳）

执行前替换 `<RUN_ROOT>` 为全新独占目录，先确认工作树干净且 `Release` 已构建：

```powershell
# 1. 构建 Release 批跑器
D:\game_dev_tools\dotnet\dotnet.exe build dotnet\tools\CheatAiBatchRunner\CheatAiBatchRunner.csproj -c Release --nologo

# 2. 单次导出约 103 万 Basic 教师样本（14,000 局，16 并发，显式禁千术，内建 240 分钟总超时与 30s 心跳）
D:\game_dev_tools\dotnet\dotnet.exe exec dotnet\tools\CheatAiBatchRunner\bin\Release\net8.0\CheatAiBatchRunner.dll `
  --export-dataset `
  --output <RUN_ROOT>\datasets\basic-l1-1m-v1 `
  --rounds 14000 --seed 20261204 `
  --seat-profiles baseline-basic,baseline-basic,baseline-basic,baseline-basic `
  --character-ids octopus,octopus,octopus,octopus `
  --disable-ai-cheats --authorized-seats all `
  --shard-max-samples 8192 --split-ratios 0.8,0.1,0.1 `
  --export-workers 16 --round-timeout-seconds 60 --overall-timeout-minutes 240

# 3. 流式验证数据集契约、分片哈希、分组隔离与 BC 资格（内建 600s 超时与 30s 心跳，逐片释放内存）
<PYTHON_EXE> -B tools\ai-training\verify_m204_dataset.py `
  --bc-dataset <RUN_ROOT>\datasets\basic-l1-1m-v1 `
  --timeout-seconds 600 --heartbeat-seconds 30

# 4. Stage 1：首段 CPU BC 初训（2 Epochs = 6,250 步，内建 3600s 总超时与加载/评估/训练全阶段 30s 心跳；强启 --memmap-dir，超时或失败不落盘且自动关闭并删除临时 .mmap）
<PYTHON_EXE> -B tools\ai-training\train_l1_bc.py `
  --dataset-dir <RUN_ROOT>\datasets\basic-l1-1m-v1 `
  --output-dir <RUN_ROOT>\train-stage1 `
  --model-id mahjong-l1-bc-1m-v1 --seed 20261204 `
  --max-steps 6250 --batch-size 256 --eval-batch-size 512 `
  --lr 0.001 --weight-decay 0.0001 --num-threads 4 `
  --memmap-dir <RUN_ROOT>\tmp\memmap `
  --overall-timeout-seconds 3600 --heartbeat-seconds 30

# 5. Stage 2：断点恢复续训（接续 2 Epochs = 6,250 步，内建 3600s 总超时与全阶段 30s 心跳）
<PYTHON_EXE> -B tools\ai-training\train_l1_bc.py `
  --dataset-dir <RUN_ROOT>\datasets\basic-l1-1m-v1 `
  --resume <RUN_ROOT>\train-stage1\checkpoint_step_006250.pt `
  --output-dir <RUN_ROOT>\train-stage2 `
  --additional-steps 6250 --eval-batch-size 512 --num-threads 4 `
  --memmap-dir <RUN_ROOT>\tmp\memmap `
  --overall-timeout-seconds 3600 --heartbeat-seconds 30

# 6. 导出 ONNX 并执行 .NET ORT 预检
<PYTHON_EXE> -B tools\ai-training\export_l1_bc_onnx.py `
  --checkpoint <RUN_ROOT>\train-stage2\checkpoint_step_012500.pt `
  --output-dir <RUN_ROOT>\exported-onnx `
  --expected-model-id mahjong-l1-bc-1m-v1
D:\game_dev_tools\dotnet\dotnet.exe exec dotnet\tools\CheatAiBatchRunner\bin\Release\net8.0\CheatAiBatchRunner.dll `
  --preflight-onnx --output <RUN_ROOT>\dotnet-ort --model-dir <RUN_ROOT>\exported-onnx --iterations 100
```

### 5.3 百万级开跑前置条件（Go / No-Go Checklist）

1. **磁盘空间**：`E:`（数据集 + `--memmap-dir`）剩余可用空间 **`>= 40 GB`**（`2.2 GB` 数据 + `22.8 GB` memmap + `15 GB` 余量），`%TEMP%` 所在盘可用 **`>= 2 GB`**。
2. **内存与分片边界**：在 `16 GiB` 宿主机运行 `train_l1_bc.py` **必须传入 `--memmap-dir`**，且 `--shard-max-samples` 保持 `4096..16384`；确认使用修复后的流式 `verify_m204_dataset.py` 与单次 `--rounds 14000` 导出命令。
3. **协作式超时、取消与心跳**：第 3–5 步必须携带 `--timeout-seconds 600`（覆盖整条验证命令的全部阶段，心跳输出 `stderr`、结论单 JSON 输出 `stdout`）或 `--overall-timeout-seconds 3600`（覆盖加载、评估、训练、memmap 清理及独占 staging 保存发布全流程，若单段接近 60 分钟可调高至 `5400` 或按 `--max-steps 4000` 分段）及 `--heartbeat-seconds 30`。上述开关为**协作式阶段截止检查**（如需硬杀僵死底层调用须在外层调度包装进程监控），超时或校验失败退出码为 `1`，不生成或覆盖目标输出目录且自动关闭/删除临时 `.mmap` 与 `.staging-*` 目录。
4. **源码与合同基线**：开跑前核对隔离工作树干净、`git diff --check` 退出 `0`、`--self-test-export-coordinator` 及 M2-04 / L1 负例套件全通过；导出后先通过流式 `verify_m204_dataset.py --bc-dataset` 才启动训练。

---

## 6. 权威证据清单与未覆盖项

### 6.1 独占证据与 SHA-256

- **历史留档（只读保留）**：
  - `m304-evidence/`（R1 原件与首败日志）、`m304-evidence-r2/`（R2 原件）、**`m304-evidence-r3/`（R3 重导 384 局数据及 `.NET` ORT 闭包）**：见各轮归档（R3 `dataset_manifest.json` `52c8f42b04bf17a954052b7b569b2ef8009d057c77b539c34a939206d032b499`、`mahjong_l1_bc_v1.onnx` `112878e903e31154ed0707e94ca0c76a3f0ce8d4f18eff2b5d5c0bf073042df9`、`onnx-preflight-summary.json` `5ac971f12fdc12414596715fa8b8a716c0f29cc41428e2c14bab374bcd278a11`）。
- **第 4 轮受影响回归与定向探针独占证据（`E:/agent-space/thread_20261204_201203_e1c8/m304-evidence-r4/`）**：

| 产物 | 相对路径（`m304-evidence-r4/` 下） | SHA-256 |
|---|---|---|
| R4 定向探针汇总（`D-1-01`/`D-3-02`/`D-3-03`/`D-1-04`） | `r4-targeted-probes.json` | `433f9927337615175c84bad257d820a7757148848b64f62702a751a93e6cad1f` |
| 384 局流式校验纯 JSON `stdout` & `stderr` 心跳 | `logs/medium-verify-m204.stdout.json` / `logs/medium-verify-m204.stderr.log` | `375e5274beefc8116373826704d1787db7ae0be5cb00f336c63c622e6f8b13d3` / `47620334f477ba69e54b14fb75aeb33620cd25cea9aeddc4096c49af67125e7b` |
| R4 初训 Checkpoint / 摘要 | `train-run1/checkpoint_step_000200.pt` / `train_summary.json` | `d454f96a7b058112cd4dd1d0829bd31a02b5e9bc37cc0a86a42ef4eaa6de4453` / `1badc4976e2aad2df4a2f5e6d5d1cd7100bc4bbf447d2d6faf709a9dbbbcd547` |
| R4 恢复 Checkpoint / 摘要 | `train-run2-resume/checkpoint_step_000240.pt` / `resume_summary.json` | `643d53a2b2a2a1f0fdb3e2b197be91f81525fde3b9101b83536eb445c1fe239b` / `762596484ce97e502cdeabdf19a109f158ad864a4d95dc419a05d66474c9206f` |
| R4 21 项 L1 负例套件报告 | `negative-suite-report.json` | `9e0bff698958b466e12675bc27884a076997bdff2129873a95043662a34a918e` |

### 6.2 明确未覆盖项（`NOT_RUN`）

- 正式 `1,000,000` 样本全量数据导出、全量多 epoch 训练、Colab TPU/XLA 执行（`NOT_RUN`，仅以实测推算资源与预算）；
- 无千术 PPO 微调与行为采样对账（`NOT_RUN`）；
- 千局配对牌力对照评估（`NOT_RUN`）；
- Unity Editor / Windows Standalone Player / Android IL2CPP 构建、真机部署及 V5 G2 / 上线验收（`NOT_RUN`）。
