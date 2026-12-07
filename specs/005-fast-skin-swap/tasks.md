# Tasks — 005 快速换肤

**输入**：`specs/005-fast-skin-swap/{spec.md, plan.md, research.md, data-model.md, contracts/}`
**验收口径**：每个任务都有可执行判据，写"改了什么"不算完成，要能跑出数字或探针绿。

图例：`[P]` = 可并行（不同文件、无依赖）；`→` 依赖前项完成。

---

## Phase 1 — Setup

- [x] **T001** 确认 `libzstd.dll` 可用
  - 下载 zstd 官方 v1.5.x 的 **x64 静态链接** DLL（约 730 KB），放 `cslol-bridge\injector\runtime\libzstd.dll`
  - 写 `tests\tools\zstd-smoke.ps1`：P/Invoke 解一个已知 zstd 帧（用 `research.md` 里 `aatrox_base_sfx_events.bnk` 的 8,254 B 切片），比对 30,821 B 与 sha256
  - **判据**：`zstd-smoke.ps1` exit 0；DLL 无 `VCRUNTIME140.dll` 依赖（`dumpbin /dependents` 只有 KERNEL32）

- [x] **T002** `RoseCslolPaths.cs` 增加 zstd 探测 → `T001`
  - 新增 `public static string ZstdDll { get; }`，按 `ToolsDir` 相对路径解析，找不到返回 `null`
  - **判据**：DLL 存在时返回绝对路径；改名后返回 null 且不抛异常

- [x] **T003** 建立任务分支与基线 → 无依赖
  - `git -C D:\cslol\_repo\Rose checkout -b 005-fast-skin-swap`
  - 记录基线：`run-all.ps1` 当前应 12 绿（004 收尾状态）
  - **判据**：`probes: 12 passed, 0 failed`，结果存 `tests\bugs\out\baseline-005.txt`

- [x] **T004** `[P]` 记录本机基线数字 → `T003`
  - 跑 20 次 `--build` 记录耗时分布，存 `specs\005-fast-skin-swap\baseline.json`
  - 必须含：冷构建 P50/P95/最大、命中耗时、`%LOCALAPPDATA%\Rose` 总量
  - **判据**：`baseline.json` 里 `cold.p95` 与 spec 的 36,232 ms 同量级；`cache.totalBytes` ≈ 7.6 GB

---

## Phase 2 — Foundational（`WadArchive`，所有用户故事都建在它上面）

- [x] **T005** 新建 `cslol-bridge\injector\RoseCslolWad.cs` → `T002`
  - `sealed class WadArchive`：`Open(path)` / `TryRead(path, out bytes)` / `TryReadHash(hash, out bytes)` / `Entries` / `TocStart`
  - TOC 定位按 `contracts/wad-reader.md` C2：`0..1024` 步长 16 试起点，连续合法条目最多者胜；主 wad 阈值 ≥500 条、语言 wad ≥5 条
  - `Type=0` 直接切片（要求 `csz == usz`）；`Type=3` 走 zstd；其它类型 `false` + 日志
  - `FileShare.Read` 打开，允许游戏同时读
  - **判据**：`Aatrox.wad.client` → `TocStart=304`、3,086 条；`Aatrox.zh_CN.wad.client` → `TocStart=272`、21 条

- [x] **T006** zstd 解压封装 + 降级 → `T005`
  - `static class Zstd`：`Decompress(src, srcLen, dstCap)` 走 P/Invoke；`DllNotFoundException` 时**进程内只记一次**日志并置 `Available=false`
  - 解压后长度 ≠ `usz` → 视为坏数据返回 `false`
  - **判据**：拔掉 DLL 后 `--wad-read` 返回失败并打印 `wad: libzstd.dll not found, falling back to wad-extract`，不崩溃

