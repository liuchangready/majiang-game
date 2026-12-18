# V3 第五期任务卡（进行中）

- 任务：Windows G2 Local Lite 默认 V3 真实牌山与 BeamSwap；执行者 Codex。
- 工作树：`E:/agent-space/thread_20261218_133614_8cb9/worktree`；分支 `mesh/task/thread_20261218_133614_8cb9`；起点 `19bcfcb424fc095bff4a2758e7a5412527ab9ad2`，起始状态干净。用户明确指定此基线。
- 范围：本人授权投影及兼容映射、V3 牌山与换牌界面和交互、相应测试及证据。排除其他工作树、用户实例、规则计费 AI 存档和联网权限的变更；不提交、推送或合并。
- 参考补丁 SHA256：`99DE4D175A4EACDE8C54930BC593BC4441E78875C3EF33B0CB3D7089215A125D`；只作交互与视觉参考。
- 场景分母：用户要求的分页、末巡、杠、空洞、槽类型、实体、赤五、标记权限、盲换、非法选择、取消、保持、超时、重复点击、切局、恢复、身份变化、分辨率及前四期和旧版回归；真实 Windows 玩家操作另列，不用构造投影冒充。
- 前置：Unity 和 .NET 程序存在；当前磁盘可用约 185 GB。Unity 许可及共享锁尚未验证。参考 `tools/unity/test-v3-phase4.ps1` 的互斥锁 `Local\\MahjongV5P45UnityValidation`，最长等待 600 秒、30 秒心跳、Unity 阶段 1200 秒；不得绕锁或操作他人进程。正式验证使用 build 下新的独占目录。
- 阶段：短预检与正负例；实现及组件回归；共享 DLL 与生产链对齐；受控 Unity EditMode、PlayMode、独立 Player 同候选验证；核对证据。未完成前不宣称第五期验收。
- 首败：`dotnet build dotnet/tests/Mahjong.Unity.TableModel.Tests/Mahjong.Unity.TableModel.Tests.csproj --no-restore` 返回 1，NETSDK1004（本工作树缺少 project.assets.json）。还原后方可复验。先前 `dotnet test` 返回 0 但无测试计数，不作为通过。
- 复验：允许还原后 `dotnet build dotnet/tests/Mahjong.Unity.TableModel.Tests/Mahjong.Unity.TableModel.Tests.csproj -v minimal` 返回 0；运行生成的测试 DLL 并以 `-class Mahjong.Unity.TableModel.Tests.WallSlotLayoutTests` 筛选，6 个测试通过、0 失败、0 跳过。该结果仅证明独立分页计算。
- 第 1 轮复核后续：新增独立、默认关闭的 Local Lite 本人槽位投影，区分原有落汗位置开关；携带活山绝对槽号占用、岭上指针、补充数量，未知实体不随投影发送。接入 PlayerTableProjectionMapper、V3Mapper 和初步 V3 面板。活山按绝对槽号减实际最早存留槽计算；缺口不压缩。已加换牌候选 ID 严格匹配、摸牌排除和失权时牌山清理。面板与换牌尚未完成，不能交付。
- 新增实际领域构造：保护首槽、摸走后一槽，证实指针前的保护牌保留且空槽不压缩；并核查默认关闭及私有 contract/wire 的独立开关。TableRuntime 两个相关测试类共 27 通过。TableModel 整程序集共 248 通过（均为构造/组件证据）。测试开发曾有一次 CS0176 编译失败，修正静态 Descriptor 访问后构建和上述复验通过。
- 预检首败：`build/phase5-preflight-7c959c242ca34467a0bba0c1a58c8f43/` 中来源检查报告 `EVIDENCE_MISSING`，包装器正负例通过。执行 `tools/unity/build-shared.ps1 -Configuration Release -DotnetPath D:/game_dev_tools/dotnet/dotnet.exe` 后来源检查在下一次运行通过。
- Unity 短预检：`build/phase5-unity-preflight-19e14b9050d74d15a3c7d2efc4b59f3c/`，锁 `Local\\MahjongV5P45UnityValidation`，运行 172 秒，Unity exit 1、无 XML；日志显示 Bee 启动 IL 后处理进程时 Windows `GetLastError: 1455`。之后可用物理内存约 2–3 GB、可用虚拟内存约 3–4 GB；未更改机器配置或终止其他进程。当前输入已继续变化，先完成实现与短测并确认资源恢复后重新构建共享 DLL 再复验。
- `tools/unity/check-unity-boundaries.ps1` 当前返回 1、24 条，包括现有 asmdef 与策略不一致及现有源引用；未通过。尚未完成基线对照，不能判断全部归因。
- 待办：下拉视觉与连续网格、页面/指示牌/输入完整联动和不同窗口比例；BeamSwap 自动进入及目标页、三槽交互、费用倒计时、确认保持、撤选与往返、权威结果同步及竞争时序；本地端到端权限与生命周期矩阵；全部 Unity/Player 场景及真实单机点击至下一局。上述均为未完成或 NOT_RUN，不能把组件结果写成第五期或 G2 验收。
- 第 2 轮后续与新的首败/复验见 [返修状态](V3_PHASE5_REWORK2_STATUS_20261218.md)。上述待办中部分源码已继续实现，但 Unity 运行证据和实机矩阵仍缺失，尚不可验收。
