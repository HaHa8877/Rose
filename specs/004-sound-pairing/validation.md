# Validation · 004 音效配对修复

**验收时间**：2026-12-05
**被测构建**：`RoseCslol.exe` 63,488 B（`csc` /optimize+，C# 5 / .NET 4.x）
**部署位置**：`D:\cslol\Rose\_internal\rose-cslol\RoseCslol.exe`（备份 `RoseCslol.exe.bak-20261205`）

## Phase 13 · 验收表

| 项目 | 期望 | 实测 | 结论 |
|---|---|---|---|
| FR-001 成对判据 | mod 自带 events 指向目标 audio 的全部 media id | `777/777065` → `67/67`（Yone skin65）、`266/266033` → `99/99`（Aatrox skin33） | PASS |
| FR-002 base audio 恒写 | overlay 的 `.../base/<champ>_base_sfx_audio.bnk` 尺寸 = 皮肤 audio | `Yone.wad.client` base audio 1,425,733 B = `yone_skin65_sfx_audio.bnk` | PASS |
| FR-003 不再拆配对 | 任何新增日志都不得出现 `dropped the mod's own sfx events bank` | 矩阵 30 对、pairing 深链均 0 命中 | PASS |
| FR-004 events 只由一方提供 | `source=mod` → sndfix 恰 1 文件；`source=game-skin` → ≥2 文件 | 5 个 mod 对均 1 文件，4 个 game-skin 对均 2 文件 | PASS |
| FR-005 `same` 不写空复制 | 266/266033 不产 sndfix | `--sound-report` → `same/IdenticalBytes`，无 `sndfix_266033` | PASS |
| FR-006 失败整对不动 | 判配失败 → 不写 sndfix + 明确日志 | `probe-sound-paths` case 2：`ships no sfx audio bank, leaving the game's own sound alone` | PASS |
| FR-007 可判定 | `--sound-report` 退码 0/4/2 与 JSON 字段齐全 | 20 个字段齐全，`ok|same`→0、`untouched`→4 | PASS |
| FR-008 缓存与游戏同步 | marker schema 3 + `gameWad` 变化即失效 | 30/30 overlay 均有 schema 3 marker；伪造指纹实验触发一次 `live reset` | PASS |
| FR-009 工具偶发失败可恢复 | `mkoverlay` 失败重试一次 | `probe-failure-logs` 断言恰 1 条失败行且重试成功 | PASS |
| SC-001 覆盖面 | ≥10 对、≥5 英雄 | 30 对 / 15 英雄，9 个真配对 | PASS |
| SC-002 判配准确 | 每个 `ok` 对都能被 `--pair-check` 复核为 ok | pairing 深链 2 对 + 矩阵 9 对全部复核 ok | PASS |
| SC-003 切换延迟 | 缓存命中 <1000 ms | A 10 ms、B 25 ms（修 R12 前为 8 ms / 1076 ms） | PASS |
| SC-004 缓存体积 | `work\game` 不再无界增长 | 11.2 GB → 0.6 GB（清 43,249 个非 bank 文件 / 约 10.6 GB） | PASS |
| SC-005 探针总数 | 12 个探针全绿 | `probes: 12 passed, 0 failed` | PASS |
| SC-006 真实对局 | 换肤后技能音效存在 | 待用户侧确认 | 待验 |

## 逐个探针结果（`tests\bugs\run-all.ps1`）

```
ok   probe-paths.ps1              ok   probe-sound-matrix.ps1
ok   probe-loading-name.ps1       ok   probe-live-fingerprint.ps1
ok   probe-overlay-reuse.ps1      ok   probe-layouts.ps1
ok   probe-sound-paths.ps1        ok   probe-inject-timing.ps1
ok   probe-sound-cache.ps1        ok   probe-failure-logs.ps1
ok   probe-sound-pairing.ps1      ok   probe-package.ps1
probes: 12 passed, 0 failed
```

## 本轮修掉的五个真 bug（全部由探针发现，不是推测）

