# V3 Motion 6.6 长验证任务卡

- 任务：Windows G2 Local Lite 默认 V3 实战 P1→P2 局末、结算、续局及终场；只验收 6.6。执行者本线程；用户禁止转派和驱动审阅。
- 工作树 E:/agent-space/thread_20261219_230542_2ef1/worktree；分支 mesh/task/thread_20261219_230542_2ef1；起点 4cf21db5fe86dd4e03da0b99a62dafcf3d00ec23，为用户明确指定的交付分支提交基线。D:/majiang 当前 chore/cleanup-step1-20261110、70f0ddc0c39cfad00df2cc9f1c0117e0a5d9b9c6，含两个已修改文件及三个未跟踪路径，均不触碰。
- 范围：Local Lite 授权结算交接、V3 局末与结算呈现、续局与终场及相关测试和此卡；排除规则、持久化、旧版、非 Lite、观战行为及其他工作树改动。已验收 6.1–6.5 表现、立直自动摸切和各 AI 独立 4 秒须保留。
- 基线资料：AGENTS.md、玩法与 V5 合同、6.5 验证卡，以及用户指定 D:/majiang/build 中设计资料；旧结果不视作此候选通过。
- 固定矩阵：荣和/自摸/抢杠/岭上、真实多支付、荒牌公开听牌和罚符、途中流局及非终场/终场四风；同批/分批/迟到/重复结算和终场、同分排名、重连、权限/旧回调、提前继续与超时竞态、失败及未决恢复、换庄/连庄和开局一次性；1280×720及宽屏 0/120/280/640ms、30/60帧、减动态、分数和命中。真实普通入口、受控 LocalHost/Unity 证据分别记录。
- 阶段：A 输入与环境短预检；B 核心实现及 .NET 正负例；C Unity EditMode/PlayMode；D 同候选 Release 和独立 Windows Player 普通入口录帧及受控场景；E 冻结身份、证据与未覆盖项。先检查现有 runner 实际参数；前置失败后后续标 NOT_RUN。
- 输出根 build/v3-motion-6-6-20261219，逐次独占目录；不得覆盖历史证据，不提交私有存档、敏感日志或大包。仅管理本任务自有进程。
- Unity 原共享锁由仓库 runner 管理；总等待最多 600 秒，30 秒心跳，Unity 阶段 1200 秒、Player 构建 1500 秒；内存门槛由现有 runner 执行。只正常取消自有进程，不绕锁、不终止他人、不改机器配置。失败保留首败；仅修复原因、输入改变或资源恢复后重试。
- 实际命令、计数、输入/包身份、帧号、失败和恢复点在执行后追加；PASS/FAIL/BLOCKED/NOT_RUN 严格区分，不能将组件证据写成 G2、设备或上线验收。

## 当前检查点（未完成）

- 已做：SettlementPresenter 的 Local Lite 普通结算与非终场四风标题按既有 `_continueAt` 实时显示剩余时间；重复投影维持原截止时间。对应已有 PlayMode 场景增加显示与重复刷新的断言。没有实现本卡其余固定矩阵。
- 首次 `countdown-a` 因启动前发现 Python 命令实际指向 Windows 占位程序，预期源码改动未写入，在自有 runner 等待 Unity 锁阶段主动取消，exit 1；仅 build-shared 和来源核验完成，PlayMode NOT_RUN。原件位于 `build/v3-motion-6-6-20261219/countdown-a`。改用补丁工具完成源码写入后才启动下一次。
- `powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools/unity/test-v3-phase4.ps1 -UnityPath D:/game_dev_tools/unity/Editor/Unity.exe -DotnetPath D:/game_dev_tools/dotnet/dotnet.exe -RunRoot build/v3-motion-6-6-20261219/countdown-b -SkipDotnet -SkipBuildShared -SkipEditMode -PlayModeFilter Mahjong.Unity.Tests.PlayMode.SettlementPlayModeTests -MutexTimeoutSeconds 600 -HeartbeatSeconds 30 -UnityTimeoutSeconds 1200`：exit 0，PlayMode 12/12，跳过 0；XML SHA256 `8B48EC15679D87FCC79D6918EA33A6BB4712DC7BEF29A4F5FFCB0C9964D9896A`。共享 DLL 由 countdown-a 刚重建并经 countdown-b 来源检查；运行结束已恢复基线受跟踪插件，后续 Unity 构建需重新生成和核验。
- 环境：Unity、.NET、模型、Python 运行时和编码器文件路径存在；冷导入期间空闲物理内存实测从约 4.7 GiB 降至约 1.0 GiB。未执行 Player 内存准入，不能推断其可构建。
- 已发现但未修复：结算提取对重复事件追加列表；未知听牌被显示为无人听牌；结算导航提交标记先于异步完成，失败与重试需要按真实结果重新设计。上述结论均待补定向复现与完整修复。
- NOT_RUN：6.6 交接、动画及排名实现；.NET 新增正负例、EditMode、完整 PlayMode、Release 全量、同候选独立 Windows Player、真实小局录帧和受控矩阵。尚无包身份、采样帧或 6.6 验收结论。恢复点为本工作树现有两个源码/测试修改与本卡，HEAD 不变；先完成结算事件和权限/生命周期模型，再补测试和冻结候选。

## 首轮返修当前状态（未完成）

- D-1-01 部分修复：同一授权投影内完全相同的事件信封不再重复展开，支付信封内部保留全部支付；空听牌列表无存在性标志时不再声称无人听牌。复核探针 `D:/game_dev_tools/dotnet/dotnet.exe run --project $env:TEMP/mesh-2ef1-r1-settlement-review/Probe.csproj -c Release -p:NuGetAudit=false` exit 0，单次、重复、错会话三个断言通过。尚未覆盖所有事件身份冲突、分批和权威荒牌场景，因此不标关闭。
- D-1-04 部分修复：终场已确认时关闭准备窗口并废止旧回调；旧终场前投影不能撤销已确认终态。新增 PlayMode 测试模拟终场晚到及旧回调。身份/权限变化、换庄、排名动画、未决对账仍未完成，不标关闭。
- D-1-02、D-1-03 未修复；D-1-05 未完成。未构建 Windows Player，未录制实局，不能作为 6.6 交付。
- U 首败 `fix-r1-a` exit 1：干净树缺少三个自执行测试 DLL，日志 `TileMarkLocationProjectionTests.log.err` 和 `LocalTileMarkLocationTests.log.err` 为文件不存在；前三个无摘要项不计通过。显式 Release 构建 TableRuntime、LocalHost、TableModel 测试项目后改变输入，才重跑。
- `fix-r1-b`：五组 .NET 152/573/182/276/287 全通过，EditMode 9/9；PlayMode 12/13，新增终场用例失败。XML SHA256 `76BE78D053C41F4E57C95F7F78A3B300260A90854367236584F4604570D70413`。原因是 SessionViewState 克隆输入快照，测试修改原快照未注入终场；改为构造新的终场状态并补终态单调保护后重跑。
- `fix-r1-c` 使用用户给定 U 命令，RunRoot 改为 `build/v3-motion-6-6-20261219/fix-r1-c`；exit 0，.NET 五组 152/573/182/276/287，EditMode 9/9，PlayMode 13/13，均零跳过。EditMode XML SHA256 `5A8688A814D77F22C3D61002BF91347AEAAB701D3B732AEA49C0A8E17238A9DC`，PlayMode `33049B66C6B6DFE58D9541FB5491434E37F5CAD35BF04381DF812932A3599E7F`。这只是定向组件证据。
- 全量 .NET 直接执行 XML 独立结果：`r1-dotnet-a` 的 TableRuntime 573/573、LocalHost 276/276、TableModel 287/287，exit 0、零跳过。受跟踪共享插件为初始干净基线的构建副产物，测试后已恢复；继续时须重新生成并核验。

## 第二轮返修当前状态（未完成）

- D-1-01 部分：授权快照内同一非零事件序号出现冲突时拒绝提取该局结算，保留每个合法信封中的多笔支付；新增 EditMode 断言。用户提供的 `mesh-2ef1-r2-settlement-review/Probe.csproj` 以 `D:/game_dev_tools/dotnet/dotnet.exe run --project <该路径> -c Release -p:NuGetAudit=false` 运行 exit 0，四项通过。跨批次及完整权限/真实荒牌矩阵未完成。
- D-1-02 部分：Router 对记录异常检查当前同一对局快照的局记录；未确认则封住该局的盲目重放，场景加载成功后才标记打开。TablePresenter 的自动标记及失败后完整恢复、故障注入、旧权限回调仍未解决，不标关闭。
- D-1-04 部分：切换局或绑定时废止旧准备窗口及回调，异步续局返回前核查界面代次；新增 PlayMode 新局抢占用例。重连倒计时、全部失权、换庄、排名及对账矩阵未完成，不标关闭。
- D-1-03 结算视觉与 D-1-05 Player 实录均未完成；无 Player 包身份和帧数据，不能交付或验收 6.6。
- 定向 U：`powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools/unity/test-v3-phase4.ps1 -UnityPath D:/game_dev_tools/unity/Editor/Unity.exe -DotnetPath D:/game_dev_tools/dotnet/dotnet.exe -RunRoot build/v3-motion-6-6-20261219/fix-r2-a -EditModeFilter Mahjong.Unity.Tests.EditMode.SettlementDisplayTests -PlayModeFilter Mahjong.Unity.Tests.PlayMode.SettlementPlayModeTests -MutexTimeoutSeconds 600 -HeartbeatSeconds 30 -UnityTimeoutSeconds 1200` exit 0；.NET 五组 152/573/182/276/287，EditMode 10/10，PlayMode 14/14，零跳过。XML SHA256 分别 `BF20D2E8AC1CBB8B9E19E19C987C9E6890B01E83883E0E6A034D4A28977FE031`、`BF9209271CC50D857159BD4E5F8FE4FAF568930BA7CF85AE0AD18D5167B4E202`。未针对 Router 故障注入，本结果不能证明 D-1-02 关闭。生成的受跟踪共享插件已恢复基线；继续验证须重新生成。

