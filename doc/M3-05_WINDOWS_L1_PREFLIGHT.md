# M3-05 Windows Sentis CPU L1 功能与性能预检报告（R2 返修版）

> **结论摘要**：本轮以 `ai_dev@3a4f8a9c1c77eaa4309d894cfc39175e818cc7cd` 为基线、固定使用 `M3-01` 独立复核短训 FP32 ONNX 产物，完成 `M3-05` 第一轮独立复核两项 `MAJOR` 缺陷（`D-1-01`、`D-1-02`）的同轮返修，并在隔离工作树与独占证据目录下完成 `R2` 全流程复测（`.NET ORT`、Unity EditMode `8/8`、同源码同日构建的 `M2-05` 默认对照包与 `M3-01` 选配包双包对比及 `5` 项 Player 负例）。
>
> **范围声明**：本轮仅对 `M3-01` 短训模型在 **Windows Standalone Player + Sentis 2.4.1 CPU** 下的功能对齐、默认入口隔离、同源码包体增量及局部预检时延进行测量；**不启用产品默认模型、不修改规则/权威提交/镜像投影、不代表正式 L1 牌力、不包含 `TableActor` 状态采集与持久化全链路、不包含 Android 与 G2 验收**。

---

## 1. 基线、环境与只读输入 provenance

### 1.1 工作树与基线

| 项 | 实际值 |
| --- | --- |
| 任务工作树 | `E:/agent-space/thread_20261204_145123_2cf3/worktree` |
| 分支与 HEAD | `mesh/task/thread_20261204_145123_2cf3` @ `3a4f8a9c1c77eaa4309d894cfc39175e818cc7cd` |
| 指定基线核对 | 与 `D:/majiang-wt/ai_dev-m1-03-integrated-20261127`（`ai_dev@3a4f8a9c1c77eaa4309d894cfc39175e818cc7cd`）一致 |
| 独占证据根目录 | `E:/agent-space/thread_20261204_145123_2cf3/m305-evidence` |
| 长验证任务卡 | `E:/agent-space/thread_20261204_145123_2cf3/m305-evidence/task-card.txt` |
| R2 封存运行目录 | `E:/agent-space/thread_20261204_145123_2cf3/m305-evidence/run-r2-1434ac3907fc4e6981d0f376d0f7789f` |
| R2 封存清单 | `run-r2-1434ac3907fc4e6981d0f376d0f7789f/manifest.sha256`（`2068` 文件，`619,654,695 B`，SHA-256 `b17a15d8a1e2afb86c213957c9f643193444a66174f9052dc4655c18cb214cbf`） |
| 共享插件 provenance | `run-r2-1434ac3907fc4e6981d0f376d0f7789f/shared-plugin-provenance.json`（SHA-256 `c0f9db2b9a06e5cd39368f61c57fa18f79dbe38229511093225eff96327e1854`） |
| Windows 测试机 | `HUAWEI MRGF-XX`，Intel Core i7-1260P（12 核 / 16 线程），16 GiB RAM，Windows 10 Pro x64 `10.0.19045` |
| 工具链与后端 | Unity `6000.3.27f1`（`6000.3.27.6761814`），`com.unity.ai.inference@2.4.1` / `BackendType.CPU`，.NET SDK `8.0.426`，ONNX Runtime `1.24.4` / `CPUExecutionProvider`（intra-op / inter-op 均为 1） |
| Player 配置 | `StandaloneWindows64`，`BuildOptions.None`。场景顺序为 `Boot`、`Menu`、`Lobby`、`Table`、`Spectator`、`Settlement`，由两份包构建清单记录 |

### 1.2 只读 `M3-01` 输入与公共样本哈希校验

源目录：`E:/agent-space/thread_20261204_103842_4dee/review-r2-1796361974942/onnx`（只读，未修改）。

