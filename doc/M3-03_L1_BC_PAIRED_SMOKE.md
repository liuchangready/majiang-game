# M3-03：M3-01 L1 BC ONNX 模型与 M3-02 `.NET` 真配对短跑验证报告

日期：2026-12-04。结论：**M3-01 已训练 L1 BC ONNX 模型（`mahjong-l1-bc-short-v1`）与 M3-02 `.NET` `CheatAiBatchRunner --run-pairs` 真配对入口串联短跑验证 PASS（固定 2 组种子 / 16 局全通过）**。

> **范围声明**：本报告仅证明 M3-01 导出的 ONNX 模型与 M3-02 `.NET` LocalHost 配对批跑链路在无千术模式下端到端接通、开局前校验与负例拒绝有效、逐局守恒与回执对账完整。**本轮未执行百万级训练、PPO、正式千局对战、Unity/Windows Player/Android 产品接入或牌力/G2 验收；不得以 2 组短跑净分宣称牌力或 M3 正式效果门槛通过。**

---

## 1. 基线、工作树与独占输出边界

| 项目 | 实测值 |
|---|---|
| 指定基线 | `ai_dev@3a4f8a9c1c77eaa4309d894cfc39175e818cc7cd`（检出 `D:/majiang-wt/ai_dev-m1-03-integrated-20261127`，实测分支 `ai_dev`、HEAD `3a4f8a9c1c77eaa4309d894cfc39175e818cc7cd`，一致且未改动） |
| 隔离任务工作树 | `E:/agent-space/thread_20261204_145121_3120/worktree` |
| 任务分支 / HEAD | `mesh/task/thread_20261204_145121_3120` / `3a4f8a9c1c77eaa4309d894cfc39175e818cc7cd`（`Merge thread_20261204_103842_4dee`） |
| 主仓 `D:/majiang` 与其他工作树 | 未读取写入或清理，保持原状 |
| 独占输出与 staging 根 | `E:/agent-space/thread_20261204_145121_3120/m303-evidence`（工作树内仅新增本报告，未修改源码与配置） |
| 长验证任务卡 | `E:/agent-space/thread_20261204_145121_3120/m303-evidence/task-card.md` |
| 运行环境 | `.NET SDK 8.0.426`（`D:/game_dev_tools/dotnet/dotnet.exe`，Runtime `8.0.32`）、Windows 10 X64、`Microsoft.ML.OnnxRuntime 1.24.4` (`CPUExecutionProvider`) |
| 锁、心跳与超时策略 | 纯 `.NET` 无 Unity/Android 资源占用（未持 Unity 锁）；`CheatAiBatchRunner` 使用输出目录 `.paired-run.lock` 独占锁、30 秒内置心跳、单局 60s / 总计 10m 有界超时及 staging 原子发布 |

---

## 2. 冻结输入与源产物哈希核验

所有输入在实跑前独立计算 SHA-256 并与期望值逐字匹配；M3-01 源目录全程只读，负例仅对 `m303-evidence/staging/` 下的副本做篡改。

| 冻结输入项 | 路径 | 大小 (B) | 实测 SHA-256 |
|---|---|---:|---|
| M3-01 ONNX 模型（只读） | `E:/agent-space/thread_20261204_103842_4dee/review-r2-1796361974942/onnx/mahjong_l1_bc_v1.onnx` | 1,368,262 | `32e5cc65104236c36b0b80fa81368fbc99418309f978c4cee1dfe7893a88acd4` |
| M3-01 模型清单（只读） | `E:/agent-space/thread_20261204_103842_4dee/review-r2-1796361974942/onnx/model_manifest.v1.json` | 5,626 | `5b95745a9f5e1dfd58a7142398f97dc8ee515069a223fe44452151899642a860` |
| M3-01 参考输出（只读） | `E:/agent-space/thread_20261204_103842_4dee/review-r2-1796361974942/onnx/reference_outputs.v1.json` | 66,424 | `cabda8725d283575fc72bf3cd5411b87172968001fa3fe08a7ebff6c9bfb7351` |
| 冻结张量合同清单 | `tests/ai-tensor-contract-v1/manifest.v1.json` | — | `3b36bb2a5e12beb61893dab118855f0e7315f1d186739ef486516f4a7fdce0a1` |

