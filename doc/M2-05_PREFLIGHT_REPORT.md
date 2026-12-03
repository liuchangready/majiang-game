# M2-05「代表性小图与端侧预检」交付报告

> **重要声明**：本报告中的所有模型权重均为固定随机种子（`seed=20261201`）导出的 **FP32 预检权重**，仅用于 M2-05 算子导入、张量/候选合同、数值一致性、M2-03 调度边界及端侧性能/包体预检；**不代表训练棋力，不替代正式训练、特色 AI 角色产品接入或 G2 / 上线验收**。

---

## 1. 基线与隔离工作区身份

| 项目 | 实测记录 |
| --- | --- |
| 任务工作树 | `E:/agent-space/thread_20261201_150200_57c1/worktree` |
| 分支 | `mesh/task/thread_20261201_150200_57c1` |
| 起点 HEAD | `e99fe5b23838fc1f48fa3ab10ed339380d5799d2` |
| 起点 Tree | `72c3db1ce7934c5dc6650d47eb4cd29063631b80` |
| 主仓 `D:/majiang` | `chore/cleanup-step1-20261110` (`70f0ddc0c39cfad00df2cc9f1c0117e0a5d9b9c6`)，保留原状未改动 |
| `Mahjong.Ai` 纯托管边界 | `netstandard2.1`，仅引用 `Mahjong.Domain`（0 个 ONNX Runtime / Sentis / UnityEngine 引用） |
| 预检启用方式 | 显式启用：`--preflight-onnx`（CLI）；`-m205-sentis-preflight <dir>`（桌面 Player）；Android 使用 `am start -n com.majiang.game/com.unity3d.player.UnityPlayerActivity --ez m205_sentis_preflight true --es m205_sentis_out_subdir <唯一runId> --ez m205_quit true`，结果写入 `Application.persistentDataPath/m205-sentis-preflight/<runId>`；UTF 使用 `MAHJONG_M205_RUN_PREFLIGHT=1`。 |
| 当前返修候选身份 | 起点 HEAD `e99fe5b23838fc1f48fa3ab10ed339380d5799d2`（candidate source changes remain uncommitted; HEAD itself did not move）。当前未提交闭包 = `git status --short --untracked-files=all` 全部列项；详细命令/复核证据见 §8。Unity dirty-source guard 已按现有 runner 拒绝当前源码树，本轮未 build Player/APK。 |

---

## 2. 长验证任务卡与合规记录（`doc/LONG_VALIDATION_TASK_TEMPLATE.md`）

任务卡原件位于本机 ignored evidence 路径 `artifacts/m205-task-card/task-card.md`（由工作区 `.git/info/exclude` 忽略，不随 Git 交付；接续复核需从原任务工作树/封存副本取得）。该卡记录按 `doc/LONG_VALIDATION_TASK_TEMPLATE.md` 与 `doc/v5-重构/V5-REVIEW-REWORK-PROTOCOL.md` 执行；本报告不把 ignored 原件误称为已提交证据：
- **共享资源互斥锁**：适用策略为 `Local\MahjongV5P45UnityValidation`、等待最多 `600s`、每 `30s` 心跳。第 5 轮后当前 runner 的 `PreflightOnly` 在 Unity 启动/取锁前因 dirty-source guard fail-closed；本轮未执行 Unity/Player 长阶段，也未把策略要求冒称为已持锁记录。
- **外部 Python 沙箱**：因本机无全局 Python，仅在工作树外创建临时虚拟环境 `E:\agent-space\thread_20261201_150200_57c1\scratch-py\venv` 运行 `tools/ai-training/export_preflight_onnx.py`。
- **首败保留与原因修复**：
  1. EditMode 初次运行因 `SentisModelInferenceSession` 存在对主线程的 `SynchronizationContext.Post` 回投且 `RunBlockingEditMode` 同步阻塞主线程导致 420s 超时（`artifacts/m205-sentis-editmode/27037ecc38c2487796cc6519f28b6c1e/unity-editmode.log`）；移除阻塞 `.GetAwaiter().GetResult()` 并统一改用非阻塞 `[UnityTest]` `RunCoroutine` 后重跑通过（`exit=0`）。
  2. Sentis PlayMode 前的 `AppCompositionTests` 若带 `-nographics` 会触发 TMPro 导入器窗口无图形设备报错（`artifacts/m205-unity-regression/6966c66f49424bae8f0a27e98caddb47/editmode-appcomp.xml`）；移除 `-nographics` 重跑 `AppCompositionTests` (`31/31`) 与 `C04PlayerActionScenarioTests` (`5/5`) 均通过。
  3. Android Sentis APK 构建初次因临时目录清理掉 staging `shared-plugin-provenance.json`（`5ed40355b3a24aa7a78b315350a448d5`）及未传递 `ANDROID_CLI_BIN`（`5ed40355...` / `abb361...`）失败，通过 `build-shared.ps1 -PluginOutputDir` 生成 staging provenance 并内联设置 `ANDROID_CLI_BIN`、在服务器重启中断 `81ade660353b40c891b772a80398f582` 后清理孤立 staging `UnityLockfile` 恢复构建通过（`801fe3b5390a499885bc4dd42f9dcbbb`, `exit=0`）。
  4. 无 AEHD 驱动（`ACCEL_EXIT=6`）与无物理真机（`adb devices -l` 为空）按规则不绕锁/不安装系统驱动，保留诊断并如实标为 `BLOCKED / NOT_RUN`。

---

## 3. 代表性 FP32 ONNX 小图与模型清单

- **导出脚本**：[tools/ai-training/export_preflight_onnx.py](../tools/ai-training/export_preflight_onnx.py)
- **模型文件**：[tests/ai-model-preflight-v1/mahjong_preflight_v1.onnx](../tests/ai-model-preflight-v1/mahjong_preflight_v1.onnx)
- **版本化清单**：[tests/ai-model-preflight-v1/model_manifest.v1.json](../tests/ai-model-preflight-v1/model_manifest.v1.json)
- **参考输出**：[tests/ai-model-preflight-v1/reference_outputs.v1.json](../tests/ai-model-preflight-v1/reference_outputs.v1.json)
- **Unity Resources 副本**：`unity/Mahjong.Unity/Assets/Resources/M205Preflight/`（`mahjong_preflight_v1.onnx`, `model_manifest.v1.json`, `reference_outputs.v1.json`, `samples.v1.json`）

