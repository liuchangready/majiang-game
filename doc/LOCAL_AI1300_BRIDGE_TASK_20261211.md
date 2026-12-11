# Local Lite 1300 模型接入：bridge 任务卡

## 第五轮复核返修（2026-12-12）

- D-5-01 同包重验完成：`build/ai1300-r6-player-52a4` 的 wrapper 和 Player 均 exit 0，三座各 1 次调用与权威应用、0 fallback；`build/ai1300-r6-verify-52a4/verification.txt` 独立核对日志、数值和清单。原包三项身份核对见 `build/ai1300-r6-identity-52a4`；保留原复核首败。最终增强负例为 `build/ai1300-r6-guards-52a6`，具体说明见 `doc/LOCAL_AI1300_BRIDGE_REWORK_R5_20261212.md`。
- 统计正负例首轮 `build/ai1300-r6-guards-52a4` 的正例实际成功（2+3+5=10），但 `missing-seat` 的夹具数据路径 241 字符，命中既有 240 字符门槛，尚未运行该负例。将夹具各数据子目录改为短数字，使用全新 `build/ai1300-r6-guards-52a5` 和 `build/r6gd52a5` 重试，首败保留；不改变 Player 路径约束或验收断言。
- 同一工作树、分支 `mesh/task/thread_20261211_215748_e682`、HEAD `70f0ddc0c39cfad00df2cc9f1c0117e0a5d9b9c6`。唯一已知未关闭问题 D-5-01：PowerShell 5.1 对 ordered dictionary 的 `Measure-Object -Property calls` 失败；仅修统计输入并用独立正负例检查门禁，不更改生产代码、模型、共享 DLL 或复核新包。
- 保留首败 `build/ai1300-player-r5-51a25efbfa0f4d6d96e8f79452259cb1` 和复核包 `build/51a25efbfa0f4d6d96e8f79452259cb1/player`。先逐项核对包内 exe、模型、encoder 与原包清单；新证据 `build/ai1300-r6-identity-52a4`，正负例 `build/ai1300-r6-guards-52a4`，真实同包验证 `build/ai1300-r6-player-52a4`，独占短数据根 `build/r6data52a4`。不得覆盖既有目录。
- 依次执行 PowerShell 5.1 有非零多座数据的汇总正例与缺座、错误身份、错误 native exit 等负例；再使用原入口、原包和上述新目录运行 Player。共享 Unity 锁最多等待 600 秒，心跳 30 秒，Player 有界超时，只管理自己启动的进程；保留每次失败，不重新长构建或篡改原摘要。

## 第四轮复核后的接续（2026-12-11）
- 资源等待实际结果：`build/ai1300-r5-memory-wait-final.log` 在 600 秒后为 `RESOURCE_TIMEOUT`；20 条心跳采样中物理与提交余量最高分别为 2573316096、3325341696 字节，均低于本候选的 3/3.5 GiB 准入线以及前次 OOM 时实测余量。本轮未启动 Unity；计划输出根和 Player 数据根均不存在。继续保持所有首次失败并等待资源恢复或进一步有证据的峰值修复，不能把预检标为 Player 通过。
- 检查 Player-only 注入顺序时发现专用 C04 场景也会注入；已先确定场景并排除该入口，普通 Lite 行为不变。修改后的宏分支短编译证据为 `build/ai1300-r5-roslyn-scenario-isolation-final/compiler.log`；其他模式和正常三座仍须同包运行验证。
- 最终候选短预检：`build/ai1300-r5-localhost-architecture-final.log` 为 237 项通过、0 跳过、exit 0；共享 DLL 重建 `build/ai1300-r5-shared-architecture-final.log` exit 0 且来源校验 PASS；`build/ai1300-r5-roslyn-architecture-final/compiler.log` 为 Windows Local Lite 宏分支短编译 exit 0。真实模型最新压缩恢复、跨座、故障、stale、吃杠/岭上/宝牌和流局见 `build/ai1300-r5-arch-*.log`；固定 encoder 对照 58 个真实决策一致。真实场外私有 offer 存在期间对手 actor 捕获并送往 worker 的补充检查见 `build/ai1300-r5-privacy-offturn-second.log`，首次在不合法响应窗口尝试被规则拒绝的日志保留。运行时 1341 文件和模型/encoder/source/锁负例分别见 `build/ai1300-r5-stage-architecture-final`、`build/ai1300-r5-guards-architecture-final`。这些不是 Player 验收。等待资源记录 `build/ai1300-r5-memory-wait-final.log`；达到下述连续准入条件并持共享锁后才执行该候选的新输出。

