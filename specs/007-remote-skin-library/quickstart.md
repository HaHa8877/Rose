# Quickstart: 007 远程皮肤库

## 0. 先确认源是活的（30 秒）

```powershell
# 目录（走代理；本机直连 raw.githubusercontent.com 会 000）
curl.exe -sSL -x http://127.0.0.1:30000 -o $env:TEMP\idx.json `
  https://raw.githubusercontent.com/HaHa8877/LeagueSkinsNew/main/index.json
(Get-Item $env:TEMP\idx.json).Length      # 期望 352,305 左右

$j = Get-Content $env:TEMP\idx.json -Raw | ConvertFrom-Json
$j.patch                                   # 期望 16.23
($j.champions.PSObject.Properties.Name).Count   # 期望 173
$j.champions.Diana.skins.'1'               # 期望 Dark Valkyrie Diana
```

## 1. 拉一个包看形状（60 秒）

```powershell
curl.exe -sSL -x http://127.0.0.1:30000 -o $env:TEMP\bm.fantome `
  'https://raw.githubusercontent.com/HaHa8877/LeagueSkinsNew/main/skins/Aatrox/Blood%20Moon%20Aatrox.fantome'
(Get-Item $env:TEMP\bm.fantome).Length     # 期望 462,249

Expand-Archive $env:TEMP\bm.fantome -DestinationPath $env:TEMP\bm -Force
Get-ChildItem $env:TEMP\bm -Recurse -File | Select-Object Name,Length
# 期望：info.json ~170 B / build.json ~16 KB / sunshine-ltk.json ~5 KB / Aatrox.wad.client ~460 KB

& 'D:\cslol\Rose\_internal\rose-cslol\RoseCslol.exe' --wad-info "$env:TEMP\bm\WAD\Aatrox.wad.client"
# 期望 entries: 5，tocStart: 272
```

## 2. 手工把包放进缓存，验证注入链路不变（2 分钟）

```powershell
$slot = Join-Path $env:LOCALAPPDATA 'Rose\skins\266\266090'
New-Item -ItemType Directory -Force -Path $slot | Out-Null
Copy-Item $env:TEMP\bm.fantome (Join-Path $slot '266090.fantome') -Force

$exe = 'D:\cslol\Rose\_internal\rose-cslol\RoseCslol.exe'
Remove-Item (Join-Path $env:LOCALAPPDATA 'Rose\cslol-bridge\overlay-cache\266\266090') -Recurse -Force -EA SilentlyContinue
$t0 = Get-Date; & $exe --test 266 266090 | Out-Null; ((Get-Date)-$t0).TotalMilliseconds
# 期望：冷 3,000–5,000 ms，热 1,000–2,000 ms
Get-ChildItem (Join-Path $env:LOCALAPPDATA 'Rose\cslol-bridge\overlay-cache\266\266090') -Recurse -File |
  Select-Object Name,Length
# 期望：只有 DATA\FINAL\Champions\Aatrox.wad.client（~110 MB），没有 Map*
```

> 这一步不依赖 007 的任何代码——它证明"新源的包 + 现有注入器"已经能工作。

## 3. 实施后要跑的三条新探针

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File D:\cslol\_repo\Rose\tests\bugs\probe-catalog.ps1
# 断言：目录可解析 / champions 173 / patch 非空 / 断网时用快照 / 不写 skins\

powershell -NoProfile -ExecutionPolicy Bypass -File D:\cslol\_repo\Rose\tests\bugs\probe-download.ps1
# 断言：单包下载成功并落浅层 / sha256 与记录一致 / 404 → http-4xx /
#       断网 → offline / 连点只发一次请求 / 失败不删旧包

powershell -NoProfile -ExecutionPolicy Bypass -File D:\cslol\_repo\Rose\tests\bugs\probe-cache-budget.ps1
# 断言：超预算按 lastUsedAt 淘汰 / imported 不被淘汰 / 当前注入中的包不被淘汰 / 记录与文件一致
```

## 4. 全量回归

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File D:\cslol\_repo\Rose\tests\bugs\run-all.ps1
# 期望 probes: 23 passed, 0 failed（现 20 + 三个新探针）
```

只跑一个套件：**不要**同时起两个 `run-all.ps1`，它们会抢 `tests\bugs\out\*.txt` 并产生假红。

## 5. 验证"本地库真的不再被扫描"

```powershell
# 造 1,000 个假包
1..1000 | ForEach-Object {
  $d = Join-Path $env:LOCALAPPDATA ("Rose\skins\999\{0}" -f $_)
  New-Item -ItemType Directory -Force -Path $d | Out-Null
  Set-Content (Join-Path $d "$_.fantome") 'x'
}
# 启动 Rose，看时间与日志
# 期望：首启耗时不比空目录多 200 ms 以上；日志里没有 "scanned/skins found" 之类统计
```

## 6. 回滚

```powershell
cd D:\cslol\_repo\Rose
git revert --no-edit <007 的提交>
# 重新打包 Python 外壳（改了 Python 必须重打，否则包里还是旧源码）
& 'D:\cslol\_build\venv312\Scripts\python.exe' -m PyInstaller Rose.spec --noconfirm --clean
robocopy dist\Rose D:\cslol\Rose /E /XF hashes.game.txt /NFL /NDL /NJH /NJS /NP
```

## 7. 已知坑（都是这几轮踩过的）

| 坑 | 现象 | 处理 |
| --- | --- | --- |
| 忘了重打 PyInstaller | 改了 Python 但行为不变 | `Rose.exe` 是源码副本，必须重打再 `robocopy` |
| 探针改活配置 | 用户下一局用假游戏路径、无换肤 | 探针必须用 `ROSE_CONFIG` 指向 `%TEMP%` 副本 |
| 两个套件并跑 | `FileOpenFailure` + 假红 | 串行跑 |
| `edit` 丢 BOM | 中文 fixture 变乱码，套件内假红 | 编辑后补 `EF BB BF` |
| 直连 raw.githubusercontent | DNS 失败 / 000 | 走 `http://127.0.0.1:30000` |
| `curl --noproxy '*'` + `-x` | 互相抵消，仍失败 | 只留 `-x` |
