# P3.1 多步听牌与自摸概率

2026-12-25。工作树 `D:/mj-encoder-p31-terra-1225`，分支 `task/csharp-encoder-p31-terra-20261225`，从 `D:/majiang` 当时的 `chore/cleanup-step1-20261110`、`70f0ddc0c39cfad00df2cc9f1c0117e0a5d9b9c6` 建立。原树已有修改 `doc/LONG_VALIDATION_TASK_TEMPLATE.md`、`dotnet/Directory.Build.props` 和未跟踪的 `.agent_bridge/`、`default.json`、`doc/CHEAT_AI_RL_TRAINING_PLAN.md`，全部保留。P3 工作树同一起点的 30 个文件先按 SHA-256 校验后接续。没有提交、推送或修改单机版。

## 状态与入口

[多步诊断](../dotnet/src/Mahjong.Ai/Local1300V4Encoder.MultiStep.cs) 在 P3 诊断的副本上输出 961–977 行听牌概率和 978–994 行自摸概率。每行 34 个牌种列。弃牌窗按牌种展开，响应窗按标量广播。第一个时间点表示当前起至剩余自摸机会用完，其后每行少一次机会。只模拟本席摸打，未考虑他家抢先和牌、放铳、未来鸣牌或千术，不能据此推断实战单局胜率。

```csharp
var forecast = Local1300V4Encoder.DiagnoseMultiStep(frame, EncoderStage.Normal, token);
var status = forecast.ProbabilityStatus;
var turns = forecast.ForecastTurns;
```

保留既有 Diagnose 入口和断言。正式 Encode 仍以 LayoutUnverified 拒绝输出。只在诊断环境调用新入口。先检查 ProbabilityStatus 与 WasWritten。StateLimit 表示本次未产生完整多步预测，只保留基础诊断。NoDrawHistory 表示输入没有摸牌记录。无后续自摸、已和牌及四向听以上按参考协议不展开概率曲线。ChoiceSensitive 表示某些后续弃牌会改变曲线。MultipleIndicators 表示多指示牌条件下可能受到额外的分支排序差异影响。

## 实现及参考来源

Terra 负责递推、整条曲线记忆化与初始单测。主任务实现牌形分析、算分和接线，独立对照后按用户要求参考原版 Rust 修正。P3 阶段仅使用黑盒的记录不适用于本次。参考的是本机 Balance25 安装包 LocalAi1300 目录的 `encoder-source.zip`，SHA-256 为 `10c916164af4db95dd279c97cf510515a885a1886ccee609fc20e989f4bd6bb7`。随包来源记录为 Mortal `0cff2b52982be5b1163aa9a62fb01f03ce91e0d2`，标注 AGPL-3.0-or-later。参考了 libriichi 的 algo/sp、algo/point、algo/shanten、tile、state/agent_helper、state/obs_repr 等模块。没有把 Rust 文件、上游生成表、Python 解释器或二进制纳入新产品及日常测试。该工作有直接源码接触，不能用作洁净室证明。发布前需复核许可及模型权重来源。

- [ForecastShapes](../dotnet/src/Mahjong.Ai/ForecastShapes.cs) 按花色缓存最佳牌形、进张集合与保持向听的弃牌集合。以项目的算分器评估假设自摸，区分门清和副露有无役。立直判断使用本席分数。只使用本席已知和公开实体，假想的摸牌不进入真实牌局。
- [MultiStepForecast](../dotnet/src/Mahjong.Ai/MultiStepForecast.cs) 按手牌、未见张数、手中和未见的赤五状态缓存整条曲线。递归只进入向听降低的摸牌分支，未进张按合计概率处理，随自摸机会递减分母。无役的结构和牌仍计入结束当前等待的张数，但不贡献自摸概率或得点。此处遵循单人预测假设，没有逐张推演未命中牌的组成。
- 续打按截取整数部分后的期望得点比较。同分优先字牌、外侧数牌，再比较牌种顺序，单独保留仅剩一张赤五的情况。后续计入一发、海底、可见宝牌和单张里宝牌的条件分布。首巡双立直只影响根节点得点，不改变该节点的概率。本次不对外提供完整 EV 特征。
- 原版多指示牌使用经验分布。这里另外按未见指示牌的不放回组合计算，未引入其统计表。此分支和项目役种差异仍有待验证。缓存每窗独立，默认上限 262144 个时间点单元。支持取消，超限不发布部分预测。

## 验证记录

独立对照使用已安装的 `libriichi.pyd`、自造 MJAI 可见事件和 encode_obs(4, false)。二进制摘要见 [P3 记录](AI_ENCODER_P3.md)。逐行逐列对照全部 34 行，每值要求绝对误差不超过 1e-6 + 1e-5 × 参考值的绝对值。固定分母包含零曲线，任何缺行单列为未覆盖。

| 牌局输入 | 窗口 | 两条曲线都一致 | 含非零输出 |
|---|---:|---:|---:|
| P3 1000–1031 | 32 | 32 | 23 |
| P3 26000–26047 | 48 | 48 | 34 |
| P3 37000–37047 | 48 | 48 | 39 |
| P3 48000–48047 | 48 | 48 | 30 |
| 新留出 62000–62047 | 48 | 48 | 30 |
| 碰东或一万，0–3 向听，弃牌和响应 | 16 | 16 | 16 |
| 合计 | 240 | 240 | 172 |

共 277440 个元素，22720 个非零输出，34 行均出现非零值。未算入 EV、Q、掩码或最终动作。合成普通窗和碰牌样本不代表所有立直、各杠型、抢杠、手牌差量、恢复及跨平台行为。未运行 Unity、设备、ONNX 或胜率测试。

Release 构建 0 警告、0 错误。Mahjong.Ai.Tests 540/540、Mahjong.TableRuntime.Tests 533/533，合计 1073 项通过，0 失败、0 跳过。新增 30 项，包含 [概率与牌形测试](../dotnet/tests/Mahjong.Ai.Tests/P31CurveTests.cs)、[递推边界](../dotnet/tests/Mahjong.Ai.Tests/P31MultiStepTests.cs) 与 [副露样本](../dotnet/tests/Mahjong.Ai.Tests/P31OpenRound.cs)。日常复测沿用 P3 文档中的两套 .NET 命令，输出选独占目录。

本机忽略目录 `build/p31-probe/` 保留原始探针、open1 和 closed1 首次差异、reference01 的末巡缺行、修正后的 *-final.bin、*.log、*.txt。对照脚本 reference.py 使用上轮隔离目录中的 ref.py。早期仅按和牌率排序时，首批门清和副露共 32 窗口中 17 个完全一致，按源码校正后为 32 个。测试 XML、日志和清单在 `build/p31-review/`。此结论只适用于当前测试输入，未放开正式推理。
