# LocalAi1300 方案 A · P3 特征编码与对照

2026-12-25，状态为 **部分实现，LayoutUnverified**。正式入口拒绝输出推理张量。未切换单机 AI、启用策略、修改游戏规则或执行发布。

## 开发基线

- 从 `D:/majiang` 的 `chore/cleanup-step1-20261110`、`70f0ddc0c39cfad00df2cc9f1c0117e0a5d9b9c6` 创建 `D:/mj-encoder-p3-terra-1225`、`task/csharp-encoder-p3-terra-20261225`。原树已有修改 `doc/LONG_VALIDATION_TASK_TEMPLATE.md`、`dotnet/Directory.Build.props` 和未跟踪的 `.agent_bridge/`、`default.json`、`doc/CHEAT_AI_RL_TRAINING_PLAN.md`，全部保留在原处。
- 从同一起点的 P2 工作树复制 P1 和 P2 共 20 个变更文件，逐个复核 SHA-256 一致。方案规格见 `D:/mj-encoder-a-1225/doc/ai-encoder/`。未提交、合并或推送。
- 直接调用 GPT-6.1 Terra 开发框架、动作、前段及预测特征。主任务开发历史、手牌结构、预测计算及独立对照，复核两套程序集。输入仅为本席 SeatFrame。新 C# 代码及日常测试无 Python、Rust、ONNX 或模型文件依赖。

## 读取方式

[诊断入口与行清单](../dotnet/src/Mahjong.Ai/Local1300V4Encoder.cs) 按 1012 行、34 列建立有界缓冲，拒绝缺行、重叠定义和非有限值。每行元数据包含语义、坐标、来源、变换、范围、阶段和证据。布局说明是当前假设。覆盖一个行号并不证明其语义已与训练实现一致。

```csharp
var d = Local1300V4Encoder.Diagnose(frame, EncoderStage.Normal, token);
if (d.WasWritten(row))
{
    IReadOnlyList<float> values = d.ReadRow(row);
}
```

未实现的预测行读取时抛出异常。已计算的稀疏行可合法地全为零。诊断结果只能用于测试，禁止入生产日志。所有行的 Status 均为 LayoutUnverified，即使某个样本写齐所有行也不放行。

| 行号（含两端） | 当前计算和限制 |
|---|---|
| 0–34 | 本席手牌层数、赤五、相对分数、顺位、场局、供托、风与指示牌。极端分数、计数截断及西场仍需专门验证 |
| 35–716 | [历史投影](../dotnet/src/Mahjong.Ai/Local1300V4Encoder.History.cs) 使用本席优先的相对席位。前 6 格和倒序 18 格分别编码，跳席保留空位。时间权重为 exp(−0.2 × 相隔巡数)。弃牌宝牌标记绑定当时已翻开的指示牌 |
| 717–835 | 摸牌计数、已持有与未见宝牌、各席牌河累计、副露、暗杠、可见实体按牌种计数。加杠补到原碰，已鸣牌按实体去重 |
| 836–888 | 手切与立直弃牌、宣言和成立、摸牌前听牌与向听、切牌效果、响应牌及动作。模型单独按不同牌种计算七对子。自家立直成立后缺宣言时切牌向量，875–876 标为不可用。861 仅处理自河振听，877 使用项目荣和役判定。响应部分依赖宿主候选 |
| 891–958、960 | [进张矩阵](../dotnet/src/Mahjong.Ai/Local1300V4Encoder.Forecast.cs) 按每种弃牌重新比较合法牌形距离，分开保持向听与高向听时退向听的进张。13 张使用 960。未见张数只由本席可见信息计算 |
| 889–890、959、961–1011 | 54 行只支持部分状态。已实现门清听牌时的听牌和自摸概率曲线、门清一向听的听牌曲线、特定高向听场景及可确定的单一最优弃牌。两向听以上的多步选择、一般和牌概率、最大及相对期望得点和同分裁决仍需独立证据 |

[候选映射](../dotnet/src/Mahjong.Ai/Local1300V4Encoder.Actions.cs) 保留原索引，支持普通、模拟立直、选杠三个阶段。立直和多种杠须进入次级选择。吃碰优先使用赤五，弃牌优先摸到的实体。TableActor 的牌河按席分组，响应依据 BasicContext.LastDiscard。仅对外部提供的 46 位原生掩码做候选交集，槽 44 禁用，空交集拒绝。末巡过牌例外独立检查。完整的原生合法性推导尚待完成。

## 独立对照

