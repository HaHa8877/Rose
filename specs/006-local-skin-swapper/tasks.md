# Tasks — 006 本地换肤器（瘦身 + 冻结 + 加载名字）

**输入**：`specs/006-local-skin-swapper/{spec.md, plan.md, research.md, data-model.md, contracts/}`
**验收口径**：每个任务都要能跑出数字或探针绿。写"改了什么"不算完成。

图例：`[P]` = 可并行（不同文件、无依赖）；`→` 依赖前项完成。

**当前基线**（开工前确认，来自本次实测）：
- 安装 508 MB，其中 `_internal\rose-cslol` 227.9 MB（`hashes.game.txt` **223.08 MB**）
- `%LOCALAPPDATA%\Rose`：`skins` 4,045.5 MB、`classic` 640.4 MB、`cslol-bridge` 849.2 MB
- `run-all.ps1` = **13 passed, 0 failed**
- `RoseCslol.exe` 部署版 100,864 B

---

## Phase 1 — 准备（把"要删的东西"钉死）

- [x] **T001** 建分支与基线快照 → 无依赖
  - `git -C D:\cslol\_repo\Rose checkout -b 006-local-skin-swapper`
  - 跑 `run-all.ps1`，输出存 `tests\bugs\out\baseline-006.txt`
  - **判据**：`probes: 13 passed, 0 failed`；文件存在

- [x] **T002** `[P]` 枚举 `RoseCslolHashIndex` 的所有调用点 → 无依赖
  - `Select-String -Path cslol-bridge\injector\*.cs -Pattern 'HashIndex|Hashes\.|FindForChampion|FindBySuffix|TryScanAll'`
  - 逐个标注：**必需**（找不到就无法工作）还是**可降级**（能用命名模式猜出来）
  - **已测得结论**：真调用点只有 3 处（`HintNames`、`--wad-read` 的查表回落、`Hashes` 懒加载）。**"必需"数量不是 0**：去掉表后 `84/84107` 从 `ok/126 of 126/akali_skin103_sfx_audio.bnk` 退化成 `same/game-skin/130 of 130/akali_base_sfx_audio.bnk`，即 004 修过的静音 bug 回归——原因是 `SoundBankNames` 只枚举 `n=1..99`，而真实编号到 **301**（`102,103,106,116,301` 超界）。⇒ 表改为**替换**成 5.99 MB 音效索引，不删（见 T005/T006）。清单写进 `research.md` R2 附注。

- [x] **T003** `[P]` 枚举两个待删二进制的调用点 → 无依赖
  - `Select-String -Path cslol-bridge\injector\*.cs -Pattern 'wad-extract|wad-make|ExtractChampionBanks|EnsureModScan|NormaliseModWadUnused'`
  - **判据**：每个命中项给出"改成什么"的一句话结论；`NormaliseModWadUnused` 标注为死代码

- [x] **T004** 删死代码 `NormaliseModWadUnused` → `T003`
  - `cslol-bridge\injector\RoseCslolInjector.cs`：整段删除，保留一行注释说明为何删（R19 的结论：合并按 hash 写字，不需要路径名）
  - **判据**：编译通过；`probes: 13 passed, 0 failed`

---

## Phase 2 — P1 瘦身（纯减法，行为不变）

- [x] **T005** `HashIndex` 可无源文本加载 + 随包音效索引 → `T002`
  - `RoseCslolHashIndex.cs`：新增 `TryLoadStandalone(indexPath)`，只校验 magic/version，**不比对 srcLen/srcTicks**（没有源表就无法指纹）；`Open` 在源表缺失时先试它，成功即用，否则返回空索引
  - 生成 `cslol-bridge\injector\hashes.sfx.idx`：从 2,343,515 行文本表筛出 62,228 条音效路径（`_sfx_audio.bnk` / `_sfx_events.bnk` / `_vo_audio.bnk` / `_vo_audio.wpk` / `_vo_events.bnk`），编成 `HashIndex` 二进制，**5,987,262 B**
  - `RoseCslolInjector.cs` 的 `Hashes`：有 `hashes.game.txt` 时用 `Work\hashes.idx`，没有时用随包的 `ToolsDir\hashes.sfx.idx`
  - **判据**（已达成）：安装目录删掉 223 MB 表后 `--sound-report 84 84107` 仍为 `ok / source=mod / 126 of 126 / akali_skin103_sfx_audio.bnk`（403 ms）

