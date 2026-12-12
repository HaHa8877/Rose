# Tasks: 007 远程皮肤库

**Input**: [plan.md](./plan.md) · [spec.md](./spec.md) · [research.md](./research.md) · [data-model.md](./data-model.md) · `contracts/`

**前置不变量**：注入器（C#）不改；包缓存沿用 `%LOCALAPPDATA%\Rose\skins\<champ>\<skin>\<skin>.fantome`；所有探针不得触碰活的 `config.ini`（用 `ROSE_CONFIG`）。

---

## Phase 0: 准备（把现状钉成数字）

- [x] **T001** 记录基线：清空 `cache\catalog`，启动 Rose 三次，记下"首启到皮肤页可交互"的中位数；在同一台机上记录 `%LOCALAPPDATA%\Rose\{skins,classic,cslol-bridge}` 的字节数。写进 `validation.md` 的"before"行。
- [x] **T002** 枚举本地库消费方并分类：对 `skins_dir|get_skins_dir|classic_dir|fantome|scan(` 的命中逐个判定 `必须改` / `只是路径消费者` / `待下线`，产出表格追加到 `research.md` R5 之下。
- [x] **T003** 确认英雄名映射：用 `champions.json` 与 `index.json` 的 173 个键求交集/差集，列出映射不到的（已知 `MonkeyKing`、`Nunu` 是 catalog 侧名）。产出 `mapping.json` 到 `skinlib/data/`，覆盖率必须 = 173/173 或写明例外。
- [x] **T004** 冻结源配置常量：把 `repo/branch/rawBase/skinDir/catalogPath/cacheBudgetBytes` 写进 `skinlib/source.py` 的 `SourceConfig`，并加一条单测断言"仓库里没有第二处硬编码 `HaHa8877`"。

## Phase 1: P1 目录（`skinlib/catalog.py`）

- [x] **T005** `client.py`：`get(url, etag=None, timeout=10)`，返回 `(status, bytes, etag)`；连接错误映射到 `offline`，其余按状态码分类。单测覆盖 200/304/404/500/超时。
- [x] **T006** `catalog.py` 解析器：`parse_index(bytes) -> CatalogSnapshot`，实现 `contracts/catalog.md` C2 的全部规则（单英雄失败只跳过并计数）。
- [x] **T007** 快照落盘/读取：`cache\catalog\catalog-<collection>.json` + `.meta.json`，原子写、坏快照回退 `.bak`（C3）。
- [~] **T008** 过期与 patch 比对：`patchMismatch` 暴露给 UI；24 h 后台刷新一次且失败不回退可用状态（C4）。
- [x] **T009** `SkinEntry` 构建：父皮肤与 `chromaPackages`/`formPackages` 两层路径（`data-model.md`），并用实测的 9 个 Aatrox 包 + 7 个目录做快照测试。
- [x] **T010** 命名映射接入：`resolve_champion(query) -> (champId, catalogKey)`，顺序按 C7；`MonkeyKing`/`Nunu` 必须命中。
- [~] **T011** 性能断言：冷解析 ≤400 ms、命中 meta ≤20 ms（用 `time.perf_counter` 在单测里断言，CI 上放宽 2×）。

## Phase 2: P2 下载（`skinlib/downloader.py`）

- [x] **T012** URL 构造：`package_url(entry, variant=None)`，逐段 quote；单测断言 `Blood Moon Aatrox` → `Blood%20Moon%20Aatrox`、`Prestige Blood Moon Aatrox (2022)` → 括号被编码。
- [x] **T013** `DownloadJob` 状态机（`queued→fetching→verifying→done|failed`）与 `failureKind` 六值，按 `contracts/download.md` C4。
- [x] **T014** 流式落地：`.part` → sha256/bytes → `os.replace`；`ENOSPC` 映射到 `no-space`（C3/C4）。
- [x] **T015** 并发合并：同键只发一次；上限 3；切换英雄时取消 `queued`（C5）。
- [x] **T016** 去重与旧包保护：已 `ok` 且大小一致直接 `done`；失败不删旧包（C6/C7）。
- [x] **T017** 日志与可观测：成功/失败各一条 `skinlib: fetch ...`（C8），字段可被探针正则匹配。
- [x] **T018** 端到端手测：下载 `Aatrox/Blood Moon Aatrox` 与 `Diana/Dark Valkyrie Diana`，落到浅层路径，`--test` 都能 exit 0 且 overlay 无 `Map*`。

