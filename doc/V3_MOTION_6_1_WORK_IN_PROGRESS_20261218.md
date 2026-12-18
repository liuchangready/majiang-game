# V3 6.1 实战动画验收与返修记录

## 第 19 轮独立复核结论

6.1 范围通过。以下结论更新了文末当时未关闭的 D-14-01。历轮失败和资源等待记录保留供追溯。本次只验收 Windows Local Lite 默认 V3 桌面的动画框架与本人普通摸切。

- 从普通菜单进入随机单机局。对照同一 Player 实例的[独立摸牌位选中](v3-motion-6-1/frame-00249.png)、[提交后等待确认](v3-motion-6-1/frame-00250.png)、[确认后六索在途中](v3-motion-6-1/frame-00251.png)和[落入本家首个河槽](v3-motion-6-1/frame-00252.png)。等待期间六索留在手中，途中源位和目标槽均未重复绘制。
- 读取本次运行的 `build/r19livec/data/**/*.save.prev`，文件 SHA-256 为 `627ED6477129AAFDC339105B54788A9343EA5A591FFC56DDB38022C312526411`。用 b 包对应的 `Mahjong.LocalHost.LocalSaveCodec.DecodeEnvelope` 校验存档，首个本家弃牌操作为外部命令，回执 `Applied`，命令版本 1，事件序号 1，序内编号 0，`TileDiscarded`，座位 0，实体 57（六索）。复核摘录保存在 `build/review19-03c16d/previous-journal.txt`。未随代码提交存档或私有日志。
- 同一实例 15:14:09.440 UTC 点击牌山，对照[点击前](v3-motion-6-1/frame-00239.png)和[面板打开](v3-motion-6-1/frame-00242.png)。实机验证了后续界面输入，期间有决策超时，未在该局手动提交第二次出牌。新决策到达后同帧真实射线双击提交、关闭动画对照及绝对截止时间由 PlayMode 的 `ConfirmedMotionDoesNotWaitForBannerAndDecisionPreemptsIt` 验证。原始帧时间分别见 `build/r19livec/frames.csv` 与 `build/r19livec/followup/frames.csv`。
- 独立 Release 构建无警告或错误，.NET 定向测试 136/136，见 `build/review-r19-d1971125-91be-4c05-8a73-4d21ecc3ae2d.xml`。核对第 18 轮同版 Unity XML，EditMode 26/26、PlayMode 125/125，均无跳过。高 DPI 采集完整，复核工具四项拒绝测试见 `build/qd941b1/`。原始包、测试和首败路径见下方记录。

## 历次开发记录

> 第15轮更正：下方历次“Player 4/5 GiB”或“低于 Player 准入”的表述当时按 PACKAGE_ONLY 理解，不能用于推断默认单 worker FULL_VALIDATION 是否达标；其门槛为 3/3.5 GiB，具体重新判定见文末。历史原始日志和采样均保留。

## 基线和实现

- 工作树：`E:/agent-space/thread_20261218_173449_4de8/worktree`；分支 `mesh/task/thread_20261218_173449_4de8`；基线 `6a221fcfc9d0e236128d22f4af34da50dd17f92d`，开始时干净。未提交、推送、合并或控制其他任务的进程。
- `TablePresenter` 先沿既有基线、事件和交互围栏接受状态，再从同一授权事件映射生成视觉候选；文字仍由原队列消费。真实增量即使为空也不使用差异；仅无事件的既有差异路径可使用前后态。本人前态独立摸牌实体、确认弃牌及后态河尾必须一致，未匹配则直接显示终态。子类型、实体、座位和序号在确认映射中保留。
- `V3TableGraphic` 复用本家手牌轮廓、河槽投影及皮肤变换；静态网格保留河槽位置并暂不绘制河尾，独立网格不接收点击，180 ms 采样结束同帧交还静态层。动态网格使用同一牌面图集，随动画单独刷新。低帧率直接按实时经过时间定位。
- V3 实战桌使用 M 切换正常、减少动态（80 ms）和关闭，F 快进；切换时立即收束。模式在本次实例有效。决定到来、授权或控制变化、失焦、隐藏手牌、清除私有手牌、切场景或尺寸变化时收束。事件不足不推断对手暗手。

## 测试和首败

