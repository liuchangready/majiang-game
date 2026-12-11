# Local Lite 1300 返修记录：未完成

工作树 `E:/agent-space/thread_20261211_215748_e682/worktree`，分支 `mesh/task/thread_20261211_215748_e682`，HEAD `70f0ddc0c39cfad00df2cc9f1c0117e0a5d9b9c6`。全部改动尚未提交；完整清单见 `build/ai1300-rework-r2-a736498930b04bef86f6335308ebbf20/changed-files.txt`（包含角色 overlay 和重建的共享 DLL）。原工作区、用户任务工作树及原 Player 未被修改。指定模型 SHA-256 为 `9f97e0ef68346ffa147ed3f6b6fa22675e4a503d5f6c1c5d6e4b66630ffe41b0`。

以下为修复映射和剩余缺口，不是 Player 验收通过报告。日志中每个游戏为完整的单局，不声称为完整东风或半庄比赛。

## D-1-01 / BLOCKER：默认产品入口尚未验收

- 位置：`unity/Mahjong.Unity/Assets/Scripts/App/LocalTableChannelFactory.cs`，`GameBootstrapper.cs`。
- 复现：构建入口及 Player 探针见下方命令；查看 `build/6583fa9d1b604e2791b1db4d7af45153/summary.json`。
- 实际：代码已限定 Windows Local Lite Player 注入普通模型策略，其他模式和 Editor 不注入；测试探针已编写，但 Player 构建未通过，条件编译分支及三座位实际接受均未验收。期望：正常开局三名 AI 各至少一次模型推理并经权威接受，维持原千术配置。
- 修复要求和验收：内存资源足够后完成原样 Unity 正负例及构建，同一包运行 `run-ai1300-player-probe.ps1`，核验三座位、模型哈希、推理/应用/回退及延迟；验证其他模式隔离。

## D-1-02 / BLOCKER：可见历史和恢复仍有覆盖缺口

- 位置：`dotnet/src/Mahjong.TableRuntime/TableActor.cs`、`dotnet/src/Mahjong.LocalHost/LocalMortalRequestSource.cs`、`LocalMortalOrdinaryPolicy.cs`、`LocalMortalWorker.cs`、`tools/local-ai1300/worker.py`。
- 复现：下方三局、恢复及 marker 命令；对照 `LocalMortalRequestSourceTests` 中 SleeveOffer 及座位隔离用例。
- 实际：actor 同一次串行捕获决策和授权事件；对手起手与摸牌隐藏、真实局况通过管道送入复用的 worker，并以稳定原因回退不可转换历史。三局实际执行 168 次 ONNX、166 次模型动作获权威接受、无回退；包含南场/非初始分数、立直、碰、荣和。TileMark 和未压缩初始 checkpoint 冷恢复分别有实测。其他千术事件回退 `CHEAT_HISTORY`；初始 checkpoint 不可用时回退 `OPENING_UNAVAILABLE`，尚不支持任意压缩恢复。期望：所有指定真实可见千术语义与冷恢复均能正确重建或在安全不可转换时明确回退，完成覆盖。
- 证据：`build/ai1300-rework-r2-a736498930b04bef86f6335308ebbf20/real-games-final.log`、`resume-final.log`、`mark-final.log`、`source-tests-final-first.log`。
- 修复要求和验收：补齐可安全转换的千术历史及可靠的压缩恢复来源，并对吃、杠、岭上和宝牌、流局、跨座隐私、东风和半庄逐项用真实牌局验证；保持授权边界、136 牌及含供托总分守恒。

## D-1-03 / BLOCKER：独立 Player 不存在

- 位置：`tools/unity/build-g2-local-lite-player.ps1`、`tools/unity/run-ai1300-player-probe.ps1`。
- 复现：下方构建命令；首败及后续两次尝试分别为 `build/4d74142f07b54811959a409e121e272a`、`build/3949788875a7470899299d588af4f77e`、`build/6583fa9d1b604e2791b1db4d7af45153`。
- 实际：第三次在持有共享锁、重建 DLL 和来源检查成功后，Unity EditMode 退出 `-1073740791`，日志明确记载 `LLVM ERROR: out of memory`，无测试 XML、Player 或同包运行。期望：新目录内独立 Windows x64 包、运行时、许可材料、模型和 SHA 清单，同包真实推理可复现。
- 修复要求和验收：在可用内存恢复后使用全新输出、保留首败并按锁和心跳规则重跑；不得跳过测试或以旧包代替。核实 `libriichi.pyd` 的精确对应源码及构建配方、模型训练数据和权利来源；当前仅有 AGPL 文本和已知上游来源，不能宣称分发许可证已闭合。

