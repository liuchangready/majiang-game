# 1300 默认对手：第一轮返修记录（未完成）

工作树 `E:/agent-space/thread_20261211_215748_e682/worktree`，分支 `mesh/task/thread_20261211_215748_e682`，HEAD `70f0ddc0c39cfad00df2cc9f1c0117e0a5d9b9c6`；工作区有角色 overlay 与本任务未提交改动。未提交、推送、合并或部署。原始首轮复核位于 `build/ai1300-review-r1-06efc1c73c1249879c5d9b207a9b5f72/verification.txt`。本轮证据根为 `build/ai1300-rework-r1-7f494ad4b11842a2a662383d133c3281/`。

| 缺陷 | 本轮映射 | 结论 |
| --- | --- | --- |
| D-1-01 | 新增进程与 Worker 原型；没有接入 Unity Local Lite 默认装配。 | **未修复**；三个座位真实调用及其他模式隔离 NOT_RUN。 |
| D-1-02 | `LocalMortalWorker.cs` 实现单一子进程重用、身份握手、取消/关闭回收及 EOF 后重启；`tools/local-ai1300/worker.py` 验证模型哈希、复用 ONNX session，拒绝对手初始手牌/明牌摸入、额外字段，不落盘请求。`LocalMortalWorkerProbe` 以构造的合法候选运行两次推理。 | **未修复**；没有 actor 同版本历史捕获及 mjai 转换、千术与恢复的产品接入、完整真实对局和比分守恒证据。当前进程类仍属原型，不应启用作为默认策略。 |
| D-1-03 | 核对 Python/ONNX/libriichi 的本机可运行性、模型哈希和二进制来源。 | **未修复**；包、完整许可闭包、Player 启动与同包推理 NOT_RUN，未进入 Unity 长构建。 |
| D-1-04 | 回退按 `INVALID_RESULT`、`TIMEOUT`、`CANCELLED`、`WORKER_EOF` 分类；测试在策略调用外断言座位和候选；actor 超时推进后验证旧结果不会应用并且后续策略动作推进；独立子进程验证 EOF 后重启、取消/Dispose 回收、错误模型握手。新增 `ORDINARY_POLICY_APPLIED` 仅依据对应权威提交结果记录。 | **部分修复**；旧实体同时仍是后继决定合法候选的精确情形、真实 worker 驱动牌桌的崩溃、恢复、跨座对照和全隐私矩阵仍 NOT_RUN。 |

定向用例：

```powershell
& D:/game_dev_tools/dotnet/dotnet.exe build dotnet/tests/Mahjong.LocalHost.Tests/Mahjong.LocalHost.Tests.csproj -c Release --no-restore
& D:/game_dev_tools/dotnet/dotnet.exe dotnet/tests/Mahjong.LocalHost.Tests/bin/Release/net8.0/Mahjong.LocalHost.Tests.dll -class Mahjong.LocalHost.Tests.LocalOrdinaryPolicyTests -class Mahjong.LocalHost.Tests.LocalMortalWorkerTests -noColor -result-junit build/ai1300-rework-r1-7f494ad4b11842a2a662383d133c3281/targeted-after-acceptance-fix.xml
& D:/game_dev_tools/dotnet/dotnet.exe test dotnet/tests/Mahjong.LocalHost.Tests/Mahjong.LocalHost.Tests.csproj -c Release --logger 'console;verbosity=minimal'
$env:LOCAL_AI1300_MODEL='D:/majiang-wt/evaluate-current-student-20261211/build/model.onnx'
& D:/majiang-wt/mortal-s42-strength-20261209/build/teacher-strength-20261209/python/python.exe -B tools/local-ai1300/test_worker.py
& D:/game_dev_tools/dotnet/dotnet.exe run --project dotnet/tools/LocalMortalWorkerProbe/LocalMortalWorkerProbe.csproj -c Release -- D:/majiang-wt/mortal-s42-strength-20261209/build/teacher-strength-20261209/python/python.exe tools/local-ai1300/worker.py D:/majiang-wt/evaluate-current-student-20261211/build/model.onnx
```

定向 10/10 通过、0 skip、exit 0，详见 `targeted-after-acceptance-fix.log` / XML。完整 LocalHost 首次 222/222 通过、0 skip；最终源码修正后重新执行 222/222 通过、0 skip、exit 0，耗时 43.493 秒，见 `localhost-full-after-acceptance-fix.log`。Python Worker 隐私边界和进程内两次模型推理记录见 `python-worker-privacy.log` 与 `real-worker-probe-privacy.log`：启动加首个测试请求 480.4 ms、第二个 17.5 ms；模型动作均为构造候选，非产品局面。首次子进程测试 0/2，因为直接 apphost 未发现机器的 .NET 安装，原始失败保存在 `worker-tests-first.log`；改用 .NET 主机启动测试夹具后 2/2 通过，见 `worker-tests-after-bootstrap-fix.log`。

模型 SHA-256 `9f97e0ef68346ffa147ed3f6b6fa22675e4a503d5f6c1c5d6e4b66630ffe41b0`。本机 `libriichi.pyd` SHA-256 `db86fc6ebfeef3acda6b1819887ba705e50e9b63dc0f0c883f761affeab8d0bc`，Git blob `8f59fc8de59c09ec1daef85ca7f6ec07fcbb2c21` 与 [上游指定提交中的 Windows CPython 3.12 文件](https://github.com/shinkuan/Akagi-MjaiBot-Mortal/blob/9b3936b3f32cab4c4f74330d1891fc4b069bee11/libriichi/libriichi-3.12-x86_64-pc-windows-msvc.pyd) 一致；该提交的[许可证](https://github.com/shinkuan/Akagi-MjaiBot-Mortal/blob/9b3936b3f32cab4c4f74330d1891fc4b069bee11/LICENSE)为 AGPL-3.0。此校验不证明完整对应源码、模型权利或所有依赖分发材料已齐备。

当前工作树修改清单见证据根 `worktree-status.txt`、`tracked-diff-stat.txt`；新增未跟踪源码也在 status 中。Unity 包路径不存在，产品模型调用、应用和回退计数均无真实运行记录，不得把 Worker 测试数字作为产品证据。