## 第三轮当前状态（未完成）

- D-1-03 部分实现：V3 桌实际显示的四席分数按会话/房间/局/权限范围/代次一次性交给结算页，280–640ms 采样至权威终分并持续显示净差；缺起点、减少动态或关闭动态直显终值，立即续局收束。新增 PlayMode 起点、中间、终值及重复刷新断言。未完成 P1 字效尾部与 P2 面板、支付入场、庄位/本人/供托视觉、双分辨率和真实帧率验证。
- D-1-01 部分：授权会话与局内跨批合并事件，同序号冲突停止展示，直到新基线；新增双顺序 PlayMode。用户探针 exit 0，但其中直接调用的无状态 ExtractRound 仍按单次输入工作，跨批合并发生在 Presenter。真实荒牌及所有权限乱序尚未验证。
- D-1-02 部分：当记录未决而后续权威快照出现该局记录时，Table 调用 Router 对账并继续加载；场景加载失败可通过已有结算入口再次请求。记录前失败、持久化后异常和加载失败的受控故障注入尚未执行，不能判关闭。
- D-1-04 部分：同局连接代次变化保留截止时间，范围/账号不一致重置；缺失或冲突结算使旧准备回调失效；终场原因与首名标记读取权威整场信息。换庄/连庄、全部失权、排名移行与末局迟到矩阵尚未完成。
- U `fix-r3-b`：命令同上节 U，RunRoot 替换为 `build/v3-motion-6-6-20261219/fix-r3-b`；exit 0，五组 .NET 152/573/182/276/287，EditMode 10/10，PlayMode 16/16，零跳过。XML SHA256 分别 `7A31D94B9CDF85ADAB1E88CEAF4C064F70E73D3E41D0F60ABF3761D2916D3C0D`、`AEF63400B772737A23CE1B423F492E5158E21D93FEB71359BDF79B3C1A07B792`。这些组件结果不替代 D-1-05；同版独立 Player、完整实战局末录帧、稀有分支 LocalHost 及采样均 NOT_RUN。构建生成的受跟踪插件已恢复，后续须重新生成并核验。

## 第四轮当前状态（未完成）

- D-1-01 部分：增加 Owner/Binding/Connection 代次和接受顺序围栏、跨局事件序号回退拒绝、撤权清理、同局重连保留截止时间，桥接分数增加三个代次检查；新增旧局、旧控制、撤权/重连负例。权限/恢复组合仍未穷尽，不判关闭。
- D-1-02 部分：LocalHost 在未终局且尚未记录时保留原 `InvalidOperationException` 类型并附提交前拒绝标志；Router 在状态版本推进后重试该明确拒绝，未知结果仍查账。真实 LocalHost `r4-dotnet-c` 执行 `LocalMatchChannelProgressionTests` exit 0、4/4、零跳过，XML SHA256 `2EF81F386441B0A1ACA6BDAA9B6C9305E937976DB2BAD70E90C53455BDF8D808`。落盘后异常、延迟确认、场景加载故障注入尚未完成。
- D-1-03 部分：真实 `RoundSettlementPanel` 增加一次性入场及支付淡入，基于已有分数桥和动态模式；行文本标示获准的赢家、支付方、本人、庄及公开本场/供托。面板首败 `fix-r4-b` PlayMode 101/102（XML SHA256 `05F99E3B8246C0E26C47E1293E9A10A431CCD86EBB644FBEBF540E1FDE8522F9`），原因是 Unity 对象假空值与 `??` 不一致；改用显式 Unity 空值判断后 `fix-r4-h` 102/102。实战 P1 尾部、两种分辨率/帧率采样和真实 Player 尚未验证。
- D-1-04 部分：四风原因晚于分数到达时从原开始时刻收敛到 1.5 秒；终场固定分数并按权威排名插值移行、首位标色，追加同分和重连用例。换庄/连庄与 6.5 全链未验证，未决续局自动对账仍不完整。
- 首败保留：`r4-dotnet-a` 的早期拒绝用例因测试尚未打开通道失败；补真实会话后 `r4-dotnet-b` 1/1。`fix-r4-c` LocalHost 276/277，原因是异常子类破坏既有精确类型断言；原 TestResults 复制至 `fix-r4-c/logs/LocalHost-TestResults.log`，SHA256 `9BF3994C5C6F6E590466293D51A1AB3A3560062DDFC997431B24CDD2B6237FDC`，恢复原异常类型后通过。`fix-r4-g` 因执行中误修改源码而主动取消，结果不用于候选；保留原日志。
- 现候选 U `fix-r4-l`：命令为上节 U，RunRoot 替换为 `build/v3-motion-6-6-20261219/fix-r4-l`，PlayModeFilter 为 `Mahjong.Unity.Tests.PlayMode.SettlementPlayModeTests;Mahjong.Unity.Tests.PlayMode.V3TableIntegrationPlayModeTests`；五组 .NET 152/573/182/277/287、EditMode 10/10 通过，PlayMode **104/105，exit 2**。失败为真实多局动作回执 `STALE_STATE_VERSION`，原用例未观察到所需的更新版本而失败；原因尚未定位，不把它当通过或对同输入盲目重试。PlayMode XML SHA256 `A0FFF265886D29B7F50F6CBA61D772F04E35EA1AF053306E8191D0291DC5C90D`，EditMode `60A53D2CA95DD22E48BAA1994B7E59CCBC06DC4CA140D40D4AEE33F5AFA79275`。原日志可能含请求标识，保留在忽略的 build 目录，不提交。
- D-1-05 未完成：Player 构建及普通入口实局录帧、双分辨率/帧率采样和完整故障矩阵均 NOT_RUN。当前不因局部组件通过而宣称 6.6 合格；应先定位上述真实多局失败并补完未覆盖分支，再冻结候选和按资源门槛进入 Player 阶段。受跟踪构建插件已恢复，续做时须重建并核验。

## 第五轮实测记录（仍未完成，不构成 6.6 验收）