- .NET：`D:/game_dev_tools/dotnet/dotnet.exe build dotnet/tests/Mahjong.Unity.TableModel.Tests/Mahjong.Unity.TableModel.Tests.csproj -c Release --no-restore --nologo`，0 警告、0 错误；xUnit 直接执行 `V3ConfirmedDiscardTests`、`V3MotionPlanTests`、`ClientVisibleEventIntegrationTests`、`ConfirmedAnimationQueueTests`、`ConfirmedVisibleEventObserverTests`、`WallSlotLayoutTests`，58/58 通过。XML：`build/v3-motion-6-1-dotnet-20261218-b.xml`。
- 历史 d 版候选 Unity：`build/v3-motion-6-1-final-tests-20261218-d/summary.txt`，EditMode 19/19；PlayMode 25/26，1 失败。失败用例 `G2LocalLite_Phase3_MultiRound_MatchToSettlement_AutoOpensOnce_ContinuesAndReturnsToMenu` 收到权威端 `NOT_YOUR_TURN` 拒绝，原因及其与动画的关系未确认，保留 XML 和日志；不得将该项写成通过。当前源码尚未运行 Unity。
- 同一候选的 PlayMode XML 中，`G2LocalLite_V3OwnHand_DuplicatesRedFiveSortPostMeldTsumogiriAndFullRound` 和 `ConfirmedMotionCanBeFastForwardedOrDisabledWithoutChangingState` 均通过；前者包含真实 LocalLite 回合中确认摸切启动动态图层的断言，后者覆盖快进、关闭及私有清理。
- 本次前一候选 `build/v3-motion-6-1-validation-20261218-c/summary.txt` 的 EditMode 19/19、PlayMode 26/26，以及 `build/v3-motion-6-1-live-chain-20261218-a/` 的真实 LocalLite 回合摸切启动动态层断言，均为实跑证据，但不覆盖后续增加的私有手牌清理修改。Unity 截图位于各运行根的 `screenshots/`，属于测试环境，并非 Windows Player 动画逐帧证据。
- Player 首次构建：`build/v3-motion-6-1-validation-20261218-c/logs/player-build-wrapper.log`。取得共享锁后 `MEMORY_ADMISSION` 返回 `BLOCKED_MEMORY`，Unity 构建进程未启动。依赖检查中模型 SHA-256 为 `9f97e0ef68346ffa147ed3f6b6fa22675e4a503d5f6c1c5d6e4b66630ffe41b0`，编码器为 `3267cc2fc76b4b6adec3b3802905f17656b73bcec5e9717df182ee76b0eac076`，源码包为 `10c916164af4db95dd279c97cf510515a885a1886ccee609fc20e989f4bd6bb7`，符合构建脚本要求；独占副本在 `build/v3-motion-6-1-deps-20261218/`。未绕过内存门禁。
- 测试中 `build-shared.ps1` 生成的已跟踪 DLL/PDB 已恢复到启动时干净基线，避免把构建副产物混入代码修改。再次执行 Unity 验证前必须重新运行共享 DLL 构建及来源检查；历史日志仍对应测试时实际加载的 DLL。

## 未关闭项与 6.2 接续

**6.1 仍未验收。** 尚无独立 Windows Player 实机确认摸切的起点、运动中、落地逐帧或后续操作证据；多局用例首败原因未定。动态网格已接入有界并行轨迹和逐槽隐藏，实战入口目前只生成本人普通摸切；厚度在两端之间的变化仍是近似绘制，尚未证明与静态网格完整轮廓无跳变。模式入口目前只有键盘快捷键，尚无可发现的桌面控件。完整隐私切换、拒绝、同批多动作、倒计时以及事件/差异互斥的新增端到端矩阵也未完成。不得把已有测试称作 G2 或 6.1 验收通过。

6.1 仍须完成并发绘制的最终验证、静态/动态图层完整轮廓交接、失败归因及同一候选 Player 验证。其后 6.2 才应在 `ClientVisibleEventMapper` 和权威接受路径之后，按实体及相对座位扩展四家摸打动作；保持只读计划与播报独立，缺少授权或明确来源时直接使用终态。

## 第二轮返修进行中

- 引入有界 `V3MotionScheduler`，按序号、序内号、实体和河槽拒绝重复或冲突；V3 网格已使用该集合并按槽分段隐藏。轨迹可独立结束；目前实战入口仍只产生本人普通摸切。`build/v3-motion-6-1-r3-components-b/summary.txt` 的 EditMode 10/10、PlayMode 3/3 是后续修改前的中间候选结果，不是最终候选结果。
- 摸牌顶盖及河牌投影深度已加入姿态，河槽坐标提取为与静态绘制共用的函数。但动态层尚未完整复用静态 `Standing` / `Pile` 的所有轮廓、阴影和标记顶点，不能声明起终交接误差、无跳变或第 2 条已修复。
- 原 `NOT_YOUR_TURN` 首败只在 XML 中留下回执及测试栈，现有日志未包含该请求的点击前后每帧决策状态，不能断定原因。独立提交基线通过 `git archive` 解包到 `build/v3-motion-r3-baseline-source/` 并尝试同一用例：桥接中断导致 runner 没有摘要，进程已不在；`build/v3-motion-r3-baseline-source/build/r3-baseline-multiround-a/xml/PlayMode-graphics.xml` 记录着色器编译内存不足导致该用例失败，原生退出码 UNKNOWN。此为 `RECOVERED_AFTER_INTERRUPTION`，不能作为原拒绝的归因或基线通过证据。
- 最新纯逻辑 Release 构建 0 警告、0 错误，6 类 xUnit 59/59：`build/v3-motion-6-1-r3-dotnet-c.xml`。之后新增的并发网格计数、不同结束时间及边缘绘制修改尚未运行 Unity 验证，先前 10/10 和 3/3 仅对应之前的候选。
- 本次最新只读内存预检 `Get-CimInstance Win32_OperatingSystem`：`FreePhysicalMemory=1162436 KiB`，`FreeVirtualMemory=4260148 KiB`；低于 Player 脚本 4 GiB 物理、5 GiB 提交空间的准入值。基线 Unity 着色器编译已发生内存不足；没有在资源未恢复时重复执行 Unity/Player。

