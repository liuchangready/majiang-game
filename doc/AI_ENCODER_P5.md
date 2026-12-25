# LocalAi1300 P5 · 目标牌型对普通动作的调整

2026-12-25。本轮实现方案 A 的普通动作策略 `StrategyA.v1`。默认弃牌和响应让分预算均为 0。0.05 仅用于离线实验，没有设为产品默认值。

## 基线与范围

工作树 `D:/mj-encoder-p5-1225`，分支 `task/csharp-encoder-p5-20261225`。起点为 `D:/majiang` 的 `chore/cleanup-step1-20261110`，HEAD `70f0ddc0c39cfad00df2cc9f1c0117e0a5d9b9c6`。按 `D:/mj-encoder-p4-1225/build/p4-review/files.csv` 校验承接 63 个文件。原树中已修改的 `doc/LONG_VALIDATION_TASK_TEMPLATE.md`、`dotnet/Directory.Build.props` 以及未跟踪的 `.agent_bridge/`、`default.json`、`doc/CHEAT_AI_RL_TRAINING_PLAN.md` 均保留。

## 如何使用

- [GoalStrategyContext](../dotnet/src/Mahjong.Ai/GoalStrategyContext.cs) 绑定单个 SeatFrame。显式策略试验可传入本席授权的 AiShuffleTarget。FromPreparation 校验会话、席和局，只读取确认后的目标，不保留私有余额和其他千术事实。使用 AiShuffleTarget 的命名成员，禁止将不同枚举的数字直接互转。
- [GoalStrategy](../dotnet/src/Mahjong.Ai/GoalStrategy.cs) 只读取同一帧的 [P4 基线](AI_ENCODER_P4.md)。模型看不到目标、预算或其他席的配置。策略无需新增推理，结果保留原候选引用、索引、原因和实际 Q 损失。
- 对普通弃牌只比较弃牌，对吃碰过只比较吃碰过。保护和牌候选、立直、杠、末巡自动过牌及强制动作。每个槽沿用基线的实体优先顺序。目标已不可达、分析不完整、无目标或预算为零时保留基线。
- 以行动后的等效 13 张状态比较 [常规向听](AI_ENCODER_P2.md) Standard 和目标缺口。清一色按万、筒、索分别计算异色张数。大三元、大四喜按所需刻子缺张之和计算。国士按幺九字缺种与对子缺口计算。可行性只看本席可见的剩余上界。固定组占用实体容量，弃牌和鸣牌不改变已见总数。
- 吃碰估值需要宿主提供对应原候选的完整合法后续弃牌集合，含禁打限制。候选不属于该窗口或包含已用于鸣牌的牌时拒绝输入。任何参与比较的吃碰缺失集合或集合为空时，整个响应保留基线。在副本上先选向听最小的后续弃牌，再考虑可行性和缺口。真正的后续弃牌需要重新捕获窗口。
- 只允许目标仍可行、目标缺口严格缩小、常规向听不增加的替代项。缺口收益上限为 1，因此必须满足 `Q(基线) − Q(备选) < B`。以 double 比较，恰好用完让分额度时保留基线。相同收益时依次取 Q 高者、槽号小者。
- currentTime 由宿主提供。窗口有效时返回与权威截止时间同一时基的当前毫秒数，失权、版本变化、局终或窗口关闭时返回 null。策略前后都检查有效期和取消信号。真正提交仍需在权威队列中复核。

```csharp
var context = GoalStrategyContext.FromPreparation(frame, privateView,
    discardBudgetQ, responseBudgetQ, authorizedFollowUpCuts);
var baseline = Local1300V4Encoder.DiagnoseBaseline(frame, runner, token);
var decision = GoalStrategy.Evaluate(context, baseline, currentTime, token);
// decision.Action 属于本帧原候选。此处没有提交或扣费。
```

## 真实模型的合成窗口实验

沿用 P4 的模型、SHA-256 和 ONNX Runtime 1.23.2 CPU。固定种子 150000–150095，96 个不同的普通摸打窗口，每个窗口复用同一组分数，分别评估六种目标。预算为 0 时 576 次均保留原候选。预算为 0.05 时统计如下。

| 目标 | 改选 | 已不可达 | 达到或超过让分限额 | 会退向听 | 无可行的缺口改善 |
|---|---:|---:|---:|---:|---:|
| 清一色万 | 2 | 0 | 14 | 0 | 80 |
| 清一色索 | 0 | 0 | 34 | 1 | 61 |
| 清一色筒 | 1 | 0 | 27 | 0 | 68 |
| 大三元 | 0 | 44 | 5 | 0 | 47 |
| 大四喜 | 1 | 57 | 7 | 0 | 31 |
| 国士无双 | 0 | 9 | 34 | 5 | 48 |
| 合计 | 4 | 110 | 121 | 6 | 335 |

4 次改选的最大实际让分为 0.0385885，逐次核验了原实体、合法掩码、分差、缺口和常规向听。另测两个真实模型响应窗口，清一色万保留过牌，大三元保留碰牌。缺少后续弃牌集合时两者都回到原候选。可控评分的正例另外验证了过牌改吃和过牌改碰。

这批普通手牌没有按目标码牌，同一窗口的六种配置相互关联。4/576 是该样本上改变选择的比例，无法推算单局胜率、目标和牌率或净得点，也不足以选定上线预算。

## 复测及证据

工作树根目录执行以下命令，模型由本机提供。普通单测沿用 [P3 入口](AI_ENCODER_P3.md)。

```powershell
$model = 'D:/path/to/LocalAi1300/model.onnx'
dotnet run -c Release --project dotnet/tools/Local1300Verifier -- $model --goals
dotnet run -c Release --project dotnet/tools/Local1300Verifier -- $model --verify
```

- [真实模型检查](../dotnet/tools/Local1300Verifier/GoalChecks.cs)和[策略单测](../dotnet/tests/Mahjong.Ai.Tests/P5GoalTests.cs)均通过。SDK 8.0.426，Release 编译 0 警告、0 错误。Mahjong.Ai.Tests 711/711，含新增的 27 项。Mahjong.TableRuntime.Tests 533/533。合计 1244 项，0 失败、0 跳过。
- P4 的 737 个窗口复跑通过，离散结果摘要仍为 `DE71FF2C6373E5F5C414FF9D66995BBDDB064B99635C87265D0605374674AE15`。其中 478 个有最终动作的窗口额外验证 B=0 返回同一候选。257 个空交集及 2 个独立子阶段不计作最终动作。
- 忽略目录 `build/p5-review/` 下保留任务卡、goals2、baseline1、ai、table 和 files.csv。新代码未引入 Python 或 Rust。
- 正式编码入口仍为 LayoutUnverified。当前为独立普通决策组件，尚未将策略接到默认单机 AI。付费激活、付费后选牌、宿主提供完整吃碰后弃牌集合、四家轮座对照和实战调参仍需分开验证。未执行 Unity、设备、发行包或 G2 验收。