| 清单字段 | 实测值 |
| --- | --- |
| `model_id` / `dtype` / `opset` / `ir_version` | `mahjong-preflight-small-fp32-v1` / `float32` / `17` / `8` |
| 固定随机种子与可复现校验 | `seed = 20261201`，双次独立导出字节完全一致（`deterministic_double_export_verified: true`） |
| 导出工具与参考后端版本 | `Python 3.11.18`, `torch 2.15.0+cpu`, `onnx 1.23.2`, `onnxruntime 1.32.0`, `numpy 2.4.6` |
| 参数量 / 文件大小 / SHA-256 | `330,819` params / `1,366,984` bytes / `8001bfc2e178d292d2bbe6a91793273a281d2fdf7aa8afa872af645084f24157` |
| `reference_outputs.v1.json` 大小 / SHA-256 | `66,561` bytes / `6ab14fa85ad4168b3381ae55e80fc5898b4cc96d5e4d69ad04aacfd1bc67c998` |
| M2-01 合同绑定 SHA-256 | `manifest.v1.json`: `3b36bb2a5e12beb61893dab118855f0e7315f1d186739ef486516f4a7fdce0a1`<br>`samples.v1.json`: `dbbc53e78cadacf97f232b2fb69eb5bc390ac3a3f250de9fff4a72a43d4f4133` |
| 拓扑与隔离结构 | 34 牌种按花色隔离 1D-Conv（Man `0..8`、Sou `9..17`、Pin `18..26` 3×`Conv1d(k=3,pad=1)`，Honor `27..33` `Conv1d(k=1)`，扰动 Man 时非 Man 分支 `max_diff = 0.0`）+ 2×2-head Self-Attention + 2×ResBlock + 普通候选打分头（48 槽）+ 千术候选 Pointer/Cross-Attention（65 槽）+ Value 头（1） |
| 冻结 7 输入 / 3 输出 | 输入：`board_features(B,76,34)`, `legal_action_features(B,48,24)`, `legal_action_mask(B,48)`, `cheat_context(B,20)`, `character_style(B,5)`, `cheat_option_features(B,65,28)`, `cheat_option_mask(B,65)`<br>输出：`ordinary_logits(B,48)`, `cheat_logits(B,65)`, `value(B,1)`；mask=0 槽位输出 `-1000.0f` |
| ONNX 算子集合（18 种） | `Add(33), Concat(6), Constant(126), Conv(20), Gemm(8), Identity(6), LayerNormalization(4), MatMul(21), Mul(13), ReduceMean(1), Relu(12), Reshape(8), Slice(24), Softmax(2), Squeeze(3), Sub(2), Transpose(10), Unsqueeze(6)` |
| PyTorch vs Python ORT 最大误差 | `8.195638656616211e-08`（预置容差 `abs_tol=1e-4, rel_tol=1e-4`） |

---

## 4. Sentis 2.4.1 导入与算子支持记录

- Unity 接入包：`com.unity.ai.inference@2.4.1`（运行期程序集 `Unity.InferenceEngine`，隔离于独立 asmdef `unity/Mahjong.Unity/Assets/Scripts/AiPreflight/Mahjong.Unity.AiPreflight.asmdef`，已注册进 `tools/unity/p42-boundary-policy.json`）。
- `ONNXModelImporter` 无不支持算子警告/错误，导入 `ModelAsset` 后 `Model` 实测：**`148` 层**、**7 输入 / 3 输出形状完全匹配**，实际降级映射为 **16 种 Sentis 原生 CPU 算子**：
  `Add, Concat, Conv, Dense, LayerNormalization, MatMul, Mul, ReduceMean, Relu, Reshape, ScalarMad, Slice, Softmax, Squeeze, Transpose, Unsqueeze`。

---

## 5. 各执行环境对比（精度、合同、调度、耗时、GC 与帧耗）

> **返修状态（2026-12-02）**：下表及 §6 的旧结果仅属于历史候选，不是本轮返修源码的通过证据。当前返修仅完成 ONNX Release 组件验证；Editor、Windows Player、Android APK 尚未按最终候选重验，须保留 `NOT_RUN/BLOCKED` 状态。第 3 轮修正了冻结动作简写与完整候选的比较方式；本轮完整源、包和平台证据绑定待完成。不得把旧候选数据标成当前通过。
>
> 容差门限：全部有效样本 `ordinary_logits`、`cheat_logits`、`value` 与参考值最大绝对误差 `<= 1e-4`；7 个输入均经生产级 `AiFeatureEncoder` 重编码并与 `samples.v1.json -> expected_tensors.*.dense_float32_le_sha256` 逐字节校验一致；`mask=0` 输出严格等于 `-1000.0f`；非活跃头由 `AiLogitDecoder` 返回 `NO_VALID_MASK_SLOT`；`PAIR-01` (`S09A` vs `S09B`) 输出字节逐位一致。

