# Quickstart: 游戏数据自更新与独立品牌化

**Input**: [plan.md](./plan.md) | **Contracts**: [contracts/](./contracts/)

下面是 6 个可运行的验证场景，用来证明 FR-001~FR-013 真的成立。全部在**测试机**上做，不碰现役安装。

约定：

```powershell
$Proj   = 'D:\cslol\_repo\Rose'
$Py     = 'D:\cslol\_build\venv312\Scripts\python.exe'
$Tools  = "$env:TEMP\rose-qs\injection\tools"      # 模拟 tools 目录
$Data   = "$env:TEMP\rose-qs\data"                 # 模拟 %LOCALAPPDATA%\Rose
```

首次准备：

```powershell
New-Item -ItemType Directory -Force $Tools,$Data | Out-Null
Copy-Item 'D:\cslol\Rose\_internal\injection\tools\hashes.game.txt' $Tools
```

---

## 场景 1 — 索引已是最新，不发第二次下载（US1 / FR-001）

1. 生成一份与本地内容匹配的清单，写入 `$Data\data-manifest.local.json`，并把清单放到本地 HTTP 服务。
2. 运行检查：

```powershell
cd $Proj
& $Py -m utils.update --tools $Tools --data $Data --manifest http://127.0.0.1:8000/data-manifest.json --client-build 16.23.840.6595 -v
```

**期望**：输出 `current`；`$Tools\hashes.game.txt` 的 `LastWriteTime` **不变**；`data-manifest.local.json` 的 `lastCheckResult` 为 `current`。

---

## 场景 2 — 伪造「过期」清单，触发下载与原子替换（US1 / FR-002、FR-003）

1. 起一个本地 HTTP 服务，提供改了 `generatedAt` 的清单 + 一个真 zip。
2. 再跑场景 1 的命令。

**期望**：
- 输出 `updated`；
- `$Tools\hashes.game.txt` 的 `sha256` 等于清单里的值；
- `$Tools\.incoming\` 为空（临时文件已删）；
- `data-manifest.local.json` 的 `sha256` 与磁盘文件一致。

---

## 场景 3 — 篡改 sha256，必须拒绝并保留旧索引（FR-003 / US1-AC2）

1. 把清单里的 `index.sha256` 改成 64 个 `0`。
2. 跑同一条命令。

**期望**：
- 输出 `failed`；
- `$Tools\hashes.game.txt` **字节数、sha256、修改时间全部未变**；
- `data-manifest.local.json` 的 `lastError` 含 `sha256 mismatch`；
- 退出码非 0（便于 CI 断言）。

---

## 场景 4 — 断网降级（US1-AC3 / FR-004）

1. 把清单 URL 指向一个必定连不上的地址（如 `http://127.0.0.1:9/x.json`）。

**期望**：
- 3 秒内返回 `failed`，**不抛异常**；
- 进程总耗时 < 5 秒（不阻塞）；
- 旧索引可用性不受影响：随后执行换肤仍然成功。

---

## 场景 5 — 版本号单调性（US2 / FR-005、FR-006）

```powershell
cd $Proj
& $Py -m utils.update.version check --current (Select-String -Path config.py -Pattern '^APP_VERSION').Line
# 发布端校验（读远端 Release 列表里的最高版本）
& 'D:\cslol\_pack\publish-release.ps1' -File 'x' -AssetName 'x.zip' -DryRun
```

**期望**：
- 本地版本低于远端最高版本时，`check` 输出 `stale` + 远端版本号；
- 本地版本等于远端时，`publish-release.ps1 -DryRun` **拒绝**上传并打印 `版本号未递增`。

---

## 场景 6 — 埋点开关与脱敏（US3 / FR-008~FR-010）

```powershell
cd $Proj
& $Py -m utils.telemetry --data $Data --emit install
& $Py -m utils.telemetry --data $Data --emit skin_failed --stage overlay_build --detail "C:\Users\29978\AppData\Local\Rose\logs\x.log"
Get-Content "$Data\telemetry\events-*.jsonl"
```

**期望**：
- 落盘两行，`name` 分别为 `install`、`skin_failed`；
- 第二行的 `detail` 里 `C:\Users\29978` 已被替换为 `C:\Users\*`；
- 把 `config.ini` 的 `telemetry=0` 后再 `--emit install`：**文件不增长**。

---

## 场景 7（回归）— 换肤链路不受影响

```powershell
& 'D:\cslol\Rose\_internal\rose-cslol\RoseCslol.exe' --test 266 266033
```

**期望**：仍然输出 `mkoverlay exit=0 ... overlay ok: ...`，`injector.log` 追加一行。证明本特性没有侵入注入链路。

---

## 失败判据（任一出现即视为未达标）

- 场景 2/3 之后 `hashes.game.txt` 出现半截内容或大小变化而 `sha256` 不匹配；
- 场景 4 阻塞超过 5 秒或抛未捕获异常；
- 场景 6 的事件里出现完整用户名或绝对路径含用户名；
- 场景 7 的 `RoseCslol.exe --test` 退出码非 0。
