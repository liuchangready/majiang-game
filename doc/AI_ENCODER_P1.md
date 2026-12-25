# LocalAi1300 方案 A · P1 本席观察

## 范围与起点

2026-12-25。开发使用 GPT-6.1 Terra 直接执行，工作树 `D:/mj-encoder-p1-terra-1225`，分支 `task/csharp-encoder-p1-terra-20261225`。起点为 `D:/majiang` 的 `chore/cleanup-step1-20261110`、`70f0ddc0c39cfad00df2cc9f1c0117e0a5d9b9c6`。派工时原树有 `doc/LONG_VALIDATION_TASK_TEMPLATE.md`、`dotnet/Directory.Build.props` 修改及未跟踪的 `.agent_bridge/`、`default.json`、`doc/CHEAT_AI_RL_TRAINING_PLAN.md`，这些变更不在本次交付内。设计参考为 `D:/mj-encoder-a-1225/doc/ai-encoder/`，未将其他工作树的修改带入本分支。

P1 负责向后续分析模块交付本席授权数据。普通 AI 的决策和游戏规则沿用现有实现。向听与有效牌分析、模型张量、ONNX 推理、千术评分和单机版替换分别属于后续阶段。此分支的起点未集成 Balance25 的运行时桥接，P1 不涉及清理发行包或变更许可证。

## P2 可以使用的契约

- [ModelTileMapping](../dotnet/src/Mahjong.Ai/ModelTileMapping.cs) 双向转换牌种。模型列按万、筒、索、风、三元排列。三门赤五参与对应五的张数统计，弃牌槽按万筒索为 34、35、36。实体还原需同时使用牌种和副本索引。
- [SeatFrame 和 VisibleHistory](../dotnet/src/Mahjong.Ai/VisibleHistory.cs) 绑定冻结的本席观察和历史。使用原候选列表还原动作。历史下标为本席连续序号。起手 13 张与庄家额外摸牌分开，其他席暗摸无牌面。当前手牌已包含摸牌，不能把 MyDrawnTileId 再计入。
- VisibleCounts 的下标为模型牌种。按物理实体去重，包含当前手牌、公开弃牌、副露和宝牌指示。对每种牌使用 4 减该项只能得到未见张数的上界，不能当作真实牌山余量。决策身份、版本、时间和实体副本号不作为模型特征。

## 调用与恢复

在当前有效的电脑座位普通决策窗调用 [TableActor.CaptureAiSeatFrameAsync](../dotnet/src/Mahjong.TableRuntime/TableActor.cs)。沿用原来的观察准入、控制代次、截止时间和恢复代次检查。只有捕获成功后才将 Frame 交给异步分析。提交时保留 Frame.Observation 的原始对象身份和对应候选，不能重造同值观察来绕过代次检查。

```csharp
TableAiSeatFrameResult result = await actor.CaptureAiSeatFrameAsync(seat, cancellationToken);
if (result.IsCaptured && result.Frame is SeatFrame frame)
{
    // frame.Observation.LegalActions 保持本窗候选顺序
    // frame.History.Events 已按本席过滤
    // frame.VisibleCounts 以模型牌种为下标
}
```

[投影器](../dotnet/src/Mahjong.TableRuntime/AiVisibleHistoryProjector.cs) 在权威队列内沿不可变的局状态前驱链，从起手重建历史。Domain 通过 InternalsVisibleTo 允许 TableRuntime 读取内部前驱，Mahjong.Ai 不持有权威引用。当前实现每次采集从头遍历，尚无端侧耗时或并发压测数据。

- 立直宣言和响应结束后的成立分开记录。抢杠窗公开的第四张牌即进入可见计数，之后按实体去重。
- 落汗及仅预留不写成普通摸牌。预留交付按实际摸牌处理一次。袖里藏花即时更换时修正当次有效摸牌。偷梁换柱的非摸牌交换只向本席记录移出、移入差量。
- 仅当保留足够的前驱和起手证据时可以在恢复后重新捕获。中途冷恢复只给出快照、缺少前驱链时返回 `HISTORY_UNAVAILABLE`。未知事件或未能解释的千术变化为 `HISTORY_UNSUPPORTED`，手牌重建不一致为 `HAND_MISMATCH`。失败时没有可供推理的帧。原普通观察与既有超时流程保持独立。

## 验证记录

执行 .NET SDK 8.0.426、Release 配置。每个项目使用独立测试程序集，以下复核示例从本工作树根执行并新建一份输出。

```powershell
$out = Join-Path (Get-Location) ("build/p1-review/" + [guid]::NewGuid())
foreach ($suite in @("Mahjong.Ai.Tests", "Mahjong.TableRuntime.Tests")) {
    dotnet build "dotnet/tests/$suite/$suite.csproj" -c Release --artifacts-path "$out/artifacts"
    if ($LASTEXITCODE -ne 0) { throw "build failed" }
    $dll = Get-ChildItem "$out/artifacts/bin/$suite" -Filter "$suite.dll" -Recurse | Select-Object -First 1
    dotnet $dll.FullName -noColor -result-xml "$out/$suite.xml"
    if ($LASTEXITCODE -ne 0) { throw "tests failed" }
}
```

| 测试程序集 | 通过 | 失败 | 跳过 | 未运行 |
|---|---:|---:|---:|---:|
| Mahjong.Ai.Tests | 464 | 0 | 0 | 0 |
| Mahjong.TableRuntime.Tests | 520 | 0 | 0 | 0 |

合计 984 项为两套程序集的全部测试，包含已有回归。两次构建均为 0 警告、0 错误。最终日志和 XML 位于本机 `build/p1-review/release-final/`。独立测试中曾发现抢杠窗第四张少计，原始失败保存在 `build/p1-review/melds/`。该用例在修复后通过。仅对组件行为作结论，未运行 Unity、真机、真实模型或胜率实验。

可复核 [AI 观察负例](../dotnet/tests/Mahjong.Ai.Tests/VisibleHistoryTests.cs)、[完整牌种映射](../dotnet/tests/Mahjong.Ai.Tests/ModelTileMappingTests.cs)、[起手与缺失历史](../dotnet/tests/Mahjong.TableRuntime.Tests/AiSeatFrameOpeningTests.cs)、[身份隔离和多巡决策](../dotnet/tests/Mahjong.TableRuntime.Tests/P1ObservationBoundaryTests.cs) 与 [千术后态](../dotnet/tests/Mahjong.TableRuntime.Tests/N1bCheatExecutionTests.cs)。
