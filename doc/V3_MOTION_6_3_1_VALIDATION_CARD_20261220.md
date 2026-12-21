# V3 动画 6.3.1 对手鸣牌任务卡

- 目标：Windows G2 Local Lite 默认 V3 实战中三家对手确认鸣牌的可见过渡；本线程执行，用户禁止转派、驱动复核、提交、推送和合并。
- 工作树 `E:/agent-space/thread_20261220_024256_da69/worktree`，分支 `mesh/task/thread_20261220_024256_da69`，启动 HEAD `b0979ce3036a45d92f854931cf8b12433764c36e`，启动时干净；用户指定该已提交基线。只读核实 `D:/majiang` 为 `chore/cleanup-step1-20261110`、`70f0ddc0c39cfad00df2cc9f1c0117e0a5d9b9c6`，有两个修改和三个未跟踪项，未读取其未提交内容。
- 范围：公开事件关联与对手鸣牌动画、必要的 Presenter 接线、V3 绘制、相关测试和本卡；排除规则、AI 时限、6.4.1 牌山、6.6 结算、其他工作树和既有运行实例。
- 输入：本树 6.3、6.4、6.5 动画记录和规则文档；指定 P1/P2 原型仅作只读视觉对照，旧测试和旧包不是本候选证据。
- 固定分母：三对手座位 × 吃、碰、大明杠、暗杠、加杠；合法方向、跨行、已有副露、赤五、在途弃牌、连续与同批快照、抢杠、去重及恢复、操作抢先、隐私和生命周期。每项核对生产投影、Presenter、绘制的起中末及实体唯一；分别记录真实 Player 与受控 LocalHost。用户要求的各场景无证据时记 NOT_RUN。
- 预检：指定 .NET 和 Unity 可执行文件存在，E 盘可用约 118 GB、D 盘约 26 GB；共享资源和构建依赖仍以实际 runner 准入为准。6.6 并行开发，避免大范围修改共享 Presenter。
- 独占输出根 `build/v3-motion-6-3-1-20261220/`，各次运行使用新的子目录；不纳入私有存档、日志或大包。
- 阶段 A 核查与短预检；B 复现首败、实现和 Release .NET 正负例；C 生产投影与验证入口对齐、runner 负例；D 冻结后 Unity EditMode/PlayMode 与同版 Windows Player 普通入口录帧、真实 LocalHost 受控补帧；E 核对证据。逐项记录命令、退出、计数和首败，未执行不记通过。
- 共享锁 `Local\MahjongV5P45UnityValidation`，累计等待最多 600 秒，心跳 30 秒；Unity 测试限 1200 秒，Player 构建限 1500 秒。先短正负例，使用现有 runner 正常取消，只管理本任务进程，不绕锁或中止他人进程。
- 首败保留；仅原因修复、输入变化或资源恢复后重试。最终源码与依赖变化须重验受影响闭包。资源不可用为 BLOCKED，缺证据为 NOT_RUN；用户明确禁止驱动复核。

## 初始检查点

- 静态检查：对手开副露分支要求上一投影中有来牌、后投影无该牌，且事件、新副露、实体集合和序号均匹配；缺上一河槽会在创建计划前跳过。对手暗杠脱敏事件由 mapper 作为 state-only。`BeginConfirmedPublicCall` 返回值目前未被 Presenter 检查；贡献牌的 55/70 单位偏移按桌面边缘裁剪。上述是代码条件，尚不能判定用户实局根因。
- 首次 `red-a` 命令采用 `tools/unity/test-v3-phase4.ps1 -UnityPath D:/game_dev_tools/unity/Editor/Unity.exe -DotnetPath D:/game_dev_tools/dotnet/dotnet.exe -RunRoot build/v3-motion-6-3-1-20261220/red-a -SkipDotnet -SkipEditMode -PlayModeFilter Mahjong.Unity.Tests.PlayMode.V3TableIntegrationPlayModeTests.OpponentChiWithoutPreviouslyDisplayedRiverStartsTracks -MutexTimeoutSeconds 0 -HeartbeatSeconds 30 -UnityTimeoutSeconds 1200`。共享 DLL 构建及来源检查 exit 0；因调用的系统 Python 为占位程序，测试实际未写入。冷导入期间可用内存降至物理约 420 MiB、虚拟约 390 MiB；会话中断后自有进程已不存在、无测试 XML 或 runner 汇总，原生退出 UNKNOWN，标记 `RECOVERED_AFTER_INTERRUPTION`，不作为首败或通过证据。原始日志保留。
- 夹具写入再次遇 CRLF 字符匹配错误后已纠正；现已新增 Presenter 受控投影用例，待运行。其输入不同于 red-a，且单项受控投影并非 LocalHost 或 Player 全链。
- 首败 `red-b`：沿用上条 runner，将输出根改为 `red-b` 并加 `-SkipBuildShared`。来源检查通过；Unity PlayMode exit 2，0/1，0 跳过，`OpponentChiWithoutPreviouslyDisplayedRiverStartsTracks` 预期三条吃牌轨道实际 0。XML `build/v3-motion-6-3-1-20261220/red-b/xml/PlayMode-graphics.xml` SHA-256 `9B86E421E461B87B4EB6333C9CC731540FBDF8A979D30E8A361F46F2051A594F`。这是受控确认事件和 Presenter 投影，不是实际 AI 对局；它证明缺河槽场景未启动，不能推断七次用户实局的具体原因。
- 第一版修复 `fix-a`：共享来源检查 exit 0，PlayMode exit 2、2/3；既有本人吃牌和三家公开碰通过，新缺河槽用例已产生三条轨道，但测试将绝对座位 1 误写为屏幕座位 1，实际映射为 3。修正断言并增加轨道位移和静态副露遮蔽检查；随后调整贡献牌起点到可见手牌区域，须重新运行。
- `fix-b`：重验前原 Unity 共享锁忙，`-MutexTimeoutSeconds 0` 约一秒后返回 124、未启动 Unity。仅在资源恢复后重新尝试，记录累计等待，不将此记作产品失败。
- 锁探测恢复后 `fix-c` 重验相同三项，exit 0、3/3，无跳过，XML SHA-256 `96A0967E39A73FCF001B1909DFF2B491BD8E64F9021A4B8DF3EF84BB80F345C6`。其后发现公开大明杠 `KanDeclared` 的独立来源字段为无座位，已按事件副露载荷中的来源匹配修正，故 `fix-c` 不代表最终代码。
- Release 构建 `D:/game_dev_tools/dotnet/dotnet.exe build dotnet/tests/Mahjong.Unity.TableModel.Tests/Mahjong.Unity.TableModel.Tests.csproj -c Release --nologo -m:1` exit 0、0 警告/错误；执行该 DLL 的全部测试并输出 `dotnet-a/results.xml`，exit 0、287/287、零跳过，XML SHA-256 `CF9A7C03B129F82B18EE35884FFFC844F018CAE33CE8D212F2761BFF9C03634C`。此为共享模型回归，未验证 Unity 绘制改动。
- `matrix-a` 在 Unity 编译阶段因新测试夹具 `HandCount` 的 int/uint 类型不匹配报 CS0266，exit 1、无 XML；修正字面量类型后重验，不计测试通过。
- `matrix-b` 修正类型后 PlayMode exit 0、11/11、零跳过：三个座位各吃、碰、大明杠的缺河槽受控事件到 Presenter/轨道，加本人吃牌和三家公开碰既有回归；检查公开实体、屏幕座位、位移、中途所有权、落点释放、静态组遮蔽和重复投影。XML SHA-256 `00E91DD43C22972A51B4E7CAFE0F820AB7947CE3C87473F7FE8DE16E30622DC5`。这是测试构造的确认事件，不是 LocalHost AI、首个可见屏幕帧或 Player 实战；其后新增来源冲突负例，须再验。
- `matrix-c` 在同 runner 的 11 项基础上增加 `OpponentCallRejectsMismatchedSource`，并更改输出根为 `matrix-c`；exit 0、12/12、零跳过，XML SHA-256 `6D0CEFA5C0EBC0548EA837CF15BE31060589FB29E3FF2351E93EC9A1F47DB558`。缺河槽时现先尝试按公开实体捕获在途弃牌，再在无轨道时使用来源方向的保守姿态；这一在途分支尚无专门运行证据。

## 当前边界（未完成）

- 此次仅处理有完整公开实体的吃、碰、大明杠缺河槽回退及贡献牌锚点。对手暗杠脱敏占位归组、加杠及抢杠时序、连续事件调度、宣言与轨道端到端诊断、在途弃牌专门验证及完整生命周期负例尚未完成。不能将来源回退当作七次实局未见动画的已证根因。
- NOT_RUN：最终候选 Unity EditMode 与完整受影响闭包、同版 Windows Local Lite Player 构建和普通入口、真实 LocalHost AI 鸣牌及帧采集、原型/实战截图对照、三座位五种鸣牌的全链矩阵。无构建或 Player 身份；组件结果不构成 G2 或 6.3.1 验收。
- 共享 DLL/PDB 构建副作用已恢复到启动时版本；再次运行 Unity 须按现有共享插件来源流程重建。未提交、推送或合并。

## 第 1 轮返修进行中