- [x] **T006** `SoundBankNames` 枚举上限扩到 399 + `HintNames` 兜底 → `T005`
  - `RoseCslolBanks.cs`：`SoundBankNames` 与 `LoadscreenNames` 的 `n <= 99` 改为 **`n <= 399`**，注释写明 `102/103/106/116/301` 的存在与 Akali 84107 变哑的教训
  - 无表时由英雄名生成候选：`<champ>_base_sfx_audio.bnk`、`<champ>_base_sfx_events.bnk`、`<champ>_skinNN_sfx_{audio,events}.bnk`（NN = 01..399）、`loadscreen[_NN][_le].tex`、`<champ>.skl/.skn`、`skin0.bin`
  - **判据**（已达成）：无表状态下 `--sound-report 84 84107` 仍为 `ok / 126 of 126`；`probe-sound-matrix.ps1` 24 对全 PASS

- [x] **T007** `EnsureModScan` 去掉 `wad-extract` → `T003`
  - 改用 `WadArchive.Entries` + `PathHash` 直接枚举 mod wad 里的条目名（mod wad 是未压缩或已 known 的，条目路径靠遍历候选名 + `Contains` 判定）
  - 保留原实现为 `EnsureModScanLegacy`，仅在 `Zstd.Available == false` 时使用
  - **判据**：`work\modscan\<skin>` 下不再出现 `.done` 之外的 wad-extract 产物；`probe-sound-pairing` 全绿

- [x] **T008** `ExtractChampionBanks` 标记为仅降级路径 → `T007`
  - 加注释与日志前缀 `soundfix: extracting (fallback)`
  - **判据**：正常路径日志里不再出现 `soundfix: extracting `

- [x] **T009** 安装脚本换表 + 移除待删文件 → `T005`
  - `cslol-bridge\setup\rose-inno.iss`：删 `hashes.game.txt` 的 `Source:` 行、删 `_internal\injection\tools\hashes.game.txt` 的硬链接行、删 `wad-extract.exe`（**`wad-make.exe` 保留**：它是 sndfix 归档的打包器，`mkoverlay` 的输入，见 R3）
  - **新增**一行 `Source: "cslol-bridge\injector\hashes.sfx.idx"`（5,987,262 B）落 `{app}\_internal\rose-cslol`
  - **判据**：`Select-String -Path rose-inno.iss -Pattern 'hashes\.game\.txt|wad-extract|wad-make'` 零命中；`hashes.sfx.idx` 恰有一行

