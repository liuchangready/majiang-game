# 第四轮复核返修记录（2026-12-12）

工作树：`E:/agent-space/thread_20261211_215748_e682/worktree`；分支 `mesh/task/thread_20261211_215748_e682`；起点及 HEAD `70f0ddc0c39cfad00df2cc9f1c0117e0a5d9b9c6`。本轮不提交、不推送；角色 overlay 和后续修改均保留在该工作树。以下组件证据不是 Unity Player 或 G2 验收。

固定模型 SHA-256：`9f97e0ef68346ffa147ed3f6b6fa22675e4a503d5f6c1c5d6e4b66630ffe41b0`。固定来源重新构建的 `libriichi.pyd` SHA-256：`3267cc2fc76b4b6adec3b3802905f17656b73bcec5e9717df182ee76b0eac076`；对应源码包 `build/r5src4a91/encoder-source.zip` SHA-256：`10c916164af4db95dd279c97cf510515a885a1886ccee609fc20e989f4bd6bb7`，包含固定的 Mortal 上游 `0cff2b52982be5b1163aa9a62fb01f03ce91e0d2`、Cargo 依赖源码和许可证、构建配方与工具链许可。来源和注意事项见 `tools/local-ai1300/THIRD_PARTY_NOTICES.md`；模型训练数据和权利来源未独立核实。

## 缺陷映射

### D-1-03 — BLOCKER：实际构建、同包运行和许可闭包

- 位置：`tools/unity/build-g2-local-lite-player.ps1`、`tools/local-ai1300/`。复现原失败：查看 `build/6583fa9d1b604e2791b1db4d7af45153/logs/unity-editmode.log` 和 `memory-admission.json`；原 EditMode 在 Burst/LLVM OOM，未生成 XML 或 Player。期望为当前候选构建完整测试和独立 Player，并在该包验证实际运行。
- 修复：固定来源重建 encoder 并装入明确白名单；worker 与宿主握手检查模型、encoder 哈希和 Python 64 位；候选包包含对应源码、依赖许可证、单独依赖诊断及全文件 SHA 清单。针对实际 Unity Burst 服务验证了 `UNITY_BURST_COMPILER_THREAD=1` 将默认 15 个编译线程降至 1；Job Worker、Bee 同样为 1，未关闭 Burst 或更改生产测试。最低准入物理 3 GiB、提交 3.5 GiB，均超过前次失败的实际初始余量，但不是成功保证。短线程探针见 `build/ai1300-r5-burst-thread-probe-mono-first.log` 和 `...-mono-two.log`，原失败仍保留。
- 实际验收仍须新 Unity XML、包、同包运行、文件哈希与许可载荷实物证据；仅凭 Roslyn、运行时预检和组件结果不能关闭该项。资源连续采样 600 秒后 `RESOURCE_TIMEOUT`，20 条心跳采样的最高物理余量为 2573316096 字节、最高提交余量为 3325341696 字节，均未达到 3221225472/3758096384 字节门槛，且低于前次 OOM 时余量。证据 `build/ai1300-r5-memory-wait-final.log`。因此本轮未启动 Unity、未生成新输出根、XML 或 Player；新包及同包探针均为 NOT_RUN，原失败保留。

### D-1-01 — BLOCKER：三个 Player AI 座位实际推理及权威应用

- 位置：`unity/Mahjong.Unity/Assets/Scripts/App/LocalTableChannelFactory.cs`、`GameBootstrapper.cs`、`tools/unity/run-ai1300-player-probe.ps1`。复现为按任务卡构建新 Player 后运行同包探针。实际：Windows Local Lite 条件分支存在，当前源码宏分支预编译通过；尚须 Player 正常开局证明各座位真实模型调用和接受。期望为三座均大于零且无选择项，强制动作、真实推理与 fallback 分开统计，其他模式和既有千术配置隔离。
- 修复：产品入口及脱敏计数保持既有实现；补上 C04 场景入口排除条件，避免 Player-only 分支在专用场景也注入模型。本轮核查注入顺序才发现原有条件未排除该场景，现合并到 D-1-01 修复；先前未实际执行该 Player 场景。探针核验包内模型、encoder 身份并区分调用、应用、强制和 fallback。当前最新宏分支证据 `build/ai1300-r5-roslyn-scenario-isolation-final/compiler.log` 是缓存 Editor 参考程序集的短编译，不是 Player 运行证据。验收依赖 D-1-03 的新包和从该包启动的每座日志，完成之前本项仍未关闭。