- 编码器来源闭包候选：PyPI `mjai 0.2.1` 的 wheel 与 sdist 已下载核对发布哈希，但其源码 `src/consts.rs` 的 `MAX_VERSION=3`，不支持本模型 v4，已排除，不能冒充兼容。已在独占目录获取上游 Mortal `0cff2b52982be5b1163aa9a62fb01f03ce91e0d2`，源码声明 v4 `(1012,34)`。本机 `cargo`/`rustc`/GCC 均不在 PATH，拟仅在短路径独占目录 `build/r5tc4a8c` 下载校验官方 rustup 和 w64devkit，使用本地 `RUSTUP_HOME`、`CARGO_HOME` 及不修改 PATH 的安装，单作业、关闭 release LTO 的有界构建；按 30 秒心跳保留首败。重建成功后必须核对二进制哈希、Rust 依赖源码/许可证、Python 3.12 x64 及与现有 encoder 在真实座位事件/合法候选上的模型推理，之后才能考虑装包。失败保持原二进制来源未闭合状态。
- `build/r5e4a8c/cargo-build.stderr.log` 首败是 `-lgcc_eh` 缺失：w64devkit 配置为 `--disable-shared`，其维护者说明异常运行时被合入 libgcc 并警告空库掩盖 ABI 问题。故不伪造空库；改为在 `build/r5gcc4a8c` 下载、校验独立的 WinLibs MSVCRT GCC 发行物，检查实际异常库后在全新 `build/r5e4a8d` 重试。此为实际工具链输入改变，原首败不覆盖。
- `build/r5gcc4a8c/extract.stderr.log` 明确记录 Windows 自带 tar 对该归档 LZMA codec 不支持；新 `build/r5gcc4a8d` 复制该已下载归档、重新校验相同 SHA 并使用现有 Unity 7-Zip 解压，属于解压工具输入变更，不修改或覆盖首败。
- 新解压的 `build/r5gcc4a8d/mingw64` 已实际包含 `libgcc_eh.a`；新候选用 `-GccBin build/r5gcc4a8d/mingw64/bin -RunRoot build/r5e4a8d`，其他源码、单作业、无 LTO 和阶段界限不变。
- 第二次编译已完成 Rust 依赖并到达最终链接，`build/r5e4a8d/cargo-build.stderr.log` 记录嵌入式 Python 缺少 `python312` 开发导入库。PyO3 源码显示只有显式 cross 配置且未指定 lib 目录时才启用 `python3-dll-a` 自动生成；新候选 `build/r5e4a8e` 改用 `PYO3_CROSS=1`、CPython 3.12 与已启用的 `generate-import-lib`，不修改原运行时或系统。相同 encoder 的真实 actor 管道对照首两次因嵌入式 Python 不加入脚本目录而失败，修正后 `build/ai1300-r5-encoder-compare-same-third.log` 实际比对 58 次特征与动作，0 不同、0 错误；这些只是工具正例，不是不同 encoder 的一致性证据。
- 第三次编译 `build/r5e4a8e/cargo-build.stderr.log` 显示 PyO3 构建主机自身也需要 Python；新 `build/r5e4a8f` 同时设置现有 Python 路径及目标 cross 配置。失败原件保留。
- 第四次编译 `build/r5e4a8f/cargo-build.stderr.log` 显示 PyO3 导入库生成器按前缀查找 `x86_64-w64-mingw32-dlltool`，而 WinLibs 实际提供 `dlltool.exe`；`python3-dll-a` 自身说明支持 `PYO3_MINGW_DLLTOOL`。新 `build/r5e4a90` 指定该发行物的真实工具，原失败保留。
- 第五次 `build/r5e4a90/cargo-build.stderr.log` 已运行真实 dlltool，但工具按完整输出路径构造临时文件名触发 Windows 路径上限；新 `build/r5e4a91` 使用任务内编译的小包装器，向同一个 dlltool 追加其原生 `--temp-prefix ai1300tmp`，不伪造导入库。每次使用全新目标目录，保留首败。
- `build/r5e4a91` 实际编译及 vendor、metadata 均 exit 0，新 encoder SHA-256 `3267cc2fc76b4b6adec3b3802905f17656b73bcec5e9717df182ee76b0eac076`；`build/r5cmp4a91` 实际通过模型和隐私协议预检，`build/ai1300-r5-encoder-compare-candidate-first.log` 对真实牌局 58 个请求特征、mask、动作全一致。准备唯一来源包根 `build/r5src4a91`，包含固定 upstream、vendor、构建配方及工具链许可文本并校验压缩包，供 Player 打包输入。一次工具链许可文本预检因错误的 mingw 路径返回 404，保留 `build/r5licenses4a91`，已改用上游正确路径在新 `build/r5licenses4a92` 获取 6 个许可文本。
- 已从实际 Unity Burst 编译服务反编译确认其读取 `UNITY_BURST_COMPILER_THREAD`，而 `bcl --help` 在此机器显示默认 15 个编译线程；短进程探针先在 .NET 8 因依赖绑定失败（`build/ai1300-r5-burst-thread-probe-first.log`），改用 Unity 自带 Mono 后实际请求 1/2 得到 1/2 并正常关闭（`build/ai1300-r5-burst-thread-probe-mono-first.log`、`...-mono-two.log`）。新构建仅对子 Unity 进程设置 Burst=1、Job Worker=1、Bee=1，仍保留原构建与用例；物理至少 3 GiB、提交至少 3.5 GiB，均高于上次 Burst OOM 开始时的实际值。此准入不是通过保证。
- 本轮预计独占 Unity 输出 `build/5a91e7c1b9d94cdca17f328e650c5a91`、Player 数据根 `build/5a91d7c1`；运行目录必须预先不存在。最新源码的 236 项 LocalHost 回归、候选源包、锁/错误 hash 负例和依赖预检通过后，实际资源满足门槛才按原脚本共享锁、600 秒锁等待、30 秒心跳与有界超时执行。Unity 失败保留目录，不覆盖以前三次失败。
- 已生成并校验 `build/r5src4a91/encoder-source.zip`，SHA-256 `10c916164af4db95dd279c97cf510515a885a1886ccee609fc20e989f4bd6bb7`，含固定源码、vendored Cargo 依赖、工具链许可与编译配方；Worker 与宿主握手现核对模型、encoder 和 Python 64 位。`build/ai1300-r5-diagnostic-0da205c879b74f1c90905c54b6e3f423` 的独立运行时诊断正例与错误 encoder 负例通过。新增架构检查后须重跑全套与共享 DLL 来源；此前 236 项不是这一候选的最终回归证据。
- 同一 bridge/HEAD，继承独立复核 `build/ai1300-review-r4-21b9826c2bfc4634af9257e807c8677d`。D-1-03/01 的 Player、模型包与分发身份仍未完成；D-1-02 继续覆盖压缩恢复、实时角色换牌及真实鸣牌/流局；D-1-04 用真实 actor/Worker 内存对照，不写请求内容。
- 新增权威存档版本 2：仅在启用本地模型且真正的初始状态下记录轮次、庄家与庄家首摸身份，不保存额外手牌、wall、种子或模型请求；压缩恢复时基于存档内的权威事件和副露重建，每个 Worker 请求只含对应座的起手，校验轮次、庄家和 checkpoint 摘要。旧版 1 无该事实，继续显式安全回退；所有旧版回归不可删除。移动手牌后无法安全重建的历史仍回退。
- 压缩探针首败 `build/ai1300-r5-compact-first.log` 为验证器将 checkpoint API 成功状态 Configured 误判为 Accepted；修正探针并验证实际保存版本后重跑，`build/ai1300-r5-compact-identity.log` 通过。带非初始比分/本场/供托和实际碰牌的压缩 `build/ai1300-r5-compact-pon-first.log` 通过。真实角色 offer 和即时换牌的 actor/Worker 正例 `build/ai1300-r5-privacy-swap-first.log` 通过；后续仍须重新绑定最终源码并完整回归。
- 进行有界真实候选搜索：模型 `9f97e0ef68346ffa147ed3f6b6fa22675e4a503d5f6c1c5d6e4b66630ffe41b0`、已验证的白名单运行时，每局上限 120 秒、每 30 秒心跳，独占 `build/ai1300-r5-matrix-*.log`，不输出私有请求；缺少的事件明确 NOT_RUN，不因未发现就移除验收。全部组件门禁通过且可控峰值有证据改善或物理/提交资源实际恢复后，才根据原锁及上限启动 Unity；若条件未改善，不重复 OOM 配置。

