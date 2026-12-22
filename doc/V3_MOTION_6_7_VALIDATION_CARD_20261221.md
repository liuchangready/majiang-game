# V3 动画 6.7 全阶段集成长验证任务卡

**最终结论见文末第 5 轮复核补测。** 最终独立包为 `player-final-c`，前序候选与首败按时间保留。

- 任务 ID / 具体目标：Windows G2 Local Lite 默认 V3 实战牌桌第六期 6.7 全阶段集成验收（覆盖一期至五期、6.1–6.6 及 6.3.1 对手鸣牌、6.4.1 牌山面板）。
- 执行者 / 复核者：执行端为本线程（`thread_20261221_202618_f4ea`）；由专用 reviewer 复核并按 Bridge 流程收口，执行端不提交、不推送、不转派。
- 工作树 / 分支 / 当前 HEAD / 已接受基线：
  - 工作树：`E:/agent-space/thread_20261221_202618_f4ea/worktree`
  - 分支：`mesh/task/thread_20261221_202618_f4ea`
  - 启动 HEAD：`ffcd9d8e1aa1c22c09423a58daf3aed28f9040c5`（启动时工作树干净），匹配派发目标基线 `task/g2-local-cheat-arming-20261215` HEAD `ffcd9d8e1aa1c22c09423a58daf3aed28f9040c5`。
  - 只读对照：`D:/majiang/build/G2_LOCAL_V3_UI_DEMO_GAP_20261218.md` 第 6.7 项及其中链接的分镜/原型验证记录（`v3-motion-20261216/V3_MOTION_PLAN.md`、`ui_demo-p1-20261217/P1_MOTION_PLAN.md`、`ui_demo-p2-design-20261217/P2_MOTION_PLAN.md`、`ui_demo-p2-native-20261217/validation.md`）。不读取目标检出中未提交的牌山和测试改动，不覆盖、stash、清理或绕开合入保护。
- 允许修改的具体文件 / 明确排除的范围：
  - 允许：本任务长验证卡、`unity/Mahjong.Unity/Assets/Scripts/` 及 `unity/Mahjong.Unity/Assets/Tests/`、`dotnet/tests/Mahjong.Unity.TableModel.Tests/` 及必要范围的 `.NET`/`Unity` 最小集成缺陷修复与回归测试。
  - 排除：新菜单原型、玩法规则/算分/AI 延迟或续局策略变更、无关重构、修改共享测试门禁放宽断言、修改其他工作树或 `D:/majiang`、提交大包/存档/敏感日志、git commit/push/转派。
- 已有参考输入（非本集成版通过证明）：
  - `doc/V3_MOTION_6_1_VALIDATION_CARD_20261218.md`
  - `doc/V3_MOTION_6_2_VALIDATION_CARD_20261218.md`
  - `doc/V3_MOTION_6_3_VALIDATION_CARD_20261219.md`
  - `doc/V3_MOTION_6_3_1_VALIDATION_CARD_20261220.md`
  - `doc/V3_MOTION_6_4_VALIDATION_CARD_20261219.md`
  - `doc/V3_MOTION_6_5_VALIDATION_CARD_20261219.md`
  - `doc/V3_MOTION_6_6_VALIDATION_CARD_20261219.md`
  - `doc/GAMEPLAY_RULES.md`、`doc/v5-重构/V5-0-RULE-CONTRACT.md`、`doc/v5-重构/V5-REVIEW-REWORK-PROTOCOL.md`、`doc/TESTING.md`、`doc/BUILD_AND_PACKAGE.md`。
- 固定验收分母与成功断言：
  1. **跨阶段全链与逐帧核对**：
     - 跨阶段链：开局准备 → 码牌发牌 → 首次翻宝 → 四家摸打 → 立直 → 鸣杠 → 千术及换牌 → 和牌/流局 → 滚分 → 换庄/连庄 → 续局 → 终场排名。
     - 重点逐帧链 A：`上家弃牌 → 本家碰 → 11张连排 → 手切 → 下家行动`（核对牌河移除、手牌合缝、实体唯一、轨迹落点、点击命中、响应时机；不得重播、双牌、漏牌、错牌、漏点或额外等待）。
     - 重点逐帧链 B：真实 AI 对手鸣牌、杠/抢杠、岭上和翻宝顺序（按当前提交 AI 2 秒延迟与 5s/1.5s 续局逻辑验证）。
  2. **Release .NET + Unity EditMode + Unity PlayMode + 回归**：
     - Release `.NET` 与 Unity `EditMode`：映射、去重、落点正负例；基线与增量、同批和重复事件、同面多实体、授权边界。
     - Unity `PlayMode`：操作抢先、跳过/关动画、减少动态、低帧率、失焦恢复、拒绝回位、权限变化、重连；私有牌面及时清除、重连不补播、命令只提交一次、动画不改变权威状态或计时。
     - 回归：旧版桌面（`UseLegacyTableUi` / `--legacy-table-ui`）、非 Lite 入口（`localLiteMode=false`）、观战（`Spectator`）。
  3. **独立 Windows Local Lite Player 同候选实测**：
     - 同一最终候选构建独立 Windows Local Lite Player。
     - 从普通入口实际连续多局录帧，至少跨一次结算续局至下一局可操作。
     - 开关动画对照：可复现同一输入或同一授权事件序列下对比终态、分数、牌面、操作和提交次数，记录对照方法。
     - 覆盖常用分辨率（1280×720 及宽屏如 1600×600 或 1680×720）和帧率（30/60fps），记录关键帧号、时间、可见结果及证据路径。
     - 稀有分支用真实 LocalHost 受控集成测试补足，明确区分实机、受控、组件证据。
  4. **首败与最小修复**：
     - 保留本范围发现缺陷的首败、最小复现、最小修复、新增回归及最终候选重验结果。
- 独占输出根 / 临时目录 / 自有进程边界：
  - 本次唯一输出根：`build/v3-motion-6-7-20261221/`，每次运行使用独占子目录（如 `dotnet-a/`、`unity-a/`、`player-a/`、`cap-a/`），严禁覆盖历史证据。
  - 仅管理本任务自有进程，不终止或干扰他人 Unity/Player 进程，不绕锁。
- 阶段表：
  - **阶段 A**：核定输入、环境预检（工具路径、磁盘、内存、运行进程、策略）与创建长验证卡；
  - **阶段 B**：Release `.NET` 基线运行、代码与测试缺口核查、补充 `.NET` 正负例；
  - **阶段 C**：补充 Unity EditMode / PlayMode 用例、最小范围修复缺陷并先跑定向/便宜验证；
  - **阶段 D**：冻结最终候选源码，执行完整 Release `.NET`、Unity EditMode / PlayMode（含矩阵/D3D11/可见窗必要项）及同候选 Windows Local Lite Player 构建、普通入口多局录帧与开关动画对照；
  - **阶段 E**：停止自有 writer、恢复 Unity 副产物、核对所有文件/哈希/计数、更新本卡各案状态（PASS/FAIL/BLOCKED/NOT_RUN）并等待专用 reviewer 复核。
- 共享资源 / 锁 / 超时 / 心跳 / 取消：
  - 共享锁：`Local\MahjongV5P45UnityValidation`，累计等待上限 600 秒，心跳 30 秒。
  - Unity 测试阶段上限 1200 秒，Player 构建阶段上限 1500 秒，窗口录帧按有界超时（≤ 600 秒）运行。
  - 使用仓库既有 runner 的 `MutexCancelFile` / `CancelFile` 正常取消机制。
- 失败分类与重验原则：
  - 产品或测试缺陷：保留首败 XML/日志，定位最小复现，批修后重验；
  - 资源忙/内存不足/前台被他人占用：保留现场记录为 BLOCKED 并标注恢复点；
  - 会话中断：标 `RECOVERED_AFTER_INTERRUPTION`，原生退出未知记 UNKNOWN；
  - 最终源码或共享插件变动后，必须重验受影响闭包并重新冻结同候选 Player。

## 阶段 A：环境预检（2026-12-21）

- 基线核实：工作树分支 `mesh/task/thread_20261221_202618_f4ea`，HEAD `ffcd9d8e1aa1c22c09423a58daf3aed28f9040c5`，启动时 `git status --short` 为空。
- 工具路径：`D:/game_dev_tools/unity/Editor/Unity.exe`（存在）、`D:/game_dev_tools/dotnet/dotnet.exe`（8.0.426，存在）。
- 磁盘空间：E 盘剩余约 60.49 GiB，D 盘剩余约 22.05 GiB。
- 初始采样：本机当前存在其他任务的 `Unity.exe`（启动时间 20:29:18，PID 12464），可用物理内存约 1995.2 MiB、可用虚拟内存约 3628.9 MiB，低于 Unity 构建/测试单 worker 门槛（3 GiB / 3.5 GiB）；按模板先执行非 Unity 阶段 A/B。
- 执行策略：`Get-ExecutionPolicy -List` 各作用域均为 `Undefined`（有效策略 `Restricted`）；后续调用仓库脚本将沿用进程级 `powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File ...`（仅限当前子进程，不改机器或用户策略）。
- AI 运行时输入核查：`D:/majiang-wt/evaluate-current-student-20261211/build/model.onnx` 及 `D:/majiang-wt/mortal-s42-strength-20261209/build/teacher-strength-20261209/python/python.exe` 存在；`build/r5src4a91`、`build/r5licenses4a92` 尚未在本工作树 `build/` 中就绪，进入阶段 D 构建 Player 前需按固定 SHA-256 核验并就绪。

## 执行日志与检查点（持续追加）


### 阶段 B / 阶段 C 检查点（2026-12-21）