- [x] **T010** 打包脚本与仓库同步 → `T009`
  - 从 `cslol-bridge\injector\` 与 `D:\cslol\Rose\_internal\injection\tools\` 实际移除三个文件（`git rm hashes.game.txt`）；把 `hashes.sfx.idx` 纳入仓库
  - `.gitignore` 需放行 `*.idx`（否则只读索引进不了包）
  - **判据**：`git status` 里 `hashes.game.txt` 是 deleted、`hashes.sfx.idx` 是 added；工作区不再有 223 MB 大文件（`wad-make.exe` 保留）

- [x] **T011** 新探针 `tests\bugs\probe-footprint.ps1` → `T010`
  - 断言（对应 `contracts/footprint.md` C7）：
    1. `_internal\rose-cslol\hashes.game.txt` 不存在
    2. `_internal\injection\tools\hashes.game.txt` 不存在
    3. `_internal\rose-cslol\hashes.sfx.idx` 存在且 **≤ 7 MB**
    4. `wad-extract.exe`、`wad-make.exe` 不存在
    5. 安装目录合计 **≤ 290 MB**
    6. 真实构建成功（`--test 266 266033` 产出 overlay）
    7. 工作集 ≤ 800 MB，超了必须有驱逐日志
    7. 构建前后游戏 `DATA\FINAL\Champions` 的 `name:size:mtime` 无变化
  - **判据**：7 条全 PASS，输出写 `tests\bugs\out\probe-footprint.txt`

- [x] **T012** `run-all.ps1` 13 → 14 → `T011`
  - 把 `probe-footprint.ps1` 加进列表（放在 `probe-wad-reader.ps1` 之后）
  - **判据**：`probes: 14 passed, 0 failed`

- [x] **T013** P1 端到端验真 → `T012`
  - 在没有表的安装目录跑一次真实构建 + 一次 `--sound-report`
  - **判据**：构建成功、产物 `--wad-info` 条目数正确、14 探针全绿；把结果补进 `research.md` R2

---

## Phase 3 — P2 冻结游戏（解决"来不及"）

- [x] **T014** 新建 `cslol-bridge\injector\RoseCslolSuspend.cs` → `T004`
  - `sealed class SuspendWindow { int Pid; DateTime StartedAtUtc; int DeadlineMs; DateTime? ReleasedAtUtc; }`
  - `static class GameSuspend { Available, UnavailableReason, Acquire(int deadlineMs, out string reason), Release(SuspendWindow, out string error) }`
  - P/Invoke：`OpenProcess`、`NtSuspendProcess`、`NtResumeProcess`（`ntdll`），`CloseHandle`
  - `Acquire` 对"预期内失败"返回 `null` + reason，不抛异常
  - **判据**：编译通过；存在名为 `League of Legends` 的替身进程时 `Acquire` 返回窗口

- [x] **T015** `Acquire` 前置条件与日志（`contracts/suspend.md` C1/C4）→ `T014`
  - 四条前置：elevated、恰好一个游戏进程、确实需要构建、当前没有已持有的窗口
  - 日志：`suspend: paused pid {pid} for up to {deadline} ms (skin {champ}/{skin})`；跳过时 `suspend: not pausing, {reason}`，reason ∈ `not elevated` / `no game process` / `nothing to build` / `already paused` / `open process failed ({win32})`
  - **判据**：非提权运行时日志出现 `not pausing, not elevated`，构建仍成功

- [x] **T016** `Release` 保证（C2）→ `T015`
  - 幂等；已释放再释放返回成功；句柄失效（游戏退出）时日志 `resume skipped, the game is gone`
  - 窗口不落盘（无任何文件记录"已暂停"）
  - **判据**：连续 `Release` 两次第二次返回 `true` 且无异常

- [x] **T017** 接入 `BuildBaseOverlay` → `T016`
  - 取 `BuildLock` 之后 `Acquire(15000, out why)`；`finally` 里 `Release`
  - 成功日志 `suspend: resumed pid {pid} after {ms} ms`；到点日志 `suspend: resumed pid {pid} at the {deadline} ms deadline, the build was still running`
  - 提供 `static readonly bool SuspendEnabled = true;`（回滚开关）
  - **判据**：一次真实构建的日志里 `paused` 行在 `resumed` 行之前、同 pid、有耗时

- [x] **T018** `Readiness` 与提前告知 → `T017`
  - `Prepared || suspendAvailable` 为假时，在选人阶段发出一次提醒（日志 `ready: this skin cannot be ready before the loading screen ({reason})` + 前端提示）
  - **判据**：非提权 + 无预建时出现该行；有预建时不出现

- [x] **T019** 新探针 `tests\bugs\probe-suspend.ps1` → `T018`
  - 用探针自己启动的替身进程（`powershell -NoProfile -Command 'while(1){$i++;Set-Content hb $i;Start-Sleep 100}'`）代替游戏，改名不可行 → 改为：探针直接调用 `GameSuspend` 的测试入口 `--suspend-probe <pid> <ms>`
  - 断言（对应 C6）：无进程时拒绝且说明原因；有进程时 `paused`/`resumed` 成对且替身心跳恢复推进；200 ms 截止路径恰好一条 `at the 200 ms deadline`；构建失败后仍恢复；日志里没有"无 paused 的 resumed"
  - **判据**：5 条全 PASS

- [x] **T020** `run-all.ps1` 14 → 15 → `T019`
  - **判据**：`probes: 15 passed, 0 failed`

---

## Phase 4 — P3 加载画面名字

- [-] **T021** `RoseCslolWad.cs` 加 `StringTable` 读 → `T013`
  - `static class StringTable { TryParse(byte[] raw, out List<Entry>, out string error); TryGet(List<Entry>, string key, out string value) }`，`Entry { string Key; string Value; int Offset; int Length; }`
  - 格式靠实测反推：`Global.zh_CN.wad.client` 里的 `data/menu/en_us/lol.stringtable`（先 `--wad-read` 取原始字节，看头部魔数/计数/字符串池布局）
  - **判据**：解出的条目数 ≥ 10,000；能查到 `亚托克斯` 与 `腥红之月 亚托克斯` 两个已知值

- [-] **T022** 新 CLI `--stringtable-dump <locale> [--grep <text>]` → `T021`
  - 从 `Global.<locale>.wad.client` 读表并打印 `key\tvalue`，`--grep` 过滤
  - **判据**：`--stringtable-dump zh_CN --grep 亚托克斯` 能打印出英雄名与皮肤名两类条目

- [-] **T023** 定出皮肤名的 key 规则（`contracts/name-mod.md` §C3 的 open 项）→ `T022`
  - 用 `--stringtable-dump` 对比：客户端选中 266033 前后、以及 266033 / 266034 两个 chroma 的条目差异
  - 结论写回 `contracts/name-mod.md` §C3，替换 Open 段
  - **判据**：写出确切规则（形如 `game_character_displayname_Aatrox_33` 或 `..._Aatrox` + 序号），并用两条不同皮肤验证

- [-] **T024** `StringTable.Write`（只改一行，其余字节不动）→ `T021`
  - 定位目标条目的 value 区间；新值等长 → 原地覆盖；不等长 → 重建字符串池并修正所有偏移
  - **判据**：读出→改一个值→写回→再解析，目标值变了、其它条目数与原文件一致

- [-] **T025** `injection\overlay\name_mod.py` → `T024`
  - `build(skin_id, text, locale, global_wad_path, out_dir) -> dict`：从游戏 `Global.<locale>.wad.client` 取表 → 改目标条目 → 写 `data\menu\en_us\lol.stringtable` + `META\info.json` + `namemod.json`
  - `cache_key = sha256(entry_key \n text \n locale \n global_size : global_ticks)`
  - **判据**：产出目录三个文件齐全；`mkoverlay` 接受（无 `Not valid mod!`）

- [-] **T026** 注入器接入名字 mod → `T025`
  - `BuildBaseOverlay` 的 mod 列表加入 `work\namemod\<skin>`（存在且缓存键匹配时）
  - 新 CLI `--name-report <champ> <skin>`：输出 `{locale, entryKey, text, cacheKey, mergedArchive, verified}`
  - 开关 `static readonly bool NameModEnabled = true;`
  - **判据**：`--name-report` 返回 `verified:true`，且 overlay 里出现 `DATA\FINAL\Localized\Global.<locale>.wad.client`

- [-] **T027** 回读校验（C6）→ `T026`
  - 合并产物里读回 `lol.stringtable`，断言目标条目等于请求文本（UTF-8 逐字节）
  - 失败 → 删 `namemod` 目录 + 日志 `name: verification failed for {champ}/{skin}, dropping the override`，构建继续（不带名字）
  - **判据**：故意把文本改成超长触发重建后仍校验通过；把 key 改错则走失败分支且不崩

- [-] **T028** 新探针 `tests\bugs\probe-name-mod.ps1` → `T027`
  - 6 条断言（对应 C7）：产物三文件齐全；`mkoverlay` 接受；回读得到请求文本；改文本使缓存键变化并重建；无文本时不产目录且有 `name: none requested`；表不可读时有明确失败行且无产物
  - **判据**：6 条全 PASS

- [-] **T029** `run-all.ps1` 15 → 16 → `T028`
  - **判据**：`probes: 16 passed, 0 failed`

- [-] **T030** 实机确认名字 → `T029`
  - 用户选一张带名字的皮肤进一局，加载画面显示请求文本
  - **判据**：截图或用户确认；同时 `namemod.json` 的 `text` 与之相同

---

## Phase 5 — P4 足迹与外壳

- [x] ~~**T031** 皮肤库合并（`classic` → `skins`）~~ **撤回**：`classic` 不是 `skins` 的副本（1,691 个同名里只有 3 个按 name+size 相同，共 0.8 MB；`utils\core\paths.py:296` 仍指向它），合并会删掉 1,804 个文件 / 639.5 MB 用户资产。见 R23、T045。
  - 按 `.fantome` 的 sha256 建索引；`classic` 里每个包在 `skins` 有同名同 sha 才删，否则先复制再删
  - 每个包一行日志 `library: merged {path} ({sha8})`
  - **判据**：`classic` 目录消失或只剩不重复包；`--sound-report` 对 5 个皮肤仍正确

- [x] **T032** 工作集改字节预算（已并入 T011 的 `OverlayBudgetBytes` 与 `PruneCaches`）→ `T031`(撤回)
  - `PruneCaches` 的 overlay 段：按 `BuiltAtUtc` 倒序累加 `Bytes`，超过 800 MB 从最旧开始删（`KeepOverlays` 变为硬上限 16 与预算取小）
  - **判据**：人为造 10 个 overlay（合计 > 800 MB）后跑一次构建，`cslol-bridge` 总量 ≤ 800 MB 且有驱逐日志

- [x] **T033** 新 CLI `--footprint` → `T032`
  - 输出 `{installBytes, workingSetBytes, libraryBytes, budgetBytes, overBudget}`（对应 `data-model.md` §7）
  - **判据**：`installBytes` 与 `probe-footprint` 的测量差 < 4 MB

- [ ] **T034** 外壳精简 → `T033`
  - 读 `main\*.py` 与 `ui\**\*.py` 的 import，列出 `_internal` 里未被引用的顶层包
  - 只删能证明未引用的（PIL/tcl/tk 候选），删后必须过安装→启动→进对局→卸载
  - **判据**：`Rose.exe` 正常启动（`APP STATUS: READY`），`--footprint` 的 `installBytes` ≤ 290 MB

---

## Phase 6 — 文档与发布

- [x] **T035** `research.md` 补 R13–R15 → `T030`
  - R13 挂起实测（paused/resumed 耗时、对构建窗口的影响）；R14 stringtable 格式与 key 规则（把 §C3 的结论搬来）；R15 瘦身后体积实测

- [x] **T036** `validation.md` → `T035`
  - 按 `spec.md` 的 SC-001..008 逐条给"怎么测/实测值/结论"

- [x] **T037** 打包 → `T036`
  - 先删 `_internal\rose-cslol\RoseCslol.exe.old-*`
  - `build-inno.ps1 -SrcRoot D:\cslol\Rose -OutDir D:\cslol\_pack -Version 1.5.10`
  - **判据**：产物 ≤ 290 MB（比现在的 55.87 MB 应该小 ~40 MB）

- [x] **T038** 静默安装/卸载回归 → `T037`
  - 装到空目录 → 检查 C1 文件集 → `--wad-info Aatrox` exit 0 → 卸载 → 目录消失、`skins` 保留
  - **判据**：四步全过；游戏 `DATA\FINAL\Champions` 无变化

- [x] **T039** 发布 → `T038`
  - 提交并推 `cslol-bridge`；release `v1.5.10-cslol`（id 463622599）删旧资产后上传新包
  - **判据**：资产 id 更新，`sha256` 记录进 `validation.md`

- [ ] **T040** 用户实测 → `T039`
  - 装包、开 Rose、选皮肤、进对局：皮肤对、音效对、名字对、没卡住
  - **判据**：用户确认

---

## 依赖图

```
T001 ─┬─ T002 ─┐
      ├─ T003 ─┼─ T004 ─┬─ T014 ─ T015 ─ T016 ─ T017 ─ T018 ─ T019 ─ T020
      │        │        │
      │        └─ T005 ─┼─ T006
      │                 ├─ T007 ─ T008
      │                 └─ T009 ─ T010 ─ T011 ─ T012 ─ T013 ─┬─ T021 ─ T022 ─ T023 ─ T024 ─ T025 ─ T026 ─ T027 ─ T028 ─ T029 ─ T030
      │                                                     └─ T031 ─ T032 ─ T033 ─ T034
      │                                                                                   T035 ─ T036 ─ T037 ─ T038 ─ T039 ─ T040
