# V3 动画 6.3 长验证任务卡

- 目标：Windows G2 Local Lite 默认 V3 实战牌桌 P1 鸣牌、宣言与杠；执行者本线程，用户禁止转派和驱动复核。
- 工作树 `E:/agent-space/thread_20261219_081714_9e07/worktree`，分支 `mesh/task/thread_20261219_081714_9e07`，起点 `c4b90c26a9b6cb59ae49d4a1031645ce9734256b`，启动时干净。用户指定该已提交基线。只读核实 `D:/majiang` 为 `chore/cleanup-step1-20261110`、`70f0ddc0c39cfad00df2cc9f1c0117e0a5d9b9c6`，有两个修改和三个未跟踪项，不使用其改动。
- 范围：授权事件与投影映射、V3 动画计划、牌桌渲染/交互、相关 .NET 与 Unity 测试和本卡。排除规则、AI 时序、自动出牌策略、6.4–6.6 和其他工作树。
- 既有有效输入：本树 6.2 最终记录 `doc/V3_MOTION_6_2_VALIDATION_CARD_20261218.md`；历史 Player 和测试不作为本版本通过证据。
- 固定分母：用户第 1–5 条全部场景，包括四座位与实体唯一、首次及既有副露碰后连排与手切、抢先/去重/重连、立直被鸣补横、明暗加杠与抢杠、实际岭上和翻宝事实、和牌字效和局末交接、隐私/失权、低动态及多局；.NET、Unity 和同版 Player 分开记载。
- 依赖：短预检物理可用 4904924 KiB、虚拟可用 8662812 KiB（单次采样）；工具和资源需逐项检查，长阶段以 runner 准入判断为准。
- 本次输出根 `build/v3-motion-6-3-20261219/`，每次运行独占子目录；不纳入私有存档、原始私密日志或大包。
- 阶段 A 核定和短预检；B 实现及 Release .NET 正负例；C runner 负例/生产输入对齐；D 源码冻结后 Unity EditMode/PlayMode 与同版 Windows Player 实战录帧；E 核对证据。后续按实际执行填写完整命令、退出、计数、首败及身份；未运行不记通过。
- 原锁 `Local\MahjongV5P45UnityValidation`，累计等待最多 600 秒、30 秒心跳；Unity 测试 1200 秒，Player 构建 1500 秒。使用现有 runner 的正常取消，只管理自身进程。先通过短预检和正负例再使用共享资源。
- 保存首败；仅修复原因、输入改变或资源恢复后重试；资源不足记 BLOCKED，未执行记 NOT_RUN。最终代码或依赖变化须重验受影响闭包；不将组件结果表述为 G2 验收。

## 本次执行记录（未完成）

- 已增加 `V3HandTransition.TryPairOpenCall`，按实际实体配对已给定顺序的三/四张公开组与本人确认前后手牌，-1 表示河牌；重复实体、不守恒和非法 ID 拒绝并清空输出。它目前没有接入 Presenter、调度或渲染，不能证明鸣牌动画或实战链。
- `D:/game_dev_tools/dotnet/dotnet.exe build dotnet/tests/Mahjong.Unity.TableModel.Tests/Mahjong.Unity.TableModel.Tests.csproj -c Release --nologo`：exit 0，0 warnings / 0 errors。
- `D:/game_dev_tools/dotnet/dotnet.exe dotnet/tests/Mahjong.Unity.TableModel.Tests/bin/Release/net8.0/Mahjong.Unity.TableModel.Tests.dll -class Mahjong.Unity.TableModel.Tests.V3HandTransitionTests -class Mahjong.Unity.TableModel.Tests.V3MotionPlanTests -result-xml build/v3-motion-6-3-20261219/hand-motion.xml`：exit 0，15/15，无跳过。
- 同 DLL 不指定 class、`-result-xml build/v3-motion-6-3-20261219/tablemodel.xml`：exit 0，274/274，无跳过。上述为组件测试，不是 Unity 或 Player 证据。
- 核对发现：`LocalSnapshotFacts` 快照扫描留河实体时保留被鸣后的立直待横事实，弃牌事件字段却固定 false；`PlayerTableV3Mapper.ResolvePublicSplitDraw` 仍有手牌数取模门槛和从 LastDiscard 推断的分支，需要按本任务合同处理并验证。现有静态映射与此次辅助函数均不证明 6.3 完成。
- NOT_RUN：事件/副露目标槽及多轨接线、立直/杠/和牌演出、Unity EditMode/PlayMode、同版 Player 构建和普通入口/集成实战录帧、完整场景矩阵、独立复核。由于核心实现尚未完成，不进入长验证阶段；未发生长阶段首败。所有相关任务均未验收。