- 用户独立复核提供 `review-r1-3f12dd27/results.xml` 的 TableModel 287/287，并指出此前受控投影不证明实际上屏；继续沿用原工作树、首败、锁及固定分母。先以合批两次可区分鸣牌和来源冲突误宣言构造 Presenter 负例，再批量修复事件接续、脱敏暗杠、绘制和生命周期；实际 Player 与 LocalHost 全链分开记证。
- `rework1-red-a` 经共享插件重建和原锁运行两个 PlayMode 用例，exit 2、0/2、零跳过：来源冲突仍显示宣言；两次可区分鸣牌合批后预期首组 3 轨实际 0。XML SHA-256 `D07BE4E26AE4945396F27082DCF6DEC51CC70982369E566F71F138858D1EF30D`。这两项是受控 Presenter 测试，不是 LocalHost 屏幕帧。
- `rework1-target-a` 修复上述两项后的定向运行 exit 0、4/4、零跳过；此后继续修改脱敏暗杠和生命周期，不能视为当前候选完整回归。`rework1-closed-red-a` exit 2、1/2：脱敏暗杠未启动匿名归组；另一项实际运动网格吃牌通过。XML SHA-256 `4FAF9F78DD9D8AC8EBEED1659E3E43CBEC15C0BD3884B7294C026E5149015F8F`。
- `rework1-closed-a` 原锁等待 30 秒退出 124，未运行；`rework1-closed-b` 编译失败 CS0136（测试局部变量重名），修正后 `rework1-closed-c` 因原锁再次被占用等待 30 秒退出 124；上述首败和等待均保留。随后锁恢复、候选输入继续变化。
- `rework1-closed-d` 使用仓库 Unity runner 和独占目录，定向 PlayMode exit 0、11/11、零跳过，XML SHA-256 `52DD0D8F6F9274A33710C0F8F896D1FB997D75B3C241B963B773B161CA86B433`。包含三座位脱敏暗杠四背网格与重放负例、两种合批（同座位/不同座位）队列和等待中的网格所有权、来源冲突无宣言、公开碰与本家加杠回归、三座位公开加杠 View 局部检查。
- 其中 `C04PlayerCheatScenarioTests.RealLocalHostOpponentChiReachesPresenterAndMotionMesh` 通过真实 LocalHost、仅选择合法选项的受控 AI、生产公开事件及 Presenter，确认座位 2 的吃事件 `seq=6, ordinal=1`，同回调网格帧 1798 有三张公开运动牌，随后该 AI 合法弃牌。测试仅在回调强制网格更新并记录公共元数据，未采屏幕帧；不是随机普通 Player 证据，不能声称起中末可见帧通过。
- `rework1-dotnet-a` 在新增匿名姿态模型后 Release 构建 0 警告/错误、288/288；随后生产代码继续变化，最终须重验。此后仍须完整角色/生命周期、连续事件、在途、同版 Player 和屏幕帧矩阵。
- 新增图形模式 runner 副本 `gui-runner-a/test-v3-phase4-gui.ps1`，仅将仓库根改为副本的相对路径并去掉 PlayMode `-batchmode`，使用同一锁；文件 SHA-256 `B1911E045C25849B6037E5388F6DF4A8283D3E7C545E2F2EF03D88DB981D13E9`。`rework1-gui-a` Wrapper-SelfTests PASS，但 Unity 进入测试前 D3D12 `ResizeBuffers` 失败 `0x8007000e` 并崩溃，exit -1073740771、无 XML 和截图；首败保留。不得当成屏幕帧通过，资源恢复后可用现有 `-ForceD3D11` 改变输入重验。
- `rework1-dotnet-b`：新增公开副露向桌心弧线及模型断言后，Release 构建 exit 0、0 警告/错误，TableModel exit 0、289/289、零跳过，XML SHA-256 `3C55CD844C45505E15C4469AAD128D15E1F55547E6BAFD3DBDB6ED652646EE27`。该弧线之后尚未取得 Unity 或 Player 证据。
- 10:00 CST 短预检可用物理内存约 702 MiB、可用提交空间约 420 MiB，低于 Player runner 单 worker 的 3 GiB / 3.5 GiB 准入；不启动共享长阶段。此工作树默认编码器 `build/r5e4a91/libriichi.pyd` 和对应源码归档 `build/r5src4a91/encoder-source.zip` 均不存在，Player 依赖尚未就绪；不读取其他任务未提交实现或改变依赖哈希要求。
- 后续候选继续加入相同序号不同 ordinal、授权撤回、已有脱敏副露排序的测试，以及公共坐标级计划/启动/首个网格/完成/中断诊断、公开和脱敏杠按事件坐标合并；这些改动均尚未经 Unity 编译或运行，`rework1-closed-d` 不代表它们通过。同批后续弃牌、摸牌、翻宝及本人/他家连续动作仍未完整接入统一顺序队列，不得声称修复全部复核项。
- 11:17 CST 只按进程名称确认另一个 Unity 在运行、原锁忙，物理可用约 328 MiB、可用提交约 1.18 GiB；未读取其命令行或操作该进程。图形/完整 Unity 验证 BLOCKED，Player 因资源和本树依赖缺失 BLOCKED；全矩阵、同版包和普通入口截图 NOT_RUN。首次恢复本次自建插件 DLL 的 `git restore` 因系统内存不足未成功；物理可用回升到约 1.15 GiB 后，仅对明确列出的本线程生成 DLL/PDB 执行恢复，exit 0。

## 第 2 轮返修计划

- 保留全部上轮首败和真实 LocalHost 证据。先在不占用 Unity 的独占目录实现并测试事件坐标匹配、脱敏占位唯一性和可独立跳过的顺序调度；补混合事件、同一座位公开/暗杠和不确定匹配的正负例。用户提供的 `review-r2-89385280/results.xml` 为 289/289 模型证据，不覆盖 Presenter/View。
- 编码器准备只使用仓库 `tools/local-ai1300/` 脚本和文档列明的上游 Mortal 精确 commit `0cff2b52982be5b1163aa9a62fb01f03ce91e0d2`、固定哈希工具链及运行时；输出仅在本工作树 `build/`，不读取其他任务未提交产物。先核网络、磁盘和本树已有输入，再按各脚本上限与 30 秒心跳获取/构建，保留失败；二进制与源码包必须分别符合 Player 脚本既有 SHA-256，禁止更改门槛。重建成功不自动证明与原包等价，仍需现有对照及许可闭包。
- 当前短预检物理/提交各约 3.85 GiB，网络对指定上游可达，本树冻结 upstream、编译工具链、vendor、许可和 encoder 均不存在；实际长阶段还需在进入时重新采样。Unity 最终阶段仅在非 Unity 正负例通过、共享锁和资源准入满足后开始。
- `rework2-closed-red-a`：脱敏占位旧逻辑定向 .NET 用例 3 项中 2 失败（合批公开组、旧占位重排），XML SHA-256 `354A58D8E6B9F3EE9D3423F8275CFD62FC3DD8BBC4CDE0CB67206B388B34DAF8`，保留首败。
- 公开占位唯一匹配由宣言和归组共享；多个不同坐标指向同座位占位或多个新增占位时拒绝，不推断暗牌实体。`rework2-closed-green-a` 3/3，XML SHA-256 `698126E993DFB8345B4F12B0281B75665436EC1173542444383F6383D981DB5A`。Release TableModel 构建零警告零错误；`rework2-dotnet-b` 293/293，XML SHA-256 `941D3491B564500895825F2DD5AEC8525CFE841626E62D139EAE569C20AF9D7A`。这些测试不编译 Presenter/View。
- 上游 Mortal 在本树独立 build 检出，HEAD `0cff2b52982be5b1163aa9a62fb01f03ce91e0d2`，状态干净。原工具链脚本首次在 `build/r5tc4a8c` 因动态下载 rustup 的 SHA-256 变化停止，保留首败。官方 archive 1.29.3 的哈希与原脚本固定值一致；复制 runner 到 `rustup-source-a/prepare-encoder-toolchain-pinned.ps1`，SHA-256 `FFDDE7207867ED43CEABF5ACE0E8A1C678F60DBF4E4A5A743B7617D6933EBA38`，仅调整工作树根定位和版本化 URL，使用原校验在 `build/r5tc4a8d` 完成工具链准备。原 `prepare-winlibs.ps1` 在 `build/r5gcc4a8c` 完成哈希校验和解压。
- 新增 Presenter PlayMode 用例覆盖同批不同 ordinal 吃后弃牌及受控单项拒绝后的独立动作；这些用例和 Presenter/View 改动尚未 Unity 编译运行，不视为复现或通过。公开鸣牌和对手弃牌有按坐标合并、排队与河牌显隐的候选；本家/加杠、岭上和翻宝仍未接入统一队列。
- 官方 CPython 3.12.10 x64 embedded 包位于本树 python312-source-a，SHA-256 4ACBED6DD1C744B0376E3B1CF57CE906F9DC9E95E68824584C8099A63025A3C3，与官方发行 SPDX 的 CPython 包校验值一致；解释器版本检查通过。首次 Get-FileHash 参数使用多算法失败，随后分别核对成功。
- 新增无效占位元数据、重复身份和私有实体负例；rework2-dotnet-c Release 构建 0 警告 0 错误、294/294，XML SHA-256 2776A9CA37B0601542FAC8F5097411A3E5364C49160353C6B897D5E3CCCEE6AE。Presenter/View 尚未 Unity 编译。编码器构建前实时物理与提交余量不足，尚未启动。
- 准备本树候选构建脚本 `python312-source-a/build-encoder-local.ps1`，SHA-256 `8CAD0F80C79FDB215C71677CFDC762B6C7C08595D5CA0F0EBA2B62D9F27FD4C6`；从版本化原脚本仅改工作树根、本任务内工具链及已核验 CPython 路径。实际构建前仍须资源准入，输出不得绕过既定 encoder 和源码包哈希校验。
- 新增同座位公开副露与脱敏暗杠合批、两条脱敏事件争用一个占位的 PlayMode 正负例；待 Unity 编译和运行，尚非通过证据。
- 新增三个对手座位的加杠 Presenter 回归用例，检查原碰仍显示、叠放牌目标显隐、目标几何和重复批次；这些为受控投影测试，尚未经 Unity 编译运行，也不是实际 LocalHost 加杠证据。
- 编码器单作业构建使用 `python312-source-a/build-encoder-local.ps1 -RunRoot build/r5e4a91 -GccBin build/r5gcc4a8c/mingw64/bin`；启动前物理可用约 4.05 GiB、可用提交约 3.97 GiB。输出仅本树，脚本按原 30 秒心跳和有界超时执行；构建及哈希结论待完成。

## 证据矩阵（当前候选，未验收）

表内座位为本家绝对座位 0 时的对手绝对座位。`NOT_RUN` 指本候选从真实 LocalHost 贯通生产投影、Presenter 和实际连续渲染帧尚未取得对应证据；不将旧候选、直接绘制或轨道计数当成该格通过。Windows Player 普通入口及 1280×720、宽屏对照全部尚未取得。

| 类型 | 座位 1 受控 LocalHost 实际帧 | 座位 2 受控 LocalHost 实际帧 | 座位 3 受控 LocalHost 实际帧 | 普通入口真实 AI 实际帧 |
| --- | --- | --- | --- | --- |
| 吃 | NOT_RUN | NOT_RUN | NOT_RUN | NOT_RUN |
| 碰 | NOT_RUN | NOT_RUN | NOT_RUN | NOT_RUN |
| 大明杠 | NOT_RUN | NOT_RUN | NOT_RUN | NOT_RUN |
| 暗杠 | NOT_RUN | NOT_RUN | NOT_RUN | NOT_RUN |
| 加杠 | NOT_RUN | NOT_RUN | NOT_RUN | NOT_RUN |

