# M3-06 · L1 无千术骨架百万级 BC 正式导出、CPU 初训与 ONNX 对齐报告（R3 返修封存）

日期：2026-12-06  
结论：**针对首轮 4 项缺陷（`D-1-01`、`D-1-02`、`D-1-03`、`D-1-04`）及二轮新增 1 项同类缺陷（`D-2-01` MAJOR，0 BLOCKER）已全部修复并完成回归验证。基于 R2 合规百万级数据集与两段训练产物（[l1bc-1m-r2](file:///E:/agent-space/thread_20261205_163815_d989/l1bc-1m-r2)，`14,000` 局 / `128` 分片 / `0` 超 `8192` / `1,031,845` BC 样本 / `val acc 87.18%`, `test acc 87.35%`），在全新独占目录 [l1bc-1m-r3](file:///E:/agent-space/thread_20261205_163815_d989/l1bc-1m-r3) 完成 `D-2-01` 正负例校验、正式 FP32 ONNX 重导出（`purpose="l1_no_cheat_bc_formal_cpu"`, `max_pt_ort_diff = 9.155e-5`）、真实 `.NET` ORT 100 次对齐（`maxDiff = 9.155e-5`）及 `21/21` L1 负例套件，全部 `PASS`。**

> **范围声明**：本报告产出正式百万级 L1 BC checkpoint（`checkpoint_step_012500.pt`）与 FP32 ONNX 模型（`mahjong_l1_bc_v1.onnx`），留出集指标与 ORT 对齐仅作为训练与部署产物证据。**无千术 PPO 微调、千局牌力对照、Unity Editor / Windows Player / Android 构建与设备验收及 V5 G2 / 上线验收均 `NOT_RUN`（另行处理，本报告不宣称上述未执行项通过）。**

---

## 1. 基线核对、环境与待审核文件

| 核对项 | 实测结果 |
|---|---|
| 指定基线与目标检出 | `D:/majiang-wt/ai_dev-m1-03-integrated-20261127` 实测 `ai_dev@2400a301d27d9591022970900ab765581e06efbb`（一致） |
| Bridge 独立工作树与分支 | `E:/agent-space/thread_20261205_163815_d989/worktree` / `mesh/task/thread_20261205_163815_d989` |
| 实际 HEAD | `2400a301d27d9591022970900ab765581e06efbb`（未执行 commit / push / merge / deploy） |
| 主工作区 `D:/majiang` | `chore/cleanup-step1-20261110@70f0ddc0c39cfad00df2cc9f1c0117e0a5d9b9c6`（保留既改 `doc/LONG_VALIDATION_TASK_TEMPLATE.md`、`dotnet/Directory.Build.props` 及未跟踪 `.agent_bridge/`、`default.json`，全程只读未触动） |
| R1 原件保留目录（只读） | `E:/agent-space/thread_20261205_163815_d989/l1bc-1m/`（保留 R1 数据集、checkpoint、两次中断日志 `05-train-stage1.log` / `05-train-stage1-r2.log`、首次导出失败 `07-export-onnx.log` 及修正后的 [task-card.md](file:///E:/agent-space/thread_20261205_163815_d989/l1bc-1m/task-card.md)） |
| R2 / R3 独占外置证据目录 | R2（14,000 局合规数据、两段训练及预检）：`E:/agent-space/thread_20261205_163815_d989/l1bc-1m-r2/`（R2 [task-card.md](file:///E:/agent-space/thread_20261205_163815_d989/l1bc-1m-r2/task-card.md)）；R3（`D-2-01` 导出校验、重导出正式 ONNX、`.NET` ORT 100 次与 L1 21 负例）：`E:/agent-space/thread_20261205_163815_d989/l1bc-1m-r3/` |
| 工具链与 ORT 版本 | `.NET SDK 8.0.426`（Runtime `8.0.32`、`Microsoft.ML.OnnxRuntime 1.24.4`）；`Python 3.11.18`（`-B` 只读复用 `E:/agent-space/thread_20261204_103842_4dee/scratch-py/venv/Scripts/python.exe`）、`torch 2.15.0+cpu`、`onnx 1.23.2`、`numpy 2.4.6`；R2 Python ORT 经 `PYTHONPATH=E:\agent-space\thread_20261205_163815_d989\py-ort124-pkg` 加载 `onnxruntime 1.24.4`（与 `.NET` 同版本，不修改 `103842_4dee` 原 venv） |
| 主机与共享资源边界 | Windows 10.0.19045 x64、i7-1260P (12C/16T)、15.73 GiB RAM、`E:` 可用 `296.07 GB`（R2 启动前）、`C:`（TEMP）可用 `13.03 GB`；兄弟任务 `thread_20261205_163817_b35c` 独立运行；无 Unity/Android 锁占用（等待 `0s <= 600s`） |

**Git Status 与待审核文件清单**（`git diff --check` 退出 `0`）：
- ` M` [dotnet/tools/CheatAiBatchRunner/DatasetExporter.cs](file:///E:/agent-space/thread_20261205_163815_d989/worktree/dotnet/tools/CheatAiBatchRunner/DatasetExporter.cs)（SHA `173ab126d6f827e74543d0e7b619b5d1719f54cf3909024af080dd21503ba841`）
- ` M` [dotnet/tools/CheatAiBatchRunner/ContractSamplesAndPpoFixtureExporter.cs](file:///E:/agent-space/thread_20261205_163815_d989/worktree/dotnet/tools/CheatAiBatchRunner/ContractSamplesAndPpoFixtureExporter.cs)（SHA `8ac0ec210cf6107ec872c665471ea825b43ae6214423c5dbdb5112c19af36315`）
- ` M` [tools/ai-training/export_l1_bc_onnx.py](file:///E:/agent-space/thread_20261205_163815_d989/worktree/tools/ai-training/export_l1_bc_onnx.py)（SHA `5b5e07fc164e7b91ed2ce8e636b648ac4a149e8231bc40d8af8f31398b8f3945`）
- `??` [doc/M3-06_L1_BC_1M_PRODUCTION_REPORT.md](file:///E:/agent-space/thread_20261205_163815_d989/worktree/doc/M3-06_L1_BC_1M_PRODUCTION_REPORT.md)（本报告）
- *(注：`dotnet/tools/CheatAiBatchRunner/OnnxPreflightRunner.cs` 已 `git checkout` 恢复为基线 `2400a301` 原件，不在 diff 中；未触碰任何 PPO 生产采样或领域规则源码。)*

---

## 2. 首轮缺陷逐条修复映射与验证证据

| 缺陷 ID / 级别 | 位置与根因 | R2 批量修复内容 | 验证命令、退出码与证据 |
|---|---|---|---|
| **`[D-1-01]` BLOCKER** | `DatasetExporter.cs:771` 在整局追加完成后才判断是否 `>= ShardMaxSamples`，导致 R1 `123/127` 分片超 `8192`（最大 `8288`） | 在 `DatasetExporter.AddEpisode` 写入 `splitBuf` 前统计本局授权行数 `episodeAuthorizedRows`：若单局 `> ShardMaxSamples` 直接 fail-closed 抛 `InvalidOperationException`；若 `splitBuf.Rows.Count > 0 && splitBuf.Rows.Count + episodeAuthorizedRows > ShardMaxSamples`，先 `FlushSplitShard(splitBuf)` 再写入本局；并在 `FlushSplitShard` 增加 `buf.Rows.Count > ShardMaxSamples` 守卫。保持单局完整、同组隔离与 PPO `PpoNextObsIndex` 分片内索引不变。同步在 `ContractSamplesAndPpoFixtureExporter.RunDatasetSelfTest` 增加 `ShardMaxSamples=5` 边界正例 `[5,3,3]` 与单局超限 fail-closed 负例 | 1. `--self-test-dataset-export` (`exit=0`, `hardCapPos=[5,3,3] hardCapNeg=rejected`, [01-self-test-dataset-export.log](file:///E:/agent-space/thread_20261205_163815_d989/l1bc-1m-r2/logs/01-self-test-dataset-export.log))<br>2. `--rounds 16 --shard-max-samples 200` (`exit=0`, `8` 分片, `0` 超限, [02-pre-bc-export.log](file:///E:/agent-space/thread_20261205_163815_d989/l1bc-1m-r2/logs/02-pre-bc-export.log))<br>3. R2 正式 `14,000` 局导出 + 流式 M2-04 校验 (`exit=0`, `128` 分片, **`0` 个超 `8192`**, 最大 `8192`, `1,031,845` BC, 在合规新数据上重跑 `6,250+6,250` 步与 ORT 全过) |
| **`[D-1-02]` BLOCKER** | R1 改动 `OnnxPreflightRunner.cs` 与 `export_l1_bc_onnx.py` 引入 `rel_tol` OR 放宽，导致 `legacy-strict-reference` (`+0.02` 漂移) 误过；Python `onnxruntime 1.32.0` 与 PyTorch 在 `-528.98` 处差 `1.2207e-4` | 1. `git checkout` 完全恢复 `OnnxPreflightRunner.cs` 至基线 `2400a301` 硬 `ReferenceTolerance = 1e-4f` 门限；`export_l1_bc_onnx.py` 恢复硬 `if diff > ABS_TOLERANCE` (`1e-4`) 门限。<br>2. 在独立目录 `py-ort124-pkg` 安装 `onnxruntime==1.24.4`（与 `.NET Microsoft.ML.OnnxRuntime 1.24.4` 同版本），Python 导出与 `.NET` ORT 均在硬 `<= 1e-4` 门限下实测 **`maxAbs = 9.1552734375e-5 <= 1e-4`**（`S04=6.10e-5`, `S10A=9.155e-5`） | 1. 复核 `legacy-strict-reference` (`exit=1`, `Reference diff exceeded tolerance (0.0001) on S04_ordinary_turn_added_kan: 0.020080566`, [01-legacy-strict-neg.log](file:///E:/agent-space/thread_20261205_163815_d989/l1bc-1m-r2/logs/01-legacy-strict-neg.log))<br>2. 复核 `legacy-missing-tolerance` (`exit=0`, `maxDiff=7.264E-008`, [01-legacy-missing-tol-pos.log](file:///E:/agent-space/thread_20261205_163815_d989/l1bc-1m-r2/logs/01-legacy-missing-tol-pos.log))<br>3. R2 正式导出 (`max_pt_ort_diff=9.155e-5`, `exit=0`, [07-export-onnx.log](file:///E:/agent-space/thread_20261205_163815_d989/l1bc-1m-r2/logs/07-export-onnx.log)) & `.NET` ORT 100 次 (`maxDiff=9.155E-005`, `exit=0`, [08-dotnet-ort.log](file:///E:/agent-space/thread_20261205_163815_d989/l1bc-1m-r2/logs/08-dotnet-ort.log))<br>4. 大值 logit 注入 `+1.5e-4` 导出负例拒绝 (`PYTORCH_ORT_DIFF_EXCEEDED`, [08-hard-1e4-neg.log](file:///E:/agent-space/thread_20261205_163815_d989/l1bc-1m-r2/logs/08-hard-1e4-neg.log)) |
| **`[D-1-03]` MAJOR** | `export_l1_bc_onnx.py` 硬编码 `purpose="l1_no_cheat_bc_short_train_cpu"` 与 `not formal full-scale training` 说明 | 为 `export_l1_bc_onnx.py` 新增 `--purpose`（默认保持 `"l1_no_cheat_bc_short_train_cpu"` 与原短跑 `disclaimer`）及 `--disclaimer`；当 `--purpose l1_no_cheat_bc_formal_cpu` 时自动生成仅覆盖 `>=1M` BC 教师样本、留出集与 `.NET` ORT 对齐的正式 `disclaimer`（显式排除 PPO/牌力/Player/Android/G2） | 1. 短烟测导出默认清单 (`purpose="l1_no_cheat_bc_short_train_cpu"`, SHA `003eb28d...`) + `.NET` ORT (`exit=0`, [02-pre-dotnet-ort-short.log](file:///E:/agent-space/thread_20261205_163815_d989/l1bc-1m-r2/logs/02-pre-dotnet-ort-short.log))<br>2. R2/R3 正式清单 (`purpose="l1_no_cheat_bc_formal_cpu"`, SHA `a89a54d5...`) 入 `.NET` ORT (`exit=0`)；短 ckpt 误用 `--purpose l1_no_cheat_bc_formal_cpu` 经 `D-2-01` 修复后已于 R3 被严格拒绝（`exit=1`） |
| **`[D-1-04]` MAJOR** | R1 报告及任务卡将内存压力写成已证实的重启根因、将 `SetProcessWorkingSetSizeEx`（实际 `peak_rss_mb` 仍达 `9,910 / 10,123 MB`）写成有效隔离、并将 M2-04 的 15 拒绝 + 1 良性接受写成 16 拒绝 | 保留 R1 全部原始日志；修正 [l1bc-1m/task-card.md](file:///E:/agent-space/thread_20261205_163815_d989/l1bc-1m/task-card.md) 与本报告：区分服务重启事实、`UNKNOWN` 原生退出、**未证实推断**及 `SetProcessWorkingSetSizeEx` API 对 `PeakWorkingSetSize` **无效/未证实**；R2 直接使用原样 `train_l1_bc.py` 命令；如实报告 M2-04 校验矩阵为 **`15` 拒绝 + `1` 良性目录接受**（`benign_tmp_results_dir_accepted -> ACCEPTED_AS_EXPECTED`） | 核对 R1 [05-train-stage1-r3.log](file:///E:/agent-space/thread_20261205_163815_d989/l1bc-1m/logs/05-train-stage1-r3.log) (`ba8dc2b5...`) / [06-train-stage2.log](file:///E:/agent-space/thread_20261205_163815_d989/l1bc-1m/logs/06-train-stage2.log) (`af510de2...`) 与 R2 [02-pre-m204-verify.stdout.json](file:///E:/agent-space/thread_20261205_163815_d989/l1bc-1m-r2/logs/02-pre-m204-verify.stdout.json) (`e46d6020...`, `15` 拒绝 + `1` 通过) |
| **`[D-2-01]` MAJOR** *(二轮新增)* | `export_l1_bc_onnx.py` 在 R2 支持 `--purpose l1_no_cheat_bc_formal_cpu` 时未校验 checkpoint 绑定的真实独立数据集资格，导致 16 局 / `1,295` 样本短 ckpt 可标为正式百万级通过 | 在 `export_l1_bc_onnx.py` 限定 `ALLOWED_EXPORT_PURPOSES = {"l1_no_cheat_bc_short_train_cpu", "l1_no_cheat_bc_formal_cpu"}`；当指定 `l1_no_cheat_bc_formal_cpu` 时，发布前执行 `_validate_formal_export_eligibility`：校验 `dataset_identity`（64 位十六进制 `dataset_manifest_sha256`、非空 `shard_sha256s`、`split_accounting` 严格含 `train`/`val`/`test`、各字段为严格非负 `int` 且非 `bool`、`total_samples - bc_eligible_ordinary_samples == excluded_total`、三套 split 均非空、三套 split `bc_eligible_ordinary_samples` 之和 **`>= 1,000,000`**，不将重复采样的 `samples_seen` 或 `model_id` 当独立样本），不达标则 fail-closed 报错并不建输出目录 | 1. 同一短 ckpt 默认导出 (`exit=0`, `purpose="l1_no_cheat_bc_short_train_cpu"`, `short-default/model_manifest.v1.json` SHA `003eb28d...`, [01-short-default.log](file:///E:/agent-space/thread_20261205_163815_d989/l1bc-1m-r3/logs/01-short-default.log))<br>2. 同一短 ckpt 指定 `--purpose l1_no_cheat_bc_formal_cpu` (`exit=1`, `FORMAL_EXPORT_DATASET_INELIGIBLE`, 未生成输出目录, [02-short-as-formal-neg.log](file:///E:/agent-space/thread_20261205_163815_d989/l1bc-1m-r3/logs/02-short-as-formal-neg.log))<br>3. 额外负例：未知 purpose 别名 (`exit=1`)、在 `1,295` 样本 ckpt 上伪造 `samples_seen=2,000,000` (`exit=1`)、将 `split_accounting` 字段改为 `bool` (`exit=1`, [02-d201-extra-negs.log](file:///E:/agent-space/thread_20261205_163815_d989/l1bc-1m-r3/logs/02-d201-extra-negs.log))<br>4. R2 正式 ckpt 重新导出到 [l1bc-1m-r3/exported-onnx](file:///E:/agent-space/thread_20261205_163815_d989/l1bc-1m-r3/exported-onnx) + `.NET` ORT 100 次 + L1 `21/21` 负例全 `exit=0` |

---

## 3. R2 预检与受影响回归汇总（全部基于 R2 最终源码）

| 检查项 | 实际命令（工作目录 `worktree`） | 退出码 | 实测结果与证据 (`l1bc-1m-r2/`) |
|---|---|---:|---|
| Release 构建 | `D:\game_dev_tools\dotnet\dotnet.exe build dotnet\tools\CheatAiBatchRunner\CheatAiBatchRunner.csproj -c Release --nologo` | **0** | `0 warnings, 0 errors`；`CheatAiBatchRunner.dll` SHA `9e51c8bf739df7c76cd4879a97e8319e98a7a5612c63bc99c75211c09ad7b9fc`（`logs/01-build-release.log`） |
| 批跑器 4 项自检 | `--self-test-dataset-export` / `--self-test-export-coordinator` / `--self-test-onnx-paired` / `--self-test-model-reference-schema` | **0/0/0/0** | `hardCapPos=[5,3,3] hardCapNeg=rejected`、`slowHeadWaits=7`、配对全套负例与 schema 自检均过（`logs/01-self-test-*.log`） |
| M2-04 短跑与负例矩阵 | `--rounds 16 --shard-max-samples 200` + `verify_m204_dataset.py --run-negative-tests` | **0 / 0** | `16` 局 / `1,295` 样本 / `8` 分片（`0` 超 `200`）；**`15` 项预期拒绝 + `1` 项良性目录接受**（`logs/02-pre-m204-verify.stdout.json` SHA `e46d6020...`） |
| L1 21 项负例套件 | `verify_l1_bc_pipeline.py`（`PYTHONPATH=...py-ort124-pkg`） | **0** | **`21 / 21` PASS**（`preflight/l1-negative-report.json` SHA `9e0bff698958b466e12675bc27884a076997bdff2129873a95043662a34a918e`） |
| .NET 单元测试 | `Mahjong.Ai.Tests` & `Mahjong.LocalHost.Tests` (`-c Release`) | **0 / 0** | **`482 / 482` PASS** & **`295 / 295` PASS**（0 failed, 0 skipped，`logs/02-mahjong-*-tests.log`） |

---

## 4. R2 百万级合规数据导出与流式校验（`PASS`）

```powershell
# 1. R2 单次导出 14,000 局（硬分片上限 8,192，4 小时上限，30s 心跳）
D:\game_dev_tools\dotnet\dotnet.exe exec dotnet\tools\CheatAiBatchRunner\bin\Release\net8.0\CheatAiBatchRunner.dll `
  --export-dataset `
  --output E:\agent-space\thread_20261205_163815_d989\l1bc-1m-r2\datasets\basic-l1-1m-v1 `
  --rounds 14000 --seed 20261204 `
  --seat-profiles baseline-basic,baseline-basic,baseline-basic,baseline-basic `
  --character-ids octopus,octopus,octopus,octopus `
  --disable-ai-cheats --authorized-seats all `
  --shard-max-samples 8192 --split-ratios 0.8,0.1,0.1 `
  --export-workers 16 --round-timeout-seconds 60 --overall-timeout-minutes 240

# 2. 流式 M2-04 校验
E:\agent-space\thread_20261204_103842_4dee\scratch-py\venv\Scripts\python.exe -B tools\ai-training\verify_m204_dataset.py `
  --bc-dataset E:\agent-space\thread_20261205_163815_d989\l1bc-1m-r2\datasets\basic-l1-1m-v1 `
  --timeout-seconds 600 --heartbeat-seconds 30
```

- **执行结果**：导出耗时 **`1h35m37s`**（`exit=0`，[03-export-14000.log](file:///E:/agent-space/thread_20261205_163815_d989/l1bc-1m-r2/logs/03-export-14000.log)）；流式校验耗时 **`3m41s`**（`exit=0`，7 次 stderr 心跳，[04-verify-m204.stdout.json](file:///E:/agent-space/thread_20261205_163815_d989/l1bc-1m-r2/logs/04-verify-m204.stdout.json) SHA `5ab8fbbdb920bb6d76ce635b409c3e28e685a107b48f3f9e3ee043dc192e5db2`）。
- **硬上限与计数**：`SHARD_COUNT = 128`，**`OVERSIZED_COUNT (> 8192) = 0`**，最大分片 `8192`（`train-00050`, `train-00091`, `test-00009`, `train-00072`），最小分片 `3411`（`train-00101`）；磁盘总计 `2,189,267,991 B`（`.npz` `200,857,630 B` + `.records.jsonl` `1,986,843,686 B`）。
- **哈希**：[dataset_manifest.json](file:///E:/agent-space/thread_20261205_163815_d989/l1bc-1m-r2/datasets/basic-l1-1m-v1/dataset_manifest.json)（`1,542,601 B`）SHA-256 `e7e686f5e437731458a97f0a0b58820c065255d1786a0358f9ac70fb4e5cc611`；[sha256.txt](file:///E:/agent-space/thread_20261205_163815_d989/l1bc-1m-r2/datasets/basic-l1-1m-v1/sha256.txt)（`24,074 B`）SHA-256 `66fbbcbd44a5b1fe1b6a2ca3f01d470ff345788d0981470d5eb53b4b6134e0d8`。

| Split | 组数 / 局数 / 基础种子 | 总样本与 BC 资格数 | 排除数 | 分片数及单片行数范围 |
|---|---:|---:|---:|---|
| `train` | `11,222 / 11,222 / 11,222` | **`826,804`** | `0` | `102`（`train-00000` `8,107` .. `train-00101` `3,411`, `max=8,192`） |
| `val` | `1,367 / 1,367 / 1,367` | **`101,405`** | `0` | `13`（`val-00000` `8,107` .. `val-00012` `3,695`, `max=8,184`） |
| `test` | `1,411 / 1,411 / 1,411` | **`103,636`** | `0` | `13`（`test-00000` `8,184` .. `test-00012` `5,693`, `max=8,192`） |
| **合计** | **`14,000 / 14,000 / 14,000`** | **`1,031,845`** | **`0`** | **`128` 分片，0 个超 8,192** |

---

## 5. R2 CPU Memmap 两段训练、断点恢复与留出集评估（`PASS`）

直接执行标准 `train_l1_bc.py` 命令（不使用无效的 `wscap` 封装；`batch=256`, `eval_batch=512`, `lr=0.001`, `wd=0.0001`, `seed=20261204`, `num-threads=4`, `--memmap-dir`, `--overall-timeout-seconds 5400`, `--heartbeat-seconds 30`）：

| 阶段 | 退出码 / 墙钟 | 分段耗时 (`load` / `eval_pre` / `train` / `eval_post`) | 吞吐 (`steps/s` / `samples/s`) | 峰值 RSS (`MB`) | 参数更新 / 恢复探针 / 摘要 SHA | Checkpoint 路径、大小与 SHA-256 |
|---|---:|---|---|---:|---|---|
| **Stage 1** (`0 -> 6,250`) | **0** / `3502.05s` (`58m29s`) | `283.42s / 282.43s / 2685.91s / 243.65s` | `2.327 / 595.70` | `8,593.10` | `param_l2_delta = 45.810444`；`suit_isolation = 0.0`；[train_summary.json](file:///E:/agent-space/thread_20261205_163815_d989/l1bc-1m-r2/train-stage1/train_summary.json) `9e9c3cb7...` | `train-stage1/checkpoint_step_006250.pt` (`8,037,486 B`)<br>`0b241066c5144241f462e7d67c5d211cf32f87e24b5653ac8c52fff06b305dad` |
| **Stage 2** (`6,250 -> 12,500`) | **0** / `2641.56s` (`44m07s`) | `275.80s / 316.23s / 1812.92s / 224.98s` | `3.4475 / 882.56` | `8,673.73` | `probe_restore_max_abs_diff = 0.0`；`post_resume_param_l2_delta = 30.118619`；[resume_summary.json](file:///E:/agent-space/thread_20261205_163815_d989/l1bc-1m-r2/train-stage2/resume_summary.json) `a23d2edb...` | `train-stage2/checkpoint_step_012500.pt` (`8,037,614 B`)<br>`5c89cbe091066107636777ece44e8899748578db79c05b8b685f6dcdb52739cd` |

*(注：R2 两次训练后 `tmp/memmap/` 自动清空；因 Stage 1/2 之间服务曾发生一次重启，Stage 2 实际执行于 `11:16:13`–`12:00:20`，且 Stage 1/2 均完整退出 `0`，无训练中途中断。)*

**留出集评估（R2 合规数据集全量分母）**：

| Split（分母） | 初训前 (`step 0`) | Stage 1 后 (`step 6,250`) | Stage 2 恢复前校验 (`step 6,250`) | Stage 2 续训后 (`step 12,500`) |
|---|---:|---:|---:|---:|
| `train` (`826,804`) | loss `2.0978` / acc **`23.42%`** (`193,640`) | loss `0.4735` / acc **`85.88%`** (`710,040`) | `0.4735` / `85.88%` (`710,040`) | loss **`0.3521`** / acc **`87.24%`** (`721,333`) |
| `val` (`101,405`) | loss `2.0999` / acc **`23.35%`** (`23,674`) | loss `0.4791` / acc **`85.79%`** (`86,997`) | `0.4791` / `85.79%` (`86,997`) | loss **`0.3551`** / acc **`87.18%`** (`88,409`) |
| `test` (`103,636`) | loss `2.1009` / acc **`23.16%`** (`24,005`) | loss `0.4751` / acc **`85.87%`** (`88,996`) | `0.4751` / `85.87%` (`88,996`) | loss **`0.3518`** / acc **`87.35%`** (`90,526`) |

---

## 6. R3 正式 FP32 ONNX 重导出、`.NET` ORT 100 次对齐与 L1 负例回归（`PASS`）

```powershell
# 1. 在 R3 独占目录使用 onnxruntime 1.24.4 重新导出正式百万级 ONNX（绑定 R2 合规 checkpoint）
$env:PYTHONPATH = "E:\agent-space\thread_20261205_163815_d989\py-ort124-pkg"
E:\agent-space\thread_20261204_103842_4dee\scratch-py\venv\Scripts\python.exe -B tools\ai-training\export_l1_bc_onnx.py `
  --checkpoint E:\agent-space\thread_20261205_163815_d989\l1bc-1m-r2\train-stage2\checkpoint_step_012500.pt `
  --output-dir E:\agent-space\thread_20261205_163815_d989\l1bc-1m-r3\exported-onnx `
  --expected-model-id mahjong-l1-bc-1m-v1 `
  --expected-checkpoint-sha256 5c89cbe091066107636777ece44e8899748578db79c05b8b685f6dcdb52739cd `
  --purpose l1_no_cheat_bc_formal_cpu

# 2. 真实 .NET ORT 100 次对齐与压测（硬 1e-4 门限）
D:\game_dev_tools\dotnet\dotnet.exe exec dotnet\tools\CheatAiBatchRunner\bin\Release\net8.0\CheatAiBatchRunner.dll `
  --preflight-onnx `
  --output E:\agent-space\thread_20261205_163815_d989\l1bc-1m-r3\dotnet-ort `
  --model-dir E:\agent-space\thread_20261205_163815_d989\l1bc-1m-r3\exported-onnx `
  --iterations 100

# 3. 复跑 L1 21 项负例套件
E:\agent-space\thread_20261204_103842_4dee\scratch-py\venv\Scripts\python.exe -B tools\ai-training\verify_l1_bc_pipeline.py `
  --repo-root . `
  --python-exe E:\agent-space\thread_20261204_103842_4dee\scratch-py\venv\Scripts\python.exe `
  --dotnet-exe D:\game_dev_tools\dotnet\dotnet.exe `
  --dataset-dir E:\agent-space\thread_20261205_163815_d989\l1bc-1m-r2\preflight\bc-smoke `
  --checkpoint E:\agent-space\thread_20261205_163815_d989\l1bc-1m-r2\preflight\train2\checkpoint_step_000012.pt `
  --exported-model-dir E:\agent-space\thread_20261205_163815_d989\l1bc-1m-r3\short-default `
  --output-json E:\agent-space\thread_20261205_163815_d989\l1bc-1m-r3\l1-negative-report.json
```

- **R3 正式 ONNX 导出（`exit=0`，[03-export-formal-onnx.log](file:///E:/agent-space/thread_20261205_163815_d989/l1bc-1m-r3/logs/03-export-formal-onnx.log)）**：
  - [mahjong_l1_bc_v1.onnx](file:///E:/agent-space/thread_20261205_163815_d989/l1bc-1m-r3/exported-onnx/mahjong_l1_bc_v1.onnx)（`1,368,262 B`, `< 6 MB`）SHA-256 `1fa193e791bbb7203b68dd211460beb065b5aff9921a305446f0d15440e865f4`
  - [model_manifest.v1.json](file:///E:/agent-space/thread_20261205_163815_d989/l1bc-1m-r3/exported-onnx/model_manifest.v1.json)（`16,781 B`，`purpose="l1_no_cheat_bc_formal_cpu"`, `onnxruntime="1.24.4"`, `dataset_manifest_sha256="e7e686f5e437731458a97f0a0b58820c065255d1786a0358f9ac70fb4e5cc611"`）SHA-256 `a89a54d5b9ad88be0d4ec8aa8fe107434727a9d2b8d7fe560791b8cf2dab2c5d`
  - [reference_outputs.v1.json](file:///E:/agent-space/thread_20261205_163815_d989/l1bc-1m-r3/exported-onnx/reference_outputs.v1.json)（`66,289 B`）SHA-256 `8e9e6d9fcc7572d6934bc405fdd4b9de8f00b36a3d79f1166934a79637886ee6`
  - PyTorch vs Python ORT `1.24.4`：**`max_pt_ort_diff = 9.1552734375e-5 <= 1e-4`**
- **R3 `.NET` ORT 真实对齐（`exit=0`，[04-dotnet-ort.log](file:///E:/agent-space/thread_20261205_163815_d989/l1bc-1m-r3/logs/04-dotnet-ort.log)）**：
  - [onnx-preflight-summary.json](file:///E:/agent-space/thread_20261205_163815_d989/l1bc-1m-r3/dotnet-ort/onnx-preflight-summary.json) SHA-256 `0a619ed8133ec653dff5297c22354b2eca8085bade9b46c837ff94d99be556bc`
  - `.NET` ORT `1.24.4.0` vs PyTorch 参考：**`global_max_abs_diff = 9.1552734375e-5 <= 1e-4`**，12 有效 + 2 边界 + 19 内置负例 + `PAIR-01` 逐位一致 + 14 样本 mask/原候选身份全一致 + M2-03 调度与实桌 136 牌守恒通过；`coldMs=127.598`, 前向 P50/P95/P99=`0.339/0.376/0.383 ms`, E2E P50/P95/P99=`0.542/0.828/0.907 ms`（`1632 B/call`）。
- **R3 L1 21 项负例套件（`exit=0`，[05-l1-negatives.log](file:///E:/agent-space/thread_20261205_163815_d989/l1bc-1m-r3/logs/05-l1-negatives.log)）**：
  - **`21 / 21` PASS**，报告 [l1-negative-report.json](file:///E:/agent-space/thread_20261205_163815_d989/l1bc-1m-r3/l1-negative-report.json) SHA-256 `9e0bff698958b466e12675bc27884a076997bdff2129873a95043662a34a918e`。

---

## 7. `NOT_RUN` 与边界声明

- 无千术 PPO 微调、千局牌力对照、Unity Editor / Windows Player、Android 构建与真机验收及 V5 G2 / 上线验收均 **`NOT_RUN`**（另行处理，不作为本任务验收或阻塞）。
