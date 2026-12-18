# 6.2 长验证任务卡

- 目标：Windows Local Lite 默认 V3 四家 P0 摸打动画；执行者本线程，用户禁止转派及驱动审阅。
- 工作树 `E:/agent-space/thread_20261218_235108_24d6/worktree`，分支 `mesh/task/thread_20261218_235108_24d6`，起点 `b0f5664dd043e4617c3d41697bd6773768923bf9`，启动时干净。`D:/majiang` 为 `chore/cleanup-step1-20261110`、`70f0ddc0c39cfad00df2cc9f1c0117e0a5d9b9c6`，存在未提交文件；按用户指定只用本工作树基线，不改其他工作树。
- 范围：Table 确认分发与前后投影、V3 几何和动态图层、相关 .NET 与 Unity 测试及本任务记录；不改规则、权威裁决、AI 节奏或其他工作树。6.3 鸣牌宣言、杠、千术和开结局编排不在范围。
- 已有证据：`doc/V3_MOTION_6_1_WORK_IN_PROGRESS_20261218.md` 第 19 轮 6.1 验收及历史首败；旧测试与 Player 不代表本任务版本。
- 固定分母：用户请求第 1–5 条，包括真实手切并牌、确认他家弃牌后合法操作；实体、隐私、基线/重复/过期、拒绝与打断、响应和 deadline、四座位及几何边界、6.1 和多局回归。组件测试和 Player 实机证据分别记录。
- 阶段 A：短预检工具、资源、依赖；B：实现及 Release .NET 正负例；C：现有 runner 自检；D：同源码运行 Unity EditMode/PlayMode 与 Windows Player，按真实入口采帧；E：记录命令、退出码、计数、首败、包和证据身份。任何代码后续变化须重验受影响阶段。
- 使用本任务独占 `build/v3-motion-6-2-20261218/` 和各次独占子目录；不覆盖历史原件，不提交私有存档、日志或大包。共享锁 `Local\MahjongV5P45UnityValidation`，累计等待至多 600 秒、30 秒心跳；Unity 阶段 1200 秒、Player 1500 秒，正常取消仅限自有进程。遵循现有 runner 资源门槛，不终止其他进程或绕锁。
- 失败保留首败，只有原因修复、输入变化或资源恢复后重试；资源不足记 BLOCKED，未执行记 NOT_RUN。6.1 文档有历史阶段性未完成叙述，以其顶部第 19 轮最终结论为准，不将其升级为 G2 验收。

## 当前工作记录（未完成）

- 增加纯数据 `V3HandTransition.TryPair`，按实体 ID 配对出牌前后显示槽；拒绝重复、无效或不守恒的输入。该辅助函数尚未接入实战事件或绘制，不能证明手切动画。
- `D:/game_dev_tools/dotnet/dotnet.exe build dotnet/tests/Mahjong.Unity.TableModel.Tests/Mahjong.Unity.TableModel.Tests.csproj -c Release --nologo`：exit 0，0 警告、0 错误。
- `D:/game_dev_tools/dotnet/dotnet.exe dotnet/tests/Mahjong.Unity.TableModel.Tests/bin/Release/net8.0/Mahjong.Unity.TableModel.Tests.dll -class Mahjong.Unity.TableModel.Tests.V3HandTransitionTests -class Mahjong.Unity.TableModel.Tests.V3MotionPlanTests -class Mahjong.Unity.TableModel.Tests.V3ConfirmedDiscardTests`：exit 0，12 通过、0 失败、0 跳过。此次只记录控制台计数，无 XML。
- 环境短预检时物理空闲 5167908 KiB、虚拟空闲 8504344 KiB；这是一次采样，不代表后续 Unity 准入通过。
- NOT_RUN：6.2 实战接线、Unity EditMode/PlayMode、Player 构建及普通入口帧证据、完整回归。任务未完成；未进行独立复核。后续须先完成多轨渲染及授权事件链，再按上方阶段表验证；6.3 不应以该辅助函数视为已完成接口。

