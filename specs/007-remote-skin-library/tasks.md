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

- [!] **T019** `ui\handlers\skin_display_handler.py`：列表数据源换成 `catalog`；每个条目带 `downloaded`（`os.path.exists`）与 `kind`。
- [!] **T020** 未下载条目的交互：点击即入队下载，显示进度与 `failureKind` 文案；失败给"重试"。
- [!] **T021** chroma/form 面板：`ui\chroma\panel.py` 的数据来自 `chromaPackages`/`formPackages`；选中变体时下载对应子包。
- [!] **T022** 名字显示：主标题用 catalog 显示名，LCU 中文名作为副标题（R6）；两者都缺时不得显示纯 id。
- [!] **T023** 版本提示：`patchMismatch` 时顶部一条可关闭提示，不阻塞（FR-008）。
- [!] **T024** 冷机验证：删掉 `skins` 与 `classic` 整棵树，启动 → 浏览 → 下载 1 个 → 注入，全程无"皮肤库缺失"报错。

## Phase 4: P4 删本地扫描（本阶段是"删除"，要留回滚门闩）

- [x] **T025** `utils\download\skin_sync.py` 的 `scan()` 下线：函数体替换为说明注释 + `return {}, []`，并在文件头加 `LOCAL_SCAN_ENABLED = False` 作为回滚开关。
- [x] **T026** `utils\core\paths.py`：`get_skins_dir()` 注释改为"包缓存根"，`classic_dir` 标记弃用并保留只读访问（旧数据不删）。
- [x] **T027** `state\core\app_status.py`：移除"本地库 N 个皮肤"的统计口径，改为"已缓存 N 个 / 目录 M 个"。
- [~] **T028** 三个旧下载器下线：`skin_downloader.py`、`smart_skin_downloader.py` 的公开入口抛出 `DeprecatedSourceError`（或在调用处删掉），`repo_downloader.py` 仅保留给"导入目录"。
- [~] **T029** 导入路径：拖入/菜单导入写浅层路径 + `kind=imported` 记录（FR-007）。
- [!] **T030** 一次性迁移提示：检测到 `classic\` 或 `skins\` 体积超阈值时提示，提供"删除 classic 释放 X MB"按钮，点击才删（cache.md C7）。
- [!] **T031** "不再扫描"验证：按 quickstart §5 造 1,000 个假包，启动耗时不比空目录慢 200 ms 以上，日志 0 条扫描记录。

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
- [ ] **T042** 用户实测：冷机首次下载一个皮肤 → 注入 → 对局确认皮肤与名字。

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

### T044 (missing, HIGH) — an imported package is not marked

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