| 文件 | 大小（Bytes） | SHA-256 | 说明 |
| --- | ---: | --- | --- |
| `mahjong_l1_bc_v1.onnx` | `1,368,262` | `32e5cc65104236c36b0b80fa81368fbc99418309f978c4cee1dfe7893a88acd4` | 实跑前独立核验一致 |
| `model_manifest.v1.json` | `5,626` | `5b95745a9f5e1dfd58a7142398f97dc8ee515069a223fe44452151899642a860` | `model_id=mahjong-l1-bc-short-v1` |
| `reference_outputs.v1.json` | `66,424` | `cabda8725d283575fc72bf3cd5411b87172968001fa3fe08a7ebff6c9bfb7351` | 12 常规 + 2 边界参考 |
| `tests/ai-tensor-contract-v1/samples.v1.json` | `562,774` | `dbbc53e78cadacf97f232b2fb69eb5bc390ac3a3f250de9fff4a72a43d4f4133` | 仓库冻结输入样本 |

---

## 2. R1 独立复核缺陷修复映射（`D-1-01` & `D-1-02`）

| 缺陷 ID | 级别 | R1 问题描述 | R2 修复位置与实现 | 验收证据 |
| --- | --- | --- | --- | --- |
| `D-1-01` | `MAJOR` | ① `cold_resources_load_ms` 混入 JSON parse 与文件名解析，无法与历史 M2-06 边界直接对比；② 局部微基准波动且缺少同源码可比包体差（旧差混入 `e99fe5b2 -> 3a4f8a9c` 的 AppUI/Burst/DLL 差异）。 | 1. `M205SentisPreflightRunner.cs` 将 `cold_resources_load_ms` 恢复为 4 次 `Resources.Load`（样本、参考、清单、`ModelAsset`）的计时总和。`cold_fixture_parse_ms` 单列解析，`cold_identity_verify_ms` 单列身份校验及原始 ONNX 文件读取。`cold_total_ms = cold_resources_load_ms + cold_model_load_ms + cold_worker_create_ms`。<br>2. 在同一 R2 源码下使用 `C04PrivacyBuild.Build`（`BuildOptions.None`，相同共享 DLL 与 6 场景）同轮构建并运行 `player-m205-default`（默认 M2-05 对照包）与 `player-m301`（M3-01 选配包），拆出可交付物与 `DoNotShip` 字节对比。 | R2 默认对照包 `cold_resources_load_ms = 3.056 ms`、M3-01 包 `3.528 ms`。同源码可交付物净增 `+1,790 B`（见第 4–5 节）。 |
| `D-1-02` | `MAJOR` | 新增的 `BenchmarkSchedulerEvaluateAsync`（`scheduler_evaluate_without_actor_persist`）无条件挂在默认预检流中运行，改变了默认 `-m205-sentis-preflight` 行为范围。 | 1. `M205PreflightArgParser.cs`：新增显式 opt-in 参数 `-m205-sentis-scheduler-bench`（默认 `false`）。<br>2. `M205SentisPreflightBootstrap.cs` / `M205SentisPreflightRunner.cs`：仅当显式传入 `-m205-sentis-scheduler-bench` 时运行 `BenchmarkSchedulerEvaluateAsync` 并在摘要写入 `scheduler_benchmark_enabled = true` 与 `scheduler_evaluate_without_actor_persist`；默认路径仅写入 `scheduler_benchmark_enabled = false`，不执行该微基准，原 Stage 6/6b 功能校验保持不变。<br>3. `M205SentisPreflightEditModeTests.cs`：增加 CLI 默认 `false` 与 opt-in `true` 解析用例，并在 EditMode 下分别断言默认摘要 `SchedulerStats == null` 与显式启用摘要 `SamplingWindowCallCount == 5`。 | EditMode `8/8` 通过（`0` 跳过）；R2 `player-m205-default` 默认命令运行 `scheduler_benchmark_enabled = false` 且无 `scheduler_evaluate_without_actor_persist` 字段；R2 `player-m301` opt-in 运行 `scheduler_benchmark_enabled = true` 且 `N = 200`。 |

---

## 3. 代码变更边界与隔离入口

本轮工作树内涉及源码与文档变更如下（产品推理代码、默认路径、`M205Preflight` 既有随机权重资源与规则/权威服务逻辑零变更）：