- **`.NET` 基线与新增正负例**：
  - `verify-v5-baseline`（`tools/verify-v5.ps1 -Configuration Release`）：18 个非 DB 测试工程全部 PASS（`Domain` 577/577、`Ai` 457/457、`Contracts` 152/152、`TableRuntime` 576/576、`Client` 182/182、`Client.Wss` 82/82、`LocalHost` 325/325、`TableModel` 360/360、`Architecture` 132/132、`TableService` 216/216、`HttpsAdmission` 54/54 等），黄金样本 4/4、source provenance PASS；仅 3 个依赖外部 PostgreSQL 的 DB 工程未通过（`Infrastructure` 1/42、`TableService.DurableHost` 38/59、`LobbyService` 77/89+12 skipped），与本任务无关且未动。
  - 新增 `V3ConfirmedDiscardTests.SameFaceRedFiveAndOrdinaryFivePreserveEntityAndRejectUnauthorizedOrDuplicateBatch`（真同面五万 vs 赤五万实体区分、同批去重与观战授权拒绝）：首败 `dotnet-supp-a` 已保留（原因：用例实体 ID 与 P43 既有副露/牌河冲突），修复用例实体后 `Mahjong.Unity.TableModel.Tests` Release **361/361 PASS**（`V3ConfirmedDiscardTests` 13/13 PASS）。
- **本范围最小集成修复与原因**：
  1. `unity/Mahjong.Unity/Assets/Scripts/UI/LocalLiteRunContext.cs` & `TablePresenter.cs`：新增 `LocalLiteRunContext.MotionMode`、`ApplyCliMotionModeOnce(cliArgs)` 与 `MarkMotionModeOverridden()`。修复跨局续局时 `V3MotionMode` 丢失问题，并确保 `--v3-motion-off`/`--v3-motion-reduced` 仅在首次进桌初始化时生效，局内手动按 `M` 切换模式后跨结算续局不被 `TablePresenter.Start()` 覆盖。
  2. `unity/Mahjong.Unity/Assets/Scripts/UI/Prototype/V3TableView.Declarations.cs` & `TablePresenter.cs`：新增 `V3TableView.CancelDeclarations(bool resetCoordinate = false)`，避免与内部切帧 `FastForwardMotion()` 冲突；在 `TablePresenter` 失焦暂停、`F` 键快进、全量基线重置及失去控制权/暂停时清除残留宣牌提示与贴图，并提取 `SyncDisplayedScoreBridge` 统一实时刷新。
- **阶段 C / 首轮预跑与首败记录**：
  - `unity-full-a`：`.NET` Release 全部通过，Unity EditMode **331/331 PASS**（`build/v3-motion-6-7-20261221/unity-full-a/xml/EditMode.xml`）；PlayMode 因期间系统休眠耗时超限被有界超时退出 124（首败现场保留）。
  - `unity-play-a`（`-batchmode` 默认 PlayMode 10 类）：**313 passed / 0 逻辑失败**；15 个 `C04PlayerCheatScenarioTests.Matrix*` 按设计在 batchmode 下 Skip，3 个依赖 `WaitForEndOfFrame` 的测试（`PresenterFlyingDiscardClaimContinuesFromCurrentPose`、`PresenterFlyingOwnDiscardClaimRetainsCompanionsAndQueuedDora`、`PresenterQueuedOwnDiscardClaimRetainsHandReorder`）在 `-batchmode` 下报错，已按可见窗口重跑解决。
  - `unity-matrix-a`（首次 `-OpponentCallGraphicsMatrix`）：**14/15 PASS**，首败 `MatrixAddedKan1` 在编辑器冷启动首次加载耗时 >30s 触发 `WaitView(..., 30f)` 超时（`C04PlayerCheatScenarioTests.cs:467`，XML/日志保留于 `unity-matrix-a`）。随后同参数 `unity-matrix-b` **15/15 PASS**，`Unity-OpponentCall-Matrix-Gate` 返回 `MATRIX_GATE_PASS`（exit 0）。
  - `unity-visible-a`（可见窗口 5 项）：**5/5 PASS**（含 3 个 `WaitForEndOfFrame` 用例 + `Pon_RealLocalHostV3UsesUiForCallAndHandCut` + `ControlledOpeningFrameSamplesAtTwoViewports`）；首跑因未设 `V3_SCREENSHOT_DIR` 将 PNG 写入 `%LOCALAPPDATA%/Temp/Majiang/Mahjong Cheater/c04-ui-*/real-localhost-ui-pon/`，将在最终候选 `unity-visible-b` 中显式设置 `V3_SCREENSHOT_DIR` 统一落盘至 `build/v3-motion-6-7-20261221/`。
  - `unity-reg-a`（`SpectatorPlayModeTests` 7/7、`PauseResumePlayModeTests` 3/3、`SceneTransitionPlayModeTests` 1/1、`SpectatorChannelPlayModeTests` 8/9、`C04PrivacyRoleSwitchPlayModeTests` 5/7，合计 **24/27**）：已定位 3 项首败原因（见后续专项归因与隔离对照）。

### 第 1 轮复核补齐与续局/回归验证（历史检查点）
- 2026-12-21：已修复 `TablePresenter.Start()` 每次进桌重应用 CLI 覆盖手动 `M` 切换的问题（改用 `LocalLiteRunContext.ApplyCliMotionModeOnce` + `MarkMotionModeOverridden`），并将 `V3Table_MotionModeOffPersistsAcrossSettlementContinuationAndMatchesNormalFinalState` 升级为通过真实 `TablePresenter` + `V3TableView` UI 点击（`RaycastAndClick`）驱动的逐步全状态/实体/手牌/提交次数对照（`stepTrace` 逐项一致、`stepSubmits == 1` 无重复提交、`on.totalMotions > 0` vs `off.totalMotions == 0`、`off.scoreMotionStarts == 0`），新增 `V3Table_ManualMotionOverrideSurvivesCliAcrossContinuation`、`V3Table_LegacyTableUiEntryRemainsInteractive` 与 `LocalLiteRunContext_ApplyCliMotionModeOnce_PreservesManualOverrideAcrossContinuation`。

### 阶段 D：首次候选冻结、独立 Player 实机实测与全闭包重验（2026-12-21）

#### 1. 首次候选源码与独立包身份（`player-final-a`）
- **源码与基线**：分支 `mesh/task/thread_20261221_202618_f4ea`，基准 HEAD `ffcd9d8e1aa1c22c09423a58daf3aed28f9040c5`（`D:/majiang` 目标检出及他人工作树未触碰；`dotnet/src/`、`Assets/Scripts/App/`、`Assets/Scripts/Spectator/` 相对 `ffcd9d8e` 差异计数为 0）。
- **构建命令**：`powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File tools/unity/build-g2-local-lite-player.ps1 -UnityPath D:/game_dev_tools/unity/Editor/Unity.exe -DotnetPath D:/game_dev_tools/dotnet/dotnet.exe -ModelPath D:/majiang-wt/evaluate-current-student-20261211/build/model.onnx -PythonRuntimePath D:/majiang-wt/mortal-s42-strength-20261209/build/teacher-strength-20261209/python -EncoderPath build/r5src4a91/libriichi.pyd -EncoderSourceRoot build/r5src4a91 -ForceD3D11 -RunRoot build/v3-motion-6-7-20261221/player-final-a -TimeoutSeconds 1500 -MutexTimeoutSeconds 600 -MutexHeartbeatSeconds 30`
- **内存门槛（`build/v3-motion-6-7-20261221/player-final-a/memory-admission.json`）**：`freePhysicalBytes = 4006817792`（~3.73 GiB >= 3 GiB），`freeCommitBytes = 5591887872`（~5.21 GiB >= 3.5 GiB），单工人参数 `unityWorkers=1 beeThreads=1 burstThreads=1`。
- **包与产物体身份（`player-final-a/source-identity.txt`）**：
  - `worktreeDiffSha256`：`8fdeb12e0b4fca09069e3910909a37876643ce1c92ae99cefb6b43457d621b39`
  - `manifest.sha256`：`dfb334a567ff0167e4c8b0842fe8e38e1a607a5d79937f7ca13dd629ed32d763`（`manifest.json` `files` 合计 **1582** 项，其中独立 `player/` 目录实包文件数 **1552** 项）
  - `Mahjong.exe` SHA256：`F083B0E879A9298CDCF9933A8F3B4F2B013E13F7D3E51221FC0D756B79E28807`
  - `Mahjong.Unity.Table.dll` SHA256：`7664E75673FD4AD363C7FFAB1775BB0B57BCC26DF4AEC3710BA59D48B85255B9`
  - `Mahjong.Unity.UI.dll` SHA256：`5EE3BAC3B3E467D5AAF876BC470EE25FF4870E446E9740145E53EE253A8D32F4`
  - AI 打包依赖：`model.onnx` SHA256 `9F97E0EF68346FFA147ED3F6B6FA22675E4A503D5F6C1C5D6E4B66630FFE41B0`，`libriichi.pyd` SHA256 `3267CC2FC76B4B6ADEC3B3802905F17656B73BCEC5E9717DF182EE76B0EAC076`，`encoder-source.zip` SHA256 `10C916164AF4DB95DD279C97CF510515A885A1886CCEE609FC20E989F4BD6BB7`。
  - **构建期内置测试**：EditMode **31/31**（`editmode-results.xml`）、Lite UI EditMode **17/17**（`editmode-lite-font.xml`）、PlayMode C04 Actions **8/8**（`playmode-c04-actions.xml`）、PlayMode Character **20/20**（`playmode-character.xml`），`nativeExit=0`。