- 当前 HEAD `4cf21db5fe86dd4e03da0b99a62dafcf3d00ec23`；仅当前隔离工作树。修复同局在途刷新错误失效 continuation epoch；在途状态禁止重复提交，明确未启动才允许恢复，未知结果先按会话、房间、scope、账号及 owner/binding/connection epoch 对账。新增成功、拒绝、异常及未知后查账的 PlayMode 测试；真实 Router 故障注入矩阵仍缺。
- 真实 LocalHost 多局 PASS 诊断：先等待最多 2 秒的权威版本推进，只有相同会话/房间/局/身份代次、同一未过期决策、PASS 仍合法且无待决时才创建新请求；拒绝不记成功。`fix-r5-target-d` exit 0，五组 .NET 152/573/182/277/287、EditMode 10/10、PlayMode 4/4，0 跳过；`logs/PlayMode-graphics.log` 的脱敏 `[V3_PASS_ORDER]` 显示回执时版本 27、1ms 后接受版本 28（另有 2ms），并验证了相同决策与合法 PASS。不能用此推断所有竞态均已关闭。
- 曾误在 `fix-r5-target-c` 运行期间修改源码，又启动 `fix-r5-full-a`；发现后均取消，两批不可用于通过证明。之后冻结源码。`fix-r5-full-b` exit 0、EditMode 10/10、PlayMode 119/119，随后因 Player 发现旧版兼容性问题而修复，故它属于修复前候选。
- Player 首败 `r5-player-a`：正常构建脚本 exit 1，基础 EditMode 31/31，Lite 字体入口 15/16；`editmode-lite-font.xml` SHA256 `3E7A4817068E34723B0B055BF7D769E78D4B17B9FE6F9C5C9818F486632E910E`。失败为旧版 Lite 入口无整场状态时被新增结算就绪门槛误拦；限定该门槛用于整场导航后，`fix-r5-regression-a` 原失败夹具与相关回归通过，exit 0，.NET 152/573/182/277/287、EditMode 26/26、PlayMode 119/119，均零失败零跳过。XML SHA256 EditMode `33F2C27642B2554D1581BE5F1FA3DEBA29D1986DA2C3B779E5B773D69448BA41`；PlayMode `B7EF775F4E439C2C3D063177510521BD96961511EFB68A0C8A7D2749788549C6`。
- `r5-player-b` Unity Player 编译成功但因 `build/r5licenses4a92` 不存在而在 PACKAGE_AI_RUNTIME exit 1；原 summary SHA256 `21E194187D7049792ECBDB1A5D5568B5EE1243AA6B7732C74F87D6A99E42A320`。从脚本已校验的源码归档（SHA256 `10C916164AF4DB95DD279C97CF510515A885A1886CCEE609FC20E989F4BD6BB7`）提取原有七份工具链许可至本树后，使用相同参数、新 RunRoot `r5-player-c` 完整重跑，exit 0、`PASS_BUILD_ONLY`；EditMode 31/31、Lite UI 16/16、动作 PlayMode 8/8、角色 PlayMode 20/20。包 manifest SHA256 `283BE63A1493FBFCF4F0D5C64566C8E07F38386AAF7BE57FEAC4285F0E3B2C69`，`player/Mahjong.exe` SHA256 `F083B0E879A9298CDCF9933A8F3B4F2B013E13F7D3E51221FC0D756B79E28807`，模型 `9F97E0EF68346FFA147ED3F6B6FA22675E4A503D5F6C1C5D6E4B66630FFE41B0`，编码器 `3267CC2FC76B4B6ADEC3B3802905F17656B73BCEC5E9717DF182EE76B0EAC076`。构建命令为 `tools/unity/build-g2-local-lite-player.ps1`，Unity/Dotnet 和模型/编码器身份如上，`-RunRoot build/v3-motion-6-6-20261219/r5-player-c -TimeoutSeconds 1500 -MutexTimeoutSeconds 600 -MutexHeartbeatSeconds 30`；未用 PackageOnly。锁及内存准入由脚本执行。
- `build/r5cap1`：普通入口首次尝试，通过托管按钮后画面持续显示控制权变更确认、牌山 66；日志最后停在 AI 推理而无该动作完成记录，根因未确认。60 秒帧时间 CSV SHA256 `EE01875FA952FD6D254623B48EC6C89BF7BB582687BB7261780546C823875DE4`；自有 Player 正常退出 0。该观察此前组件测试没有同样的真实托管输入，不能认定是结算缺陷或宣称已修复。
- `build/r5cap2`：相同包，新的隔离数据、普通菜单、不使用托管，真实荒牌流局和自动续局；`frames/frame-00480.png` elapsed 45864ms 已显示公开听牌、结算和 4.8 秒剩余，SHA256 `6044CE662ADF5630832E5A75D350B12D857857D6B6687290A44A3D4B6034F4C4`；`frame-00519.png` elapsed 48374ms、倒计时 2.3 秒，SHA256 `8FEB463B536A99B7B4E101B34A396FE6B55416E90E3FBB55485388708B244242`；`frame-00697.png` elapsed 60009ms 显示续局准备，SHA256 `D8DCB892A2E455629592167925837D37B3A97895DDDCBEBF40415AA25C41D727`。`next/frames/frame-00135.png` 显示下一局固定本人视角、换庄和本人 23500 点，SHA256 `521B1518030844A614EA3067CE97B4BB3D711B2BE0E7BE94B12565B2ED8061A2`；第二段采样晚开始约 29 秒，不能证明首个操作命中。CSV SHA256 分别 `6CE01BBCBBBD93A6D743366454323E7E94F10B346658E32D0B832243F4E317F8`、`711FBD3DA9B6F1261D5DAB70F3726A46F74BD36F03E8B68F7A824368228985C2`。采样不是 30/60 fps；原帧、日志和隔离数据仅保留于忽略的 build，不提交。自有 Player exit 0。
- D-1-03 新实机发现：清晰的首个结算帧已是终分，未显示持续净差，不能证明分数桥及 P1 尾部衔接；待以真实入口追踪受权分数桥、修复并重新冻结完整候选。D-1-01 的权限/荒牌交错、D-1-02 真实持久化/加载故障注入、D-1-04 连庄与终场/首击矩阵、D-1-05 宽屏 0/120/280/640ms、30/60 帧和减动态仍未完成。不得据此判定 6.6 已通过。
- D-1-04 新实机观察（此前无本候选真实跨局帧，故无法由组件测试发现）：上一局桌面 `r5cap2/frames/frame-00460.png` 显示“南一局”，结算 `frame-00480.png` 的下一局标题显示“东2局”，而续局 `r5cap2/next/frames/frame-00135.png` 显示“南二局”。三处风局标签不一致，须核对权威投影与映射后统一；不能单凭画面确定哪一处为真。此前称“换庄和本人 23500 点”仅指屏幕观察，不等于权威正确性或换庄矩阵通过。

## 第六轮进行中（未验收）

- `fix-r6-a` 首败已封存：.NET 152/573/182/277/287、EditMode 36/36，PlayMode 119/120，exit 2、无跳过；XML SHA256 `BFEE4466D8663AAB8619C07B5318C5928A28DB83F59B727C02608116C85F152B`。唯一失败是真实 Local Lite 桌面测试此前直接用通用零基 mapper 推导预期为“南一局”，而权威初始风值为 1；改为断言权威值 1、局号 0 和“东一局”，未改变原通用 Phase1 合同。新重复初始化测试在此批次通过；需使用新目录重新验证修正后的完整候选。
- 第六轮当前候选：`SettlementPresenter.Initialize` 对相同导航/会话/模式的重复调用保持已消费分数起点和原截止，真正换会话仍重置。`LiteMatch_DuplicateSceneInitializationPreservesScoresAndDeadline` 在 `fix-r6-c` 实际通过，含 24000→25500、+1500、截止不变和换会话不继承起点；不能替代实机交接。
- `TablePresenter.SyncV3TableState` 对 Local Lite 权威风 1..4 单独适配到 V3 零基，原共享 mapper 和座风合同不变；新增四风及非法值测试，真实 LocalHost 初始桌面测试直接断言东一局。`r6cap1/peek1/frames/frame-00006.png` 为修复前一候选的普通入口画面，显示东一局，SHA256 `65FF384FB885AF7B87BAF011B7333CAA7F737CA7468D9DCD63FE2FAA01FDEC87`；它不证明最终候选的局末或跨局。
- AppRouter 对已记录但场景加载失败增加按相同 SessionCoordinator/对局核对的延迟重试，并以导航代次阻止迟到结果；仅在已发现对应记录时重试加载，不重放记账。真实场景加载失败、持久化后异常和延迟确认的故障注入尚未运行，不能将普通回归标为此项通过。
- `fix-r6-c`：命令为第六轮 U，`-RunRoot build/v3-motion-6-6-20261219/fix-r6-c`，EditModeFilter `Mahjong.Unity.Tests.EditMode.LocalLiteFontFallbackTests;Mahjong.Unity.Tests.EditMode.SettlementDisplayTests;Mahjong.Unity.Tests.EditMode.V3TablePhase1EditModeTests;Mahjong.Unity.Tests.EditMode.LocalHostCompositionTests`，PlayModeFilter `Mahjong.Unity.Tests.PlayMode.SettlementPlayModeTests;Mahjong.Unity.Tests.PlayMode.V3TableIntegrationPlayModeTests;Mahjong.Unity.Tests.PlayMode.LocalHostCompositionPlayModeTests`，其余 Unity/Dotnet/锁参数与原 U 相同。exit 0，五组 .NET 152/573/182/277/287，EditMode 63/63，PlayMode 120/120，零跳过。EditMode XML SHA256 `976F2ADA48C7BBAB20DD837DBFAB4DFA0C3636E24EFFB085C7ADD8B3809F4AAB`；PlayMode XML `FC831A4C81B6DD93E1FFA5230C4EE79E6DDA8ED23FF0D1B99CA2B212CA8D5839`。新增重复绑定、真实初始桌面及原多局用例均在 XML 标记 Passed。该批曾按共享锁等待约 180 秒后正常取得；未绕锁。
- 最终候选 `r6-player-b` 执行 `tools/unity/build-g2-local-lite-player.ps1`，参数与 `r5-player-c` 相同，RunRoot 换为 `build/v3-motion-6-6-20261219/r6-player-b`；exit 0，PASS_BUILD_ONLY，基础 EditMode 31、Lite UI 16、动作 PlayMode 8、角色 PlayMode 20 均通过。manifest SHA256 `860382E0724D9219F1C796503D006B95291995C8700562EBBC97448F5311AD16`，source diff 快照 `r6-candidate-source.diff` SHA256 `7F6EE76C5F6EE32D464DD48F2E315AF937145ECA31CE6EF9BE0E0CEDCC2E0CC8`。Unity 宿主 EXE 与旧包同哈希，必须以 manifest 和内容识别包。
- 实机资源实测：`r6cap1` 于 18:23:33 UTC 启动自有 Player（PID 24820）并进入东一局；随后前台为另一工作树 `thread_20261219_202543_c6db` 的 6.5 Player（PID 35672），本机画面显示本局失焦暂停。为避免抢前台和占用共享锁，于 18:25:17 UTC 正常关闭自有进程，捕获脚本记录 `PLAYER_EXITED_BEFORE_CAPTURE`，exit 1；未向其他进程发送输入或关闭。18:42 UTC 复查 PID 35672 仍在，前台为 Chrome。待其他交互任务空闲后，从 `r6-player-b/player/Mahjong.exe`、新独占数据根和新输出目录重走普通入口并保持连续录帧至下一局首次操作，验证分数桥、局风和点击；原题双分辨率、30/60 fps、减动态及受控稀有矩阵仍 NOT_RUN。