- `unity/Mahjong.Unity/Assets/Scripts/AiPreflight/M205PreflightArgParser.cs`：新增 `-m205-sentis-resource-dir <dir>`（默认 `M205Preflight`，拒绝空值/绝对路径/`..`/非法字符）与 `-m205-sentis-scheduler-bench`（默认 `false`）。
- `unity/Mahjong.Unity/Assets/Scripts/AiPreflight/M205PreflightPlayerBuild.cs`：通过 `-m205-sentis-resource-dir` 或环境变量 `MAHJONG_M205_RESOURCE_DIR` 解析预检资源目录（默认 `M205Preflight`），从目录内 `model_manifest.v1.json` 解析 `onnx_artifact.file` 并校验字节长度与 SHA-256 后打包到 `StreamingAssets/<dir>/<onnx>`。
- `unity/Mahjong.Unity/Assets/Scripts/AiPreflight/M205SentisPreflightBootstrap.cs`：透传 `ResourceDirectory` 与 `RunSchedulerBenchmark`；拒绝复用非空输出目录时保留原有 `preflight-status.txt` 与摘要文件原样。
- `unity/Mahjong.Unity/Assets/Scripts/AiPreflight/M205SentisPreflightRunner.cs`：增加 `ValidateManifestAndReferenceIdentities`、`VerifyOnnxBytesAgainstManifest`、`RunManifestAndReferenceIdentityNegativeChecks`；恢复 M2-06 `cold_resources_load_ms` 计时边界并拆出 `cold_fixture_parse_ms` / `cold_identity_verify_ms`；按 `runSchedulerBenchmark` 开关门控 `BenchmarkSchedulerEvaluateAsync`。
- `unity/Mahjong.Unity/Assets/Tests/EditMode/M205SentisPreflightEditModeTests.cs`：覆盖 CLI 参数校验、模型身份/参考不匹配负例、以及 scheduler benchmark 默认关闭与 opt-in 开启双路径。
- `doc/M3-05_WINDOWS_L1_PREFLIGHT.md`：本报告（R2 更新版）。

---

## 4. R2 同源码构建与双包体定量对比

两次构建均在 R2 同一工作树状态、`C04PrivacyBuild.Build`（`BuildOptions.None`，相同共享 DLL provenance 与 6 个场景）下顺序执行，区别仅在于默认 `M205Preflight` 对照参数与 `-m205-sentis-resource-dir M305L1Preflight` 选配参数：

| 对比维度 | R2 默认对照包 (`player-m205-default`) | R2 M3-01 选配包 (`player-m301`) | 同源码差值 (`M3-01 - M2-05`) |
| --- | --- | --- | --- |
| 构建清单文件 | `run-r2-.../m205-player-build.json` (`7BDDD528...`) | `run-r2-.../m301-player-build.json` (`113F36D4...`) | 同源同脚本构建 |
| 包内文件清单 SHA-256 | `player-package.sha256` (`1517787a...`) | `player-package.sha256` (`e2437e97...`) | — |
| `Mahjong.exe` SHA-256 | `f083b0e879a9298cdcf9933a8f3b4f2b013e13f7d3e51221fc0d756b79e28807` (`667,136 B`) | `f083b0e879a9298cdcf9933a8f3b4f2b013e13f7d3e51221fc0d756b79e28807` (`667,136 B`) | `0 B`（二进制同） |
| 打包模型文件 | `StreamingAssets/M205Preflight/mahjong_preflight_v1.onnx` | `StreamingAssets/M305L1Preflight/mahjong_l1_bc_v1.onnx` | `+1,278 B` |
| 打包模型大小 / SHA-256 | `1,366,984 B` / `8001bfc2e178d292d2bbe6a91793273a281d2fdf7aa8afa872af645084f24157` | `1,368,262 B` / `32e5cc65104236c36b0b80fa81368fbc99418309f978c4cee1dfe7893a88acd4` | 实包 SHA 与只读源一致 |
| **可交付文件数 / 字节数** | **`208` 文件 / `142,032,395 B`** | **`208` 文件 / `142,034,185 B`** | **`+1,790 B`**（ONNX `+1,278 B` + `resources.assets` `+512 B`） |
| `DoNotShip` 文件数 / 字节数 | `1` 文件 / `574,980 B`（`lib_burst_generated.txt`） | `0` 文件 / `0 B` | `-574,980 B` |
| 总输出文件数 / 字节数 | `209` 文件 / `142,607,375 B` | `208` 文件 / `142,034,185 B` | `-573,190 B` |

