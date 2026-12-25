# 单机开局码牌 V2 迁移记录

2026-12-25，Windows 单机版。直接运行 `C:/Users/sncdc/MahjongBuilds/Balance25/player/Mahjong.exe`，移动时保留整个 player 目录。原 BeamDrag24 保留。开局准备时直接选择目标，原先的 AI 千术开关与出千点费用不变。已发牌的存档恢复时不会重新做牌。

## 迁移范围

D:/majiang 任务起点为 chore/cleanup-step1-20261110 的 70f0ddc0c39cfad00df2cc9f1c0117e0a5d9b9c6。隔离工作树 D:/mj-local-bal-1225，分支 task/local-balance-20261225，核实祖先关系后快进到最新单机发布源码 df4087c3d2ca1279d3888a503a4cb4a6c20b3d25。原任务树 D:/mj-luna-bal-1225 提供最终配置、合成算法及测试。迁移保留单机新版 ShapeAndRecord 入口，使用看破结算后的有效计划。具体参数见 [单机规则](SHUFFLE_BALANCE_V2.md)。

交付包以现有最新 Windows Mono 版 BeamDrag24 为基础，保留拖牌界面、引擎、资源及 LocalAi1300 模型。对照发布源码确认原包的八个共享程序集逐个一致。用 build-shared.ps1 构建新共享层，check-shared-plugins.ps1 通过后把八个运行时程序集同步至独立副本，Google.Protobuf 内容未变。没有重打 Unity 资源。原包、交付包、测试副本各核实 1,551 个文件。交付包只有七个重编译的 Mahjong 共享程序集相对原包变化。

## 验证结果

- .NET 8.0.426 Release。领域 600 项通过，单机权威 340 项通过，均零失败、零跳过。单机内的 26 项开局相关测试另存 XML，未重复计数。对照测试逐一核验 136 张牌的位置、随机消费与原始计划扣费，覆盖四庄位、单人、多人、看破和全部抵消。
- 交付包原始 `-club-check` 通过蜗牛、臭鼬、猫头鹰和章鱼四个角色，覆盖跳过或看破、进桌以及落汗。
- 独立测试副本只改自动点击用的 Mahjong.Unity.App.dll，货币、手牌、UI 及权威层使用交付包原件。依次点击六个目标并确认，从玩家自己的投影核对。六次开局均从 120 扣到 90 点，再落汗后余 80 点。清一色万、索、筒依次为 7、7、7 张，大三元 3 张三元牌，国士 8 种幺九牌，大四喜 7 张风牌。各一次，不能当作达标率或胜率。
- 本轮只验证迁移和单机流程。未重新校准胜率，不代表原测试中的收益差异已经解决，也不涉及联机、设备或 G2 验收。

## 复核入口

本地证据位于工作树下 build/localBalance20261225。task.md 记录阶段计划。domain2.log、host1.log、host1-native.exit、opening.xml、shared1.log、verify1.log、role1.log、menu1.log 和 complete.log 对应上述检查。首次运行监控脚本未读到退出码。领域测试经修正后复跑，单机测试在原进程结束前取得独立句柄，确认原生退出码为 0。临时菜单探针编译保留 Unity 工程现有可空引用警告。未把临时驱动写入交付包。

beam-files.csv 和 player-files.csv 是原包及交付包的 SHA256 清单。sources.csv 记录任务源码与插件，manifest.csv 记录验证原件，测试副本的程序集另见 probe-source.csv。正式验证命令参数见本地记录 commands.txt。