## 第七轮在执行

- 先核对并修复 Router 的版本门槛：拒绝返回时使用记录请求发起前的已观察版本，避免等待期间的唯一版本推进被吞掉；正在新增真实 LocalHost + Router 的落盘后异常与首次加载失败注入，需保留首败并实际断言调用数和后续局。Editor 专用边界包装仅用于受控测试，Player 不包含这些测试注入字段。
- `fix-r7-target-a` 在共享构建阶段被会话中断，无结论；`fix-r7-target-b/c/d/e` 为独占新目录。`fix-r7-target-e` 定向 .NET 152/573/182/277/287、EditMode 10/10、PlayMode 3/3，exit 0，PlayMode XML SHA256 `792B6F2FFA0861659F9EBFBB31B68E5419FAB282019344B3FD656A99DDA7E1A0`。真实 LocalHost+Router 测试注入请求期间版本推进、明确拒绝、持久化成功后迟到异常、首次加载失败和等待时离开；另有构造的荒牌支付/冲突/撤权/切桌组合，不能称为真实荒牌投影。
- `fix-r7-full-a` 首败已封存：LocalHost 269/277、8 失败、0 跳过，原日志 SHA256 `F59675326DB192174C50E4A7705FCA6A5543E3951AA6F001CDEDC9FBDD696552`，具体 TestResults 复制原件 SHA256 `2B720713C87C73B91FD3E95A9F185AA83D32CC4E2BFE4DD260D868AE8DFDBB0B`；8 项均 LocalMortalWorker 子进程早期 EOF。随后明确指定 `D:/game_dev_tools/dotnet/dotnet.exe` 直接运行同一 `LocalMortalWorkerTests` 类 9/9、exit 0，不能仅凭此断言根因。下一批显式设置 `DOTNET_HOST_PATH` 改变诊断输入，保留首败并继续核查。
- `fix-r7-full-a` 的 8 项 LocalMortalWorker EOF 首败按上条封存；`fix-r7-full-b` 设置 `DOTNET_HOST_PATH=D:/game_dev_tools/dotnet/dotnet.exe` 后执行原 U（其余过滤器与 `fix-r6-c` 相同），exit 0，.NET 152/573/182/277/287，EditMode 63/63，PlayMode 123/123，零跳过。EditMode XML SHA256 `0DBD2F623298B0694767D1D1003A38694CF5793008234B3C2E216954875E05C3`，PlayMode XML `DB9B8491A08B2FD38A4AA5203B42552DF6883E12927F403E007223A95526339B`。测试日志 `[R7_ROUTER_FAULT]` 为 recordAttempts=5、committed=4、loadAttempts=5、uniqueRounds=4；受控提前拒绝发生在真实记录之前，第一次真实记录落盘后延迟异常，首次加载失败后真实加载成功。另一真实 Router 测试在加载重试期间返回菜单，断言无旧加载/重复记录。直接验证会话替换与存储迟到确认的其他排列仍未穷尽。
- `[R7_LOCAL_SETTLEMENT]` 在真实多局中只观察到 Tsumo、Ron，未观察到 Draw；真实荒牌支付与权限交错尚无证据，构造投影用例不得冒充真实 Host。合批/冲突/失权/重授权/换桌受控组合由 `LiteMatch_DrawPaymentsConflictReauthorizationAndTableSwitchAreIsolated` 执行，另复用 `LiteMatch_RevocationFencesOldCallbackAndReconnectKeepsDeadline`、`LiteMatch_DuplicateSceneInitializationPreservesScoresAndDeadline`。

## 第七轮后续证据（仍未验收）

- 新增真实 LocalHost 荒牌投影及 Presenter 权限组合：`ExhaustiveDrawFromRealHostPublishesAuthorizedTenpaiAndScores` 的 `r7-real-draw-d.xml` 1/1，SHA256 `DA900DD0009DF984A088BC04C31AC009D12A7F89865B5B6DB7DC797EF8629291`；Unity `LiteMatch_RealHostDrawProjectionSurvivesAuthorityConflictAndRevocation` 在 `fix-r7-full-c` 实际通过，日志显示四席总分 100000、三家听牌。注入局面为受控输入，非普通入口实机。
- `fix-r7-full-c` 原 U exit 0，.NET 152/573/182/278/287，EditMode 63/63、PlayMode 124/124、零跳过。EditMode XML SHA256 `3E228B9BACFDABE30D6C1CDE989B52FAB0C12374A8D777F01D5F080989B2226D`，PlayMode `FDF78920748BF5EA096064783D4881F9146CFFDF4FC9F399D3739A866E9F56E0`。
- `fix-r7-samples-b` 定向命令使用同一 U 脚本、独占 RunRoot 和结算夹具过滤器；exit 0，.NET 152/573/182/278/287，EditMode 10/10、PlayMode 2/2、零跳过。PlayMode XML SHA256 `F73A38263D541BC8562468EA20B166929B70B1FBBF599505DFC52E84A6DCC93A`。受控截图覆盖 1280×720、1600×600 与 0/120/280/460/640ms；30/60 是目标帧率，未测得实际帧率，也不证明 Player 点击命中。
- `r7-player-a` 构建 exit 0、PASS_BUILD_ONLY，manifest SHA256 `D44484E59C1EABA738062A12201B7AF7B426323C0EE9A281A3C018A2390FACC4`。`build/r7cap2` 的自有进程普通菜单及开局准备仅有短采样，采集触发前进程已退出，原因未确认，无连续局末或首击证据。runner.log SHA256 `D655A1C4B72D18EA7B5CD0C506805D4248820C570F8866B8AFC7D8930C872A69`；不可算实机通过。
- 新增视觉夹具后的完整 `fix-r7-full-d` 沿用上列 U 过滤器，exit 0；.NET 152/573/182/278/287，EditMode 63/63，PlayMode 125/125，零跳过。XML SHA256 分别 `949E160A756A01DCE73AEBE4D66B6DB0CC440ACD0FEABA94D5F8F04175DD00C6`、`44ADF59990EC7AFAD8AF07E60D392610667065D6A407DE971FE50E6D1BE86EA6`。不替代实机连续录制及实际帧率和命中证据。

## 第八轮核对（未完成）

- D-1-01/02 按第八轮复核结论关闭。D-1-03 仍待核实最终页面：`LocalSnapshotFacts` 的和牌事实生成读取同局 `RoundSettlementCalculation`，仅复制役、番符、分数和终分；该计算对象另有 `Payments`，但尚未核实是否能经授权协议准确映射。不可将 `TotalDeltas` 当作支付明细或推断支付方。
- `LiteMatch_ControlledSettlementSamplesAtBothViewportsAndFrameTargets` 在加载场景后才初始化 Lite 上下文；原截图未证明续局控件或有限截止，原有时间采样和目标帧率不能作为自然帧率与命中证据。须修正夹具并验证。
- `r7cap2` 日志最后仅到 180 秒心跳，无法证明 Player 退出原因；此前“进程在触发前退出”仅为事后未找到 PID 的观察，不构成退出码证据。连续录制、局末、首操作和实际帧率仍未完成。

## 第九轮进行中（未验收）

- D-1-03 的 Host 只读入口和摘要传递已开始实现：仅在终局与结算计算的局号均匹配时复制结算阶段四席 delta、赢家和来源；页面在缺少事件支付时使用该摘要标记付款方，整局变化另行标识。该候选尚未运行 Unity 编译、真实付款测试或权限负例，不能称为修复完成；供托单列及重连恢复仍需验证。
- `D:/game_dev_tools/dotnet/dotnet.exe build dotnet/tests/Mahjong.LocalHost.Tests/Mahjong.LocalHost.Tests.csproj -c Release --no-restore` exit 0，0 警告、0 错误；这只是构建，不是测试。先前第九轮冻结首败保留在 `build/v3-motion-6-6-20261219/review-r9-tsumo/test.xml`。
- 自然帧率、有限倒计时和真实命中夹具、同候选完整 U、新 Player 与连续实录均未完成。不能使用旧包或旧截图判定本候选通过。

## 第十轮进行中（未验收）

- 整场协调器在成功保存局记录后按局缓存本次和牌结算分差，Factory 查询该缓存；开新局时清除。此缓存不改变持久化格式，进程恢复后的可用性、真实付款页面、错局和供托仍未验证。
- `fix-r10-a` 执行定向 U：五组 .NET 152/573/182/278/287、EditMode 10/10、PlayMode 1/1，exit 0、零跳过；PlayMode XML SHA256 `99575CA547DF9ED2E4D8276634E9B3B6A02FE92CA13A94104A76AC04C826AC27`。有限 deadline 断言执行，但尚未验证真实按钮命中、自然帧率及竞态。该批结束后又加入开新局清理缓存，故不是当前最终候选的完整验证；后续 Release 编译 exit 0、零警告错误，仅为构建。
- 真实荣和/自摸整场与 Router 页面断言、供托单列、完整 U、同版 Player 和普通入口连续实录均未完成。

