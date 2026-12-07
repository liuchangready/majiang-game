# M3-08 Windows Local Lite 正式 BC 模型验收与窗口化决策延迟优化报告

- **日期**：2026-12-07
- **固定交付基线**：`refs/heads/ai_dev`（派发核对 `HEAD = d2b33b701f52f1b1a15d94f49a0a8db30b663402`，隔离工作树 `E:\agent-space\thread_20261206_212830_13eb\worktree`，分支 `mesh/task/thread_20261206_212830_13eb`；`D:/majiang` 与历史只读证据目录均未改动）
- **范围声明**：本报告仅覆盖 **本地 .NET / Unity Windows（`StandaloneWindows64`）Local Lite 真对局接线与 `M3-06` 正式模型**；Android、G2 整体验收、发布上线与模型训练均另列。

---

## 1. 总结判定

| 验收门槛 | 目标 / 口径 | 原始基线（M3-06 + Sentis 2.4.1 CPU） | 最终结果（R2 返修封存 + Off-Main-Thread ORT 1.24.4 CPU） | 结论 |
| :--- | :--- | :--- | :--- | :--- |
| **窗口化真实对局完整决策 P99** | `FrozenToSelectedCandidateMs` 全样本（含首窗、含调度/等待）P99 `< 5 ms` | `13.4874 ms`（90Hz VSync；N=312，PostFirst `13.4874 ms`） | **`3.5958 ms`**（模型 `N=312`、全窗 `N=312`，PostFirst `N=311` **`3.5666 ms`**，P50 **`0.8252 ms`**） | **PASS** |
| **正式模型文件大小** | `< 6 MB` | `1,368,262 B`（`1.30 MiB`） | `1,368,262 B`（`1.30 MiB`） | **PASS** |
| **Player 端固定样本参考一致性** | 12 正例 `<= 1e-4`、2 边界负例与合法候选校验、Live LocalHost 通过 | **FAIL**（Sentis `S02` 偏差 `0.0001983643 > 1e-4`） | **PASS**（Player ORT `global_max_abs_diff = 9.15527344E-05`，`pair01_bit_identical = true`，Live LocalHost PASS） | **PASS** |
| **可比包体与普通 Windows 构建隔离** | 含 ORT `LICENSE` + `ThirdPartyNotices.txt`；普通 Windows 构建默认不含 ORT DLL/公告 | `+2,690,727 B`（Basic `142,197,640 B` -> L1 `144,888,367 B`） | **`+17,291,356 B`** 可交付/总字节一致增量（Basic 可交付 `141,067,405 B` / `C04` 可交付 `141,066,692 B` 均 **0 ORT DLL/公告**；L1 可交付 `158,358,761 B` 含同源 3 文件） | 已记录 |
| **守恒、回执、原生态退出与故障回归** | 136 牌/100,000 点/0 千术；各类退化/缺 DLL/阻塞交接释放/导入器切换与恢复失败 | 基准 `c1/c3/c4` 通过，未跑全回归即停于 Sentis `S02` 参考失败 | **17/17 Player 回归**、**7/7 清洁回滚 + 2/2 脏恢复隔离负例**、EditMode **23/23**、PlayMode **6/6**、`Probe` R1/R2 **exit 0**、.NET 7 工程全通过 | **PASS** |

---

## 2. 宿主机环境与输入 / 上游组件身份核对

### 2.1 运行环境

- **OS / CPU**：`Microsoft Windows NT 10.0.19045.0`（X64），`12th Gen Intel(R) Core(TM) i7-1260P`（16 逻辑线程），设备型号 `MRGF-XX (HUAWEI)`
- **Unity**：`D:\Unity\Hub\Editor\6000.3.27f1\Editor\Unity.exe`（`6000.3.27f1` / `6000.3.27.6761814`，Scripting Backend: Mono）
- **.NET**：`D:\Unity\dotnet\dotnet.exe`（Runtime `8.0.32`，SDK `8.0.426`）
- **推理后端版本**：
  - 既有 Sentis：`com.unity.ai.inference 2.4.1`（`BackendType.CPU`）
  - 新增 Windows x64 原生端侧执行：`Microsoft.ML.OnnxRuntime 1.24.4`（C API `OrtApi v24` via `onnxruntime.dll`，`CPUExecutionProvider`，`IntraOpNumThreads = 1`，`InterOpNumThreads = 1`，`GraphOptimizationLevel = ORT_ENABLE_ALL`）