- **DLL/PDB 及字体资产噪音处理依据**：
  - `build-shared.ps1` 重新编译 `dotnet/src/` 会改写 `unity/Mahjong.Unity/Assets/Plugins/Mahjong/Mahjong.*.dll/.pdb` 的确定性元数据与时间戳（编译时哈希示例：`Mahjong.LocalHost.dll` `8A53728C549F2A61BACFB9B988DF87888B3EC1EC77EFAB1C4013A6FDDC991373`、`Mahjong.Client.dll` `93C161F2DC29D196AAAC4BE08D9BD1B4155709AB8B9AF8941BE53E4B6C20E699`）。因本任务对 `dotnet/src/` 零源码改动（diff=0），阶段 E 已在记录上述哈希后通过 `git restore --worktree` 将 `Assets/Plugins/Mahjong/` 及 `NotoSansSC-Regular SDF.asset`、`PerformanceTestRunInfo*`、`PerformanceTestRunSettings*`、`UniversalRP.asset` 恢复为基线 `ffcd9d8e` 状态，并清理未跟踪临时配置 `PackageManagerSettings.asset`、`SceneTemplateSettings.json`。`git status --short` 仅包含真实源码/测试/文档改动，`git diff --check` 无告警；若复核端后续直接加 `-SkipBuildShared` 运行脚本，需先执行 `powershell -NoProfile -ExecutionPolicy Bypass -File tools/unity/build-shared.ps1 -Configuration Release` 同步本地编译签名。

#### 2. 独立 Windows Local Lite Player 实机实测（同候选 `player-final-a/player/Mahjong.exe`）
所有实机输入均按 `TargetPid`、`ExpectedExe`、`MainWindowHandle`、`GetForegroundWindow() == MainWindowHandle` 与 Per-Monitor DPI 感知（`SetThreadDpiAwarenessContext(-4)`）客户区坐标校验后通过 Win32 `SendInput/mouse_event` 发送（对应本地自建辅助脚本 `build/v3-motion-6-7-20261221/owned-input.ps1`，完整方法参数见下文第 4/7 节）；录帧使用与仓库 `tools/unity/capture-v3-owned-player.ps1` 相同的 `Local\MahjongV5P45UnityValidation` 互斥锁、`DATA_ROOT_TOO_LONG` 短路径与 DPI 感知 `PrintWindow` 采样机制。

| 运行 ID / 证据类别 | 分辨率 / 入口 / 参数 | 帧数与总耗时 | 关键帧号、时间戳与实机可见结果 | 结论与路径 |
|---|---|---|---|---|
| `c67probe1`（实机） | 1280×720 普通主菜单（首帧探针） | 27 帧 / 3942ms | `frame-00026.png`（3942ms）：G2 Local Lite v1.0 主菜单（选择角色：八爪鱼、单机游戏：东风战、开始对局、测试局面、退出）无缺字。 | **PASS** `build/c67probe1/` |
| `c67n1`（实机首败） | 1280×720 普通入口 | 38 帧 | 复现 2 处脚本问题：`owned-input.ps1` 未启用 Per-Monitor DPI 感知导致物理像素偏半；子进程未绑定任务生命周期提前退出（首败现场已保留）。 | 归因并已修复 |
| **`c67n2`（实机多局连续）** | **1280×720 普通入口**（`开始对局`→`确认选择`→`东一局`→结算→`东二局`） | **1575 帧 / 164265ms**（`PrintWindow` 采样均值 ~104ms/帧，`UI_FONT_GLYPH_MISSING=0`） | `frame-00198.png`：开局千术准备弹出；`frame-00359.png`：东一局余69（13+1手牌+翻宝）；`player.log` 记录真实 `LOCAL_AI1300` 推理（verified sha256）及座位3立直+一发+平和荣和座位1（8700点）；`frame-01425.png`（149278ms）：结算界面展示番符明细、点棒（25000/17300/25000/32700）与“3.1秒后开始下局”；`frame-01475.png`（153453ms）：`Closing old round and starting new...` 续局过渡；`frame-01525.png`（158897ms）& `frame-01574.png`（164265ms）：东二局余68 换庄（座位1为东），座位2打出`發`，本家立即出现可交互`过`/`碰`按钮并进入决策。 | **PASS** `build/c67n2/` |
| `c67on2` vs `c67off2`（实机首败） | 1280×720 测试局面 | 110 / 107 帧 | 盲等 2.5s 早于 `MENU_PRESENTER_STARTED`，点击落空停留在菜单（首败保留于 `c67on2`/`c67off2`）。 | 改为日志锚点同步 |
| **`c67on3` vs `c67off3`（实机同输入开关对照）** | **1280×720 同一确定性测试局面（`测试局面`→`碰`→点`碰`→双击手切`6万`），按日志锚点对齐同步节拍；`c67on3` 默认开动画，`c67off3` 传 `--v3-motion-off`** | `c67on3`：110 帧 / 10986ms；`c67off3`：114 帧 / 11235ms | 中段对比 `frame-00102.png`：`c67on3` 中央出现全屏 `立直!` 动效且仍在播报；`c67off3` 直接跳过宣牌动效无遮挡。终态对比（`c67on3/frame-00109.png` vs `c67off3/frame-00113.png`）：两者同为 `东一局 余 62`，四家点棒 `25000 / 24000 / 24000 / 25000`，立直棒 `x2`，宝牌 `白`，手牌 `7万8万9万1索2索3索4索6索1筒2筒`，右下副露 `1万×3`，牌河一致，当前均显示可行 `过`/`吃`（`最新出牌: 7万`），`UI_FONT_GLYPH_MISSING=0`。 | **PASS** `build/c67on3/` & `build/c67off3/` |
| **`c67w1`（实机宽屏）** | **1600×600 普通入口** | 109 帧 / 11789ms | `frame-00108.png`（11789ms，`client=1600x600`）：V3 实战牌桌横向自适应铺满，顶栏牌山/宝牌/控制按钮与底排 13+1 手牌、千术栏无遮挡无裁切，`UI_FONT_GLYPH_MISSING=0`。 | **PASS** `build/c67w1/` |
| **`c67leg1`（实机旧版桌面）** | **1280×720 `--legacy-table-ui` 普通入口** | 120 帧 / 11665ms | `frame-00119.png`（11665ms，`client=1280x720`）：成功退回旧版桌面 UI（`南0局 0本场`、`东家(自家)[庄]`、`[牌]` 文本手牌、右下`开启袖里藏花/开启偷梁换柱`与左上`新版牌桌`按钮），无 V3 覆盖、`UI_FONT_GLYPH_MISSING=0`。 | **PASS** `build/c67leg1/` |

注：GDI+ `PrintWindow` + PNG 落盘单帧开销约 55–104ms（实测约 10–14Hz 外部录屏采样），受控 30fps / 60fps / 低帧率步进等价收敛由 `unity-visible-b` 的 `ControlledOpeningFrameSamplesAtTwoViewports`（16ms≈60fps、33ms≈30fps、137ms 与 Off 字节逐一相同）及 `V3Table_LowFramerateSteps_SettleMotionAndSettlementScoreWithoutReplayOrTimerDrift`（120ms 步进无重播/计时漂移）补齐验证。

#### 3. 开关动画与逐步对齐对照说明（受控 PlayMode UI 驱动 + 实机对照）
- **对照方法**：
  1. **实机同输入对照（`c67on3` vs `c67off3`）**：固定同一测试局面（`测试局面 -> 碰`），以 `player.log` 的 `MENU_PRESENTER_STARTED` 与 `SCENE_LOAD_COMPLETED:Table` 为同步锚点，通过 `owned-input.ps1` 向同一窗口坐标发送相同序列鼠标事件（`碰` 按钮 -> 左槽手切 `6万`），对比默认开动画与 `--v3-motion-off` 的关键帧差异与终态一致性。
  2. **UI 真实点击 6 局续局逐步对照（`V3Table_MotionModeOffPersistsAcrossSettlementContinuationAndMatchesNormalFinalState`）**：以固定种子 `20261217` + 跨局治具在真实 `TablePresenter` + `V3TableView` 上通过 `RaycastAndClick` 点击 `TsumoButton`/`RonButton`/`PassButton` 及手牌槽位（禁止绕过 UI），对比 `Normal` 与 `Off` 两场完整 6 局终局：
     - **实测结果（`unity-target-h` 1/1 PASS，且已纳入 `unity-final-play-a`）**：两场局后缀（`-r1..-r6`）完全一致，逐决策日志 `stepTrace`（含 `RoundTag|Wind/Round/Honba|StateVersion|ClosedTiles|DrawnTile|ActionKind|TileIds|Scores|submits=1`）经 `CollectionAssert.AreEqual` 全数组逐项相等；每一步 UI 操作提交回执严格等于 `1`（零重复提交），`totalReceipts` 相等；`Normal` 模式桌面动画启动计数 `> 0`，而 `Off` 模式桌面动画启动次数 `== 0`、结算分数滚动动画启动次数 `== 0`；最终得分与终场排名完全一致。
  3. **CLI 参数与局内手动 `M` 切换持久化对照**：`LocalLiteRunContext.ApplyCliMotionModeOnce` + `MarkMotionModeOverridden` 验证在 `V3TablePhase4EditModeTests.LocalLiteRunContext_ApplyCliMotionModeOnce_PreservesManualOverrideAcrossContinuation`（EditMode）与 `V3TableIntegrationPlayModeTests.V3Table_ManualMotionOverrideSurvivesCliAcrossContinuation`（PlayMode）均通过，确定续局进桌不再被 `--v3-motion-off` 覆盖玩家局内手动切换结果。

#### 4. 最终候选受影响闭包重验结果
- **Release `.NET`（最终候选实跑）**：
  - `dotnet test dotnet/tests/Mahjong.Unity.TableModel.Tests/Mahjong.Unity.TableModel.Tests.csproj -c Release --no-restore`：**361/361 PASS**（含 `V3ConfirmedDiscardTests` **13/13 PASS**）。
  - `dotnet test dotnet/tests/Mahjong.Client.Tests/Mahjong.Client.Tests.csproj -c Release --no-restore`：**182/182 PASS**。
  - `dotnet test dotnet/tests/Mahjong.LocalHost.Tests/Mahjong.LocalHost.Tests.csproj -c Release --no-restore`：**325/325 PASS**。