## 第十一轮进行中（未验收）

- 同一协调器的终局通道永久关闭时保留已核对局号的权威结算计算，恢复同局后记账成功才发布摘要；未增加持久化，冷进程恢复仍应降级。迁入 `LocalMatchChannelProgressionTests.RealRecordedPayment` 四个真实整场案例，正常及重连的荣和／自摸均通过：`D:/game_dev_tools/dotnet/dotnet.exe dotnet/tests/Mahjong.LocalHost.Tests/bin/Release/net8.0/Mahjong.LocalHost.Tests.dll -method Mahjong.LocalHost.Tests.LocalMatchChannelProgressionTests.RealRecordedPayment -result-xml build/v3-motion-6-6-20261219/r11-recorded-a.xml` exit 0、4/4、零跳过，XML SHA256 `5247E5C52143F85A0AA67EDC8EBE0959DECD51A3815454A51C96BE28EF173A4E`。
- 真实 Router 到 Presenter 的付款与供托断言、自然帧率和真实点击、同候选 Player 与连续实录未完成；四例不代表这些项目通过。
- `fix-r11-a` 使用第六轮全过滤器 U，exit 0：.NET 152/573/182/282/287，EditMode 63/63、PlayMode 125/125，零跳过。XML SHA256 为 `E7211B33CCF84CF5A45084D0C05EDD562FCDD4CA3528BE62B083ED555406FEF1` 和 `69886430B263053B05AF435EDA5E36A026A0AA021666C885571CE2141D3BFA85`。仍不证明普通入口实录及未覆盖项目。
- 新包 `r11-player-a` 构建 exit 0、PASS_BUILD_ONLY，manifest SHA256 `51B03E0595F0527D58DCE8CB95F61B0DC5341CA50ADE2936436ADB0EF1C44779`。`build/r11-capture.ps1` 为采集脚本副本，只改采集时长上限及工作树相对路径，SHA256 `9DCE6ED898583378921F5822209F0AE61D8323B5AFBBFA03CABEE17502D96037`；`build/r11cap1` 从启动即采集，自有 PID 56272，首次菜单输入因前台为 Chrome PID 23096 被拒绝，没有发出输入。录制及局末证据尚未完成。
- `r11cap1` 等待约 260 秒后为释放锁关闭自有 Player，采集子进程报 `WINDOW_CHANGED`，runner exit 1；没有实局。runner.log SHA256 `ACF4DC6EC34148B89DB02B77F7769B445C961CC310DC085E3DCEDFC7CFB59A98`，frames.csv SHA256 `9E6A664AFFDD854E50C86173E8C8974D660E0C86111B0E3710F741C2F889647B`，最后一帧 `frame-02545.png` elapsed 257743ms。没有关闭或操控其他进程。

## 第十二轮进行中（未验收）