- [x] **T007** `HashIndex` 二进制索引 → `T005`
  - 首次：读 `hashes.game.txt`（233,920,134 B / 2,343,515 行）→ 写 `work\hashes.idx`（`u64 hash → u32 poolOffset` + 路径串池），带源文件 `length:ticks` 指纹
  - 之后：直接 `mmap`/顺序读索引
  - **判据**：首次建索引 ≤5 s；二次加载 **<100 ms**；源文件 mtime 变化后自动重建

- [x] **T008** `[P]` 新 CLI：`--wad-info` / `--wad-read` → `T005`
  - `--wad-info <wad>`：打印 `entries`、`tocStart`、`tocMs`、`tocEnd`
  - `--wad-read <wad> <relativePath>`：打印 `bytes`、`type`、`usz`、`ms`、`sha256`
  - 退码 0 成功 / 2 失败
  - **判据**：`--wad-info Aatrox.wad.client` → `entries=3086 tocStart=304`；`--wad-read ... aatrox_base_sfx_events.bnk` → `30821 bytes, type=3, ~1 ms`

- [x] **T009** `[P]` 探针 `tests\bugs\probe-wad-reader.ps1` → `T008`
  - 断言：主 wad 条目数 ≥3,000；语言 wad ≥5；3 个样本条目 `bytes == usz`；贴图头 4 字节 `TEX\0`；`tocMs ≤ 20`；单条目 `≤ 5 ms`；`.wpk`（裸存）`≤ 15 ms`
  - **判据**：探针全绿，输出写入 `tests\bugs\out\probe-wad-reader.txt`

- [x] **T010** `work\game` → `work\toc` 迁移 → `T005`,`T007`
  - `EnsureModScan` / `ResolveAudioSource` 不再依赖 `work\game\<champ>` 的全量解包目录
  - 旧目录保留只读：发现即删（`cache: dropped the legacy unpacked game cache ({mb} MB)`）
  - **判据**：删掉 `work\game` 后 `--sound-report 266 266033` 仍返回 `ok`，且不再重新生成 `work\game`

- [ ] **T011** `BuildTrace` 分段计时 → `T010`
  - 每次构建结束写：`build champ={c} skin={s} took {ms} ms (toc {a} ms, entries {b} ms, mkoverlay {d} ms, verified {e} ms)`
  - 各段之和与总耗时差 ≤50 ms（`probe-first-build` 会断言）
  - **判据**：一次冷构建日志能读出四段分解

- [x] **T012** 降级路径回归 → `T010`
  - 拔掉 `libzstd.dll` → 走 `wad-extract` 全量解包，功能与 004 等价
  - 日志必须出现 `wad: falling back to the slow path for {file}`
  - **判据**：`probe-sound-pairing.ps1` 在无 DLL 情况下仍绿

---

## Phase 3 — US1 首次 ≤2 秒（P1）

- [x] **T013** `ApplySoundFix` 改走条目直读 → `T010`
  - 取 `_base_sfx_audio.bnk` / `_sfx_events.bnk` / `_skin<NN>_sfx_audio.bnk` 全改成 `WadArchive.TryRead`
  - 保留 004 的全部判定逻辑（`EvaluatePair` 全候选 + 100% 覆盖、`same/ok/untouched` 三态、回读校验）
  - **判据**：`--sound-report` 结论与 004 完全一致（77 个皮肤抽样比对），但 `work\game` 不再产生

- [x] **T014** mod 侧解包改按需 → `T013`
  - mod 的 fantome 只解 `WAD\<Champion>.wad.client` 与 `META\rose_sounds.json`，不再解整包到 `work\mods\*`
  - 需要 mod 内的 events 时从 mod wad 直读
  - **判据**：`work\mods\<skin>` 首次构建从 8–13 s 降到 ≤300 ms

- [ ] **T015** `[P]` 探针 `tests\bugs\probe-first-build.ps1` → `T011`,`T013`
  - 删掉目标皮肤 overlay 后 `--build`，断言：总耗时 **≤2,000 ms**；`toc ≤ 20 ms`；`entries ≤ 50 ms`；`mkoverlay ≤ 1,800 ms`；各段之和与总耗时差 ≤50 ms
  - 覆盖两个英雄（Aatrox 266033、Orianna 61040）
  - **判据**：两个英雄都 ≤2 s