### 2.2 输入工件、契约与随附上游组件（SHA-256）

| 工件 | 路径 / 上游来源 | 字节 | SHA-256 |
| :--- | :--- | ---: | :--- |
| 正式 M3-06 ONNX 模型 | `E:\agent-space\thread_20261205_163815_d989\l1bc-1m-r3\exported-onnx\mahjong_l1_bc_v1.onnx` | `1,368,262` | `1fa193e791bbb7203b68dd211460beb065b5aff9921a305446f0d15440e865f4` |
| 正式 M3-06 模型清单 | `E:\agent-space\thread_20261205_163815_d989\l1bc-1m-r3\exported-onnx\model_manifest.v1.json` | `16,781` | `a89a54d5b9ad88be0d4ec8aa8fe107434727a9d2b8d7fe560791b8cf2dab2c5d` |
| 正式 M3-06 固定参考输出 | `E:\agent-space\thread_20261205_163815_d989\l1bc-1m-r3\exported-onnx\reference_outputs.v1.json` | `66,289` | `8e9e6d9fcc7572d6934bc405fdd4b9de8f00b36a3d79f1166934a79637886ee6` |
| 固定样本契约输入 | `tests/ai-tensor-contract-v1/samples.v1.json` | `562,774` | `dbbc53e78cadacf97f232b2fb69eb5bc390ac3a3f250de9fff4a72a43d4f4133` |
| 合约清单 | `tests/ai-tensor-contract-v1/manifest.v1.json` | — | `3b36bb2a5e12beb61893dab118855f0e7315f1d186739ef486516f4a7fdce0a1` |
| ORT Windows x64 原生库 | 上游 NuGet `Microsoft.ML.OnnxRuntime 1.24.4` -> `unity/Mahjong.Unity/Assets/Plugins/OnnxRuntime/x86_64/onnxruntime.dll`（默认 `Standalone Win64 enabled: 0`） | `14,203,464` | `b95efb2113b603bbbf3f191061c5516a871ed546893c820e4f3b7b6c358dbf2a` |
| ORT 随附 MIT 许可 | 上游 NuGet `Microsoft.ML.OnnxRuntime 1.24.4` -> `Assets/Plugins/OnnxRuntime/LICENSE` & L1 / ORT 参考包 `Mahjong_Data/Plugins/x86_64/LICENSE` | `1,094` | `c250d6278f0b47a6439fb7592b08b58a55eb9f535aa49a1db63211c3f982b674` |
| ORT 随附第三方声明 | 上游 NuGet `Microsoft.ML.OnnxRuntime 1.24.4` -> `Assets/Plugins/OnnxRuntime/ThirdPartyNotices.txt` & L1 / ORT 参考包 `Mahjong_Data/Plugins/x86_64/ThirdPartyNotices.txt` | `331,175` | `fb0af774b4d7cffc5b9d046f2aaeade2f37df2f80abf8033c95dfffcc77a8866` |
| Sentis 编译模型指纹 | `ModelAsset` (`l1CompiledModelFingerprintSha256`) | — | `d762c42c5760c0ec19a22ba4dfdd6fdf94662a14b1f4e52a394130a31cba4cea` |

---

## 3. M3-06 未修改基线定位与根因分析

### 3.1 基准对比数据（`run-baseline-b1317cbcaa224b55898987490da9ef30` vs M3-01 参考，原样保留）

参考历史 `M3-01`（`run-ce76b7c097534780987971d78d7be37c`）在窗口化模式 P99 `28.675 ms`（60Hz）、Headless P99 `4.704 ms`；本次在同机 90Hz 刷新率条件下先构建并实测未修改代码上的 **M3-06 + Sentis 2.4.1 CPU** 基线：

