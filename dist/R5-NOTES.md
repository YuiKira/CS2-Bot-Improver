# R5 · 好友联机选图与真人饰品 / Private match voting and cosmetics

基于 R4（上游 1.4.10，CounterStrikeSharp 1.0.381）的 Windows 完整包。下载 **release-windows.zip**，不用另装皮肤插件。房主安装即可，互换房主时请两边都更新。

## 安装与升级

1. 完全退出 CS2，备份自定义配置。解压到 CS2 的 `game/csgo`，确认目录为 `game/csgo/addons`，再用 `Panel.exe` 启动机器人模式。
2. 如已单独安装 InventorySimulator，使用包内同一目录的插件和配套 gamedata，避免同时加载两份。包内不含个人库存或密钥。
3. R5 包含 `addons/counterstrikesharp/configs/plugins/GG1MapChooser/GG1MapChooser.json`。有自定义地图配置的房主请保留原文件，按下表合并四项。若此前启用了时间投票，请同时关闭 `TimeLimitSettings.VoteDependsOnTimeLimit`，并保持 `VoteSettings.ChangeMapAfterVote` 为 false。

| 配置项 | R5 |
| --- | --- |
| VoteSettings.EndMapVoteMenuMode | `"both"` |
| WinDrawSettings.VoteDependsOnRoundWins | `true` |
| WinDrawSettings.TriggerRoundsBeforeEnd | `2` |
| WinDrawSettings.ChangeMapAfterWinDraw | `true` |

## 选图与饰品

- **GG1MapChooser 1.8.0-listen1** 在标准 13 胜赛制下一方拿到 11 胜后，于下一回合开始投票。25 秒内可用 W/S 选择、E 确认，也可按聊天菜单提示投票。每人一票，平票随机决胜，比赛结束后再切图。补发晚加入和菜单被占用的玩家，修正 RTV 统计遗漏。两名在场真人提前换图时，默认需要两人都输入 `!rtv`。
- **InventorySimulator 3.8.4-listen1** 集成自 [Ian Lucas 的插件](https://github.com/ianlucas/cs2-css-inventory-simulator/tree/3.8.4)。在 [Inventory Simulator](https://inventory.cstrike.app/) 用自己的 Steam 账号装备物品。房主端默认按玩家 SteamID 请求该站的装备数据，加入时自动加载，不需要 `!ws`。新增库存归属匹配和出生后探员、手套、音乐盒检查。机器人饰品仍由 BotRandomizer 管理。
- 仅供私人机器人对局。排查时可在 `addons/counterstrikesharp/logs` 查找 `[MapVote]` 和 `[InvDiag]`。已做双人投票模拟和本地饰品检查，尚未完成两台电脑的真人联机验证。

## English

Install the full Windows **release-windows.zip** into `game/csgo` with CS2 closed. Start Bot Mode using Panel.exe. Only the host needs the update. Back up custom settings and merge the four voting options above if keeping an existing configuration. Use one copy of InventorySimulator with the bundled gamedata.

Private matches now use WASD and chat ballots with one vote per player and a random tiebreak. Voting starts two wins before the clinch and the map changes after the match. InventorySimulator requests equipped items from inventory.cstrike.app by SteamID and retries missing agents, gloves and music kits on spawn. BotRandomizer remains bot-only. Two-client live verification is pending.