可追溯的旧候选组件证据仅作线索：`rework1-closed-d/xml/PlayMode-graphics.xml` 有真实 LocalHost 座位 2 吃 `seq=6 ordinal=1` 的单次强制网格重建、后续合法弃牌；另有受控投影的座位 1 吃及三个座位脱敏暗杠，碰和加杠部分是 View 组件用例。这些均不是当前候选连续屏幕帧或 Windows Player 证据。新加入的三个座位加杠和合批回归尚未编译运行。
- 编码器候选构建 `build/r5e4a91` 的 cargo build/vendor/metadata 均 exit 0，源码 HEAD 精确匹配，候选 `libriichi.pyd` SHA-256 `FBD8C492374365D3403FDEC4ADCDA4E5C50EE54776955F7C19CF4F14A5E62392` 不等于 Player 固定 `3267CC2FC76B4B6ADEC3B3802905F17656B73BCEC5E9717DF182EE76B0EAC076`；因此候选不能用于该 Player。候选 PE 时间戳为 2026-12-20 08:04:13 UTC，表明当前构建至少包含时间相关输入，不能据此推断唯一差异。未更改哈希门槛。
- 从 PyPI 版本化元数据核验并下载 NumPy 2.2.6 CPython 3.12 Windows wheel SHA-256 `C1F9540BE57940698ED329904DB803CF7A402F3FC200BFE599334C9BD84A40B2`、ONNX Runtime 1.23.2 wheel `25DE5214923CE941A3523739D34A520AAC30F21E631DE53BBA9174DC9C004435`，解压至本树独立 runtime，Python 实际 import 版本 2.2.6 / 1.23.2；未声明 Player 打包通过。
- 本树独立 Roslyn 语法解析器 `build/v3-motion-6-3-1-20261220/syntax-a` 仅检查 TablePresenter、V3TableView、V3TableGraphic 和两个修改的 PlayMode 测试文件，语法错误 0；不解析 Unity 类型、不代替 Unity 编译或测试。
- 本树 Python 运行时以官方 CPython 3.12.10 和经 PyPI 哈希校验的 NumPy/ONNX Runtime wheel 构成，import 短检通过。Player 默认模型和运行时路径位于其他工作树，未读取其未提交产物；当前编码器哈希仍不符，源码归档与指定哈希也尚未取得。
- `rework2-schedule-red-a`：新增模型回归以当前时刻 1000 安排 1200 开始的岭上，旧调度按未来时刻提前清理当前鸣牌，预期两条实际一条；XML SHA-256 `ECDF237EC44616333AEAD74C78DE89D798364746EED02CB78F284728E2693146`。拆分实际清理时间与计划开始时间后 `rework2-schedule-green-a` 1/1，XML SHA-256 `430C733EE48DF6463D63C85C064693EE23601F554A57F871C3CEDE43F5B2AF7B`；`rework2-dotnet-d` Release 0 警告/错误、295/295，XML SHA-256 `833C329FC0A8F19D160A8A8D5D988CD6EC7E0C73B09CBA5943070A220766B2BD`。自家确认杠后岭上候选轨道按杠落位后开始，未来轨道绘制前隐藏；对应 Unity 正负例尚未运行，混合批次翻宝与剩余动作排序未闭合。
- rework2-metadata-red-a 首败：旧占位带冲突来源且新增另一占位时误匹配，XML SHA-256 B34BDB48BD7BE742E730E44648871FEE3CE404CC68987BE8721CCFBE055EDC38。校验前后全部占位公开元数据后，rework2-dotnet-e Release 构建零警告零错误、295/295，XML SHA-256 956162788F1793A426C56F1319FC5D7669E283488ED041C314641C133AEA58F7；Presenter/View 尚未 Unity 编译。
- 公开副露同一目标被多条不同事件争用时，Presenter 宣言候选也按已标记的冲突目标拒绝；新增对应 PlayMode 负例，尚未编译运行。对手弃牌受控诊断补充计划、排队、启动、首网格、完成和拒绝原因，仅输出公开坐标及阶段；相关测试尚未运行。
- 为同批对手吃、后续合法弃牌和本家摸牌加入按确认坐标合并、队列及等待期间本家摸牌静态隐藏的候选路径；新增受控 Presenter 场景，尚未在 Unity 编译或运行。公共摸牌、翻宝、本家/加杠与更复杂混合顺序仍未闭合，不能据此声明第 2 轮完成。
- rework2-dotnet-f：补充同批对手弃牌与后续本家私有摸牌的独立匹配及越权负例；Release 构建零警告零错误，296/296，XML SHA-256 2A2DC1D4023D5A5C74CCBEDD57D87E58255EA506859264C2B496B4C5654DD1C9。只覆盖模型，新增 Presenter/绘制排队及实际画面尚未 Unity 验证。
- 独立 C# 类型预检使用本树 Unity Bee 旧响应文件的副本，输出重定向到 `rework2-compiler-a/b`，没有写入 Unity Library 或替代正式 Unity 编译。UI 源码编译 exit 0，有既有及可空警告；Table 首次因旧共享 Contracts 插件缺 `DealtRoundOrdinal` 失败，诊断保存在 `rework2-compiler-a/table-diagnostics.log`。将预检引用改为本树 Release Contracts 后，Table 与 PlayMode 测试源码各 exit 0（仍有警告），诊断保存在 `rework2-compiler-b/`。正式共享插件尚未重建，Unity EditMode/PlayMode 和屏幕帧仍 NOT_RUN。

## 第 3 轮返修计划
- 用户独立复核 `review-r3-ea6c5fa2/results.xml`：Release TableModel 296/296、构建零警告零错误；保留既有首败和真实 LocalHost 单次网格证据，不作为屏幕帧验收。
- 先补上一鸣牌期间另一家加杠、同批杠/翻宝/公开岭上/弃牌、先对手鸣牌后本家动作三个负例，按确认坐标实现统一排序与排队，覆盖抢杠、授权失效与抢先。随后跑 .NET、独立类型预检；仅在资源和共享锁准入后重建插件并跑最终 Unity EditMode/PlayMode、受控 LocalHost 连续屏幕帧矩阵。
- 不重建相同编码器输入：本树候选 SHA-256 FBD8C492374365D3403FDEC4ADCDA4E5C50EE54776955F7C19CF4F14A5E62392，不符 Player 固定 SHA-256 3267CC2FC76B4B6ADEC3B3802905F17656B73BCEC5E9717DF182EE76B0EAC076；对应源码归档要求 10C916164AF4DB95DD279C97CF510515A885A1886CCEE609FC20E989F4BD6BB7（以构建脚本实际值为准）。模型要求 SHA-256 9F97E0EF68346FFA147ED3F6B6FA22675E4A503D5F6C1C5D6E4B66630FFE41B0；获准来源待提供。不得放宽校验或读取其他任务未提交产物。
- 本轮起始实时采样物理可用约 1.61 GiB、可用提交约 0.51 GiB，低于 Unity 单 worker 门槛；该采样仅限制当前共享长阶段，不限制非 Unity 开发，实际启动前重新检查。

## 第 4 轮实际工作
- 协议更正：`rework4-projection/results.xml` 通过真实 `TableEventProjection.Project` 验证普通摸牌和岭上仅所属座位可见，其他三座与观战均为 null；Release TableRuntime 构建零警告零错误，定向 1/1，XML SHA-256 `14C4B2F85748743A209C0E66A876DAD1F5ECB29B21478763002C26A858339F89`。此前的 `dotnet test` 返回零但没有生成结果文件或运行测试，不计通过。
- `V3TableView` 为等待中的对手加杠添加独立标识，保留前序轨道和队列、检查公开第四张实体，静态渲染仅隐藏待叠加牌，出队后启动加杠；新增受控 View PlayMode 测试，尚未运行。尚未覆盖 Presenter 排序、抢杠和撤权完整链，不能声明问题修复通过。
- 修改前一版 UI 和新增 PlayMode 用例曾用本树旧 Bee 参数副本独立 C# 类型编译 exit 0、含警告；随后的翻宝等待保护变更未重新编译。Unity 测试及屏幕帧均未运行。最新物理可用 756884 KiB、可用提交 668280 KiB，低于 Unity 准入。

## 第 5 轮中间记录
- 入口模型首败 `rework5-queue-red/results.xml` 1/1 失败，只有翻宝或已有等待项时旧判断未阻止后续动作，SHA-256 `693E9FAF7E89ED4F5AC003AB10E315D4D5544D7DBA35CB3DB9956B1AA9F3FEA5`。新 `V3ConfirmedQueueAdmission.MustWait` 已接入公开鸣牌、暗杠、对手加杠、弃牌及本家摸牌入口；出队加杠失败报告公开拒绝原因，并继续余队。`rework5-dotnet/results.xml` Release 构建零警告零错误、297/297，SHA-256 `C0930337285514CF8C2775172AA66805715E06D7EF8CFEE89FAD2E369670C945`。
- 新增 View PlayMode 用例覆盖翻宝→等待加杠→后到鸣牌及清队；尚未 Unity 编译或运行，模型首败不能证明整条 UI 链通过。Presenter 多加杠、翻宝坐标与所有候选的统一排序仍未完成；生产投影/Presenter 屏幕帧、用户操作抢先和撤权清队仍未取证。
- 最新采样物理可用 1575492 KiB、可用提交 1474196 KiB，低于 Unity 准入；没有启动共享长阶段。固定 Player 依赖仍缺，未重复编码器构建或更改哈希。

## 第 6 轮中间记录
- 本树对手加杠候选按目标分别保留，同目标多条冲突时剔除该目标并禁止相应宣言；不同对手加杠与公开鸣牌/暗杠在 Presenter 按 seq/ordinal 合并。新增生产坐标比较函数及模型测试。仅有等待队列或翻宝时，Presenter 的决策抢先、暂停和授权收束使用 `HasMotionToSettle`，不改变正常出队时的 `HasActiveMotion`。
- `rework6-dotnet/results.xml` Release 构建 0 警告、0 错误，298/298，SHA-256 `C03653113A23B1C4507947301F45957C586F29E19AB38A548868DB521CA335E1`。该测试仅覆盖坐标比较，不证明用户要求的真实候选选择、完整排序或 Presenter 运行。
- 采用本树旧 Bee 参数副本的独立类型预检，最新 UI 和 Presenter 各 exit 0，有警告，日志在 `rework6-compiler/`；不代替正式 Unity 编译。最近采样物理可用 2360992 KiB、可用提交 2564800 KiB，低于 Unity 准入。
- 尚未闭合：本家动作仍优先于合并候选、翻宝仍缺事件坐标和排队；加杠后的部分动作仍受本家动作分支抑制；需真实生产候选红绿、等待期间决策/暂停/撤权、Unity 与 LocalHost/Player 帧证据。当前不可验收。