## 第三轮复核后的接续（2026-12-11）

- 继续相同 bridge 分支和 HEAD，复用第三轮独立复核对 233 项 LocalHost、三局模型及原始失败的证据；新源码仍须重验受影响范围。四项未关闭：D-1-01 产品入口同包三座位，D-1-02 安全事件与压缩恢复，D-1-03 资源/包/许可，D-1-04 真实 worker 与真实牌桌故障联动。
- 上次 `build/6583fa9d1b604e2791b1db4d7af45153` 在 3187728384 bytes 物理余量和 3645431808 bytes 提交余量放行后，Burst/LLVM OOM；当时 2.5 GiB 准入不足。新门槛提高到物理和提交各 5 GiB，只是保守阻断而非成功保证。满足门槛前不重启昂贵 Unity 阶段；不终止他人进程、不改系统配置。
- 先对安全 offer、跨座隐私、恢复与真实进程故障补短测试；运行时 staging 明确白名单，不带 `mortal_ini`；以复制后的运行时实际启动模型并跑协议负例。保留首次预检因执行策略导致脚本未启动的失败目录 `build/ai1300-r4-runtime-3d014869f21d4b96aaf3d6942cae1083`，改用进程级 `-ExecutionPolicy Bypass` 后独立输出 `build/ai1300-r4-runtime-a774a0e03c514a0b9415e9e2cbeed90c`。没有修改机器许可或安全配置。
- Unity 长构建仍须使用新 GUID、锁 `Local\MahjongV5P45UnityValidation`、至多 600 秒锁等待、30 秒心跳和每阶段有界退出；相同新包用独立探针验证三座位，保留首败。`libriichi.pyd` 精确对应源代码、构建配方和模型权利来源尚未闭合，不宣称可分发。