- 同局重复关闭时仅用局号匹配的非空计算替换缓存。`RealRecordedPayment` 已扩为荣和/自摸各 0、1、2 次恢复；`r12-recorded-b.xml` 6/6、exit 0、无跳过，SHA256 `A0248A1D25189CF788AA7186FD9C867AF207B11F556254DC8344A05BCF2B06A1`。当前生产还新增供托和整局净变化展示；固定金额 Presenter 测试与真实 Router 页面断言尚待 Unity 执行。
- `fix-r12-b` 保留首败：.NET 152/573/182/284/287、EditMode 10/10、PlayMode 29/30，PlayMode XML SHA256 `F2917A216DCE5B8C464EF351C84ECD3F5F6FA2D6E01CDBB5F3ECE36A2F81E563`，原因是测试窗口固定 640 宽，不能由 `Screen.SetResolution` 强行变为 1280。自然帧时间已记录在日志，不能算双视口点击通过。后续改成指定尺寸的渲染目标及 EventSystem 命中，尚未得到完整结果。
- `fix-r12-c` 在 PlayMode 阶段被会话中断，没有最终 XML 或 exit 结论；该时尝试读取日志出现 OutOfMemoryException，故保留为未完成，不能计作测试通过。资源许可后以新目录和当前输入继续。
- 后续加入结果 ID、版本、指纹冲突时拒绝复用，以及固定荣和/自摸支付和供托页面负例；这些新增输入尚未运行。`fix-r12-b` 中自然帧时间戳测得 30 目标平均间隔 32.915ms、60 目标平均 16.347ms，仅是失败批次的受控 Editor 样本，不能当作当前候选或 Player 帧率。
- 2026-12-20 08:57 UTC 起按 30 秒心跳、最多 600 秒等待资源；空闲物理和可用提交一度分别降至约 1.1 GiB 与 0.3 GiB，低于 3 GiB/3.5 GiB 准入，不启动 Unity、不关闭其他进程。未完成项包括当前输入完整 U、实际页面目标金额、渲染目标点击、Player 出包及连续实机。
- 资源一度恢复后启动 `fix-r12-d/e`，两批在各自 .NET 阶段内存再次跌破门槛时主动正常取消，均无 Unity 结果，不计通过。随后显式 Release 编译 LocalHost 测试项目 exit 0、零警告错误；当前输入 `r12-recorded-e.xml` 六个真实 Host 案例含冷协调器重开负例，exit 0、6/6、零跳过，SHA256 `1252527BA0D83B55066E4F3E80BB85266A33BE37F011D79B195F66C7629B0523`。实际目标金额 Router 页面、双视口输入和本候选完整 U 尚未执行。
- `fix-r12-f` 五组 .NET 152/573/182/284/287 全通过，在 Unity 启动前可用物理/提交跌至 1.42/1.46 GiB，正常取消；不作为完整 U 通过。资源回升后独立 Unity 目标批次 `r12-unity-target-a` 在截图 `Texture2D.Apply` 发生 D3D12 不可恢复设备错误并崩溃，无 XML，日志 SHA256 `3DC4F92CD063BECF4222465E0772335874325BAE74109A1A3AB7DCC5FC90A3FB`。不得把崩溃当作通过；D3D11 是仓库 runner 已支持的诊断输入，需在资源准入后以新目录重新测试。
- 独立 D3D11 PlayMode 批次 `r12-unity-target-b` 使用 `build/r12-unity-target-d3d11.ps1`（SHA256 `61DAB479019329BA1701B1AFF4898CBBDBF6279B6ABD6C0D8DA81248A5449421`），exit 0，31/31、零跳过；XML SHA256 `6D3421E5DF1743055E42E7F6B4BF6B8815AFC66DD2A8FFB06C66DB1497CD5EB1`。实际命中固定金额 Presenter、双渲染目标 EventSystem 和真实多局 Router 页面测试；真实多局自摸三家各付 16000，荣和样本包含 1000/2000 供托。12000/32000 分别有真实 Host 和受控 Presenter 证据，尚无相应固定金额的真实 Router 全链。自然帧平均间隔 32.630ms/16.382ms，属于 Editor 受控采样。
- 当前源码完整 `fix-r12-g` U 使用原过滤器及仓库 `-ForceD3D11`，exit 0，.NET 152/573/182/284/287，EditMode 63/63、PlayMode 126/126，零跳过；两份 XML SHA256 `F2AC9FCF4FD47D270763D079B93B0B5C690B62F437FF2D6761D356F95D873525`、`D174A1656DF7934DAAD7AE7BA6C25152690333591FE3F9964CF5104073A2F29B`。本批真实 Router 的付款断言、定时采样、双目标点击和减动态均实际命中。
- `r12-player-a` 构建 exit 0、PASS_BUILD_ONLY，manifest SHA256 `84D77DC2BEF4A0198B4D6990FF36095D66B4C881AD638DA0855EC9F43433C880`。`r12cap1` 从自有 Player PID 64348 启动即录制；前台为无标题 Explorer，操作前核对无其他 Mahjong 进程，Windows 拒绝普通 `SetForegroundWindow`，自有点击脚本因前台不匹配拒绝发送。已请求用户手动激活；在获得前台并实际进入对局前不视为实机通过。
- `r12cap1` 等待 324 秒仍未获得前台，正常关闭自有 Player 释放锁，采集因窗口关闭 `WINDOW_CHANGED`、runner exit 1；帧 `frame-03969.png` elapsed 322645ms，未进入对局。runner.log SHA256 `3363D60A440C5D767EDDFC29C46735B7266B6543AF76AAD03E2CFF24225EC2ED`，frames.csv `98CEBC7C680C54BBCD82F12798771D6A9CB00C125A4A70BA3193F8E9D36262FE`。恢复命令：`powershell.exe -NoProfile -ExecutionPolicy Bypass -File build/r11-capture.ps1 -PlayerExe build/v3-motion-6-6-20261219/r12-player-a/player/Mahjong.exe -EvidenceRoot build/r12cap2 -TotalTimeoutSeconds 600 -CaptureSeconds 480`；须预检前台和同候选生产身份，并使用 PID/前台核验后才输入。前一次失败不计通过。
- 正在补 `G2LocalLite_RealRouter_ShowsRecordedRonTsumoAndStickAward`：受控真实 LocalMatchCoordinator 结算后交给真实 Router 和 Presenter，断言 12000/32000、供托与整局净变化；该新增测试尚未编译或运行，原 `fix-r12-g` 不包含它，不能计为通过。该改动仅测试文件，生产包身份仍须在复录前核对。
- 新增固定金额全链首败 `r12-unity-target-c` 为测试代码缺少 Wire 类型名，日志 SHA256 `E9A0A3F7FF75AF4034EC2ACD404C78103399BBF149F784547868147A19335CCA`；`r12-unity-target-d` 清理阶段异常掩盖先前原因，XML SHA256 `F6747A40AE714D6885569BBC0A3E7D2F35D355000FA932A0CA0BF9C0C80A2CB5`；改进诊断后 `r12-unity-target-e` 为 `STALE_STATE_VERSION` 明确拒绝，XML SHA256 `0F8933763A376BDF531D69F279838A2DD32640EFEF0D8F6049E75D5BF8527214`。拒绝未计成功；新增同绑定、同局、同决策及控制代次、合法动作和更新版本检查，只有确定拒绝后才重试。
- `r12-unity-target-f` D3D11 真实受控 Host→真实 Router→Presenter 固定荣和/自摸页面断言通过，exit 0、1/1，XML SHA256 `238C127503BB330D3CE3B447BB9DA65FD85F0297FB1B936E9CCAF7D2F6B7666C`。随后 `fix-r12-h` 完整 U（原过滤器、`-ForceD3D11`）exit 0，.NET 152/573/182/284/287，EditMode 63/63、PlayMode 127/127、零跳过；XML SHA256 `96F9F3A9586599FBDC5A22EBDAB59A149933D90314419B3434D9FD9C99EB6747`、`B1FC6798108AE7079D65904AC53143BAB8E5930C746DCB3982D692B94A794503`。固定金额、双渲染目标点击与自然采样在 XML 实际命中。
- Player 构建之后只增加了测试文件与本卡；`r12-player-a` 内 `Mahjong.LocalHost.dll` 与当前重新生成插件均为 SHA256 `B3407970B33F3B3CB5953B6A5198CA69D2885D0EDD83FA4F206A088F9EEBDFAF`，生产 C# 源文件修改时间均不晚于包 manifest。普通入口连续录像仍未完成。
- 在固定金额用例中进一步要求过期回执后的重试始终保持同一个决策、未过期及会话/房间/桌/席位/账号/代次身份；该测试文件变动后完整 `fix-r12-i` 以原过滤器和 `-ForceD3D11` 运行 exit 0：.NET 152/573/182/284/287，EditMode 63/63，PlayMode 127/127，零跳过。XML SHA256 `360693089045B1A10C2FB5DB0A7AF01969ED9B071E3BAB05FBA2765CABF16ABA`、`344B86238D1E879D7F9587F56344066067EA2095EBCF65C4AFF2283DF03DC93C`。固定金额真实 Router、授权负例及双渲染目标点击在 XML 命中；目标 30/60 的自然 Editor 帧平均间隔为 33.256/16.391ms，分别范围 32.611–33.415ms、13.525–16.884ms，不等于独立 Player 帧率。
- `fix-r12-i/screenshots/r12-click-1280x720.png` 与 `r12-click-1600x600.png` SHA256 分别 `458BAEA2B80E21BAEEDDB57BCF0B897D9C40F498903DB1B76479992296674C34`、`E30BC5EE861F4A06B67AB66313E587AC19CCDB38D0352162790943E068BFAEE9`；它们是 EventSystem 对指定渲染目标点击后的受控帧。
- 前台复测：2026-12-20 12:10 UTC PID 59220 是另一工作树 `thread_20261220_024256_da69` 的 Unity 测试；只读等待 30 秒后其结束，当前前台为另一任务 VS Code（PID 14860）。无权抢占该交互窗口，普通入口连续实录仍未完成；若前台转为空闲且用户能激活自有窗口，使用上列 `r12cap2` 恢复命令并重新预检。
- 2026-12-20 12:22:26 UTC 再次只读检查：前台仍为 VS Code PID 14860，未检测到 Mahjong/Unity；空闲物理 4.04 GiB、可用提交 5.50 GiB。不能推定该前台可抢占，未向其发输入。已恢复本树生成的受跟踪插件和 Unity 临时设置，`git diff --check` 通过。
- 最终完整 U 实际命令：`$env:DOTNET_HOST_PATH='D:/game_dev_tools/dotnet/dotnet.exe'; powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools/unity/test-v3-phase4.ps1 -UnityPath D:/game_dev_tools/unity/Editor/Unity.exe -DotnetPath D:/game_dev_tools/dotnet/dotnet.exe -RunRoot build/v3-motion-6-6-20261219/fix-r12-i -EditModeFilter 'Mahjong.Unity.Tests.EditMode.LocalLiteFontFallbackTests;Mahjong.Unity.Tests.EditMode.SettlementDisplayTests;Mahjong.Unity.Tests.EditMode.V3TablePhase1EditModeTests;Mahjong.Unity.Tests.EditMode.LocalHostCompositionTests' -PlayModeFilter 'Mahjong.Unity.Tests.PlayMode.SettlementPlayModeTests;Mahjong.Unity.Tests.PlayMode.V3TableIntegrationPlayModeTests;Mahjong.Unity.Tests.PlayMode.LocalHostCompositionPlayModeTests' -ForceD3D11 -MutexTimeoutSeconds 600 -HeartbeatSeconds 30 -UnityTimeoutSeconds 1200`。
- `fix-r12-i/screenshots` 下 30 目标受控时刻帧 SHA256，依次为 0/120/280/640ms：1280×720 为 `528B99811AB1B218D1B534AAA37FFBF40AB87A5604A84F1C9ABB684DE711140F`、`786B4A1EE3BDE0418E7CCD91937232241C04926BCEE2C01E5EFF8F559555430D`、`885FC1DE10013865293D45CC50F2C2D06B5091F0AB89AB67CAE57DFBD76D777F`、`904819ABFD5551812AA875343BD6F2643B14D00C68F2141C7704F235032009FE`；1600×600 为 `AF511C5F0C1B0981079D1C29BABD4B07B5FB38F19346C164DAF88D6F9068679D`、`991938F2A66160D66391F80F17DD5BD508FD328C40EF29346C1AF660911F320F`、`EB1D52D23517E31C5763D451B19DE93CCD8C0C57FF50191D590E739C04E1F4B7`、`9E4296FF574A5CA374D6434A8F27849DD00A6E5832AE3DEA0E13BC7F2C71D80A`。文件名格式 `r7-settlement-30-{宽}x{高}-{毫秒}.png`；这些帧由反射指定时刻，不是自然播放录帧。

## 第十三轮实机（仍未验收）