1. **窗口化真对局（`c3-m306-baseline-windowed-5rounds`，`seed=2026120603`）**：
   - 样本：`313` 请求，模型选择 `312`，权威采纳 `311`，退回兜底 `1`（首窗 `CheatWindow` 冷 JIT `SOFT_TIMEOUT`，`59.806 ms`），拒绝/迟到陈旧窗口 `1`，兜底率 `0.3195%`。
   - `FrozenToSelectedCandidateMs`（`N=312`）：P50 **`6.7880 ms`**，P95 **`12.8418 ms`**，P99 **`13.4874 ms`**（PostFirst `N=311` 同为 **`13.4874 ms`**）。
   - 分段解剖：`SyncDispatchWaitMs` P50 `4.9089 ms` / P99 **`11.1904 ms`**；`SentisExecuteWithUploadReadbackMs` P50 `1.4521 ms` / P99 `2.5391 ms`；`EncodeMs` P50 `0.0210 ms` / P99 `0.0628 ms`；`DecodeAndResolveMs` P50 `0.0048 ms` / P99 `0.0101 ms`。
   - 权威 deadline 余量：**未测**（原基线未采录 `EffectiveDeadlineMillis` 同源单调时钟字段，不以前置公式反推）。
   - 帧耗：`frameMsStats`（`N=4966`）P50 `11.0999 ms`（90Hz VSync）、P99 `11.2019 ms`。
2. **Headless 对照（`c4-m306-baseline-headless-5rounds`，`-batchmode -nographics`）**：
   - `FrozenToSelectedCandidateMs`（`N=311`）：P50 `2.3961 ms`，P95 `4.8102 ms`，**P99 `6.5819 ms`**；`SentisExecute` P99 `4.3526 ms`；`SyncDispatchWaitMs` P99 `2.6895 ms`。
3. **M3-06 Unity Player Sentis 参考数值校验（`m306-sentis-ref-verify`）**：
   - **FAIL（exit 1）**：`S02_ordinary_response_multi_chi_pon_kan` 最大绝对偏差 `0.0001983643 > 1e-4`。

### 3.2 根因总结

1. **主线程/VSync 等待阻塞（`SyncDispatchWaitMs` P99 `11.19 ms`）**：Sentis CPU 强依赖 Unity 主线程调度，`LocalTableDriver` 需向 `UnitySynchronizationContext` Post 并等待下一帧。
2. **Sentis CPU 对 1M 正式图偏慢且在 `S02` 超出 `1e-4` 精度阈值**。
3. **Round 1 首窗冷 JIT 尾部延迟**：首窗偶发接近或越过 `30 ms` 软预算。

---

## 4. 最小化优化设计与 R1 / R2 复核返修映射

### 4.1 R2 复核缺陷（`D-2-01` ~ `D-2-04`）修复映射（含 R1 遗留闭环）