## 第 7 轮中间记录
- `rework7-added-red/results.xml`：复现同一座位两个原碰分别确证升级时旧单变化索引逻辑拒绝两项，1 项失败，SHA-256 `037B4B5F49DFC48D731825E72BECFB19AC330FF5773DF5B9DA5EE25E60F64527`。新增生产 `V3ConfirmedAddedKan.TryMatch`，按公开事件实体集合和前后副露唯一对应匹配，Presenter 已使用；无匹配、重复原碰与未升级负例拒绝。
- `rework7-dotnet-b/results.xml`：Release 构建 0 警告 0 错误、299/299，SHA-256 `57F47AE6E33850A09BC2D9DCDD83EECC3CD5290C570784563458CFD73D363108`。Presenter 使用本树旧 Bee 参数副本做独立类型预检 exit 0、含警告，日志 `rework7-compiler/table.log`；不代表 Unity 编译或运行。
- 本家鸣牌与前序对手动作的完整排队、翻宝坐标/等待显隐、全部候选统一选择排序及相关真实生产链红绿尚未实现；本次不可验收。实时采样物理可用 2142044 KiB、可用提交 3387584 KiB，低于 Unity 准入；真实 LocalHost 连续帧和 Player 对照未执行。

## 第 8 轮中间记录
- `rework8-mixed-red/results.xml` 正式模型用例复现碰升级与脱敏暗杠合批失败，SHA-256 `76B43BD7BAF635FD4646857F45FB815FB3B8BF0CB88BADF5B77137545285BC00`。新增 `V3ConfirmedMeldReconciliation.PreservesOldMelds`：旧组消失仅允许由唯一同批公开加杠事实对账；重复、缺失或实体冲突拒绝。Presenter 的加杠、公开组和脱敏占位路径接入对账，对手加杠宣言要求相同获准候选。
- `rework8-dotnet-b/results.xml` Release 构建零警告零错误、300/300，SHA-256 `FCEEFCD7904281A932CF7420B964925ECEB4CCAC98FAE5BF0E55ADBAF6E591C7`。Presenter 先前独立类型预检 `rework8-compiler/table.log` exit 0、含警告；其后仅测试源码新增负例，非 Unity 编译。
- 本家鸣牌、翻宝与所有确认动作统一排序和排队、等待时指示牌与高亮隐藏、真实生产链回归仍未完成。本次不可验收。最近物理可用 2830780 KiB、提交可用 4156512 KiB，低于 Unity 物理准入；Unity、实际连续帧及 Player 未执行。

## 第 9 轮验证
- 本轮目标是对手鸣牌→等待加杠→翻宝→弃牌以及前序对手鸣牌→本家鸣牌，翻宝等待时隐藏指示牌及高亮，抢先/撤权安全收束；保留此前首败与真实 LocalHost 单网格证据，不把它作为屏幕帧。
- 翻宝保留 seq/ordinal/index 并加入等待队列；本家鸣牌与本家加杠加入候选排序，等待时保留捕获姿态；`V3ConfirmedTimeline.Order` 供 Presenter 调用。`rework9-timeline-red` 首败 1/1 失败；`rework9-dotnet-c` Release 0 警告 0 错误、302/302。模型用例覆盖候选种类/座位/目标/坐标及冲突，但不证明整个生产投影或实际屏幕帧。
- 短预检物理可用 4915668 KiB、提交可用 6345712 KiB；使用原 `test-v3-phase4.ps1`、共享锁、ForceD3D11、独占 `rework9-unity-target-a`，先重建共享插件，再运行三项新增 PlayMode 定向用例，1200 秒 Unity 超时、30 秒心跳。此为定向候选测试，不是完整验收；锁或资源不可用时按脚本停止，不干预其他进程。
- `rework9-final-dotnet/results.xml`：Release TableModel 构建 0 警告 0 错误，303/303，SHA-256 `5C40B145A1859A171A4CCF5D4ACF4E460A7B5AD293DB2DE2EBE5173E2E109DFF`。它不编译 Unity Presenter/View，也不证明实际屏幕帧。
- `rework9-unity-order-b/xml/PlayMode-graphics.xml`：5/5 定向 PlayMode，SHA-256 `989BA49F5740C407E8E5BAEB1F6B3378A21CD0DEC51E81EF92AD800A2E224080`；`rework9-unity-matrix-b` 为 20/20 受控组件/Presenter 场景，不能当作三座位五类 LocalHost 连续实屏。以上均早于本家弃牌排队和本轮最后的身份核对，不能视作最终候选验证。
- 图形采集 `rework9-gui-localhost` 点击被背景拦截、`rework9-gui-localhost-b` 未收到提交回执，均无截图；已保留失败。测试现已补 Local Lite 上下文，尚未验证。后续尝试启动图形 runner 被当前 PowerShell 执行策略拒绝，Unity 未启动；未改变该策略或机器安全配置。
- 新增 Presenter 合批回归覆盖公开鸣牌→加杠→翻宝→弃牌、等待显隐、重复投影和启动坐标，但仅独立 C# 类型预检通过，未在 Unity 运行。最终源码、决策/暂停/撤权链、三座位五类实际连续帧、普通入口 Player 和双分辨率对照仍待验证。`rework9-compiler-d` 独立编译含警告，不能替代 Unity 编译。
- 另补 Presenter 在翻宝进行且加杠等待、活动轨道数为零时收到决策、暂停和撤权的三个用例，检查立即收束和延时不复活；仅独立类型预检通过，三项均尚未在 Unity 运行。等待中的本家鸣牌/加杠增加剩余手牌实体校验；该修改也尚未完成 Unity 回归。

## 第 10 轮中间记录
- `rework10-handoff-red/results.xml`：模型轨道定向首败 1/1，SHA-256 `798476B3B6DE8D95DEC84AF02C47D453CE26E1F71AC9A5F4E04F131469B16D50`；`rework10-dotnet-b/results.xml`：Release TableModel 构建 0 警告 0 错误、305/305，SHA-256 `E225C1400F6E7231060EDBC2326D0CE1A09F98F92E60B5320808DC144C8AD75A`。模型测试不代表 Presenter 或真实屏幕帧。
- `rework10-projection/results.xml`：Release TableRuntime 构建 0 警告 0 错误、TableVisibilityProjectionTests 21/21，SHA-256 `8FCD0F066EF14A968F7CE9170AC8F204FCD6443469C1F527357789A624B2136E`。
- Presenter 已加入连续快照下排队弃牌与飞行中弃牌被鸣的两个受控回归；捕获、轨道移交、本家弃牌剩余手牌收束及同实体冲突保护已有代码接线。UI、Presenter、PlayMode 源码使用本树 Bee 响应文件做独立 C# 预检 exit 0，含警告；两个新回归及本家收束尚未在 Unity 运行，不能声称产品验收通过。
- 本轮有效 PowerShell 策略仍为 Restricted；仓库脚本入口此前被系统拒绝，未更改或绕过策略。需要能正常执行仓库验证入口的获准环境，才能按原共享锁、准入、超时运行最终 Unity 和受控图形验证。未找到本树可直接替代的 Unity 验证 exe/cmd 入口。
- 14 个重建插件 DLL/PDB 的哈希逐项与本树 Release 输出一致；原任务开始时这些路径干净，现已仅对这 14 个明确的生成文件恢复版本化基线。未跟踪 `ProjectSettings/PackageManagerSettings.asset` 的来源尚不能充分证明，保留未动。后续正式 Unity 阶段须按卡重新构建本树共享插件。
- 三座位五类连续实屏、普通入口 Windows Player、Accepted 对应和双分辨率原型对照仍无完整证据；固定依赖来源缺口与上一轮相同，未放宽哈希。所有历史失败和已有 LocalHost 证据保留。

## 第 11 轮中间记录
- Presenter 将唯一确认弃牌的移交置于授权、生命周期和决策抢先检查之后、活动河槽失效检查之前；移交失败时拒绝该事件。实体争用使用统一坐标拒绝集，宣言与轨道共享；同非零命令版本且坐标更晚的关联动作不入队。
- 新增本家排队弃牌被鸣、本家在飞弃牌被鸣时保留手牌 companion 和无关翻宝的 Presenter 用例，包含连续 Unity 帧的所有权断言；新增两对手争用及本家/对手争用的宣言负例。这些均为受控构造事件，尚未在 Unity 中执行，也不构成真实 LocalHost AI 屏幕证据。
- `rework11-claims-red/results.xml` 是冲突选择器初始桩的定向首败，SHA-256 `06A5A70B6A1466055B54121B3621FA3F15B15281940D7CB8DB5C06641EF3BA2F`；`rework11-dotnet-b/results.xml` Release TableModel 构建 0 警告 0 错误、306/306，SHA-256 `4D177393439B55633E8A18A1EFFB8AE85705C69B240B1642327074B0490CA1B7`。模型结果不覆盖 Presenter 运行。
- 独立类型预检 UI、Presenter 和 PlayMode 源码最终 exit 0、含警告；新增帧断言首次出现局部变量重名的预检失败保存在 `rework9-compiler-d/playmode-r11-final-c.log`，更正后 `playmode-r11-final-d.log` exit 0。此预检不是 Unity 编译或测试。
- 有效执行策略 Restricted，未重复受阻入口或绕过策略；需要可正常执行仓库脚本的获准 Windows 环境，并遵守原共享锁及资源准入。固定哈希 Player 依赖及三座位五类真实连续帧、普通入口和原型对照仍缺；参见第 3 轮记录。插件仍为版本化基线；未确认来源的 PackageManagerSettings 保留未动。