## Phase 3: P3 UI 接线

- [x] **T019**（做法改了）原计划改 `ui\handlers\skin_display_handler.py`，实测那 283 行是被客户端点击事件驱动的回调，不是列表数据源（客户端自己画皮肤网格，桥插件只有 5.7 KB，塞不进条目）。改为自建窗口：`skinlib\rows.py` 提供 `SkinRow`/`build_rows`/`search`/`champions`，`ui\catalog_window.py` 画列表，托盘 `Skin Library` 打开。
- [x] **T020** 未下载条目点「下载」即起线程调 `ensure_skin`，行内显示 `排队…/下载中…/已下载`，失败把 `detail`（含 `failureKind`）写在状态行；再点一次即重试。**没有**单独的"重试"按钮，重试就是再按一次下载。
- [x] **T021** 每个 chroma / form 都是一行可点子行（`variant_items` → Treeview 子节点），点「下载」只下那一个包；`rows.full_skin_id` 把目录的短号换成游戏的 `champ*1000+n`，包落在 `skins\<champ>\<full>\<full>.fantome`（= 注入器读的路径）。实测 `131/131066` 下载 344,954 B / 1,322 ms，`--test 131 131066` 1,187 ms → `overlay-cache\131\131066`，135.2 MB、零地图。
- [x] **T022** 客户端本地化皮肤名：`skinlib/names.py` 从 `/lol-game-data/assets/v1/skins.json` 取 `{skinId: name}`，**按补丁号落盘缓存**（`cache/names/names-<patch>.json`）。窗口只用缓存 + 后台补一次，客户端关着照旧打开（英文名），开着就换成中文并原地重排已有行；换版本后缓存自然失效回到英文。**不做**"客户端开着才中文、关了就变英文"的抖动。离线半边由 9 条断言覆盖；在线半边要客户端在跑（`python -m skinlib names --user-data <dir> --patch 16.23 --fetch`）。
- [x] **T023** 顶部同时显示 `目录版本 16.23 · 客户端 16.23`；客户端那一半从安装目录的 `LeagueClient.exe` 版本资源读（`skinlib/patch.py`，`GetFileVersionInfo`，不需要客户端在线），版本不同则标红写"（版本不同，皮肤可能对不上）"，只提示不拦截（目录常常领先一个版本）。读不到就写"客户端版本未知"，不猜。`probe-catalog-ui.ps1` 四条断言守住 same/diff/unknown 三种措辞。
- [x] **T024** 冷机验证：不删玩家的库也能证明——`probe-catalog-ui.ps1` 用**空目录 + 空缓存**现拉目录再建行（1,967 皮肤 / 173 英雄 / `downloaded=0` / 磁盘 0 文件 / 请求 200），`probe-download.ps1` 同样从空 `skins-root` 走下载→落盘→注入路径。删库这一步留给玩家，不再阻塞。

## Phase 4: P4 删本地扫描（本阶段是"删除"，要留回滚门闩）

