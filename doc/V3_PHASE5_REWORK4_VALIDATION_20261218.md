# 第五期第 4 轮验证任务卡

- 工作树 `E:/agent-space/thread_20261218_133614_8cb9/worktree`，起点 `19bcfcb424fc095bff4a2758e7a5412527ab9ad2`；不提交、不推送、不改其他工作树或用户实例。
- 优先实现并短测候选失效和换皮；本期 EditMode、PlayMode 拆小组、独立进程运行。使用 `tools/unity/test-v3-phase4.ps1` 的 `-ForceD3D11` 仅切换验证进程图形后端，不改产品或机器设置。
- 共用互斥锁 `Local\MahjongV5P45UnityValidation`，等待最多 600 秒、30 秒心跳、Unity 超时 1200 秒；每组使用 build 下新目录，保留此前 D3D12 资源失败和各组 XML/日志。短组成功后扩大原定回归与 Player 验证。