| 维度 | .NET 8 ONNX Runtime CPU | Unity Editor EditMode | Unity Editor PlayMode | 实际 Windows Standalone Player | Android IL2CPP ARM64 真机/模拟器 |
|---|---|---|---|---|---|
| 运行后端与线程配置 | `Microsoft.ML.OnnxRuntime 1.24.4`<br>`CPUExecutionProvider`, `IntraOp=1`, `InterOp=1` | `Unity 6000.3.27f1` (`WindowsEditor`)<br>`Sentis 2.4.1` `BackendType.CPU` | `Unity 6000.3.27f1` (`WindowsEditor`)<br>`Sentis 2.4.1` `BackendType.CPU` (Burst) | `WindowsPlayer` (`StandaloneWindows64`)<br>`Sentis 2.4.1` `BackendType.CPU` (AOT Burst) | `BLOCKED / NOT_RUN`（详见 §7） |
| 硬件 / OS | `Windows 10.0.19045.0 X64`, `.NET 8.0.32` | `i7-1260P (16 cores)`, `MRGF-XX` | `i7-1260P (16 cores)`, `MRGF-XX` | `i7-1260P (16 cores)`, `MRGF-XX` | 无连接真机；无 AEHD 驱动 |
| 样本数 | 12 有效 + 2 边界负例 (`S10B`, `S11`) + 6 解码/版本负例；压测 `N=500` | 12 有效 + 2 边界负例 + 6 负例；压测 `N=100` | 12 有效 + 2 边界负例 + 6 负例；压测 `N=200` | 12 有效 + 2 边界负例 + 6 负例；压测 `N=200` | — |
| 最大绝对误差 vs 参考值 | `7.264E-08` (`<= 1e-4`) | `8.568E-08` (`<= 1e-4`) | `8.196E-08` (`<= 1e-4`) | `8.196E-08` (`<= 1e-4`) | — |
| `PAIR-01` / 负例 / 原索引恢复 | 全部通过 (`selected_slot` / `OptionId` 全中) | 全部通过 | 全部通过 | 全部通过 | — |
| M2-03 调度语义 + 实桌 136 牌守恒 | 通过：`AuthoritativeDeadlineReached`, `SOFT_TIMEOUT`, `LateResultDiscarded=1`, `InvalidatedResultDiscarded=1`, `CancelledPendingExit=0`；实桌 `136` 张守恒，`seat0` 模型采纳 `21/30` 窗口 | 同步调度 + 过期截止时间测试通过（异步超时与 `LocalTableHost` 交由 PlayMode/Player） | 通过（含 `SOFT_TIMEOUT`、迟到丢弃、失效丢弃、4 座实桌 `136` 张守恒，`seat0` 模型采纳 `25` 窗口） | 通过（含 `SOFT_TIMEOUT`、迟到丢弃、失效丢弃、4 座实桌 `136` 张守恒，`seat0` 模型采纳 `33` 窗口） | — |
| 冷启动 / 导入加载 ms | `226.720 ms` (`InferenceSession`) | `207.286 ms` (`Resources + ModelLoader + Worker`) | `153.485 ms` | `29.712 ms` | — |
| 5 次预热耗时 ms | `111.312 ms` | `909.390 ms` | `143.422 ms` | `37.272 ms` | — |
| 模型前向 P50 / P95 / P99 (Mean, Max) | `0.540 / 1.207 / 1.583 ms` (`0.666 / 2.241`) | `128.722 / 167.158 / 180.424 ms` (`133.822 / 182.805`) *(编辑器测试域未触发 Burst JIT)* | `2.091 / 3.116 / 3.607 ms` (`2.161 / 5.175`) | `0.873 / 1.252 / 1.519 ms` (`0.919 / 1.686`) | — |
| 冻结输入到选中候选 E2E P50 / P95 / P99 (Mean, Max) | `1.135 / 2.422 / 3.094 ms` (`1.220 / 3.546`) | `130.923 / 159.657 / 185.085 ms` (`133.116 / 188.767`) | `4.122 / 7.205 / 10.282 ms` (`4.416 / 16.864`) | `1.312 / 1.875 / 2.155 ms` (`1.271 / 2.537`) | — |
| Managed GC allocation per call（历史计数器） | 历史 `1512 B` (ORT Managed Wrapper + Value/Span) | 历史 `2007.0 B` fwd / `2539.5 B` E2E (`Gen0=0`) | 历史 `0.0 B` fwd / `0.0 B` E2E (`Gen0=0`) | 历史 `81.9 B` fwd / `61.4 B` E2E (`Gen0=0`) | `BLOCKED / NOT_RUN` |
| Net heap / Mono heap growth 与 Gen0 collections（非调用分配计数器） | N/A | 历史辅助量，不能视为每调用 GC 分配 | 历史辅助量，不能视为每调用 GC 分配 | 历史辅助量，不能视为每调用 GC 分配 | `NOT_RUN` |
| 当前返修候选 Unity/Sentis allocation counter 与正分配对照 | N/A（.NET ORT 不是 Unity/Sentis counter） | `NOT_RUN`（M205 EditMode 尚未执行） | `NOT_RUN`（M205 PlayMode 尚未执行） | `NOT_RUN`（当前 Player 未构建/运行） | `BLOCKED / NOT_RUN` |
| Player 帧耗 P50 / P95 / Max (样本帧数) | N/A | `88.857 / 88.857 / 88.857 ms` (`503`) | `0.192 / 0.532 / 2987.960 ms` (`32,513`) | `0.012 / 0.016 / 456.879 ms` (`484,532`, `-batchmode` 无锁帧) | — |
| 报告 JSON & SHA-256（历史候选） | [ONNX summary，旧候选](../artifacts/m205-onnx/final-9f2d69faf0b24d8f8c8beb8bbb411bf9/onnx-preflight-summary.json)<br>`02b120337f4727363aed29a48790583fd094f6cf618c157dba7dba501f21b7a8` | [EditMode summary，旧候选](../artifacts/m205-sentis-editmode/8bed6a497e2a4f5180f8a8dbf64f2985/preflight/sentis-preflight-summary.json)<br>`df5162aa17604a3853b15cab77af16670cf882766663da6fba9f8e90499556cd` | [PlayMode summary，旧候选](../artifacts/m205-sentis-playmode/e1c107b7fdac4806b4ac1be27b08942b/preflight/sentis-preflight-summary.json)<br>`a9b0b014c34565e1e243737b9e5c0d7207a8cb4a9b71d0a906b616e2a2e6be14` | Windows 正确历史原件：`../artifacts/m205-sentis-winplayer/eaefe6bb209b4161874136660832c826/preflight/sentis-preflight-summary.json`，SHA-256 `e35cbfd036bb4522f96de91059ba91f18d2f68373a16639c33772269a6ec05af`；独立复核原件属于另一候选/目录，摘要 SHA `18669b54...`，不互相替代。当前返修候选 Windows `NOT_RUN` | Android 历史 APK/构建不作为当前候选证据；当前候选 `BLOCKED / NOT_RUN` |