## 第一轮返修接续（仍未完成）

- 实战 `PlayerTableV3Mapper.ResolvePublicSplitDraw` 不再以张数取模或 `LastDiscard` 推断独立摸牌位；已授权本人以 `DrawnTileId`，他家以确认事件提示确定；无事实时保守连排。`TablePresenter.UpdatePublicSeatSplitDrawHints` 不再把墙数或手牌数变化推断为摸牌，快照变化使旧提示失效。冷恢复无公开事实时对手可能保持连排，这是明确的保守展示。
- `powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools/unity/test-v3-phase4.ps1 -RunRoot build/v3-motion-6-3-20261219/unity-r1-mapper -UnityPath D:/game_dev_tools/unity/Editor/Unity.exe -DotnetPath D:/game_dev_tools/dotnet/dotnet.exe -SkipDotnet -SkipPlayMode -EditModeFilter Mahjong.Unity.Tests.EditMode.V3TablePhase2EditModeTests -UnityTimeoutSeconds 1200 -MutexTimeoutSeconds 600 -HeartbeatSeconds 30`：共享 DLL 与来源检查通过，互斥锁取得后 EditMode exit 0、146/146，结果 `unity-r1-mapper/xml/EditMode.xml`。此为定向测试，PlayMode 未运行。结束后仅恢复本次 runner 生成的受跟踪 DLL/PDB，后续 Unity 必须重建。
- `git diff --check` exit 0。未出现本轮测试首败；此前完整 TableModel 274/274 系此轮修改之前，不能作为最终版本全量验证。
- 未完成：`TryPairOpenCall` 依然没有生产调用；独立副露槽与多实体运动、鸣后手切闭环、立直演出、全部杠/和牌演出、完整正负矩阵、PlayMode、同版 Player 和录帧均 NOT_RUN/未实现。该结果不可作为 6.3 交付或验收。

## 第二轮返修接续（未完成）

- 修正 `UpdatePublicSeatSplitDrawHints` 的同批早退：先对每个快照发生变化或缺失的座位置空旧提示，再应用对应确认事件。`PresenterInvalidatesChangedSeatEvenWhenAnotherSeatHasAnEvent` 直接调用 Presenter，覆盖另一座位摸牌事件与本座快照变化同批。
- `powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools/unity/test-v3-phase4.ps1 -RunRoot build/v3-motion-6-3-20261219/unity-r2-hints -UnityPath D:/game_dev_tools/unity/Editor/Unity.exe -DotnetPath D:/game_dev_tools/dotnet/dotnet.exe -SkipDotnet -SkipPlayMode -EditModeFilter Mahjong.Unity.Tests.EditMode.V3TablePhase2EditModeTests -UnityTimeoutSeconds 1200 -MutexTimeoutSeconds 600 -HeartbeatSeconds 30`：共享 DLL 和来源检查通过，锁内 EditMode exit 0，147/147，见 `unity-r2-hints/xml/EditMode.xml`。结束后恢复本次生成的受跟踪 DLL/PDB。
- `D:/game_dev_tools/dotnet/dotnet.exe build dotnet/tests/Mahjong.Unity.TableModel.Tests/Mahjong.Unity.TableModel.Tests.csproj -c Release --nologo --no-restore`：exit 0，0 warnings/errors；同 DLL 全量 `-result-xml build/v3-motion-6-3-20261219/tablemodel-r2-hints.xml`：exit 0，274/274；`git diff --check` exit 0。无本轮测试首败。
- 依然未实现用户明确要求的副露播放闭环：`TryPairOpenCall` 未接生产，确认事件当前仅保留单个实体而非组来源，View/Graphic 无副露轨道。立直、杠及和牌演出、PlayMode、Player 和录帧仍 NOT_RUN/未实现；本轮不构成任务交付。

## 第三轮生产实现与阶段证据（进行中）

