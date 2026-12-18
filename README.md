# SpireAdvisor AI Online

和 AI 队友一起爬塔的《杀戮尖塔 2》（Slay the Spire 2）联机玩法，整合成一个模组。

你是房主，带上 1–3 个 AI 队友：它们各自按自己的打法出牌，打完站在原地等你结束回合；
你出牌不再卡画面；地图上不再有一条贯穿到 Boss 的金色路线；想看的话，按 F4 会用方框标出
AI 最推荐的下一个房间和它的概率。你永远是自己点，模组不会替你做任何操作。

![地图上的下一个房间推荐](docs/route_hint_example.png)

## 它解决什么

[CoopBots](https://steamcommunity.com/sharedfiles/filedetails/?id=3800805592) 让官方联机房间里能加 AI 队友，
直接用它有三个问题，本模组各处理一个：

| 问题 | 原因 | 本模组 |
|---|---|---|
| 机器人一出牌画面就卡 | 它每次决策都在主线程上同步跑战斗搜索，3 个机器人时每 5 秒卡 9–21 次，单次 5–450 毫秒 | 把搜索挪到后台线程，主线程只生成局面快照；机器人的反应速度和棋力不变 |
| 地图上有一条金色路线 | 它无条件常开，没有开关 | 默认隐藏 |
| 不知道下一个房间该去哪 | [SpireAdvisor](https://github.com/YuuLuo/spire-advisor) 的 AI 只支持单人局 | 在联机房主局里只放行“选路”这一步：金色方框框出最推荐的下一个房间，并显示“推荐 xx%” |

## 你能得到什么

1. **AI 队友**（来自 CoopBots）：在官方联机房间里添加 1–3 个机器人，替它们选角色和难度。
2. **出牌不卡**（本模组）：后台求解。
3. **干净的地图**（本模组）：隐藏金色路线。
4. **下一个房间推荐**（本模组 + SpireAdvisor）：默认关闭，F4 切换。

## 安装

> 只在 **游戏 v0.114.0** 上测试过，依赖版本见下表。别的游戏版本没有验证，见[已知限制](#已知限制)。

**版本必须对上。** 这一套是按游戏 v0.114.0（Steam 的 public-beta 分支在 2026-11-24 发布的版本）搭配下面这些版本做的。
创意工坊上的 CoopBots 会自动更新到最新版（0.41.2 起对应游戏 v0.115.0），RitsuLib 和 SpireAdvisor 的最新版也对应更新的游戏版本，
所以请按表格从 GitHub Releases 下载指定版本。

| 要装的 | 版本 | 下载 | 是否必需 |
|---|---|---|---|
| Co-op Bots（CoopBots） | 0.41.0 | [GitHub Release v0.41.0](https://github.com/imbalilang/STS2-Co-op_Bots/releases/tag/v0.41.0) 里的 `CoopBots-v0.41.0.zip` | 必需 |
| RitsuLib | 0.6.16 | [GitHub Release v0.6.16](https://github.com/BAKAOLC/STS2-RitsuLib/releases/tag/v0.6.16) 里的 `STS2.RitsuLib.0.6.16.github.zip` | 必需（CoopBots 的前置） |
| SpireAdvisor | 1.7.4 | [GitHub Release v1.7.4](https://github.com/YuuLuo/spire-advisor/releases/tag/v1.7.4) 里的 `SpireAdvisor-v1.7.4-STS2-v0.114.0.zip` | 可选，只为选路推荐 |
| SpireNet 模型权重 | 每个角色一个 `.pt` | [spirenet Releases](https://github.com/YuuLuo/spirenet/releases) | 可选，只为选路推荐 |
| **SpireAdvisor AI Online**（本模组） | 1.0.0 | 本仓库 Releases | — |

**第 1 步：装 CoopBots 和 RitsuLib。** 两个压缩包的结构不一样：

- `CoopBots-v0.41.0.zip` 里有一个 `CoopBots` 文件夹，把它解压到游戏的 `mods` 目录。发布页附带了校验值：
  `CoopBots-v0.41.0.zip` 的 SHA-256 是 `69380223f0c90347e340279b7ff47f561a466eb2c803633f7493587034806791`。
- `STS2.RitsuLib.0.6.16.github.zip` 里没有顶层文件夹，先在 `mods` 下新建 `STS2-RitsuLib` 文件夹，再把压缩包里的内容全部解压进去。

  进游戏后在「模组配置」里确认两者都已启用。CoopBots 0.41.1 也标称支持 v0.114.0，但本模组没有在它上面验证过，请用 0.41.0。

**第 2 步（可选）：装 SpireAdvisor 和模型权重。** 想要地图推荐才需要。下载对应游戏 v0.114.0 的 SpireAdvisor 1.7.4，
按它的[说明](https://github.com/YuuLuo/spire-advisor#readme)放进游戏并放入模型权重。
你打算用哪个角色当房主，就放哪个角色的权重；六个原版角色（铁甲战士、静默猎手、故障机器人、储君、亡灵契约师、愚者）都有。
SpireAdvisor 会在游戏启动时自动拉起本地的 Python 推理服务，第一次需要安装 PyTorch，可能要一到三分钟。

**第 3 步：装本模组。** 从 Releases 下载 `SpireAdvisorAiOnline-vX.Y.Z.zip`，把压缩包里的 `mods` 文件夹解压到游戏目录
（和游戏的 `SlayTheSpire2.exe` 放在一起），最终结构是：

```
<游戏目录>\
  SlayTheSpire2.exe
  mods\
    CoopBots\
    STS2-RitsuLib\
    SpireAdvisor\            （可选）
    SpireAdvisorAiOnline\
      SpireAdvisorAiOnline.dll
      mod_manifest.json
      SpireAdvisorAiOnline.json
```

启动游戏，在「模组配置」里确认 `SpireAdvisor AI Online` 已启用。

## 怎么玩

1. 主菜单 →「多人模式」→「创建」。如果已经有进行中的联机存档，菜单里没有「创建」，需要先把那局打完或放弃。
2. 进入房间后，右侧的 CoopBots 面板里点「+ 添加机器人」，替每个机器人选角色和难度（极速 / 专业 / 作弊）。
3. 准备、出发。你是房主。

| 操作 | 效果 |
|---|---|
| 你结束回合 | 机器人才会结束自己的回合；它们打完手牌会站在原地等你 |
| **F4** | 开 / 关“下一个房间推荐”，屏幕顶部居中提示 2 秒。只在联机对局里有效 |
| 地图上，推荐关着 | 底部居中一行“选路推荐：关 · 按 F4 打开” |
| 地图推荐开着、还没出框 | 底部一行“选路推荐：开 · 正在等 SpireAdvisor 的结果…”，出框后消失 |

只有一个房间可走时显示“自动 100%”。带着药水时，模型的候选里还有“弃药 / 用药”，本模组只取概率最高的“前往”动作，
所以方框一定落在房间上；几个房间的百分比加起来可能不到 100%。

## 配置

`mods\SpireAdvisorAiOnline\SpireAdvisorAiOnline.json`，改完重启游戏：

| 键 | 默认 | 说明 |
|---|---|---|
| `enabled` | `true` | 整个模组的总开关 |
| `async_solver` | `true` | 后台求解。改成 `false` 就回到 CoopBots 原来的同步求解 |
| `solve_budget_cap_ms` | `250` | 单次搜索的时间上限（毫秒）。CoopBots 内部有 250 的下限 |
| `solve_max_nodes_cap` | `0` | 单次搜索的节点上限，0 表示不限（CoopBots 原值 1200） |
| `frame_probe` | `true` | 统计帧时间，出现卡顿或求解时往日志里写一行 |
| `window_seconds` | `5` | 性能统计的窗口（秒） |
| `hide_route_line` | `true` | 隐藏 CoopBots 的金色路线 |
| `route_hint_enabled` | `false` | 选路推荐的开关状态（F4 切换的就是它） |
| `hotkey` | `"F4"` | 切换键，填 Godot 的 `Key` 枚举名 |
| `remember_toggle` | `true` | 记住游戏里切换的结果，下次启动沿用；`false` 则每次启动都是关闭 |
| `show_reminder` | `true` | 地图上常驻的那行提示 |

## 排障

日志在 `%LOCALAPPDATA%\SpireAdvisorAiOnline\SpireAdvisorAiOnline.log`，游戏日志 `godot.log` 里也有同样的行。
启动时应该能看到 `ready. Hotkey: F4 toggles the next-room hint in co-op runs.`，以及上面几行“补丁已安装”。

| 现象 | 先看什么 |
|---|---|
| 游戏提示缺少依赖 | 本模组要求 CoopBots 0.41.0 及以上；先装好 CoopBots 和 RitsuLib |
| 地图上没有推荐框 | 底部那行提示写的是什么 → 没有就按 F4 → 还是不出框就看 SpireAdvisor 是否就绪（它自己的日志在 `%LOCALAPPDATA%\SpireAdvisor\advisor.log`），以及房主角色的权重是否已放入 |
| 日志里写着“SpireAdvisor 的选路推荐不可用”或“没有找到 SpireAdvisor” | SpireAdvisor 没装、没启用，或版本不是 1.7.4。AI 队友和隐藏金色路线不受影响 |
| 日志里写着“CoopBots 的内部结构和预期不一致” | CoopBots 的版本不是 0.41.0。机器人仍能玩，但出牌可能卡顿 |
| 机器人不出牌、回合结束不了 | 多半是开了会新增卡牌 / 遗物的角色或玩法模组，见下 |
| 进战斗的第一两帧卡一下 | 是游戏在加载战斗房间，单机里也有，和机器人无关 |

## 已知限制

- **只在游戏 v0.114.0 上测试过**，依赖的是 CoopBots 0.41.0 和 SpireAdvisor 1.7.4 的内部结构。
  本模组启动时会核对这些结构，对不上就只停用对应功能并在日志里写明原因，不会让游戏崩溃；但没有在其它版本上验证过。
- **联机带 AI 时，请关掉会新增卡牌、遗物、药水的角色或玩法模组**（例如 Watcher）。
  CoopBots 的主求解器遇到模组内容会整场退到弱 AI，弱 AI 打需要做选择的模组牌时还可能卡住，之后所有机器人都不再行动。
- **选路推荐只给房主**，而且房主要用六个原版角色之一（SpireAdvisor 只有这六个角色的模型）。
- 推荐、隐藏路线、后台求解都只在“你是房主”的联机对局里生效；单人局完全不受影响。
- 推荐是 SpireAdvisor 模型的原始动作概率，不是通关率。有药水时房间概率之和小于 100%。
- 真人联机时，所有真人需要安装相同版本的 CoopBots（它的作者的要求）。
- 其它 AI 席位在推荐模型里统一按“没有待处理决策”编码，模型不知道队友投了哪个房间。

## 工作原理

给三个模组各打了一点补丁（Harmony），不修改它们的文件：

- **后台求解**：`CoopBots.BotRuntime.Tick` 前缀当门控。局面变化后，在主线程上调 `CombatSolver106Host.BuildSolveInputs`
  生成快照（一帧只做一个座位，每个 4–7 毫秒），把 `HotSearchCoordinator.Solve` 扔到线程池（每个座位一个任务、并行）；
  这几帧先不让 CoopBots 跑；搜完后放行，由 `CombatSolver106Host.SolveSeat` 的前缀把结果直接还给它。
  后面的选目标、校验、出牌、选牌都是 CoopBots 原来的逻辑。后台搜索 5 秒不返回或出意外异常，本次游戏内退回同步求解。
- **隐藏金色路线**：`CoopBots.MapRouteOverlay.Update` 前缀返回 false。
- **选路推荐**：SpireAdvisor 的模型和编码器本身支持 1–4 个席位，是 C# 这边写死了“只支持单人局”，拦在三处。
  本模组在“联机房主局 + 开关打开”时逐一放行，并且只放行选路：`Scanner.Scan` 开头的人数判断（transpiler）、
  `RunContext.SeatScreen` / `SeatStatusBits`（原本直接抛异常）、`Highlighter.Set`（强制画，且只保留概率最高的“前往”动作）。
  `Scanner.BuildDecision` 的前缀保证地图没打开时什么都不枚举。

## 构建

需要 .NET 9 SDK。游戏目录默认按 Steam 的安装位置，不在那里就用 `Sts2Dir` 指定：

```
cd src
dotnet build -c Release -p:Sts2Dir="D:\Games\Slay the Spire 2"
```

产物在 `src\bin\Release\net9.0\SpireAdvisorAiOnline.dll`。`python build_release.py` 会构建并打好发布包。

`tools\patch-verify` 是离线验证器：加载游戏和依赖模组的程序集、调用本模组的 `Init()`、列出实际挂上的补丁。
它证明不了运行时表现，那要看游戏和日志。

## 许可证与致谢

本仓库的代码以 [MIT](LICENSE) 发布，不含任何第三方模组的文件。本模组依赖的三个项目各自保留自己的许可证，见
[THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)：CoopBots / RitsuLib / SpireAdvisor 的自有代码都是 MIT。
《杀戮尖塔 2》及其素材版权归 Mega Crit Games。

---

## English quick start

**What this is:** one mod that makes AI teammates in *Slay the Spire 2* co-op smooth and clean. You host, add 1–3 bots
(provided by CoopBots), they play their own cards and wait for you to end the turn. This mod runs CoopBots' combat
search on a background thread (no more frozen frames while bots decide), hides the gold route line on the map, and adds
an optional next-room hint (off by default, **F4**) powered by SpireAdvisor: a frame around the recommended room with its
probability. It never clicks anything for you.

**Tested on game v0.114.0 only**, with CoopBots 0.41.0, RitsuLib 0.6.16 and SpireAdvisor 1.7.4.

**Install**

1. Get the exact versions below (the Workshop copies auto-update to builds for newer game versions):
   [Co-op Bots v0.41.0](https://github.com/imbalilang/STS2-Co-op_Bots/releases/tag/v0.41.0) — extract its `CoopBots` folder into the game's
   `mods` directory — and its requirement [RitsuLib v0.6.16](https://github.com/BAKAOLC/STS2-RitsuLib/releases/tag/v0.6.16)
   (`STS2.RitsuLib.0.6.16.github.zip` has no top-level folder: create `mods\STS2-RitsuLib` and extract everything into it).
   Enable both in the in-game mod config.
2. *Optional, for the route hint:* install [SpireAdvisor v1.7.4](https://github.com/YuuLuo/spire-advisor/releases/tag/v1.7.4)
   (the build for game v0.114.0) and drop the model weights for your character, from
   [spirenet releases](https://github.com/YuuLuo/spirenet/releases), where SpireAdvisor's README says.
3. Download `SpireAdvisorAiOnline-vX.Y.Z.zip` from Releases and extract its `mods` folder into the game directory
   (next to `SlayTheSpire2.exe`). Enable the mod in the in-game mod config.

**Play:** Multiplayer → Create → in the lobby use the CoopBots panel to add bots and pick their characters → start.
Press **F4** in a co-op run to toggle the route hint.

**Known limits:** turn off gameplay/character mods that add cards or relics while playing with bots, otherwise CoopBots
falls back to a weak AI and may hang; the hint is host-only and needs a vanilla character as the host; the mod checks the
internal structure of its dependencies and disables a feature (with a log line) instead of crashing if they differ.
Logs: `%LOCALAPPDATA%\SpireAdvisorAiOnline\SpireAdvisorAiOnline.log`.