- 执行工作树：`E:/agent-space/thread_20261211_215748_e682/worktree`，分支 `mesh/task/thread_20261211_215748_e682`，起点 `70f0ddc0c39cfad00df2cc9f1c0117e0a5d9b9c6`。启动时 `D:/majiang` 分支 `chore/cleanup-step1-20261110`、同一 HEAD；其 `doc/LONG_VALIDATION_TASK_TEMPLATE.md`、`dotnet/Directory.Build.props` 已修改，`.agent_bridge/`、`default.json` 未跟踪，均保留。
- 目标：角色版 Local Lite 的三个 AI 默认使用指定 1300 步模型，保留原千术与权威裁决；无需选择。范围为隔离工作树中的角色 overlay、LocalHost 策略和受控事件适配、仅 Windows Local Lite 装配、运行时及验证。禁止更改原工作区、其他工作树及原 Player；不提交、推送、合并或部署。
- 输入：`D:/majiang-wt/local-ai1300-default-20261211/build/character-overlay.patch`，已通过 `git apply --check`；该任务树三个 OrdinaryPolicy 文件按需移植。模型 `D:/majiang-wt/evaluate-current-student-20261211/build/model.onnx`，实测 SHA256 `9f97e0ef68346ffa147ed3f6b6fa22675e4a503d5f6c1c5d6e4b66630ffe41b0`。原评测适配器不可直接用于产品：错误日志含请求、拒绝千术、初手恢复及比分处理不正确。
- 矩阵：真实合法候选及完整多局、立直、吃碰杠、非自摸、千术、冷恢复、非法输出、超时、崩溃、过期结果、跨座隐私、136 牌和比分守恒；缺项记 NOT_RUN，不按通过计数。
- 阶段 A：核对资产、SDK、模型及运行时、空间、许可/锁。阶段 B：安全事件转换、Worker 生命周期和 Local Lite 接线，短正负例及 .NET 回归。阶段 C：短故障与锁验证，检查日志脱敏、插件来源及许可。阶段 D：B/C 全通过后运行 `powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools/unity/build-g2-local-lite-player.ps1 -RunRoot <本工作树 build 下全新 GUID>`，每次独占目录，保存首败，再运行同包模型实测及清单。阶段 E：记录输入和全包身份、计数、延迟及缺口。
- 共享 Unity 锁 `Local\MahjongV5P45UnityValidation`；等待最多 600 秒、30 秒心跳，构建入口 Unity 阶段默认上限 1500 秒、依赖阶段按脚本 900/1200 秒；取消入口为 `-MutexCancelFile`，仅管理本任务拥有的进程。仅在原因修复、输入变化或资源恢复后重试；禁止绕锁和覆盖历史证据。
- 独占输出计划：本工作树 `build/` 下新 GUID，运行时仅进程管道传座位可见请求，不落盘私密 payload。运行时许可证、目标平台架构、模型行为和恢复语义完成核验前禁止出包宣称通过。
- 当前证据：模型 43,664,195 bytes，哈希符合；现有 Python 3.12.10 Windows AMD64 能导入 onnxruntime 1.23.2、numpy 2.2.6、libriichi；许可证闭包和可分发来源尚未确认。Unity 可执行文件存在。实施与验证尚未完成。