- 已将授权鸣牌组与来源、杠类型带入确认事件；Presenter 在更新视图前匹配前后投影及河牌或在飞弃牌，按实体建立独立副露槽轨道，View/Graphic 隐藏相应静态层并复用最终副露几何。本人闭暗杠、确认加杠、岭上、实际新指示牌、座位宣言及和牌高亮均有生产路径；具体完整覆盖仍以最终矩阵为准。
- 定向 `unity-r3-chankan-a`：EditMode 173/173，PlayMode 42/42；为受控投影测试，非 Player。`unity-r3-live-pon-b`：真实 LocalHost 受控场景 PlayMode 1/1，检查碰牌触发轨道、11 张连排、经 Client 意图手切和下家新增弃牌；非普通入口 Player，不替代实机录帧。
- 首败保留：`unity-r3-effects-a` 的新增点击测试在首帧 Canvas 尚未注册时命中背景，等待一帧后 `unity-r3-effects-b` 通过；`unity-r3-riichi-a` 的 PlayMode 等待共享锁达 600 秒超时，已保留日志，后续锁释放后零等待重试；`unity-r3-live-pon-a` 因新增测试缺少 UI 命名空间编译失败，修复后 `unity-r3-live-pon-b` 通过。
- 完整回归和同版 Player 当前进行中；旧记录中 NOT_RUN 描述保留为当时状态，不可当作最终结果。

## 第三轮验证与未完成项

- 完整回归（边界修复前）：`powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools/unity/test-v3-phase4.ps1 -UnityPath D:/game_dev_tools/unity/Editor/Unity.exe -DotnetPath D:/game_dev_tools/dotnet/dotnet.exe -RunRoot build/v3-motion-6-3-20261219/unity-r3-full-a -SkipBuildShared -MutexTimeoutSeconds 0 -HeartbeatSeconds 30 -UnityTimeoutSeconds 1200`，exit 0；Contracts 152/152、TableRuntime 573/573、Client 182/182、LocalHost 267/267、TableModel 276/276；EditMode 307/307、PlayMode 194/194。XML 和日志在该独占目录。随后仅改变他家鸣牌运动起点边界及对应 Unity 测试。
- 真实 LocalHost 受控碰牌实战路径 `unity-r3-live-pon-b/xml/PlayMode-graphics.xml` 1/1：授权事件由 Client 提交，Presenter 开始 V3 轨道，11 张连排，提交权威手牌弃牌且下家新增弃牌。该测试的弃牌由 Client 意图发起，不是物理鼠标，不是普通随机入口；该运行没有记录完整视觉帧。
- 修复前 Player 首败：`player-r3-a` Unity 编译 exit 0，AI 运行时打包因缺少 `build/r5licenses4a92` 失败，见该目录 `logs/runner.log`。已从 SHA-256 `10c916164af4db95dd279c97cf510515a885a1886ccee609fc20e989f4bd6bb7` 的编码器源码包仅提取工具链许可目录至本树，再于 `player-r3-b` 重跑通过；未覆盖首败。
- 修复前普通入口 `build/c63p3`：460 帧，`frames.csv` SHA-256 `c7cd96b28a775dc97882f7ad5bf508b1cc4cb93617921f2218f5893d4b140574`。帧 00295 UTC 02:13:34.433 为中张来牌，00296 02:13:34.543 可见碰字效及贡献牌运动且贡献牌部分超出顶边，00297 02:13:34.655 副露归组；此为修复前缺陷证据。`V3TableView.BeginConfirmedPublicCall` 现对匿名贡献牌完整几何顶点限制起点边界，仍按公开组和实际终槽移动。
- 边界修复后：`powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools/unity/test-v3-phase4.ps1 -UnityPath D:/game_dev_tools/unity/Editor/Unity.exe -DotnetPath D:/game_dev_tools/dotnet/dotnet.exe -RunRoot build/v3-motion-6-3-20261219/unity-r3-clamp-a -SkipBuildShared -SkipDotnet -EditModeFilter Mahjong.Unity.Tests.EditMode.V3TablePhase2EditModeTests -PlayModeFilter Mahjong.Unity.Tests.PlayMode.V3TableIntegrationPlayModeTests -MutexTimeoutSeconds 0 -HeartbeatSeconds 30 -UnityTimeoutSeconds 1200`，exit 0，EditMode 173/173，PlayMode 42/42。断言三个对手座位匿名贡献牌所有几何顶点位于桌面范围；未将旧包的画面当作修复后实机证明。
- 最终 Player 构建：`powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools/unity/build-g2-local-lite-player.ps1 -UnityPath D:/game_dev_tools/unity/Editor/Unity.exe -DotnetPath D:/game_dev_tools/dotnet/dotnet.exe -ModelPath D:/majiang-wt/evaluate-current-student-20261211/build/model.onnx -PythonRuntimePath D:/majiang-wt/mortal-s42-strength-20261209/build/teacher-strength-20261209/python -EncoderPath E:/agent-space/thread_20261218_173449_4de8/worktree/build/v3-motion-6-1-deps-20261218/libriichi.pyd -EncoderSourceRoot E:/agent-space/thread_20261218_173449_4de8/worktree/build/v3-motion-6-1-deps-20261218 -RunRoot build/v3-motion-6-3-20261219/player-r3-c -TimeoutSeconds 1500 -MutexTimeoutSeconds 1 -MutexHeartbeatSeconds 30`，exit 0，PASS_BUILD_ONLY；内置 31/31、9/9、C04 6/6、角色 20/20。`manifest.sha256` 的 SHA-256 为 `632ec7b4129df70ab97c59a9563ccd4e978813b68a011dc062a3207770b841ae`，`source-identity.txt` 记录起点和构建时差异。包和私有数据仅在忽略目录，不纳入交付源码。
- 最终包普通入口录帧：`powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools/unity/capture-v3-owned-player.ps1 -PlayerExe build/v3-motion-6-3-20261219/player-r3-c/player/Mahjong.exe -EvidenceRoot build/c63p5 -CaptureSeconds 60 -TotalTimeoutSeconds 110`，鼠标输入仅发送至校验过 PID 和路径的本次窗口；exit 0，624 帧，`frames.csv` SHA-256 `977b872bfa515354c386307b99f40e8ddd9021d516605c3790af4ff356cd0e7d`。帧 00405 UTC 02:25:34.805 显示手切前，00410 02:25:35.393 四万飞行并显示操作已确认，00415 02:25:35.979 入河，00420 02:25:36.574 下家出牌。此局无本人碰，不是所需碰后手切全链。`build/c63p4` 第一次普通入口尝试的两次点击间隔超过现有 0.38 秒窗口，选牌后超时自动弃牌，不计为手切；保留其 640 帧和 CSV。
- 仍未完成/不得验收：最终版同一可复现真实 LocalHost 碰→本人选牌手切→下家链的起中末视觉帧；最终版普通入口的本人碰牌实机帧；四座吃碰杠、连续立直被鸣、连续杠/四杠中止/岭上自摸等全部稀有分支的逐项实战帧和完整矩阵；对手抢杠仅凭脱敏槽位时当前仅高亮公开来源座位，不能声称已精确高亮来源牌。未驱动独立复核（用户明确禁止）。以上组件测试和部分实机帧不构成 6.3 验收。