模型清单核验关键字段：`schema_version = ai-model-manifest-v1`、`model_id = mahjong-l1-bc-short-v1`、`purpose = l1_no_cheat_bc_short_train_cpu`、`contract = (ai-tensor-contract-v1, layout=1, feature=1, capability=1, ruleset=v5-riichi-standard-1)`、`dtype = float32`、`opset_version = 17`。

---

## 3. Release 构建、ONNX 预检与正负例矩阵

### 3.1 Release 构建与已有 ONNX 预检正例

| 检查项 | 实际命令（工作目录 `worktree`） | 原生退出码 | 实测结果与计数 | 原始日志 / 摘要 |
|---|---|---:|---|---|
| Release 构建 | `D:\game_dev_tools\dotnet\dotnet.exe build dotnet/tools/CheatAiBatchRunner/CheatAiBatchRunner.csproj -c Release --nologo` | **0** | 0 warnings, 0 errors；生成 `dotnet/tools/CheatAiBatchRunner/bin/Release/net8.0/CheatAiBatchRunner.dll` | `logs/build-release.log` (`35cacdfc...`) |
| M3-02 ONNX 配对自测 | `D:\game_dev_tools\dotnet\dotnet.exe exec dotnet\tools\CheatAiBatchRunner\bin\Release\net8.0\CheatAiBatchRunner.dll --self-test-onnx-paired` | **0** | `PASS onnx paired self-test`（含开局前负例、输出保护、故障回退、软超时丢弃、20s 权威超时默认、136 牌/10 万分守恒与关局释放） | `logs/self-test-onnx-paired.log` (`8ae1383b...`) |
| M3-01 真模型 ONNX 预检 | `D:\game_dev_tools\dotnet\dotnet.exe exec dotnet\tools\CheatAiBatchRunner\bin\Release\net8.0\CheatAiBatchRunner.dll --preflight-onnx --output E:\agent-space\thread_20261204_145121_3120\m303-evidence\preflight-m301 --model-dir E:\agent-space\thread_20261204_103842_4dee\review-r2-1796361974942\onnx --iterations 25` | **0** | `M205_ONNX_PREFLIGHT_PASS`：12 有效 + 2 边界负例全过，PAIR-01 逐位一致，`maxDiff=2.384e-7`，M2-03 调度 + 实桌（`seat0` 采纳 `25/39`、136 牌守恒）通过；25 次前向 P50/P99=`1.296/1.893 ms`，E2E P50/P99=`4.386/8.628 ms`（`coldLoadMs=185.494`） | `logs/preflight-m301.log` (`fb10dd48...`)；`preflight-m301/onnx-preflight-summary.json` (`c9b07886...`) |

### 3.2 `--run-pairs` 开局前负例矩阵（均使用 M3-01 产物或独占副本）

所有负例均以 Release `CheatAiBatchRunner --run-pairs 1` 真实执行，全部在开局前被拒绝（非零退出）且**未产生任何有效运行产物**：

