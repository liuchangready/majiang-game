# P3.3 特殊状态、原生动作掩码与整窗对照

2026-12-25。任务从 `D:/majiang` 实际检出的 `chore/cleanup-step1-20261110`、`70f0ddc0c39cfad00df2cc9f1c0117e0a5d9b9c6` 建立工作树 `D:/mj-encoder-p33-terra-1225`，分支 `task/csharp-encoder-p33-terra-20261225`。原树已有修改 `doc/LONG_VALIDATION_TASK_TEMPLATE.md`、`dotnet/Directory.Build.props`，未跟踪 `.agent_bridge/`、`default.json`、`doc/CHEAT_AI_RL_TRAINING_PLAN.md`，原样保留。同起点 P3.2 工作树的 39 个文件已按清单核验 SHA-256 并接续。没有提交、合并、推送或更改单机运行路径。

## 使用范围

GPT-6.1 Terra 实现[原生掩码](../dotnet/src/Mahjong.Ai/Local1300V4Encoder.Mask.cs)、[立直宣言时点](../dotnet/src/Mahjong.Ai/Local1300V4Encoder.SpecialRiichi.cs)、[振听与鸣牌时点](../dotnet/src/Mahjong.Ai/Local1300V4Encoder.SpecialFuriten.cs)及其专项测试。主任务完成[整窗接线](../dotnet/src/Mahjong.Ai/Local1300V4Encoder.Window.cs)、立直后暗杠条件、默听切牌、预测和前段修正、独立标定与复核。仅使用本席可见输入。保留原来的分段诊断和正式 Encode 入口的 LayoutUnverified 保护。

```csharp
var d = Local1300V4Encoder.DiagnoseWindow(frame, stage, token);
var native = d.NativeMask;
var populated = d.AllRowsWritten;
```

- DiagnoseWindow 生成同一窗口的 1012 × 34 个观测值和独立的 46 位原生掩码。AllRowsWritten 仅表示所有行均可读。搜索预算不足时仍可查看原生位及已完成的特征，缺行读取会失败。取消不返回部分结果。另可调用 DiagnoseNativeMask 单独诊断。
- 普通、立直弃牌和选杠三个阶段分别处理。选杠时特征仍保留父窗的普通动作信息，掩码改为可选杠的牌种。弃牌区分赤五与普通五。第 44 位可反映原生九种九牌，宿主交集仍禁止该位。原生允许的动作不能添加到宿主候选。宿主候选必须按相同帧和阶段单独映射并取交集。空交集仍拒绝，末巡例外沿用显式检查。
- 立直成立后只用实际摸牌做预测弃牌，875–876 行重建宣言时手牌。第 877 行考虑剩余摸牌机会、自河、可见张数、有役与已成立立直。接受立直后暗杠仅检查本次摸到的第四张，数牌须保留原待牌。碰、吃刚结束时恢复鸣牌前的听牌和振听。漏和在后续事件到达时生效，另区分无役及抢杠窗口。
- 收益沿用 [P3.2](AI_ENCODER_P32.md) 的单席假设。无后续摸牌或已完成牌形时，整窗诊断按原生和牌可能性取当前得点。前段第 27 行按参考的西场及以后截断处理。未改动游戏规则、牌墙、结算或 AI 出牌。

## 独立对照结果

以本机 Balance25 的 libriichi.pyd 为参考，独立构造公开事件及本席手牌，逐窗调用 encode_obs(4, kan)。立直子窗先在独立参考状态模拟宣言。每窗完整比较 34408 个观测元素与 46 个原生位。离散位逐值相等，浮点容差为 1e-6 加 1e-5 乘参考绝对值。缺行、异常与非有限数均不得计为通过。

| 样本 | 窗口 | 整窗通过 |
| --- | ---: | ---: |
| P3.2 门清 1000–1031，26000、37000、48000、62000、73000 各起连续 48 个 | 272 | 272 |
| 碰东和一万，弃牌及响应，0–15 | 16 | 16 |
| [专项输入](../dotnet/tests/Mahjong.Ai.Tests/P33ReferenceRound.cs) 100–125 | 26 | 26 |
| 新留出 84000–84047 | 48 | 48 |
| 合计 | 362 | 362 |

共比较 12455696 个观测值，最大绝对误差 5.364418e-7。16652 个原生动作位均一致，46 个槽位各有非零样本。9 个窗口的原生掩码全空。1012 行中 552 行出现非零值，另外 460 行只有零值。前段、牌河、公开计数及副露、决策、预测各块分别有 31、329、34、36、122 行出现非零值。

专项包含模拟立直、成立后摸切与过荣、普通同巡振听、多杠子窗、赤五吃碰、大明杠、九种九牌、和牌、低分及西场、立直后暗杠正反例、吃碰后保留旧待牌、岭上自摸与加杠候选。抢杠另有 C# 专项测试。样本 116 暴露已成立立直时按默听役判定的错误，改为判断摸切及振听。碰牌窗口 0、4 暴露过早更新等待，窗口 122、123 进一步验证已听牌时应保留白板单骑。

[整窗回归](../dotnet/tests/Mahjong.Ai.Tests/P33WindowTests.cs) 按行优先将数值乘 10000、取最近偶数整数，按小端 Int32 写入，再追加每位一字节的原生掩码，比较独立参考 SHA-256。该摘要用于离线回归。上述 362 窗口的误差结果来自完整逐值比较。

Release 构建 0 警告、0 错误。Mahjong.Ai.Tests 625/625，Mahjong.TableRuntime.Tests 533/533，合计 1158 项通过，0 跳过，较 P3.2 新增 65 项。复测沿用 [P3](AI_ENCODER_P3.md) 的 .NET 命令和独占输出目录。日常构建和测试无需 Python、Rust、模型或旧版安装目录。

本机忽略目录 `build/p33-probe/` 保存 reference.py、探针工程、spec1、spec3、open1、extra1 等首差与 final-* 原始结果。参考脚本只在离线对照中调用 P3 隔离目录的 ref.py 和旧安装包。首轮构建与专项失败见 `build/p33-mask/`、`build/p33-history/` 等。最终测试日志、XML、行与掩码非零统计及文件摘要在 `build/p33-review/`。

## 未覆盖项

- 含私有手牌替换的事件流、部分待成立立直及未识别的决策边界会显式拒绝。未对复杂连续杠、历史可见张数改变、全部役种和恢复路径作穷举。多张宝牌指示牌的未来收益仍用项目估算。
- 按用户要求直接参考旧安装包 encoder-source.zip 的 state/obs_repr、state/update、state/agent_helper 和 algo/agari 等 Rust 模块。参考身份及摘要见 [P3.1](AI_ENCODER_P31.md)。随包标注 AGPL-3.0-or-later，有直接源码接触，不能作为洁净室证明。发布前应复核许可和权重来源。
- 此处仅验证编码组件。未运行 ONNX、Q 值及最终动作对照、胜率、Unity、设备或发行包验收。