## D-1-04 / MAJOR：错误与陈旧结果覆盖仍需端到端补齐

- 位置：`dotnet/tests/Mahjong.LocalHost.Tests/LocalOrdinaryPolicyTests.cs`、`LocalMortalWorkerTests.cs`、`LocalMortalRequestSourceTests.cs`。
- 复现：下方定向与全套命令；测试 `StaleResultCannotSubmitSameTileAfterAuthorityChangesWithoutMovingTiles`、`EofIsReportedAndNextRequestStartsANewOwnedProcess`、`CancellationReapsTheOwnedProcessAndAllowsRestart`、`SeatRequestsHideOtherStartingHandsAndDrawsAndUseRealOpeningScores`。
- 实际：同一实体仍合法的真实 actor 过期负例、非法索引、进程 EOF/取消/重启、隐私过滤已有组件测试；最终全套 233/233、0 跳过、exit 0。期望：真实 Worker 和真实牌桌结合的过期、超时/崩溃后恢复及跨座对照均有端到端证据。
- 证据：`build/ai1300-rework-r2-a736498930b04bef86f6335308ebbf20/localhost-full-after-worker-final.log`、`stale-same-tile-first.log`、`worker-after-reuse.log`、`source-tests-final-first.log`。
- 修复要求和验收：补真实 worker 加真实牌桌的故障与 stale 组合，断言原因、权威状态、后继推进及仅回收自有进程。

## D-2-01 / MAJOR：推理计数和碰牌实体修复待产品验证

- 位置：`LocalMortalWorker.cs`、`LocalAiOptions.cs`、`LocalTableDriver.cs`、`worker.py`。
- 复现：定向测试 `SelectedNonFirstPonUsesExactPhysicalTilesIncludingRedFive` 和 `LocalMortalWorkerTests`，再执行同包 Player 探针。
- 实际：已区分 ONNX 执行次数、无需推理的强制结果、回退和权威接受；碰牌使用选定候选的精确实体，包含赤五。受控 authority 负例通过；Player 端计数未运行。期望：这几类计数在实际包内均准确且只有对应动作被接受才记应用。
- 证据：`build/ai1300-rework-r2-a736498930b04bef86f6335308ebbf20/pon-first.log`、`worker-after-reuse.log`、`real-games-final.log`。
- 修复要求和验收：同包校验真实推理、强制动作、失败与回退计数及非首组选中赤五的权威事件；失败的 ONNX 调用次数尚未计入成功结果指标，需在解释指标时明确。

## 可复现命令（PowerShell，仓库根目录）

```powershell
& D:/game_dev_tools/dotnet/dotnet.exe test dotnet/tests/Mahjong.LocalHost.Tests/Mahjong.LocalHost.Tests.csproj -c Release --logger 'console;verbosity=minimal'
& D:/game_dev_tools/dotnet/dotnet.exe test dotnet/tests/Mahjong.LocalHost.Tests/Mahjong.LocalHost.Tests.csproj -c Release --filter 'FullyQualifiedName~LocalMortalWorkerTests' --logger 'console;verbosity=minimal'
$py = 'D:/majiang-wt/mortal-s42-strength-20261209/build/teacher-strength-20261209/python/python.exe'
$model = 'D:/majiang-wt/evaluate-current-student-20261211/build/model.onnx'
& D:/game_dev_tools/dotnet/dotnet.exe run --project dotnet/tools/LocalMortalWorkerProbe/LocalMortalWorkerProbe.csproj -c Release -- --game $py tools/local-ai1300/worker.py $model 3
& D:/game_dev_tools/dotnet/dotnet.exe run --project dotnet/tools/LocalMortalWorkerProbe/LocalMortalWorkerProbe.csproj -c Release -- --resume $py tools/local-ai1300/worker.py $model
& D:/game_dev_tools/dotnet/dotnet.exe run --project dotnet/tools/LocalMortalWorkerProbe/LocalMortalWorkerProbe.csproj -c Release -- --mark $py tools/local-ai1300/worker.py $model
powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File tools/unity/build-g2-local-lite-player.ps1 -RunRoot build/<new-unique-id> -JobWorkerCount 2 -BeeBuildThreads 2
powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File tools/unity/run-ai1300-player-probe.ps1 -PlayerDirectory build/<successful-build-id>/player -EvidenceRoot build/<new-evidence-id> -DataRoot build/<new-short-data-id>
```

最后两个命令为后续待运行步骤；`<...>` 必须替换为独占的新目录，且只能在资源恢复后重试。禁止把组测牌局、Player 构建或 Player 推理互相冒充。共享锁等待上限 600 秒，长阶段 30 秒心跳，有界超时。
