# Quickstart — 音效配对修复的离线复核与实战复核

**Feature**: `004-sound-pairing`

## 0 · 一次性准备

```powershell
$root = 'D:\cslol\_repo\Rose'
$tools = 'D:\cslol\Rose\_internal\rose-cslol'      # 已安装的工具（mod-tools 等）
$game  = 'D:\wegameapps\英雄联盟\Game'
```

编译注入器（唯一受支持的编译命令）：

```powershell
csc.exe /nologo /target:exe /platform:anycpu /optimize+ `
  /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll `
  /out:"$env:TEMP\RoseCslol.exe" `
  "$root\cslol-bridge\injector\RoseCslolPaths.cs" `
  "$root\cslol-bridge\injector\RoseCslolBanks.cs" `
  "$root\cslol-bridge\injector\RoseCslolSound.cs" `
  "$root\cslol-bridge\injector\RoseCslolInjector.cs"
```

> `RoseCslolSound.cs` 必须排在 `RoseCslolInjector.cs` 之前（同一编译单元，无 partial 冲突）。

部署：把产物覆盖到 `D:\cslol\Rose\_internal\rose-cslol\RoseCslol.exe`，并同步到仓库 `dist` 副本。

## 1 · 单皮肤离线判定（不启动游戏）

```powershell
& "$tools\RoseCslol.exe" --sound-report 35 35067    # Yone 西部魔影 炽天使，期望 ok / 67 之 67
& "$tools\RoseCslol.exe" --sound-report 266 266033  # Aatrox，期望 same
```

期望 stdout（示例）：

```json
{"champion":35,"skin":35067,"pairState":"ok","reason":"None","source":"mod","refsHit":67,"mediaTotal":67,"…"}
```

`refsHit == mediaTotal` 才是真的成对；`pairState:untouched` 表示这次没有做任何音效修复（overlay 保持原版声音）。

## 2 · 鉴别力自检（证明 oracle 不是"永远 ok"）

```powershell
powershell -NoProfile -File "$root\cslol-bridge\tests\bugs\probe-sound-pairing.ps1" -Root $root
```

探针会：把已配对的 `sndfix` 产物删掉 events 只留 audio → 断言 `--sound-report` 报 `untouched/MediaMismatch`；再用完好的产物断言 `ok`。这一步失败说明判定逻辑退化成恒真。

## 3 · 全量探针

```powershell
powershell -NoProfile -File "$root\cslol-bridge\tests\bugs\run-all.ps1" -Root $root
```

期望结尾 `probes: 12 passed, 0 failed`（原 10 个 + `probe-sound-pairing.ps1` + `probe-live-fingerprint.ps1`）。

> 若出现 `could not stop RoseCslol.exe`：`Rose.exe` 以提权方式启动过它，先手动结束该实例再重跑。

## 4 · 清掉历史"带毒"缓存（一次性）

```powershell
$cache = "$env:LOCALAPPDATA\Rose\cslol-bridge"
Remove-Item "$cache\overlay-cache\*" -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item "$cache\work\sndfix-cache\*" -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item "$cache\live\*.wad.client" -Force -ErrorAction SilentlyContinue
Remove-Item "$cache\live\.fingerprint" -Force -ErrorAction SilentlyContinue
```

删完第一局每皮肤重建一次（20–40 s），之后秒级。

## 5 · 实战复核

1. `Rose.exe` 运行 → 选英雄 → 选皮肤 → 进游戏。
2. 局内按 `Insert` 打开菜单确认皮肤生效（视觉）。
3. 释放 Q/W/E/R 与普攻，确认**技能音效**存在。
4. 退出后看日志：

```powershell
Select-String -Path "$env:LOCALAPPDATA\Rose\cslol-bridge\injector.log" `
  -Pattern 'soundfix:|inject-evaluated|live reset' | Select-Object -Last 30
```

- 必须看到 `soundfix: paired … (67/67 media ids, source=mod)` 或 `base audio is already the skin bank`。
- 不得出现 `soundfix: left skin … untouched: MediaMismatch`（出现即该皮肤这局没有音效修复，需看后面的 `refsHit/mediaTotal`）。
- 不得出现 `dropped the mod's own sfx events bank`（旧行为）。

## 6 · 回滚

```powershell
Copy-Item 'D:\cslol\Rose\_internal\rose-cslol\RoseCslol.exe.bak-<timestamp>' `
          'D:\cslol\Rose\_internal\rose-cslol\RoseCslol.exe' -Force
```

重装上一版安装包（`D:\cslol\_pack\Rose换肤版-1.5.10-setup.exe.bak-<timestamp>`）亦可整体回退。