### D-1-02 — BLOCKER：压缩恢复、可见事件及真实规则矩阵

- 位置：`dotnet/src/Mahjong.LocalHost/LocalSave*.cs`、`LocalTableStore.cs`、`LocalMortalRequestSource.cs`。复现原缺陷：保存并压缩 checkpoint，关闭并恢复牌桌，首次普通决策曾因缺少开局事实得到 `OPENING_UNAVAILABLE`。期望恢复后可信还原该座开局信息并使用模型，旧格式安全回退，136 张实体和含供托的分数守恒。
- 修复：仅本地模型桌在初始 checkpoint 的 v2 权威存档保存轮次、庄家和首摸实体；恢复时校验 checkpoint 摘要、roundId、庄家，再由当前权威实体和事件重建。Worker 只接收当前座视图，不保存模型请求。旧 v1 或事实不匹配仍显式安全回退。实际压缩关房冷恢复在碰后及杠后分别证明首次模型结果被权威接受，且包括南场非初始比分、本场和供托；证据 `build/ai1300-r5-arch-compact-pon.log`、`...compact-kan.log`。
- 活动袖牌更换仅在当前摸牌可可靠定位的窗口，按自己明牌、他座隐藏重放；真实 offer/更换与模型后续应用证据为 `build/ai1300-r5-arch-privacy.log`。已发生后续打牌、额外摸牌或复杂多次移动、其他不可安全表达的千术历史仍按 `CHEAT_HISTORY` 回退，不能宣称这类对局全程模型可用。
- 真模型完整局 `build/ai1300-r5-arch-game-12.log` 覆盖吃、碰、杠、立直、荣和、岭上与宝牌顺序，59 次调用、58 次接受、0 回退、136 实体及总分 100000；`...game-15.log` 覆盖真实流局，85 次调用、83 次接受、0 回退，实体及总分守恒。旧存档和不匹配事实负例包含于全套测试。剩余不安全转换仍需明确回退，产品同包验证仍依赖 D-1-03。

### D-1-04 — MAJOR：真实 actor/worker 边界和故障恢复

- 位置：`TableActor.cs`、`LocalMortalRequestSource.cs`、`dotnet/tools/LocalMortalWorkerProbe/Program.cs`。复现：下列 `--privacy`、`--fault eof`、`--fault timeout`、`--stale` 真实 actor/worker 探针。先前仅组件拼装视图，不能证明多座真实链路隔离；期望在内存检查真实授权请求，对手起手及摸牌隐藏、私有候选等不跨座、不落盘，错误结果不影响后续权威决策。
- 修复及证据：`...arch-privacy.log` 两个实际座位、真实角色私有 offer、动态换牌和模型应用均通过，测试不输出请求。额外的 `build/ai1300-r5-privacy-offturn-second.log` 从真实 actor 启动场外私有 offer，在该 offer 仍存在时重新捕获对手座位并将其请求发送给真实 worker：与该对手 offer 之前的请求逐字相同，身份、手牌、摸牌和字段校验通过，真实推理成功；offer 所有者此前也有经验证的真实 worker 请求。场外 offer 所有者在该窗口没有普通待决动作，不能声称同一时刻两个座位均有普通待决。首次尝试在响应窗口触发场外能力被现有规则以 `NOT_YOUR_TURN` 拒绝，证据保留在 `build/ai1300-r5-privacy-offturn-first.log`；改用合法的对手摸牌窗口后通过。`...arch-fault-eof.log` 和 `...arch-fault-timeout.log` 分别验证 `WORKER_EOF`、`TIMEOUT`、被接受的 fallback、随后的 58/61 次模型应用及自有进程回收。`...arch-stale.log` 验证同一实体仍合法时旧结果不能提交，新决策可应用且旧结果前状态未改变。运行时协议测试额外验证请求不落盘。该矩阵为组件及本地权威桌证据，产品包验证依赖 D-1-03。

## 可复现检查和统一负例矩阵

以下命令从本工作树根运行，输出目录必须事先不存在：