## 第四轮返修计划与首败

- 修复同一命令中的确认杠与岭上摸牌：按同命令坐标和本人授权实体拆分前后手牌，分别安排杠组、合缝、岭上和已确认翻宝；无唯一事实时回退终态。补真实同批明杠、暗杠、加杠、抢杠负例和 UI 操作链，保留此前首败，按原锁和资源门槛重验受影响闭包与同版 Player。
- 独立复测首败：`build/v3-motion-6-3-20261219/review-r4-f8ed67ce4f7c4228be75f1d5028a8867/Mahjong.LocalHost.Tests.xml` 的 `C04PrivacyStreamMatrixTests.Legal_public_commands_produce_non_empty_facts_for_each_human_owner_seat` 等待 Ready 75 秒取消，LocalHost 266/267；本轮不修改无关实现或放宽断言。

## 第四轮实现、验证与证据矩阵

- `ConfirmedVisibleEvent` 现在保留权威 `CommandVersion`；Presenter 仅对同命令、同本人、私有且唯一匹配最终摸牌实体的 `RinshanDraw` 从杠后手牌配对中拆出补牌。明杠、暗杠和加杠的组牌/合缝与补牌分别排入轨道；缺失、重复或不同命令的事实不补造轨道。View 对获准的独立补牌使用闭手数量校验。暗杠的 `KanDeclared` 是公开事件，本人实体从授权投影取得；对手仍按脱敏投影处理。
- `D:/game_dev_tools/dotnet/dotnet.exe build dotnet/tests/Mahjong.Unity.TableModel.Tests/Mahjong.Unity.TableModel.Tests.csproj -c Release --nologo --no-restore` 和对应 `Mahjong.LocalHost.Tests.csproj` 均 exit 0、0 警告/错误；TableModel 全量 `tablemodel-r4-a.xml` 276/276，LocalCallEventFacts `localhost-call-r4-b.xml` 3/3。真实明杠和加杠测试新增同批事件命令版本及最终补牌实体断言，`localhost-r4-real-kans-b.xml` 2/2；加杠测试继续到岭上自摸。命令为两个 DLL 的 xUnit in-process runner，使用 `-method Mahjong.LocalHost.Tests.LocalHostCandidateAcceptanceTests.OpenKanCandidateAndSubmissionTest -method Mahjong.LocalHost.Tests.LocalHostCandidateAcceptanceTests.AddedKanAndRinshanTsumoTest -result-xml ...`。
- `unity-r4-ui-e` 定向 PlayMode 6/6：同批明杠、暗杠、加杠；缺失私有岭上和不同命令岭上两类负例；真实 LocalHost 碰后界面链。四张杠牌和补牌的起、中、末动态所有权、静态手牌/副露遮蔽、实体唯一和重复批次不重播均有断言。`unity-r4-live-kan-a` 1/1 为真实 LocalHost 暗杠，核对实际同命令杠及岭上事件和 4+1 轨道。三杠 UI 正例中的明杠和加杠仍是受控事件及最终投影，不是这两个真实 LocalHost 用例的同一次 UI 回放。
- 原协议扩大 Unity 命令：`powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools/unity/test-v3-phase4.ps1 -UnityPath D:/game_dev_tools/unity/Editor/Unity.exe -DotnetPath D:/game_dev_tools/dotnet/dotnet.exe -RunRoot build/v3-motion-6-3-20261219/unity-r4-full-a -SkipBuildShared -SkipDotnet -MutexTimeoutSeconds 0 -HeartbeatSeconds 30 -UnityTimeoutSeconds 1200`，exit 0，EditMode 307/307、PlayMode 199/199。随后只增加真实暗杠测试及 .NET 测试断言，生产源码未再变；真实暗杠单案另跑 1/1。
- 受控真实 LocalHost 界面全链在 `unity-r4-ui-e/screenshots/real-localhost-ui-pon/`：UTC 02:52:00.101 帧 858 上家河牌及碰按钮；00.599 帧 1132 确认事件时采样到实体 0、1、2 三条碰轨；00.674 帧 1133 碰字效与副露；00.948 帧 1846 碰后 11 张；01.014 同帧选牌；01.201 帧 1872 本人手切飞行；01.277 帧 1873 下家行动。CSV SHA-256 `ef550fca4dcc3269c9d98948935a1e6e3d33d154aaa7fbeecb875c7a660ae0`。测试通过射线命中碰按钮和牌槽、双击提交，按命令版本核对两次 Applied 回执和公开事件；非随机普通入口。相机截图在事件回调内拍摄的帧 1132 仍显示刷新前画面，不能单凭该图证明碰牌起点；三实体起点由事件回调中的实际轨道断言支撑，中段截图也不能逐帧证明完整轨迹。
- 同版 Player 构建命令沿用本卡第三轮完整 `build-g2-local-lite-player.ps1` 参数，将输出改为 `build/v3-motion-6-3-20261219/player-r4-a`，exit 0、PASS_BUILD_ONLY，内置 EditMode 31/31 与 9/9、C04 PlayMode 8/8、角色 20/20；manifest 文件 SHA-256 `7df43e7043932c925982cd7688baf0b29fe660d331fb66052d92c6422d5c0169`，source identity 记录 HEAD 和工作树差异。普通入口同包采集 `build/c64a` 628 帧、exit 0、CSV SHA-256 `128b8ed3fa0523cdba0e0b2f7c731c19e8a926556d0bbcff9f8a76f3394c8839`；帧 00515 UTC 03:05:16.904 显示超时后的本人摸切落河，00525 03:05:18.031 显示他家行动。本次鼠标手切未能在期限内确认，不计成功；第三轮 `c63p5` 的普通入口手切可按用户指示单列，非本轮包。
- 分支矩阵：既有副露 8 张、在飞响应及抢杠未成立不补牌翻宝由 `PresenterConfirmedPonStartsMeldTracksFromPhysicalEntities` 的受控投影验证；三对手座位公开碰及本人座位由 `PublicPonUsesOnlyPublicEntitiesForAllOpponentSeats` 和上述真实本人链覆盖；立直连续被鸣后留河补横及重连由 `LocalCallEventFactsTests.claimed_riichi_and_a_second_claim_keep_marker_pending_until_a_retained_discard_and_recovery` 的权威状态机和恢复事实验证；连续实际翻牌槽由 `ConsecutiveConfirmedDoraRevealsUseOrderedDistinctSlots` 和加杠同批前序翻牌用例验证；声明去重及失权清理由 `ConfirmedDeclarationEffectsDeduplicateQueueAndClearOnAuthorizationLoss` 验证。四杠中止无第四次岭上由 `localhost-r4-rare-a.xml` 中 `AC06_AC17_MatchCoordinator_FourKansSettlesWithoutFourthRinshanOrFee_AndNextRoundIsClean` 通过；另一独立抢杠终局夹具 `localhost-r4-chankan-alt-a.xml` 1/1。
- 本轮新增首败均保留：`unity-r4-added-a` 测试夹具序号与命令版本传反导致 `EVENT_COORDINATE_MISMATCH`；`unity-r4-added-b` 暴露 View 数量门槛仍包含补牌，修复后 `unity-r4-added-c` 1/1；`unity-r4-ui-a` 测试程序集缺 ScreenCapture 引用，改用仓库相机辅助后继续；`unity-r4-ui-c` 未及时在事件回调采样碰轨，4/5，改为确认回调核验后 `unity-r4-ui-e` 6/6。TableModel Release 新断言首编因缺 `System.Linq` 报 CS1061，补引用后 0 警告/错误。`localhost-r4-rare-a.xml` 2 项中抢杠候选测试等待 DeclareRon 超时失败，未修改规则、未放宽或重试；独立抢杠夹具通过不覆盖该失败。用户提供的 266/267 Ready 超时首败亦保留。
- 未完成：同版 Player 中本人碰后的完整录帧；真实明杠/加杠事件到同一 Unity 渲染轨道的端到端录帧；四座所有吃/碰/杠、连续杠与抢杠的逐帧矩阵；碰牌实时中间姿态的清晰相机帧；以及对手暗手槽不可见时的精确来源牌高亮。当前不足以声称完整 6.3 验收；未驱动独立审阅，未提交或推送。

