# 第五期第 3 轮返修状态（未验收）

- 工作树 `E:/agent-space/thread_20261218_133614_8cb9/worktree`，起点 `19bcfcb424fc095bff4a2758e7a5412527ab9ad2`。未提交、推送或合并。
- 牌山面板移到指示牌入口下方，牌格仍使用同一连续网格几何。公开阶段确为摸牌且当前座位有效时，只显示当前待摸座位；其他阶段显示顺序未知，不预测后续归属。
- 保持与确认增加按下时的控制身份、快照、offer 和选择版本绑定，关闭面板、状态或可提交性变化会废止按压；确认和保持仍经过 Presenter 的当前授权及在途检查。
- 定位缺失时展示不含目标牌位的面板和保持入口，禁止确认及 V3 手牌选换；SessionCoordinator 可在完全相同的身份、轮局和版本下重取本机 sidecar，且不会重放可见事件。仅目标槽实际存在、占用并可选时，记录自动定位成功。
- 新增 PlayMode 测试源码：两个视口比例的 GraphicRaycaster 指示牌开关、面板阻挡与相邻格；跨 offer、控制、选择和关面的按压作废；Presenter 真实命令接收器的保持/确认与重复点击；真实本地 SessionCoordinator 到 Presenter 的定位重取链。最后一项使用构造 offer 与真实本地 sidecar，属于隔离构造投影，不是实机换牌证据。以上新增 Unity 用例均尚未执行，不能写成通过。

## 已有和本轮验证

- 之前受影响六个 .NET 测试程序集 XML 在 `build/phase5-dotnet-990114b4d35a457d9b7f96d28d5abbea/`：Contracts 152、Client 182、Domain 577、TableRuntime 573、LocalHost 266、TableModel 251，通过总计 2001。冻结合同曾有两项失败并已修复，首败及复验 XML 均保留。以上不是 Unity 或玩家端验收。
- 本轮 Unity Roslyn 短编译：UI、Table、App、EditMode.Tests、PlayMode.Tests 全部返回 0；最后 PlayMode 增量编译亦返回 0。产物和日志在 `build/phase5-r3-csc-final-2c6556222e4142e5bf039751e970d45d/`。`git diff --check` 通过。
- 本轮直接运行 TableModel 测试 DLL 的 `WallSlotLayoutTests`：10 通过、0 失败、0 跳过；这是纯 .NET 组件检查。
- 受控入口 `tools/unity/test-v3-phase4.ps1`，共用互斥锁 `Local\\MahjongV5P45UnityValidation`，30 秒心跳、1200 秒 Unity 超时，独占输出 `build/phase5-r3-unity-2234ab31624242e69271560ed3024b5c/`。共享 DLL 检查通过；EditMode 退出码 1073741845，XML 缺失，未启动 PlayMode。日志 `logs/EditMode-unity.log:5958` 显示创建牌面纹理时 `d3d12: Unrecoverable GPU device error`，进程崩溃。运行中观察到可用物理内存约 0.7 GiB、虚拟内存约 0.16 GiB；崩溃后分别约 3.7 GiB 和 3.8 GiB。低内存是观测值，不能断言 GPU 错误的唯一成因。
- 历史 Unity 首败 Windows 1455：`build/phase5-unity-preflight-19e14b9050d74d15a3c7d2efc4b59f3c/logs/EditMode-unity.log`；上次复验 Burst ILPostProcessor OutOfMemoryException：`build/phase5-edit-retry-fd9ed4860c1e4defb8617945bc04d057/logs/EditMode-unity.log`。两次均无测试 XML。
- 静态边界基线与当前对照保留在 `build/phase5-boundary-baseline-8451dd511dd246faaf3b118a0a115d29/`：23 项源/asmdef 边界在基线亦存在；第 24 项是仅当前树有的编译元数据，基线归档无 Library，不能视为可比的新增源码违规。

## 未完成与风险

EditMode、PlayMode、独立 Windows Player、真实单机点击换牌至下一局、多分辨率截图、回执与前四期/旧版回归均未取得本轮运行证据。新增命令与会话链测试只编译，可能仍有运行期问题；拒绝回执后权威同步和完整输入竞争矩阵也未完成验证。当前不能声称第五期开发和验证完成。GPU 故障原因或资源恢复得到确认后，按任务卡与受控脚本复验，保留本轮首败；不要以构造投影或短编译替代实机。