## 第 12 轮中间记录
- `rework12-localhost-a/results.xml` 首败 0/12：受控策略返回 forced，但夹具错误等待 model-applied；SHA-256 `AB53620F146A498F21E4228E8A523FACAB8B6C0498254C343AFF526F3014E653`。更正后 `rework12-localhost-b` 6/12：策略重复选择可用杠，随后改为目标动作仅选择一次，保留失败原件。
- `rework12-localhost-g/results.xml`：Release LocalHost 测试构建 0 警告 0 错误，15/15；SHA-256 `454D298F6227EB2ED6F3D5925DBF855958BD0D48837CFB233F2D18608FA668D6`。三家 Chi/Pon/OpenKan/ClosedKan 均为 seq=2 ordinal=1；AddedKan 座位 1/2/3 分别 seq=15/13/15、ordinal=0；每项均观察到后续 Accepted:Discard。使用生产 LocalHost AI、事件存储和 `TableEventProjection`；暗杠对座位 0 和旁观投影无实体。响应场景的初始弃牌在测试准备阶段由 Domain 执行，使用注入测试时钟推进，不是 TableSession/Presenter 运行或 1 倍速屏幕证据。
- 最终受控源码重跑 `rework12-localhost-h/results.xml` 15/15，SHA-256 `EBAA59466E65E604C68FD2320DD5427B1D1D4B409D43AD2F000A533FBFA0C54E`，并验证后续弃牌公开投影：三家吃/碰下一弃牌均 seq=3 ordinal=0；大明杠/暗杠均 seq=4 ordinal=0；加杠座位 1/2/3 下一弃牌分别 seq=17/15/17 ordinal=0。
- `rework12-chankan-a/results.xml`：真实 LocalHost/TableSession 抢杠终局负例 1/1，确认原碰保留、无加杠提交、无岭上和新增宝牌；SHA-256 `2F0056357DC8E131AC6095A818A6A09BCC00CE212111DF1115130EAEC85A6405`。该结果不证明 Unity 视觉表现。
- 15 项图形矩阵共用 `Assets/Tests/PlayMode/V3ControlledCallFixtures.cs` 的测试牌局与策略，通过测试专用通道接入 LocalHost；使用系统时钟、4 秒玩家时限及每家 AI 2 秒弃牌延迟。采集器在释放 AI 前开始逐渲染帧保留有限内存环，按公开坐标记录接受、排队、启动、首网格、宣言、完成和后续弃牌，失败时另存且不覆盖。C04 原测试亦改为命令前启动采集，取消事件回调时立即要求三轨的断言。所有新图形矩阵、原 C04 点击/回执重验和第 11 轮 Presenter 用例仍为 NOT_RUN；独立 C# 预检 exit 0、含警告，不代表 Unity 编译或屏幕帧。
- `rework9-compiler-d/playmode-r12-matrix.log` 和 `playmode-r12-matrix-b.log` 保存首次响应文件拼接及枚举名错误；更正后 `playmode-r12-matrix-final-c.log` 类型预检 exit 0。Restricted 策略仍未绕过，未重复被拒入口；所需获准执行环境和固定哈希依赖沿用第 3 轮记录。
## 第 13 轮记录

- 对手加杠获准候选在 Presenter 分发时按公开坐标记录一次 `planned`；启动失败记录 `added-kan-inapplicable`，出队不再次计划。新增直接、排队、重复投影、同目标冲突和不可启动的 Presenter 诊断用例，尚未在 Unity 执行。
- 图形矩阵增加可选的实际网格绘制记录，关联公开事件、座位、组和槽；对动态及静态槽位、暗杠匿名背面、加杠原碰与横牌、位移及截图中目标区域变化做断言。这些断言尚未经过 Unity 验证，目标区域像素变化不能单独证明没有被其他画面元素遮挡；等待期和完整遮挡判定仍需实机复核。
- 修正受控初始局：此前 Domain 预先提交弃牌使局版本为 1 而 LocalHost 表版本为 0，普通玩家会话首败 `rework13-session-smoke-c/results.xml` 为 INTERNAL_ERROR。现由 LocalHost 实际提交首张弃牌；`rework13-host-matrix-a/results.xml` 四席 AI、注入时钟 15/15，SHA-256 `8E938E2FA9A3493D84B0A2EE7039C70C07E9507E306843D537C3D306387244A9`。这不是普通入口画面。
- 真实玩家座位 0、系统时钟和 2 秒 AI 弃牌延迟经 TableSession 观察的其余 14 项 `rework13-player-session-b/results.xml` 14/14，SHA-256 `52EA8682023077F90E10777B6A50BA4F02C1863FABEB3F2A8B5915FAF5365512`。各项包含公开鸣牌坐标和后续合法弃牌；仍未经过 Presenter 或屏幕。
- 座位 1 吃玩家弃牌定向用例失败，`rework13-session-chi-c/results.xml` SHA-256 `028BF427DE84FE575096F4297CEA58C896989AD892D1442A0F2A39136418A422`。玩家目标弃牌回执 Applied，公开弃牌匹配，夹具预先核验该吃合法，但 AI 未执行吃。代码核查发现玩家提交的 `RoundCommand.Discard` 未附响应席位，而 AI 弃牌路径显式计算席位；尚未证明全部调用路径及最终根因，未改动规则或权威提交链，故此项仍为任务内未解决失败。
- 本树独立 C# 类型预检 UI、Presenter、PlayMode 的 `rework9-compiler-d/*-r13-c.log` 均 exit 0，含警告；不等于 Unity 编译或测试。`git diff --check` 通过。Restricted 未改变或绕过，正式 Unity、两次 C04 失败重验、15 项连续屏幕帧、同版 Player 和双分辨率对照均 NOT_RUN；第 3 轮记录的获准执行环境及固定哈希依赖来源缺口仍有效。未知来源 PackageManagerSettings 保留未动。
## 第 14 轮记录

- 根因：Local Lite 玩家弃牌/立直提交未带响应席位；Domain 将空值当作无人响应，直接推进。AI 普通弃牌已由 LocalCandidateProvider 按局面和真实振听派生。现在 TableActor 在串行邮箱内、身份/版本和千术活动保护之后、任何弃牌/千术分支之前调用现有服务端提供器，替换弃牌及立直命令的响应席位，保留原请求身份、摘要与时限；已配置提供器时不接受命令提供的响应名单。`TableActor.cs` SHA-256 `31861074B39CE74D7FF93CAE77FF12B461CE99B2340B85030B1D3E1059F1B011`。
- `rework14-chi-a/results.xml` 原人类弃牌座位 1 吃首败转绿 1/1；`rework14-player-b/results.xml` 普通玩家座位 0、系统时钟三座位五类 15/15，SHA-256 `A2E3F2D7D05FB66CEF27A3B3C7A2CEB4FAC38040C96F9A73E15530ADBA1DDD54`。先前 `rework14-player-a/results.xml` 14/15，座位 1 碰超时，SHA-256 `25BD84C276BC34B2298D59013B95857B66A311CFED11636DFF5183C37060E82A`；该项定向及后续矩阵通过，但首轮超时原因未确定，不掩盖该风险。
- `rework14-human-claims-a/results.xml` 额外覆盖同一真实玩家弃牌被三座位碰/大明杠、事件和后续合法弃牌 6/6，SHA-256 `E14903313118DCD6B298B6DB265D9E1343CF027F728A7DF5F30DED599A81CFEE`；`rework14-ai-c/results.xml` 四席 AI 三座位五类 15/15，SHA-256 `BFCA10DD4F3E16ED1A11E155B67757AEB2880F8A2679F79B93327D00158C873E`。这些不是 Presenter 或屏幕证据。
- `rework14-authority-a/results.xml` Actor 新增响应/无人响应、过期命令不派生、外部名单不覆盖、136 实体两例通过；`rework14-runtime-a/results.xml` 千术、振听、响应失效等 145/145；`rework14-host-regression-b/results.xml` LocalHost 候选与千术 26/26；`rework14-domain-a/results.xml` 决策优先与时钟 39/39。`rework14-chankan-b/results.xml` 抢杠负例 1/1，SHA-256 `4638C940197BE0413EAEA09D8277EB4D5E82D3743D2D970EF5B2FCE63BC42895`；`rework14-projection-a/results.xml` 21/21；`rework14-model-a/results.xml` 306/306。LocalHost 与 TableModel Release 构建各 0 警告 0 错误。
- Unity MatrixChi1 夹具仍让真实玩家座位 0 打出目标牌，图形用例现在断言所选为该合法目标；独立 C# 预检 `rework9-compiler-d/*-r14-a.log` exit 0 且有警告，不代表 Unity 运行。有效策略、锁、固定依赖来源及图形证据缺口沿第 13 轮记录；未绕过策略，未触碰未知来源设置。最终 Unity/C04 重验、15 项连续屏幕帧与独立 Player 仍 NOT_RUN。
## 第 15 轮记录

- 修正网格证据漏检：可选 `PublicTileDrawn` 回调现涵盖四家河槽（含玩家座位 0）、排队和在飞弃牌，以及四家公开副露；暗杠匿名背面仍无实体。C04 采集每渲染帧保存这些公开面板记录，按事件对应副露的公开被鸣实体和来源座位回溯核对排队、首帧、运动与落位后的唯一所有权和交接距离；目标位移只取该被鸣实体。通过及失败均拟保存 `public-draws.csv`，但尚未产生新 Unity 实屏帧。
- 测试专用纯 C# `V3ClaimFrameAudit` 检查同实体双显、缺实体或帧、错误座位/事件、交接跳变、目标过早静态出现、未落定以及被鸣牌不动；正例包括缺来源河槽的公开过渡和四个来源座位在途交接。`rework15-model-b/results.xml` Release TableModel 317/317、构建 0 警告 0 错误，SHA-256 `26EF88B5517601FE175E857BCD298939B7C7D8AE4380827D76D37DFEA8382CC0`。这些是合成面板记录的检查器测试，并非 Unity 网格或实际屏幕帧。
- 玩家与四 AI 受控测试的后续弃牌输出改为 `Public:TileDiscarded`，不再将仅观察到的公开事件标为 AI Accepted；玩家吃碰定向 `rework15-session-a/results.xml` 2/2，SHA-256 `45BD7B056E6882590FED2BF8476C84EE92F86DD1449C0A1869111767B49D512E`。LocalHost Release 构建 0 警告 0 错误。
- 本树独立类型预检 `rework9-compiler-d/ui-r15-b.log`、`table-r15-b.log`、`playmode-r15-c.log` exit 0、含警告；不是 Unity 编译。`git diff --check` 通过。有效执行策略仍为 Restricted，不重复或绕过先前受阻入口。最终 Unity EditMode/PlayMode、两次 C04 失败重验、15 项非 batch 实屏连续帧、同版 Player 和双分辨率对照仍 NOT_RUN；获准入口和固定哈希依赖来源仍见前述记录。首轮 `rework14-player-a` 座位 1 碰超时保留，原因未证实。
## 第 16 轮记录