```powershell
D:/game_dev_tools/dotnet/dotnet.exe test dotnet/tests/Mahjong.LocalHost.Tests/Mahjong.LocalHost.Tests.csproj -c Release --logger 'console;verbosity=minimal'
D:/game_dev_tools/dotnet/dotnet.exe test dotnet/tests/Mahjong.Domain.Tests/Mahjong.Domain.Tests.csproj -c Release --logger 'console;verbosity=minimal'
D:/game_dev_tools/dotnet/dotnet.exe test dotnet/tests/Mahjong.TableRuntime.Tests/Mahjong.TableRuntime.Tests.csproj -c Release --logger 'console;verbosity=minimal'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools/local-ai1300/test-staged-runtime.ps1 -EvidenceRoot build/<new-runtime-evidence>
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools/unity/test-ai1300-build-guards.ps1 -EvidenceRoot build/<new-guard-evidence>
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools/unity/build-shared.ps1 -Configuration Release -DotnetPath D:/game_dev_tools/dotnet/dotnet.exe
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools/unity/check-shared-plugins.ps1
```

真实牌桌探针先以 `D:/game_dev_tools/dotnet/dotnet.exe build dotnet/tools/LocalMortalWorkerProbe/LocalMortalWorkerProbe.csproj -c Release` 构建，随后对 `dotnet/tools/LocalMortalWorkerProbe/bin/Release/net8.0/LocalMortalWorkerProbe.dll` 传入 `<模式> <已暂存 python.exe> tools/local-ai1300/worker.py D:/majiang-wt/evaluate-current-student-20261211/build/model.onnx`。模式为 `--privacy`、`--privacy-offturn`、`--compact-pon`、`--compact-kan`、`--stale`；`--fault` 最后追加 `eof` 或 `timeout`；`--game-one` 最后追加 `12` 或 `15`。最新通过证据为 `build/ai1300-r5-arch-*.log` 和 `build/ai1300-r5-privacy-offturn-second.log`。

| 负例 | 断言和当前证据 |
| --- | --- |
| 错模型、错 encoder、错源码包、锁超时、取消 | 构建前失败、拒绝覆盖；`build/ai1300-r5-guards-architecture-final/result.txt` |
| 错 encoder、非法候选、手牌不一致、请求落盘 | worker 拒绝并保持脱敏；`build/ai1300-r5-stage-architecture-final/worker-test.log` |
| 未压缩兼容、旧 v1、轮次不匹配 | 安全解码或显式回退；LocalHost 全套 237/237、0 skip、exit 0，`build/ai1300-r5-localhost-architecture-final.log` |
| EOF、超时、同实体 stale | 权威 fallback 或拒绝，后继真实模型可应用；上述三个 `arch` 日志 |
| 不同座位、私有 offer、动态换牌 | 实际 actor 请求的座位隔离，私有场外 offer 存在时对手真实 worker 请求不变，输出不含请求内容；`build/ai1300-r5-arch-privacy.log`、`build/ai1300-r5-privacy-offturn-second.log` |
| 编码器特征和模型动作偏差 | 两套 encoder 在 58 个真实决策特征、mask 和动作均一致；`build/ai1300-r5-encoder-compare-architecture.log`；注入偏差的反例 `build/ai1300-r5-encoder-compare-negative.log` |

共享 DLL 重建 `build/ai1300-r5-shared-architecture-final.log` exit 0，19 个文件，来源校验 PASS。源码改动的完整清单以 `git status --short` 和 `git diff --stat` 为准，包含原角色 overlay、LocalHost/actor 及存档、测试、Unity 默认入口、打包与运行时工具；不得把未跟踪文件排除在审阅之外。

受影响的其他完整回归：Domain 552/552、TableRuntime 555/555，均 0 跳过、exit 0；分别见 `build/ai1300-r5-Mahjong.Domain.Tests-final.log`、`build/ai1300-r5-Mahjong.TableRuntime.Tests-final.log`。

资源连续满足准入后，计划执行以下命令；Player 探针只有构建成功后才能执行，路径必须属于同一新包：

```powershell
powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File tools/unity/build-g2-local-lite-player.ps1 -RunRoot build/5a91e7c1b9d94cdca17f328e650c5a91 -JobWorkerCount 1 -BeeBuildThreads 1 -BurstCompilerThreads 1
powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File tools/unity/run-ai1300-player-probe.ps1 -PlayerDirectory build/5a91e7c1b9d94cdca17f328e650c5a91/player -EvidenceRoot build/<new-player-evidence> -DataRoot build/5a91d7c1
```