- [ ] **T016** 同英雄第二皮肤 ≤1 s → `T015`
  - 断言：``--build 266 266034`` 在 `266033` 之后 ≤1,000 ms（TOC/索引已热）
  - **判据**：探针记录两条耗时并能看出差异

- [ ] **T017** 命中路径 ≤50 ms → `T015`
  - 连跑两次同一皮肤，第二次断言 ≤50 ms 且日志含 `overlay cache hit`
  - **判据**：探针断言全绿

- [ ] **T018** 抢不到窗口要明示 → `T013`
  - 沿用 004 的 `_earlyExitAt` 机制，补一条用户可见提示（Rose 侧 toast 或日志加粗行）：
    `inject: the game started before the overlay was ready (built in {ms} ms), this match has no skin`
  - **判据**：人为延迟构建（加 `--slow-build` 开关）后触发一次，提示出现

---

## Phase 4 — US2 缓存 ≤500 MB（P1）

- [ ] **T019** `CacheBudget` 实现 → `T011`
  - `LimitBytes = 500 MB`；驱逐按 `LastUsedUtc` 升序，**永不删当前在用那份**
  - 日志：`cache budget: evicted {n} overlay(s), {freed} MB, now {total} MB / 500 MB`
  - **判据**：构造 10 个 overlay 后总量 ≤500 MB

- [ ] **T020** `KeepOverlays` 由常量改为预算驱动 → `T019`
  - 移除 `const int KeepOverlays = 16`，改为按字节预算
  - 预建（`StartPrefetcher`）遇到预算满时停止，不再无限扩
  - **判据**：`prefetch` 日志出现 `prefetch overlay: budget full, paused`

- [ ] **T021** `[P]` 探针 `tests\bugs\probe-cache-budget.ps1` → `T019`
  - 连续构建 10 个皮肤 → 断言 `overlay-cache` 总字节 ≤ 524,288,000；当前在用的目录仍存在
  - 断言预建遇到满预算会暂停
  - **判据**：探针全绿，输出实际总量

- [ ] **T022** 地图剔除沿用并加断言 → `T019`
  - 004 的 `TrimUnneededMapWads` 保留；探针断言每个 overlay 里 `Map*.wad.client` 数量为 0（mod 不碰地图时）
  - **判据**：`probe-cache-budget` 增加该断言并通过

---

## Phase 5 — US3 台词三件套（P1）

- [ ] **T023** 读 mod 的 `localized` 声明 → `T010`
  - 解析 `META\rose_sounds.json` 的 `copies`，筛 `localized == true` 且目标含 `/VO/` 的条目
  - 结果进 `SoundPlan.VoCopies`（路径三元组：audio.bnk / audio.wpk / events.bnk）
  - **判据**：`266033.fantome` 解析出 3 条 VO copies（Aatrox Skin33 → Base）

- [ ] **T024** 语言 wad 定位 → `T023`
  - 从 `config.ini` / 游戏配置读客户端语言（`zh_CN`），拼 `DATA\FINAL\Champions\<Champ>.<locale>.wad.client`
  - 语言 wad 缺失 → `vo: skipped ... missing {locale} wad`
  - **判据**：`Aatrox.zh_CN.wad.client` 打开成功（`TocStart=272`、21 条）

- [ ] **T025** 三件套原子写入 → `T024`
  - 三条全部找到才写；缺任一 → 整组跳过 + 日志指名缺哪个
  - `.wpk` 走 `Type=0` 裸切片（不做解压），`.bnk` 走 zstd
  - **判据**：overlay 里出现三条且 `.wpk` 尺寸 = 15,917,649（Aatrox skin33）

- [ ] **T026** 写入后回读校验 → `T025`
  - 解出 overlay 的 champion 语言 wad 条目，确认三条都在且 `usz` 与源一致
  - 失败 → 整组回滚 + `vo: verification failed for {champ} skin {skin}, dropped it`
  - **判据**：人为截断 `.wpk` 后校验失败并回滚

