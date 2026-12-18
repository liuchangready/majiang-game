# 6.1 长验证任务卡

- 目标：确认本人摸切在权威确认后由独立动态图层呈现；不改变规则、输入、倒计时和旧桌。
- 执行者：本线程；用户明确禁止转派及驱动复核。
- 工作树：`E:/agent-space/thread_20261218_173449_4de8/worktree`；分支 `mesh/task/thread_20261218_173449_4de8`；基线 `6a221fcfc9d0e236128d22f4af34da50dd17f92d`。源码有本任务未提交改动；不读取其他工作树未提交代码作为基线。
- 范围：Table 确认事实匹配、UI/Prototype 几何与动态图层、相关测试及本任务报告；排除规则、权威端、其他工作树和其他进程。
- 固定验收：原请求第 1–5 条及第 1 轮返修要求；包含真实摸切、身份隔离、基线和重复、边界几何、生命周期、输入、第五期回归及真实 Windows Player 截图。组件结果不能代替 Player。
- 阶段 A：工具和依赖短预检，记录缺项。阶段 B：.NET 正负例和构建；C：runner 自检；D：使用 `tools/unity/test-v3-phase4.ps1` 执行指定 EditMode/PlayMode、再按依赖情况构建 Player。Unity 阶段单次上限 1200 秒，Player 1500 秒；锁 `Local\MahjongV5P45UnityValidation`，总等待最多 600 秒、30 秒心跳。禁止终止其他进程。
- 各次运行使用 `build/v3-motion-6-1-<独立标识>` 独占输出；不覆盖历史证据。只清理 runner 明确管理的本任务副产物；首败保留。条件不满足时标 BLOCKED / NOT_RUN，不以旧产物替代。
- Windows 构建还需核对显式模型、Python、编码器与对应源码包身份；默认路径不存在本身不是环境阻塞结论。
- 最终需绑定实际源码 diff、测试 XML 和 Player 包身份；任何后续代码修改须重验受影响阶段。
- 第 2 轮追加：为调查多局 `NOT_YOUR_TURN` 首败，计划将 `git archive 6a221fcfc9d0e236128d22f4af34da50dd17f92d` 解包到本工作树 `build/v3-motion-r3-baseline-source`，仅运行相同多局用例；这是隔离基线构造，不读取其他工作树的未提交文件。输出进入该目录下独占 `build/`，使用同一共享锁、600 秒锁等待、30 秒心跳及 1200 秒 Unity 超时。单次基线通过或失败只能证明该次运行结果，不能单独归因竞态。