## 第五轮返修进行中

- 已保留第四轮 `localhost-r4-rare-a.xml` 首败。第五轮先增加两次弃牌 Sent/Applied、使用同一决策快照、订阅抢杠候选与权威阶段断言；`localhost-r5-chankan-a.xml` 首次定位第二次决策误取 `CheatWindow` 中间态。随后改为订阅捕获确有本人摸入实体 84 且对手原碰成立的合法决策，再提交并捕获抢杠候选；`localhost-r5-chankan-b.xml` 原用例 1/1，验证抢杠终态保留原碰、不增加宝牌且终结批次无 Kan/Rinshan/Dora 事件。未修改规则或 AI 时序。
- 对真实 LocalHost 碰牌链的截图干扰、实际采样和层级唯一性正在重新验证；第四轮原截图、帧号与不足保留，不当作中段通过证据。

## 第五轮实现与受控证据

- 原抢杠用例使用订阅捕获同一个决策快照及实际抢杠候选，两次弃牌均核对 Sent 和 Applied，再核对抢杠 Applied、原碰实体、宝牌、权威岭上指针和终结批次。`localhost-r5-chankan-c.xml` 原用例 1/1；`localhost-r5-chankan-a.xml` 首败显示曾取到 CheatWindow 中间态，`b` 为修复后通过，`c` 增加权威指针断言后通过。第四轮失败和独立 Ready 超时均保留。
- 碰牌中途静止的根因是同一 StateVersion/EventSeq 的确认事件投影先无决策、紧接着出现新弃牌决策，被误判为需要快进；只在同一绑定、同一局、同一状态和事件坐标且副露运动仍在运行时允许该决策到达。不同状态的决策抢占和失权清理仍保留。另调整运动网格的绘制次序，使碰牌飞行轨道位于合缝手牌轨道上方。`unity-r5-motion-c` 首次复现提前消失，`d/e/f` 定位同版本决策，修复后 `g` 2/2；`unity-r5-order-a` 验证交叉时的顶层次序 1/1。
- 同源码真实 LocalHost UI 受控链：`unity-r5-gui-l` PlayMode 1/1，目录 `build/v3-motion-6-3-20261219/unity-r5-gui-l/screenshots/real-localhost-ui-pon/` 含 `frames.csv`、`motion.csv` 和帧图。测试经 EventSystem 射线点击碰、选牌、再次确认手切；按命令版本核对 Applied 与公开事件，并等待下家实际弃牌。采用屏幕帧缓存，运动结束后才编码 PNG；不中途修改 Canvas。GUI runner 沿用原测试脚本与同一互斥锁，只为取 Game View 帧去掉 PlayMode 的 batchmode；游戏视图尺寸及输入焦点由测试夹具恢复。
- 该链单调时钟起点 3035 ms，历时 260 ms：帧 28（UTC 03:48:30.467）上家弃牌；帧 56（03:48:30.764，起后 38 ms）和帧 67（03:48:30.837，起后 112 ms）三张实体 2、0、1 分别在途，逐实体坐标与静态遮蔽断言见 motion.csv 和测试；帧 91（03:48:30.996）副露终点和 11 张连排；帧 92 选牌；帧 107 手切飞行；帧 108 下家弃牌。该链是受控真实 LocalHost，不是随机普通入口 Player；第四轮同步编码截图不能证明中段，保留但不混报。
- `unity-r5-closure-a` 同版生产代码的受影响闭包 EditMode 174/174、PlayMode 66/66，包含声明去重/失权、局末交接与杠投影；其后只调整截图测试夹具，不改变生产代码。`tableruntime-r5-kan-recovery.xml` 18/18、`domain-r5-kan-dora.xml` 3/3；测试覆盖连续杠恢复、明杠延迟翻宝、暗杠翻宝恢复。此前 `localhost-call-r4-b.xml` 3/3 的连续立直被鸣及留河补横恢复、`localhost-r4-rare-a.xml` 四杠中止通过项、`localhost-r4-real-kans-b.xml` 实际明杠/加杠 2/2 和岭上自摸均继续有效；这些分别是权威事实或受控投影，不冒充同一条 UI 录帧。
- GUI 初期失败留在 `unity-r5-motion-a/b`（batch 截屏不可用）、`unity-r5-gui-a` 至 `f` 和 `k`（窗口焦点、目标尺寸及回执到达顺序）；修复夹具后 `g/h/i/l` 分别通过。未修改规则、AI、deadline 或放松断言。
- 第五轮 Player 采用本卡第三轮列出的完整 `build-g2-local-lite-player.ps1` 命令与依赖，输出改为 `build/v3-motion-6-3-20261219/player-r5-a`，exit 0、PASS_BUILD_ONLY；原锁及单 worker 准入时可用物理内存 4499427328 字节、可用提交空间 6582751232 字节，均高于脚本准入阈值。构建内置 EditMode 31/31 和 9/9、PlayMode 8/8 和 20/20；`manifest.sha256` 文件 SHA-256 为 `f3c4f1e627a6769b605d1a5fa00d607e97b4bc5110fbbe1def7f1843d52a6a19`。本轮未对该 Player 重新录制普通入口。
- 最后夹具调整后执行 `powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools/unity/test-v3-phase4.ps1 -UnityPath D:/game_dev_tools/unity/Editor/Unity.exe -DotnetPath D:/game_dev_tools/dotnet/dotnet.exe -RunRoot build/v3-motion-6-3-20261219/unity-r5-post-a -SkipBuildShared -SkipDotnet -MutexTimeoutSeconds 0 -HeartbeatSeconds 30 -UnityTimeoutSeconds 1200 -EditModeFilter Mahjong.Unity.Tests.EditMode.V3TablePhase2EditModeTests.MeldTracksRenderAboveCrossingHandReorderTracks -PlayModeFilter 'Mahjong.Unity.Tests.PlayMode.C04PlayerActionScenarioTests.Pon_RealLocalHostV3UsesUiForCallAndHandCut;Mahjong.Unity.Tests.PlayMode.V3TableIntegrationPlayModeTests.ConfirmedMotionDoesNotWaitForBannerAndDecisionPreemptsIt'`，exit 0，EditMode 1/1、PlayMode 2/2。
- `unity-r5-gui-l` 的 `frames.csv` SHA-256 为 `1cb0d1950bfe920655bed6c9df92fee1fbae2e5e0ac98d78411132a3f6dcfcc7`，`motion.csv` 为 `5178b32f7276d2137476a4f2058469c8d71214710bbb7779a6f38cb0ebfd9045`。
- 仍有证据边界：四座所有吃碰杠及连续杠、抢杠没有逐帧真实 UI 全矩阵；明杠和加杠的真实 LocalHost 事件与同一 Unity 渲染轨道未在同一次端到端录帧串起；对手暗手无公开槽位时仅按公开来源保守呈现。普通入口 `c63p5` 和第四轮 `c64a` 分别属于旧版包，不能称为本轮包录帧。未驱动复核或提交推送。