## 第三轮返修进行中

- 入轨前以同一采样时点推进并移除到期轨迹，再检查容量和冲突；即便拒绝入轨，过期槽也会使两个网格刷新。同局快进仅取消活动轨迹并保留事件水位；确认基线接受后无论是否有活动轨迹均重置上下文。暂停和隐藏手牌时不启动新轨迹。
- 纯 .NET Release 构建 0 警告、0 错误，六类 xUnit 60/60：`build/v3-motion-6-1-r4-dotnet-a.xml`。覆盖 1029/1030 毫秒边界、容量 1、入轨晚于 Update、自然结束后的旧水位及上下文清除。新增加的 Unity 层水位测试和多局点击前后决策/回执诊断尚未运行。
- 最新预检：`FreePhysicalMemory=1905424 KiB`、`FreeVirtualMemory=4005240 KiB`，低于 Player 门槛；此前基线的 shader OOM 尚未排除，未启动重试。完整静态和动态目标槽网格比对、最终 Unity 与 Player 证据仍未完成。

## 第四轮返修进行中

- 分开记录摸牌位与河牌的标记状态；后态撤销标记时活动轨迹收束，起手标记不再被 OR 固定保留。提取手牌阴影、手牌标记及牌河侧边分层绘制函数供静态和动态路径调用，并对动态扫光底色使用相同色值。这些更改尚不能证明完整端点网格、遮挡与样式一致。
- .NET Release 构建 0 警告、0 错误，六类 xUnit 61/61：`build/v3-motion-6-1-r5-dotnet-a.xml`。新增覆盖标记起终状态和撤销；PlayMode 撤销用例、实际网格顶点对照以及新的 Unity 编译尚未运行。确认分发、输入与倒计时新增矩阵仍未完成。
- 最新只读预检：物理空闲 `2232800 KiB`，虚拟空闲 `4336412 KiB`，仍低于 Player 脚本 4 GiB/5 GiB 门槛。之前隔离基线发生 shader OOM，未在资源未恢复时重试。最终 Unity、多局及 Player 的同候选证据均未取得。

## 第五轮返修进行中

- 动作姿态增加河牌上端投影深度，动态侧面按静态 contour 方向与右侧邻接关系绘制；`riverDepth` 变化会收束现有轨迹。新增针对第一张河牌上端深度顶点的静态、动态网格断言，尚未在 Unity 内执行。它仅覆盖一个反例，不代表完整端点、样式、换行、缩放或同帧交接矩阵通过；动态线宽及阴影在皮肤缩放下的对齐仍未解决。
- 生产路径使用 `V3VisualDispatch` 区分确认后的增量和差异来源，新增过滤空增量、拒绝和基线选择断言。Release 构建 0 警告 0 错误，六类 xUnit 62/62，XML `build/v3-motion-6-1-r6-dotnet-a.xml`。这不覆盖决策、播报和输入的完整集成时序。
- 采用第二轮复核的 Bee rsp 重定向方式，在 `build/v3-motion-r6-compile-a/` 顺序编译 UI、Table、EditMode.Tests、PlayMode.Tests，四个进程均 exit 0；有警告，未启动 Unity，仅证明源码编译。最终 Unity、带时序日志的多局和 Player 摸切证据仍未执行。
- 最新只读内存预检 `FreePhysicalMemory=2408168 KiB`、`FreeVirtualMemory=4344744 KiB`，仍低于 Player 准入阈值。既有 shader OOM 后没有在资源未恢复时启动 Unity 重试。

## 第六轮返修进行中

- 河牌静态与动态路径共用 `V3MotionContour.Visible` 叉积判断；动态路径遍历四边并按河槽边界排除内部侧墙，包含第 31 张左侧面和条件收边线。动态分层边缘阴影及线宽按插值后的皮肤比例缩放。新增纯逻辑可见性和邻接负例，以及第 1、31 张的静态/动态深度顶点 EditMode 断言。
- Release 构建 0 警告、0 错误，六类 xUnit 63/63：`build/v3-motion-6-1-r7-dotnet-a.xml`。按复核提供的 Bee rsp 方法顺序编译 UI、Table、EditMode.Tests、PlayMode.Tests 均 exit 0，日志在 `build/v3-motion-r7-compile-a/`；有警告，这不是 Unity 运行验证。
- 本轮网格断言尚未覆盖真实起点到终点的完整顶点、样式、0/179/180 ms、比例和并发矩阵，也尚未加入要求的播报忙碌、拒绝、真实点击和固定 deadline PlayMode 场景。端点完整无跳变和输入独立不能判通过。
- 最新只读预检 `FreePhysicalMemory=1981184 KiB`、`FreeVirtualMemory=3563496 KiB`，低于 Player 准入值。此前基线 shader OOM 后未在资源未恢复时重复执行 Unity；多局归因、同版 Player 和实机摸切证据未完成。