| 负例名称 | 篡改/非法条件 | 原生退出码 | 实测拒绝信息 | 输出目录/产物保护 | 日志与 SHA-256 |
|---|---|---:|---|---|---|
| `neg-wrong-onnx-sha` | 副本 `model_manifest.v1.json` 中 `onnx_artifact.sha256` 改为全 `0`（UTF-8 无 BOM） | **1** | `ERROR: ONNX model SHA-256 mismatch: expected=0000... actual=32e5cc65...` | 目标目录 `neg-out-wrong-onnx-sha` 未创建 (`False`) | `logs/neg-wrong-onnx-sha.log` (`530b8932...`) |
| `neg-wrong-onnx-bytes` | 副本 `mahjong_l1_bc_v1.onnx` 首字节翻转 `0xFF`，保留原清单 | **1** | `ERROR: ONNX model SHA-256 mismatch: expected=32e5cc65... actual=4cfba51e...` | 目标目录 `neg-out-wrong-onnx-bytes` 未创建 (`False`) | `logs/neg-wrong-onnx-bytes.log` (`f757f51c...`) |
| `neg-wrong-contract-sha` | 副本 `model_manifest.v1.json` 中 `contract_manifest_sha256` 改为全 `f` | **1** | `ERROR: Frozen tensor contract manifest SHA-256 mismatch: expected=ffff... actual=3b36bb2a...` | 目标目录 `neg-out-wrong-contract-sha` 未创建 (`False`) | `logs/neg-wrong-contract-sha.log` (`1acac9b4...`) |
| `neg-wrong-contract-ver` | 副本 `model_manifest.v1.json` 中 `contract.layout_version` 改为 `99` | **1** | `ERROR: Frozen tensor contract version mismatch in model manifest: got (ai-tensor-contract-v1, layout=99, feature=1, capability=1)...` | 目标目录 `neg-out-wrong-contract-ver` 未创建 (`False`) | `logs/neg-wrong-contract-ver.log` (`7be69f95...`) |
| `neg-wrong-role-control` | 合法 M3-01 模型，`--control-profile onnx-cpu` | **2** | `ERROR: ONNX paired runner only supports a model profile on --candidate-profile; --control-profile ('onnx-cpu') and --opponent-profile ('baseline-basic') must be non-model profiles.` | 目标目录 `neg-out-wrong-role-control` 未创建 (`False`) | `logs/neg-wrong-role-control.log` (`fcf3d302...`) |
| `neg-missing-disable-cheats` | 合法 M3-01 模型，省略 `--disable-ai-cheats` | **2** | `ERROR: ONNX paired runner requires --disable-ai-cheats (no-cheat contract: all 4 seats must disable AI cheats).` | 目标目录 `neg-out-missing-disable-cheats` 未创建 (`False`) | `logs/neg-missing-disable-cheats.log` (`ef75fe2c...`) |
| `neg-occupied-output` | 目标输出目录预先写入 `sentinel.txt` | **2** | `ERROR: paired output was not published: Output directory is already occupied` | 仅存 `sentinel.txt`，SHA-256 `4777a8a8e6d13d384043f11cbbda5494c4b0084911ba4314b2eb7a915a998c80` 保持不变 | `logs/neg-occupied-output.log` (`4b2cce2c...`) |

> 注：最初用 PowerShell 5.1 `Set-Content -Encoding UTF8` 生成篡改清单时带入 UTF-8 BOM（`0xEF`），导致解析阶段即以 exit 1 失败；随后改为 UTF-8 无 BOM 重新运行并精确命中上述 SHA-256 与合同版本校验。

---

## 4. 固定种子真配对短跑实测（`--run-pairs 2`）

### 4.1 可重现执行命令

```powershell
D:\game_dev_tools\dotnet\dotnet.exe exec dotnet\tools\CheatAiBatchRunner\bin\Release\net8.0\CheatAiBatchRunner.dll `
  --run-pairs 2 `
  --seed 20261204 `
  --candidate-profile onnx-cpu `
  --control-profile baseline-basic `
  --opponent-profile baseline-basic `
  --character-ids octopus,octopus,octopus,octopus `
  --ruleset-version 1 `
  --disable-ai-cheats `
  --model-manifest E:\agent-space\thread_20261204_103842_4dee\review-r2-1796361974942\onnx\model_manifest.v1.json `
  --contract-manifest tests\ai-tensor-contract-v1\manifest.v1.json `
  --onnx-intra-op-threads 1 `
  --onnx-inter-op-threads 1 `
  --round-timeout-seconds 60 `
  --overall-timeout-minutes 10 `
  --output E:\agent-space\thread_20261204_145121_3120\m303-evidence\paired-smoke-run