只用自行构造的本席事件调用本机 Balance25 的 PlayerState.update 和 encode_obs(4, kan)。对照二进制 `libriichi.pyd` 的 SHA-256 为 `3267cc2fc76b4b6adec3b3802905f17656b73bcec5e9717df182ee76b0eac076`。未引用、翻译或纳入旧实现源码、上游表和运行时。对照环境留在本机忽略目录，独立开发记录不构成许可或洁净室证明。

[P3SyntheticRound](../dotnet/tests/Mahjong.Ai.Tests/P3SyntheticRound.cs) 构造四席视角、庄家偏移、东南场、相同及不同分数、赤五、多巡摸切和手切。观察者每轮摸切并保留最后摸牌，宿主提供全手弃牌候选。该批只测普通弃牌窗口。按行、列逐元素比较，离散位要求精确一致，连续位的绝对误差上限为 1e−6 + 1e−5 × 参考值绝对值。不计未计算行，保留各批完整分母。

| 独立窗口编号 | 用途 | 窗口 | 已计算行次 | 其中全 1012 行窗口 | 已计算值差异 |
|---|---|---:|---:|---:|---:|
| 1000–1031 | 标定 | 32 | 31,029 | 4 | 0 |
| 26000–26047 | 暗杠差异修复后回归 | 48 | 46,466 | 4 | 0 |
| 37000–37047 | 第二批复核，取 8 个生成固定摘要 | 48 | 46,302 | 1 | 0 |
| 48000–48047 | 最后留出，未用于调整公式 | 48 | 46,684 | 8 | 0 |
| 合计 |  | 176 | 170,481 | 17 | 0 |

每窗至少可计算 958 行，即 0–888、891–958、960。共对照 5,796,354 个元素，另有 7,631 行次不可用。只有 471 个不同行号出现过非零值。全零和已填满的窗口均不足以证明模型兼容。该矩阵不覆盖全部吃碰杠、立直、抢杠、私有换牌、恢复、临时振听或合法掩码。额外手写案例独立测试这些行为中的一部分。

- 首次标定 1003 暴露同牌第四张的七对子口径问题。改为枚举摸入后的模型向听，P2 游戏规则保持原样。26045 暴露宿主省略可暗杠候选时的特征差异。改为另算暗杠特征，宿主合法候选仍受原窗口限制。
- [固定摘要与专项测试](../dotnet/tests/Mahjong.Ai.Tests/P3HistoryTests.cs) 以行优先遍历 958 行，乘 100000、舍入至最近偶数整数、按有符号 Int32 小端计算 SHA-256。保留合成输入算法和摘要，不存整份旧张量。RIVER、CALL、REACH、READY、KAN 分别指牌河、鸣牌、立直、听牌和杠的合成对照或专项测试。
- 本机 `build/p3-cal/` 保留合成对照工具及结果，`cal1.txt`、`hold1.txt` 保留首差，`final-*.txt` 对应上表。旧工具额外展示接口 brief_info 在高向听探针上曾报原生错误，未用于最终矩阵。测试入口修订前的失败记录在 `build/p3-terra/` 和 `build/p3-tail/`。最终源码及证据哈希与逐行统计见 `build/p3-review/source-evidence.csv`、`row-coverage.csv`。

## 组件回归和下一步

.NET 8 Release 实测 Mahjong.Ai.Tests 510/510、Mahjong.TableRuntime.Tests 533/533，合计 1043 项通过，0 失败、0 跳过、0 未运行，构建 0 警告、0 错误。P3 新增 30 项。独立输出见本机 `build/p3-review/ai-release/` 和 `table-release/`。从工作树根复测可运行以下命令。

```powershell
foreach ($suite in @("Mahjong.Ai.Tests", "Mahjong.TableRuntime.Tests")) {
    $out = Join-Path (Get-Location) ("build/p3-review/" + [guid]::NewGuid())
    dotnet build "dotnet/tests/$suite/$suite.csproj" -c Release --artifacts-path "$out/artifacts" -v:q
    if ($LASTEXITCODE -ne 0) { throw "build failed" }
    $dll = Get-ChildItem "$out/artifacts/bin/$suite" -Filter "$suite.dll" -Recurse | Select-Object -First 1
    dotnet $dll.FullName -noColor -result-xml "$out/$suite.xml"
    if ($LASTEXITCODE -ne 0) { throw "tests failed" }
}
```

P3 验收仍需独立标定多步预测的取舍、得点分布与归一化，补齐宣言时点、振听和其他稀有状态，建立原生掩码并按阶段验证全部行。未运行模型推理、单局胜率、Unity、设备或发行包验证。保持现有运行路径。