## 第七轮返修进行中

- 真实双击 PlayMode 新增待确认及拒绝时无轨迹、无隐藏槽断言。Presenter 从实际视图捕获起点禁用状态，动态层对面、顶盖、字形及扫光向终态插值，未更改按钮行为。
- 六类 xUnit 64/64，Release 构建 0 警告、0 错误：`build/v3-motion-6-1-r8-dotnet-a.xml`。UI、Table、EditMode、PlayMode 程序集用 Bee rsp 顺序编译均 exit 0：`build/v3-motion-r8-compile-a/`；Unity 测试未执行。
- 尚未写完播报忙碌、新决策真实点击、固定时钟、终态一致集成用例及完整目标槽网格矩阵；动态标记偏移在缩放下仍需处理。最新物理空闲 1932928 KiB、虚拟空闲 3720344 KiB，低于 Player 准入；最终 Unity、多局诊断和 Player 未运行。

## 第八轮返修进行中

- 动态手牌标记内框偏移、描边线宽及 Line 羽化按插值皮肤比例缩放；动态顶线使用实际禁用后的 backCap。牌河分层边缘仍只应用一次比例。UI、Table、EditMode.Tests、PlayMode.Tests 使用 Bee rsp 顺序编译均 exit 0，日志 `build/v3-motion-r9-compile-a/`，有警告，仅证明编译。
- 本轮未完成用户指定的可控确认、忙碌播报、新决策点击与倒计时 PlayMode 用例，也未完成目标牌完整参数化网格比较；不能把比例修改作为验收通过。未运行 Unity 或 Player。
- 最新预检物理空闲 3205852 KiB、虚拟空闲 5160348 KiB，仍低于 Player 4 GiB/5 GiB 门槛；此前 shader OOM 首败保留。

## 第九轮返修进行中

- 新增受控会话 PlayMode 场景：构造基线、确认与后续决策，包含忙碌播报、重复同步、真实点击、倒计时及 Normal/Off 对照断言。新增真实摸牌位到河槽的 EditMode 参数化采样和 180ms 交还断言。两个测试体均已编译，尚未在 Unity 运行；实际是否通过未知。
- 网格测试目前只断言层的留槽、活动所有权和非空顶点，未完成目标槽完整顶点、颜色、UV、扫光、标记及并发差分比对，因此本轮 B 未完成，不能当作验收证据。PlayMode 也尚需实际运行以确认受控场景、输入与模式对照的有效性。
- Release 构建 0 警告/错误，九类 xUnit 136/136：`build/v3-motion-6-1-r10-dotnet-a.xml`。UI、Table、EditMode.Tests、PlayMode.Tests 顺序 Roslyn 编译均 exit 0：`build/v3-motion-r10-compile-b/`，有警告，不能替代 Unity。
- 最新预检物理空闲 2515820 KiB、虚拟空闲 4404868 KiB，低于 Player 准入。最终 Unity、多局 NOT_YOUR_TURN 与 Windows Player 实机证据均未取得。

## 第十轮返修进行中

- 网格用例现在先保存摸牌前态，后态清除 Drawn；其他河槽用不同 face，指示牌 2 使目标 face 3 扫光，终态河槽含标记。逐帧以目标 UV0 计数，并加入保留源牌时计数为 2 的负例；新增 0ms 禁用字形颜色/UV、179ms 与终态目标字形角位置、扫光 UV1/UV2 断言。
- 受控 PlayMode 在重复同步后检查轨迹仍在，后续决策补独立摸牌及 14 张手牌，保留播报队列、实际终态和动作载荷比较，使用 CleanupApp 后重抛。Unity 尚未执行；新增断言能否通过未知。
- Release 九类 xUnit 136/136，`build/v3-motion-6-1-r11-dotnet-b.xml`；UI、Table、EditMode、PlayMode 独占 Roslyn 顺编 exit 0，`build/v3-motion-r11-compile-d/`，有警告，仅为编译。首个编译尝试因 BusinessPayload.ToArray 不存在失败并保留在 `build/v3-motion-r11-compile-a/`，已改用 payload 等值后编译。
- 仍未完成并发同面实体按槽位网格验证及完整起终侧面/阴影/标记颜色 UV 差分；新增测试尚未运行。最新物理空闲 1992328 KiB，虚拟空闲 4094464 KiB，低于 Player 准入；Unity、多局和 Player 未运行。

## 第十一轮返修进行中