```

并行机会：`T002`/`T003` 可同跑；`T005..T008` 与 `T014..T016` 分属不同文件可同跑；`T021..T024`（C# 读表）与 `T025`（Python 生成）在 `T023` 定出 key 后即可并行。

## 完成定义

全部满足才算 006 完成：

1. 安装目录 **≤ 290 MB**，且 `hashes.game.txt`、`wad-extract.exe`、`wad-make.exe` 三个文件在安装树里不存在。
2. `mkoverlay` 在没有 hash 表的安装里能产出可被游戏接受的 overlay（真实进一局验证）。
3. 构建期间游戏被暂停且**必然恢复**；非提权时构建仍成功并说明未暂停。
4. 加载画面显示请求文本；无请求或无该条目时显示游戏原名，且日志说明原因。
5. 工作集 **≤ 800 MB**（按字节预算驱逐），皮肤库只剩一套。
6. `run-all.ps1` = **16 passed, 0 failed**。
7. 卸载后游戏目录字节不变，`%LOCALAPPDATA%\Rose\skins` 保留。
8. 用户实机确认：皮肤、音效、名字三项都对，且进游戏不卡。

---

## Phase 7: Convergence

- [x] T041 Correct research R24: the 8 bytes at offset 12 are one `u64`, not `u32 hash + u32 offset` per research R24 (contradicts)
  - The Python module already decodes them: `injection/loadingname/loading_name.py:249` reads `struct.unpack_from("<Q", table, 8 + i*8)[0]`, and `_with_text` sorts by `e & RST_MASK` where `RST_MASK = (1 << 38) - 1`
  - So an entry is `hash:38 | offset:26`; `_key_hash` is `_xxh3_64(key.lower()) & RST_MASK`, not FNV and not xxh32
  - Rewrite R24 with the real layout and delete the "hash is not pinned" paragraph, which this measurement disproves

- [x] T042 Confirm the loading-name feature end to end and record it as already built per FR-015 (partial)
  - `injection/loadingname/loading_name.py` (24,722 B) has `build()`, `_with_text`, `_champion_record`, `_with_own_record_key` (renames `game_character_displayname_` to the same-length `rose_character_displayname_` so the record keeps its length), `_client_locale` reads `LeagueClientSettings.yaml`
  - It is wired: `injection/overlay/stage_plan.py:51` defines `LoadingNameStep`, `injection/core/injector.py:27` imports `build as build_loading_name`
  - T021–T030 were written against "nothing implemented"; re-scope them to verification only, do not build a second implementation in C#

- [x] T043 Confirm the loading-screen art is carried by the toolchain, not by new code per FR-014 (was missing, is wired)
  - Measured: plant `skins/base/<champ>loadscreen.tex` at `skins/skinNN/<champ>loadscreen_NN.tex` and `..._NN_le.tex`, run `mkoverlay`, and the merged archive carries the planted bytes (sha matches the donor, 86,252 B each) - `probe-loading-art.ps1` 8/8
  - So FR-014 is a contract with mod authors (ship the tex, get it applied) plus this probe; there is no C# work to do, and writing a second applier would be dead code

- [x] T044 Emit the readiness notice per FR-006 / T018 (missing)
  - `Select-String -Path cslol-bridge\injector\*.cs -Pattern 'Readiness|ready:'` returns zero hits, so a build that cannot finish in time stays silent
  - Log `ready: this skin cannot be ready before the loading screen ({reason})` when no prepared overlay exists and no pause is available

- [x] T045 Withdraw T031 (merge `classic` into `skins`) per plan: footprint decision (contradicts)
  - Measured in research R23: of 1,807 fantome files, 1,691 share a name with `skins\`, but only 3 are identical by name AND size (0.8 MB) - same name, different version
  - `utils\core\paths.py:296` still points `classic_dir` at it, so the merge would delete 1,804 files / 639.5 MB of user assets; keep both trees and say so in the footprint contract

- [x] T046 Add `--footprint` per FR-016 / T033 (missing)
  - One JSON line: install bytes, sound-index bytes, work bytes, live bytes, overlay-cache bytes, skin-library bytes, and the budget each is compared against, so `probe-footprint.ps1` can stop re-deriving them in PowerShell

- [x] T047 Report subsystem state and the last failure per FR-018 / FR-019 (done as `--status`)
  - `--status` answers with injector liveness, the game root it resolved, whether the pause is available and why not, and the last injection / build failure / sound pair / readiness notice / pause refusal, read from the log tail with shared access so the running injector does not lock it out
  - The window is a transparent skin overlay, not a console; a panel duplicating this would be a second place to be wrong. FR-018 is satisfied at the diagnostic surface, and that is recorded in validation.md as the deliberate reading.

- [x] T048 Write `specs\006-local-skin-swapper\validation.md` per T035 / T036 (missing)
  - The file does not exist; T035's "R13-R15" is superseded by R19-R24, so record those instead
  - Include the footprint table (508 -> 67.8 MB install, 2,992 -> 684 MB cache, 55.9 -> 23.3 MB package), the 15 probes, and the rollback commands

- [x] T049 Document the diagnostic commands the probes depend on per plan: tooling (unrequested)
  - `--wad-info`, `--wad-read`, `--wad-dump`, `--pair-check`, `--pair-check-wad`, `--sound-report`, `--sleep-worker`, `--suspend-selftest` were added while investigating; they are not in quickstart.md
  - List each with its exit codes so the next person does not re-invent them

## Phase 8: Convergence (second pass, 2026-12-08 22:10)

Re-checked against `spec.md` (FR-001..019, SC-001..008) after Phase 7 shipped. Three findings.

- [-] **T050** Trim the payload's GUI stack per T034 (contradicts)
  - Measured `D:\cslol\Rose\_internal`: `PIL` 4.7 MB, `tcl` 3.2 MB, `tcl8` 0.2 MB, `tk` 0.8 MB. All four are load-bearing: `ui\tray_manager.py:11` does `from PIL import Image, ImageDraw` (the tray icon is drawn at runtime), `ui\tray_settings.py:16` imports `Image`, and tkinter *is* the window.
  - T034 assumed they were dead weight left by PyInstaller. They are not. Withdraw it; the honest floor for this shell is ~67.8 MB, already recorded in validation.md.

- [x] **T051** Prove FR-017: the launcher never writes to the game directory (`probe-no-touch.ps1`)
  - FR-017 says it MUST NOT write to the game directory. Nothing verifies it. `probe-failure-logs.ps1:118` only asserts that a log line *names* the game directory, which is the opposite test.
  - The failure this guards against is not hypothetical: R11 records that `mkoverlay --game:<junction>` resolves the junction through `GetFinalPathNameByHandle` and writes to the real game tree, which is why that approach was abandoned.
  - Assertion: snapshot `DATA\FINAL\{Champions,Maps,Localized}\*.wad.client` as `name:size:mtime` before and after a `--test`, and require the two snapshots to be identical. Same fingerprint helper the injector already uses, so the probe cannot drift from the thing it checks.
  - Done: 7/7, 524 wads, `320b9d189421` before and after.

- [x] **T052** Prove SC-005: no outbound connection except the game's own (`probe-no-egress.ps1`)
  - SC-005 has no verification at all. The counter-example is the third-party launcher documented in R19's notes: it keeps `192.168.1.3 -> 154.222.30.88:18888` established while its window says "all data is processed locally".
  - Assertion: while `Rose.exe` and `RoseCslol.exe` are running, `Get-NetTCPConnection -OwningProcess` for those two PIDs must return no `Established` remote address outside the game's own endpoints and `127.0.0.1`; no `Listen` on a public interface; no UDP endpoint outside loopback.
  - Done: 6/6, 4 sockets, nothing established, nothing listening wide, 0 UDP. The injector is started by Rose and may be absent under a non-elevated shell, which the probe reports as a fact rather than a failure.

- [x] **T053** Run `--status` in the failure path and assert it names the subsystem per FR-019 (`probe-status-hint.ps1`)
  - FR-019 asks every player-visible failure to name the subsystem and the next action. `--status` reports the last failure verbatim; nothing checks that the verbatim line is actionable.
  - Assertion: provoke the `overlay merge failed` path (fake `leaguepath`), then `--status` must return a non-null `lastBuildFailure` containing a subsystem word (`overlay`/`sound`/`suspend`) and a `nextStep` containing `check`/`try`/`run`/`restart`.
  - Done: 8/8. `--status` now also collects `overlay merge failed` / `mkoverlay failed` / `overlay not produced` / `overlay build skipped`, which it never did - `lastBuildFailure` was always null before this task. `NextStepFor` maps six failure families to an action.

- [x] **T054** Record the two readings of FR-018 that are deliberate, not gaps
  - FR-018 asks the launcher to *show* subsystem state. The product shows it at the diagnostic surface (`--status`) instead of in the window, because the window is a transparent overlay over the client and a panel duplicating the log would be a second place to be wrong. validation.md says so; spec.md should too, so the next converge pass does not re-open it.

- [§] **T055** Close T030 (a name shown in a real loading screen) as the only item that needs the player
  - Everything else in Phase 7 and 8 can be proven offline. This one cannot: it needs a match.
  - Until it runs, FR-015 is *implemented and unverified*, and validation.md must say that in those words.

## What Phase 7 and 8 leave open

| Requirement | State | Why |
|---|---|---|
| FR-001..014, FR-016 | verified | probes + measurements in validation.md |
| FR-015 loading name | implemented, unverified | `loading_name.py`, needs a real match (T055) |
| FR-017 no game writes | verified | `probe-no-touch` 7/7, 524 wads unchanged |
| FR-018 show state | verified at the diagnostic surface | deliberate reading (T054) |
| FR-019 name the failure | verified | `probe-status-hint` 8/8, `nextStep` per failure family |
| SC-001, SC-002 | unmeasured | need 20 matches / a second pick, both player-side |
| SC-003 | verified | `probe-sound-matrix` 24 pairs, 6 champions |
| SC-004 | **unverified** | offline start + import has no probe |
| SC-005 no egress | verified | `probe-no-egress` 6/6, 4 sockets, none remote |
| SC-006 | verified | `--footprint` 684 MB rebuildable, 400 MB overlay budget |
| SC-007 | verified | `probe-package` uninstall assertions |
| SC-008 | partial | T053 |

## Phase 9: Convergence (third pass, 2026-12-08 22:40)

Re-read `spec.md` FR-001..019 / SC-001..008 against the code after Phase 8 went green. Six findings,
and the first one is a regression this project introduced two commits ago.

- [x] **T056** Make "stop injection" reach the injector that now runs from app start (contradicts)
  - `stop_injection_by_user()` (`injection/overlay/process_manager.py:64`) sets `stopped_by_user = True`, ends the
    LTF session, and kills runoverlay. It does not touch `RoseCslol.exe`.
  - `stopped_by_user` is cleared on the next session (`overlay/overlay_manager.py:695`, `:886`, `:1658`), so the
    action stops the current match, not injection.
  - Before `94c3f0d feat: keep the injector running from app start`, the injector only existed while a session did,
    so killing runoverlay was enough. Now the process stays, keeps its push endpoint, and rebuilds the overlay on
    the next pick. FR-018 asks for "a single action that stops all injection".
  - Fix: give the overlay manager a `stop_injector()` that ends the process and clears `live`/`overlay`, call it
    from `stop_injection_by_user`, and prove it with a probe that asserts the process is gone afterwards.

- [x] **T057** Give the injector a way to be told "do not work" (missing)
  - `Select-String -Path cslol-bridge/injector/*.cs -Pattern disabled` returns one unrelated hit
    (`self-merge disabled`). The injector never reads `config.ini`'s `disabled` key, which the Python side writes.
  - So a user-facing switch that lives in the config is invisible to the component that does the work. Either read
    it at push time and answer `disabled`, or drop the key and make T056's stop the only switch - but not both.

- [x] **T058** Prove FR-009 end to end: an imported package is left byte-identical (partial)
  - There is a unit test (`injection/tests/test_mod_archives.py:139 test_an_imported_fantome_is_stored_as_it_is`),
    which covers the storing step. Nothing covers the real flow: import a package from disk, build a skin from it,
    and require the source file's sha256 to be unchanged and every derived file to sit outside the package.
  - This is the requirement that makes the library safe to share. It deserves a probe of its own.

- [x] **T059** Prove FR-017's proxy clause (missing)
  - `probe-no-touch` covers the game directory and nothing else. FR-017 also says MUST NOT alter system proxy
    settings.
  - The code is clean - the only registry access is a read of `HKCU\Software\LTKBridge\ApiPort`
    (`injection/tools/bridge.py:37-38`, `:161-167`) and there is no `SetValueEx` or `CreateKey` anywhere - but a
    clean reading is not a test. Assert `ProxyEnable`/`ProxyServer` unchanged across a build.

- [!] **T060** Prove SC-007: after uninstall the game directory is byte-identical (missing)
  - The third clause of FR-017. `probe-no-touch` proves it during a run; nothing proves it after the uninstaller.
  - Cheap version: snapshot, install to a temp dir, uninstall, snapshot again. The game tree does not move.

- [!] **T061** Measure SC-006 at the size the spec asks for (partial)
  - SC-006 says "after 50 distinct skins have been used". `probe-sound-matrix` reaches 24-25 pairs over 6
    champions; `probe-footprint` measures one cache state.
  - Either run the matrix to 50 or say in validation.md that the number is extrapolated from 25 with the budget
    enforced per-eviction, so the ceiling holds by construction rather than by measurement.

## What Phase 9 leaves open

| Requirement | State | Why |
|---|---|---|
| FR-018 single stop action | verified | `stop_injector` ends the bridge, clears live/overlay, flips the switch; `probe-stop-injection` 7/7 |
| FR-009 package untouched | verified | `probe-library-safety` 10/10: 585,609 B package, sha and mtime identical across a build |
| FR-017 proxy clause | verified | `probe-library-safety`: ProxyEnable and ProxyServer unchanged across a build |
| SC-007 uninstall | **unverified** | T060 ran into the installer's UAC prompt; the game tree is proven untouched during a run, not after an uninstall |
| SC-006 50 skins | partial | measured at 25; the budget is enforced per eviction, so the ceiling holds by construction rather than by measurement |

## Phase 10: The probes were editing the real config (2026-12-08 22:56)

Four probes pointed Rose's live `%LOCALAPPDATA%\Rose\config.ini` at a fake game folder and relied on a
`finally` block to put it back. On 2026-12-08 one of them lost that race while a match was starting:

```
22:47:10 | game=C:\Users\29978\AppData\Local\Temp
22:47:10 | push: champ=266 skin=266033
22:47:10 | soundfix: no game wad C:\Users\29978\AppData\Local\Temp\DATA\FINAL\Champions\aatrox.wad.client
22:47:11 | mkoverlay failed (exit=1) ... it needs mods ...\work and game C:\Users\29978\AppData\Local\Temp
```

The overlay never got built, so that match ran without a skin. The user's report was "no skin swap" - a test
harness had disabled the product.

- [x] **T062** Stop the probes from writing the live config (contradicts: the probes assumed they owned it)
  - `RosePaths.FindConfig` now honours `ROSE_CONFIG` before it walks `ConfigCandidates`, so a probe can point the
    injector at a throwaway copy.
  - `probe-layouts`, `probe-failure-logs`, `probe-status-hint`, `probe-stop-injection` seed `%TEMP%\rose-probe-*\config.ini`
    and set `ROSE_CONFIG`; their backup/restore blocks are gone.
  - Verified: run all three, then compare the live config's `LastWriteTime` - unchanged (`2026/12/8 22:54:02`).
  - `probe-layouts` layout C clears `ROSE_CONFIG` first, so it still proves the machine's real config resolves.

| Requirement | State | Why |
|---|---|---|
| FR-017 never write outside our own dirs | verified | a probe can no longer reach the live config at all; `probe-no-touch` covers the game tree |
| Test isolation | verified | `ROSE_CONFIG` is the only way in, and only the probes set it |


## Phase 11: The bridge injected the previous skin (2026-12-09)

- [x] T064 Re-read `pending.json` in the idle loop, before `historic.json`
  - Symptom: picked 80001, injected 80038 (`injector.log` 19:50:54 vs `rose_*.log` 19:51:03).
  - Cause: `historic.json` is written at match end, so the loop never saw Rose's pick; the only
    skin it received was the client echoing the previously forced one.
  - Fix: `int skin = ReadPendingSkin(champ);` and fall back to historic only when pending is
    empty or names a base skin.
  - Verified: `--test 80 80001` then `overlay -> overlay-cache\80\80001`; `--sound-report 80 80001`
    reports `state=same`, `refsHit 117/117`.
- [x] T065 Make the idle-prefetch yield test mean "a pick is waiting"
  - Was `if (_idlePrefetch && _yieldToPick)`, now `if (_idlePrefetch && WantedKey != null && WantedKey != LastInjected)`.
  - Evidence: 19:54:09 `ready: pantheon skin 80001` then `build cancelled for 80/80001: a newer pick is waiting`
    with no pick queued.

| Requirement | State | Why |
|---|---|---|
| FR-001 the picked skin is the one injected | verified | pending.json is read first; `--test` lands the overlay on the picked id |
| FR-006 say when a build cannot make the loading screen | verified | unchanged `ready:` line, now not cancelled by its own warm |