## 本次工作记录（未完成）

- 已应用角色 overlay；另外移植 `LocalAiOptions.cs`、`LocalTableDriver.cs`、`LocalOrdinaryPolicyTests.cs` 的普通策略改动。扩展策略等待上限，策略返回非法索引、抛异常、超时或独立取消时回退；宿主停止取消仍向上传播；超时后的结果不再提交。Basic 异常记录只写类型。重建共享插件及 Unity 验证均未执行，overlay 里的 DLL 不能视为包含本次接口改动。
- `& D:/game_dev_tools/dotnet/dotnet.exe test dotnet/tests/Mahjong.LocalHost.Tests/Mahjong.LocalHost.Tests.csproj -c Release --filter FullyQualifiedName~LocalOrdinaryPolicyTests --logger 'console;verbosity=normal'`：退出 0；该测试入口实际执行全 LocalHost 集合，216 通过、0 失败、0 跳过，耗时 51.911 秒。四个新增策略参数化用例使用真实本地牌局，覆盖有效、越界、首个请求超时及取消，并检查牌和比分守恒；不等同模型推理、真实 worker、过期结果及恢复验证。
- 合成输入模型预检：`& D:/majiang-wt/mortal-s42-strength-20261209/build/teacher-strength-20261209/python/python.exe build/ai1300-bridge-preflight/synthetic_model_smoke.py`，原始输出在同目录 `synthetic_model_smoke.log`。成功加载 CPU session，观测形状、mask 和输出形状符合预期；全零观测、单一合法动作的 4 次推理耗时 31.3、29.0、25.2、25.6 ms，加载 208.9 ms。首条内联命令因 PowerShell 引号产生 Python SyntaxError，未运行模型；改用脚本后成功。合成观测不是实际候选、不能证明产品行为或对局强度。
- 模型默认启用、受控座位事件流及千术转换、可靠中途恢复、进程生命周期和许可闭包均未实现或验证；Worker、真实模型调用、真实对局调用/回退计数、过期结果负例及 Windows Player 均 NOT_RUN。不能生成或交付宣称启用该模型的包。下一步须在单桌 actor 内按同一版本捕获座位授权历史和真实局况；显式处理初始发牌、千术改牌及恢复，补齐合法选项映射和隐私负例，再实现有 owner 的复用进程及超时取消，最后完成同包推理和构建门禁。

