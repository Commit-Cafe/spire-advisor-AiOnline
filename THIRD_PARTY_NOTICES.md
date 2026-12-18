# 第三方说明

本仓库**不包含**任何第三方模组的文件、模型权重或游戏素材。下面的项目需要玩家各自下载安装，
它们的许可证归各自的作者所有。下表是编写本说明时（2026-12-19）查到的情况，以各项目自己的说明为准。

| 项目 | 用途 | 本模组验证过的版本 | 许可证 | 项目地址 |
|---|---|---|---|---|
| Co-op Bots（CoopBots） | 提供联机房间里的 AI 队友 | 0.41.0（[Release v0.41.0](https://github.com/imbalilang/STS2-Co-op_Bots/releases/tag/v0.41.0)，对应游戏 v0.114.0） | 自有代码 MIT；导入的 CombatSolver、Random Foreseer 保留 MIT 署名；Spire Codex 派生数据适用 PolyForm Noncommercial 1.0.0 | [GitHub](https://github.com/imbalilang/STS2-Co-op_Bots) · [Steam 创意工坊](https://steamcommunity.com/sharedfiles/filedetails/?id=3800805592) |
| RitsuLib（STS2-RitsuLib） | CoopBots 的前置库 | 0.6.16（[Release v0.6.16](https://github.com/BAKAOLC/STS2-RitsuLib/releases/tag/v0.6.16)） | MIT | [GitHub](https://github.com/BAKAOLC/STS2-RitsuLib) · [创意工坊](https://steamcommunity.com/sharedfiles/filedetails/?id=3747602295) |
| SpireAdvisor | 提供选路推荐的模型与本地推理服务（可选） | 1.7.4（[Release v1.7.4](https://github.com/YuuLuo/spire-advisor/releases/tag/v1.7.4)，对应游戏 v0.114.0） | MIT | [GitHub](https://github.com/YuuLuo/spire-advisor) |
| SpireNet 模型权重 | SpireAdvisor 用的模型 | — | 见其发布页 | [GitHub Releases](https://github.com/YuuLuo/spirenet/releases) |
| Slay the Spire 2 | 游戏本体 | v0.114.0 | 商业软件，版权归 Mega Crit Games | [Steam](https://store.steampowered.com/app/2868840/) |

## 本模组对它们的依赖方式

本模组只在运行时用 Harmony 给 CoopBots 和 SpireAdvisor 的若干内部方法打补丁，不修改、不复制它们的文件：

- CoopBots：`BotRuntime.Tick`、`MapRouteOverlay.Update`、`CombatSolver106Host.SolveSeat`，并调用
  `CombatSolver106Host.BuildSolveInputs` 和 `HotSearchCoordinator.Solve`。
- SpireAdvisor：`Scanner.Scan`、`Scanner.BuildDecision`、`RunContext.SeatScreen` / `SeatStatusBits`、`Highlighter.Set`，
  并读取 `AdvisorLoop.AskReply`。

这些都依赖上面两个版本里的内部名字。版本不同时，本模组会核对方法参数和枚举值，对不上就只停用对应的功能并在日志里写明原因。
