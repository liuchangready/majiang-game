# 第五轮复核返修：D-5-01

工作树 `E:/agent-space/thread_20261211_215748_e682/worktree`，分支 `mesh/task/thread_20261211_215748_e682`，HEAD `70f0ddc0c39cfad00df2cc9f1c0117e0a5d9b9c6`；修改未提交。复用独立复核已构建的 Windows x64 Player，不重建、不改包。

## 缺陷和修复

- **ID／严重级别**：D-5-01／BLOCKER。位置：`tools/unity/run-ai1300-player-probe.ps1` 汇总三座调用数的语句。
- **原复现**：Windows PowerShell 5.1 执行 `$seats = @([ordered]@{seat=1;calls=2},[ordered]@{seat=2;calls=3}); $seats | Measure-Object -Property calls -Sum -ErrorAction Stop`。实际 `GenericMeasurePropertyNotFound`；独立复核包的 Player 原生 exit 0，wrapper 在 VERIFY 以相同错误 exit 1，没有 `result.json`。期望为所有原有身份、三座、权威应用和退出检查保持生效，汇总后 exit 0 并封存结果。
- **原证据**：`build/ai1300-player-r5-51a25efbfa0f4d6d96e8f79452259cb1/runner.log`、`player.log`、`summary.json`；`build/ai1300-review-r5-51a25efbfa0f4d6d96e8f79452259cb1/package-verification.txt`。原始失败未覆盖。
- **修复要求及实现**：只将各 ordered dictionary 的 `calls` 显式投影为 `[long]` 数值，再通过 `Measure-Object -Sum` 汇总。三座正计数、日志身份、原生退出与标记门禁保持不变。新增 `tools/unity/test-ai1300-probe-verification.ps1` 构造独立测试夹具；该夹具仅检验 wrapper 分支，不作为真实 Player 推理证据。
- **验收断言与结果**：Windows PowerShell 5.1 使用修复后的原入口运行同一包，脚本 exit 0，Player exit 0，三座调用与应用均大于零；`result.json`、`summary.json`、`manifest.json`、`manifest.sha256` 均生成。日志计数、延迟、结果文件和证据清单哈希经独立核对一致。见 `build/ai1300-r6-player-52a4/`、`build/ai1300-r6-verify-52a4/verification.txt`。

## 包身份与同包结果

原 `manifest.json` 的 SHA-256 `9d90dfba0b61f43d9c3c66ee034a237ea4fc2cb9b6020c839f4d5aa5790e7ea9` 与原 `manifest.sha256` 一致，且清单中 `player-package.json` 哈希、该包清单中的 exe、模型、encoder 三项均与实物一致；核对结果在 `build/ai1300-r6-identity-52a4/identity.json`。

- 包：`E:/agent-space/thread_20261211_215748_e682/worktree/build/51a25efbfa0f4d6d96e8f79452259cb1/player/Mahjong.exe`，SHA-256 `f083b0e879a9298cdcf9933a8f3b4f2b013e13f7d3e51221fc0d756b79e28807`。
- 模型 SHA-256 `9f97e0ef68346ffa147ed3f6b6fa22675e4a503d5f6c1c5d6e4b66630ffe41b0`；encoder SHA-256 `3267cc2fc76b4b6adec3b3802905f17656b73bcec5e9717df182ee76b0eac076`。
- 本次座位 1、2、3 分别为调用／权威应用 `1/1`、`1/1`、`1/1`；fallback 和 forced 均为 0。总调用 3，已推理决策 3；耗时 582、17、16 ms，最小／最大／均值 16／582／205 ms，包含首次加载。
- 原生 Player exit 0、wrapper exit 0；证据清单 SHA-256 `fa8270a7d50c1eedadb9530af188949105599b4ec8fd9379ceda48b951e50dcc`。新运行使用原共享锁和独占数据根 `build/r6data52a4`。

## 统一正负例矩阵

`build/ai1300-r6-guards-52a6/result.txt`：Windows PowerShell 5.1 下，测试夹具三座调用数 2、3、5 汇总为 10，三次延迟 9、13、20 汇总为最小 9、最大 20、均值 14；exit 0。以下负例均验证准确原因及非零退出，不生成成功结果：缺席位、零调用、零应用、日志模型哈希错误、日志 encoder 哈希错误、缺少成功标记、Player 原生非零退出。错误包内模型和 encoder 哈希在启动前拒绝且不创建运行目录。全部测试实际执行，没有 skip。

首轮测试夹具 `build/ai1300-r6-guards-52a4` 的正例已通过，但 `missing-seat` 因测试数据路径 241 字符触发现有 240 字符上限，未进入负例。缩短夹具数据子目录后在全新 `...52a5`、`...52a6` 重跑；首败保留，没有修改 Player 路径门槛。

## 可复现命令

下列命令从本工作树根目录在 Windows PowerShell 5.1 运行，证据根与短数据根必须事先不存在：

```powershell
powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File tools/unity/test-ai1300-probe-verification.ps1 -EvidenceRoot build/<new-guard-evidence> -DataRoot build/<short-new-guard-data>
powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File tools/unity/run-ai1300-player-probe.ps1 -PlayerDirectory build/51a25efbfa0f4d6d96e8f79452259cb1/player -EvidenceRoot build/<new-player-evidence> -DataRoot build/<short-new-player-data> -TimeoutSeconds 150 -MutexTimeoutSeconds 600 -HeartbeatSeconds 30
```

以上只证明本任务的 Windows Local Lite 同包探针；模型训练数据及模型权利来源仍未独立核实，也不作为 G2、设备或上线验收。
