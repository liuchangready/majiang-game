# LocalAi1300 P6 单机运行时迁移

2026-12-25。Windows x64 单机增量验证包位于 D:/mj-encoder-p6-1225/build/p6b/player/Mahjong.exe。移动时保留整个 player 目录。压缩包为 build/p6b/LocalAi1300-P6-Win64.zip。

## 范围与基线

- 工作树 D:/mj-encoder-p6-1225，分支 task/csharp-encoder-p6-20261225。起点为 D:/majiang 的 chore/cleanup-step1-20261110，提交 70f0ddc0c39cfad00df2cc9f1c0117e0a5d9b9c6。原工作区已有修改，清单见 build/p6-review/task.md，未带入。
- 该起点尚无单机 LocalAi1300。隔离树内使用单机 master 的 54b8ee00e77a4a201b05eb514eec2760e1e23732 作为产品源码，叠加 D:/mj-encoder-p52-1225/build/p52-review/files.csv 核验的 P1 至 P5.2 工作成果。冲突处保留 Balance25 的规则实现与测试，追加座位观察和历史投影。合入单机版时，在 D:/mj-p6-merge-1225 的 task/merge-local1300-p6-20261225 分支从同一起点快进至上述 Balance25 提交，按该提交提取 P6 增量。原安装目录保留。
- 普通单机和产品比赛的每局 AI 工厂都从 StreamingAssets/LocalAi1300/model.onnx 加载既有 1300 步模型。SHA-256 为 9f97e0ef68346ffa147ed3f6b6fa22675e4a503d5f6c1c5d6e4b66630ffe41b0。保留原随机千术开关、规则与节奏。模型选择普通合法动作，未增加自主发动千术能力。目标重排保持关闭，未开展 P5.3，也未测胜率增益。

## 决策与失败处理

1. [桌局投影](../dotnet/src/Mahjong.TableRuntime/AiVisibleHistoryProjector.cs) 在串行裁决内生成本席可见历史。读档后从同一局的已校验存档获取庄家首次摸牌凭据，依据实体摸打和副露重建开局。对手暗摸仍隐藏。缺少凭据、移动类千术过程无法还原或手牌不一致时拒绝生成模型输入。
2. [单机驱动](../dotnet/src/Mahjong.LocalHost/LocalTableDriver.cs) 使用[局内模型会话](../dotnet/src/Mahjong.LocalHost/Local1300Policy.cs)。按需后台加载并串行复用。沿用超时取消、过期决策检查和权威提交，异常时使用基础 AI。停局后释放会话，不接纳迟到的模型结果。
3. [基线入口](../dotnet/src/Mahjong.Ai/Local1300V4Encoder.Baseline.cs) 与 P4 诊断共用求值路径，消费完整的 1012 × 34 特征和 46 位掩码，只返回原合法候选索引和模型调用次数。保留通用 Encode 的保护及 LayoutUnverified 状态。[CPU 运行器](../dotnet/src/Mahjong.Ai.Onnx/Local1300CpuRunner.cs) 校验模型内容、输入输出、冷启动探针和分数。立直等二阶段决策可能调用两次模型。
4. 历史子进程实现迁至 dotnet/tools/LocalMortalWorkerProbe，旧测试链接离线源文件。原 Python 对照脚本和许可材料仍在开发树。生产宿主仅保留旧存档字段、离线探针的友元声明与测试接口。单机包不带 Python、NumPy、worker.py、libriichi 或 Rust 编码器。仍需 Microsoft.ML.OnnxRuntime 1.23.2 托管绑定和 Windows x64 原生 CPU 库。包内附运行时许可、第三方声明和模型来源说明。模型分发权及源码许可义务未独立确认。

## 本次验证

| 验证 | 结果 | 本地证据 |
| --- | --- | --- |
| .NET 8 Release | AI 728、领域 600、桌局 614、宿主 342 加 2 个新增读档测试，共 2286 项通过，零跳过 | build/p6-review 下 fullAi01、fullDomain01、table04、fullLocalHost02、resume01 的 XML |
| 模型离线复核 | 737 个窗口通过，摘要 DE71FF2C6373E5F5C414FF9D66995BBDDB064B99635C87265D0605374674AE15 | verifier01/stdout.log |
| .NET 和最终包的 x64 Mono 宿主 | 同四个种子各跑四局，每组 210 次推理、207 次决策落地、零错误与回退。逐局检查四席参与、136 实体以及含立直棒 100000 分守恒 | games02、monoFinal |
| 增量 Player 三席 | 三家分别落地 2、1、1 次，零回退。决策耗时 688、38、42、36 毫秒，首次含加载 | smoke02/results/result.json 和 player.log |
| 角色操作 | 蜗牛、臭鼬、猫头鹰、章鱼全部通过入桌、落汗、剩余点数及牌墙检查 | packb/stdout.log 和 build/p6rolesB |
| 打包与验证器 | 构建拒绝非法模型、退役参数、锁超时与取消。伪 Player 失败被记录。探针一正十一负通过，覆盖缺席、回退、调用或落地为零、哈希错、缺标志、异常退出和资产损坏 | build/g6ab、build/g6ap、build/g6av |
| 插件及压缩包 | 共享插件来源检查通过。压缩包内 200 个文件逐个与清单核对通过。解压 208021047 字节，原包 358981567 字节 | plugins01、zip01、build/p6b/files.csv 和 runtime-inputs.json |

恢复测试覆盖实时与读档的全行特征对照、吃碰杠、立直、起手证据缺失，以及普通和四秒制非初始检查点重开。四局宿主测试可通过 dotnet run --project dotnet/tools/Local1300HostProbe -c Release -- 模型路径 新证据目录 重放。四组固定种子只做功能验证。

## 出包与首次失败

- 首次插件编译出现 System.Memory 传递依赖冲突。统一 NuGet 版本后重新执行 tools/unity/build-shared.ps1 和 check-shared-plugins.ps1，保留原有多版本拒绝检查。
- 首轮 Host 使用自定义 artifacts 目录，旧子进程测试按标准输出目录查找 CrashWorker 导致四项失败。另有一次控制权回执重连在断言时仍为 Synchronizing。标准目录独立全量复测 342 项全部通过，未改动重连代码或断言，未确定该次时序差异的根因。读档全行测试首次调用局部诊断读到未实现行，改用完整的 DiagnoseWindow 后通过。原件见 fullLocalHost01 和 table02。
- Unity 编辑器冷导入内存不足。沿用 [Balance25 单机增量方式](LOCAL_BALANCE_MIGRATION.md)，核验并复用原引擎和资源，重编共享层及 Unity App。首次独立 Mono 验证误用了编辑器的 32 位命令行程序，改用嵌入式 x64 Mono。首个增量包 p6a 覆盖 Unity 自带的 System 程序集，三席模型探针通过但蜗牛角色桌面为空。最终 p6b 保留原有 Unity 系统程序集，四角色和三席探针均通过。仅使用 p6b。Unity Roslyn 保留 45 条警告，涉及可空性、重复引用及过时 API。
- 真实增量命令与输入见 build/p6-review/package.ps1、roles-b.ps1、build/p6b/app.rsp、app-sources.csv。常规编辑器入口 tools/unity/build-g2-local-lite-player.ps1 使用 -ModelPath 指向现有模型，调用 tools/local-ai1300/stage-csharp-runtime.ps1，免旧运行时输入。未做 Unity Editor 全量重建、完整比赛多局验收、Android、联机、G2 或上线验收。
- ZIP SHA-256 为 3E49B6E67DA77D2D9F7E2E8671FF9043679BCF4BCE4226F6AB70AFD831E5F0C4。