- 四条复核反例并入 `V3ClaimFrameAuditTests`；原检查器首败 `rework16-red-a/results.xml` 1 项失败，SHA-256 `122723FB9C0FF4A29A7FC6B8B6030A8E06FDA194EB5F36310701D0D4B1E203D5`。检查器现记住已显示来源，拒绝确认前消失或提前显示目标、移交后退回来源、落定后恢复动态，并检查所有采集尾帧。此前从未显示河槽的合批正例保留。
- 原复核 `Probe.cs` 复制至本树独立 `rework16-probe-a` 并编译最新检查器：正常和无河槽接受、四条反例分别拒绝，exit 0；`probe.log` SHA-256 `B5EA751351EC2440E694FDA2DCB6D9EFE8333B6BE7A7B1B5A8DD78FEADB264B6`。这证明检查器行为，不证明产品画面发生或消除这些问题。
- 暗杠采集仅比较同一匿名槽位、不同帧的牌背坐标，并使用该对帧检查截图像素；独立负例覆盖单帧四槽和跨帧静止四槽。保留匿名，不记录隐藏身份。C04 明确要求完成后两个渲染尾帧，CSV 成功与失败记录完成帧和实际尾帧；所有已采集尾帧参与被鸣实体检查。
- `rework16-model-a/results.xml` Release TableModel 319/319，构建 0 警告 0 错误，SHA-256 `1C840BB48EEAB6C958CB4FDBBDE83456982AB35C0C0046D5B2786D4832638471`。独立类型预检 `rework9-compiler-d/ui-r16-a.log`、`table-r16-a.log`、`playmode-r16-b.log` exit 0 且含警告，不代表 Unity 编译或运行；`git diff --check` 通过。
- 当前有效 PowerShell 策略仍为 Restricted，未重复或绕过先前受阻入口。正式 Unity Edit/PlayMode、C04 两项失败重验、三座位五类连续实屏、同版 Windows Player 和双分辨率原型对照仍 NOT_RUN；获准执行入口、共享锁/实时资源准入和固定哈希依赖来源见前述记录。未生成新的实屏逐帧证据。
## 第 17 轮记录：矩阵验收入口

- 原通用 PlayMode 默认 batch，矩阵 15 项会 Ignore，且原通用汇总不把全跳过或缺项判失败。新增 `test-v3-phase4.ps1 -OpponentCallGraphicsMatrix`：强制 15 个明确测试名、非 batch 可见窗口、本次独占 `RunRoot/screenshots`、重建共享插件；保留原 Unity 互斥锁、600 秒等待上限、30 秒心跳及 1200 秒默认超时。矩阵模式不改变执行策略、不使用 `-ExecutionPolicy Bypass`，不清理来源未经确认的 Unity 副作用。通用批测的 skip 判据不变。
- 获准 Windows 环境中，从本工作树、尚不存在的输出目录启动，例如：
  `& .\tools\unity\test-v3-phase4.ps1 -OpponentCallGraphicsMatrix -SkipDotnet -SkipEditMode -ForceD3D11 -UnityPath 'D:\game_dev_tools\unity\Editor\Unity.exe' -DotnetPath 'D:\game_dev_tools\dotnet\dotnet.exe' -RunRoot 'build\v3-motion-6-3-1-20261220\matrix-独占新目录' -MutexTimeoutSeconds 600 -HeartbeatSeconds 30 -UnityTimeoutSeconds 1200`
  这是矩阵阶段，不代替最终 EditMode/PlayMode、C04 两项首败重验、Player 或原型对照。启动前须按原卡检查实时资源、共享锁与批准环境；不能使用本机当前 Restricted 策略绕过执行。
- 专用 .NET 门禁 `tools/unity/v3-motion-matrix-gate` 逐名要求 15 项唯一 Passed，分别查验唯一截图目录、连续帧 PNG 和结构、`frames.csv`、`public-draws.csv`、完成/尾帧、五个诊断阶段与首网格事件座位坐标；全跳过、少项、重复、缺帧/证据均失败。Unity 退出码非零仍失败，门禁不会把进程失败改成成功。门禁编译产物放在独占 RunRoot，不放进源码目录。
- 14 个合成门禁正负例 `rework17-gate-b/results.xml` 全通过，SHA-256 `034802D5568330BED32CD9F1D526C74E06A58FA6430C417D6EE66C819031D600`；最终 Release TableModel `rework17-model-c/results.xml` 333/333、构建 0 警告 0 错误，SHA-256 `B09B7ED80AFAE828DFCF81448A49F10F8911CBCBBE0B981EB3D8A3A5B60A7686`。这是合成门禁验证，不是实屏通过。PowerShell AST 解析 0 错误，未执行 runner；当前有效策略 Restricted，Unity 和 Player 各阶段仍 NOT_RUN。
- 本轮首次 gate 构建意外在其源码目录生成 `bin/obj`。清理这两个本轮产物的 Remove-Item 被自动审批策略拒绝（blocked by policy）；已用该目录下 `.gitignore` 防止生成物混入交付，未删除其他文件。后续矩阵入口使用独占 RunRoot 下的 `--artifacts-path`。
## 第 18 轮记录：矩阵门禁绘制与 PNG 返修

- 三个新增正式负例的旧门禁首败保存在 `rework18-red-a/results.xml`：17 项中 3 项失败，SHA-256 `B0CEDC62D26B51396F4BD5578642EA16BA28B340B78DDBD0F8EAB7A6A6893A71`。修复后的目标组按座位、首网格事件坐标和组唯一定位，逐帧检查每槽唯一、实体稳定、运动与落定；加杠等待期间保留三张静态原碰。暗杠仅对目标组在确认后各帧检查匿名，其他公开组不误判。
- PNG 检验对每一帧核对 CSV 尺寸、块 CRC、zlib 解压及 Adler-32、逐行滤波解码和尾部，拒绝损坏数据；目前保守支持 8 位非交错灰度、灰度透明、RGB 和 RGBA，其他合法 PNG 格式会失败而非放行。Unity 实采编码格式尚待正式运行确认。
- 在独占 `rework18-review-probes-a` 从复核原数据复制三份，分别保留损坏 PNG，或先用正常第 3 帧恢复第 4 帧后替换单份 CSV；最终 CLI `gate-final-c.log` 分别 exit 1：`missing-or-invalid-png:4`、`target-slot-count:4:0`、`closed-kan-exposed:3`。另将恢复副本的加杠原碰改为静态后作为合成正例，exit 0；这些不是实屏证据，也没有覆盖复核原目录。
- `rework18-model-c/results.xml` Release TableModel 345/345、0 警告 0 错误，SHA-256 `6B88E87B4D4E832CCC1D8626DD58ED299D49230841EFF5F3A2086B7949BBCB43`；其中门禁正负例覆盖其他公开组、等待中的加杠原碰、CRC 正确但 zlib 或 Adler 损坏、尺寸不符和尾帧缺槽。最终门禁源码 SHA-256 `AA00D0A0A2B08B4E17C74B763905C3CE9FF0580F9A3680117EF9783F7E92FCEB`，独占输出编译 0 警告 0 错误；`git diff --check` 通过。
- 当前有效执行策略 Restricted，未重复受阻的 Unity 入口或改变许可；最终 Unity/C04 重验、三座位五类非 batch 实屏、同版 Windows Player 及双分辨率原型对照仍 NOT_RUN。需要可正常执行原入口的获准环境、共享锁及实时资源准入，Player 固定哈希依赖仍见前述记录。
## 第 19 轮记录：排队槽位门禁

- 复核指出的 `else` 绑定内层 `if` 已由显式花括号修正；仅修改本任务专用矩阵门禁。两种正式排队暗杠重复槽负例在修复前均失败，首败 `rework19-red-a/results.xml` 28 项中 2 失败，SHA-256 `3CEEFBD958A33229A36269FCF5299407DA54E883B71F4B257E5F44FAAAE37D22`。
- 最新门禁直接只读复核四组原样输入，输出独占 `rework19-probe-a`：正常 exit 0，排队额外重复和槽位替换均 exit 1 `queued-duplicate-slot:2`，启动后重复 exit 1 `target-slot-count:3:0`。对应均为合成数据，不表明产品实屏双显。
- 新增排队目标尚未出现、来源河牌和无关公开组正例；保留等待中的加杠原碰正例。Release TableModel `rework19-model-b/results.xml` 348/348、构建 0 警告 0 错误，SHA-256 `666BB4024F4EA9E2AAE375510FF23124ECB5D4097E5D09EA65F8728A5E133F83`；独占目录 gate 构建 0 警告 0 错误，门禁源码 SHA-256 `EF48DA0834CD19B7B276AEC1AF1113187B3A22E2631A7B844C75326B4C471E67`；`git diff --check` 通过。
- 当前执行策略仍为 Restricted，未重复受阻入口。最终 Unity/C04 重验、15 项非 batch 连续实屏、同版 Windows Player 和双分辨率原型对照仍 NOT_RUN；准入及固定依赖缺口沿用第 17、18 轮记录。


## 2026-12-21 第 20 轮外部复验，真实受控画面 0/15，需返修

本次由用户要求当前会话接入已交付材料、执行验证和恢复原审阅。结果取代前述矩阵 NOT_RUN 和外部材料未就绪结论。未改变正式源码、验收断言或持久策略，未批准合入。