- [ ] **T027** `[P]` 探针 `tests\bugs\probe-vo-pairing.ps1` → `T026`
  - 声明了 VO 的皮肤（266033、84107）：三条齐全、`.wpk` 尺寸一致
  - 未声明 VO 的皮肤：overlay 里 0 个 VO 条目，日志含 `vo: not declared`
  - **判据**：两类皮肤都断言通过

- [ ] **T028** `--vo-report` CLI → `T026`
  - 输出单行 JSON：`{"champ":..,"skin":..,"locale":"zh_CN","vo":"written|skipped:<file>|not-declared","files":3,"sizes":{...}}`
  - **判据**：探针用它断言，无需解包

---

## Phase 6 — US4 加载画面（P2）

- [ ] **T029** splash 定位与写入 → `T010`
  - 在 mod wad 里找 `assets/characters/<champ>/skins/<skinDir>/<champ>loadscreen<_suffix>.tex` 与 `..._le.tex`
  - 写入 overlay 的 champion wad
  - **判据**：266033 overlay 里出现 `aatroxloadscreen_33.tex` 与 `_le.tex`

- [ ] **T030** 单张/双张处理 → `T029`
  - 只有 splash → 写一张 + 日志 `loadscreen: {champ} skin {s} has no _le variant`
  - 两张都没有 → `loadscreen: none`，不算失败
  - **判据**：找 3 个老皮肤（无 splash）验证不报错

- [ ] **T031** 写入校验 → `T029`
  - 解出 overlay 条目，`Length == 源 usz` 且前 4 字节 `TEX\0`
  - 失败 → 回滚该张
  - **判据**：人为损坏后校验失败并回滚

- [ ] **T032** `[P]` 探针 `tests\bugs\probe-loadscreen.ps1` → `T031`
  - 有 splash 的皮肤：条目能解、头 `TEX\0`；`_le` 存在时两张都在
  - 无 splash 的皮肤：0 条目且不失败
  - **判据**：探针全绿

---

## Phase 7 — US5 名字明示（P2）

- [ ] **T033** 名字可对上性判定 → `T024`
  - 查 `Global.<locale>.wad.client` 的 `data/menu/en_us/lol.stringtable` 是否有该皮肤名条目
  - 不写任何东西，只判定
  - **判据**：对 266033 能判定"字符串表里没有 mod 皮肤名"

- [ ] **T034** 对局前明示 → `T033`
  - Rose UI 里对该皮肤标一行提示：`客户端只显示你拥有的皮肤名，这张 mod 皮肤的名字改不了`
  - 日志 `name: {champ} skin {skin} keeps the client's own name ({name})`
  - **判据**：选中该皮肤后提示出现

---

## Phase 8 — Polish & 发布

- [ ] **T035** `--experience-report` 汇总 CLI → `T026`,`T031`
  - 按 `data-model.md` §7 输出单行 JSON
  - **判据**：266033 输出 `model=ok sfx=ok vo=written loadscreen=both`

- [ ] **T036** 全套探针 12 → 15 → `T009`,`T015`,`T021`,`T027`,`T032`
  - `run-all.ps1` 增加 `probe-wad-reader` / `probe-first-build` / `probe-cache-budget` / `probe-vo-pairing` / `probe-loadscreen`（净增 3 个：12→15）
  - **判据**：`probes: 15 passed, 0 failed`

- [ ] **T037** 更新 `contracts\experience.md` 的实测数字 → `T036`
  - 把"期望"换成实测（冷构建 ms、VO 尺寸、loadscreen 尺寸）
  - **判据**：文档里每个数字都能在日志中找到出处

- [ ] **T038** 更新 `research.md` 补 R11（libzstd 实测）/R12（索引实测）/R13（VO 实测）→ `T036`

- [ ] **T039** 写入 `validation.md`（Phase 验收表）→ `T036`