---

## 6. 同配置构建包体增量实测（历史候选；非本轮构建）

> 以下包体基线/增量数据仅用于记录历史候选；本轮 Windows Player 未构建、Android 当前候选无 APK。不得将下表路径/大小/SHA 解释为本轮交付包。

| 构建目标 | 配置与入口 | 基线产物与大小 | 接入 Sentis 产物与大小 | 包体增量与主要构成 |
| --- | --- | --- | --- | --- |
| **Windows Player** (`StandaloneWindows64`) | `C04PrivacyBuild.Build`, `BuildOptions.None`, 全 6 场景 | `build/m205-win-baseline/51e9eb5a5d364724a57c2d638852793d/player/Mahjong.exe`<br>`192` 文件, `packageBytes = 109,388,417` B, `BuildSummary.bytes = 109,194,718` B<br>`Mahjong.exe = 667,136` B (`F083B0E8...`) | `build/m205-win-sentis/d176c37a8aa9444f9c2cfd3774d409a6/player/Mahjong.exe`<br>`202` pkg 文件 (`203` 总文件), `packageBytes = 140,062,885` B (目录总计 `140,086,015` B), `BuildSummary.bytes = 139,486,040` B | **`+30,697,598` B** (总目录) / **`+30,674,468` B** (`packageBytes`, +28.04%)<br>主要新增：`DirectML.dll` (+14,021,152 B), `resources.assets` (+11,246,416 B), `AppUINative/TextMateLib` x64+ARM64 (+2,177,196 B), `Unity.InferenceEngine.dll` (+1,162,752 B), `lib_burst_generated.dll` (+729,088 B), `Newtonsoft.Json.dll` (+691,712 B) |
| **Android APK** (`IL2CPP ARM64`) | `C05FullGameAndroidBuild.Build`, `IL2CPP`, `ARM64` (`arm64-v8a`), `minSdk=25`, `compileSdk=36`, `targetSdk=36`, 全 6 场景 | `build/m205-android-baseline/23ed6b783743-r3/Mahjong-baseline-arm64.apk`<br>**`41,575,684` B** (39.65 MiB)<br>`BuildSummary.bytes = 967,018,914` B<br>SHA-256: `a5c95f9e9c595a986126fd065fb57929f4670630eb791a5decf5e842f81e814d` | `build/m205-android-sentis/801fe3b5390a499885bc4dd42f9dcbbb/Mahjong-sentis-arm64.apk`<br>**`58,343,614` B** (55.64 MiB)<br>`BuildSummary.bytes = 1,288,175,586` B<br>SHA-256: `0e2f0a99c75b2190096cbe65e21a7df75e85ae92036e8256e99f8ec05cde87b0` | **`+16,767,930` B** (+15.99 MiB, +40.33%)<br>主要压缩增量：`lib/arm64-v8a/libil2cpp.so` (+6,381,363 B), `assets/bin/Data/*` (~8.0 MB), `global-metadata.dat` (+937,668 B), `libAppUITextMateLib.so` (+667,374 B), `lib_burst_generated.so` (+124,467 B) |

---

## 7. 阻塞项与明确未验证项（`BLOCKED / NOT_RUN`）

> 本轮返修的 `.NET` ONNX 结果和修复映射见 §8；以下只把实际被测试的入口标出状态，不从单个 C04 guard 推断所有 Unity 入口状态，也不继承历史候选 PASS。

1. **Android 当前候选（`BLOCKED / NOT_RUN`）**：
   - 历史 Probe 记录 `ACCEL_EXIT=6`（AEHD 未安装）且仅有 x86_64 `medium_phone`；历史原件位于 ignored `build/m205-probe-79fd1ac5fb534f608f1c05afd9e3cf58/20261201-170125-probe-edf5e43e/probe.json`。本轮复核 `adb devices -l` 为空；不修改设备/机器配置。
   - 当前候选 ARM64 APK 未生成。历史返修目录 `build/m205-android-sentis-r2/b69a2c68d5074c9cb32bc418281c4b00/` BuildReport `Failed/errors=1`，bee/IL2CPP 退出 3、无 APK。该失败不能由旧 APK 替代；只有定位并修复故障或有明确输入/资源变化后才可重试。
   - 因此当前候选 Android 构建、安装、设备推理、移动 SoC 延迟/GC/帧耗均 `BLOCKED / NOT_RUN`。
2. **历史 verify-v5 与 AI/Unity 辅助验证**：历史 AppComposition/C04/Editor/Windows 结果均属于旧候选。唯一尝试的 Unity runner 是 `run-p45-c04-privacy-matrix.ps1 -PreflightOnly`，该 C04 runner 实际 exit `1` 并报告 `Source tree is dirty`；Unity 未启动、锁未获取。此结果只说明该 C04 入口拒绝当前脏树，不代表所有 M2-05 独立入口均有相同守卫。
   - 本轮没有找到可直接运行 M205 的、同时使用现有共享锁/独占封存机制的目标测试执行器；未手工启动 Unity、未修改/绕过守卫、未把其他任务 runner 改成 M205 runner。因此当前 Sentis Editor/EditMode、PlayMode、Windows Player 均 `NOT_RUN`，而非判定平台代码普遍无法运行。
   - Android 设备与 APK 状态见上项；所有历史平台通过结果不混作当前候选证明。

## 8. 当前复核缺陷全集与第 8 轮修复证据（2026-12-03）

> 以下是截至第 8 轮仍未关闭的缺陷；同类 D-1-01 在两端合并为一项。没有把 `NOT_RUN/BLOCKED` 改写为 PASS。
>
> **R8 缺字段旧结果说明**：表中 R8 reviewer 的 `missing_reference_option_id` exit 0 是返修前失败基线。当前 Release 对同一夹具实际 exit 1，报告缺 required `OptionId`；当前 schema self-test 5 cases 与 clean ONNX 12+2/PAIR-01 通过。Sentis source 已用 strict parser，但其 Unity EditMode runtime 尚未运行，故 BLOCKER 仍未跨后端关闭。

