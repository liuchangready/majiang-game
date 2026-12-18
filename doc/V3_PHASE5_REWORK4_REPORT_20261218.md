# Windows G2 Local Lite 第五期第 4 轮交付与验证

## 工作范围

- 工作树 `E:/agent-space/thread_20261218_133614_8cb9/worktree`，分支 `mesh/task/thread_20261218_133614_8cb9`，起点 `19bcfcb424fc095bff4a2758e7a5412527ab9ad2`。未提交、推送或合并；未修改其他工作树或用户现有游戏实例。
- Local Lite 本人位置通过默认关闭的进程内 sidecar，按 session、binding、座位、round、state/event/cursor 精确匹配；观战、非 Lite、托管及不匹配不取得侧车。wire schema 未扩展；未知面值仍为牌背，`NOT_VISIBLE` 不用于位置标记。未改动规则、收费、AI 或存档语义。
- 普通牌山支持入口、指示牌、W、Esc、四张一巡、最多十二巡分页与实时余山；保留缺口和绝对索引。只有公开阶段为摸牌且当前座位有效时显示当前待摸座位，其余不预测。第五期使用同一格位几何供绘制和命中。
- 真实 BeamSwap 使用既有预约/提交与权威候选。槽位占用、类型、绝对索引、已翻指示、岭上和补充槽通过统一方法在投影、选择、保留与提交前复核；状态变化使旧按压失效。没有定位时不猜牌位，保留保持原状入口，并可在同一精确快照补齐 sidecar 后恢复。
- 连续牌山网格复用桌面 V3FaceSheet 和 face/edge/back 配色；明牌、赤五、盲牌、金色标记、青色可选及矢量勾选不互相覆盖。顶部入口移出对家手牌命中区域。
- `tools/unity/test-v3-phase4.ps1` 增加独占验证进程 `-ForceD3D11` 和第五期 Player 探针；正常产品入口不依赖这些测试参数。探针只在指定命令行运行，沿用真实单机权威状态与 UI 射线事件。

## 实际验证

- .NET 六套测试 XML：Contracts 152、Client 182、Domain 577、TableRuntime 573、LocalHost 266、TableModel 251，合计 2001 通过；见 `build/phase5-dotnet-990114b4d35a457d9b7f96d28d5abbea/`。本轮 `WallSlotLayoutTests` 另有 10/10。包含非零起点、缺口、实体与槽类型、过期和授权等组件证据；不得把这些写成独立 Player 的稀有分支实机证据。
- 模板完整 EditMode `build/phase5-r4-edit-template-a/xml/EditMode.xml`：141/141。模板 PlayMode 按进程拆分：V3 完整类 `build/phase5-r4-play-v3-full-a/xml/PlayMode-graphics.xml` 23/23；预约组 `build/phase5-r4-play-arming-a/xml/PlayMode-graphics.xml` 2/2；其他八类 `build/phase5-r4-play-template-rest-a/xml/PlayMode-graphics.xml` 149/149，互不重复合计 174/174。
- `build/phase5-r4-play-invalid-a/xml/PlayMode-graphics.xml` 实际运行一例五场景：选中后活山变空、岭上已取、指示翻开、补充槽减少和越界，均清选择、禁确认、保留保持且零命令。`build/phase5-r4-play-receipt-a/xml/PlayMode-graphics.xml` 覆盖构造拒绝回执后重选及成功后不可重放；`build/phase5-r4-play-regression-b/xml/PlayMode-graphics.xml` 3/3 另覆盖过期、控制/offer/选择竞争及对家气泡。
- 真实 LocalHost 编辑器 PlayMode `build/phase5-r4-play-real-beam-next-b/xml/PlayMode-graphics.xml` 1/1：正常单机入口以 GraphicRaycaster 派发点击查看与翻页、预约、触发、选择手牌和目标、确认，观察真实 Applied 回执，继续实际决策至结算和下一 round。截图与简要回执在 `build/phase5-r4-real-beam-shots-b/`。这是编辑器 LocalHost，而不是 Windows Player 或人工鼠标。
- 构造 offer 的红五/普通五、盲换、已翻指示、金标及两种外观/比例截图在 `build/phase5-r4-wall-skin-shots-d/`，是独立构造投影，不是假装自然实机。1280×720 与 1600×600 均已人工查看；最终选中勾选另见真实 Player 截图。
- 独立 Windows Player `build/phase5-r4-player-final-a/pb/player/Mahjong.exe` 构建完成；Unity 报告 0 错误、250 警告。完整构建前置：应用 EditMode 31/31、字体 EditMode 8/8、C04 PlayMode 5/5、角色 PlayMode 20/20。`build/phase5-r4-player-final-a/summary.txt`：第四期正向通过，缺回执、缺 offer、错误实体三个负向按预期识别；第五期正向通过。
- `build/phase5-r4-player-final-a/smoke-phase5/v3-phase3-smoke-result.json` 记录牌山打开、页码改变、预约、真实 offer、选中状态和 Applied 均为 true；两局完成、下一局状态清理和返回菜单均为 true，34 次后续动作完成回执对账。`phase5-real-beam-selected.png`、`phase5-real-beam-resolved.png` 及 `02-table-sweep-t0.png` 在同目录。探针经过真实 Player、真实 LocalHost、权威回执和 GraphicRaycaster 派发的自动点击；并非人手物理鼠标操作。
- `git diff --check` 通过。共享锁、心跳、单进程隔离、独占运行目录和超时见各 `summary.txt` / `runner.log`。D3D11 仅指定于验证进程；未改变机器或产品图形设置。

