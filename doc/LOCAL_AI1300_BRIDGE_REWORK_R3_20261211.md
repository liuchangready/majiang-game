# Local Lite 1300 第三轮复核返修：未完成

工作树 `E:/agent-space/thread_20261211_215748_e682/worktree`，分支 `mesh/task/thread_20261211_215748_e682`，HEAD `70f0ddc0c39cfad00df2cc9f1c0117e0a5d9b9c6`，改动未提交。继承独立复核 `build/ai1300-review-r3-4aac39f7004c48d9aee12ef943094aa6/verification.txt`；不改原工作区、其他工作树或旧 Player。指定模型 SHA-256 `9f97e0ef68346ffa147ed3f6b6fa22675e4a503d5f6c1c5d6e4b66630ffe41b0`。以下是全部已知遗留项，不是通过声明。

## D-1-01 / BLOCKER：产品入口未证明

- **位置**：`unity/Mahjong.Unity/Assets/Scripts/App/LocalTableChannelFactory.cs`、`GameBootstrapper.cs`。
- **复现**：按下方“构建与同包”命令执行；最近一次构建原件为 `build/6583fa9d1b604e2791b1db4d7af45153`。
- **实际 / 期望**：Windows Local Lite 的默认入口代码已绑定策略；由于没有新 Player，三个 AI 座位各有一次模型选择和权威接受、强制动作/回退分计及其他模式隔离均未完成产品端验证。期望上述断言在同一新包中成立，且不增加选择项。
- **修复映射**：保留现有产品入口；本轮额外区分 `ORDINARY_FALLBACK_APPLIED` 和 `ORDINARY_FALLBACK_NOT_APPLIED`，按权威提交结果记录。组件 fault 探针检验回退实际接受，不能作为 Player 证据。
- **剩余修复及验收**：完成新 Player 并按正常开局路径核验包内模型身份、三个对手座位推理/应用、强制/回退及延迟，确认其他模式和千术配置隔离。

## D-1-02 / BLOCKER：压缩恢复和千术/牌局覆盖不足

- **位置**：`dotnet/src/Mahjong.LocalHost/LocalMortalRequestSource.cs`、`LocalTableRuntime.cs`、`dotnet/src/Mahjong.LocalHost/LocalTableStore.cs`、`dotnet/src/Mahjong.Domain/RoundStateMachine.cs`。
- **复现**：运行下方 LocalHost 和 `--game`、`--resume`、`--mark` 探针；读取 `LocalMortalRequestSourceTests.SleeveOfferIsPrivateAndNonMovingButImmediateChoiceStillFallsBack` 和 `LocalTableStore.SaveCheckpointAsync`。
- **实际 / 期望**：本轮允许已核实不移动手牌的 TileMark、即时 Sleeve/Beam offer、off-turn Sleeve offer/预约通过，隐去候选及费用，预约的物理摸牌依靠已有 `TileDrawn` 事件表达；可能改变已摸手牌的即时 choice 仍明确 `CHEAT_HISTORY` 回退。真实领域 offer 的两座位请求逐字相等、候选/请求 ID 不出现在请求中；立即选择第二张的负例仍回退。压缩 checkpoint 会清除旧操作、命令和事件 journal；当前 domain 事件记录庄家弃牌不记录首摸身份，因而无法从该恢复点可靠还原原始座位历史，保留 `OPENING_UNAVAILABLE`，未凭猜测补造。期望可信恢复后首次真实模型动作，安全可表达的千术不导致全局回退，并补齐吃、杠、岭上、宝牌、流局及东风/半庄真实牌局矩阵。
- **证据**：`build/ai1300-r4-localhost-with-fallback.log`，以及下方最终模型探针日志；基线 `build/ai1300-review-r3-4aac39f7004c48d9aee12ef943094aa6/verification.txt`。
- **剩余修复及验收**：设计与现有持久化身份隔离合同一致的开局事实或座位可见恢复来源；不得将原始 wall、种子、其他座手牌、私有候选、余额或账本发给 worker 或新增敏感请求落盘。用实际角色动作覆盖 reservation 交付及即时 choice，真实模型逐项验证响应顺序、守恒与恢复；不能安全表达的情况保持脱敏原因。