## 第六轮同版普通入口与吃牌验证

- 使用 `powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools/unity/capture-v3-owned-player.ps1 -PlayerExe build/v3-motion-6-3-20261219/player-r5-a/player/Mahjong.exe -EvidenceRoot build/c65c -StartCaptureFile build/c65c/start.flag -CaptureSeconds 60 -TotalTimeoutSeconds 150`；等待 `MENU_PRESENTER_STARTED` 后触发采集，通过 `build/v3-owned-real-click.ps1` 校验 PID、EXE 路径和窗口所有权后以真实鼠标操作，正常关闭本次 Player，exit 0。Player EXE SHA-256 `f083b0e879a9298cdcf9933a8f3b4f2b013e13f7d3e51221fc0d756b79e28807`，对应第五轮清单 SHA-256 `f3c4f1e627a6769b605d1a5fa00d607e97b4bc5110fbbe1def7f1843d52a6a19`。
- `build/c65c/frames.csv` 共 657 帧，SHA-256 `8ea36b96e4f5baba615e0366a6393536032edf7694f7327d84261ced73239033`；UTC 04:00:54.719 帧 0 普通菜单，04:00:57.956 帧 48 开局选择，04:01:09.397 帧 197 显示实际牌桌和余牌 69，04:01:12.601 帧 230 本人手牌，04:01:17.715 帧 280 一万被选起，04:01:18.192 帧 285 一万入本人河，04:01:18.673 帧 290 显示确认及余牌 61，帧 316 可见后续座位出牌。截图和帧时间仅证明该普通对局的运行和可见操作；碰后手切仍以第五轮 `unity-r5-gui-l` 受控真实链单列。
- 首次 `build/c65a` 启动点击发生在采集末尾，未录到牌桌；`build/c65b` 点击发生在菜单初始化之前，未被接收。两次首败均保留，不计牌桌通过；`c65c` 在菜单就绪后输入，条件改变后复验。
- 新增 `PresenterConfirmedChiUsesOrderedDistinctPhysicalTracksAndDeduplicates`，用确认吃事件及前后投影验证上家横张、三张不同实体的最终顺序、独立目标几何、轨道独占、11 张连排和正常/迟到的重复投影。首跑 `unity-r6-chi-a` 因测试误将仅供其他轨道使用的 `EndSideways` 当成副露横置必要条件而失败；实际副露绘制按 `group.Called` 决定旋转。改为验证来源槽位和横向目标几何后 `unity-r6-chi-b` EditMode 1/1、PlayMode 1/1；随后加强轨道独占和结束后去重。`unity-r6-chi-c` 图形模式因隐藏编辑器失焦而清理私有投影失败，已按既有 GUI 夹具恢复输入焦点。
- 最终测试命令：`powershell.exe -NoProfile -ExecutionPolicy Bypass -File build/r5runner/test-v3-phase4-gui.ps1 -UnityPath D:/game_dev_tools/unity/Editor/Unity.exe -DotnetPath D:/game_dev_tools/dotnet/dotnet.exe -RunRoot build/v3-motion-6-3-20261219/unity-r6-chi-d -SkipBuildShared -SkipDotnet -SkipEditMode -MutexTimeoutSeconds 0 -HeartbeatSeconds 30 -UnityTimeoutSeconds 1200 -PlayModeFilter Mahjong.Unity.Tests.PlayMode.V3TableIntegrationPlayModeTests.PresenterConfirmedChiUsesOrderedDistinctPhysicalTracksAndDeduplicates`，原互斥锁、图形模式、exit 0、PlayMode 1/1；该 runner 与原脚本的差别仅为 PlayMode 移除 batchmode。
- `ProjectSettings/PackageManagerSettings.asset` 非 Git 跟踪，最初创建于第五轮图形 Unity 启动期间（11:25:30，`unity-r5-gui-a` 编辑器 11:25:13 启动），内容为 UnityEditor PackageManager 默认设置。移出到忽略目录后批处理 Unity 不重建，图形 Unity 启动自动重建且前后 SHA-256 均为 `d5368f5e862d6964716ec46cedfb30ee9b2ee274cd5aef5436f6c74dcf1c4797`；属本次编辑器生成，不纳入交付。
- 第五轮所列连续杠/翻宝、立直连续被鸣、抢杠和局末交接的用例索引及证据边界继续有效；本轮未修改生产代码或重建 Player，不将受控投影与普通入口混报。