- [x] **T040** 打包 `libzstd.dll` 进安装器 → `T001`
  - `rose-inno.iss` 的 `[Files]` 增加 `_internal\rose-cslol\libzstd.dll`
  - **判据**：装到干净目录后 `--wad-read` 可用（不触发降级）

- [x] **T041** 重打包 Rose（若 Python 侧有改动）→ `T034`
  - `& 'D:\cslol\_build\venv312\Scripts\python.exe' -m PyInstaller Rose.spec --noconfirm --clean`
  - `robocopy dist\Rose D:\cslol\Rose /E /XF hashes.game.txt /NFL /NDL /NJH /NJS /NP`
  - **判据**：`Rose.exe` 启动后注入器自动起来（94c3f0d 行为保持）

- [x] **T042** 重打包 setup.exe → `T040`,`T041`
  - 先删 `_internal\rose-cslol\RoseCslol.exe.old-*`
  - `powershell -NoProfile -ExecutionPolicy Bypass -File .\cslol-bridge\setup\build-inno.ps1 -SrcRoot D:\cslol\Rose -OutDir D:\cslol\_pack -Version 1.5.10`
  - **判据**：生成 setup 且体积 ≈ 54.9 MB（+0.7 MB DLL）

- [x] **T043** 静默安装/卸载回归 → `T042`
  - 装到临时目录 → 跑 `--wad-info` 与 `--experience-report` → 卸载 → 目录消失
  - **判据**：三项全过

- [x] **T044** 提交推 `cslol-bridge` → `T036`
  - `git remote set-url origin https://x-access-token@github.com/HaHa8877/Rose.git`
  - `git -c http.proxy=http://127.0.0.1:30000 -c https.proxy=http://127.0.0.1:30000 push origin cslol-bridge`
  - 完事恢复 `https://github.com/HaHa8877/Rose.git`
  - **判据**：远端分支可见新提交

- [x] **T045** 替换 release 资产 → `T043`,`T044`
  - 取 token + DELETE 旧资产 + `curl.exe --noproxy '*' -X POST ... uploads.github.com/repos/HaHa8877/Rose/releases/463622599/assets?name=Rose-skin-1.5.10-setup.exe`
  - **判据**：新 asset id 返回、`size` 与本地一致

- [ ] **T046** 用户实测确认（不可代做）→ `T045`
  - 用户装新包，进一局选**没玩过**的皮肤
  - 确认四项：模型、音效、台词、加载画面
  - **判据**：用户口头确认，或日志 `experience: ... vo=written loadscreen=both`

---

## 依赖图（关键路径）

```
T001 → T002 → T005 → T006 → T008 → T009
                 │      └→ T007 → T010 → T011 → T013 → T015 → T016 → T017
                 │                     └→ T012
                 └→ T023 → T024 → T025 → T026 → T027 → T028
                              └→ T029 → T030 → T031 → T032
                              └→ T033 → T034
T019 → T020 → T021 → T022
T035 → T036 → T037/T038/T039 → T044 → T045 → T046
T040/T041 → T042 → T043
```

可并行组：
- `T004` 与 `T005`（一个测基线，一个写代码）
- `T008`/`T009` 与 `T007`（CLI 与索引互不依赖）
- `T027`/`T028` 与 `T029`（台词探针与加载画面实现）
- `T037`/`T038`/`T039` 三者

---

## 完成定义

1. `run-all.ps1` → **15 passed, 0 failed**
2. 冷构建 **≤2,000 ms**（Aatrox 266033、Orianna 61040 两例实测）
3. 命中 **≤50 ms**
4. `overlay-cache` 总量 **≤500 MB**（跑满 10 个皮肤后）
5. `%LOCALAPPDATA%\Rose` 总量 **≤2.5 GB**（skins 4 GB 之外的部分）
6. 266033 的 overlay 里同时存在：base 音效对、VO 三件套、两张 loadscreen
7. 无 `dropped the mod's own sfx events bank` 日志
8. 用户真实对局确认四项体验