## D-1-03 / BLOCKER：新包和许可闭包不可用

- **位置**：`tools/unity/build-g2-local-lite-player.ps1`、`tools/local-ai1300/stage-runtime.ps1`、`tools/unity/run-ai1300-player-probe.ps1`、`tools/local-ai1300/THIRD_PARTY_NOTICES.md`。
- **复现**：阅读 `build/6583fa9d1b604e2791b1db4d7af45153/memory-admission.json` 与 `logs/unity-editmode.log`；运行下方 staging 和构建守卫命令。
- **实际 / 期望**：此前以物理 3187728384、提交 3645431808 bytes 放行后 Burst/LLVM OOM，退出 -1073740791，无 XML 或 Player；本轮机器内存未恢复，因此未重复长构建。运行时由整目录复制改为 Python、libriichi、NumPy 和 ONNX Runtime 的白名单，排除 `mortal_ini`；复制后的 1341 个文件逐一与源哈希一致，隔离副本实际跑两次 ONNX 和隐私/非法输入负例，重复目标及缺失源均拒绝。期望同一新包的 Unity XML、x64 Player、完整许可证/哈希清单和实际三座位推理均通过。
- **证据**：`build/ai1300-r4-runtime-bd704547f23e4ab58e5cb6cb2f1c389d/worker-test.log`、`runtime-inputs.json`、`build/ai1300-guard-r4-5f324a700ca541fd84b50a21e37dfbcf/result.txt`。首个 staging 预检目录 `build/ai1300-r4-runtime-3d014869f21d4b96aaf3d6942cae1083` 因调用 shell 的执行策略拒绝脚本，未执行测试；外层退出码不可信，不能算通过。后续进程级 `-ExecutionPolicy Bypass` 后在新目录实际通过。
- **剩余修复及验收**：`libriichi.pyd` 对应精确源码修订和构建配方、模型训练与权利来源仍未确定，不能宣称分发闭合。构建准入现保守设为物理和提交各 5 GiB，此值不是成功保证；须有资源恢复或有证据的峰值修复，再按既有共享锁、最长 600 秒等待、30 秒心跳、有界退出、新输出执行原测试、构建和同包验证。验证最终包固定模型 SHA、实际架构、完整依赖和许可材料，保留全部首败。

## D-1-04 / MAJOR：真实 Worker 和牌桌的故障联动

- **位置**：`dotnet/src/Mahjong.LocalHost/LocalMortalWorker.cs`、`LocalMortalOrdinaryPolicy.cs`、`LocalTableDriver.cs`、`dotnet/tools/LocalMortalWorkerProbe/Program.cs`。
- **复现**：下方 `--fault ... eof`、`--fault ... timeout`、`--stale` 命令，及完整 LocalHost 回归。
- **实际 / 期望**：受控点位于真实 worker 管道写入后，退出/超时只处理该 worker；真实牌桌检查脱敏原因、回退权威接受、后续模型权威接受、进程回收、136 和总分。真实模型 stale 探针在已返回的模型选项处改变权威版本，不移动牌，确认相同实体在后继决定仍合法、旧选项不提交、后继模型选项获接受。跨座事实对照目前仍是领域/座位投影组件测试，不等同完整真实牌桌跨座观察。期望所有上述检查均在最终候选成立。
- **证据**：下方最终 fault/stale 日志及 LocalHost 套件；此前首次运行 `build/ai1300-r4-fault-eof-first.log`、`build/ai1300-r4-fault-timeout-first.log`、`build/ai1300-r4-stale-first.log` 均保留。
- **剩余修复及验收**：补真实 actor 事件边界多座请求捕获和私有千术事实无泄漏/无落盘对照；检查 Player 同包时的同类诊断。任何失败不得靠吞异常、空测试或刷新摘要记为通过。

## 本轮实际验证矩阵

