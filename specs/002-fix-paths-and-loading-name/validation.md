# 002 验证记录（validation）

日期：2026-12-03　提交基线：`8d51d1a`（HEAD 为 red 参照）

| 项 | 命令 | 结果 |
| --- | --- | --- |
| 静态检查（工作区） | `tools/check-hardcoded-paths.ps1` | `0 hits`，退码 0 |
| 静态检查（HEAD 旧代码） | `tools/check-hardcoded-paths.ps1 -Ref HEAD` | `10 hits`，退码 1（红基线成立，≥5） |
| 探针 01 路径 | `tests/bugs/probe-paths.ps1` | 12 项全 PASS（`01-paths-green.txt`）；对 HEAD 树跑得 `01-paths-red.txt`（`checker green` FAIL，10 hits） |
| 探针 02 加载名 | `tests/bugs/probe-loading-name.ps1` | 4 项全 PASS（`02-loading-name-green.txt`）；红基线 `02-loading-name-red-baseline.txt`（旧日志既无 `stale:` 也无 `-n<sig>` 缓存目录） |
| 探针 03 overlay 复用 | `tests/bugs/probe-overlay-reuse.ps1` | 4 项全 PASS（`03-overlay-reuse-green.txt`，第二次 `overlay cache hit`、无 `tool timeout`、日志无 BOM） |
| 汇总 | `tests/bugs/run-all.ps1` | `probes: 3 passed, 0 failed`，退码 0 |
| 单元测试 | `python -m unittest lcu.tests.test_lockfile_folders injection.tests.test_tools_detection` | 5 tests OK（`test_tools_detection` 已按新 API 重写） |
| 编译 | `tools/build-injector.ps1` | `RoseCslol.exe` 30,720 B，仅有 `CS0649` 警告 |
| `--probe` 契约 | `RoseCslol.exe --probe` | 7 行 `key=value`，`config/game/client/lockfile/tools/pending/overlay` 全部存在，退码 0 |
| Rose 打包 | PyInstaller 6.3.0 / Python 3.12.12 | `Rose.exe` 5,292,101 B；`_internal\rose-cslol` 10 个文件；`_internal\tools\disable-lol-autostart.ps1` |
| 启动 | `Rose.exe` | pid 24200 responding，日志 `APP STATUS: READY` + `[INJECT] cslol injector: ...`，无 LTK、无 Traceback |
| 安装包 | `build-inno.ps1 -Version 1.5.10` | `Rose换肤版-1.5.10-setup.exe` 53.05 MB |
| 安装回归 | `/VERYSILENT /CURRENTUSER /DIR=%TEMP%\rose-002` | 1,145 文件；injector 30,720；autostart 脚本、`rose-skin-bridge` 插件就位；`hashes.game.txt` links=2；泄漏扫描 `leaks=0` |
| 卸载回归 | `unins000.exe /VERYSILENT` | 退码 0，目录消失，`%LOCALAPPDATA%\Rose\historic.json` 保留 |
| 安装副本 `--probe` | `%TEMP%\rose-002\_internal\rose-cslol\RoseCslol.exe --probe` | 7 行正确，`tools` 指向安装目录内的 `rose-cslol` |

## T054 三布局

- 布局 A（`D:\wegameapps\英雄联盟`）：实测通过，见上表 `--probe`。
- 布局 B（`D:\GAME\lol\英雄联盟(26)`）与布局 C（`C:\Riot Games\League of Legends`）：解析路径已完全改由 `config.ini` 的 `leaguepath` / `clientpath` 推导（`RosePaths.Resolve`），不再有任何字面量；这两台机器上无法在本机制造，需用真实用户机器上的 `--probe` 输出复核（用户可在 Rose 目录运行 `_internal\rose-cslol\RoseCslol.exe --probe` 并把 7 行贴回）。