## 首败与复验

- 上轮 `build/phase5-r3-unity-2234ab31624242e69271560ed3024b5c/logs/EditMode-unity.log:5890` 的 2048×2048 D3D12 纹理分配失败及无 XML 保留；本轮拆组并切换验证进程 D3D11 后获得上述真实 XML。
- 指示牌射线测试 `build/phase5-r4-play-ray-a` 至 `-e` 依次暴露窗口外坐标及同帧激活后图形尚未注册；调整测试视口并等待一帧后 `build/phase5-r4-play-ray-f` 1/1，最终完整 V3 组亦通过。截图辅助器在独立空场景触发 TMP 资源错误的首败 `build/phase5-r4-play-ray-skin-a` 保留，改用实际桌面场景捕获。
- 本地 sidecar 链首败 `build/phase5-r4-play-chain-a` / `-b` 使用默认关闭定位的 riichi 脚本夹具；正式单机入口复验 `build/phase5-r4-play-chain-e` 1/1。弹窗同帧命中首败 `-c`、截图辅助编译首败 `-d`、同帧目标点击首败 `-shots-b` 均保留。
- 真实 BeamSwap PlayMode `build/phase5-r4-play-real-beam-a` / `-b` 为新 UI 同帧射线注册首败，`-c` 收到真实 Applied 后通过；`build/phase5-r4-play-real-beam-next-a` 的托管推进 150 秒未完成，改为真实决策点击后 `-next-b` 完成至下一局。
- `build/phase5-r4-player-full-a` 的长数据路径首败 `LOCAL_HOST_UNAVAILABLE`；短路径 `build/phase5-r4-player-shortpath-b` 能进桌但发现顶部入口覆盖对家手牌；修正位置后 `build/phase5-r4-player-full-b` 正负探针全部通过，最终 `build/phase5-r4-player-final-a` 在更严格第五期验证下全部通过。脚本新增图片校验时曾有 PowerShell `!=` 解析首败，修成 `-ne` 后完整 EditMode 和最终 Player 均成功。

## 边界、未验项与风险

- `build/phase5-r4-boundaries.log` 的静态边界脚本仍报 24 条：已有基线只读对照 `build/phase5-boundary-baseline-8451dd511dd246faaf3b118a0a115d29/` 中 23 条源/asmdef 问题亦存在，剩余一条为当前有编译产物而基线归档无 Library 的元数据检查，不能认定为可比的新源码违规。该独立门禁仍未通过。
- 岭上、补充槽、已取、指示翻开、盲换及越界在可复现构造投影/组件测试覆盖；没有在独立 Player 中自然触发所有稀有杠补组合。实体守恒依据既有领域与运行时测试，未声称每个组合均经过实机。
- 未做人工物理鼠标或真实设备验收；自动化通过真实 GraphicRaycaster 与 UI 命令链，但不能替代人工操作。Player 非默认分辨率的第五期截图由编辑器真实桌面/构造投影提供，独立 Player 正向为 1280×720。Unity 生成包仍有 250 条构建警告，未作为零警告报告。
