# P3.2 期望得点与弃牌特征

2026-12-25，在 `D:/mj-encoder-p32-1225` 的 `task/csharp-encoder-p32-20261225` 分支开发。起点为任务启动时 `D:/majiang` 的 `chore/cleanup-step1-20261110` 分支，HEAD 为 `70f0ddc0c39cfad00df2cc9f1c0117e0a5d9b9c6`。原树中已有修改的 `doc/LONG_VALIDATION_TASK_TEMPLATE.md`、`dotnet/Directory.Build.props` 和未跟踪的 `.agent_bridge/`、`default.json`、`doc/CHEAT_AI_RL_TRAINING_PLAN.md` 均保留。从同起点工作树 `D:/mj-encoder-p31-terra-1225` 接续 37 个文件，接续前后核对 SHA-256。没有提交、合并或推送。

## 诊断入口

```csharp
var d = Local1300V4Encoder.DiagnoseExpectedValue(frame, EncoderStage.Normal, token);
```

[诊断实现](../dotnet/src/Mahjong.Ai/Local1300V4Encoder.MultiStep.cs) 与 P3.1 共用一次搜索。原有 Diagnose 和 DiagnoseMultiStep 入口保留。正式 Encode 继续以 LayoutUnverified 拒绝推理。先检查 ProbabilityStatus 和 WasWritten。没有摸牌历史或搜索超限时只保留基础诊断，取消时抛出异常。默认每窗口最多 262144 个时间点单元。多张宝牌指示牌且假设立直时标为 MultipleIndicators。

| 行号 | 输出 |
| --- | --- |
| 889、890 | 当前最大期望得点分别除以 100000、30000，上限为 1，每行广播至 34 列 |
| 959 | 不退向听的候选中按未见有效张数选弃牌。同张数按字牌、从外到内的数牌及赤五优先级处理。响应窗口为零 |
| 995–1011 | 17 个时间点的期望得点除以当前最大值，上限为 1。当前最大值小于 1 分时相对曲线全部为零。弃牌窗按牌种展开，响应窗广播 |

[搜索](../dotnet/src/Mahjong.Ai/MultiStepForecast.cs) 按进张种类和首次进张时点以单精度累加收益。后续弃牌比较期望得点的整数部分，听牌和自摸概率递推保留双精度。[算分](../dotnet/src/Mahjong.Ai/ForecastShapes.cs) 使用项目的手牌和算分器，考虑可见宝牌、赤五、假设立直、一发、海底及首巡双立直。首巡双立直只作用于当前即可立直的根节点。无后续摸牌或手牌已经完成时，若本席可和，使用不加里宝、本场及立直棒的当前和牌自摸合计点数。末巡荣和也取自摸合计，仅用于特征，权威端结算未变。

例如合成窗口 1006 的西和北在第 995 行均约为 0.99963，四万约为 1。第 959 行选择西。此预测只模拟本席未来摸打，不能据此估算四家对局胜率。

## 验证

本机旧版 libriichi.pyd 通过 encode_obs(4, false) 独立生成参考值。使用 [P3.1](AI_ENCODER_P31.md) 的 240 个普通阶段窗口及新增的 48 个留出窗口。每窗比较 889–1011 共 123 行、34 列。891–960 要求逐值相等，浮点值允许绝对误差 1e-6 加参考绝对值的 1e-5 倍，缺行算未覆盖。

| 输入 | 窗口数 | 全部 123 行通过 | 最大得点非零 | 相对曲线非零 |
| --- | ---: | ---: | ---: | ---: |
| 碰牌及响应 0–15 | 16 | 16 | 12 | 12 |
| 门清 1000–1031 | 32 | 32 | 22 | 22 |
| 门清 26000–26047 | 48 | 48 | 32 | 31 |
| 门清 37000–37047 | 48 | 48 | 33 | 32 |
| 门清 48000–48047 | 48 | 48 | 29 | 29 |
| 门清 62000–62047 | 48 | 48 | 27 | 26 |
| 新留出 73000–73047 | 48 | 48 | 34 | 34 |
| 合计 | 288 | 288 | 189 | 186 |

全部 1204416 个元素最大绝对误差 5.364418e-7。P3.2 的 20 行共 195840 个元素逐值相同。959 行有 274 个非零窗口。953、955、956 行在此批只有零值。首轮 239/240，窗口 1006 两列超差，调整单精度累加次序后通过。原始结果及初次差异保留在本机忽略目录 `build/p32-probe/` 的 open1、first*、precision 和 verify* 文件。reference.py 使用 P3 隔离工作树的 ref.py，旧版 Python 和 Rust 仅供离线对照。

[20 项新增测试](../dotnet/tests/Mahjong.Ai.Tests/P32ExpectedValueTests.cs) 涵盖并列进张与最大得点分离、门清与副露、低分、无役、首巡、末巡荣和、已和牌、预算及取消。Release 构建 0 警告、0 错误，Mahjong.Ai.Tests 560/560，Mahjong.TableRuntime.Tests 533/533，合计 1093 项通过，无失败或跳过。按 [P3 的 .NET 命令](AI_ENCODER_P3.md) 可独立复测。本机 `build/p32-review/` 保留 ev01 测试集合类型编译错误、ev02 样本 15 期望值抄录错误及修正后日志，最终 XML 位于 final-ai 和 suite-Mahjong.TableRuntime.Tests。

## 限制与来源

按用户要求直接查阅 Balance25 的 encoder-source.zip 中的 Rust 源码，涉及 algo/sp、state/agent_helper、state/obs_repr、state/update、tile 等。来源、文件摘要及 Mortal 版本见 [P3.1 记录](AI_ENCODER_P31.md)。随包标注 AGPL-3.0-or-later，不能作为洁净室实现证明，发布前应复核许可与权重来源。没有将 Rust、Python 或上游经验表纳入 C# 产品及日常测试。

多张指示牌仍用未见牌组合估算，原版按经验分布处理。上述固定样本未验证该分支、全部役种及杠牌、立直、振听等特殊阶段。完整输入布局、原生掩码、模型推理和最终动作仍待验收。未运行 Unity、设备、发行包或胜率测试。