| 场景 | 本轮结果与原件 |
|---|---|
| 完整 LocalHost 回归 | `build/ai1300-r4-localhost-with-fallback.log`：233 通过、0 跳过、原生 exit 0。 |
| 已收窄运行时 | `build/ai1300-r4-runtime-bd704547f23e4ab58e5cb6cb2f1c389d/worker-test.log`：两次真实推理，手牌不符、非法候选、跨座手牌/摸牌和注入 wall 负例，目录无请求文件，复制目标重复和源缺失拒绝，exit 0。 |
| 三局真实 LocalHost | `build/ai1300-r4-game-with-fallback.log`：46/39/83 次模型执行，46/38/82 个模型决策权威接受，回退 0；各局四座均有应用，136 张和含供托 100000 守恒；延迟中位数 22–23 ms、最大 510–550 ms，含启动，exit 0。 |
| Worker EOF、超时 | `build/ai1300-r4-fault-eof-with-fallback.log` 和 `build/ai1300-r4-fault-timeout-with-fallback.log`：准确原因、fallback 权威接受、旧结果未记模型应用、后续模型接受、自有子进程回收、完整单局守恒，均 exit 0。 |
| 真实模型 stale | `build/ai1300-r4-stale-with-fallback.log`：旧结果不应用、同一实体在新决定仍合法、状态在新提交前未改变、后续模型应用、136 守恒，exit 0。 |
| 未压缩冷恢复、TileMark | `build/ai1300-r4-resume-with-fallback.log`：恢复前 8 次、恢复后 38 次模型应用；`build/ai1300-r4-mark-with-fallback.log`：标记后 44 次模型应用，均无回退、守恒、exit 0。不能外推到压缩恢复或其他千术。 |
| Unity 新包和 Player | NOT_RUN。`build/ai1300-rework-r4-c3ba441b37ad4eb88d48cc43e73337ee/memory.json` 记录采样物理 2373783552、提交 2814779392 bytes；上一轮 OOM 的原始日志保留。 |

负例统一矩阵仍缺真实 actor 跨座请求与私有千术对照、压缩 checkpoint、吃/杠/岭上/宝牌/流局时序，以及 Player 故障与恢复；以上不能用组件合成观测代替。

## 可复现命令（PowerShell，工作树根）

```powershell
& D:/game_dev_tools/dotnet/dotnet.exe test dotnet/tests/Mahjong.LocalHost.Tests/Mahjong.LocalHost.Tests.csproj -c Release --logger 'console;verbosity=minimal'
powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File tools/local-ai1300/test-staged-runtime.ps1 -EvidenceRoot build/<new-runtime-evidence>
powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File tools/unity/test-ai1300-build-guards.ps1 -EvidenceRoot build/<new-guard-evidence>
$py = 'build/<new-runtime-evidence>/python/python.exe'
$model = 'D:/majiang-wt/evaluate-current-student-20261211/build/model.onnx'
$project = 'dotnet/tools/LocalMortalWorkerProbe/LocalMortalWorkerProbe.csproj'
& D:/game_dev_tools/dotnet/dotnet.exe run --project $project -c Release -- --game $py tools/local-ai1300/worker.py $model 3
& D:/game_dev_tools/dotnet/dotnet.exe run --project $project -c Release -- --resume $py tools/local-ai1300/worker.py $model
& D:/game_dev_tools/dotnet/dotnet.exe run --project $project -c Release -- --mark $py tools/local-ai1300/worker.py $model
& D:/game_dev_tools/dotnet/dotnet.exe run --project $project -c Release -- --fault $py tools/local-ai1300/worker.py $model eof
& D:/game_dev_tools/dotnet/dotnet.exe run --project $project -c Release -- --fault $py tools/local-ai1300/worker.py $model timeout
& D:/game_dev_tools/dotnet/dotnet.exe run --project $project -c Release -- --stale $py tools/local-ai1300/worker.py $model
```

构建与同包命令（**尚未运行；必须先满足上述资源与短门禁，替换为新目录**）：

```powershell
powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File tools/unity/build-g2-local-lite-player.ps1 -RunRoot build/<new-build-id> -JobWorkerCount 2 -BeeBuildThreads 2
powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File tools/unity/run-ai1300-player-probe.ps1 -PlayerDirectory build/<new-build-id>/player -EvidenceRoot build/<new-probe-id> -DataRoot build/<new-short-data-id>
```