- 动态河牌描边从透明过渡，避免 0ms 额外实色轮廓。起点测试对目标字形四顶点比较 position、color、UV0/1/2；新增跨行同面实体的两个不同起点、不同结束时间按目标位置匹配及同槽负例。此并发测试当前匹配字形左上角，并非四角完整比较；阴影、标记、扫光完整 quad 的静态/动态差分尚未完成。
- PlayMode 对 Normal 和 Off 的同一决策分别固定原观察时点，比较点击前后绝对 deadline、相同绝对时刻的剩余和过期状态。新增/修改的 Unity 测试尚未运行，实际结果未知。
- Release 构建 0 警告/错误，九类 xUnit 136/136：`build/v3-motion-6-1-r12-dotnet-a.xml`。UI、Table、EditMode、PlayMode 以 Bee rsp 顺编 exit 0：`build/v3-motion-r12-compile-a/`，有警告，仅证明编译。
- 最新预检物理空闲 1827892 KiB、虚拟空闲 4146324 KiB，低于 Player 4 GiB/5 GiB 门槛；最终 Unity、多局和 Player 未运行。

## 第十二轮返修进行中

- 并发 EditMode 测试改用共享的完整字形 quad 提取，分别检查 0/50/100/200ms 静态和动态层数量及四角位置、UV 顺序，并包含同槽与第二角损坏负例。单张用例补 179ms 与静态终态四角、扫光四角的 UV1/UV2、颜色和方向翻转负例。所有这些 Unity 测试仅已编译，尚未运行。
- 阴影、侧边和琥珀标记的目标槽网格差分，以及故意缺标记负例仍未实现；因此第 2 项尚未完成，不能宣称网格验收通过。历史 d 版报告标签已修正，当前候选未跑 Unity。
- Release 九类 xUnit 136/136：`build/v3-motion-6-1-r13-dotnet-a.xml`；最终 UI/Table/EditMode/PlayMode Bee rsp 顺编均 exit 0：`build/v3-motion-r13-compile-b/`，有警告，仅证明编译。最新物理空闲 1678864 KiB、虚拟空闲 4162312 KiB，低于 Player 准入；最终 Unity、多局和 Player 未运行。

## 第十三轮返修进行中

- `DrawToRiverSamplesActualDynamicMeshAndReturnsSlot` 新增四顶点组多重集差分：从有无摸牌、起手标记开关、河尾有无及落地标记开关的静态网格隔离阴影、标记和牌河投影边缘，断言对应动态 quad 的位置、RGBA 与 UV；另将无标记动态网格作为负例。测试源码已编译，尚未在 Unity 运行，不代表网格差分断言通过；如果暴露实现问题需保留首败并修复。
- Release 构建 0 警告/错误、九类 xUnit 136/136：`build/v3-motion-6-1-r14-dotnet-a.xml`；UI、Table、EditMode、PlayMode 四程序集的独占 Bee rsp 顺编 exit 0：`build/v3-motion-r14-compile-b/`，有警告，不能代替 Unity 运行。
- 最新只读预检物理空闲 1170656 KiB、虚拟空闲 3525824 KiB，低于 Player 的 4 GiB/5 GiB 准入。此前有 shader OOM；资源未恢复，最终 Unity、多局与 Player 未运行。不能断言只剩资源阻塞：新网格断言和其他 Unity 测试尚未运行，可能暴露代码或夹具问题。
- 资源恢复后在工作树根执行 `powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools/unity/test-v3-phase4.ps1 -RunRoot build/v3-motion-r14-final-<唯一标识> -UnityPath D:/game_dev_tools/unity/Editor/Unity.exe -DotnetPath D:/game_dev_tools/dotnet/dotnet.exe -SkipDotnet -EditModeFilter "Mahjong.Unity.Tests.EditMode.V3TablePhase2EditModeTests;Mahjong.Unity.Tests.EditMode.V3TablePhase4EditModeTests" -PlayModeFilter "Mahjong.Unity.Tests.PlayMode.V3TableIntegrationPlayModeTests;Mahjong.Unity.Tests.PlayMode.RuntimeCheatArmingPlayModeTests;Mahjong.Unity.Tests.PlayMode.TablePlayModeTests" -UnityTimeoutSeconds 1200 -MutexTimeoutSeconds 600 -HeartbeatSeconds 30`。Player 阶段需再使用 `tools/unity/build-g2-local-lite-player.ps1` 指定已核验模型、Python、`build/v3-motion-6-1-deps-20261218/libriichi.pyd` 及同目录源码包、独占 RunRoot，实际真实输入与截图取证仍需执行。

## 最终验收恢复步骤（待资源恢复，命令尚未运行）