- 使用 `r12-player-a`、独占 `build/r12cap2` 和 `build/r11-capture.ps1 -TotalTimeoutSeconds 600 -CaptureSeconds 480` 从启动连续录制，普通菜单实际点击进入东一局。原始 `frames.csv` SHA256 `3A42F03D3DFE2B59C0394010881145026254D2A4ABC20D0D8B5C9D59C33CF259`，末帧 `frame-05060.png` elapsed 479996ms；采集结束后 Player 保持运行，最终超时正常关闭，runner exit 1，SHA256 `9B0F83157773CFA0F7B45B869D539FE6450674C43F1861EA4ADE233D88ED55FF`。
- 可核对原帧：`frame-03100.png` 荣和宣言（elapsed 296739ms，SHA256 `BE4C00BC8EC4F62A2487A38DDFF21F5ACF564F37CC85B8FCC08348A50FECE10E`）；`frame-03104.png` 结算初值（296997ms，`F48729106F00D089FA3D21D6FD5C68E2C4128431BDBB6BCAFFB281B9C8254124`）；`frame-03106.png` 25295/24705（297123ms，`2B94655CB9B5632C2A44FBC2D80432DFDFCEE7252F953B7E01C1F28A8ACE5A85`）；`frame-03107.png` 25473/24527（297200ms，`979AEE8E0863448AA08DFA18BBB753F097F2E46FBCC74AFBE965F9B926001127`）；`frame-03110.png` 26000/24000（297394ms，`B461F559E5DAED6A8B1B9B17943E869974E1BF48FF9074120B43EBC6EEA403BA`）。支付栏显示席2向席1支付 1000，净差 +1000/-1000。
- `frame-03180.png` 为自动续局准备（SHA256 `0D625677CEDEC9A34E888AA3F36C704BC00B7ECADEFFBE68BF728DA497EBB73D`），`frame-03330.png` 为东二局、本人北位及新庄位置（`F9AF62959467BA5419A3DCBDBD8284E93D1E79D700198CF92FE0767D9DC9D13C`）；`frame-03500.png` 出现本人摸牌及倒计时（`9E2CFEE784BF6D9E017182D987168C0E1E8D405AE4F7AD244C0F0B82852690D3`）。该次没有在下一局发送首个有效点击，不得以可见画面冒充点击或状态回执，故仍不验收。
- 新观察器初版与采集 CSV 并发访问时，`r13cap1` 采集在 78 秒发生 `Add-Content` 流错误，runner exit 1、SHA256 `C332DBEB3E88D84494AC4E5C642BDE2502367DD9AA6A15850FE71851AD4F05A0`；该失败保留。观察器已改为只读帧文件，SHA256 `FAEF7D097221B54F32CC602F266D98B2648A985A695A8D94CBD37D268E6E53DE`，尚未完成实机验证。
- `r13cap2` Player PID 9140 启动后非前台，开始点击被拦截，并在窗口仍存活时通过异步消息请求用户激活；后续窗口变化导致采集 exit 1，原件 runner SHA256 `A396AA8309B6635DCC8A783CA78C426AFCEBBE143F9F5C57307045BB4AD2F78D`。player.log 显示 `APP_QUIT_REQUESTED`，请求来源未证实，不推定为产品崩溃或其他进程行为；没有进入牌局。恢复录制须先确认交互时段并使用新目录，观察器必须先验证可用、不得把视觉推测当作回执。
- 2026-12-20 13:30:49 UTC 前台复测为另一个 Player（PID 29524，`E:/mj/a62r4/build/ai2s-1220/G2-LocalLite-V3-6.5-AI2s-Win64/Mahjong.exe`）；本任务自有 Player 和采集已停止、锁已释放。未向该窗口发输入或关闭进程。待其他任务退出并确认交互时段后，按同包、独占目录重新连续录制并完成下一局实际合法点击；原实录仅覆盖局末至可见决策，不能关闭阻塞项。
- 2026-12-20 13:32:56 UTC 复测前台为 VS Code PID 14860，另一任务 Player PID 29524 仍存在；没有抢占前台或输入。恢复时先确认其他任务不受影响、资源门槛满足，再运行 `powershell.exe -NoProfile -ExecutionPolicy Bypass -File build/r11-capture.ps1 -PlayerExe build/v3-motion-6-6-20261219/r12-player-a/player/Mahjong.exe -EvidenceRoot build/r13cap3 -TotalTimeoutSeconds 600 -CaptureSeconds 480`。从新目录 runner.log 确认自有 PID，用户正常激活该窗口后，以 `powershell.exe -NoProfile -ExecutionPolicy Bypass -File build/r12-owned-click.ps1 -OwnedPid <自有PID> -X 640 -Y 450` 进入普通对局；可用 `powershell.exe -NoProfile -ExecutionPolicy Bypass -File build/r13-watch-input.ps1 -EvidenceRoot build/r13cap3 -PlayerExe build/v3-motion-6-6-20261219/r12-player-a/player/Mahjong.exe -OwnedPid <自有PID>` 辅助观测和在条件成立时点击。观察器尚未完成端到端验证，须检查日志、点击前后原帧及权威状态回执，失败不能算通过；前台不匹配立即停止输入。全程保留独占目录、退出码与首败。

## 第十四轮（未验收）

- 结算文案换用本仓库字体实际包含的字符，保留和牌者、整局点数变动、支付信息、下局倒计时和失败重试含义；不改规则或计分。`Settlement_BundledTmpFontRendersSettlementStatusAndPaymentGlyphs` 使用真实动态 TMP 字体、生成文本网格并检查字形，包含缺字负例。首批 `r14-unity-glyph-a` 因测试未初始化 TMP 换行规则失败（XML SHA256 `82E73318512003023AF16E6D0EDAEA18053D7F7A92298B187DF3F2165BCB1BD4`）；`-b` 因逐次 TryAddCharacters 在渲染后重复加载字体失败（`9D06EB47C4501F5B4C1253CC96D915FE0BA96CCB7DA134E35C75C2C36FEF48DF`）。改用现有产品初始化及逐字 HasCharacter 后，`r14-unity-glyph-c` exit 0、1/1、零跳过，XML `13F005F54BC6939DD497616E1A0949EA6D4F283141A442E0BEF299D46D6EB322`；这不等于实机 Player 的完整显示验证。
- 完整 U `fix-r14-a` 和 `fix-r14-b` 在 .NET 阶段可用内存跌破长卡门槛时均主动取消，分别保留日志，不计完整回归通过。前者已完成 Contracts 152、TableRuntime 573、Client 182，无跳过；两批均未完成 Unity 回归。
- `r14-player-a` 按原 `build-g2-local-lite-player.ps1`，显式指定原包内 SHA256 核验通过的编码器及源码归档，使用 `-ForceD3D11 -TimeoutSeconds 1500 -MutexTimeoutSeconds 600 -MutexHeartbeatSeconds 30` 构建，exit 0、PASS_BUILD_ONLY。EditMode 31/31、Lite 字体 17/17、组件 PlayMode 8/8、角色 PlayMode 20/20；manifest SHA256 `3F2AA621BBDA68A03D0CDB7A706B97C28B6B0757DD9FE008472B158770C513FA`，Lite 字体 XML `01B7007425E17D5432687DD757DBF1F7604DD03A781E2F47D49923E4AE75C425`。后续修改仅测试源码，不影响 Player 生产输入。
- 新包普通入口独占录制 `build/r14cap1`：PID 17652，开始点击两次因窗口非前台被安全拦截，Windows 正常 SetForegroundWindow 返回 false；窗口存活时请求用户激活，一分钟未收到激活后正常关闭自有窗口，runner exit 1、`CAPTURE_EXIT_1`。runner SHA256 `22CCC94DD05E736DAF984B6B03C5875CB7D3D27BB3164A6F1FD87D19C1809293`、frames.csv `C9188F37DE9B1CE4560E98B98ABA4007D2A208383B2A994B201F870B27000A9D`，没有新包结算原帧或点击回执。
- 在真实多局测试中补充续局后首个操作的 EventSystem 射线命中与一个 Applied 回执断言；`r14-next-round-a` 运行时可用物理/提交内存降至约 1.61/3.46 GiB，取消自有 Unity，无 XML，日志 SHA256 `744B1671FA6616A5AECCDF947F99B7AA25052776C83BB356FAF37891DB123C29`。测试仍待资源恢复后运行；取消后进一步收紧了支付占位文案断言。恢复命令 `powershell.exe -NoProfile -ExecutionPolicy Bypass -File build/r14-next-round.ps1` 须先将脚本中的 RunRoot 改为全新独占目录并重新生成共享插件，检查内存与共享锁；通过须命中 `[R14_NEXT_ROUND_EVENTSYSTEM]`、实际 Applied 回执数为 1，不能以启动日志代替结果。
- 2026-12-20 14:35:49 UTC 只读复测可用物理/提交约 3.94/6.14 GiB；此前运行同一 Unity 用例时物理内存曾降至 1.61 GiB，尚未获得该用例可安全持续运行的资源条件。Player 实录恢复命令：`powershell.exe -NoProfile -ExecutionPolicy Bypass -File build/r11-capture.ps1 -PlayerExe build/v3-motion-6-6-20261219/r14-player-a/player/Mahjong.exe -EvidenceRoot build/r14cap2 -TotalTimeoutSeconds 600 -CaptureSeconds 480`；先确认交互时段和资源，启动后只对已核实的自有前台 PID/HWND 输入。新包真实结算字形、日志、跨局点击及独立受控用例均未验收。

## 第十五轮（资源等待后仍未验收）

- 2026-12-20 14:39:39–14:49:48 UTC 有界只读等待约 600 秒并按 30 秒心跳检查。最后时刻可用物理/提交 1.41/3.04 GiB，`Local\MahjongV5P45UnityValidation` 非阻塞检查为不可用，另一工作树 Unity PID 10260 正在出包。精确实测存于 `build/r15-resource-status.txt`，SHA256 `80E0190515FBEDEDC9CA19918C941964553B614892EBEDEF42AB811A4C768189`；没有停止其他进程或绕锁。
- 准备 `build/r15-next-round.ps1`（SHA256 `A003CCC3480E2001FB472906ACB576B302CDBB858BC6C357CB5D722D9718E5B5`）：沿用 `r14-next-round.ps1` 的唯一真实多局过滤器与断言，在持有同一共享锁和准入后先运行 `build-shared.ps1`，再重新检查内存并运行 Unity；输出 `build/v3-motion-6-6-20261219/r15-next-round-a`。本轮因资源不满足未执行，尚无新 XML、回执或通过结论。资源恢复后执行 `powershell.exe -NoProfile -ExecutionPolicy Bypass -File build/r15-next-round.ps1`，核验 exit、非零测试数、零失败跳过、指定测试 Passed、`[R14_NEXT_ROUND_EVENTSYSTEM]` 和唯一 Applied 回执；输出目录若已存在必须换新独占目录。
- 已异步请求用户确认普通入口录制的可交互时段；未获确认前没有再次启动空录。两项缺口仍开放：新包连续实机结算及字形日志、真实 LocalHost 跨局 EventSystem 命中和权威回执。

## 第十六轮复核结果