```

### 4.2 全局摘要与配对分组结果

- **原生退出码**：**0**（总耗时 `53,469 ms`；30s 心跳正常输出 `executed=8/16`）
- **配对与局数分母**：`requestedPairs=2`、`completePairs=2`、`failedPairs=0`、`timeoutPairs=0`、`notRunPairs=0`、`partialPairs=0`；`executedRounds=16`、`completeRounds=16`、`failedRounds=0`、`timeoutRounds=0`、`notRunRounds=0`、`reconciliationPassed=True`。
- **会话生命周期**：`sessionsCreated=1`、`sessionsDisposed=1`（`sessionDisposed=True`），`coldLoadMs=68.6122`，`warmupRuns=3`（`warmupMaxMs=6.5241`）。
- **每组 8 腿与描述性短跑净分（非牌力/门槛结论）**：

| 配对组 | `pairSeed` | 完成腿数（候选 / 对照） | 失败 / 超时 / 未运行 | 候选席四局总分 | 对照席四局总分 | 配对净分差 (`cand - ctrl`) |
|---|---|---:|---:|---:|---:|---:|
| `pair-0001` | `2775060637386200101` | 8 / 8（4 + 4） | 0 / 0 / 0 | 98,700 | 102,700 | `-4,000` |
| `pair-0002` | `8024208556372238853` | 8 / 8（4 + 4） | 0 / 0 / 0 | 91,000 | 114,000 | `-23,000` |
| **合计 / 描述统计** | `--seed 20261204` | **16 / 16 腿** | **0 / 0 / 0** | — | — | **描述均值 `-13,500`**（配对 t 95% CI `[-134,208.94, 107,208.94]`，样本仅 2 组，`df=1`，**不用于牌力判定**） |

### 4.3 行为、模型前向、回退/超时与守恒汇总

| 维度 | 候选组 (`onnx-cpu`, 8 局目标席 + 24 席次对手) | 对照组 (`baseline-basic`, 8 局目标席 + 24 席次对手) | 核对结论 |
|---|---:|---:|---|
| 目标席普通决策窗口数 | 128 | 125 | 每局均由权威驱动完成 |
| 调度器模型请求 / 成功数 | `128 / 128` | `0 / 0`（`inferenceMetrics=null`） | 候选席每窗真实前向，Basic 零模型请求 |
| 模型选择 / 权威合法回执 (`accepted`) | `128 / 128`（缺回执字段 `0`） | `0 / 0` | 所有模型提交均有 `requestId`、`receiptStatus`、`eventSeq` 与 `authoritativeStateVersionAfter` |
| 对手席模型请求 / 模型决策 | `0 / 0`（对手 `418` 次全启发式） | `0 / 0`（全部 `520` 次全启发式） | 模型仅绑定到目标轮转席，四席隔离 |
| 模型拒绝 / 回退 / 策略降级 / 权威默认超时 | `0 / 0 / 0 / 0` | `0 / 0 / 0 / 0` | 软超时 `0`、后端错/NaN 回退 `0`、迟到/失效丢弃 `0`、关局残留槽 `0` |
| 136 牌实体守恒 | 8 / 8 局 PASS (`wallAssigned=136`, `errors=[]`) | 8 / 8 局 PASS (`wallAssigned=136`, `errors=[]`) | 16 / 16 局通过 |
| 100,000 点数守恒（四席终分 + 立直棒×1000） | 8 / 8 局 PASS | 8 / 8 局 PASS | 16 / 16 局通过 |
| AI 千术消费与余额（`--disable-ai-cheats`） | `0` 点消费，全席余额 `120` | `0` 点消费，全席余额 `120` | `2,132` 条决策中 `cheat accepted = 0`、`cheatsEnabled = false` |

### 4.4 逐局明细（16 / 16 局全量记录）

| `roundId` | 目标席 | 候选/对照 | 状态 | 终局结果 | 四席终分 `[0,1,2,3]` | 场供立直棒 | 136牌 / 10万点 / 0千术 | 目标席模型前向与回执 / Basic 启发式 | 耗时 (ms) |
|---|---:|---|---|---|---|---:|---|---|---:|
| `pair-0001-r0-candidate-r1` | 0 | `onnx-cpu` | complete | Ron | `[25000,31200,24000,19800]` | 0 | PASS / PASS / PASS | 模型请求 `20` / 成功 `20` / 合法回执 `20`（回退 0 / 超时 0） | 3,375 |
| `pair-0001-r0-control-r1` | 0 | `baseline-basic` | complete | Ron | `[24000,32200,24000,19800]` | 0 | PASS / PASS / PASS | 零模型请求 (`null`)；启发式回执 `18` | 2,733 |
| `pair-0001-r1-candidate-r1` | 1 | `onnx-cpu` | complete | Ron | `[30800,25000,20200,24000]` | 0 | PASS / PASS / PASS | 模型请求 `20` / 成功 `20` / 合法回执 `20`（回退 0 / 超时 0） | 4,441 |
| `pair-0001-r1-control-r1` | 1 | `baseline-basic` | complete | Ron | `[24000,28000,25000,23000]` | 0 | PASS / PASS / PASS | 零模型请求 (`null`)；启发式回执 `16` | 2,866 |
| `pair-0001-r2-candidate-r1` | 2 | `onnx-cpu` | complete | Tsumo | `[28900,23700,23700,23700]` | 0 | PASS / PASS / PASS | 模型请求 `13` / 成功 `13` / 合法回执 `13`（回退 0 / 超时 0） | 3,255 |
| `pair-0001-r2-control-r1` | 2 | `baseline-basic` | complete | Tsumo | `[28900,23700,23700,23700]` | 0 | PASS / PASS / PASS | 零模型请求 (`null`)；启发式回执 `14` | 3,256 |
| `pair-0001-r3-candidate-r1` | 3 | `onnx-cpu` | complete | ExhaustiveDraw | `[25000,25000,25000,25000]` | 0 | PASS / PASS / PASS | 模型请求 `23` / 成功 `23` / 合法回执 `23`（回退 0 / 超时 0） | 4,842 |
| `pair-0001-r3-control-r1` | 3 | `baseline-basic` | complete | ExhaustiveDraw | `[24000,24000,24000,27000]` | 1 | PASS / PASS / PASS | 零模型请求 (`null`)；启发式回执 `21` | 4,256 |
| `pair-0002-r0-candidate-r1` | 0 | `onnx-cpu` | complete | Tsumo | `[21000,34000,22000,23000]` | 0 | PASS / PASS / PASS | 模型请求 `18` / 成功 `18` / 合法回执 `18`（回退 0 / 超时 0） | 3,492 |
| `pair-0002-r0-control-r1` | 0 | `baseline-basic` | complete | Tsumo | `[44000,19000,18000,19000]` | 0 | PASS / PASS / PASS | 零模型请求 (`null`)；启发式回执 `12` | 2,498 |
| `pair-0002-r1-candidate-r1` | 1 | `onnx-cpu` | complete | Tsumo | `[22000,24000,24000,30000]` | 0 | PASS / PASS / PASS | 模型请求 `15` / 成功 `15` / 合法回执 `15`（回退 0 / 超时 0） | 3,852 |
| `pair-0002-r1-control-r1` | 1 | `baseline-basic` | complete | ExhaustiveDraw | `[24000,24000,24000,27000]` | 1 | PASS / PASS / PASS | 零模型请求 (`null`)；启发式回执 `23` | 4,782 |
| `pair-0002-r2-candidate-r1` | 2 | `onnx-cpu` | complete | Ron | `[37000,13000,25000,25000]` | 0 | PASS / PASS / PASS | 模型请求 `5` / 成功 `5` / 合法回执 `5`（回退 0 / 超时 0） | 1,330 |
| `pair-0002-r2-control-r1` | 2 | `baseline-basic` | complete | Ron | `[37000,13000,25000,25000]` | 0 | PASS / PASS / PASS | 零模型请求 (`null`)；启发式回执 `5` | 1,223 |
| `pair-0002-r3-candidate-r1` | 3 | `onnx-cpu` | complete | Tsumo | `[17000,21000,41000,21000]` | 0 | PASS / PASS / PASS | 模型请求 `14` / 成功 `14` / 合法回执 `14`（回退 0 / 超时 0） | 3,585 |
| `pair-0002-r3-control-r1` | 3 | `baseline-basic` | complete | Tsumo | `[17000,21000,41000,21000]` | 0 | PASS / PASS / PASS | 零模型请求 (`null`)；启发式回执 `16` | 3,593 |

---

## 5. 权威证据位置与 SHA-256 清单

以下原件均位于本任务独占输出根 `E:/agent-space/thread_20261204_145121_3120/m303-evidence/`，已完成独立 SHA-256 核验（`paired-smoke-run/sha256.txt` 共 `67` 项，0 处失配）：

| 证据文件 | 路径（相对 `m303-evidence/`） | 大小 (B) | SHA-256 |
|---|---|---:|---|
| 原始配对计划与汇总 | `paired-smoke-run/paired-plan.json` | 25,261 | `37e728b444e19b914bff57c44d695c594510431a583e88ff05815761920eee51` |
| 逐局遥测记录（16 行） | `paired-smoke-run/paired-rounds.jsonl` | 57,348 | `757121f1442532b5ee12d4638dc282c242e256f1d20fc471de7c9dde086b1da5` |
| 逐决策回执流水（2,132 行） | `paired-smoke-run/decisions.jsonl` | 1,696,430 | `0d6439ec7dd30b8ae153b57b5251c84ca14a58e967724780182cf6960421f4a9` |
| 运行产物哈希清单（67 项） | `paired-smoke-run/sha256.txt` | 8,307 | `77444893f7cb43b93d0bab767464b0b28ffeb13298fd58ce26e83d0a1432cfe1` |
| 配对运行原生控制台日志 | `logs/paired-smoke-run.log` | 2,394 | `15f45b0d9cc7e181257bb9a82d3e1f35246380f81a562a12f15bf639f7923dd4` |
| 独立逐局与清单复核日志 | `logs/reconciliation-check.log` | 6,435 | `4f47efbe16bd6fcf0bae1d94be2191fec4837c0f2186bb13903930d569a20387` |
| M3-01 ONNX 预检摘要 | `preflight-m301/onnx-preflight-summary.json` | 10,856 | `c9b078867cc61f36ec67ddbfe025326e9b2801688bb64950e77d8cfdc1e01f08` |
| M3-01 预检日志 / 自测日志 | `logs/preflight-m301.log` / `logs/self-test-onnx-paired.log` | 730 / 3,560 | `fb10dd484e322a6a800d59b6864ead3646d5bdb1f37c389387aa9a5f33ee6777` / `8ae1383bc6cb482c232715c33eddc6c61622fc2e2e4fe52177f17ba6e869cebb` |
| Release 构建 / 源哈希日志 | `logs/build-release.log` / `logs/m301-source-hashes.txt` | 4,568 / 756 | `35cacdfc4888e8e878aa5fa56d10ee52473c50b60bc620839d6f26dbc5d07eed` / `598e3fb7a7bcc2a702b4b8016bd4c3f11e3b4f763fc1150efe478d755433d090` |

---

## 6. 首败、缺陷检查与未覆盖范围结论

- **首败记录**：本轮 Release 构建、M3-01 ONNX 预检、`--self-test-onnx-paired` 及 `--run-pairs 2` 配对短跑均一次通过，**无运行失败（`first_failure = none`）**；7 项开局前负例均按预期非零退出且无有效产物。
- **组装与证据缺陷检查**：未发现 M3-02 CLI、ONNX 加载校验、LocalHost 调度/回执或守恒对账缺陷；工作树未改任何代码，保持 M3-02 CLI 与权威语义不变。
- **未覆盖与明确延期项（`NOT_RUN`）**：
  - 百万级训练数据导出与 L1 BC 全量训练、无千术 PPO 微调（`NOT_RUN`）；
  - 正式千局配对对照与牌力/效果门禁判定（`NOT_RUN`；本轮 2 组短跑不代表牌力结论）；
  - Unity Editor / Windows Standalone Player / Android 构建与产品入口、Android 真机/ABI 验证（`NOT_RUN`，Android 继续延期）；
  - G2 或上线验收（`NOT_RUN`）。
- **交付检查**：`git diff --check` 与工作树干净度见本次最终交付检查结果；执行者未提交、推送、合并或部署，未调用 `approve_task`。