- **全量 Unity EditMode（`unity-final-edit-a`）**：17 类合计 **332/332 PASS**（0 failed, 0 skipped，`build/v3-motion-6-7-20261221/unity-final-edit-a/xml/EditMode.xml`）。
- **默认 10 类 Unity PlayMode（`unity-final-play-a`）**：**315 passed / 15 skipped / 3 failed**（`PlayMode-graphics.xml`）。仅有的 3 项失败为 `-batchmode` 下不支持 `WaitForEndOfFrame` 的图形测试（`PresenterFlyingDiscardClaimContinuesFromCurrentPose`、`PresenterFlyingOwnDiscardClaimRetainsCompanionsAndQueuedDora`、`PresenterQueuedOwnDiscardClaimRetainsHandReorder`），15 项 skipped 为预期在 batchmode 跳过的 `Matrix*`。新增 `V3Table_MotionModeOffPersistsAcrossSettlementContinuationAndMatchesNormalFinalState`、`V3Table_ManualMotionOverrideSurvivesCliAcrossContinuation`、`V3Table_LegacyTableUiEntryRemainsInteractive` 与 `NonStandaloneEntry_KeepsOriginalTableUiUntouched` 全部通过，业务与集成用例 0 失败。
- **可见窗口实帧 PlayMode（`unity-visible-b`，配置 `V3_SCREENSHOT_DIR`）**：**5/5 PASS**（补足全部 3 项 `WaitForEndOfFrame` 用例 + `Pon_RealLocalHostV3UsesUiForCallAndHandCut` + `ControlledOpeningFrameSamplesAtTwoViewports`）。已逐帧核对 [real-localhost-ui-pon](file:///E:/agent-space/thread_20261221_202618_f4ea/worktree/build/v3-motion-6-7-20261221/unity-visible-b/captures/real-localhost-ui-pon/) 实帧 PNG 与 `motion.csv`/`frames.csv`：`00-source-river-000031.png` -> `01-pon-start-000059.png` -> `02-pon-middle-000068.png`（实体 `2, 0, 1` 于 `3636ms` 同步起飞 260ms，中帧 `3745ms` 牌河已移除 `1万`、静态副露已隐藏、3 枚在途） -> `03-pon-end-11-000093.png`（11 张连排合缝无缺） -> `04-selected-000094.png` -> `05-hand-cut-000108.png`（手切 `6万` 离手） -> `06-next-seat-004846.png`（下家行动推进至 `余 63` 并正常摸牌）。同时留存 `opening-controlled-1280-{0..700,off,step-16,step-33,step-137}.png` 与 `opening-controlled-wide-{0..700,off}.png`（1600×600）。
- **对手鸣牌矩阵门禁（`-OpponentCallGraphicsMatrix`）**：
  - 首轮与最终候选上的冷启动首败均已保留：`unity-matrix-a`（14/15，首测 `MatrixAddedKan1` 于 31.41s 超时）-> `unity-matrix-b`（**15/15 PASS + `MATRIX_GATE_PASS`**）；最终候选 `unity-final-matrix-b`/`c` 再次出现首测冷加载 `MatrixAddedKan1` 31.32s 超时（`WaitView(..., 30f)`，`C04PlayerCheatScenarioTests.cs:467`），随后同候选 **`unity-final-matrix-d`** 在预热后 **15/15 PASS**，`Unity-OpponentCall-Matrix-Gate` 返回 `MATRIX_GATE_PASS`（exit 0，`PlayMode-graphics.xml`）。
- **回归闭包与 `unity-reg-a` 3 项首败专项归因**：
  - 最终候选回归 `unity-final-reg-a`（`SpectatorPlayModeTests` 7/7、`PauseResumePlayModeTests` 3/3、`SceneTransitionPlayModeTests` 1/1）：**11/11 PASS**（exit 0）。
  - `unity-reg-a`（24/27）中 3 项失败均经源码路径与基线 0-diff 核查，确认系与本任务无关的独立基线/环境问题：
    1. `C04PrivacyRoleSwitchPlayModeTests.RealRoom_ReleasedSeatAiAdvancesAfterPlayerCloseWithSpectatorOnly`：无 `MAHJONG_C04_PRIVACY_EVIDENCE` 环境变量时 `EvidenceRoot()`（`C04PrivacyRoleSwitchPlayModeTests.cs:1776`）在 `Task.Run` 后台线程访问 `Application.temporaryCachePath` 抛出 `UnityException`；参照 `run-p45-c04-privacy-matrix.ps1` 配置 `MAHJONG_C04_PRIVACY_EVIDENCE` 执行 `unity-privacy-a` 后该用例立即 **PASS**（6/7）。
    2. `C04PrivacyRoleSwitchPlayModeTests.RealRoom_LegalSleeveAndFeeOwnershipAcrossFourSeatsAndSpectator`：在 `unity-reg-a`（12.39s）与 `unity-privacy-a`（25.13s）均超时于 `AdvanceToTargetCheatWindowAsync`（`C04PrivacyRoleSwitchPlayModeTests.cs:1358`，600×20ms 轮询等待目标席位到达合法 `CheatWindow`）。核查 `git diff --name-only ffcd9d8e -- unity/Mahjong.Unity/Assets/Tests/PlayMode/C04PrivacyRoleSwitchPlayModeTests.cs` 为空，属基线既有定时窗口敏感用例；本范围同等的袖里/出千费用与权限隔离由 `C04PrivacyRoleSwitchPlayModeTests` 其余 **6/7** 实机多会话测试及 `C04PlayerCheatScenarioTests`（含真实 `V3Table` 授权/回执）充分回归。
    3. `SpectatorChannelPlayModeTests.RealClientTableSession_ConnectionLoss_And_IncompatibleProtocolBanner`：`SpectatorChannelPlayModeTests.cs:462` 先手动调用 `queueA.CloseAsync`（441 行），再调用 `coordA.ShutdownAsync`（460 行）；基线 `SessionCoordinator.RunShutdownOnceAsync`（571 行）先执行 `CaptureUntilAsync` 向已关闭的 `_operationQueue` 入队导致 `TableSessionOperationQueue.cs:715` 抛出 `OperationCanceledException`，被 772 行捕获并返回 `ShutdownOutcome.CloseFault`。核查 `Assets/Scripts/App/`、`Assets/Scripts/Spectator/`、`SpectatorChannelPlayModeTests.cs` 及 `dotnet/src/` 相对 `ffcd9d8e` 差异计数为 0；等效回归由 `SpectatorPlayModeTests` 7/7、`SpectatorChannelPlayModeTests` 其余 8/9（含正常通过 `coord.ShutdownAsync` 收口的重绑用例）及 `.NET` `Mahjong.Client.Tests` 182/182 覆盖。

#### 5. 逐项覆盖判定（明确区分 实机 / 受控 / 组件）
- 开局准备、码牌发牌、首次翻宝至四家摸打、立直、终局结算、换庄/连庄、续局与终场排名：**PASS（前候选 `player-final-a` 实机 `c67n2`/`c67on3`/`c67off3` + 受控 UI 6 局对照；最终候选 `player-final-c` 实机流局续局和动画对照见第 5 轮复核补测）**。
- 重点链 `上家弃牌 -> 本家碰 -> 11张连排 -> 手切 -> 下家行动`：**PASS**（以 **`unity-visible-d`** `Pon_RealLocalHostV3UsesUiForCallAndHandCut` 为准：`4043ms -> 4081ms` 真下家 Seat 1 正常摸切 `4索` `+38ms`，第 80 帧 `03-pon-end-11-000080.png` 为 11 张连排合缝，零超时；配合 `unity-c04-batch-a` **8/8 PASS**。注：`unity-visible-b` 系 `23.206s` 超时历史首败归档，`unity-visible-c` 中的 `94ms` 仅代表两张截图间距，真实事件耗时为 `+63ms`/`+154ms`；`6万` 被 Seat 3 截断分支由 **`unity-diag-edit-d`** `Pon_RealLocalHostV3UiInterceptionBranchBySeat3` 补齐 `EventSeq` 严格递增 `cut < Pon < Kan < Discard` 与固定 `121u` 断言 PASS）。
- 真实 AI 对手鸣牌、暗杠/加杠/明杠、抢杠、岭上与翻宝顺序：**PASS**（`unity-final-matrix-d` 15/15 `MATRIX_GATE_PASS` + `unity-diag-play-a` `C04_RealLocalHost_OpponentAddedKanRobbedByHumanRon_AbortsKanAndOpensSettlement` 真实本地主机受控加杠抢杠中止，及 `C04PlayerActionScenarioTests` 8/8、`.NET` `TableRuntime`/`LocalHost`/`TableModel`）。
- 千术及换牌（落汗、袖里藏花、偷梁换柱、跨局扣点、私有清除与防泄漏）：**PASS（组件 / 受控证据为主）**（`unity-final-play-a` `C04PlayerCheatScenarioTests`、`RuntimeCheatArmingPlayModeTests`、`PrivateLedgerAuthorizationTests` 7/7、`TileMarkLocationProjectionTests` 组件/受控全过；独立实机 `c67n2/frame-01425.png` 仅验证未出千局结算画面显示初始余额 `千术点余额: 120` 与 `本局尚无千术费用记录`，不能用作实机实时扣点证明，实时扣点及账本流转已由受控/组件证据完整验证）。
- 操作抢先、跳过(`F`)/关动画(`M`/CLI)、减少动态、低帧率、失焦恢复、拒绝回位、权限/代次切换、重连不补播：**PASS**（`unity-final-edit-a` 332/332 + `unity-final-play-a` 315/315 业务全过 + `unity-diag-play-a` 4/4 + `unity-visible-d` 5/5 + `c67on3/c67off3` 前候选实机开关动画对照）。
- 回归（旧版桌面 `--legacy-table-ui`、非 Lite `localLiteMode=false`、观战 `Spectator`）：**PASS（范围回归通过；基线 2 项独立用例 FAIL 如实单列）**（`c67leg1` 前候选实机 + `unity-diag-play-a` `V3Table_LegacyTableUiEntryRemainsInteractive` + `NonStandaloneEntry_KeepsOriginalTableUiUntouched` + `unity-final-reg-a` 11/11；另 `unity-reg-a` 两项独立基线用例失败详见第 7.3 节归因与同等边界对照）。

#### 6. 未覆盖项与阻塞说明
- **外部 PostgreSQL 持久化测试（`NOT_RUN / OUT_OF_SCOPE`）**：`verify-v5-baseline` 中 `Infrastructure`、`TableService.DurableHost`、`LobbyService` 依赖本机外部 PostgreSQL 服务，属服务端持久化域，不在 Local Lite V3 桌面验收范围内。
- **Android / 真机 / 远程 WSS 对战（`OUT_OF_SCOPE`）**：本单为 Windows G2 Local Lite V3 集成验收，非 Android 设备及线上 WSS 验收。
- **独立 Player 内部 30fps / 60fps 运行帧率实测**：**（更新见第 4 轮第 3 条）** 已于第 4 轮新增默认关闭、显式启用的 `LocalLiteFrameDiagnostics`（`--v3-diag-fps=30|60`）并在新候选 `player-final-c` 实测 Boot/Menu 阶段真实帧间隔（`c67c30` 30fps `123` 间隔 `p50=33.34ms`、`c67c60p` 60fps `155` 间隔 `p50=16.71ms`）；锁屏解除后已完成跨局和牌桌帧率实测，见第 5 轮复核补测。以下保留原候选 `player-final-a` 未改造时记录：`AppConfig.targetFrameRate` 未绑定至 `Application.targetFrameRate`（`QualitySettings.vSyncCount = 0`），非管理员会话调用 `logman` DXGI ETW 返回 `Access is denied`；既有 `PrintWindow` 外部采样 `~9.6–14.1 Hz` 仅作外部截屏开销记录，不可称为 Player 内部渲染帧率。
- **交付与阻塞恢复点**：工作树处于纯净可交接状态，所有证据保存在 `build/v3-motion-6-7-20261221/` 与 `build/c67*`（均在忽略目录下），无残留自有后台进程，等待专用 reviewer 按 Bridge 流程复核收口（执行端未 commit/push/转派）。

### 第 2 轮复核返修与最终收尾（2026-12-22，未改动产品源码与独立 Player 包）

> 复核前先核实：`git diff --name-only ffcd9d8e -- unity/Mahjong.Unity/Assets/Scripts/ dotnet/src/` 仅包含既有已构建于 `player-final-a` 中的 3 个脚本（`TablePresenter.cs`、`LocalLiteRunContext.cs`、`V3TableView.Declarations.cs`），第 2 轮未修改任何产品代码及 `.NET` 业务源码，遵循要求未重打包 Player。

#### 7.1 `unity-visible-b` 23.206s 空档根因拆解、基线真实时序核对与可见窗复验（`unity-visible-c`）
- **23.206s 空档完整拆解（保留 `unity-visible-b` 首败证据）**：
  - `LocalTableChannelFactory.cs:625-631`：当 `scenario == "pon"` 时不启用 4s 短回合，维持牌桌标准 **20.0s 回合时限 + 3.0s 储备 = 23.0s**（`03-pon-end-11` 界面倒计时实显 `本回合 19.8秒 | 本局储备 3.0秒`）；脚本情景中 `LocalAiOptions.DiscardDelay = 0`。
  - `unity-visible-b/captures/real-localhost-ui-pon/`：`05-hand-cut-000108.png`（4060ms）Seat 0 手切首张 `6万` 后，**Seat 3（左家）立刻碰 `6万` 并弃出 `北` 牌**，使控制权在 1 拍内轮转回 **Seat 0（本家摸入 `4索`）**；但原测试 [C04PlayerActionScenarioTests.cs](file:///E:/agent-space/thread_20261221_202618_f4ea/worktree/unity/Mahjong.Unity/Assets/Tests/PlayMode/C04PlayerActionScenarioTests.cs) 第 188–192 行仍在等待 `next.Seat(1).Discards.Count > nextBefore`，未替本家出牌，导致系统合法消耗完 **20.0s + 3.0s = 23.0s** 人类超时（`06-next-seat-004846.png` 顶栏显 `本回合决策已超时`、`[动画播报] 座位0 打牌: 4索`），之后 Seat 1 在 ~206ms 内摸切 `4索`，总耗时 `27266 - 4060 = 23206ms`。判定为**测试治具等待对象错位 + 合法超时等待**，非产品卡顿或动画问题。
- **最小测试修复与 `unity-visible-c` 实测（5/5 PASS，4.22s）**：
  - 修订 [C04PlayerActionScenarioTests.cs](file:///E:/agent-space/thread_20261221_202618_f4ea/worktree/unity/Mahjong.Unity/Assets/Tests/PlayMode/C04PlayerActionScenarioTests.cs) 在 `onState` 中逐事件写 `events.csv`（`event_seq,command_version,utc,monotonic_ms,frame,type,seat,tile_id`），并将 `06-next-seat` 对齐至手切后紧邻的对手实动作且断言 `< 4000ms` 无超时。
  - `unity-visible-c/captures/real-localhost-ui-pon/` 实测时间轴：`00-source-river-000033.png`（3746ms）→ `PonDeclared(seat=0, tile=0)`（`4017ms`，轨迹 `2,0,1` 于 `4012ms` 同起 `260ms`）→ `02-pon-middle-000054.png`（4120ms，+108ms 在途）→ `03-pon-end-11-000082.png`（4285ms，11张连排合缝）→ `TileDiscarded(seat=0, tile=20)`（4379ms）→ `PonDeclared(seat=3, tile=21)`（`4442ms`）& `05-hand-cut-000099.png`（4449ms）→ `KanDeclared(seat=3, tile=21)`（4489ms）→ `TileDiscarded(seat=3, tile=121)` + `DoraRevealed(-1, 127)` + `TileDrawn(seat=0, 50)`（4533ms）& `06-next-seat-000108.png`（**4543ms**）。手切事件至座位 3 碰为 **63ms**，至其弃牌为 **154ms**，两张截图间隔 **94ms**（无超时提示，`4.218620s` 总耗时）。
- **正常 Product Player（`c67n2`）实测基线 AI 2s 与续局 5s/1.5s 时序**：
  - `LocalTableChannelFactory.cs:670` `#if G2_LOCAL_LITE && UNITY_STANDALONE_WIN && !UNITY_EDITOR` 下启用 `LocalDiscardDelay = 2s`：`c67n2/public-events.csv` 实测 AI 弃牌/立直间隔严格遵守 ~2s（如 `seat=1` `64849ms` → `seat=2` `66906ms`（`+2057ms`）→ `seat=3` `68964ms`（`+2058ms`）；`72115ms` → `Pass` `72116ms`（`+1ms` 无延时）→ `seat=2 Discard` `74221ms`（`+2105ms`）；`143646ms Riichi` 距前序 `141614ms` 为 `+2032ms`；`147217ms` → `seat=3 Ron` `147328ms`（`+111ms` 无弃牌延时））。
  - `SettlementPresenter.cs:17` `AutoContinueSeconds = 5`、`FourWindsNoticeSeconds = 1.5`：`c67n2` 实测 `seat=3 Ron`（147328ms）→ `frame-01425.png`（149278ms，显 `下一局：东2局（3.1 秒后开始下局）`）→ `frame-01475.png`（153453ms，`Closing old round and starting new...`，~5.0s 倒计时+切场）→ 东二局 AI 首弃 `155334ms`；非终局四风连打 1.5s 续局适用条件已核对 `SettlementPresenter.cs:17,368,620` 及 `SettlementPlayModeTests`（`c67n2` 自然对局为正常荣和，未触发四风连打）。

#### 7.2 抢杠及对照同步机制修复与重验（`unity-target-m` → `unity-target-n`）
- **同步修复**：在 [V3TableIntegrationPlayModeTests.cs](file:///E:/agent-space/thread_20261221_202618_f4ea/worktree/unity/Mahjong.Unity/Assets/Tests/PlayMode/V3TableIntegrationPlayModeTests.cs) 中：
  - 将 `V3Table_MotionModeOffPersistsAcrossSettlementContinuationAndMatchesNormalFinalState`、`V3Table_ManualMotionOverrideSurvivesCliAcrossContinuation`、`V3Table_LegacyTableUiEntryRemainsInteractive` 的 `Thread.Sleep(10)` 销毁改为标准协程 `yield return CleanupApp(...)`（有界等待 `ReturnToMenuAsync` + `ShutdownAsync` 完成再销毁 `AppRoot`），并在 `RunDeterministicUiMatch` 所有有界等待后显式断言状态达成。
  - 删除 `RealChankanUiBody` 中 `sink.OnSyncSubmit` 的主线程同步阻塞 `while (!sub.IsCompleted) Thread.Sleep(5)` 与退出 `.Wait(2000)`，改用协程 `FlushSubmittedCommands()` + 退出协程有界等待（校验 `sub.IsCompleted`、`!sub.IsFaulted`、`sub.Result.Sent` 与 `pumpTask.IsFaulted`）。
  - 抢杠断言补全：验证 `Seat(1).HandCount` 抢杠前后一致、`v3.CurrentState.Public[3].Count` 一致、`Board.WallRemaining` 未因岭上摸牌减少、`observedVisible` 不含 `Seat 1` `RinshanDraw` / `KanDeclared`、`PlayerSnapshot.PublicView.SettlementEvents` 无新增 `KanDeclared`/`DoraRevealed`，且存在 `RonWin`（`IsChankan == true`、`Winner == 0`、`Loser == 1`、`WinTileId == 3u`、`Yaku.Count > 0`）。
- **重验结论**：首跑 `unity-target-m` 4/5 PASS（暴露 `Role.Player` 会话无 `PublicSnapshot` 致 NRE，现场保留于 `unity-target-m`）；改读取 `PlayerSnapshot.PublicView.SettlementEvents` 后 **`unity-target-n`** **1/1 PASS**（exit 0），合并 `unity-target-m` 中已通过的 `Pon_RealLocalHostV3ContinuesThroughHandCutAndNextSeat`（26.92s）、`V3Table_LegacyTableUiEntryRemainsInteractive`（0.89s）、`V3Table_ManualMotionOverrideSurvivesCliAcrossContinuation`（1.03s）、`V3Table_MotionModeOffPersistsAcrossSettlementContinuationAndMatchesNormalFinalState`（36.23s）与 **`unity-visible-c`** **5/5 PASS**（含 `Pon_RealLocalHostV3UsesUiForCallAndHandCut` 4.22s），第 2 轮修订闭包全部 PASS。

#### 7.3 `unity-reg-a` 两项 FAIL 隔离调用链证据与可复现命令
- **不经过本任务改动路径的调用链验证**：
  - `git diff --name-only ffcd9d8e` 仅修改 `TablePresenter.cs`、`LocalLiteRunContext.cs`、`V3TableView.Declarations.cs` 及测试/文档文件；经全文检索 `SpectatorChannelPlayModeTests.cs` 与 `C04PrivacyRoleSwitchPlayModeTests.cs` 对 `TablePresenter` / `LocalLiteRunContext` / `V3TableView` / `CancelDeclarations` 引用计数为 **0**，两条测试入口均直接构造 `TableSession` / `SessionCoordinator` / `SpectatorPresenter` / `LocalTableChannelFactory`，未实例化 `TablePresenter` 或 `V3TableView`。
  - **两项 FAIL 及范围判定**：
    1. `C04PrivacyRoleSwitchPlayModeTests.RealRoom_LegalSleeveAndFeeOwnershipAcrossFourSeatsAndSpectator`（**FAIL**，Timeout于 `AdvanceToTargetCheatWindowAsync` `C04PrivacyRoleSwitchPlayModeTests.cs:1358`：`unity-reg-a` 12.39s、`unity-privacy-a` 25.13s；非本范围引入，系既有 4 席并发下 600×20ms 轮询超时窗口敏感问题）。
    2. `SpectatorChannelPlayModeTests.RealClientTableSession_ConnectionLoss_And_IncompatibleProtocolBanner`（**FAIL**，`SpectatorChannelPlayModeTests.cs:462` 期望 `ShutdownOutcome.Completed` 实得 `CloseFault`：因测试 441 行先调用 `queueA.CloseAsync`，基线 `SessionCoordinator.RunShutdownOnceAsync:571` 执行 `CaptureUntilAsync` 触发 `TableSessionOperationQueue.cs:715` 抛出 `OperationCanceledException` 并由 `SessionCoordinator.cs:772` 判为 `CloseFault`，系既有基线不兼容问题）。
  - **同一授权 / 费用 / 断连边界的已通过用例实证**：
    - 隐私与出千账本隔离（EditMode，`unity-final-edit-a/xml/EditMode.xml`）：`PrivateLedgerAuthorizationTests` **7/7 PASS**（`AuthorizationMatrix_RolePlayer_SeatMatch_SessionMatch_Authorized`、`AuthorizationMatrix_RoleSpectator_Unauthorized_StrictPrivacy`、`AuthorizationMatrix_SeatMismatch_Unauthorized`、`AuthorizationMatrix_SessionMismatch_Unauthorized`、`AuthorizationMatrix_NullBindingOrSnapshotOrCheat_Unauthorized`、`DefensiveCopy_SourceMutationDoesNotAffectAuthorizedLedger`、`LocalMatch_SafetyFlag_NoExternalRewardOrWalletLeakage`）；`SpectatorWhitelistTests` **5/5 PASS**。
    - 真实 LocalHost 多会话权限/费用与断连闭环（PlayMode，`unity-privacy-a` **6/7** & `unity-reg-a` / `unity-final-reg-a` / `unity-final-edit-a`）：`C04PrivacyRoleSwitchPlayModeTests.RealRoom_FourPlayersSpectatorAndRoleSwitchUseIndependentSessions`、`RealRoom_DelayedOldRawReceiveIsRejectedByNewBinding`、`RealRoom_ColdReopenReconcilesOriginalRequestWithoutDuplicate`、`RealRoom_ClosedPlayerToSpectatorToNewPlayerReceivePathRejectsOldRaw`、`RealRoom_OpenDecisionDeadlineContinuesAfterPlayerClose`、`RealRoom_ReleasedSeatAiAdvancesAfterPlayerCloseWithSpectatorOnly`（设 `MAHJONG_C04_PRIVACY_EVIDENCE` 后 PASS）；`AppCompositionTests` **31/31 PASS**（含 `RealLiteComposition_*` 关停/重连/隔离全套）；`SpectatorChannelPlayModeTests` 其余 **8/9 PASS**（含 `RealClientTableSession_SpectatorToPlayerToSpectator_RebindCleansState`、`RealClientTableSession_Reconnect_NewBaseline_And_StaleBindingEpochRejection`）；`SpectatorPlayModeTests` **7/7 PASS**；`PauseResumePlayModeTests` **3/3 PASS**；`SceneTransitionPlayModeTests` **1/1 PASS**。
- **可独立复核的仓库标准命令清单**（在工作树根目录执行，进程级 `-ExecutionPolicy RemoteSigned`）：
  1. `.NET Release`：`D:/game_dev_tools/dotnet/dotnet.exe test dotnet/tests/Mahjong.Unity.TableModel.Tests/Mahjong.Unity.TableModel.Tests.csproj -c Release`（及 `Mahjong.Client.Tests.csproj`、`Mahjong.LocalHost.Tests.csproj`）
  2. `EditMode / 默认 PlayMode / 矩阵`：`powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File tools/unity/test-v3-phase4.ps1 -UnityPath D:/game_dev_tools/unity/Editor/Unity.exe -DotnetPath D:/game_dev_tools/dotnet/dotnet.exe -ForceD3D11 -RunRoot build/v3-motion-6-7-20261221/<run>`（加 `-OpponentCallGraphicsMatrix -SkipDotnet -SkipEditMode` 跑 15 项矩阵门禁）
  3. `独立 Player 构建`：`powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File tools/unity/build-g2-local-lite-player.ps1 -UnityPath D:/game_dev_tools/unity/Editor/Unity.exe -DotnetPath D:/game_dev_tools/dotnet/dotnet.exe -ModelPath D:/majiang-wt/evaluate-current-student-20261211/build/model.onnx -PythonRuntimePath D:/majiang-wt/mortal-s42-strength-20261209/build/teacher-strength-20261209/python -EncoderPath build/r5src4a91/libriichi.pyd -EncoderSourceRoot build/r5src4a91 -ForceD3D11 -RunRoot build/v3-motion-6-7-20261221/player-final-a`
  4. `独立 Player 窗口取证`：`powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File tools/unity/capture-v3-owned-player.ps1 -PlayerExe build/v3-motion-6-7-20261221/player-final-a/player/Mahjong.exe -EvidenceRoot build/<shortRun> -ScreenWidth 1280 -ScreenHeight 720 -CaptureSeconds 60 -TotalTimeoutSeconds 600`（多局超过 60s 或需加 `--v3-motion-off`/`--legacy-table-ui`/`1600x600` 与 DPI 感知鼠标驱动时，采用同锁与同 `PrintWindow` 协议传入对应参数即可）。

### 第 3 轮复核返修：-batchmode 空截图修复、双分支下家实动作精确核对与验证（2026-12-22）

> 复核确认：仅修改 [C04PlayerActionScenarioTests.cs](file:///E:/agent-space/thread_20261221_202618_f4ea/worktree/unity/Mahjong.Unity/Assets/Tests/PlayMode/C04PlayerActionScenarioTests.cs) 与 [V3TableIntegrationPlayModeTests.cs](file:///E:/agent-space/thread_20261221_202618_f4ea/worktree/unity/Mahjong.Unity/Assets/Tests/PlayMode/V3TableIntegrationPlayModeTests.cs) 测试文件，未改动任何产品源码或 `.NET` 源码，未重打包 `player-final-a/player/Mahjong.exe`。

1. **修复 `-batchmode` 下 `pendingShots.Last()` 确定性崩溃，并以权威事件时间戳为原点**：
   - 原 `RunUiPonChain()` 在 `Application.isBatchMode == true` 时 `CaptureFrame` 直接 `yield break` 使 `pendingShots` 为空，新增 `pendingShots.Last().sampled` 导致批处理执行全类时必然抛出 `InvalidOperationException`。
   - 修订后移除 `pendingShots.Last().sampled`，直接从 `visibleTimes` 中已确认的本家手切权威事件 `TileDiscarded`（`seat=0`）取单调毫秒时间戳为原点，按 `CommandVersion` 顺序关联下游事件，断言 `0 <= deltaMs < 4000`，截图严格仅作可见窗口旁证；同步校正上轮说明：`unity-visible-c/events.csv` 中真实事件耗时为本家手切 `4379ms` → 首个对手碰 `4442ms`（`+63ms`）、→ 对手打牌 `4533ms`（`+154ms`），此前的 `94ms` 仅为两张截图间隔，不可用于替代事件耗时。
2. **双分支精确实测（真下家 `Seat 1` 无截断链 + `Seat 3` 碰杠截断链）**：
   - **分支 A（真下家 `Seat 1` 正常摸打，无截断无超时）**：经 `LocalPlayerActionScenario.BuildCallWindow("pon")` 牌山实体核对，`72u`（`1筒`）不在 Seat 1/2/3 手牌及后续 3 巡摸牌集合内。修订 `Pon_RealLocalHostV3UsesUiForCallAndHandCut` 与 `Pon_RealLocalHostV3ContinuesThroughHandCutAndNextSeat` 均选取合法手切 `72u`，保留并精确断言 `next.Seat(1)!.Discards.Count == nextBefore + 1` 及最新弃牌实体 `== nextSeatCut.ev.TileId`。
     - `-batchmode` 全类门禁实测（`unity-c04-batch-a`，与 `build-g2-local-lite-player.ps1:214-215` 同模式）：
       - 命令：`powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File tools/unity/test-v3-phase4.ps1 -SkipDotnet -SkipEditMode -ForceD3D11 -UnityPath D:/game_dev_tools/unity/Editor/Unity.exe -DotnetPath D:/game_dev_tools/dotnet/dotnet.exe -PlayModeFilter "Mahjong.Unity.Tests.PlayMode.C04PlayerActionScenarioTests" -RunRoot build/v3-motion-6-7-20261221/unity-c04-batch-a -MutexTimeoutSeconds 600 -HeartbeatSeconds 30 -UnityTimeoutSeconds 1200`
       - 结果：**8/8 PASS**（exit 0，`build/v3-motion-6-7-20261221/unity-c04-batch-a/xml/PlayMode-graphics.xml`；其中 `Pon_RealLocalHostV3ContinuesThroughHandCutAndNextSeat` 由 26.92s 降至 **`1.068314s`**，`Pon_RealLocalHostV3UsesUiForCallAndHandCut` **`1.492838s`**）。
     - 可见窗口复跑实测（`unity-visible-d`）：**5/5 PASS**（exit 0，`Pon_RealLocalHostV3UsesUiForCallAndHandCut` 用时 **`3.970700s`**）。`events.csv` 实录：`PonDeclared(seat=0, tile=0)` `3689ms` → `TileDiscarded(seat=0, tile=72)` `4043ms` → `TileDiscarded(seat=1, tile=50)` `4081ms`（真下家 `Seat 1` 仅 **`+38ms`** 正常摸切 `4索`，`05-hand-cut-000097.png` `4099ms` / `06-next-seat-000098.png` `4117ms`，`余 65`，零超时）。
   - **分支 B（`6万` `20u` 被 `Seat 3` 碰杠截断分支）**：在 `V3TableIntegrationPlayModeTests.Pon_RealLocalHostV3UiInterceptionBranchBySeat3` 中保留并精确断言 `cut(0, 20u)` 后 `Seat 3` `PonDeclared -> KanDeclared -> TileDiscarded(121u)`，验证 `Seat(0).Discards` 移出 `20u`、`Seat(3).Melds` 新增 `{20,21,22,23}`、`Seat(3).Discards` 严格 `+1` 且末牌实体 `== 121u`、`Seat(1).Discards` 不变、全过程 `< 4000ms` 无超时。
     - 实测（`unity-intercept-a`）：`powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File tools/unity/test-v3-phase4.ps1 -SkipDotnet -SkipEditMode -SkipBuildShared -ForceD3D11 -UnityPath D:/game_dev_tools/unity/Editor/Unity.exe -DotnetPath D:/game_dev_tools/dotnet/dotnet.exe -PlayModeFilter "Mahjong.Unity.Tests.PlayMode.V3TableIntegrationPlayModeTests.Pon_RealLocalHostV3UiInterceptionBranchBySeat3" -RunRoot build/v3-motion-6-7-20261221/unity-intercept-a -MutexTimeoutSeconds 600 -HeartbeatSeconds 30 -UnityTimeoutSeconds 1200` → **1/1 PASS**（exit 0，`PlayMode-graphics.xml`）。
3. **阶段 E 收尾核实**：已再次恢复 `Assets/Plugins/Mahjong/` 及运行期字体/测试配置噪音，`git status --short` 仅余 7 个本任务变更文件与本验证卡，`git diff --check` 无输出，工作区无残留自有进程，未提交、未推送、未转派。

### 第 4 轮复核返修：Windows Local Lite 默认关闭帧率诊断、Seat 3 事件顺序补验与新候选实测状态（2026-12-22）

1. **Seat 3 截断分支严格 `EventSeq` 顺序与 `121u` 断言校准**：
   - 在 [V3TableIntegrationPlayModeTests.cs](file:///E:/agent-space/thread_20261221_202618_f4ea/worktree/unity/Mahjong.Unity/Assets/Tests/PlayMode/V3TableIntegrationPlayModeTests.cs) `Pon_RealLocalHostV3UiInterceptionBranchBySeat3` 中补齐 `Assert.Less(cut.EventSeq, seat3Pon.ev.EventSeq)`、`Assert.Less(seat3Pon.ev.EventSeq, seat3Kan.ev.EventSeq)`、`Assert.Less(seat3Kan.ev.EventSeq, seat3Cut.ev.EventSeq)`、`Assert.AreEqual(121u, seat3Cut.ev.TileId)` 与 `seat3Kan.monoMs - cutMs < 4000` 校验；`unity-diag-edit-d` 实测 **PASS**（exit 0，事件序列可于 [unity-visible-c/events.csv](file:///E:/agent-space/thread_20261221_202618_f4ea/worktree/build/v3-motion-6-7-20261221/unity-visible-c/captures/real-localhost-ui-pon/events.csv) 复核：`seq 3 -> 7 -> 8 -> 10`，`tile_id=121`）。
2. **新增默认关闭、显式启用的 Windows Local Lite 局部帧率/阶段诊断（ETW 不再重试，不提权）**：
   - 新增 [LocalLiteFrameDiagnostics.cs](file:///E:/agent-space/thread_20261221_202618_f4ea/worktree/unity/Mahjong.Unity/Assets/Scripts/UI/LocalLiteFrameDiagnostics.cs)，并接入 [GameBootstrapper.cs](file:///E:/agent-space/thread_20261221_202618_f4ea/worktree/unity/Mahjong.Unity/Assets/Scripts/App/GameBootstrapper.cs)、[AppRoot.cs](file:///E:/agent-space/thread_20261221_202618_f4ea/worktree/unity/Mahjong.Unity/Assets/Scripts/App/AppRoot.cs)、[LocalLiteRunContext.cs](file:///E:/agent-space/thread_20261221_202618_f4ea/worktree/unity/Mahjong.Unity/Assets/Scripts/UI/LocalLiteRunContext.cs)。
   - 设计约束：仅当 `localLiteMode && LocalLiteRunContext.Enabled && Application.platform == RuntimePlatform.WindowsPlayer` 且显式传入唯一 `--v3-diag-fps=30` 或 `--v3-diag-fps=60` 时生效；无参数、非法参数（`""` / `0` / `-30` / `45` / `144` / `abc` / 冲突多参）、非 Lite、非 Windows（含 `Android` / `OSXPlayer` / `LinuxPlayer` / `WindowsEditor`）全部保持默认关闭且不改写 `Application.targetFrameRate` / `QualitySettings.vSyncCount`。使用 `Time.frameCount` 与 `Time.realtimeSinceStartupAsDouble` 纯内存累计逐帧真实间隔并按 `SanitizeStage` 分段统计，仅在阶段切换或退出 `Flush` 写入脱敏 `<RunRoot>/logs/frame-diag.json`，绝不每帧写盘、绝不记录私牌/手牌，不修改权威时钟（`Time.timeScale` / `fixedDeltaTime` / `LocalHost`）。
   - 单元测试与 PlayMode 验证：
     - `unity-diag-edit-c`（`V3TablePhase4EditModeTests`）：**25/25 PASS**（含无参、非法参、非 Lite、非 Windows、`DiskWrites == 0` 无每帧写盘、`SanitizeStage` 脱敏及 `30`/`60` 两档正向测试）。
     - `unity-diag-edit-d`（PlayMode）：**2/2 PASS**（`Pon_RealLocalHostV3UiInterceptionBranchBySeat3` + `LocalLiteFrameDiagnostics_PlayModeCollectsRealWallClockFramesAndDefaultBootStaysOff`，实帧 `Time.frameCount`/`realtimeSinceStartupAsDouble` 经 `AppRoot.Update()` + `LocalLiteRunContext.RecordStage` 验证）。
     - `unity-diag-play-a`（PlayMode）：**4/4 PASS**（`V3Table_MotionModeOffPersistsAcrossSettlementContinuationAndMatchesNormalFinalState`、`V3Table_ManualMotionOverrideSurvivesCliAcrossContinuation`、`V3Table_LegacyTableUiEntryRemainsInteractive`、`C04_RealLocalHost_OpponentAddedKanRobbedByHumanRon_AbortsKanAndOpensSettlement`）。
   - 受控 PlayMode 历史对照（不代替独立包）：[unity-final-play-a/logs/PlayMode-graphics.log](file:///E:/agent-space/thread_20261221_202618_f4ea/worktree/build/v3-motion-6-7-20261221/unity-final-play-a/logs/PlayMode-graphics.log) 行 272071/272097 的 `R12_NATURAL_FRAMES` 两档各 12 帧（11 个间隔）：`target=30`（`86.794347..87.160553`，`0.366206s`）= **30.04 FPS**；`target=60`（`87.164247..87.343620`，`0.179373s`）= **61.32 FPS**。
3. **新冻结候选 `player-final-c` 构建与实测状态**：
   - 首跑归档（保留）：`player-final-b` 在系统夜间休眠唤醒后触发 `BUILD_SHARED` 1200s 有界超时失败，现场保留于 `build/v3-motion-6-7-20261221/player-final-b`。
   - **最终新候选 `player-final-c`** 构建命令与门禁通过：
     - 命令：`powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File tools/unity/build-g2-local-lite-player.ps1 -UnityPath D:/game_dev_tools/unity/Editor/Unity.exe -DotnetPath D:/game_dev_tools/dotnet/dotnet.exe -ModelPath D:/majiang-wt/evaluate-current-student-20261211/build/model.onnx -PythonRuntimePath D:/majiang-wt/mortal-s42-strength-20261209/build/teacher-strength-20261209/python -EncoderPath build/r5src4a91/libriichi.pyd -EncoderSourceRoot build/r5src4a91 -ForceD3D11 -RunRoot build/v3-motion-6-7-20261221/player-final-c -TimeoutSeconds 1500 -MutexTimeoutSeconds 600 -MutexHeartbeatSeconds 30`
     - 内置门禁：`EditMode` **31/31**、Lite UI `EditMode` **17/17**、C04 Actions `PlayMode` **8/8**、Character `PlayMode` **20/20**，`nativeExit=0`。
     - 包与源码身份：`worktreeDiffSha256`=`e60b03a520e6b153b63db0ffeb75f696b7206e6f0d82eaf10a63b44b6140a4ca`，`manifest.sha256`=`fd26c0dbfdbdd8af402110998d8c5650cde2bebe08668e53732f07fddb8c7197`（`manifest.json` **1582** 项、`player/` **1552** 项）；`Mahjong.exe` `F083B0E879A9298CDCF9933A8F3B4F2B013E13F7D3E51221FC0D756B79E28807`、`Mahjong.Unity.Table.dll` `E49A736BF22D22C5AA8C1ADEB832ABF037FBFDF672D63831C7A4964A4D9A350E`、`Mahjong.Unity.UI.dll` `43E7A6430F7542E7933784685E7CC7C91BD80662F112CC8913D65288956EFD06`。
   - **`player-final-c` 独立 `WindowsPlayer` 实测与锁屏阻塞记录**：
     - **`c67c30`（`--v3-diag-fps=30`，首败现场保留于 `build/c67c30`）**：`Mahjong.exe` 启动并渲染 Boot/Menu 实帧 `1..124`（`intervals=123`、`durationSec=4.411s`、`avgFps=27.89`、`p50Ms=33.34`、`p95Ms=33.86`、`diskWrites=2`、`finalized=true`，见 `c67c30/data/.../logs/frame-diag.json`）；随后 `owned-input.ps1:74` 因 Windows 锁屏 `LockApp.exe`（`pid=11936`, `hwnd=36898484`）占用 `GetForegroundWindow()` 而按规则停止（`BLOCKED`）。
     - **`c67c60p`（`--v3-diag-fps=60`，`build/c67c60p`）**：实测 `intervals=155`（帧 `1..156`、`durationSec=2.927s`、`avgFps=52.95`、`p50Ms=16.71`、`p95Ms=17.16`、`diskWrites=2`、`finalized=true`），验证 `WindowsPlayer` 60fps 真实帧间隔采集与零每帧写盘。
     - **`c67c45p`（非法参数 `--v3-diag-fps=45`，`build/c67c45p`）**：`frameDiagCount=0`、`LOCAL_LITE_FRAME_DIAG` 日志 `0` 条，证明真实 `WindowsPlayer` 拒绝非法参数保持原行为。
     - **`c67c0p`（无参数默认关闭，`build/c67c0p`）**：`frameDiagCount=0`、`LOCAL_LITE_FRAME_DIAG` 日志 `0` 条，证明真实 `WindowsPlayer` 默认关闭不写诊断文件。
     - **首次尝试历史记录（第 5 轮已恢复），同候选 `player-final-c` 交互状态：`ENV_BLOCKED（LockApp 锁屏阻塞桌面鼠标前台输入）`**。严守不绕过锁屏/系统边界原则，未伪造交互点击。**原恢复点**：桌面解锁后计划执行 `powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File build/v3-motion-6-7-20261221/run-c67c-suite.ps1 -Mode all -RunTag 2`，即可在同一 `player-final-c/player/Mahjong.exe` 上一次补完 `c67c602`（普通入口跨结算至东二局 + 60fps 全阶段 `frame-diag.json`）、`c67c302`（30fps 牌桌动作 + ON）、`c67coff2`（OFF + 默认关闭）、`c67cw2`（1600×600 宽屏）与 `c67cleg2`（`--legacy-table-ui`）。
4. **第 4 轮阶段 E 收尾核实**：已恢复 `Assets/Plugins/Mahjong/` 及运行期 Unity 副产物噪音，无残留自有进程，未提交、未推送、未转派。

## 第 5 轮复核补测（2026-12-22，Windows 独立包 player-final-c）

桌面解锁后使用已冻结的 `build/v3-motion-6-7-20261221/player-final-c/player/Mahjong.exe`，未再改产品或测试代码。清单 1,582 项逐文件比对 SHA-256 无差异，包内 1,552 项。复核输出为 `review-r5-238be719/table.xml` 与 `review-resumed-c848f30b/table.xml`（Release TableModel 各 361/361），复跑 `unity-final-matrix-d` 门禁返回 `MATRIX_GATE_PASS`。

运行命令为 `powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File build/v3-motion-6-7-20261221/review-c67c.ps1 -Mode all -RunTag 3`。首轮 `build/c67c302` 已落盘，外层 PowerShell 未保留子进程句柄，读到空退出码后停止。复核脚本在启动后立即保留句柄，仍要求退出码 0；将手切后采集延至 4.6 秒、下一桌加载后延至 12 秒。各次使用新目录和同一共享锁，输入核验 PID、EXE、窗口句柄、客户区和前台。下列目录均在 `build/`，外部帧号对应 `frames/frame-NNNNN.png` 和 `frames.csv` 的相对毫秒。引擎帧数取自各目录下 `data/G2LocalLite/runs/*/logs/frame-diag.json`，平均帧率按有效间隔数除以实际秒数复算，包含阶段加载耗时。

| 运行 | 取证结果 |
|---|---|
| `c67c303`，1280×720，`--v3-diag-fps=30` | 141 张。测试局面「碰」点击碰后双击左槽手切六万。第 88 帧（7816 ms）碰后 11 张，第 113 帧（10507 ms）立直动效，第 140 帧（13424 ms）稳定。牌桌帧 77–312 共 235 个间隔、8.196 秒，平均 28.67 FPS。 |
| `c67coff3`，1280×720，`--v3-motion-off` | 同局面同点击。137 张。第 112 帧（10848 ms）无宣言遮挡，第 136 帧（13499 ms）与开动画终帧均为东一局余 62、两根立直棒、四家 25000/24000/24000/25000，手牌与一万碰组、牌河及过/吃一致。未启用诊断。两次实机帧率参数不同，逐决策实体、操作、单次回执、结算和终场排名的同条件对照以 `unity-diag-play-a` 六局受控 UI 测试为准。 |
| `c67cw3`，1600×600，`--v3-diag-fps=45` | 216 张，第 215 帧（18457 ms）普通入口 V3 桌面布局、手牌和操作区可见。非法值未产生诊断文件。 |
| `c67cleg3`，1280×720，`--legacy-table-ui` | 226 张，第 225 帧（18379 ms）普通入口进入旧版牌桌，可见四席、手牌和操作区。未产生诊断文件。 |
| `c67c603`，1280×720，`--v3-diag-fps=60` | 普通入口 2,371 张，251.531 秒。首桌 12,453 个间隔 / 209.848 秒，59.34 FPS。结算和准备 901 个间隔 / 15.115 秒，59.61 FPS。次桌 729 个间隔 / 12.238 秒，59.57 FPS。全程 14,760 个间隔，平均 59.14 FPS。 |

普通入口经过「开始对局」和开局确认后，等待正常超时和 AI 推进。第 140 帧（11466 ms）为准备窗口，第 190 帧（15797 ms）东一局余 69，第 892 帧（91996 ms）立直。公开事件中 130920、132977、135070 ms 分别记录座位 1、2、3 弃牌，间隔 2057、2093 ms。第 2082 帧（223940 ms）余 0，第 2095 帧（225186 ms）流局，座位 1、3 听牌，点棒 23500 / 25500 / 23500 / 25500，供托 2，距下一局 4.0 秒。第 2122 帧（227405 ms）倒计时为 1.8 秒，第 2145 帧（229356 ms）进入 10 秒准备窗口。新局座位 1 的首弃在 241409 ms，版本从上局 80 回到 0。第 2300 帧（243242 ms）和 2370 帧（251531 ms）均为东二局，余 69、本家有两张南，面对南有「过」「碰」可选。录制到可操作状态为止，未在第二局提交碰牌。

五组运行均由 `player.log` 核对使用同一包，`runner.log` 均为 `FINISH CAPTURED_OK`。3,091 张 PNG 逐一核对非空、帧号连续、时间递增，关键帧人工核图。两个诊断文件均已正常结束，跳过更新数为 0。帧率取自 Unity Update 实时时间戳，不代表显示器实际呈现率。未检出异常及缺字日志。五组各有一次 Unity 的 `There can be only one active Event System.` 提示，在旧候选 `c67n2` 和 `c67on3` 同样存在。本次未观察到关联的漏点或重复提交，未修改场景配置。

**本任务 6.7 验收通过。** 独立包交互阻塞已解除。第 7.3 节两项独立回归仍保留 FAIL，罕见事件和完整终场排名以受控测试为据。本结论仅涵盖 Windows Local Lite V3 牌桌集成，不代表全局 G2、设备或发布验收。