- [x] **T025** `utils\download\skin_sync.py` 的 `scan()` 下线：函数体替换为说明注释 + `return {}, []`，并在文件头加 `LOCAL_SCAN_ENABLED = False` 作为回滚开关。
- [x] **T026** `utils\core\paths.py`：`get_skins_dir()` 注释改为"包缓存根"，`classic_dir` 标记弃用并保留只读访问（旧数据不删）。
- [x] **T027** `state\core\app_status.py`：移除"本地库 N 个皮肤"的统计口径，改为"已缓存 N 个 / 目录 M 个"。
- [~] **T028** 三个旧下载器下线：`skin_downloader.py`、`smart_skin_downloader.py` 的公开入口抛出 `DeprecatedSourceError`（或在调用处删掉），`repo_downloader.py` 仅保留给"导入目录"。
- [~] **T029** 导入路径：拖入/菜单导入写浅层路径 + `kind=imported` 记录（FR-007）。
- [x] **T030** 一次性迁移提示：`ui/catalog_window.py` 的 `_classic_note(root)` 在窗口底栏显示「旧布局皮肤 classic：1,807 个文件，640 MB（可以手动删除，不影响皮肤库）」。**没有"删除"按钮**——那 1,807 个文件是玩家的资产，而且 006 实测其中 1,691 个同名文件里只有 3 个真的字节相同（共 0.8 MB），自动删等于把别的东西一起删掉。实测调用返回上面那句话；`classic\` 不存在时返回空串、底栏不显示。
- [x] **T031** "不再扫描"验证：`tests/bugs/probe-no-scan.ps1`（9 条断言，已在 `run-all.ps1` 第 34 位）。造 1,000 个假包后：`SkinSync(...).scan()` 返回 `found=0 missing=0`、`0.0 ms`；`AppStatus().check_previews_downloaded()/check_skins_downloaded()` 都 `True`、`0.0 ms`；`rows.build_rows` 出 1,967 行用 31.8 ms；目录只从 `cache\catalog\catalog-skins.json` 一个文件读；1000 个假包里只有它看得见的 15 个被标成已下载。

## Phase 5: P5 探针与验证

- [x] **T032** `tests\bugs\probe-catalog.ps1`：目录可解析（173 英雄）、`patch` 非空、断网用快照、`skins\` 未被写入、映射命中 `MonkeyKing`/`Nunu`。
- [x] **T033** `tests\bugs\probe-download.ps1`：单包成功并落浅层、sha256 与记录一致、404→`http-4xx`、断网→`offline`、连点只发一次、失败不删旧包。
- [x] **T034** `tests\bugs\probe-cache-budget.ps1`：超预算按 `lastUsedAt` 淘汰、`imported` 不淘汰、注入中的包不淘汰、记录与文件一致。
- [x] **T035** `run-all.ps1` 插入三个新探针（放在 `probe-package.ps1` 之前）→ 20 → 23。
- [x] **T036** `validation.md`：before/after 表（首启耗时、`%LOCALAPPDATA%\Rose` 字节、单包下载时间、构建耗时与地图数），FR-001..017 覆盖表，回滚步骤。
- [x] **T037** `quickstart.md` 补充"断网一次"的手工步骤与期望文案。
- [x] **T038** 全量套件单跑：`probes: 23 passed, 0 failed`（禁止并跑）。

## Phase 6: 发布

- [x] **T039** 重打 PyInstaller（改了 Python 必须重打）：`& 'D:\cslol\_build\venv312\Scripts\python.exe' -m PyInstaller Rose.spec --noconfirm --clean`，`robocopy dist\Rose D:\cslol\Rose /E /XF hashes.game.txt`。
- [x] **T040** 提交并推 `cslol-bridge`（token URL + 代理，完事恢复纯 URL）。
- [x] **T041** 打安装包（先删 `_internal\rose-cslol\RoseCslol.exe.old-*`），替换 release `v1.5.10-cslol` 资产。
- [x] **T042** 用户实测（2026-12-10 21:47）：对局确认皮肤注入成功（"可以了"）。首次尝试的 106038 不在库里，因此该局失败；改选库内皮肤后正常。
      前半段已用部署版二进制跑通并留证（见 `validation.md` 2026-12-10 01:20：`236/236009`
      现下 850 ms → overlay 1,194 ms / 86 MB / 0 地图 → `live ok`）；**只剩游戏内的文件 hook 与画面确认**，
      这一步只有玩家能进。

---

## 依赖图

```
T001,T002,T003,T004  (准备，可并行)
        │
        ▼
T005 → T006 → T007 → T009 → T010       (目录)
        │      T008 ─┘      T011
        ▼
T012 → T013 → T014 → T015 → T016 → T017 → T018   (下载)
                                     │
                                     ▼
T019 → T020 → T021 → T022 → T023 → T024          (UI)
                                     │
                                     ▼
T025 → T026 → T027 → T028 → T029 → T030 → T031   (删扫描)
                                     │
                                     ▼
T032 → T033 → T034 → T035 → T036 → T037 → T038   (验证)
                                     │
                                     ▼