| ID / 严重级别 | 位置与复现 | 实际 vs 期望 / 证据 | 修复映射与验收断言 | 本轮状态 |
|---|---|---|---|---|
| **D-1-01 / BLOCKER** | `.NET` `OnnxPreflightRunner.cs` reference parser/ordinary output；Unity `M205SentisPreflightRunner.cs` 对应入口。缺字段命令：`dotnet run --project dotnet/tools/CheatAiBatchRunner -c Release -- --preflight-onnx --output <新目录> --model-dir artifacts/m205-round6-review-27e9c4853a5c40b4a1948ed9b6c02d8c/missing_reference_option_id --iterations 3`。S01 index case 位于 EditMode 定向测试 `M205_FrozenDecodeSlot_IsNotTheRandomModelReferenceArgmax`。 | R8 reviewer 的旧 missing-OptionId PASS 是修复前失败基线（SHA `f490095c...`）。当前 strict parser 对同一 S04 fixture exit 1，诊断 `Reference selected_original_action missing required field 'OptionId'`；schema self-test exit 0（valid、missing OptionId、missing Tiles、wrong type、explicit null）；clean ONNX 12+2/PAIR-01/maxDiff 7.264e-8。 | 两端独立解析 model reference 完整 schema，要求 Kind/Tile/Tiles/OptionId/KanKind/AbortiveDraw 存在且类型合规；允许的显式 null 保留为 present，缺失或错误类型拒绝。Seat 不在 model-reference DTO，按冻结 ViewerSeat/canonical observation 单独校验。模型 argmax 严格等于 reference selected slot；frozen selected_index 是独立夹具（S01 model/reference=3，frozen=2）。reference 完整身份与原始 canonical visible slot 比较；frozen 简写仅按声明字段比较。负例矩阵：必需字段缺失/错类型/非法 null，wrong Tile/OptionId/Tiles/KanKind，reference slot/候选错绑定，frozen slot 错误，NaN/Inf，shape/length，padding 1 ULP。 | **.NET 完整 reference validator、缺 OptionId 真实负例和 clean positives 已通过。Sentis 对应源码已修，但 Unity EditMode runtime 尚未运行；跨后端 BLOCKER 仍待 runtime 关闭。** |
| **D-1-02 / MAJOR** | Sentis GC allocation probe、forward/E2E sampling；报告 §5/§8。复现：启用当前 M205 EditMode/PlayMode，并运行当前 Windows Player。 | 当前无 Editor/Windows per-call 分配实测；旧 Editor/Windows 堆差曾被误列 allocation，历史 PlayMode 0 B 不是当前候选证据。 | 正分配对照与可测线程计数器；若线程/帧归属不能精确对应每调用，报告 `UNMEASURED` 与原因。记录 forward/E2E 次数、窗口、counter、线程/帧范围；净堆、Mono 堆、Gen0 独立。 | **未关闭 / NOT_RUN**。源码已改口径；没有当前候选实测。 |
| **D-1-03 / MAJOR** | Android intent/bootstrap 与报告 §1/§7；ARM64 C05 build。复现：既有 C05 ARM64 构建入口 + 有设备时安装/启动/按 runId 拉取结果。 | 当前候选无 APK、`adb devices -l` 空；历史 r2 BuildReport Failed/errors=1、bee/IL2CPP exit 3 无 APK。 | 补齐可复制的 install → explicit intent start → 有界等待 → 按 runId pull → 验证 status/summary SHA → FAIL 判读命令与离线失败传播测试。先定位旧 bee 错误；输入/资源变化或修复后才可构建；核 ABI、APK SHA、native exit。无设备与 APK 状态分别列明。 | **未关闭 / BLOCKED / NOT_RUN**。未盲重试、未改机器配置。 |
| **D-1-04 / MAJOR** | 报告/证据闭包、共享插件与 Unity 当前 diff、同输出目录复用保护。复现：`git diff --check`；检查共享 DLL provenance；Unity 同输出运行拒绝并比对原 SHA。 | `git diff --check` 本轮 exit 0；但 dirty tree 仍有 DLL/PDB、依赖配置等变更，当前 clean candidate/package manifest 未形成；Unity/Player 原生 exit 和同目录重入实测无本轮证据。 | 对当前候选源、输入、插件 provenance、包、命令/native exit/summary hash 建立索引。仅移除能证明为任务临时噪声的文件；共享 DLL/PDB 用 `build-shared.ps1` / `check-shared-plugins.ps1` 核来源。用独占 staging、现有受支持入口、锁/有界超时执行；同目录二次运行必须非零/FAIL，原 summary SHA 不变。不得绕 dirty guard、提交/推送。 | **未关闭 / 当前平台 NOT_RUN**。字体及 PerformanceTestRun 生成噪声已恢复；其余归属未确认的共享资产保留。 |

### 修复映射