> **说明**：`package-comparison-r2.json`（SHA-256 `A030521536A2EA67A65749A06794161D07A7C87B8EF09CC1F4DC81AE16538BDF`）中记录 `boot.config` 与 `globalgamemanagers` 文件大小变化均为 `0 B`；可交付包体净增严格为 **`+1,790 B`**。历史基线 `D:/g2x/mmx7ibwgg/review22-c04-b35fa4b3450d/`（`e99fe5b2`）与当前 `ai_dev@3a4f8a9c` 跨版本存在 AppUI、Burst 及共享 DLL 变更，不作为 `M3-01` 模型本身包体增量依据。

---

## 5. 功能对齐与性能测量结果（含边界区分）

### 5.1 功能与参考对齐（`M3-01` PyTorch 参考 vs `.NET ORT` vs `Sentis 2.4.1 CPU`）

| 验证端 | 命令 / 入口 | 常规 + 边界样本 | 全局最大绝对误差 | PAIR-01 位一致 | Live `LocalTableHost` | 结果 |
| --- | --- | --- | ---: | --- | --- | --- |
| `.NET` ORT 参照 | `CheatAiBatchRunner --preflight-onnx`（`stage-a/ort-m301`） | `12 + 2` | `2.384185791015625E-07` | 通过 | N/A | `exit 0` |
| Windows Player (`M2-05` 默认对照) | `-batchmode -nographics -m205-sentis-preflight .../m205-default-player-summary -m205-quit` | `12 + 2` | `8.19563866E-08` | `true` | `136` 牌全守恒，`seat0` 接受 `31/45` | `exit 0`, `PASS` |
| Windows Player (`M3-01` R2 选配) | `-batchmode -nographics -m205-sentis-preflight .../m301-player-summary -m205-sentis-resource-dir M305L1Preflight -m205-sentis-scheduler-bench -m205-quit` | `12 + 2` | `2.08616257E-07` | `true` | `136` 牌全守恒，`seat0` 接受 `32/50`（`fallback=0`） | `exit 0`, `PASS` |

选配包摘要的 `samples` 逐项记录选槽、恢复的动作类型或选项 ID 以及三个输出头的误差。通过路径对全部 12 个常规样本核对原始合法候选身份与非活跃槽的 `-1000.0f`。`S10B`、`S11` 验证两头均返回 `NO_VALID_MASK_SLOT`。

### 5.2 时延与内存测量汇总（全部标注测量边界）

> **边界提示**：以下所有延迟均属于**局部预检路径**耗时，**不包含** `TableActor` 状态采集与持久化全链路（该全链路为 `NOT_RUN`）；此外 R1 与独立复核 R1 的 `cold_resources_load_ms` 均包含 JSON 解析耗时（R1 测量边界），不可与 R2 恢复后的 M2-06 边界直接混比。