## 第 1 轮返修记录（仍未完成）

- 已将本人手切及碰后无独立摸牌的确认匹配接入 `TablePresenter`，按实体而非牌面配对显示槽；手切生成入河轨迹及延迟合缝/并牌轨迹。公开他家弃牌仅在事件或既有差异路径与河尾一致时从对应座位附近入河；普通本人取牌要求私有事件或既有差异及前后实体匹配。重复、基线及新决策抢先使用已有围栏；文字播报保持原队列。
- 对轨迹增加身份/实体位置、标记、座位布局及同次弃牌时间绑定；仍需进一步实战与隐私覆盖。既有选牌高度恢复为 9：直接改为 25 导致 25 张牌河与手牌重叠，见首败，不可放宽断言。
- Release：`D:/game_dev_tools/dotnet/dotnet.exe build dotnet/tests/Mahjong.Unity.TableModel.Tests/Mahjong.Unity.TableModel.Tests.csproj -c Release --no-restore --nologo` exit 0、0 警告/0 错误。`D:/game_dev_tools/dotnet/dotnet.exe dotnet/tests/Mahjong.Unity.TableModel.Tests/bin/Release/net8.0/Mahjong.Unity.TableModel.Tests.dll -class Mahjong.Unity.TableModel.Tests.V3HandTransitionTests -class Mahjong.Unity.TableModel.Tests.V3MotionPlanTests -class Mahjong.Unity.TableModel.Tests.V3ConfirmedDiscardTests -result-xml build/v3-motion-6-2-20261218/implementation-r1-c.xml` exit 0，17/17。
- Unity：`powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools/unity/test-v3-phase4.ps1 -RunRoot build/v3-motion-6-2-20261218/unity-r1-g -DotnetPath D:/game_dev_tools/dotnet/dotnet.exe -SkipBuildShared -SkipDotnet -EditModeFilter Mahjong.Unity.Tests.EditMode.V3TablePhase2EditModeTests -PlayModeFilter Mahjong.Unity.Tests.PlayMode.V3TableIntegrationPlayModeTests -UnityTimeoutSeconds 1200 -MutexTimeoutSeconds 600 -HeartbeatSeconds 30` exit 0；`xml/EditMode.xml` 25/25，`xml/PlayMode-graphics.xml` 27/27。包含受控 Presenter 手切、他家弃牌、本人取牌及既有多局用例；不是 Player 实机证据。共享 DLL 与来源在先前 `unity-r1-a` 构建，后续源码变更未修改共享 DLL 输入。运行结束后恢复本任务生成的受跟踪 DLL/PDB，再次 Unity 验证须重建来源记录。
- 首败：`runner-selftest-r1` 因缺共享 DLL 来源记录整体 exit 1，其 wrapper 探针自身通过；`unity-r1-b` PlayMode 25/26，决策抢先后又启动摸牌，已修；`unity-r1-e` EditMode 24/25，25 单位上提侵入第 25 张牌河，已恢复原高度，未解决目标高度。均保留原 XML/日志。
- 未实现：90ms 选换/取消与拒绝回位过渡、25 单位选中高度的无重叠几何、落牌与余牌短亮、响应层淡入淡出、公开取牌背动画、完整四座位/缩放/换行及私有生命周期矩阵、完整真实实战链及 6.3 交接接口。现有对手起点为公开座位附近，不使用暗手槽位或墙位。
- NOT_RUN：同源码 Windows Local Lite Player 构建和普通入口逐帧采集；任务第 1–5 条尚未完成，按阶段表未进入最终昂贵验收。模型、编码器和源码包的可用路径与 SHA-256 已核对，但这不是 Player 准入或实机证据。缺少手切并牌及他家弃牌后合法操作的实机帧与时间；不得以受控测试冒充。6.3 鸣牌、杠、字效和千术未接入本次轨迹，不能宣布接口完成。
# 第 2 轮返修最终记录（2026-12-19）