## 第二轮返修的候选构建计划

- 首轮尚未完成记录保留如上；本轮在同一 actor 的观测捕获内接入本地座位请求源，Worker 和局面转换仍需通过完整回归与同包验证。现有 `SubmitTileMark:OK` 仅改变标记而不移动实体，因此不向 Worker 发送标记；其他千术标记目前显式 `CHEAT_HISTORY` 回退，不能认定完整千术支持。冷恢复仅在原始开局 checkpoint 仍可用时恢复开局事实，已压缩 checkpoint 尚无模型恢复证明。
- 实测 3 局全 AI 单局：46、38、82 次模型推理；每局四席均有模型动作被接受，三局 136 张与含供托总分 100000 守恒，覆盖南场/供托/本场、立直、碰、荣和；冷恢复前 8 次、恢复后 38 次接受。原始日志在 `build/ai1300-rework-r2-a736498930b04bef86f6335308ebbf20/`。均为组件证据，不是 Unity Player。
- 预定构建根 `build/4d74142f07b54811959a409e121e272a`，必须不存在；测试数据根 `build/d4d74142f07`，执行时独占。长数据根预测 Windows 保存临时文件长度为 274，缩短后低于 240；模型运行时包的最长路径也因此低于 260。输入模型和 `libriichi.pyd` 在构建入口核对固定 SHA-256，复制后验证，完整 Player 清单逐文件哈希。编译目标只在 `G2_LOCAL_LITE && UNITY_STANDALONE_WIN && !UNITY_EDITOR` 注入策略；普通模式、Editor 和其他平台不接入。
- 先运行座位隐私、真实候选及 LocalHost 定向与完整回归；之后 `powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools/unity/build-g2-local-lite-player.ps1 -RunRoot <上述构建根>`；该入口统一持有 `Local\MahjongV5P45UnityValidation`，最多等待 600 秒、30 秒心跳，依赖/测试阶段 900/1200 秒、Player 构建 1500 秒，支持 `-MutexCancelFile` 正常取消并只清理自有进程。现有 runner 会恢复其列出的 Unity 生成噪声文件；这些路径在本工作树未发现用户未提交改动。不得覆盖已有输出或其他工作树。
- 构建后的同包验证使用 `Mahjong.exe -smoke-data <独占数据根> -g2-local-lite-ai-smoke -logFile <独占日志>`；通过真实 Local Lite 路由和 Client 决策自动推进，必须看到三席各有实际推理和权威接受，按日志统计回退及延迟。启动与构建都按共享锁运行、全程保留首次失败。该自动输入不是物理输入或 G2 验收。
- 输入许可尚有明确缺口：`libriichi.pyd` 对应源修订和模型训练数据/权利未核实；包内附带已发现的许可证和原样缺口说明，不把它们视为分发许可闭包通过。
- 第一次正式构建 `build/4d74142f07b54811959a409e121e272a` 的共享 DLL 及来源检查完成，但 Unity EditMode 冷导入在 2026-12-11 22:47:18 以 exit 1 失败，日志中的多个 CoreCLR 进程出现 `0x8007000E`；当时随后的物理与提交空闲约 2 GiB。首败及 manifest 原样保留。根据仓库现有 Unity/Bee 参数将新入口的 job worker 和 Bee 并发均限制为 2，并新增 2.5 GiB 物理及提交余量门槛；负例重跑通过。只有物理和提交余量均恢复到 2.5 GiB 才以全新 GUID 构建根 `build/3949788875a7470899299d588af4f77e` 重试，不终止他人进程或调整机器配置。
- 第二次 `build/3949788875a7470899299d588af4f77e` 在获取共享锁后因实时内存小于 2.5 GiB 于 `MEMORY_ADMISSION` 结束，未启动 Unity；保留独占证据。随后等待到至少 2.75 GiB 的物理与提交余量连续三次可用，再以新输出根 `build/6583fa9d1b604e2791b1db4d7af45153` 执行相同门禁。该重试基于资源恢复和已降低的子进程并发。
