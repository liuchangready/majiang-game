# M2-06：数据往返、.NET ORT 与 Windows Sentis 预检收口

日期：2026-12-04。结论：**本轮 C04 Player 复跑 PASS；M2-04 和 M2-05 历史证据按下列身份与边界复用**。本文件是执行者交接，独立复核尚待 Bridge 完成；不是 G2 或上线验收。Android 出包、ABI、安装及真机均延期，标记 NOT_RUN；L1 训练、PPO 训练、千局评估、产品入口和模型优化均不在本轮。

## 身份与任务边界

- 指定 `ai_dev@890225ff40d5150b071bda095b0201a1a6952228`，检出位置 `D:/majiang-wt/ai_dev-m1-03-integrated-20261127`；本轮 Bridge 工作树 `E:/agent-space/thread_20261204_100235_9c02/worktree`，分支 `mesh/task/thread_20261204_100235_9c02`，HEAD 同上述提交，初始工作树干净。`D:/majiang` 的 `doc/LONG_VALIDATION_TASK_TEMPLATE.md`、`dotnet/Directory.Build.props` 已修改，另有 `.agent_bridge/`、`default.json` 未跟踪，均未触碰。
- 独占输出 `E:/agent-space/thread_20261204_100235_9c02/m206-evidence/`；任务卡 `task-card.txt`，锁 `Local\MahjongV5P45UnityValidation`，等待上限 600 秒，30 秒心跳，Player 上限 240 秒，超时先正常关闭再仅终止本次自有进程。实际立即取得锁、10.4 秒退出；未触发超时或重试。
- M2-05 的候选基线 `e99fe5b23838fc1f48fa3ab10ed339380d5799d2` 是当前 HEAD 的祖先，验收时还包含候选工作树修改；不把该 commit 单独冒充最终候选。其 round22 `source-manifest.csv`（SHA-256 `046a05a765b9a4de43aa3833a96b5ddc8da920e7fc4167a7d5caceea4347e7e5`）58 项与当前树比较：47 字节相同，10 个 CRLF 转 LF 后相同，1 个 EditMode asmdef 字节身份未匹配。该文件当前与原工作树的 Git 规范化 blob 都为 `5ffedfaf21e7c01fa896cdf375d9e6357e8b9b63`，但无法据此证明其与验收清单的原始字节相同，标记 **UNKNOWN**。这不影响下述已验收包的逐文件身份验证，也不能推定当前树全部测试已复跑。
- M2-04 验收 `approved-blobs.txt` 的 16 项中 14 项与当前 HEAD blob 相同；另外 `ContractSamplesAndPpoFixtureExporter.cs` 两处可见性由 private 改 internal，`Program.cs` 增加 M2-05 预检入口。历史 M2-04 的结果属于原验收源码，不宣称这些结果是在当前源码重新生成。

## 已验收证据复用

M2-04 原件根 `E:/agent-space/thread_20261201_094557_50f3/reviewer-r4-1796096517183/`。本轮按各 `sha256.txt` 校验 `contract/`、`bc/`、`ppo-1/`、`ppo-2/` 各 3 项，均匹配；结果及检查脚本见本轮 `identity.log`、`verify-identities.py`。`approved-blobs.txt` SHA-256 `b7bf77cd1d50a0d9a031355a17b8647719781ddd63d5a0dd4143b7d5bc855acf`；`python-1.log` 与 `python-2.log` 均为 `42312ceead2e7de50102b95d5eeaaaebdd02330f56d8d19fefb89d6a68c94d2a`。

| 项目 | 历史结果与范围 | 本轮 |
| --- | --- | --- |
| C#→Python 固定样本 | `contract.log` 14 条，`python-1.log` 验证 12 个有效、2 个拒绝/回退及 84 个张量 SHA | 原件和 SHA 清单核对 PASS；未重新导出 |
| 权威 BC 标签 | 原 `bc.log`：8 局、140 样本、140 BC eligible；Python 校验 PASS；`m204.log` 4/4 测试通过 | 原件复用 PASS；不是当前源码重跑 |
| PPO 预检夹具 | `ppo-1.log`：92 样本、47 有效转移、2 终止和 2 截断轨迹；为合成夹具，不是训练 | 原件复用 PASS；未重跑 |
| 必要负例 | Python 原件覆盖损坏 shard、未完成写入、版本、masked label、伪造 PPO、跨 split 泄漏等；`self-test.log` 同时记录拒绝、回退与超时分母 | 原件复用 PASS；未机械复跑 |

M2-05 原件根 `E:/agent-space/thread_20261201_150200_57c1/worktree/artifacts/`。先核对 `doc/M2-05_PREFLIGHT_REPORT.md` §9，证据分别在 `m205-round22-review-b35fa4b3450d/`、`m205-handoff-review-c333c14d6a15/`、`m205-d901-1796299324620/`：

| 项目 | 历史证据及结论 | 本轮 |
| --- | --- | --- |
| .NET ORT CPU | round22 `ort/onnx-preflight-summary.json` SHA-256 `77591f1b86101ca686b0c963595ec55c0f65229bdaf0fb314005ba8d36a07f63`；12 常规 + 2 边界、PAIR-01 逐位相同，最大误差 `7.264316e-8`，必要输出、mask、身份和非有限值负例通过；25 次性能样本 | 证据复用 PASS，未本轮复跑 |
| Windows Player | handoff `windows-positive/sentis-preflight-summary.json` SHA-256 `2b11b77e9ea2a7a7e82e389139b72dd7dd3a5b0589791b824f9b1e27a4e68d85`；12+2、PAIR-01、最大误差 `8.19563866e-8`；`windows-reuse.log` 为复用目录拒绝，d901 `unity-win-tamper/summary/preflight-status.txt` 为包内模型篡改拒绝 | 历史正负例 PASS；另见下方本轮原包复跑 |
| 模型和输入 | ONNX SHA-256 `8001bfc2e178d292d2bbe6a91793273a281d2fdf7aa8afa872af645084f24157`（1,366,984 B）；固定样本 `dbbc53e78cadacf97f232b2fb69eb5bc390ac3a3f250de9fff4a72a43d4f4133`；reference `6ab14fa85ad4168b3381ae55e80fc5898b4cc96d5e4d69ad04aacfd1bc67c998` | 身份按验收摘要和包内模型比对 |

