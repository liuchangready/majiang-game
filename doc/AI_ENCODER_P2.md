# LocalAi1300 方案 A · P2 向听、有效牌和目标缺口

2026-12-25。GPT-6.1 Terra 直接开发了 P2 核心与单元测试，主会话补充交叉验证、桌内测试和进张计算优化。工作树 `D:/mj-encoder-p2-terra-1225`，分支 `task/csharp-encoder-p2-terra-20261225`。从 `D:/majiang` 的 `chore/cleanup-step1-20261110`、`70f0ddc0c39cfad00df2cc9f1c0117e0a5d9b9c6` 创建。沿用 [P1 观察层](AI_ENCODER_P1.md)，将 `D:/mj-encoder-p1-terra-1225` 的 13 个未提交交付文件复制至新树，逐个核对摘要一致。主树的 `doc/LONG_VALIDATION_TASK_TEMPLATE.md`、`dotnet/Directory.Build.props` 及未跟踪的 `.agent_bridge/`、`default.json`、`doc/CHEAT_AI_RL_TRAINING_PLAN.md` 保持原状。

## 使用方法

收到 P1 的有效 SeatFrame 后，在桌内串行队列之外调用。分析只读取冻结观察，不请求额外的牌山、千术或对手私有信息。

```csharp
SeatAnalysis hand = HandAnalyzer.Analyze(frame, cancellationToken);
GoalAnalysis current = GoalAnalyzer.Analyze(frame, cancellationToken);
foreach (var option in hand.DiscardCandidates)
{
    GoalAnalysis after = GoalAnalyzer.AnalyzeDiscard(frame, option.CandidateIndex, cancellationToken);
    // option.Action 保留原候选，option.Shanten 和 option.Draws 对应打出后的状态。
}
```

- [HandAnalyzer](../dotnet/src/Mahjong.Ai/HandAnalyzer.cs) 返回常规、七对子、国士无双和综合向听。−1 为形状完成，0 为听牌。固定面子存在时，两个特殊牌型均不可用，返回 null。形状完成不代替权威和牌、役种与振听判定。
- `CalculateShanten(counts, fixedMeldCount, cancellationToken)` 仅用于纯牌形计算。输入是万筒索、风、三元的 34 维计数，暗手张数加固定组数乘 3 必须等于 13 或 14。只有组数时无法得知固定组占用哪些实体，实际对局使用 SeatFrame 入口。
- [SeatAnalysis](../dotnet/src/Mahjong.Ai/SeatHandAnalysis.cs) 在等效 13 张时给出 Draws。等效 14 张时，只评估本窗合法的弃牌和立直选项，保留原索引、动作、实体及赤五标记。不得用结果列表下标代替候选索引。和牌、鸣牌等其他选项仍由原列表表示。
- 进张仅指摸入能降低综合向听的牌种。剩余上界为 4 减本席已见枚数，区分普通五与赤五，排除已耗尽牌种。弃牌只是从手中移到河里，不能增加上界。自家固定副露限制成牌容量，已公开的他家牌只影响可见上界。因此形式听牌可以没有任何有效剩余，碰东后手中仅余的第四张东也不能再等第五张东。
- [GoalAnalyzer](../dotnet/src/Mahjong.Ai/GoalAnalyzer.cs) 分析清一色三门、大三元、大四喜、国士。Gap 按目标分别表示异色暗手张数、刻子缺张总数、幺九字缺种和对子缺口。IsFeasible 只检查固定面子、目标刻子/幺九字所需的可见剩余等必要条件，无法保证牌山有牌或剩余巡数足够。

## 算法与兼容性

常规牌型按三门数牌和字牌分别生成不超过四组面子和一对雀头的合法组合。起手后只缓存通用的牌形表，含手牌信息的中间结果只保留在一次分析调用内。每个牌种用四层位记录最多四枚，固定组占用容量后，超限的目标形被排除。按面子数和是否有雀头合并四组最小缺张，得到常规向听。

一次摸入至多补一张。因此只有当前最小缺张的目标形才可能在摸入后降低综合向听。所有并列最优形的缺牌种类取并集，再与并列最优的特殊牌型进张合并。最后按可见数量过滤。这样不必为每个候选重新遍历 34 次牌形表。

项目的 [HandDecomposer](../dotnet/src/Mahjong.Domain/Rules/HandDecomposer.cs) 对七对子允许四枚同牌算两对。SevenPairs 和 Minimum 遵循此规则。另提供 DistinctSevenPairs 按七种不同对子计算，留给 P3 对照，不参与当前规则判断。P2 没有确认证明原模型实际采用哪一种口径。

## 验证

| Release 项目 | P1 通过 | P2 新增 | 最终通过 | 失败或跳过 |
|---|---:|---:|---:|---:|
| Mahjong.Ai.Tests | 464 | 20 | 484 | 0 |
| Mahjong.TableRuntime.Tests | 520 | 9 | 529 | 0 |
| 合计 | 984 | 29 | 1013 | 0 |

两套程序集构建均为 0 警告、0 错误。按 [P1 的复核命令](AI_ENCODER_P1.md) 在 P2 工作树执行，将输出目录换成新的 `build/p2-review/<run-id>`。本机本次记录位于 `build/p2-review/release-final/`。

- [单元测试](../dotnet/tests/Mahjong.Ai.Tests/P2HandAnalysisTests.cs) 覆盖特殊牌型、四枚边界、取消、非法输入和候选身份。
- [独立对照](../dotnet/tests/Mahjong.Ai.Tests/P2ShantenReferenceTests.cs) 对 480 副单花色或全字牌手牌枚举完整目标形核对距离，固定面子数覆盖 0 至 4。混合手牌及特殊等待与现有规则引擎比较。
- [桌内测试](../dotnet/tests/Mahjong.TableRuntime.Tests/P2SeatAnalysisTests.cs) 通过实际 TableActor 生成 P1 输入，核对赤五、指示牌、他家碰耗尽、自家副露、暗杠、国士十三面、打出目标牌后的可行性，以及同一窗口全部 14 个候选逐张试摸结果。
- 本机 .NET 8 Release 单例微测使用上述 14 种不同弃牌的固定输入。预热后 25 次调用中位 5.57 ms，首调用 45.95 ms，14 项有效上界之和为 643。本机复核程序与日志位于 `build/p2-review/bench-final/`。只计 HandAnalyzer.Analyze，未包含桌内采集、模型、目标评分或设备开销，不能作为通用延迟承诺。

沿用 P1 冷恢复缺历史时拒绝采集的边界。未改动默认 AI、规则或原发行包。尚未做 P3 的 1012 行编码、模型接入、真实胜率或 Unity 设备验收。