1. **live 重置从未生效**：`PopulateLive` 用顶层 `GetFiles(Live, "*.wad.client")`，而 live 是 `DATA\FINAL\Champions\` 树形镜像 → 一个都删不到，2.3 GB 旧补丁一直遮住新数据。改 `SearchOption.AllDirectories`。
2. **指纹口径错**：按 overlay 内容取指纹 → 换英雄就被判成"游戏打补丁"。改为对游戏自身 champion wad 的 `name:size:mtime` 取 SHA-256。
3. **`same` 语义错**：没有自带 bank 的皮肤被报成"已验证配对"（`same/IdenticalBytes`），把"没音效"伪装成"配对成功"。改为 `untouched/NoTargetAudio`。
4. **modscan 缓存键不稳**：只用 wad 长度作键，同尺寸重解命中旧扫描 → 报告说 game-skin、构建说 mod。
5. **报告与构建输入不一致**（R11）：`--sound-report` 在 mod 尚未解出时只看游戏 events，与构建结论相反。改 `ModWadForReport()` 从 fantome 解到扫描目录。

外加一处性能回归（R12）：`PruneCaches` 按数量裁剪 `work\mods`，把刚热好的 mod 删掉，导致一局内第二次选皮肤要重建（1076 ms）。改为按时间老化。

## 复核方法（可重跑）

```powershell
cd D:\cslol\_repo\Rose\tests\bugs
.\run-all.ps1 -Root D:\cslol\_repo\Rose          # 期望 probes: 12 passed, 0 failed

$exe = 'D:\cslol\Rose\_internal\rose-cslol\RoseCslol.exe'
& $exe --sound-report 777 777065                 # state ok / source mod / 67/67
& $exe --sound-report 266 266033                 # state same / IdenticalBytes
& $exe --sound-report 266 266020                 # untouched / NoTargetAudio
```

## 回滚

```powershell
Copy-Item 'D:\cslol\Rose\_internal\rose-cslol\RoseCslol.exe.bak-20261205' `
          'D:\cslol\Rose\_internal\rose-cslol\RoseCslol.exe' -Force
```

旧构建会把皮肤 mod 的 events 包删掉（静音的根因），回滚仅用于对比取证。

## 追加验收（2026-12-05 夜间，Eval=2）

| 项 | 命令 | 期望 | 实测 |
|---|---|---|---|
| 第二类失配被救回 | `RoseCslol.exe --sound-report 84 84107` | `state ok`、`source mod`、`refsHit 126`、`audioSrcRel …skin103…_sfx_audio.bnk` | 一致 |
| overlay 真的换了音频 | 解包 `overlay-cache\84\84107\…\Akali.wad.client` | `base/akali_base_sfx_audio.bnk` = 3,448,459 B（=skin103）、`base/akali_base_sfx_events.bnk` = 26,726 B（mod 版） | 一致 |
| 旧结论不挡新算法 | 任一旧 overlay 的 marker | marker 无 `"eval":2` → 视为过期，重建一次 | `overlay cache stale … the sound pair is complete now, rebuilding` |
| 全量探针 | `run-all.ps1` | 12 passed | 12 passed, 0 failed |
| 矩阵覆盖 | `probe-sound-matrix.ps1`（24 对 / 6 英雄） | 全部 recorded pair | 24/24 |
| 提权占用时探针不假红 | Rose 运行中跑 `probe-inject-timing` | `SKIP` 并 `exit 0` | 由 `Clear-ToolHolders`/`Skip-Probe` 保证 |

## 追加验收（2026-12-06 凌晨，缓存瘦身）

| # | 断言 | 证据 |
|---|---|---|
| 1 | 重建 `131/131001` 后 overlay 只含 `DATA\FINAL\Champions\Diana.wad.client` | 日志 `overlay: dropped 3,390 MB of unmodified map wads (this mod does not touch maps)` |
| 2 | mod 自带 `Map*.wad.client` 时不删 | `TrimUnneededMapWads` 首行判据；无此用例的 mod，逻辑保持保守（只删明确无地图的） |
| 3 | overlay-cache 最多 2 个 | 跑完 matrix 24 对后仅剩 `266\266033`、`99\99001`，合计 239 MB |
| 4 | live 不再累积 | `live` 从 597 MB 降到 107 MB，只含当前 overlay 的文件 |
| 5 | 总量 | `%LOCALAPPDATA%\Rose` 22.0 GB → 5.65 GB |
| 6 | 无回归 | `run-all.ps1` → `probes: 12 passed, 0 failed` |
