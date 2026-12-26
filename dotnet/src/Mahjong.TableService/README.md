# TableService 对局规则配置

服务端用 `TABLESERVICE_MATCH_LENGTH` 选择新桌的赛制。默认值为 `Hanchan`（半庄，每席 100 千术点）。设为 `Tonpuusen` 可使用单机界面中的 1/4 庄，每席 50 千术点。

```powershell
$env:TABLESERVICE_MATCH_LENGTH = 'Tonpuusen'
```

服务端忽略大小写和首尾空白。未设置或仅含空白时采用半庄。其他值会阻止服务启动。

内存和 PostgreSQL 模式下的新桌都采用千术预挂。费用、四风连打和四杠规则由共享的 `GameRuleConfig` 确定。网络协议保持不变。集成测试或可信宿主可以通过 `TableServiceOptions.GameRules` 显式选择产品规则或旧版远端配置 `GameRuleConfig.LegacyRemote`。

修改环境变量只影响新桌。PostgreSQL 冷恢复以检查点中的规则为准。旧远端存档若没有规则版本，必须同时满足初始千术点为 1000 和使用 Legacy 模式两个条件。服务会拒绝恢复未知版本或无法识别的存档。

构建和验证入口见 `doc/BUILD_AND_PACKAGE.md` 和 `doc/TESTING.md`。组件测试无法替代 G2、设备或上线验收。