T039 → T040 → T041 → T042                        (发布)
```

硬前门：

- **T003 未完成不得开始 T010**（映射覆盖率不知道就别接 UI）。
- **T018 未通过不得开始 T024**（下载链路没跑通，"冷机可用"无从验证）。
- **T031 未通过不得进入 Phase 5**（扫描没停，"不再扫盘"无法断言）。

## 完成定义

1. 冷机（无 `skins`、无 `classic`）能浏览目录并下载任意一个皮肤，下载后 `--test` exit 0。
2. `%LOCALAPPDATA%\Rose\skins` 只包含用户实际用过的包，体积与用量成正比。
3. 启动路径 0 次 `os.walk`，1,000 个历史包不产生任何耗时差异。
4. 五类下载失败各有明确文案，0 例静默。
5. 断网时已缓存皮肤注入成功。
6. `probes: 23 passed, 0 failed`（串行）。
7. `validation.md` 有 before/after 数字 + FR 覆盖表 + 回滚命令。
8. 用户实测一局确认皮肤与加载画面名字。

## Phase 12: Convergence (2026-12-09 23:24)

Reviewed spec FR-001..FR-017 and SC-001..SC-008 against what shipped in `6120ce8`.

### T043 (missing, CRITICAL) — there is no catalogue browser

The download path works end to end (probe-catalog, probe-download both green), but nothing in
the UI draws a catalogue. `ui/handlers/skin_display_handler.py` never reads `skinlib`; the only
list the player sees is the one the League client offers. A skin that exists upstream but is not
in the client's list therefore cannot be reached at all. T019–T024 are the fix.

### T044 (was missing, HIGH) — an imported package is not marked → closed in Phase 13

`skinlib/cache.py` refuses to evict directories carrying `.imported`, but nothing writes that
marker. A package the player drops in by hand is treated as evictable cache and can disappear
under budget pressure, which contradicts FR-007. T029 covers it.

### T045 (partial, MEDIUM) — patch mismatch is recorded, never shown

`CatalogSnapshot.patch` is parsed and stored in the snapshot meta; no UI reads it. FR-008 asks
for a dismissible hint when the library was built for a different patch. T008/T023 cover it.

### T046 (partial, MEDIUM) — the thousand-package claim is untested

`skin_sync.scan()` is disabled and the startup sequence only warms the catalogue, so the code
path that walked 9,155 packages is gone. Nothing yet proves startup stays flat with a large
`skins` tree, and `injection/core/injector.py:194` still rglobs the tree in its failure branch
(diagnostics only). T031 covers the first half; the failure branch is acceptable.

### T047 (partial, LOW) — previews come from a repo we no longer use

`ensure.py` asks `darkseal-org/lol-skins` for a PNG and every attempt so far returned FetchError,
so newly downloaded skins show without a thumbnail. Not a requirement, but a visible regression
against the old mirrored library.

### T048 (contradicts, LOW) — the catalogue has 30 fewer packages than the README claims

Parsed 9,801 (1,967 skins + 7,112 chromas + 722 forms) against the README's 9,831, with
`skipped=0`. Either the README counts something else or 30 entries are shaped differently.

### T049 (unrequested, LOW)

`skinlib/cache.py` defaults to a 1.5 GB budget and evicts, while the spec never asked for
eviction. It is needed on disks that cannot hold 11 GB of packages, but the spec should say so
instead of the code deciding silently.

## Phase 13: The browser exists (2026-12-09 23:34)

T043 (converge) said the catalogue was invisible. It is visible now, but not where the plan
said it would be.

- **Why not the client's skin list.** `ui\handlers\skin_display_handler.py` is a callback
  driven by the client's own clicks (283 lines, no list of anything), and the bridge plugin the
  client loads is 5,741 B of thin shim. The client draws its own grid; there is nowhere to put a
  remote entry. So the browser is a window of ours.
- **What a row costs.** `skinlib\rows.py` is pure logic and answers one catalogue pass in the
  same 20 ms band as parsing: 1,967 rows, 173 champions, 1 downloaded, on the live snapshot.
- **What the probe proves.** `tests\bugs\probe-catalog-ui.ps1` (14 checks, no display needed):
  the row builder runs, the whole catalogue is listed, search finds `General Wukong`, a package
  on disk is marked downloaded, the window module imports, and the tray offers the entry.
  `run-all.ps1` is at **24 probes, all green**.
- **T044 closed here too.** ``import_mod_file`` now calls ``storage._mark_imported``, which writes ``skinlib.cache.IMPORTED_MARKER`` beside the package; a 1-byte budget run leaves it in place (measured).`r`n- **Closed after the first pass.** Variants are now selectable rows (T021) and the download path
  uses the game's full id, so a chroma lands where the injector looks for it; the row list also
  stops claiming "not downloaded" for packages that are on disk under their full id (it went from
  1 to 1,965 of 1,967 on this machine).
- **What is still thin.** No LCU Chinese subtitle
  (T022, done on 2026-12-10); the patch is displayed and compared (T023); the cold machine run is T024, proven without touching the player library.
## Phase 14: Convergence, second pass (2026-12-09 23:59)

Re-read `spec.md` FR-001..017 / SC-001..008 against what now exists. Closed since Phase 12: T044 (imported
packages are marked and survive the budget), T021 (every chroma and form is its own row, downloaded under the
full game id), T030 (the window reports what `classic/` holds), T031 (a probe proves 1000 packages are never
walked). The suite is at 25 probes, all green.

Still open, and deliberately so:

- **T022 — the Chinese subtitle (done 2026-12-10).** `skinlib.names` caches the client's `/lol-game-data/assets/v1/skins.json`
  map as `cache/names/names-<patch>.json`, so a row shows the player's own language without the window depending on the
  client being up: cache first, the client fills it in the background once, and a new patch invalidates it back to English
  rather than serving last patch's names. Nine assertions cover the offline half (empty cache, round trip, patch keying,
  correct row, no row count change, CLI states); the online half needs the client running.
- **T023 — closed on 2026-12-10.** The header now reads `目录版本 16.23 · 客户端 16.23`. The client half comes
  from the version resource of `LeagueClient.exe` inside the install (`skinlib/patch.py`), so it works with
  the client closed and needs no LCU call; a difference turns the line red and appends 版本不同，皮肤可能对不上,
  and an unreadable install says 客户端版本未知 instead of guessing. It informs and never blocks, because the
  catalogue is one patch ahead often enough that stopping the pick would be wrong.
- **T024 — closed on 2026-12-10 without deleting anything.** A cold machine is now proven where it matters:
  `probe-catalog-ui.ps1` builds a fresh catalogue from an empty folder and an empty cache (1,967 skins across
  173 champions, `downloaded=0`, zero files on disk, HTTP 200), and `probe-download.ps1` runs its whole
  download → land → verify path from an empty `skins-root`. Deleting the player's own library stays their call,
  and an actual match with that library is still only theirs to run.
- **T042 — a real match.** Same reason: only the player can sit in a game.

Known thin spots that are *not* deferred but simply small:

- The preview PNGs point at the retired `darkseal-org/lol-skins`, and the library the packages come from has
  no `skins/<champ>/<skin>/<skin>.png` either: every path tried on 2026-12-10 answered 404, and a package
  itself carries only `WAD/<Champ>.wad.client` + `META/info.json`, no image. `ensure._fetch_preview` now
  reads a picture only when it is already on disk and otherwise returns immediately, so the download no
  longer spends a guaranteed-failed round trip; `probe-download.ps1` fails if that path ever reaches the
  network again. The window has no thumbnails because there is nothing to draw, not because the fetch fails.
  A real thumbnail needs a source: the client's own `/lol-game-data/assets/v1/champion-splashes/<champ>/<skin>.jpg`
  (client must be online, same trade-off as T022) or a new remote repo. `ROSE_PREVIEW_FETCH=1` re-arms the old
  request for the day one exists.
- `9,801` packages vs the README's `9,831`: our count is parents + chromas + forms, the README's is not stated
  the same way. `skipped=0`, so nothing was dropped during parsing.
- `injection/core/injector.py:194` still walks the tree in its *diagnostic* failure branch. The launcher path
  is the one FR-016 is about, and that one is proven clean by `probe-no-scan.ps1`.
## Phase 15: Convergence (2026-12-10 22:58)

2026-12-10 22:46–22:48 的两局实测暴露了 25 条探针没覆盖的三条真路径：真实 pick 与预建的排队、推送与选择落定的先后、台词取源的语言选择。三条都落在这份 spec 的注入链路里（FR-017 / SC-002 / US1/AC1），按 converge 的规矩只记账，不改任何已完成的任务。

- [ ] **T050** 让真实 pick 抢占构建，不被预建与缓存失效挤到队尾 per FR-017 / SC-002 / US1/AC1 (contradicts)。证据：`injector.log` 22:48:17–22:48:42 连续 16 条 `overlay cache stale … 3 voice line(s) … rebuilding`，随后 `build cancelled for 412/412006: a newer pick is waiting`；对局 22:48:14 已结束，`overlay-cache` 里没有 `412\412006`，`RoseCslol.exe` 从未打出 `push: champ=412`。`RoseCslolInjector.cs:1076` 只在构建**开始**时比较 `WantedKey`，排队本身没有优先级；`PrefetchOne`（`:668`）的 `_yieldToPick` 与 3 秒节拍只是"让路"，不是"让位"。要求：pick 到达即取消在跑的预建、把 pick 放到队首、为 pick 单独留一个永不被预建占用的构建槽；预建只在队列为空且无 pick 时跑（保留 `idle heartbeat` 可观测）。
- [ ] **T051** 只在选择落定后才推送，禁止用上一套的值抢先 per US1/AC1 (contradicts)。证据：22:46:39 `push: champ=266 skin=266033`（Primordian，包 585,609 B）比 22:46:47 `Using base skin ID from state: 'skin_266002'`（Mecha Aatrox，346,642 B）早 9 秒，游戏加载的是前一套。要求：pending 的 skin id 未落定（`phase=FINALIZATION` 且无 id）时不得推送；推送前核对 champion+skin 与 Rose 最后一次落定的 id，不一致就等待而不是沿用旧值；同一行日志里写出"推送用的 id 及其来源（pending/historic）"。
- [ ] **T052** 台词按客户端语言取源，不按文件名字典序 per 006 台词 / FR-017 (contradicts)。证据：`RoseCslolVoice.cs:92` `Directory.GetFiles(dir, champion + ".*.wad.client")` 后 `foreach` 取第一个含该条目的 wad，`Aatrox.en_US.wad.client`（101,813,121 B）排在 `Aatrox.zh_CN.wad.client`（125,508,577 B）之前；构建出的 zh_CN overlay 里 base `vo_audio.wpk` 是 14,383,986 B（en_US 尺寸），zh_CN 原件是 16,625,479 B ⇒ 中文客户端听到英文。要求：优先选与客户端当前 locale 同名的语言 wad，其次 `zh_CN`，最后才 `en_US`；找不到本地化 wad 时明确记为失败，不静默退回英文。
- [ ] **T053** 台词失效判据不要一次打翻全库 per SC-004 / plan cache budget (partial)。证据：每次启动对 8–16 个皮肤各打一条 `overlay cache stale … 3 voice line(s)`，每个 VO overlay 130–200 MB，`probe-footprint` 一度量到 `1198.3 MB rebuildable`。要求：只对当前 pick 或 hover 的那一个判 stale 并即时重建，其余标"下次用到再建"、不进预建队列；`PruneCaches` 的"只保留最新 VO overlay"（`VoiceOverlayBytes = 260 MB`）保留，但被丢弃的项要能从 `--status` 看到。
- [ ] **T054** 补三条探针把上面三条路径钉死 per Development Workflow (partial)。①`probe-inject-timing.ps1` 增加"预建在跑时来了真 pick，2 秒内必须开始构建该 pick"的断言（假队列模拟，不依赖游戏）；②新增 `probe-voice-locale.ps1`：给一份含 `en_US`/`zh_CN` 两个语言 wad 的假游戏目录，断言选中 zh_CN 且产出字节等于 zh_CN 原件（回读产物，不信任日志）；③`probe-status-hint.ps1` 断言 `--status` 能报出被预算丢弃的 VO overlay。