- 实现：选牌从当前可见高度按约 90ms 续接，普通净空抬高 25 设计单位，密集河槽按净空限高；绘制、命中和确认手切起点使用同一实时几何。手牌与河牌调度槽按区域区分，实体仍互斥；确认前后显示槽按实体配对，支持手切合缝、并牌和碰后 11 张无摸牌合缝。失权、换局、基线、重复和快进收束或清除动效。
- 他家摸入牌背必须有明确公开摸牌事件，不把显示拆分推测当事件；公开摸切且原先显示摸牌位时才从该位起飞。弃牌、最新牌亮边、余牌变化、Board 轮转及响应显隐来自当前公开投影；响应按钮淡入时立即可点，撤出层不拦截输入，deadline 沿用原值。文字播报独立，未调整规则或 AI。
- Release：`D:/game_dev_tools/dotnet/dotnet.exe build dotnet/tests/Mahjong.Unity.TableModel.Tests/Mahjong.Unity.TableModel.Tests.csproj -c Release --no-restore --nologo`，0 警告、0 错误；完整 TableModel 272/272，`build/v3-motion-6-2-20261218/implementation-r2-pon11.xml`。含实体配对、同面及赤五、无摸牌 11 张、区域冲突与同实体互斥正负例。
- Unity：`powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools/unity/test-v3-phase4.ps1 -RunRoot build/v3-motion-6-2-20261218/unity-r2-complete -DotnetPath D:/game_dev_tools/dotnet/dotnet.exe -UnityTimeoutSeconds 1200 -MutexTimeoutSeconds 600 -HeartbeatSeconds 30`；共享 DLL 构建与来源检查 exit 0，EditMode 139/139、PlayMode 30/30，见该目录 `summary.txt`、`xml/`。四相对座位、平行/透视、0.6/1.5 缩放及河 6/7/12/13/18/19/24 的静态几何矩阵；另以六个他家动态网格例采样起始、中间、落点并断言唯一性及落点误差不超过 1。选牌中间帧、快速换选、拒绝/打断、公开不足、响应可点和原 deadline、6.1 及多局为受控测试；该矩阵不是对所有组合逐渲染帧的穷举。
- 最终同版打包：`powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools/unity/build-g2-local-lite-player.ps1 -UnityPath D:/game_dev_tools/unity/Editor/Unity.exe -DotnetPath D:/game_dev_tools/dotnet/dotnet.exe -ModelPath D:/majiang-wt/evaluate-current-student-20261211/build/model.onnx -PythonRuntimePath D:/majiang-wt/mortal-s42-strength-20261209/build/teacher-strength-20261209/python -EncoderPath E:/agent-space/thread_20261218_173449_4de8/worktree/build/v3-motion-6-1-deps-20261218/libriichi.pyd -EncoderSourceRoot E:/agent-space/thread_20261218_173449_4de8/worktree/build/v3-motion-6-1-deps-20261218 -RunRoot build/v3-motion-6-2-20261218/player-r2-e -TimeoutSeconds 1500 -MutexTimeoutSeconds 600 -MutexHeartbeatSeconds 30`，`PASS_BUILD_ONLY`；来源 `source-identity.txt` 的工作树差异 SHA256 `056544ad058d56c9ff0aaa2bde089917201e8da49c08cdf518691e22a1af0ffd`，`manifest.sha256` 文件 SHA256 `4bf2ebe2323944350e778307cd94088f3fb71833e30f607d92cdb28d6bdaf3b0`，Table DLL SHA256 `154d2f988b19030098c938ae59b4abdf4ab27462c7539e1ee24bd83efcc32b98`。打包内应用 31/31、字体 9/9、客户端和角色 PlayMode 分别 5/5、20/20；构建状态不等于产品验收。
- 同版普通入口实机：`powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools/unity/capture-v3-owned-player.ps1 -PlayerExe build/v3-motion-6-2-20261218/player-r2-e/player/Mahjong.exe -EvidenceRoot build/c62f -StartCaptureFile build/c62f/go -CaptureSeconds 50 -TotalTimeoutSeconds 130`。只向验证 PID/路径及前台窗口的自有进程输入；隔离数据，正常关闭 exit 0，结果 `CAPTURED_REQUIRES_REVIEW`，记录在 `build/c62f/runner.log`、`clicks.csv`、`frames.csv`，后者 SHA256 `b3bd869ea35c87f4a82854fcfc5ac0eae22338376f672f989c6595a35a00ecfe`。UTC：`frame-00140` 17:26:23.190 提交等待确认，`00141` 17:26:23.289 本家三索已确认起飞，`00142` 17:26:23.391 入河与合缝/摸牌并入中，`00148` 17:26:23.988 他家弃牌飞行，`00150` 17:26:24.175 落牌及公开响应窗口，`00165` 17:26:25.610 过/碰按钮可见，`00169` 17:26:25.985 过后响应撤去，`00200` 17:26:29.024 本家后续手切入河。隔离存档只读核对：seq 1 本家手切、seq 3 他家弃牌、seq 7 本家响应、seq 11 本家后续手切均 Applied，且本家操作非内部自动动作。截图约 100ms 采样，不能声称逐渲染帧或用实机画面证明所有几何误差；存档和大包均仅保留在忽略目录，不纳入交付变更。
- 首败保留：`unity-r2-a` EditMode 24/26（手牌图层及测试投影，已修）；`unity-r2-d` PlayMode 23/29（Unity 已销毁对象判空及反射签名已修，另一次 `NOT_YOUR_TURN` 首败未能独立确定原因，后续 e 和最终测试通过，仍作为间歇风险保留）；`player-r2-a` 缺许可文件导致打包失败，按来源 SHA 核对补齐当前任务忽略目录输入后通过；`build/c62c` 捕获超时为失败，不作为通过证据。各自原 XML/日志保留。先前 `player-r2-d` 的 `build/c62e` 捕到真实碰后 11 张及自动弃牌，仅属上一个候选版辅助观察，不替代最终同版证据。
- 6.3 接口：继续消费确认事件与身份/代次、水位和公开来源；鸣牌需要明确目标区域、来源座位及公开实体组，不能将鸣牌槽复用河槽索引，须处理弃牌转鸣牌与响应抢先、打断及隐私。鸣牌宣言、杠、字效、千术和开结局编排仍不在 6.2；现有静态显示与操作保留。
- 来源冻结后仅更新本卡并恢复本任务生成的受跟踪 DLL/PDB；后续在当前工作树运行 Unity 前须重新执行 `tools/unity/build-shared.ps1` 和来源检查。未提交、推送或合并；本记录不代替独立复核或 G2 验收。