| 测量来源与边界 | `cold_resources` / `model` / `worker` (`total`) ms | `parse` / `idVerify` (`ms`) | `warmup` (`ms`) | `fwd` P50/P95/P99 (`ms`, N=200) | `e2e` P50/P95/P99 (`ms`, N=200) | `scheduler_without_actor_persist` P50/P95/P99 (`ms`) | GC / 帧表现 (`frames` ms) |
| --- | --- | --- | ---: | --- | --- | --- | --- |
| **R2 默认对照 Player** (`M2-05`, **M2-06 边界**, `scheduler_benchmark_enabled=false`) | `3.056` / `43.913` / `20.057` (`67.026`) | `37.881` / `82.331` | `73.580` | `1.417` / `2.123` / `2.638` | `2.396` / `3.837` / `4.634` | 未运行（默认门控关闭） | `UNMEASURED` (ctrl `65,536 -> 0 B`), `431,682` 帧 (`P50 0.021 / P95 0.058 / Max 838.194`) |
| **R2 `M3-01` Player** (**M2-06 边界**, `scheduler_benchmark_enabled=true`) | `3.528` / `33.511` / `15.728` (`52.767`) | `37.610` / `60.426` | `53.170` | `1.225` / `1.653` / `1.938` (`mean 1.271, max 2.105`) | `1.854` / `2.499` / `2.669` (`mean 1.756, max 2.828`) | `1.974` / `2.772` / `3.066` (`mean 1.943, max 3.239`, `N=200`) | `UNMEASURED` (ctrl `65,536 -> 0 B`), `584,347` 帧 (`P50 0.013 / P95 0.023 / Max 641.379`) |
| **R2 EditMode (`M2-05` 资源，默认与显式启用)** (`N=100` / `sched N=5`) | `13.105` / `3.700` / `6.770` (`23.575`) | `18.181` / `43.893` | `81.705` | `2.153` / `3.310` / `3.664` | `2.644` / `4.236` / `5.138` | `N=5`，`P50 107.161 / P99 120.103` | EditMode `8/8 PASS` (`0 skipped`) |
| **`.NET ORT` 参考 (`M3-01`)** (`stage-a/ort-m301`, `N=200`) | `cold_load_ms = 94.529`（ORT 会话装载） | — | — | `0.907` / `1.688` / `1.987` | `1.271` / `5.595` / `7.244` | — | 仅 `.NET` ORT 参照 |
| *历史参考 [M2-06 同包复跑](M2-06_DOTNET_WINDOWS_CLOSEOUT.md)* (`N=200`) | *`53.689`* | — | *`56.273`* | *`1.299 / 1.837 / 2.040`* | *`2.454 / 5.007 / 6.049`* | — | `UNMEASURED` |
| *历史参考：R1 (`M3-01`, R1 边界含 parse)* | *`cold_total_ms = 50.376`* | *已合并进 `cold_resources`* | *`36.470`* | *`P99 1.367`* | *`P99 2.304`* | *`P99 2.910` (`N=200`)* | 仅保留历史对比，非 M2-06 边界 |
| *历史参考：R1 独立复核重跑 (R1 边界含 parse)* | *`37.336` / `34.220` / `15.222` (`86.778`)* | *已合并进 `cold_resources`* | *`90.040`* | *`P99 3.750`* | *`P99 5.269`* | *`P99 6.140` (`N=200`)* | 同封存 Player 在本机存在波动 |

---

## 6. 正负例矩阵与验证命令清单

### 6.1 正负例测试矩阵