- 证据根为本树 build/v3-motion-6-3-1-20261220/resume20-1221/。完整命令见 validation.md，原输入清单 source.csv，报告哈希 evidence.csv。原仓库脚本在专用 powershell.exe -NoProfile -NonInteractive -ExecutionPolicy RemoteSigned -File 进程执行，矩阵子进程继承 RemoteSigned。仅该次验证进程有效，机器和用户策略未修改。保留 Local\MahjongV5P45UnityValidation、原资源准入、超时和心跳。使用新输出目录，不能覆盖本次首败。
- 输入来自已交付的本地单机包，经清单验证复制到本树。打包使用 -EncoderPath build/r5src4a91/libriichi.pyd -EncoderSourceRoot build/r5src4a91 -ModelPath 本树绝对路径/build/r5src4a91/model.onnx，许可在 build/r5licenses4a92。三项哈希与原脚本一致。未覆盖 build/r5e4a91 的不同哈希候选。再次测试前需由 runner 重建共享插件，本次生成版本及 provenance 已另存 compiled，已核实源文件与插件还原至本次验证前状态。
- matrix/xml/PlayMode-graphics.xml（SHA256 A986165E496E88F6F373483D1BF5EC60ED58AC6C3F9A351D3142FF0A12B6C033）为非 batch、受控 LocalHost、真实绘制的失败证据。15 项实跑，0 通过、15 失败、0 跳过。matrix/screenshots 中有 821 张 PNG 和 15 套 frames.csv、public-draws.csv，见 matrix-report.csv。与此前 135 份合成证据区分。测试失败，后续矩阵门禁未运行。
- 12 项停在 C04PlayerCheatScenarioTests.cs:598、957，点击 PassButton 实际射线仅命中背景（topIsBackground=True），须核对候选状态、布局及可点击时序；这 12 项不能直接归因为动画渲染失败。MatrixAddedKan1 与 MatrixClosedKan3 在 :633 的 planned 计数为 0，预期 1，缺完成记录。MatrixChi1 在 :659 检测到 handoff-jump。matrix/screenshots/matrix-1-Chi-failure-2615b9476297471aa38ba8fba1369b9f/ 下 011776.png 和 011777.png 对应实体 19 从 (862.852,551.924) 到 (784.272,510.828)，相隔 67 ms，移动 88.68 设计单位，阈值 45。需核实交接取样和连续性，不能放宽阈值。
- regression/xml 下 EditMode 17/17，PlayMode 46/49。两项 WaitForEndOfFrame 用例切换可见窗口后通过。recheck/xml/PlayMode-graphics.xml 复测三项，2 通过 1 失败。RealLocalHostOpponentChiReachesPresenterAndMotionMesh 在 batch 未确认动画完成，非 batch 在 :842 等待 SubmitAction 回执超时，见 recheck/screenshots。不能据此宣告 C04 通过。
- 尚需针对实测失败返修并重新执行 15 项受控画面及相关回归。当前失败版本没有作为交付候选打包。同版 Windows Player 普通入口和两种分辨率原型对照仍未验收。受控实屏不替代普通入口，不得仅凭合成样本或进程退出码批准。
## 第 20 轮返修候选验证

- 保留 `resume20-1221` 实测 0/15 首败及 821 帧。对弃牌交接候选改为记录上一网格真实绘制姿态，鸣牌首个绘制帧保留该姿态；新增 67ms 主线程延迟的 Presenter 交接断言。响应按钮淡入初值从 0 调整为 0.25，针对场景 `CanvasRenderer.cullTransparentMesh=1` 的首帧射线不可见假设，仍须真实 raycast 和 Applied 回执验证。C04 失败保留公开诊断序列，追踪 planned=0；这些均为候选，原因与效果未经本轮 Unity 验证。
- 独立 C# UI/Table 源码预检 `rework9-compiler-d/*-r20-b.log`、最新 PlayMode `playmode-r20-c.log` exit 0，含警告，不替代 Unity。已校验 `build/r5src4a91/` 三项固定哈希与用户提供值一致。启动前实时采样物理可用约 5.1 GiB、虚拟可用约 8.6 GiB；按已获准 `resume20-1221/validation.md` 的进程级 RemoteSigned 入口、原共享锁、ForceD3D11、30 秒心跳和 1200 秒超时使用独占目录，进程外策略不修改。若锁、资源或进程失败，保留原因与首败，不干扰其他进程。
### 第 20 轮定位复验 a

- `rework20-visible-a` 使用已获准可见窗口入口和新目录，重建共享插件并完成来源检查；PlayMode 2/6 通过。`MatrixChi1` 与 `PresenterFlyingDiscardClaimContinuesFromCurrentPose` 通过，前者真实帧 245 到 246 的被鸣实体坐标均为 (862.852,550.174)，并记录 seq 4/1 的 planned、started、first-mesh、completed。不是 15 项验收。
- `MatrixChi2` 与 `MatrixAddedKan1` 仍在 PassButton raycast 命中背景；此前 alpha 假设未获证实，已撤回。`MatrixClosedKan3` 保存公开诊断 `ambiguous-redacted-placeholder`；`RealLocalHostOpponentChiReachesPresenterAndMotionMesh` 本轮已越过原回执但确认动作未完成。原 XML、图片和诊断均保留。
- 下一候选仅在测试等待下一次真实布局渲染、复核同一合法决策后再执行射线点击；不改操作时限。补充仅订阅时输出的公开副露数量诊断，排查暗杠和加杠实际前后态。真实绘制接续改为同一帧内的多次网格重建均保持首姿态；待重验。
### 第 20 轮定位复验 b 与暗杠投影修复

- `rework20-visible-b` 可见窗口 PlayMode 3/5：真实 MatrixChi2、MatrixAddedKan1、低帧率 Presenter 交接通过；暗杠和原 C04 仍失败。加杠 seq 16/0 已记录公开前后态匹配、planned、queued、started 和完成；一帧布局等待后射线/回执成功，但尚不能外推其他座位。
- 暗杠拒绝诊断为 `before=0:after=0:before-placeholders=0:after-placeholders=0:events=1`。生产 `LocalSnapshotFacts` 原本未填充 `ConcealedMeldFacts`，真实玩家 TableSession 负例 `rework20-closed-red-a` 因公开占位为空失败；现在从权威已成立暗杠仅生成匿名四张占位，`rework20-closed-green-a` 1/1。玩家会话矩阵 `rework20-player-a` 15/15、四 AI `rework20-ai-a` 15/15、投影 `rework20-projection-a` 21/21、抢杠 `rework20-chankan-a` 1/1、TableModel `rework20-model-a` 348/348，Release 构建 0 警告 0 错误。
- 下一步针对修复后的暗杠与原 C04 在新目录重建共享插件并运行可见窗口；原 C04 保留详细公开诊断，不放宽完成断言。候选尚未完成 15 项实屏及 Player 验收。
### 第 20 轮真实矩阵及后续定位

- `rework20-visible-c` 的 `MatrixClosedKan3` 已在可见窗口从匿名公开占位走到 planned、queued、started、first-mesh、completed；原 C04 吃牌仍被决策抢先中断。`rework20-visible-d` 重现该中断，`rework20-visible-e` 则在玩家弃牌回执处失败，均保留。
- 新候选 `rework20-matrix-a` 是真实非 batch 15 项，11 通过、4 失败、0 跳过；门禁手工运行 exit 1，日志在该目录 `logs/matrix-gate-manual.log`。失败为 AddedKan1 planned=0，以及 AddedKan3/OpenKan1/Pon1 各一次逐帧归属或可见性检查失败。此前 0/15 首败与本次各帧均未覆盖。
- `rework20-visible-f` 补充失败帧原因：OpenKan1 的运动牌面一帧高度仅 0.55 设计单位；AddedKan1、AddedKan3、Pon1 该次通过。原 C04 诊断显示旧夹具无实战 AI 弃牌延迟，多个动作在 153ms 内到达、由玩家决策合法抢先。改为在该测试使用实战 2 秒 AI 弃牌与 4 秒玩家时限，未修改生产规则。
- 对向牌面模型回归在修复前运行时 1/349 失败；测试运行器未按请求生成 `rework20-pose-red` 结果文件，不能把该路径当作证据。可复核的实图首败在 `rework20-visible-f` XML，记录 OpenKan1 某帧牌面高度 0.55。随后对公开副露使用旋转坐标插值，Release 模型 349/349。`rework20-visible-g` 4/5：OpenKan1、Pon1、AddedKan3 与原 C04 均通过；AddedKan1 再现 planned=0，其失败帧显示桌面暂停、没有公开绘制。随后以真实 Game 窗口聚焦和状态断言核查可见运行条件。

### 第 20 轮最终候选及普通入口记录

- 首项窗口焦点修正后的矩阵 `rework20-matrix-e` 为 14/15；OpenKan3 未出现目标事件，单独复验 `rework20-visible-j` 通过。场景改为开桌前预载后，`rework20-matrix-f` 首次 15/15、专用门禁通过。以上均是中间候选，保留原 XML 和实帧。
- 首次 Player 全量构建 `build/631r20b` 停在本家暗杠回归。诊断 `rework20-ownkan-f` 确认早期翻宝排在本家暗杠和岭上之前，同一权威状态的决策误清等待中的本家杠；已只对同一状态的等待本家鸣牌应用现有活跃轨道保护，真实新决策仍可抢先。`rework20-ownkan-g` 在 batch 真实 LocalHost 下验证四张杠轨道及相同命令的岭上轨道，1/1；batch 夹具显式使用已有生命周期测试入口，实屏仍检查实际焦点。
- 最新产品源码 `rework20-regression-c` EditMode 17/17、非 batch PlayMode 49/49；`rework20-matrix-g` 为非 batch 三席五类真实 LocalHost 15/15、0 跳过，专用门禁 `MATRIX_GATE_PASS`，XML SHA-256 `179112F4187A89B551FCC6A72804A9FA1C6FB727CC8993A249BD6E01C67EEBFB`，共 531 张 PNG 及 15 套逐帧 CSV。Release TableModel `rework20-model-final/results.xml` 349/349，SHA-256 `A82FCAA72CD6EE85E785C6AF032ACF8685623A535210D55CB6E511FD5D8B1F6A`。本轮真实玩家视角 15/15、四 AI 15/15、投影 21/21、抢杠 1/1 见 `rework20-player-a`、`rework20-ai-a`、`rework20-projection-a`、`rework20-chankan-a`；这些与实屏覆盖分开。
- `build/631r20c` 完整 Windows Player 构建通过，build-only；构建内 EditMode 31/31、16/16，PlayMode C04 8/8、角色 20/20。HEAD `b0979ce3036a45d92f854931cf8b12433764c36e`，冻结 diff SHA-256 `5046177eb80d464dff80c24923f040c6d744fbc21f002bd597514f0bd2397370`，exe SHA-256 `f083b0e879a9298cdcf9933a8f3b4f2b013e13f7d3e51221fc0d756b79e28807`。固定编码器、源码归档、模型 SHA 分别为 `3267CC2FC76B4B6ADEC3B3802905F17656B73BCEC5E9717DF182EE76B0EAC076`、`10C916164AF4DB95DD279C97CF510515A885A1886CCEE609FC20E989F4BD6BB7`、`9F97E0EF68346FFA147ED3F6B6FA22675E4A503D5F6C1C5D6E4B66630FFE41B0`。构建子进程继承获准的 RemoteSigned，已删除脚本硬编码 Bypass；未更改持久策略。
- 同一 exe 普通菜单实际进入随机牌局：`build/r20live1` 为 1280×720，两段各约 60 秒，共 1115 张窗口帧；`build/r20wide1` 为 1680×720，两段各约 60 秒，共 1130 张窗口帧。两次独立隔离数据并正常关闭自有进程；本局公开 AI 日志分别仅记录 58/41 次 `Accepted:Discard` 与 7/4 次 `Accepted:Pass`，没有 `Accepted:Chi/Pon/Kan`。因此这不是实战鸣牌前中后证据，也无法证明该项验收通过。P1 碰牌参考的两种尺寸截图在 `rework20-prototype`；缺同类实战鸣牌片段，不能声称已完成逐场景原型对照。受控矩阵截图和普通入口截图不得混称。
- 后续 `build/r20live2` 菜单已加载但窗口启动时最小化，未进入对局，保留失败记录；`build/r20live3` 恢复自有窗口并在普通入口启用本家电脑托管后开局，日志两次 `Accepted:Pon` 均为座位 0，不是对手鸣牌。采集在第 116 帧因 `CLIENT_OUTSIDE_WINDOW` 中断，按失败保留，不能计作连续实战通过；仅本任务自有进程已结束。
- 三席五类的公开坐标、帧号、时间和后续公开弃牌整理为 `rework20-final-evidence/matrix.csv`；原始 Accepted 验证与图像仍在 `rework20-matrix-g`，摘要不替代原始证据。最新源码、14 个 DLL/PDB 哈希及 provenance 先保存到 `rework20-final-evidence`，随后恢复本轮生成的插件到跟踪基线；未知来源的 `ProjectSettings/PackageManagerSettings.asset` 未触碰。最终 `git diff --check` 通过，执行策略仍为 Restricted；未提交、推送或合并。

