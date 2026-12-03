# Bug verification — soundfix-file-not-found

- Verified at: 2026-12-03 20:54–20:57 (Asia/Shanghai)
- Fixed artifact: `cslol-bridge/injector/RoseCslolInjector.cs` → `RoseCslol.exe` 27,136 B
- Installer: `D:\cslol\_pack\Rose换肤版-1.5.10-setup.exe` 53.05 MB (2026-12-03 20:56:55)

## 结果

| 验收项 | 结果 | 证据 |
| --- | --- | --- |
| 启动能定位 config.ini | PASS | `20:55:13 | config: C:\Users\29978\AppData\Local\Rose\config.ini` |
| 游戏目录按 config 解析 | PASS | `20:55:13 | game=D:\wegameapps\英雄联盟\Game` |
| lockfile 按 clientpath 解析 | PASS | `20:55:13 | league root=D:\wegameapps\英雄联盟 lockfile=D:\wegameapps\英雄联盟\LeagueClient\lockfile` |
| 工具目录可诊断 | PASS | `20:55:13 | tools dir=D:\cslol\Rose\_internal\rose-cslol` |
| 构建/注入回归 | PASS | `--test 266 266033` → `overlay cache hit` / `overlay ok`；实测对局 `injected champ=80 skin=80038 in 11648 ms` + `redirected wad: DATA/FINAL/Champions/Pantheon.wad.client` |
| 缺工具时报明确路径 | PASS（代码路径） | `soundfix skipped: missing tool <path>` / `mkoverlay skipped: missing tool <path>` |
| 安装包含新注入器 | PASS | 装后 `rose-cslol\RoseCslol.exe` = 27,136 B，`wad-extract.exe`/`mod-tools.exe` 均存在 |
| 卸载无残留 | PASS | `uninstall left: False` |

## 未覆盖

- 第三方机器（`D:\GAME\lol\英雄联盟(26)`、`D:\app\LOLRose`）无法本地复现，需用户实测后回报 `config:` / `game=` / `league root=` 三行日志。
- 若那台机器确实是 `wad-extract.exe` 被杀软删除，新日志会直接写出缺失路径，需要用户加白名单后重装。