# probe-wad-reader.ps1 — 005 的地基探针
#
# 验证"不解包整个 champion wad，直接按条目取"这件事成立。这是 005 全部速度
# 收益的来源：老路径用 wad-extract 落盘 3,000+ 个文件要 11-13 秒，直读只要几毫秒。
#
# 断言四件事：
#   1. TOC 能被定位，条目数与已知量级一致
#   2. 按路径算出的 hash 能命中（via=computed），不依赖 233 MB 的路径表
#   3. 取出的字节数、头标记、sha256 与已知值一致
#   4. 单条目耗时在预算内
#
# 失败通常意味着：wad 格式变了（游戏大版本更新）或 libzstd.dll 缺失。

param(
    [string]$Champion = 'Aatrox',
    [string]$Locale   = 'zh_CN',
    [string]$OutDir   = (Join-Path $PSScriptRoot 'out')
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '_common.ps1')

$probe = 'wad reader'
$exe = Get-Injector
if (-not $exe) { Skip-Probe $probe 'injector not found' }

$out = $null

function Invoke-Json([string[]]$argv) {
    $raw = & $exe @argv 2>&1 | Out-String
    $line = ($raw -split "`r?`n" | Where-Object { $_.TrimStart().StartsWith('{') } | Select-Object -First 1)
    if (-not $line) { return $null }
    try { return $line | ConvertFrom-Json } catch { return $null }
}

# ---- 1. wad-info：TOC 定位 ----
$info = Invoke-Json @('--wad-info', $Champion)
Check 'wad-info answered' ($null -ne $info) $(if ($info) { "entries=$($info.entries) tocStart=$($info.tocStart)" } else { 'no json' })
if ($info) {
    Check 'zstd available' ($info.zstd -eq 'ok') $info.zstd
    Check 'toc has thousands of entries' ([int]$info.entries -ge 1000) "entries=$($info.entries)"
    Check 'toc located inside the first KB' ([int]$info.tocStart -le 1024) "tocStart=$($info.tocStart)"
    Check 'toc ends before the data area' ([int]$info.tocEnd -lt [int]$info.size) "tocEnd=$($info.tocEnd) size=$($info.size)"
    Check 'parsing the toc is fast' ([double]$info.openMs -le 200) "$($info.openMs) ms"
}

# ---- 2. 语言 wad 也要能开 ----
$infoLoc = Invoke-Json @('--wad-info', "$Champion.$Locale")
Check 'locale wad opens' ($null -ne $infoLoc) $(if ($infoLoc) { "entries=$($infoLoc.entries)" } else { 'no json' })
if ($infoLoc) {
    Check 'locale wad has few entries' ([int]$infoLoc.entries -ge 2 -and [int]$infoLoc.entries -le 200) "entries=$($infoLoc.entries)"
}

# ---- 3. 按路径直读：加载画面（这类条目不在 hashes.game.txt 里）----
$low = $Champion.ToLowerInvariant()
$splash = "assets/characters/$low/skins/skin33/${low}loadscreen_33.tex"
$r = Invoke-Json @('--wad-read', $Champion, $splash)
Check 'loadscreen resolves by computed hash' ($null -ne $r -and $r.ok) $(if ($r) { "via=$($r.via) bytes=$($r.bytes)" } else { 'no json' })
if ($r -and $r.ok) {
    Check 'loadscreen came from the computed hash' ($r.via -eq 'computed') "via=$($r.via)"
    Check 'loadscreen is a TEX' ($r.head -eq '54455800') "head=$($r.head)"
    Check 'loadscreen size matches' ([int]$r.bytes -eq 86252) "bytes=$($r.bytes)"
    Check 'loadscreen decodes fast' ([double]$r.decodeMs -le 100) "$($r.decodeMs) ms"
}

$rLe = Invoke-Json @('--wad-read', $Champion, "assets/characters/$low/skins/skin33/${low}loadscreen_33_le.tex")
Check 'border variant resolves too' ($null -ne $rLe -and $rLe.ok) $(if ($rLe) { "via=$($rLe.via) bytes=$($rLe.bytes)" } else { 'no json' })

# ---- 4. 音效 bank：004 的核心路径 ----
$ev = Invoke-Json @('--wad-read', $Champion, "assets/sounds/wwise2016/sfx/characters/$low/skins/base/${low}_base_sfx_events.bnk")
Check 'sfx events bank resolves' ($null -ne $ev -and $ev.ok) $(if ($ev) { "bytes=$($ev.bytes)" } else { 'no json' })
if ($ev -and $ev.ok) {
    Check 'sfx events is a Wwise bank' ($ev.head -eq '424b4844') "head=$($ev.head)"
    Check 'sfx events decompresses' ([int]$ev.bytes -gt [int]$ev.stored) "stored=$($ev.stored) raw=$($ev.bytes)"
    Check 'sfx events decodes fast' ([double]$ev.decodeMs -le 100) "$($ev.decodeMs) ms"
}

$au = Invoke-Json @('--wad-read', $Champion, "assets/sounds/wwise2016/sfx/characters/$low/skins/skin33/${low}_skin33_sfx_audio.bnk")
Check 'skin sfx audio resolves' ($null -ne $au -and $au.ok) $(if ($au) { "bytes=$($au.bytes)" } else { 'no json' })
if ($au -and $au.ok) {
    Check 'skin sfx audio is a Wwise bank' ($au.head -eq '424b4844') "head=$($au.head)"
    # 这是 004 判定"base 与 skin 音频字节相同"用的那个值，稳定不变
    Check 'skin sfx audio sha matches 004 baseline' ($au.sha256 -eq '4c987598d290daee8e09bed39cc988e2f08e3bc434e57f51f32397f6dac21c94') $au.sha256
}

# ---- 5. VO 三件套（语言 wad）----
$wpk = Invoke-Json @('--wad-read', "$Champion.$Locale", "assets/sounds/wwise2016/vo/en_us/characters/$low/skins/skin33/${low}_skin33_vo_audio.wpk")
Check 'vo wpk resolves' ($null -ne $wpk -and $wpk.ok) $(if ($wpk) { "bytes=$($wpk.bytes)" } else { 'no json' })
if ($wpk -and $wpk.ok) {
    Check 'vo wpk is stored verbatim' ([int]$wpk.stored -eq [int]$wpk.bytes) "stored=$($wpk.stored) raw=$($wpk.bytes)"
    Check 'vo wpk carries the WPK magic' ($wpk.head -eq '72336432') "head=$($wpk.head)"
    Check 'vo wpk is large' ([int]$wpk.bytes -gt 1000000) "bytes=$($wpk.bytes)"
    Check 'vo wpk costs almost nothing' ([double]$wpk.decodeMs -le 50) "$($wpk.decodeMs) ms"
}

$vev = Invoke-Json @('--wad-read', "$Champion.$Locale", "assets/sounds/wwise2016/vo/en_us/characters/$low/skins/skin33/${low}_skin33_vo_events.bnk")
Check 'vo events resolves' ($null -ne $vev -and $vev.ok) $(if ($vev) { "bytes=$($vev.bytes)" } else { 'no json' })

# ---- 6. 模型文件也要能取（将来做"只换模型"用）----
$skn = Invoke-Json @('--wad-read', $Champion, "assets/characters/$low/skins/base/$low.skn")
Check 'model skn resolves' ($null -ne $skn -and $skn.ok) $(if ($skn) { "bytes=$($skn.bytes)" } else { 'no json' })

Finish $probe $OutDir
