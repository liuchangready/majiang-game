# 第五期第 2 轮返修状态（未验收）

基线：`19bcfcb424fc095bff4a2758e7a5412527ab9ad2`；工作树 `E:/agent-space/thread_20261218_133614_8cb9/worktree`，分支 `mesh/task/thread_20261218_133614_8cb9`。未提交。这里的结果不代表 G2 或上线验收。

## 改动与权限

- Local Lite 采用默认关闭的本地 sidecar，权威 actor 同一捕获产生本人槽位；通过会话、座位、绑定、轮局、状态、事件和游标精确匹配，匹配失败即不显示。Sidecar 不带未知牌实体，观战和未启用的非 Lite 通道取不到。已移除对冻结 protobuf schema 的改动。
- V3 牌山采用一个背景网格，绘制与按钮定位使用相同的槽位矩形；活山使用绝对槽号，显示空洞，特殊槽区分宝、里、岭、补。授权落汗、可选框和选中反馈各自保留。
- V3 换牌与旧弹窗分开，使用当前有效 offer，自动定位候选、支持选手牌/目标、撤选、保持、确认、收起和返回；状态展示费用、余额和剩余时间。选择按槽类型、索引、候选 ID、实体以及控制/会话绑定重新核验。超时、失焦、托管、断线和在途状态清理候选显示。旧版仍使用原弹窗。
- 这些是源码实现，不代表相关 Unity 交互、视觉或真实 Player 已验证通过。

## 已执行验证

下列计数来自实际 xUnit v3 直接执行，XML 在 `build/phase5-dotnet-990114b4d35a457d9b7f96d28d5abbea/`；结果为组件及构造/本地通道证据：

| 套件 | 结果 | 证据 |
|---|---:|---|
| Contracts | 152/152 | `contracts-repaired.xml` |
| Client | 182/182 | `client-sidecar.xml` |
| Domain | 577/577 | `domain.xml` |
| TableRuntime | 573/573 | `runtime-sidecar.xml` |
| LocalHost | 266/266 | `localhost-sidecar.xml` |
| TableModel | 251/251 | `tablemodel-sidecar.xml` |

新增测试包含保护牌后的真实活山空洞、本地位置开关、精确侧车身份与快照绑定、观战及默认关闭、冻结快照超时、托管和重连、不同实体/槽类型/候选 ID。新增 Unity EditMode 与 PlayMode 测试已编译但未运行。

共享 DLL 由 `tools/unity/build-shared.ps1 -Configuration Release -DotnetPath D:/game_dev_tools/dotnet/dotnet.exe` 生成，`check-shared-plugins.ps1 -Configuration Release` 通过。使用 Unity 生成的响应文件及编译器作独占目录短编译，UI、Table、App、EditMode.Tests、PlayMode.Tests 均返回 0；原始输出在 `build/phase5-csc-sidecar-recheck-6de5702fce58413aa27ca46e2c624547/`。这是编译预检，并非 Unity 测试结果。

## 首败、复验与边界

- 旧方案更改 protobuf 后 Contracts 152 项中 2 项失败，原件为 `contracts.xml`（SHA256 `7C8BE5DB09DA837DA62077370FF8808D81DC55BE51B2ECBFE3ED9B1DF0370B95`）。移除 schema 变更并改为 sidecar 后，`contracts-repaired.xml` 152/152（SHA256 `2E7E8841CBFAC6671E6291EB43922C21562DEC30AF36CC13CD71176E187A723D`），没有修改冻结断言。
- sidecar 首次短编译因 `LocalWallPositionView` 缺少命名空间失败，原件 `build/phase5-csc-sidecar-6d822b5a619c4046970e41981ad59973/App.log`；限定命名空间后上述五程序集短编译通过。
- Unity 初次失败见 `build/phase5-unity-preflight-19e14b9050d74d15a3c7d2efc4b59f3c/logs/EditMode-unity.log`：Windows 1455。输入变化后的复验见 `build/phase5-edit-retry-fd9ed4860c1e4defb8617945bc04d057/logs/EditMode-unity.log`：Burst IL 后处理 `OutOfMemoryException`，退出 1，无测试 XML。该日志 SHA256 `5929D85BF59D5E5E82AE6943FB2348FDA42DFF4031BA9BA235036BC8EE0FCCD4`。复验时可用物理内存一度约 0.6 GB，未终止他人进程或修改机器配置。
- 静态边界当前 24 条失败；指定基线只读归档的源码/asmdef 检查为相同 23 条。第 24 条为当前已编译程序集的元数据错误；基线归档无已编译程序集，元数据检查 NOT_RUN，不能把它判定为基线通过或新增。对照记录在 `build/phase5-boundary-baseline-8451dd511dd246faaf3b118a0a115d29/`。

## 未完成和风险

Unity EditMode、PlayMode、独立 Windows Player、真实单机点击查看/翻页/预约/触发/选换/继续到下一局、分辨率截图、回执和前四期及旧版完整实机回归均未运行。新 sidecar 的 Unity 会话接线、输入层、网格视觉和整个换牌闭环尚无真实运行证据；因此第五期仍为 **未完成 / 不可验收**。资源恢复后须使用受控入口重新冻结当前输入并执行全部矩阵，保留上述首败；不能用本报告的组件或编译结果替代。