## 第 3 轮对旧证据的勘误

保留上面的历史原记录及 `build/c62f` 原件：`00148` 17:26:23.988 仍只有本家三索；`00149` 17:26:24.0769503 才是右家一筒飞行；`00150` 17:26:24.175 一筒已入河，另有对家九筒触发响应；`00151` 17:26:24.2679501 可见过/碰。它们是不同弃牌，上文将 `00148` 记为他家飞行有误。

## 第 3 轮聚焦返修与验证

- 本家摸入和合缝轨迹的可见轮廓、命中及按钮/授权徽标从同一轨迹采样，每帧同步；交互改变选牌时立即安全收束手牌轨迹，再由现有选牌路径接管。未确认时不产生弃牌。公开摸入复用匿名静态 Standing/Side 的完整绘制（含顶缘、端面、牌背图案和原有阴影），动态图层继承实际平行/透视设置。
- `powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools/unity/test-v3-phase4.ps1 -RunRoot build/v3-motion-6-2-20261218/unity-r3-d -DotnetPath D:/game_dev_tools/dotnet/dotnet.exe -SkipBuildShared -SkipDotnet -EditModeFilter Mahjong.Unity.Tests.EditMode.V3TablePhase2EditModeTests -PlayModeFilter Mahjong.Unity.Tests.PlayMode.V3TableIntegrationPlayModeTests -UnityTimeoutSeconds 1200 -MutexTimeoutSeconds 600 -HeartbeatSeconds 30`：来源检查 exit 0，EditMode 146/146、PlayMode 31/31；XML 和日志在 `unity-r3-d`。六个三座位/两种投影用例比较交接时动态完整网格与静态网格全部顶点、颜色和 UV，位置误差不超过 1，并检查隐藏静态牌及单一动态牌；带标记本家摸入测试直接检验中途真实命中正负点，PlayMode 检查按钮锚点、徽标、可点及快速两次点击的选牌接管，不是实体鼠标的双击测试。`unity-r3-a` 已构建共享 DLL 且来源检查通过，TableModel 272/272、Contracts 152/152、Client 182/182；后续仅改 Unity 展示代码及测试，最终 Player 再次重建共享 DLL 和来源。
- 首败：`unity-r3-a` 的额外标记测试试图直接运行不存在的 TableRuntime/LocalHost 测试 DLL 而 exit -2147450751，保留日志；其后为受影响 Unity 检查使用 `-SkipDotnet`，未把缺失的两个额外测试列作通过。`unity-r3-b` 新测试的 `Color32 !=` 不受当前编译器支持而编译失败；修复值比较后 `unity-r3-c` 为 143/143、31/31。发现平行投影未传给动层后补齐并扩展测试，最终为上述 `unity-r3-d`。`player-r3-a` 是修正平行投影之前的中间候选，不作最终证据。
- 最终 Player 命令沿用上节完整 `build-g2-local-lite-player.ps1` 命令和依赖，仅 `-RunRoot` 改为 `build/v3-motion-6-2-20261218/player-r3-b`；资源准入、共享锁通过，`PASS_BUILD_ONLY`，打包内应用 31/31、字体 9/9、C04 5/5、角色 20/20。`source-identity.txt` 差异 SHA256 `572c227071af7fa923d50480d9e061add4d4b2eca00bd8d86c5d4658d856161b`；`manifest.sha256` 文件 SHA256 `ac2463286ec55051e5e537cde1c3ef4096a0b1820128b04e1c0e7420300b17f6`；Table DLL SHA256 `88c9f558348a3e244830ac8cf7c1edfd2e755cf79f4d5429f5650beb1d93ae4a`。构建后仅更新本卡和恢复本任务生成的受跟踪 DLL/PDB。
- 普通入口实机命令沿用上节 `capture-v3-owned-player.ps1`，Player 改为 `player-r3-b/player/Mahjong.exe`，目录及触发文件改为 `build/c63b`，其余采集参数不变。采集器正常退出 0，`CAPTURED_REQUIRES_REVIEW`；`frames.csv` SHA256 `fab5e00ba87d0767c52bc04965a0de41b5b65b60d2e762c57c3b934ecbd8a32c`。逐图核对 UTC：`00139` 17:49:30.437 提交待确认；`00140` 17:49:30.539 本家五万手切起飞；`00141` 17:49:30.633 五万入河、赤五万向手牌并入；`00143` 17:49:30.842 合缝后的手牌；`00147` 17:49:31.281 右家西风与对家发财各自飞行；`00148` 17:49:31.383 它们已落入各自牌河，本家摸牌位可见；`00197` 17:49:36.116 本家七万选中；`00198` 17:49:36.239 七万飞行；`00199` 17:49:36.345 七万落河。只读隔离存档确认 seq 1 本家手切、seq 3 右家西风、seq 5 对家发财、seq 9 本家七万均 Applied，本家动作非内部自动。两段普通实战为实机证据；本次没有可靠采到带授权标记摸入的点击中帧或可判定的公开牌背短移中帧，这两项依赖上述自动测试，不以截图推定；采样约 100ms 亦非逐渲染帧。
- 首次新包采集 `build/c63a` 因采集中读取 `frames.csv` 导致写入文件锁冲突，`CAPTURE_EXIT_1`，按失败保留；停止中途读取后才以新目录重采。数据、日志和大包均只在忽略目录，不提交。未提交、推送、合并或驱动复核。