| 缺陷 ID | 严重级别 | 修复设计与源码映射 | 验证证据（命令 / 测试 / 结果） |
| :--- | :--- | :--- | :--- |
| **`[D-2-01]`** | **MAJOR** | 彻底消除 [OrtModelInferenceSession.cs](file:///E:/agent-space/thread_20261206_212830_13eb/worktree/unity/Mahjong.Unity/Assets/Scripts/AiPreflight/OrtModelInferenceSession.cs) 中 `Dispose()` 与工作线程 `finally` 之间的交接丢失窗口：移除 `Monitor.TryEnter(_execGate, 0)`，将关闭意图（`_disposeRequested`）、在途计数（`_inFlightCount`）与释放归属夺权（`Interlocked.Exchange(ref _releaseClaimed, 1) == 0`）统一收束在同一 `lock (_stateGate)` 原子状态转换下。Worker 在 `lock (_stateGate)` 外即便仍持 `_execGate` 停顿，后续 `Dispose()` 也能在 `_stateGate` 中直接看到 `_inFlightCount == 0` 并立即完成释放与 `_drainedTcs` 置位；若仍在途（`_inFlightCount == 1`），`Dispose()` 立即唤醒 `RequestTerminate()` 并返回，由退出后的 Worker 在 `_stateGate` 原子认领并释放恰好一次。保留 [LocalTableChannelFactory.cs](file:///E:/agent-space/thread_20261206_212830_13eb/worktree/unity/Mahjong.Unity/Assets/Scripts/App/LocalTableChannelFactory.cs) 有界等待。 | 1. 复核探针 `Probe.csproj`（R1 `native-close-probe` & R2 `native-close-exact`）：均零警告 **`exit 0`**，`close_elapsed_ms=2` / `3`，`native_released_while_run_held=False`，`native_cancel_requested=True`，`outcome=Cancelled`，`native_released_after_exit=True`。<br>2. 新增确定性状态交接测试 `OrtModelInferenceSession_DisposeAtWorkerStateExitHandoff_ReleasesOnceAndNeverMissesCleanup`（含在 `OnWorkerStateExitHandoffForTest` 窗口调用 `Dispose()`、多次重入 `Dispose()` 及未启动闲置 `Dispose()`）：EditMode **23/23 PASS**；blocked-run PlayMode **6/6 PASS**；.NET `BlockedInferenceSession_SoftTimeoutAndBoundedDispose_BlocksLateCommitAndOpensNextRoomCleanly` **PASS**。 |
| **`[D-2-02]`** | **BLOCKER** | 1. 修改 `onnxruntime.dll.meta`：默认 `Exclude Win64: 1` 且 `Standalone: Win64 enabled: 0`（仅保留 `Editor: Windows x86_64 enabled: 1`），使任何未显式申请的普通 Windows 构建入口（如 `C04PlayerActionBuild`、`C04PlayerCheatBuild`、`C04PrivacyBuild`、`C04RecoveryReconciliationBuild`、`V4UiPrototypeBuilder` 及 G2 Basic 默认包）绝不自动携带 `onnxruntime.dll`。<br>2. 新增 [OrtLicensePostprocessBuild.cs](file:///E:/agent-space/thread_20261206_212830_13eb/worktree/unity/Mahjong.Unity/Assets/Editor/OrtLicensePostprocessBuild.cs)（`IPostprocessBuildWithReport`）：对**所有**产出 `StandaloneWindows64`/`StandaloneWindows` 包的 `BuildPipeline` 入口统一兜底，一旦包含 `onnxruntime.dll`，立即校验其与源码二进制 SHA-256 一致并随包拷入同源 `LICENSE` 与 `ThirdPartyNotices.txt`。[G2LocalLitePlayerBuild.cs](file:///E:/agent-space/thread_20261206_212830_13eb/worktree/unity/Mahjong.Unity/Assets/Editor/G2LocalLitePlayerBuild.cs) 仍仅对正式 L1 / ORT 参考包显式开启 `StandaloneWindows64` 并随附两文件，结束后在 `finally` 还原为 `false`。 | 1. 实跑普通 Windows 入口 `C04PlayerActionBuild.Build`（`player-c04-ordinary`）：exit `0`，可交付 `141,066,692 B`（总 `141,641,672 B`），经清单核对 **0 个 `onnxruntime.dll` / `LICENSE` / `ThirdPartyNotices.txt`**。<br>2. `player-lite-default`：可交付 `141,067,405 B`，**0 ORT/公告**。<br>3. `player-lite-l1` 与 `player-m306-ort-ref`：均严格包含与上游 NuGet 1.24.4 SHA 全同的 `onnxruntime.dll`、`LICENSE`、`ThirdPartyNotices.txt`。 |
| **`[D-2-03]`** | **MAJOR** | 1. 修正首窗与 `PostFirst` 分组（[GameBootstrapper.cs](file:///E:/agent-space/thread_20261206_212830_13eb/worktree/unity/Mahjong.Unity/Assets/Scripts/App/GameBootstrapper.cs)）：`firstWindow` 与 `req1FrozenToCandidateMs` 始终绑定实际首请求 `allSamples[0]`（含 `roundId`/`seat`/`phase`/`stateVersion`/`decisionId`/`requestId`/`policyKind`/`reasonCode`/`authoritativeAccepted`/`receiptStatus`/`submittedToActor`），即使首窗为 `fallback` 或 `invalidated` 也不顺延错取 `local-ai-2`；`frozenToCandidateModelPostFirstStats` 与 `frozenToCandidateAllWindowsPostFirstStats` 均按索引 `i > 0` 计算，不再误跳过 `local-ai-2`。<br>2. 全链路增补 `SubmittedToActor` / `PreSubmitInvalidated`（[LocalAiOptions.cs](file:///E:/agent-space/thread_20261206_212830_13eb/worktree/dotnet/src/Mahjong.LocalHost/LocalAiOptions.cs)、[LocalTableDriver.cs](file:///E:/agent-space/thread_20261206_212830_13eb/worktree/dotnet/src/Mahjong.LocalHost/LocalTableDriver.cs)、[LocalLiteL1Runtime.cs](file:///E:/agent-space/thread_20261206_212830_13eb/worktree/unity/Mahjong.Unity/Assets/Scripts/AiPreflight/LocalLiteL1Runtime.cs)）：区分**提交前陈旧/重验证拒止**（`preSubmitInvalidatedCount`：`SubmittedToActor=false`、`authoritativeSubmitMs=0`、`submitStartClockMs=null`）、**已向权威端提交但被拒**（`submittedRejectedCount`）与**权威采纳**（`modelAuthoritativeAcceptedCount` / `fallbackAcceptedCount` / `basicAcceptedCount`）；严格保持 `frozenToCandidateModelAllStats` 包含全部模型窗不剔除；严格将 `acceptDeadlineMarginAllStats` 限定在 `AuthoritativeAccepted == true`，而未采纳但已提交完成的尝试单独归入 `attemptDeadlineMarginRejectedStats`。 | 1. 新增确定性单元测试 `GameBootstrapper_FirstWindowFallbackAndPreSubmitInvalidation_ReportExactFirstWindowAndDenominators`（覆盖 R2 Repro A 首窗兜底与 Repro B `STALE_STATE_VERSION` + 拒绝余量分离）：**PASS**。<br>2. `run-m306-rework.ps1` 对全部 17 组 Player `local-lite-l1-verify.json` 与 `local-lite-l1-timings.jsonl` 逐行验证互斥分母求和、`submittedRejectedCount == 0`、`preSubmitInvalidated` 无提交/无时钟戳、首窗一致及双口径 P99 `< 5 ms`：**17/17 PASS**。<br>3. 分析 R2 独立复跑 `STALE_STATE_VERSION`（`requestId="local-ai-29"`, `stateVersion=43`, `seat=2`）：系 `ResponseWindow` 多家并发下在 `preSubmitPersistMs=31.83ms` 内桌面权威版本已推进，随后的 `RevalidateAiWindowAsync`（`0.51ms`）提前废止、`authoritativeSubmitMs=0`、`submitStartClockMs=null`、未进入 Actor，无任何权威副作用。 |
| **`[D-2-04]`** | **MAJOR** | 重构 [G2LocalLitePlayerBuild.cs](file:///E:/agent-space/thread_20261206_212830_13eb/worktree/unity/Mahjong.Unity/Assets/Editor/G2LocalLitePlayerBuild.cs) 故障注入：`before-ort-toggle-reimport`、`after-ort-toggle-reimport`（`onnxruntime.dll.meta` 默认 `enabled: 0` 后随 L1 真实切换 `0 -> 1 -> 0`）、真实恢复前注入 `during-ort-restore-reimport`（在 `SetCompatibleWithPlatform` + `SaveAndReimport` 之前抛出，真实模拟恢复失败保留脏 compat 并打印 `ORT_IMPORTER_RESTORE_FAILED_RESIDUAL`）与并发故障 `after-ort-toggle-and-restore-fail`（同时抛出 `primaryError` 与 `cleanupError` 组合 `AggregateException`，保留两条错误）。`run-m306-rework.ps1` 将恢复失败负例置于独立一次性 staging 副本执行，校验其余临时资产已清并废弃脏副本，绝不复用脏 staging。 | 1. **7/7 清洁回滚负例 PASS**：`before-ort-toggle-reimport`、`after-ort-toggle-reimport` 及原 5 项 L1 构建失败点均非零退出、无 `marker`、无残留、且 `onnxruntime.dll.meta` SHA 精确复原。<br>2. **2/2 脏恢复负例 PASS**：`during-ort-restore-reimport`（exit=1）与并发故障 `after-ort-toggle-and-restore-fail`（exit=1），日志实测同时包含两条错误及 `ORT_IMPORTER_RESTORE_FAILED_RESIDUAL`，临时 `Resources|StreamingAssets|BuildBinding|G2LocalLiteBuild.json` 仍全部清除，脏 staging 副本随之隔离销毁。 |

---

## 5. R2 优化后最终实测结果与 R2 复核合并数据

最终完整封存证据运行：`E:\agent-space\thread_20261206_212830_13eb\evidence\run-r1-a3991888427749b1915d984a5ee3f24c`（`status=PASS`，**4,305** 文件，`manifest.sha256` = `ecaee3943344bcf11e14c2853e9a32585a62eb853a7f8750709b3a90facc12b1`）。

### 5.1 窗口化 vs Headless vs Sentis 同构建对照（5 局、`seed=2026120603`）

| 指标（ms） | 基线 Windowed Sentis（Stage B `c3`） | 复测 Windowed Sentis 对照（`c3s`） | **最终 Windowed ORT 主指标（`c3`）** | 最终 Headless ORT 对照（`c4`） |
| :--- | ---: | ---: | ---: | ---: |
| **选择 / 采纳 / 兜底 / 提交前失效 / 拒绝** | 312 / 311 / 1 / — / 1 | 312 / 312 / 0 / 0 / 0 | **312 / 312 / 0 / 0 / 0（0.000%）** | **312 / 312 / 0 / 0 / 0（0.000%）** |
| **完整决策 `FrozenToCandidate`（模型样本）P50** | 6.7880 | 7.0292 | **0.8252** | 0.8421 |
| **完整决策 `FrozenToCandidate`（模型样本）P95** | 12.8418 | 12.2961 | **2.1066** | 2.2034 |
| **完整决策 `FrozenToCandidate`（模型样本）P99** | 13.4874 | 12.9806 | **3.5958**（`< 5 ms` **PASS**） | 3.4669 |
| **完整决策（全窗 Model+Fallback）P99** | — | 12.9806（N=312） | **3.5958**（N=312，**PASS**） | 3.4669（N=312） |
| **完整决策（真实首窗后 `PostFirst` 稳态）P99** | 13.4874（N=311） | 12.9555（N=311） | **3.5666**（N=311，max `8.0538`） | 3.3845（N=311，max `3.9498`） |
| **真实首窗 `firstWindow`（`Req#1` / `TotalWall`）** | —（`59.806` `SOFT_TIMEOUT`） | — | **`local-ai-1`（`model`）：`34.7466` / `84.1593`** | **`local-ai-1`（`model`）：`43.3224` / `100.9856`** |
| **主线程等待 `SyncDispatchWaitMs` P50 / P99** | 4.9089 / 11.1904 | — / 11.2003 | **0.0000 / 0.0000** | 0.0000 / 0.0000 |
| **编码 `EncodeMs` P50 / P99** | 0.0210 / 0.0628 | — | **0.0167 / 0.0827** | — |
| **推理执行 `Execute` P50 / P99（max）** | 1.4521 / 2.5391 | — | **0.6360 / 1.9349**（`3.3717`） | — |
| **选动作 `DecodeAndResolveMs` P50 / P99** | 0.0048 / 0.0101 | — | **0.0022 / 0.0037** | — |
| **TableActor 捕获 `TableActorCaptureMs` P50 / P99** | 0.1299 / 3.1163 | — | 0.0909 / 3.3788 | — |
| **提交前持久化 / 复验 P50** | 10.7981 / 0.0822 | — | 8.5247 / 0.0606 | — |
| **权威提交 `AuthoritativeSubmitMs` P50 / P99（max）** | 34.0170 / 76.4935 | — | 25.6166 / 49.9972（`53.5037`） | — |
| **提交后持久化 `PostSubmitPersistMs` P50 / P99** | 4.2876 / 16.8923 | — | 3.2932 / 10.4860 | — |
| **单窗总挂钟 `TotalWindowWallMs` P50 / P99（max）** | 58.4899 / 127.1939 | — | 40.4990 / 73.8345（`243.4410`） | — |
| **权威 Deadline 余量（适用/无/失效/兜底/采纳/拒尝试）** | **未测** | 312/0/0/0/312/0；Accept Min `22,841 ms` | **312/0/0/0/312/0；Commit Min `22,896 ms` (P50 `22,965`), Accept Min `22,848 ms` (P50 `22,940`)** | 312/0/0/0/312/0；Accept Min **`22,836 ms`** |
| **帧耗 `frameMsStats` P50 / P99** | 11.0999 / 11.2019 (N=4966) | — | **11.0999 / 11.1899** (N=3793) | — |
| **GC Gen0/1/2 与托管内存净增** | 2652 / 2652 / 2652, `6,803,456 B` | — | 2954 / 2954 / 2954, `4,837,376 B` | — |
| **冷启动四项（5 局）** | `ColdTotal` R1 `72.70` / R2 `9.53`; `warmup5` `53.30`/`10.91` | — | `roomOpenToReadyMs`: P50 `95.4857`, Max `579.0823`; `ColdTotalMs`: P50 `22.9490`, Max `126.9217`; `Warmup5`: P50 `1.9131`, Max `5.7664`; `firstWindow`: `34.7466` | — |

> 注：R2 独立复核（`review-r2-ea5ccfd1`）同包窗口化 5 局实测 `P99 = 4.1742 ms`（312 模型采纳 + 1 个提交前 `STALE_STATE_VERSION` 废止未进 Actor，守恒退出 `0`）；合并 R1/R2 独立复核短路径缺 ORT DLL 与本轮 `c7e-missing-ort-dll-windowed`（exit 0，`MODEL_LOAD_FAILED -> DEGRADED_TO_BASIC`、68 次 Basic 采纳、0 拒绝、0 失效、`acceptMin=22,897 ms`）结果一致。

### 5.2 M3-06 端侧固定参考（Player ORT vs .NET ORT）

- `m306-ort-ref-verify`（[sentis-preflight-summary.json](file:///E:/agent-space/thread_20261206_212830_13eb/evidence/run-r1-a3991888427749b1915d984a5ee3f24c/cases/m306-ort-ref/sentis-preflight-summary.json)，SHA-256 `aacc2aae5e14574c4847311f9ae936de6b6e5c3e47a365ffc29194fdf18a1b2d`）：**PASS**，`global_max_abs_diff = 9.15527344E-05 <= 1e-4`，`pair01_bit_identical = true`，`valid_sample_count = 12`，`boundary_negative_count = 2`，`live_local_host_passed = true`。

### 5.3 包体对比（Basic 默认 / C04 普通 / L1 正式）

- `player-lite-default`（Manifest SHA `9a1b2265420799ef8b21367dd2ca4f8da93eedbeda34d4cce3405f94aca019bc`）：可交付 **`141,067,405 B`**（203 文件；含 `_DoNotShip` `574,980 B` 共 `141,642,385 B`），**0 ORT DLL / 公告**。
- `player-c04-ordinary`（Manifest SHA `e9d59c73597ee7bbf92b7115958139849eaae8f977f948aa4be1516b1f6e448f`）：可交付 **`141,066,692 B`**（202 文件；总 `141,641,672 B`），**0 ORT DLL / 公告**（确认非 ORT 普通 Windows 构建入口不受污染）。
- `player-lite-l1`（Manifest SHA `b851e9a19b48dc8a79e9b4e416f5ccf4511207020a6ac7adf510c8484fb119ae`）：可交付 **`158,358,761 B`**（208 文件；总 `158,933,741 B`）；可比 `player-lite-default` 增量 **`+17,291,356 B`**（变更 9 文件：`onnxruntime.dll +14,203,464`、`ThirdPartyNotices.txt +331,175`、`LICENSE +1,094`、`resources.assets +1,369,920`、`mahjong_l1_bc_v1.onnx +1,368,262`、`model_manifest.v1.json +16,781`、`G2LocalLiteBuild.json +468`、`globalgamemanagers +192`、`boot.config +0`）。

### 5.4 全套 17/17 Player 回归（全部 `exit=0`、`status=PASS`、136 牌/100,000 点守恒、0 千术、正常关房）

`c1`（70/70 Basic）、`c1b`（默认包显式 L1 -> `DEGRADED_TO_BASIC`/`TRUSTED_BINDING_MISSING`）、`c1c/c1d`（Basic 同种子复现）、`c2`（L1 包默认禁用 Basic）、`c3`（ORT 窗口化 5 局 `312/312` P99 **`3.5958 ms`**）、`c3b`（L1 同种子单局 `60/60`）、`c3s`（Sentis 同构建 5 局 `312/312` P99 `12.9806 ms`）、`c4`（ORT Headless 5 局 `312/312` P99 `3.4669 ms`）、`c5`（缺 `.onnx` `DEGRADED_TO_BASIC`/`ONNX_ARTIFACT_MISSING`）、`c6`（缺清单 `MANIFEST_MISSING`）、`c7`（篡改 `.onnx` `ONNX_HASH_MISMATCH`）、`c7c`（版本契约冲突 `RULESET_VERSION_INCOMPATIBLE`）、`c7d`（编译模型冲突 `COMPILED_MODEL_MISMATCH`）、`c7e`（短路径缺 ORT DLL `MODEL_LOAD_FAILED -> DEGRADED_TO_BASIC` 68/68）、`c8`（版本不匹配 `MODEL_VERSION_MISMATCH`）、`c9`（注入软超时 28/28 模型 + 3/3 兜底全部 `Applied`）。

---

## 6. 剩余瓶颈与后续注意项

1. **首轮第 1 窗口（Request #1 `CheatWindow`）冷 JIT 尾部延迟**：虽然 `P99` 稳定低于 `5 ms`（`3.5958 ms`），但单次冷运行首次窗口（如 `c3` `34.75 ms`、`c3b` `34.51 ms`、`c4` `43.32 ms`）偶发可逼近甚至越过 `30 ms` 软预算并走安全兜底（`c3b` N=60 下因此 P99 达 `34.5059 ms`）。若希望单局首窗也无毛刺，可在 `LoadAndWarmup` 后执行一次无副作用全链路编码-调度预热。
2. **Sentis 2.4.1 `S02` 误差与跨平台边界**：Sentis 仅用于指纹校验与对照，Windows 默认采用 ORT 1.24.4 CPU；Android 端另列，不包含在当前交付范围。

---

## 7. 证据路径清单（只读封存）

- 任务卡：`E:\agent-space\thread_20261206_212830_13eb\evidence\task-card.txt`
- Stage A / 基线 / 初轮 / R1 首败历史封存：
  - `E:\agent-space\thread_20261206_212830_13eb\evidence\stage-a\`、`run-baseline-a4ea870d53bb464d8fd3a19873c033c4`、`run-baseline-b1317cbcaa224b55898987490da9ef30`
  - `E:\agent-space\thread_20261206_212830_13eb\evidence\run-final-2e6396a2cb484aa2bf59f2969d7bcf01`
  - R1 返修历史与首败：`run-r1-aebc2aaf17614d61bdc8bddc908c0a03`、`run-r1-96151359eab9494e974cb1525cef5105`、`run-r1-b4f9a4764dbf42af940d40592ba792e0`、`run-r1-9a429aed76a642b8a3432ff388abff47`
- R1 / R2 独立复核参考目录：`E:\agent-space\thread_20261206_212830_13eb\review-r1-0a5ceefb`、`E:\agent-space\thread_20261206_212830_13eb\review-r2-ea5ccfd1`
- **R2 返修最终完整通过封存**：`E:\agent-space\thread_20261206_212830_13eb\evidence\run-r1-a3991888427749b1915d984a5ee3f24c`（`status=PASS`，**4,305** 文件，`manifest.sha256` = `ecaee3943344bcf11e14c2853e9a32585a62eb853a7f8750709b3a90facc12b1`）