| 类别 | 用例 | 实际退出码 / 结果 | 关键证据与原件保全 |
| --- | --- | --- | --- |
| EditMode | `M205SentisPreflightEditModeTests`（含参数/身份负例及 `sched` 默认/opt-in 断言） | `exit 0` (`8/8 PASS, 0 failed, 0 skipped`) | `run-r2-.../editmode-results.xml` (`ef2cc770...`) |
| `.NET` ORT 正例 | `CheatAiBatchRunner --preflight-onnx` (`M3-01` & `M2-05`) | `exit 0` | `stage-a/ort-m301` (`globalMaxAbsDiff=2.384E-07`)、`stage-a/ort-m205-legacy` |
| `.NET` ORT 负例 | 跨模型参考不匹配 (`stage-c/ort-neg-ref-mismatch-input`) | `exit 1` | `reference_outputs SHA-256 mismatch` |
| Player 正例（默认） | `player-m205-default` 无新增开关执行 | `exit 0`, `PASS` | `m205-default-player-summary/sentis-preflight-summary.json` (`429205f6...`) |
| Player 正例（选配） | `player-m301` 带 `-m205-sentis-resource-dir M305L1Preflight -m205-sentis-scheduler-bench` | `exit 0`, `PASS` | `m301-player-summary/sentis-preflight-summary.json` (`10a05812...`) |
| Player 负例 1 | 复用已存在输出目录 (`player-m205-default` & `player-m301`) | `exit 1` (`REFUSE_OVERWRITE_EXISTING_OUTPUT`) | 原摘要与 `preflight-status.txt` SHA 原封不动 |
| Player 负例 2 | 篡改包内 `StreamingAssets/M305L1Preflight/mahjong_l1_bc_v1.onnx` | `exit 1` | 状态文件 SHA `22E5739F...`，拒绝执行 |
| Player 负例 3 | 使用默认资源目录指向缺失包/错误配置 (`missing-default-resource-dir`) | `exit 1` | 状态文件 SHA `89879AC5...`，拒绝执行 |
| Player 负例 4 | 路径遍历资源目录 (`traversal-resource-dir`) | `exit 1` | 参数解析阶段拒绝 |
| Player 负例 5 | 缺少输出目录参数 (`missing-output-arg`) | `exit 1` | 参数解析阶段拒绝 |

### 6.2 最终代码变更后复核级检查（详见执行日志）

- `powershell.exe -NoProfile -ExecutionPolicy Bypass -File E:/agent-space/thread_20261204_145123_2cf3/m305-evidence/run-m305-r2-unity.ps1` 运行双包构建并执行 Player 矩阵。原生退出码记录在 R2 封存目录的 `runner.log` 和各阶段 `.exit` 文件。
- `Mahjong.Ai.Tests.csproj` (`Release --no-build`)
- `Mahjong.LocalHost.Tests.csproj` (`Release --no-build`)
- `CheatAiBatchRunner --self-test-model-reference-schema` (`Release --no-build`)
- `tools/unity/check-unity-boundaries.ps1`（输出至 `m305-evidence/stage-c/boundary-report-r2.json`）
- `git diff --check`

### 6.3 R2 独立 Player 复跑

独立复核在既有共享锁下运行两份封存包的副本，原生退出均为 `0`。两包均通过 12 个常规样本、2 个边界用例与 `PAIR-01`，实桌回合均分配 136 张牌。默认对照包没有调度性能统计，M3-01 选配包有 200 次调度采样。选配包前向、冻结输入到候选、仅调度三项 P99 分别为 `1.755`、`2.355`、`2.671 ms`。运行详情见任务目录下 `review-m305-r2-54eeaca478b44a81ac517e58c340bfbd/review-result.jsonl`。

---

## 7. 保留的历史/首败记录与明确未运行项（`NOT_RUN`）

- **保留失败记录（按长验证协议不删除）**：
  - `run-r2-ddc32d45baed45f3ac92cc072f1eb0e9/`（`manifest.sha256` `580a1a0c118cc1057c818d443cd2e51d23d3860d4445fe0f3eb35a95653010df`）：R2 前置运行中 EditMode `8/8` 已通过，但外层校验脚本误写 `-lt 9` 导致中止，随后修正校验脚本后完成 `run-r2-1434ac3907fc4e6981d0f376d0f7789f/`。
  - `run-79a66b6bb2ed47dea47ea69a9e26d881/`（`manifest.sha256` `514cc51d26ff179c2d744c4b7bb5a641cc484db86987522d0aa55c6d0e5c6140`）：R1 初次封存运行（含 R1 旧 `cold_resources_load_ms` 边界）。
- **明确 `NOT_RUN` 项**：
  1. 包含 `TableActor` 状态采集与耐久持久化在内的正式 L1 决策全链路端到端时延测试（`NOT_RUN`）。
  2. 产品默认 AI 路径接线与产品包开关变更（`NOT_RUN`，超出范围）。
  3. Android 构建、Sentis GPU/NPU/Vulkan 后端、模型量化/剪枝优化、正式训练及正式牌力评估（`NOT_RUN`）。
  4. G2 整体验收及部署（`NOT_RUN`）。