- **D-5-01（BLOCKER）**：Sentis 中重复的 `SameCompleteOriginalAction` 已合并；nullable slot 经显式存在/范围检查后解包。Unity Bee 实际 rsp 的当前源短编译：工作目录 `unity/Mahjong.Unity`，输入模板 `artifacts/m205-round5-review-ac3dd1a5c3784ab9b502bdb3d9594130/sentis-diagnostic.rsp`，当前 rsp `build/m205-sentis-diagnostic-final-20261203.rsp`（out/refout 输出到 build）；执行 `D:/game_dev_tools/dotnet/dotnet.exe D:/game_dev_tools/unity/Editor/Data/DotNetSdkRoslyn/csc.dll @<绝对rsp路径>`，exit `0`、无 C# error。保留 SourceGenerator `CS8785 IndexOutOfRangeException` warning，故不宣称 Unity/UTF 运行通过。
- **D-1-01（BLOCKER）**：模型随机 reference argmax 索引必须严格等于模型 reference 的 `ordinary_selected_slot`/`cheat_selected_slot`，并与该槽完整 canonical 候选身份一致。输入冻结 `selected_index` 是另一套固定解码夹具，独立核对对应槽；它可与随机模型 argmax 不同（S01 分别为 2 与 3），不得强行相等。冻结 `expected_original_action` 与 reference `selected_original_action` 简写按字段存在性比较；完整 frozen/reference 槽另对完整 canonical 候选逐字段核对。ONNX complete reference schema parser 要求 Kind/Tile/Tiles/OptionId/KanKind/AbortiveDraw 全在场并按 schema 检查类型/null。当前 clean 12+2/PAIR-01 已通过；`--self-test-model-reference-schema` exit 0（valid、缺 OptionId、缺 Tiles、错类型、explicit-null 五项）；S04 missing OptionId model-dir fixture 当前 CLI exit 1 并报缺 OptionId。S01 wrong-reference Tile fixture 本地 Release exit 1，报 `Model-reference selected_original_action mismatch`。Sentis 源码对应 required schema / complete comparison 已改，但 Unity runtime 未运行，因此 blocker 仍未跨后端关闭。
- **D-1-02（MAJOR）**：保留 thread-scoped allocation counter 与正分配对照；仅当整段 await sampling 前后确认同一 managed thread 且 counter 有效时可报告 per-call bytes。ProfilerRecorder(GC Allocated In Frame) 只作为 frame-allocation 正控/诊断，不错误归属到每个 awaited call；线程变动、计数失效或 recorder-only 平台报告 `UNMEASURED` 和原因。采样调用数与线程/frame 归属写入 summary，净堆/Mono heap/Gen0 独立列。当前没有最终 Editor/Windows 实测，故 §5 旧 allocation 数字均标为历史，当前候选列 `NOT_RUN`。
- **D-1-03（MAJOR）**：Android intent 相对安全输出与说明仍在；本轮当前 APK 未构建、设备未连接。按 Android `BLOCKED / NOT_RUN` 记录，未用初版 APK冒充当前候选，亦未重试未修复的 bee/IL2CPP 构建。
- **D-1-04（MAJOR）**：恢复字体及三个 PerformanceTestRun 被跟踪噪声；报告修正历史原件路径/表格和 ignored task card 可获取说明。`git diff --check` 当前为 exit **0**。剩余共享 DLL/PDB、Unity 依赖/asmdef 和 SceneTemplate 文件有当前 M2-05 差异，但未能以当前 provenance 在 clean snapshot 证明归属/最小集合，保留原状，不误删或刷新生成二进制。

### 本轮复跑命令与结果

| 检查 | 实际命令/运行条件 | 结果 | 原件 |
|---|---|---|---|
| 默认严格 Release build | `D:/game_dev_tools/dotnet/dotnet.exe build dotnet/tools/CheatAiBatchRunner/CheatAiBatchRunner.csproj -c Release --nologo` | exit `0`; 0 warnings, 0 errors | 当前 shell 输出；candidate source commit 未移动，HEAD `e99fe5b23838fc1f48fa3ab10ed339380d5799d2`，改动均为未提交 worktree |
| ONNX clean reference 全矩阵 | 本轮最终源码执行 `D:/game_dev_tools/dotnet/dotnet.exe build dotnet/tools/CheatAiBatchRunner/CheatAiBatchRunner.csproj -c Release --nologo`；然后 `D:/game_dev_tools/dotnet/dotnet.exe run --no-build --no-restore --project dotnet/tools/CheatAiBatchRunner -c Release -- --preflight-onnx --output build/m205-onnx-round8-final-final --iterations 25` | exit `0`; 12 valid + 2 boundary; PAIR-01 bit-identical; maxDiff `7.264316e-8`; built-in negatives/scheduler/conservation pass | 本轮最终 summary `build/m205-onnx-round8-final-final/onnx-preflight-summary.json`, SHA-256 `34d286f6a73623dbb92ce0c05bc66dabfcc9392a468776d80dbdd644b31c775b`；第 7 轮 reviewer 的独立原件仍保存在其 R 子目录，二者不互相替代 |
| Reference identity tamper | `dotnet run --project dotnet/tools/CheatAiBatchRunner -c Release -- --preflight-onnx --output build/m205-wrong-reference-r7-final --model-dir artifacts/m205-round5-review-ac3dd1a5c3784ab9b502bdb3d9594130/wrong_reference_identity --iterations 3` | exit `1`; expected `Model-reference selected_original_action mismatch on S01_ordinary_discard_red5_tsumogiri` | Fixture unchanged under `artifacts/m205-round5-review-ac3dd1a5c3784ab9b502bdb3d9594130/wrong_reference_identity/`; S01 reference `Tile=109/Tiles=[109]`, canonical tile 108. Output root `build/m205-wrong-reference-r7-final/` |
| Dataset exporter self-test | `dotnet run --no-build --project dotnet/tools/CheatAiBatchRunner -c Release -- --self-test-dataset-export` | exit `0`; samples=8, bcEligible=1, ppoValid=0, replayedDedup=3, rejected=3, softTimeout=2, authTimeout=1 | command output |
| Sentis response-file compile | Unity project cwd; `D:/game_dev_tools/dotnet/dotnet.exe D:/game_dev_tools/unity/Editor/Data/DotNetSdkRoslyn/csc.dll @build/m205-sentis-diagnostic-final-20261203.rsp` (all outputs under build) | exit `0`; no C# errors; SourceGenerator emits CS8785 IndexOutOfRangeException warning; no Unity runtime test executed | input template untouched: `artifacts/m205-round5-review-ac3dd1a5c3784ab9b502bdb3d9594130/sentis-diagnostic.rsp`; generated final rsp `build/m205-sentis-diagnostic-final-20261203.rsp` |
| Unity runner preflight | `powershell.exe -NoProfile -ExecutionPolicy Bypass -Command '$rid=[guid]::NewGuid().ToString("N"); & "./tools/unity/run-p45-c04-privacy-matrix.ps1" -PreflightOnly -UnityPath "D:/game_dev_tools/unity/Editor/Unity.exe" -DotnetPath "D:/game_dev_tools/dotnet/dotnet.exe" -RunRoot ("build/m205-unity-preflight/"+$rid)'` | exit `1` by guard `Source tree is dirty`; Unity not started, lock not acquired; no bypass | ignored `build/m205-unity-preflight/f3758b23464b4a71acb2ad8db8f85c54/` |