## 本轮 C04 Windows Player 复跑

原包 `D:/g2x/mmx7ibwgg/review22-c04-b35fa4b3450d/`，Unity 6000.3.27f1、Sentis 2.4.1 CPU、Windows x64。原 `player-package.sha256` SHA-256 `60869d8fca00d2315756ee7e6ae2fb88abb0756bbe6804c019bf6f927106dfc1`，逐项校验 202/202 匹配；包体不含清单 140,899,260 B；`Mahjong.exe` SHA-256 `f083b0e879a9298cdcf9933a8f3b4f2b013e13f7d3e51221fc0d756b79e28807`；包内模型 SHA 同上。原比较文件 `c04-comparison.json` SHA-256 `d9d42f062a1ccbc32c8af653cab1eeb5ccb823943fe8bc8f40a5a4781dcaffb2`。复用包，因此无需重建。

实际命令（输出为本轮独占目录）：

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File E:/agent-space/thread_20261204_100235_9c02/m206-evidence/run-player.ps1
# 脚本持锁后启动：
D:/g2x/mmx7ibwgg/review22-c04-b35fa4b3450d/Mahjong.exe -batchmode -nographics -m205-sentis-preflight "E:/agent-space/thread_20261204_100235_9c02/m206-evidence/c04-summary" -m205-quit -logFile "E:/agent-space/thread_20261204_100235_9c02/m206-evidence/player.log"
```

原生退出码 **0**，状态 **PASS**，摘要和状态文件哈希一致，12 常规 + 2 边界，最大误差 `8.19563866e-8`；源码核对表明通过路径强制比较 S09A/S09B 输出字节，因此 PAIR-01 随整体 PASS 通过，但摘要未提供单独字段。真实 LocalHost 投影显示 136 张分配、seat 0 模型动作采纳 21 次。

| 毫秒 | 冷启动 | 5 样本预热 | 前向 P50/P95/P99 | 冻结输入到候选端到端 P50/P95/P99 | 每路径调用数 |
| --- | ---: | ---: | --- | --- | ---: |
| 本轮 C04 | 53.689 | 56.273 | 1.299 / 1.837 / 2.040 | 2.454 / 5.007 / 6.049 | 200 |
| 历史 Windows recovery Player | 62.124 | 90.666 | 3.765 / 21.626 / 36.937 | 6.088 / 20.091 / 37.015 | 200 |
| 历史同 C04 包 | 36.415 | 36.429 | 1.084 / 1.567 / 1.917 | 1.789 / 2.506 / 2.786 | 200 |

本轮没有复现约 37 ms 的 Windows 端到端 P99；历史 37.015 ms 来自 recovery Player，而本轮使用同模型同配置的已验收 C04 包，不能把不同包或单次波动解释成性能改善。M3 正式模型完整决策 P99 <5 ms 是不同指标，不是 M2 门禁，本轮也未测量它。两路径的 GC 每调用分配为 **UNMEASURED**：65,536 B 正分配对照读到 0 B，净堆变化不能替代分配计数。

证据根同上：`run.log` SHA-256 `8ccfc793269724039fe25bd7937756ae847434a0400a7d08f91f22e952053958`；`player.log` `3d65c516b3aa575bd46a5f1444dc5d4b7f91fecf17dce79c156a826e3dde7c0e`；`c04-summary/sentis-preflight-summary.json` `6683959d211a7e33ca5f06d7e451e9a545fee3eac3314491937daadac23747bb`；`c04-summary/preflight-status.txt` `610ef6b175156d3efc3cf3cf4bd987289f40baae44237868880d1fb2fbe13c3e`。历史 recovery 摘要 SHA-256 `204b41c36ec70765fe9e572ea9894cf1bd87276b30cf07cc7f8d4a46f1cbb53c`，位于 d901 `unity-win-recovery/windows-player-summary/`；历史同包摘要 SHA-256 `1351de17c996898a51a272c2f8273ca98ec5be1ebd0801936e06dd3c56ea73ec`，位于 round22 `c04-runtime/`。

## 限制与交接

本轮 Player 首次运行未失败；历史首败 `python-preserved-first-failure.log` 保留在 M2-04 原件目录，不以其覆盖后续结果。身份核对最初调用 WindowsApps 的 `python` 未得到输出，改用原任务现有 `E:/agent-space/thread_20261201_150200_57c1/scratch-py/venv/Scripts/python.exe` 执行本轮 `verify-identities.py`，实际核验输出为 `identity.log`；未更改该环境。包清单复核记录为 `package-check.log`。`git diff --check` 退出 0；文档是未跟踪文件，另用 `git diff --no-index --check -- NUL doc/M2-06_DOTNET_WINDOWS_CLOSEOUT.md` 检查，无空白错误输出，退出 1 表示文件有差异。未执行 Android、设备、完整训练、正式模型或 G2。仅交付本文档差异和外置证据供独立复核，不提交、推送、合并或部署。