## 第 21 轮：对手鸣牌轨迹分离与普通入口复验

- 沿用本工作树、HEAD `b0979ce3036a45d92f854931cf8b12433764c36e` 和第 20 轮未提交候选；不读取其他检出或改动其他任务。复核首败 `review-r21-14711a88/motion-centers.csv` 和 `rework20-matrix-g` 原始 PNG/CSV 保留。已通过的投影、真实点击、交接及隐私边界不重开。
- 本轮先做按真实落组几何和匿名手牌区锚点的起点与路径修正、尺寸相关的三座位正负回归，再以生产绘制帧与专用门禁检查轨迹；最终需同候选 15 项真实 LocalHost 帧、Unity 回归和普通入口两分辨率对手 Accepted 对照，不能用本家托管或单张终态代替。
- 新证据根使用 `build/v3-motion-6-3-1-20261220/rework21-*` 和短路径 Player 输出；固定依赖 `build/r5src4a91` 按原哈希，实时资源准入后使用 `Local\MahjongV5P45UnityValidation`、最多等待 600 秒、30 秒心跳、各 runner 固有超时和取消。原 RemoteSigned 进程级获准入口不修改机器策略。窗口采集只操作本次启动进程，失败保留，不覆盖原结果。
- 真实首败为起点按索引正向展开，而实际落组方向在不同座位可能相反；逐牌裁边进一步破坏队形。`V3PublicCallFormation` 对所有非来牌贡献槽使用真实落组形状的共同平移和整体裁边，被鸣牌继续使用河牌或在途实绘姿态；暗杠仅使用匿名背面。`rework21-formation-red` 旧算法六个三座位正反方向用例失败，修复后 `rework21-model-final` 360/360、Release 0 警告 0 错误，XML SHA-256 `61ACB9017AA624E3E5DE3069EC63696F27654C68E3F3D9B4D48A8B4018B39598`。
- 实屏门禁新增 `formation.csv`：逐帧槽位、牌面尺寸、实际坐标和落点需与绘制 CSV 对账；按落点间距与牌面尺寸判断贡献牌是否过度重叠，拒绝缺失/重叠样本，三座位门禁负例已通过。`rework21-matrix-a` 首跑 1/15，四项 planned=0、十项真实焦点失败，保留证据；资源回升后 `rework21-focus-b` 针对四项 4/4，`rework21-matrix-b` 完整 15/15、门禁通过，532 张实采 PNG，XML SHA-256 `9712D676C76B7BA66E736A04D76603B062324C8D7B6B1B45A414B643F6C3DF77`。四组复审场景中帧及尾帧已查看，具体文件与最小几何比例见 `rework21-matrix-b/formation-summary.csv`。
- `rework21-regression-a` EditMode 17/17、可见窗口 PlayMode 49/49；`build/631r21a` 完整 Player 构建通过，构建内 EditMode 31/31、16/16，PlayMode 8/8、20/20，build-only。HEAD `b0979ce3036a45d92f854931cf8b12433764c36e`，冻结 diff `fc7e19b8455a44a8ee787f457f08f8a21f617a7b86e98769383403894c615c4e`，exe `f083b0e879a9298cdcf9933a8f3b4f2b013e13f7d3e51221fc0d756b79e28807`，实际 UI 程序集 `882AE190F0606D9891A3B5E11C366113A1430042ADA9D904F48782E724301AFF`。Player 构建后仅继续修正外部采集脚本，未改 Player 源码或包。
- 窗口采集器仅处理自有 PID，对最小化、DPI、客户区短暂不一致及窗口句柄变化做有界校验恢复，并记录恢复与重试；异常退出不作为完整采集。`build/r21wide1/minimize-probe2` 实际先最小化同版 Player 再采集 5 秒，51 帧，首帧记录恢复且客户区 1680×720。`build/r21wide1` 普通菜单随机对局中，本人控制、非强制 AI：座位 3 于采集 48.438 秒、状态版本 8 `Accepted:Chi`；帧 470/475/480 在 47.934/48.512/49.067 秒分别为前/中/后，50.424 秒座位 3 状态版本 9 `Accepted:Discard`。同段另有版本 13 的座位 3 吃牌。公开事件见 `public-events.csv`，原始窗口 PNG 和时序见 `frames.csv`；窗口采样最大间隔 223ms，并非逐渲染帧，不能证明无中间丢帧。
- `rework21-prototype-c/comparison.md` 是 P1 本家吃牌分镜和宽屏普通入口对手吃牌的只读对照，标明视角和牌例不同；`rework21-prototype-720` 保存 P1 1280×720 参考。P2 只读补丁未执行，缺 P2 对照截图。`build/r21live1`、`r21live2`、`r21live3` 的 1280×720 多段非强制随机采样均无对手已接受吃碰杠；其中 `r21live1/capture2` 随 Player 提前退出而失败，`r21live2` 主 runner 达总上限按失败收束，不能将短采集或托管本家鸣牌记作实战成功。1280×720 真实对手鸣牌及 P2 对照仍未完成。
- 最新证据摘要、三席五类事件坐标和几何比例、源码及共享插件哈希保存在 `rework21-final-evidence`。本轮重建的 14 个跟踪 DLL/PDB 在留存哈希后恢复到基线，未知来源的 `PackageManagerSettings.asset` 未触碰；`git diff --check` 通过，执行策略仍为 Restricted。未提交、推送或合并。

## 第 22 轮：同版普通入口采样与原型对照

- 沿用 `build/631r21a` 已复核 Player、`rework21-matrix-b` 15/15 和 `rework21-regression-a` 17/17、49/49；不改运动代码、AI 策略或时限，不重跑已认可的矩阵。复核 `review-r22-84d72f6d` 与旧首败保留。
- 新自然随机对局从普通菜单进入，按牌桌合法决策进行本家打牌或过，1280×720 开桌前触发连续窗口采样并记录可公开 AI 接受事实、座位、版本、时间和帧。单局和采集严格有界；自有进程、独占短路径输出，沿用 `Local\MahjongV5P45UnityValidation`、原实时资源门槛、等待 600 秒、30 秒心跳及正常取消。若自然样本未出现，明确缺口，不用受控或本家托管冒充。
- 只读对照 `D:/majiang/build/ui_demo-p2-native-20261217/v3/proof/p1-1570.png` 与 `p1-18510.png`，分别对应原生原型本家碰飞行和大明杠落位；与既有 1280×720 受控对家碰及大明杠相应帧并列。P1 吃牌三阶段与普通入口宽屏/可能获得的 720p 分开标注；P2 的荣和、自摸、立直字效不冒充鸣牌。新输出 `build/v3-motion-6-3-1-20261220/rework22-*`、`build/r22live*`，不覆盖先前证据。

### 第 22 轮结果

- `build/r22live1` 以同版 `build/631r21a/player/Mahjong.exe` 从普通菜单进入自然随机对局，玩家实际操作弃牌，未使用本家托管或强制 AI。座位 3 版本 3 `Accepted:Discard` 为 22,496 ms；座位 2 版本 4 `Accepted:Pon` 为 22,619 ms；该座位版本 5 后续 `Accepted:Discard` 为 24,602 ms。相应公开事件见 `public-events.csv`；客户端 1280×720，窗口帧 216、217、219 分别为来源、运动和落位，完整采样时序见 `frames.csv`。版本是状态版本而非事件序号。
- 窗口采集共 553 张，119–60,038 ms，最大相邻采样间隔 165 ms，几何重试 0；其为有界窗口采样，不能声称逐渲染帧。采集完成后只正常关闭本次自有 Player，runner 记录 `PLAYER_EXIT_0`、`CAPTURED_REQUIRES_REVIEW`。沿用原共享锁、心跳与已获准进程级入口，机器有效策略仍 Restricted。
- 双尺寸对照见 `build/v3-motion-6-3-1-20261220/rework22-comparison/comparison.md`：720p 普通入口自然碰、宽屏普通入口自然吃、两尺寸 P1 吃，以及指定原生 P1 碰/大明杠与 720p 受控对家同阶段分列。原型截图复制品逐项哈希与只读源一致；未运行或修改原型。720p 未取得自然对手吃或杠，不将受控画面冒称自然事件。
- exe SHA-256 `F083B0E879A9298CDCF9933A8F3B4F2B013E13F7D3E51221FC0D756B79E28807`；Player UI DLL `882AE190F0606D9891A3B5E11C366113A1430042ADA9D904F48782E724301AFF`。沿用已独立复核的同版 15/15 实屏门禁与 17/17、49/49 回归，本轮没有改运动代码、AI 或规则，也没有重跑这些已获认可的阶段。首败继续保留；不提交、推送或合并。