- 复核方在 2026-12-20 14:51:37 UTC 资源恢复后执行 `powershell.exe -NoProfile -ExecutionPolicy Bypass -File build/r15-next-round.ps1`，先重建 Release 共享插件。真实 `G2LocalLite_Phase3_MultiRound_MatchToSettlement_AutoOpensOnce_ContinuesAndReturnsToMenu` exit 0、1/1、失败与跳过均为 0；`r15-next-round-a/PlayMode.xml` SHA256 `CEEE7670D6EDC22D30F22E513F46584E8C6BC487CC98E71E418217C68DA32BA7`，`PlayMode.log` SHA256 `939BDE3720C586B28CDECFAEE53D3F9CE90C1070F9E2DAB1E1E42CA18573F02A`。`R14_NEXT_ROUND_EVENTSYSTEM` 实际命中 r2/r3/r4，version 分别 4/9/9，每局 `appliedReceipts=1`；日志未见 `UI_FONT_GLYPH_MISSING` 或 `character with Unicode`。本次读取原件确认上述计数和哈希，跨局受控首次命中关闭。
- 复核方 LocalHost 两组 17/17 零跳过，XML SHA256 `2390505A720D1C2C4F17C194F6A1DE95A34E4C3E4B074979DFE12B29248714A2`；重建的 LocalHost DLL 与 `r14-player-a` 均为 `B3407970B33F3B3CB5953B6A5198CA69D2885D0EDD83FA4F206A088F9EEBDFAF`。仅剩修正后 Player 普通入口连续结算字形及下一局画面证据。
- 新包普通入口录制 `build/r14cap2`：命令为 `powershell.exe -NoProfile -ExecutionPolicy Bypass -File build/r11-capture.ps1 -PlayerExe build/v3-motion-6-6-20261219/r14-player-a/player/Mahjong.exe -EvidenceRoot build/r14cap2 -TotalTimeoutSeconds 600 -CaptureSeconds 480`，PID 62636。旧点击助手因绑定旧包路径拒绝输入，复制为 `build/r16-owned-click.ps1` 后核验新包路径及前台窗口，于正常菜单点击进入对局。`frame-00360.png` 为准备、elapsed 32994ms；`frame-00575.png` 东一局、55595ms；`frame-01804.png` 剩余 32 张、213946ms。随后前台转为另一工作树 Mahjong，`frame-02246.png` 已显示暂停、270978ms；窗口存活时已异步请求用户激活，未获回复，未抢占其他游戏。`frame-03944.png` 为末帧、480037ms。初检漏看了恢复焦点后的结算段，详见第十七轮原帧复核。本次捕获连续完成后调用自有窗口 CloseMainWindow，`PLAYER_EXIT_0`，runner exit 0、`CAPTURED_REQUIRES_REVIEW`，不当作结算验收通过。
- `r14cap2` runner SHA256 `1D82923D7E63446AF7BB8D8D9093650FA211B7A318C5EE4D9A10DE2C4D13B303`、frames.csv `71AFB595708D079360D3A703EC2803ACBE4E72361E553DD73AC1CCC38E51CBA8`、player.log `2CC65E93B4260552A51F11498C25CB1683767F83A981F46C9061E3C9B025EAEC`；此日志筛查 `UI_FONT_GLYPH_MISSING|character with Unicode` 为 0。暂停帧 SHA256 `AB5604DE59717C00038A9FC7D8F44D2ECA1711443ACCCAE72DF718EC5CDF699D`，末帧 `A08894284142F37764681581448E9471E2468103100CAF5AD58DC2D5FB7FF0EE`。采集后 2026-12-20 15:04:57 UTC 前台仍为另一任务 Mahjong（PID 59012），未抢占其他窗口。第十七轮复核已在本次录制中定位完整结算与续局，无需重录。

## 第十七轮原帧复核

复核方对照 `build/r14cap2/frames.csv`、原始 PNG 与 `player.log` 复查，修正初检结论。该次采集使用 `r14-player-a`，manifest SHA256 为 `3F2AA621BBDA68A03D0CDB7A706B97C28B6B0757DD9FE008472B158770C513FA`。3945 张 1280×720 客户区原帧全部存在，序号连续且时间戳单调递增。日志第 243 行记录失焦，第 320 行恢复焦点，第 323、329 行分别进入 Settlement 与 Table。全程只有一次结算场景加载。普通入口从菜单进入，未使用测试局面。

| 原帧 | 采集毫秒 | 核对结果 |
| --- | ---: | --- |
| 03594 | 443842 | 荒牌流局，席位 3 听牌，供托 1，显示 4.9 秒后开始下局 |
| 03595 | 443921 | 四家滚分起点均为 25000，整局变动为 −1000、−1000、−1000、+2000 |
| 03600 | 444311 | 席位 0–2 各 24153，席位 3 为 26695，净变动持续可读 |
| 03604 | 444668 | 终值 24000、24000、24000、27000，加供托 1000 合计 100000 |
| 03650 | 448351 | 倒计时 0.4 秒，终值保持 |
| 03660 | 449127 | 自动续局，开局准备窗口已出现 |
| 03800 | 461990 | 东二局，右家为庄，本场与供托各 1，分数衔接一致 |
| 03944 | 480037 | 东二局本人控制、已摸牌、有可操作时间 |

`frame-03600.png` SHA256 为 `E69D071A14AA9934F56736AB9CEC1074E8DEAE4D3536E0DF9FC34EC2FE693A0D`，`frame-03604.png` 为 `FF1009DA7FB61A60671C703EC9F6060E3D41D9B9E2D8D7DCDF24E5E8D9DEB976`。同次日志未发现 TMP 缺字替换，流局原因、点数变动和倒计时可读。实录覆盖荒牌及换庄至新局可操作状态。和牌者字形及多方支付另见当前字体与受控用例，首次操作的权威回执见第十六轮，未将这些受控结果计作本次实机点击。

复核回归 `build/v3-motion-6-6-20261219/reviewer-r17-final-a` 沿用 `fix-r12-i` 的过滤器与 D3D11，设置 `DOTNET_PROCESSOR_COUNT=2`。同次构建的七个共享 DLL 与录制包逐一核对，SHA256 均一致。.NET 五组 152、573、182、284、287 全过，EditMode 64/64，PlayMode 126/127，均零跳过。PlayMode 首败为 `RunSettlementRonTsumoDrawBody` 第 6044 行仍断言旧提示“尚未到达”，实测为“权威点棒明细暂无”。总退出码 2，XML SHA256 为 `7CE5D64568B764B8ACB3663B656456DF476BC4C8AFDAC433CE5F8D6B565D60B0`。本轮真实跨局、受控双视口与荣和自摸供托用例均通过。保留此首败，旧文案断言待修复。

### 第十七轮返修验证

- D-1-03：PlayMode 和 EditMode 各两条过期断言改为精确匹配 `【点棒收付变动】\n权威点棒明细暂无` 和 `【结算后点棒】: 数据暂无`。错局、同局非零、明确零变动及非 Lite 原路径的其他断言保留；生产代码及 Player 未更改。
- 按派发命令以 `DOTNET_PROCESSOR_COUNT=2`、新目录 `fix-r17-verified-a` 启动完整 U：五组 .NET 分别 152/152、573/573、182/182、284/284、287/287，EditMode 65/65，均零失败零跳过；指定 `V3SettlementAndScoping_ExtractsScoresDistinguishesMissingVsZeroPaymentsAndPreservesNonLite` 在 EditMode XML 实际 Passed。XML SHA256 `30B58EAE9A26ADFB566CAA3038476ECAB8D433EFBB2A390AD4E5F6C942AC5674`。PlayMode 阶段内存降至约物理 1.54 GiB/提交 3.27 GiB，主动取消该批，runner exit 1、无 PlayMode XML；不得称整个 U 通过。runner.log SHA256 `B4D3E33AD7F621D0DC2C8DED180DE3991071D7DDA3987FED189E8629FB873694`。
- 资源恢复后，用实际同一候选和已重建插件，先运行 `powershell.exe -NoProfile -ExecutionPolicy Bypass -File build/r17-settlement-target.ps1`（`DOTNET_PROCESSOR_COUNT=2`），目标 PlayMode 1/1 Passed、零跳过、exit 0，XML `DFF8BCB9424608BA9E9F61E4A3B90B35D65561A1EC1BF1C2CB44D14E4F7F83A7`。再运行 `powershell.exe -NoProfile -ExecutionPolicy Bypass -File build/r17-playmode-all.ps1`（同环境），实际执行完整三个派发 PlayMode 过滤器，exit 0、127/127、零失败零跳过；XML SHA256 `00EDA692D9DE5CF2A12C0E97F323A7222CA63B64A7314F907C70634801FE0DB9`，日志 `31D0A7F320B318C65E179391E8F58912439512FD595FD1989E0DE5FC5E176079`。指定 `G2LocalLite_V3Table_SettlementRonTsumoDraw_DisplaysAuthoritativeScoresAndDistinguishesMissingVsZero` 在完整组 XML 实际 Passed。两段验证覆盖派发的全部组，但不将中断的单次 U 记为成功。
- 两个独占 runner 均使用共享锁、600 秒等待、30 秒心跳和 1200 秒 Unity 有界超时；完整 PlayMode 过滤器未跳过用例。测试后恢复已知 Unity 自动生成的跟踪资源及插件，保留首败和独占 XML、日志；未重新出包或重录实机。
