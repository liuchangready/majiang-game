# LocalAi1300 P4 · C# CPU 推理和基线动作

2026-12-25。P4 在 Windows x64 上完成合成样本的离线对照。保留 `LayoutUnverified` 和正式 `Encode` 的保护，不切换单机 AI，不发送桌局命令。策略加分关闭。

## 工作树

起点为 `D:/majiang` 的 `chore/cleanup-step1-20261110`，HEAD 为 `70f0ddc0c39cfad00df2cc9f1c0117e0a5d9b9c6`。独立工作树 `D:/mj-encoder-p4-1225`，分支 `task/csharp-encoder-p4-20261225`。创建时按清单核验并承接 `D:/mj-encoder-p34-terra-1225` 的 54 个文件。原树修改的 `doc/LONG_VALIDATION_TASK_TEMPLATE.md`、`dotnet/Directory.Build.props` 及未跟踪的 `.agent_bridge/`、`default.json`、`doc/CHEAT_AI_RL_TRAINING_PLAN.md` 均保留在原处。

## 实现

- [基线决策](../dotnet/src/Mahjong.Ai/Local1300V4Encoder.Baseline.cs)调用既有 C# 编码器，仅对宿主候选和原生掩码的交集评分，禁用槽 44。按最大 Q 取槽，同分取较小槽号，再按原候选顺序、摸切和赤牌偏好还原实体。立直或多种杠需要第二次推理。仅符合末巡条件时允许零推理过牌。普通空交集、非法分数、预算不足和取消均不能产生替代动作。
- [独立适配器](../dotnet/src/Mahjong.Ai.Onnx/Local1300CpuRunner.cs)使用 Microsoft.ML.OnnxRuntime 1.23.2，校验同一份模型字节的摘要、张量合同和固定向量。单次输入是 float32 的 1×1012×34 观察值和 bool 的 1×46 掩码，输出为 float32 的 1×46 分数。CPU 会话串行调用，使用独立缓冲区，支持取消和释放。核心程序集不引用 ONNX。新推理路径无需 Python 和 Rust，仍需要平台原生 ONNX Runtime。
- [专项测试](../dotnet/tests/Mahjong.Ai.Tests/P4BaselineTests.cs)使用可控评分检查候选选择、分阶段推理、末巡过牌、拒绝、取消和异常分数。[验证工具](../dotnet/tools/Local1300Verifier/Program.cs)只运行确定性合成窗口，不接受真实牌谱或在线席位。

## 离线对照结果

| 样本 | 窗口 | 模型给出最终动作 | 末巡直接过牌 | 独立子阶段 | 空交集 | 推理次数 | 合法 Q 数 |
|---|---:|---:|---:|---:|---:|---:|---:|
| [P3.4 原样本](AI_ENCODER_P34.md) | 673 | 414 | 0 | 2 | 257 | 417 | 4852 |
| 900–915 专项 | 16 | 15 | 1 | 0 | 0 | 17 | 31 |
| 独立复核 136000–136047 | 48 | 48 | 0 | 0 | 0 | 48 | 581 |
| 合计 | 737 | 477 | 1 | 2 | 257 | 482 | 5464 |

- 478 个最终动作的原候选索引全部一致，含 455 次弃牌和 1 次零推理过牌。3 个窗口走完两阶段，另有 2 个窗口只核对子阶段。257 个空交集均未调用模型。专项包含限定宿主候选的场景，用来触发立直、杠、吃碰、和牌和红牌等分支。各动作的出现次数不能用于估计实战偏好。
- 482 次推理的阶段、交集掩码和最高分槽全部一致。5464 个合法分数均满足 `abs(C# − 参考) ≤ 1e-5 + 1e-5 × abs(参考)`，最大绝对误差 2.861023e-6。独立复核组最大绝对误差 1.907349e-6。16708 个屏蔽位均为负无穷。全量特征逐元素对照的范围见 P3.4。
- 参考来自本机 Balance25 的 LocalAi1300。模型 SHA-256 为 `9f97e0ef68346ffa147ed3f6b6fa22675e4a503d5f6c1c5d6e4b66630ffe41b0`。旧版 worker.py 摘要为 `0921da96be12bd61228fa4e7bf311c1fbd12a9cc943ed9a3f314d8396342537d`。双方用同版本 CPU 运行时。离线脚本用旧版 libriichi 和 worker 的 predict 或 score 采集分数，从相同实体候选清单独立构建旧版选项。58 个私有换牌样本使用等价可见手牌重建旧版输入，旧版没有直接处理新差量事件。
- .NET SDK 8.0.426，Release 编译 0 错误、0 警告。Mahjong.Ai.Tests 684/684，其中 P4 新增 29 项。Mahjong.TableRuntime.Tests 533/533。共 1217 项通过，无失败或跳过。

## 复测

从工作树根目录运行，模型由本机提供。普通单元测试沿用 [P3 的命令](AI_ENCODER_P3.md)，无需模型。以下三条命令分别运行启动和异常检查、全量离散结果复核、专项 JSONL 导出。

```powershell
$model = 'D:/path/to/LocalAi1300/model.onnx'
$project = 'dotnet/tools/Local1300Verifier'
dotnet run -c Release --project $project -- $model
dotnet run -c Release --project $project -- $model --verify
$out = Join-Path $env:TEMP ("local1300-" + [guid]::NewGuid() + ".jsonl")
dotnet run -c Release --project $project -- $model 900 16 $out
```

启动检查包含固定 Q、立直、多杠、两个普通弃牌窗口、并发、错误模型、维度、非有限值、非法掩码、取消及释放。全量命令按 20 批执行，每批上限 30 秒，全程上限 180 秒，可用 Ctrl+C 取消。将窗口号、结果类别、原索引、选中实体、各阶段最高分槽和掩码按固定顺序汇总。已独立复跑通过，摘要为 `DE71FF2C6373E5F5C414FF9D66995BBDDB064B99635C87265D0605374674AE15`。该摘要不含浮点值。导出每批最多 48 个连续窗口，屏蔽分数经负无穷检查后写为 null，输出文件必须是新路径。

本次全部 Q 的对照依赖本机旧版参考环境，脚本及结果保存在忽略目录 `build/p4-probe/` 的 final-oracle.py、summary.py、release* 和 holdout*。任务卡、构建和复测日志、XML 及文件清单位于 `build/p4-review/`。旧版软件与模型均未加入项目。发布前仍需核对模型分发权和依赖声明。未覆盖全量真实对局、策略收益、实际单机运行时替换、Unity、Android、设备或 G2 验收。