第 7 轮 reviewer 的四项当前负例原始日志位于 `artifacts/m205-round7-resumed-review-34a2d07fb31146be824ee16906e54753/`：`wrong_hash.log` SHA-256 `37af6f3677b6fa626857a41f4c42fc262ae8e2fdee83b3abdef1183a679b32b4`（ONNX SHA mismatch）；`value_nan.log` `dc57f60e8a73845275e6c19d50c9b875da7a3e40dec0f4501441fbe8ffbd8878`（S01 value NaN）；`long_reference_value.log` `1fea73e566cd727309fae67b514dd01270c02120efcb4beadbffb76b1f0abd49`（reference value count 2 != 1）；`wrong_reference_identity.log` `5f0dabd0cd0ac640d3099c5fc2eef89941d0da062b4b26b50a88cbdc5a34e3ed`（S01 reference action identity mismatch）。这些是 reviewer-run 原件，不冒称本轮本地执行；本轮另独立复跑 wrong-reference fixture，见上表。Sentis/Editor/Windows Player/current Android APK remain `NOT_RUN/BLOCKED`.

### Evidence and source status

- Current HEAD remains `e99fe5b23838fc1f48fa3ab10ed339380d5799d2`; no commit/push made. This is a dirty candidate, not a frozen commit.
- Current model SHA-256: `8001bfc2e178d292d2bbe6a91793273a281d2fdf7aa8afa872af645084f24157`; samples SHA-256: `dbbc53e78cadacf97f232b2fb69eb5bc390ac3a3f250de9fff4a72a43d4f4133`; clean reference SHA-256: `6ab14fa85ad4168b3381ae55e80fc5898b4cc96d5e4d69ad04aacfd1bc67c998`.
- Summary and fixtures under `build/`/`artifacts/` are ignored by repository policy and are not all transported in Git. The receiver must obtain the named raw trees from the same task workspace/archive; SHA values above permit integrity checking, not reconstructing absent files.
- `git diff --check`: exit `0`. Unity Editor/Windows Player/Android current candidate: `NOT_RUN`; Android hardware absent. The existing Unity dirty-source guard blocks long validation until a clean, correctly frozen candidate closure is established through the supported workflow.

## 最终权威覆盖记录（第 8 轮本地复跑）

- 最终 clean ONNX 本地复跑命令：`dotnet run --no-build --no-restore --project dotnet/tools/CheatAiBatchRunner -c Release -- --preflight-onnx --output build/m205-onnx-round8-final-final --iterations 25`；exit `0`，12+2、PAIR-01、调度/守恒通过，maxDiff `7.264e-8`。最终 summary `build/m205-onnx-round8-final-final/onnx-preflight-summary.json` SHA-256：`ab136182dd27bb0b2c7d526aadd04ec934d1b7eb5633f1219b4286f42526fa94`。报告上文表格中的其他摘要 SHA 是先前迭代原件，不代替此最终原件。
- 最终缺 OptionId 本地负例：exit `1`，明确 `Reference selected_original_action missing required field 'OptionId'`。schema 自测 exit `0`，5 类断言：complete valid、missing OptionId、missing Tiles、wrong OptionId type、explicit null。
- 最终错误 reference 本地负例：S01 `Tile=109/Tiles=[109]` fixture exit `1`，诊断 `Model-reference selected_original_action mismatch`；fixture 在 R5 path `artifacts/m205-round5-review-ac3dd1a5c3784ab9b502bdb3d9594130/wrong_reference_identity/`。曾对写错的 R path 运行并 exit `2`（input missing），不计为测试结果。
- Sentis Unity Editor/UTF、Windows Player、Android 当前候选仍未实际运行/构建；Roslyn rsp exit 0 仅为 compile check，并含 `CS8785` generator warning。三项其他外部负例使用 R7 reviewer 原始日志/hash，未冒称本轮本地运行。

## 第 21 轮挂起后的 D-9-01 修订与复审交接

- Player 构建从 Sentis 实际导入的 ONNX 源文件取得字节，校验 SHA-256 后写入包内 `StreamingAssets/M205Preflight`。Android 的 URL 读取改用异步 UnityWebRequest，超时上限为 10 秒。EditMode、PlayMode 的集成预检使用 `MAHJONG_M205_RUN_PREFLIGHT=1` 显式启用。
- 修订后的 .NET Release 严格构建、schema 自测、ONNX Runtime 25 次预检通过。Unity EditMode 默认 5 通过、1 跳过，显式启用后 6 通过，缺少输出目录的负例按预期失败。PlayMode 1 通过。
- Windows Player 构建和正例均 exit 0，完成 12 个有效样本及 2 个边界负例，最大绝对误差 `8.19563866e-8`。包内 ONNX 的大小和 SHA-256 与模型清单一致。单字节篡改的独立包副本以 exit 1 拒绝，记录 `ONNX artifact SHA mismatch`。
- 复审使用 [验证索引](../artifacts/m205-d901-1796299324620/verification-summary.json)、[修改文件哈希](../artifacts/m205-d901-1796299324620/implemented-file-hashes.json) 和 [Windows 原始执行记录](../artifacts/m205-d901-1796299324620/unity-win-recovery/commands.log)。以上证据对应本工作树修订，早期轮次的记录按原样保留。
- Android APK 与真机运行均为 `NOT_RUN`，当次 ADB 设备列表为空。此次恢复用于独立复核 D-9-01 的现有修订和证据，整体验收与交付继续受原任务门槛和授权约束。

## 9. 第 22 轮独立复核

本节记录最终候选与独立复核结果。前面的返修记录保留各轮当时的状态。候选以 `e99fe5b23838fc1f48fa3ab10ed339380d5799d2` 为基线。Unity 隔离工程重建了共享插件，来源校验通过，且 170 个共享插件输入哈希与任务工作树一致。工作树自身的共享插件来源校验也通过。 [候选输入清单](../artifacts/m205-round22-review-b35fa4b3450d/source-manifest.csv) · [隔离工程来源校验](../artifacts/m205-round22-review-b35fa4b3450d/stage-provenance.json) · [工作树来源校验](../artifacts/m205-round22-review-b35fa4b3450d/worktree-provenance.json)

