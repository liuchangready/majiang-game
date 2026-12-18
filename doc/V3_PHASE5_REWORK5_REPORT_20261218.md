# 第五期第 5 轮定向返修报告

## 改动

- 继续工作树 `E:/agent-space/thread_20261218_133614_8cb9/worktree`、起点 `19bcfcb424fc095bff4a2758e7a5412527ab9ad2`。未提交、推送或修改其他工作树和用户游戏实例。
- 检查第四轮 Player 日志确认 `页、替、来、源、扣、剩` 不在项目原 Noto Sans SC 字体子集；`✓` 来自牌山格位 TMP 标签。扩充同一项目内置 Noto Sans SC 字体子集，保留原有全部 509 个码点，增加本期文案与动态牌名所需字符，共 547 个，318560 字节，SHA256 `4C4FF8E7DAF63ACE9036728D12034061E256ECB9AC88FC3602DB1B3836F2CAD5`。SDF 仍使用原有动态字体资源链，不依赖系统字体。勾选只使用原有网格矢量图形，不再输出 TMP `✓`。
- 完整 Noto Sans SC 同名源字体仅作只读资源输入：`D:/majiang-wt/caller-c01-r3-review-2cab938b/unity/Mahjong.Unity/Assets/Art/UI/Fonts/NotoSansSC-Regular.ttf`，SHA256 `A3041811A78C361B1DE50F953C805E0244951C21C5BD412F7232EF0D899AF0DA`；不是代码基线。子集工具及原子集备份在 `build/phase5-r5-fonttools/`，fonttools 4.69.1 wheel SHA256 `20E9DFAC71694D9EEAE48BB53C877BDF43B914794D69A769940728A1929CC835`。子集并集包含原码点、牌山相关生产源码与本期字符清单；原有字体名和 Unity GUID 保持。
- 牌山展开时暂时禁用状态确认、动画播报和最新出牌三个文字组件的绘制；收起时恢复各自先前 enabled 状态，不改变对象 active、计时和权威状态。实际决策与倒计时保持显示。
- 新增 `Assets/Resources/V3/phase5-wall-font-characters.txt` 和实际动态牌名/三类槽类型字形测试。Player 探针同时检查内置 TMP 字体、两次面板显示的遮挡状态、页码变化、真实 Applied 回执、四张有效图片以及本期字符和 `U+2713` 缺字日志。用第四轮旧 Player 日志作负控，实际识别出全部七个已知缺字，记录在 `build/phase5-r5-fonttools/player-glyph-negative.txt`。

## 验证结果

- 字体 EditMode 短组 `build/phase5-r5-edit-font-a/xml/EditMode.xml`：1/1；覆盖全部 136 实体的动态牌名、三类槽位和本期文案，含缺字负控。
- 受影响 PlayMode `build/phase5-r5-play-regression-a/xml/PlayMode-graphics.xml`：4/4；含真实 LocalHost 换牌到下一局、普通牌山入口、侧车恢复和对家气泡/旧版回退。五种已选槽失效另在 `build/phase5-r5-play-layout-a/xml/PlayMode-graphics.xml` 的 3/3 组通过。
- `build/phase5-r5-play-layout-b/xml/PlayMode-graphics.xml`：1/1。构造最长状态与可见播报/最新出牌，验证展开时三项被隐藏、收起后恢复；在 1280×720 和 1600×600 分别计算实际状态文本与倒计时文本边界不相交，并检查状态文本适配。截图：`build/phase5-r5-play-layout-b/screenshots/phase5-wall-local-constructed-offer-1280x720.png`、`phase5-wall-local-constructed-offer-1600x600.png`；两张均经查看。此组为构造 offer 与长文案，非自然牌局。
- 独立 Windows Player `build/phase5-r5-player-a/pb/player/Mahjong.exe`：构建成功，Unity 报告 0 错误、249 警告。构建前置应用 EditMode 31/31、字体 EditMode 9/9、C04 PlayMode 5/5、角色 PlayMode 20/20。`build/phase5-r5-player-a/summary.txt` 中第四期正向及三个负向均通过，第五期正向通过。
- Player 第五期为真实 LocalHost 和自动 GraphicRaycaster 点击：普通查看、翻页、预约、触发、合法选换、确认、Applied 回执、两局完成及回菜单；`build/phase5-r5-player-a/smoke-phase5/v3-phase3-smoke-result.json` 记录本期字体覆盖、无遮挡、页面变化、选中、Applied 均为 true，两局及 38 次后续动作完成对账。截图在同目录：`phase5-wall-ordinary.png`、`phase5-wall-paged.png`、`phase5-real-beam-selected.png`、`phase5-real-beam-resolved.png`。自动点击经真实射线和 UI 命令链，并非人工物理鼠标。
- Player 本期字符清单与矢量勾选的缺字日志为 0；Player 原有与本期无关的 `U+7EE7`（继）、`U+7EED`（续）仍在第二局结算标题等处报告，未计入本期通过项。截图为 1280×720；1600×600 证据为上面的 Editor 构造场景。
- 沿用第 4 轮已核验的 .NET 2001、完整 EditMode 141/141、PlayMode 174/174 证据，未将其当成本轮重跑；本轮仅重跑受影响组及 Player 前置。`git diff --check` 通过。共享锁、30 秒心跳、超时与独占输出见各组 `summary.txt` 和日志。

## 首败与限制

- 第 4 轮 Player 缺字首败 `build/phase5-r4-player-final-a/logs/smoke-phase5.player.log:130` 及截图完整保留。本轮短编译首次因 App 程序集不引用 TMP、以及 Player 条件编译程序集与 Editor 测试不匹配而失败，日志在 `build/phase5-r5-fonttools/App-player-short.log` 与 `build/phase5-r5-csc-b9883e1d73c24f86a242b6902bf52ad2/`；改为 UI 提供字体检查、Presenter 提供遮挡状态，并分别按 Player/Editor 配置复编通过。未为测试改变系统字体或产品图形设置。
- 稀有岭上/补充槽组合仍以第 4 轮隔离构造测试为证据；本轮不声称人工物理鼠标或所有 Player 分辨率实机验收。既有静态边界脚本 24 条及基线对照仍见 `doc/V3_PHASE5_REWORK4_REPORT_20261218.md`，该独立门禁未因本轮变更而声称通过。