在本工作树根目录先确认当前源码哈希与 `build/v3-motion-r14-acceptance-20261218/candidate-sha256.txt` 的代码项一致。下面每个输出目录必须事先不存在；禁止重用旧包或覆盖首败。按 `doc/V3_MOTION_6_1_VALIDATION_CARD_20261218.md` 的锁、心跳、超时执行。

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools/unity/test-v3-phase4.ps1 -RunRoot build/v3-motion-r14-final-unity -UnityPath D:/game_dev_tools/unity/Editor/Unity.exe -DotnetPath D:/game_dev_tools/dotnet/dotnet.exe -SkipDotnet -EditModeFilter 'Mahjong.Unity.Tests.EditMode.V3TablePhase2EditModeTests;Mahjong.Unity.Tests.EditMode.V3TablePhase4EditModeTests' -PlayModeFilter 'Mahjong.Unity.Tests.PlayMode.V3TableIntegrationPlayModeTests;Mahjong.Unity.Tests.PlayMode.RuntimeCheatArmingPlayModeTests;Mahjong.Unity.Tests.PlayMode.TablePlayModeTests' -UnityTimeoutSeconds 1200 -MutexTimeoutSeconds 600 -HeartbeatSeconds 30
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools/unity/build-g2-local-lite-player.ps1 -UnityPath D:/game_dev_tools/unity/Editor/Unity.exe -DotnetPath D:/game_dev_tools/dotnet/dotnet.exe -ModelPath D:/majiang-wt/evaluate-current-student-20261211/build/model.onnx -PythonRuntimePath D:/majiang-wt/mortal-s42-strength-20261209/build/teacher-strength-20261209/python -EncoderPath build/v3-motion-6-1-deps-20261218/libriichi.pyd -EncoderSourceRoot build/v3-motion-6-1-deps-20261218 -RunRoot build/v3-motion-r14-final-player -TimeoutSeconds 1500 -MutexTimeoutSeconds 600 -MutexHeartbeatSeconds 30
```

两个命令均需核对实际退出码、XML 和日志；第二个命令不将独立运行验收记为通过。对构建结果核对包清单、exe 和依赖哈希；仅在前置条件就绪、共享资源允许且该包确为本候选时，使用普通入口启动自己创建的进程（`-smoke-data` 只隔离存档，不启用 smoke 场景）：

```powershell
powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File tools/unity/capture-v3-owned-player.ps1 -PlayerExe build/v3-motion-r14-final-player/player/Mahjong.exe -EvidenceRoot build/r14live -StartCaptureFile build/r14live/start-capture -CaptureSeconds 60 -TotalTimeoutSeconds 180
# 在另一个终端，确认已由本脚本启动的 Player 进入普通单机、准备摸切后触发：
New-Item -ItemType File -Path build/r14live/start-capture
# 如需取消，在另一个终端创建传给 -CancelFile 的文件；默认没有取消文件。
```

取证脚本对 PID、进程路径和窗口归属逐项验证，通过 `PrintWindow` 只读取该自有窗口并记录帧时间；它不会点击、注入牌局或操作其他窗口。脚本语法已检查，但功能尚未实测；需从帧序列和权威确认日志共同定位起点、运动中、落地及后续合法操作，核对图片非空、实际帧间隔、结果和最终牌河，缺少任何一段均不能判通过。若 PrintWindow 不可用或画面黑屏，保留原始失败并采用仅针对自有窗口的可核验方法，不能把测试夹具截图冒称普通 Player。

6.2 接入：在 `TablePresenter` 已接受相同身份、代次、序号的事件/交互结果后，通过 `V3VisualDispatch` 选择事件或合法差异；以实体 ID 和相对座位建立 `V3MotionPlan`，通过 `V3MotionScheduler` 保持有限容量与事件次序，再由 `V3TableView` 的动态层及静态槽隐藏渲染。新增动作需提供获准前后态、槽位和完整样式；缺少公开或私有授权事实时显示终态，不能从播报或对手暗手推断。新决策、重连、权限或布局变化沿现有生命周期收束。

## D-14-01 最终运行验收等待记录

2026-12-18 对当前未提交候选执行资源等待，独占记录根 `build/v3-motion-r14-acceptance-20261218/`。命令创建 21 条采样（起点及每 30 秒一次），`memory-heartbeat.csv` 记录 UTC、经过秒、物理和虚拟空闲 KiB；未持有 Unity 锁。计划睡眠总计 600 秒，CIM 查询及循环开销使最终样本的实际经过时间为 603 秒，超出计划上限约 3 秒，如实记录。物理范围 299788–3208996 KiB，虚拟范围 461376–4371680 KiB；末次 2935716/4215220 KiB，21 次中均未达到 PACKAGE_ONLY 的 4194304/5242880 KiB；其中一次达到单 worker FULL_VALIDATION 的 3145728/3670016 KiB。

更正：4/5 GiB 只适用于该脚本的 PACKAGE_ONLY；上方默认单 worker、非 PackageOnly 的 FULL_VALIDATION 实际门槛是 3/3.5 GiB。21 次样本中第 573 秒一次达到 FULL_VALIDATION 门槛（3208996/4371680 KiB），其余未达到；该瞬时采样不是锁内准入或成功。本次等待期间虚拟空闲始终低于此前隔离基线 shader OOM 时约 4981984 KiB 的检查值，物理峰值亦低于该检查值约 5224420 KiB；没有证据表明既有 OOM 风险恢复，因此本次未启动 Unity。最终状态：共享 DLL 重建/最终 EditMode/PlayMode（含多局诊断）BLOCKED；Player 构建 BLOCKED；独立真实摸切起中落帧及后续操作 NOT_RUN。历史 d 版 `NOT_YOUR_TURN` 仍未归因；不能把旧结果或编译升级为本候选通过。

已核实独立复核 XML `build/review-r14-dbf09908-a27e-48a6-ae06-0dbbcee9efad.xml` SHA-256 为 `704A193380561077D4A3C2DFB458E32D33B700290EF5019E83358645279CE91F`，XML 136/136、零失败和跳过；模型/编码器/源码包均匹配脚本硬编码 SHA。此前 build 内 `capture-owned-window.ps1` 已被带界限的 `tools/unity/capture-v3-owned-player.ps1` 取代；后者正向采集、帧完整性和 Player 仍未实测。

恢复点：资源条件实际恢复后，以本报告上方“最终验收恢复步骤”中独占 Unity 命令重建共享 DLL 并运行 EditMode、PlayMode、多局，保留 XML/退出码和首败；通过后以同一源码身份运行所列 Player 构建命令，再按只采本任务自有窗口的方式完成真实单机摸切三阶段及后续操作。最终源码逐文件身份在 `build/v3-motion-r14-acceptance-20261218/candidate-final-sha256.txt`，文档后的记录本身另有输出清单哈希；包尚不存在，不能给包身份或通过结论。

## 第十五轮复核返修

- D-15-01：已更正恢复命令的模式判定。`build-g2-local-lite-player.ps1` SHA-256 `EDE38F47F4BA4B43F1AAC2D8188A7A412BB36CCC9CC919F5DE487E8D3B5FA675`，PACKAGE_ONLY 为物理/提交 4/5 GiB，默认单 worker FULL_VALIDATION 为 3/3.5 GiB。历史 21 样本中 573 秒的一次达到后者的采样阈值，但未尝试锁内实际准入，不能当作构建成功；原始记录和上轮错误保留。
- 新取证工具 `tools/unity/capture-v3-owned-player.ps1` 限定本工作树 build 内的 Player 与全新证据根，自建 PID、确认窗口归属，使用单调总截止（上限 600 秒）、30 秒心跳、触发文件与取消文件；捕获工作进程有总超时，收尾先正常关闭、必要时仅终止自己的进程，锁在收尾之后释放。不使用 Read-Host；无触发文件到截止即退出。帧为普通运行的窗口采集，不注入演示局；实际 Player 正向功能、黑屏判断和取证完整性尚未验证。
- 语法检查通过；已有目录、PID/程序不匹配、持锁 1 秒超时和取消文件负例各 native exit 1，日志在 `build/r15-negative-20261218/`。首个短超时由于数据路径过长先失败（`timeout.log`），缩短路径后暴露脚本参数/变量命名冲突（`timeout-short.log`），修复后 `timeout-final.log` 为 TOTAL_TIMEOUT、无 CLEANUP_FAIL；原件均保留。正向采集 NOT_RUN。
- 本轮即时只读预检物理/虚拟空闲为 2682860/3747100 KiB，低于默认 FULL_VALIDATION 的物理 3145728 KiB 门槛；另一次路径长度检查同时读取为 2530140/3825612 KiB。未重复 600 秒等待，未启动 Unity 或 Player。D-14-01 仍 BLOCKED：需资源恢复后按本报告命令在锁内重建共享 DLL、运行最终 EditMode/PlayMode 与多局诊断，再构建同源码 Player 并执行真实摸切及后续操作取证。
- 第十五轮最终负例以 `existing-v2.log`、`mismatch-v2.log`、`timeout-v2.log`、`cancel-v2.log` 为准：语法 PASS，四个预期拒绝均 native exit 1；超时与取消无 CLEANUP_FAIL。总截止为 Stopwatch 单调时间，预留清理预算；进程关闭失败的异常处理无法在未启动 Player 时证明，正向及实际异常清理仍为 NOT_RUN。`build/r15-negative-20261218/` 中更早失败记录保留。

## 第十七轮后运行验收与返修（当前状态）

- D-17-01：首败 `build/v3-motion-6-1-review17-73a5ad/` 保留。测试在基线发布后先让新建场景完成一帧初始化，并在任何动画前对可交互牌执行真实 RaycastAll 命中断言；确认、重复同步、新决策与双击之间不插帧。定向 `build/v3-motion-r18-target-a/`：EditMode 16/16、目标 PlayMode 1/1。完整 `build/v3-motion-r18-full-a/`：共享 DLL/插件检查 exit 0，EditMode 26/26、PlayMode 125/125，零跳过；PlayMode XML SHA256 B31525FED404F7CA703CF0C07D311302C3E617D5E0827FFB7406D71D34521307。新决策立即收束、真实双击、两种模式和绝对 deadline 断言实际执行通过。历史 NOT_YOUR_TURN 本轮未重现，仍无旧首败归因。
- 完整运行命令为上方 test-v3-phase4.ps1 命令，将 RunRoot 改为 `build/v3-motion-r18-full-a`。构建命令为上方 build-g2-local-lite-player.ps1 命令，将 RunRoot 改为 `build/v3-motion-r18-player-b`；锁内准入 4764856320/7789461504 字节，最终 PASS_BUILD_ONLY exit 0。构建自身 EditMode 31/31、Lite UI 9/9、组件 PlayMode 5/5、角色 PlayMode 20/20。包清单 SHA256 `45898d9ac51cc26f86afe1930f3ae36673a700d36009d96bec04643cda305480`，Mahjong.exe SHA256 `F083B0E879A9298CDCF9933A8F3B4F2B013E13F7D3E51221FC0D756B79E28807`。
- 新发现打包依赖缺失：`build/v3-motion-r18-player-a/summary.json` 的 PACKAGE_AI_RUNTIME 首败是硬编码 `build/r5licenses4a92` 不存在；此前未到达该阶段所以不可见。已从脚本硬编码 SHA256 为 `10c916164af4db95dd279c97cf510515a885a1886ccee609fc20e989f4bd6bb7` 的 encoder-source.zip 中提取 `toolchain-licenses/` 到该指定目录，未变更门禁；b 版重新完整构建通过，保留 a 首败。
- 新发现取证工具问题：`build/r18livea/runner.log` 与 `build/r18liveb/runner.log` 采集完成却读取子进程空退出码，首个仅加 WaitForExit 的修复未解决；本次首次正向采集才暴露。工具现保留子进程原生句柄并在退出后 WaitForExit；`build/r18livec/runner.log` 记录采集结束、自己启动的 Player 正常退出 0 和 CAPTURED_REQUIRES_REVIEW。脚本 SHA256 `94E7D3FF8D728827FF710C96DA01C6234D49637B366E5289A9B40175AAD3B0ED`。正向帧中仅见局部菜单画面，尚未取得可核验普通摸切，也未证明控件真实可用；此工具通过退出检查不代表取证验收。
- D-14-01 当前剩余 BLOCKER：同版真实单机确认摸切的起点、运动中、落地及后续操作证据 NOT_RUN；不能将测试或采集菜单帧替代。资源不足已非当前归因。恢复时使用同版 `build/v3-motion-r18-player-b/player/Mahjong.exe` 和上方自有窗口脚本，指定新的短 EvidenceRoot、触发文件及有界时间；确认所采画面完整可操作，真实普通入口操作后结合权威确认日志核对逐帧和后续操作。所有示例均不使用测试局。

## 第十八轮后高 DPI 取证与实机尝试

- D-18-03：采集工作线程使用 PMv2 获取物理窗口、客户区和 PrintWindow 位图坐标，finally 恢复原上下文；每帧 CSV 记录窗口及客户区物理位置、大小和窗口 DPI。`build/r19livea/frames.csv` 中窗口 1312×808、客户区 1280×720、240 DPI；`frame-00156.png` 可见完整四边及菜单按钮，未拉伸。脚本 SHA256 `EE24C65F4812769C9358C9F7C012FF0EB2CF0E8E6989337F5DFED03A278F824C`。语法及已存在目录、PID 路径不匹配、取消、持锁短超时负例记录在 `build/r19-neg/`，四项均预期 exit 1，首败保留。
- 新信息：`build/r19liveb/player.log` 普通入口后双击时，outbox 临时文件报路径不存在；该问题首次进入真实命令时暴露，前期菜单截图和构建不能发现。数据根的长路径约束遗漏了 outbox 层级。本次从卷提供的 8.3 短路径取得同一隔离数据目录别名，不迁移或覆盖数据，脚本记录 DATA_PATH；`build/r19livec/` 重试后能确认命令。原失败保留。
- 同版 b 包 `build/r19livec/`：`clicks.csv` 记录仅在本次进程 PID 45040、路径、前台 HWND 和点击处窗口归属核对后送入的坐标。普通入口开始按钮 15:12:30 UTC；独立摸牌六索的两次输入 15:12:52.388/52.560。`frames/frame-00249.png` 为选中摸牌，`frame-00250.png` 显示已提交等待权威确认，`frame-00251.png` 显示操作已确认及行进中的六索，`frame-00252.png` 显示六索落在本家河槽。按 `frames.csv` 时间依次为 52.657、52.775、52.884、52.988 秒；确认信息来自画面，尚未单独解码 outbox 或权威事件日志，故不声称已有独立事件序号对账。
- 后续 `clicks.csv` 15:14:09 点击牌山，`followup/frames/frame-00273.png` 显示牌山面板打开；证明本次实例后续界面输入有效。期间实际发生多次决策超时，没有取得下一次成功提交游戏命令的证据，不能把牌山按钮当作后续弃牌成功。真实摸切三阶段已取得，但下一次游戏命令和独立权威事件序号对账仍待验；D-14-01 暂不关闭。`runner.log` 最终记录自有 Player 正常退出 0；没有操作其他进程。