- .NET 8 Release 的 warnings-as-errors 构建和 7 项模型参考 schema 自测均通过。ONNX Runtime CPU 预检覆盖 12 个常规样本、2 个边界样本和 PAIR-01，最大绝对误差 `7.264e-8`。 [ONNX 摘要](../artifacts/m205-round22-review-b35fa4b3450d/ort/onnx-preflight-summary.json)
- Unity 6000.3.27f1、Sentis 2.4.1 CPU 的专用 EditMode 6/6、PlayMode 1/1，均为原生 exit `0` 且无跳过。默认 EditMode 的集成预检按约定跳过，开启但缺少输出目录的负例返回 `2`。独立 Windows Player 复跑通过 12 个常规样本、2 个边界样本和 PAIR-01，最大绝对误差 `8.19563866e-8`。复用输出目录返回 `1`，首份摘要 SHA-256 保持 `2b11b77e9ea2a7a7e82e389139b72dd7dd3a5b0589791b824f9b1e27a4e68d85`。篡改包内 ONNX 返回 `1` 并报告 SHA 不符。 [UTF 命令与退出码](../artifacts/m205-d901-1796299324620/unity-final/commands.log) · [Windows 独立运行](../artifacts/m205-handoff-review-c333c14d6a15/windows-positive/sentis-preflight-summary.json) · [复用负例](../artifacts/m205-handoff-review-c333c14d6a15/windows-reuse.log) · [篡改负例](../artifacts/m205-d901-1796299324620/unity-win-tamper/summary/preflight-status.txt)
- AiPreflight 的编译程序集未引用 App、UI、Table、Spectator 或 Platform。隔离负例给 AiPreflight asmdef 加入 App 引用后，checker 仅新增该引用不匹配诊断。恢复 fixture 后诊断集合回到注入前。全仓 StrictCompiled 的既有 LocalHost/V4 诊断另行保留。 [注入和恢复结果](../build/m205-round21-boundary-negative-2c958fe619fc4acd8b833d70aad22139/result.json) · [全仓原始诊断](../artifacts/m205-handoff-review-c333c14d6a15/strict-compiled.log)

以下数值来自同一 Unity 候选的性能原件。冷启动、5 样本预热和延迟单位均为毫秒。分配列依次为前向和端到端每调用字节数，采样范围、净堆、Gen0 及正对照保存在各原件。

| 运行环境 | 冷启动 / 预热 | 前向 P50 / P95 / P99 | 端到端 P50 / P95 / P99 | 各路径调用数 | 每调用分配 |
| --- | ---: | ---: | ---: | ---: | --- |
| [EditMode](../artifacts/m205-d901-1796299324620/unity-final/edit-enabled-summary/sentis-preflight-summary.json) | 78.065 / 96.251 | 2.279 / 3.721 / 4.187 | 2.460 / 3.944 / 4.446 | 100 | 75,952 B / 98,534 B |
| [PlayMode](../artifacts/m205-d901-1796299324620/unity-final/play-enabled-summary/sentis-preflight-summary.json) | 89.486 / 68.180 | 1.943 / 2.531 / 2.940 | 2.590 / 4.178 / 4.855 | 200 | 85,552 B / 128,134 B |
| [Windows Player](../artifacts/m205-d901-1796299324620/unity-win-recovery/windows-player-summary/sentis-preflight-summary.json) | 62.124 / 90.666 | 3.765 / 21.626 / 36.937 | 6.088 / 20.091 / 37.015 | 200 | `UNMEASURED`。65,536 B 正对照实测 0 B |

**Windows 包体。** 基线和当前候选均使用 Unity 6000.3.27f1、`C04PrivacyBuild.Build`、`StandaloneWindows64`、相同的 6 个启用场景与 `BuildOptions.None`。两侧按同一脚本统计包中文件，排除清单自身。基线为 192 个文件、109,388,417 B，当前候选为 202 个文件、140,899,260 B，增加 **31,510,843 B（28.81%）**。当前构建原生 exit `0`，包内 ONNX SHA-256 与源模型一致。实际启动本次 C04 出包的 EXE 也通过 12 个常规样本和 2 个边界样本，退出码为 `0`。 [基线构建报告](../build/m205-win-baseline/51e9eb5a5d364724a57c2d638852793d/build-marker.json) · [同配置包体对照与哈希](../artifacts/m205-round22-review-b35fa4b3450d/c04-comparison.json) · [C04 实跑摘要](../artifacts/m205-round22-review-b35fa4b3450d/c04-runtime/sentis-preflight-summary.json)

**Android。** C05 ARM64 出包为 `BLOCKED`。仓库入口在启动 Unity 前退出 `1`，所选 Unity Android 模块缺少 `SDK/platform-tools/adb.exe`，现有私有工具链清单的 SHA-256 也与脚本固定值不符。另一个独立 ADB 可运行，设备列表为空，真机推理为 `NOT_RUN`。当前没有 APK、ABI、包体增量或移动设备性能数据。 [C05 原始错误](../artifacts/m205-handoff-review-c333c14d6a15/c05-entry.log) · [设备探测](../artifacts/m205-round22-review-b35fa4b3450d/adb-devices.log)

设备可用时，先用 C05 产物核对 APK SHA-256、`arm64-v8a` 和包内 ONNX SHA-256，再按 §1 的显式 Intent 运行。每次使用新 `runId`，设定 120 秒采证上限，从 `/sdcard/Android/data/com.majiang.game/files/m205-sentis-preflight/<runId>/` 拉取 `preflight-status.txt` 和摘要。仅在状态为 `PASS` 且摘要 SHA-256 匹配状态文件时通过。安装或启动命令非零、`STATUS=FAIL`、摘要哈希不符或超时都保留日志并判失败。本次 Windows 缺失配置、输出目录复用和篡改包负例覆盖独立运行的失败传播，Android URI 读取待设备复验。

