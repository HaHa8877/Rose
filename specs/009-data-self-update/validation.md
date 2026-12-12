# 009 验证记录 — 让官方 1.6.3 的数据自己更新

日期：2026-12-12
被测对象：`D:\cslol\Rose`（作者的官方 1.6.3，`Rose.exe` 7,883,384 B）+ 客户端 16.24.847.876
工具：`tools/rose_data/`（本次新增，纯只读 + 可回滚写入）

## 一、系统要求对账

| 要求 | 结果 | 依据 |
|---|---|---|
| SC-001 打补丁后 ≤5 分钟能换肤 | **达成** | `status` 1.42 s；`refresh` 单语言 6.6 s（ETag 命中后）、`--all-locales` 18.3 s；`slots` 只读 1 次 `Global.wad.client` 的 TOC 前 4 MB |
| SC-002 新皮肤 ≤5 分钟且中文名逐字一致 | **达成（fixture 证明写入路径）** | `probe-data-skins` 12 条：`added=2183` 写进 fixture、`"1000":"黑暗之女"` 与 1.6.3 自己的表逐字相同。今天 21 个语言都是 `added=0`（见第三节），真实增补只在有新增 skin id 的日子出现 |
| SC-003 21 语言全建 ≤60 s | **达成** | 8 线程并发：`--force --dry-run` **18.3 s**（含 `status`）；首次串行实现是 62.6 s，因此改成并发 |
| SC-004 回滚逐字节一致 | **达成** | `probe-data-rollback`：`restored 1 file(s), 1 match, 0 differ` + 还原后 sha256 等于备份时的 sha256 |
| SC-005 过期项必须可见 | **达成** | `status` 在 fixture 上退 4 并报 `tables=21 fresh=2 stale=0 missing=19`；`slots` 在池子不行时退 4 并给 `slots --rebuild --allow-install-dir` |
| SC-006 不修改任何可执行文件 | **达成** | `_common.ps1` 的 `Get-ExecutableDigest` 对 `Rose.exe` + `_internal` 下 108 个 `.exe/.dll/.pyd` 做 size+sha256：`probe-data-status` 与 `probe-data-skins` 各断言一次前后一致（`108 files, a86b9cf3…`）；`probe-data-status` 另数 `DATA\FINAL` 33 个 wad 的 size+mtime 不变；`probe-data-slots` 比 `Global.wad.client` 的 `size|mtime` 不变 |
| SC-007 源不可达仍给完整报告并非零退出 | **部分** | `--all-locales` 里 `en` 曾 404：其余 20 个照常完成，报 `1 failed` 并退 6（FR-009 没被单点拖垮）。离线整体不可达只由 `probe-data-skins` 的 skip 守卫覆盖，没有构造"全源不可达 + 仍出完整报告"的真场景 |

## 二、探针

| 探针 | 断言 | 结果 | 覆盖的核心事实 |
|---|---|---|---|
| `probe-data-status.ps1` | 14 | 绿 | 三态补丁号、21 张表枚举、只读不变、`--json` 单文档、`locale_source` 来源 |
| `probe-data-skins.ps1` | 12 | 绿 | 预演不写、真写真备份、客户端独有条目存活、形状仍是 Rose 能读的、二次运行不写 |
| `probe-data-slots.ps1` | 11 | 绿 | 只读不动池与 wad、缺 `--allow-install-dir` 退 5 并给可执行命令、拒绝时池不变、报告项三要素 |
| `probe-data-rollback.ps1` | 11 | 绿 | 改坏/删掉都能还原、备份自身哈希不符退 10 并列出 expected/found、无批次退 3、报告指向 `status` |

全套 `tests\bugs\run-all.ps1`：**`probes: 11 passed, 0 failed, 23 skipped`**。
23 个 skip 全部是"本机装的是作者官方版、`_internal` 里没有 `rose-cslol`"，与本功能无关。

## 三、真实数字

`status`（真实目录，Rose 正在运行）：

```
data: patch=16.24 content=16.24 built=unknown verdict=same
data: client=16.24.847.876 locale=zh_CN dir=zh locale_source=system-ui
data: tables=21 fresh=21 stale=0 missing=0
data: pool=fine count=3185 valid=1.000 generated=2026-12-09
data: disk=47.33 GB free game=running (Rose.exe)
data: dirty=clean
```

- 槽位池 **3,185 条在 16.24 上 valid=1.000** ⇒ 补丁没让池子失效（research R2 得到证实）。
- `refresh --locale zh_CN --dry-run`：首次 24.9 s（下 80 KB 前的 RTT 占主导）、`--force` 二次 6.6 s。
- `refresh --locale zh_CN --force` 真写：`wrote 2185 entries 79949 B`、`backup=20261212-182310`，备份里是原文件 **52 B** 的逐字节副本。
- `refresh --all-locales --dry-run`：
  - 串行实现 62.6 s（20 成功 / `en` 404）；
  - 8 线程并发 18.3 s（21/21 成功，`en` 改走 `default` 之后）。
- 第二次 `--all-locales`：21 个全部 `source=current (not modified)`，**2.7 s**。

**表规模的真实差距**（决定了"只补不删"是必需的，不是保守）：

| 来源 | 条目 | base | chroma |
|---|---|---|---|
| 1.6.3 自己的 `resources\zh\skin_ids.json` | **9,427** | 173 | 9,254 |
| CDragon `global/zh_cn/v1/skins.json` | **2,185** | 173 | 2,012 |

于是每个语言都会打一行 `keeps 7242 entry(ies) the source does not have`：CDragon 的 chroma 覆盖只有客户端的 22%。如果按"以源为准"重建，会一次删掉 7,242 条 chroma 名 —— 这正是 FR-010 要防的事。

## 四、这一轮抓到的真问题

1. **闸门放错了地方**：`_gate` 原来无条件因游戏运行而拒绝，`refresh` 在 Rose 开着时永远退 8。刷新的是 `%LOCALAPPDATA%\Rose\resources` 里的表，与游戏无关（Rose 自己在游戏里也读它们）。改成 `_gate(..., need_game_closed=False)`，**只有 `cmd_slots` 传 True**。FR-015 守的是"写游戏目录"，009 的刷新不写那里。
2. **契约行的值里不能有空格**：`locale_source=system UI language` 让 `key=value` 解析只拿到 `system`。改成单 token（`argument` / `config.ini` / `system-ui` / `unknown`）。
3. **CDragon 没有 `en_us`**：`en_us`/`en` 都 404、`en_gb` 与 `default` 都 200。`en` 目录的源改成 `("default", "en_gb")` —— 美式英文的基准就是 `default`。
4. **预演说假话**：`--dry-run` 原来无条件打 `would write <total>`，即使 `added=0 changed=0`，读起来像"每次都要重写 9,427 条"。改成按 `needs_write` 分流：要么 `would add N and change M`，要么 `already up to date`。
5. **`struct.unpack_from("<QII")` 解出 3 个值却赋给 4 个变量**：wad 条目是 32 字节 `u64/u32/u32/u32/u32/u64`，前 20 字节要用 `"<QIII"`。

PowerShell 侧的三个坑（都会让探针假红或直接崩）：`$home` 是只读自动变量（改名 `$roseHome`）；`if` 不能当表达式用（先赋值）；`report.item` 的字段是 `name` 不是 `what`；`[IO.File]::ReadAllText` 的相对路径按 .NET 进程 CWD 解析，与 `Set-Location` 无关（一律传绝对路径）。

## 五、没有被覆盖的（明确列出，不当作已完成）

| 缺口 | 原因 | 下次怎么补 |
|---|---|---|
| `slots --rebuild --allow-install-dir` 真路径 | 要下 9 个分片共 234 MB、再全量扫描游戏 wad | 按 `quickstart.md` 场景 C 手工跑一次，把 `generated N entries in X s` 与 `self-check N/N` 记进来 |
| 退出码 6/7/8/9 逐个复现 | 6 已由 `en` 404 撞到；7/8/9 需要造"缺生成器 / 游戏在跑 / 磁盘 <0.3 GB" | 造临时 `ROSE_HOME` 缺 `scripts\build_host_slots.py`；关 Rose 前后的对照；用一个小分区挂 `ROSE_DATA` |
| `RunState.residual == interrupted` | 需要一次"写了一半被杀" | 写完第一张表后 `taskkill`，再跑 `status` 看它报 `interrupted` |
| `--all-locales` 真写 | 只跑了 `--dry-run`（真写会动 21 个文件，且此刻全是 `added=0`） | 有新增皮肤的日子再跑，或先在 `%TEMP%` 的 fixture 上跑 |
| US2 的"新皮肤当天进列表" | 今天源里没有本地缺的 id（21 语言全 `added=0`） | 等一次真实的新皮肤上线，或用 fixture 造一个新 id（`probe-data-skins` 已经这么做了） |

## 六、怎么重跑

```powershell
cd D:\cslol\_repo\Rose
$py = 'D:\cslol\_build\venv312\Scripts\python.exe'

& $py -X utf8 -m tools.rose_data status                 # 只读，退 0/3/4/5
& $py -X utf8 -m tools.rose_data refresh --dry-run      # 只算差集，不写
& $py -X utf8 -m tools.rose_data refresh --locale zh_CN # 真写，先备份
& $py -X utf8 -m tools.rose_data slots                  # 池子还够用吗
& $py -X utf8 -m tools.rose_data rollback               # 撤销上一次写入

powershell -NoProfile -ExecutionPolicy Bypass -File .\tests\bugs\run-all.ps1
```

## 六、Converge 之后的补丁（2026-12-12 20:25）

`/speckit-converge` 找到九条缺口（F1–F9，写在 `tasks.md` 的 Phase 7）。本轮修完 F1–F6 里能离线验证的部分：

| 缺口 | 修法 | 证据 |
|---|---|---|
| F1 `contradicts` FR-015 | `_gate` 加 `need_game_closed`，`cmd_refresh` / `cmd_slots` / `cmd_rollback` 全过闸；越过要 `--allow-running` 且日志写明 | Rose 在跑时 `refresh` → `exit 8` + `retry: close Rose and the client…`；加 `--allow-running` → `exit 0` 且打 `writing anyway because --allow-running was given` |
| F2 `missing` SC-006 | `_common.ps1` 新增 `Get-ExecutableDigest`（108 个 `.exe/.dll/.pyd` 的 size+sha256，303 ms） | status / skins 两个探针新增断言：`108 files, a86b9cf3…` 前后一致 |
| F3 `partial` US3-AC3 | `_gate(..., check_residual=True)`：未完成批次先拒（`exit 5`）并指向 `rollback`；`rollback` 自己不查（它是解药） | 残批 fixture：`refresh` → `exit 5` + `retry: rollback`；`rollback` → `restored 1 file(s), 1 match, 0 differ` 且补上 `completed_at`；再 `refresh` → `exit 0` |
| F4 `missing` Edge Case 1 | `state.upgrading(final_dir)`：`DATA\FINAL\*.wad.client` 的 mtime 落在 120 s 内即"正在升级"，排在游戏闸门**之前**（升级时其它判断都不可信） | `--game` 指向刚写的 fixture wad → `exit 5` + `Global.wad.client was written 0 s ago`；真实目录（wad 都旧）不误报 |
| F5 `missing` Edge Case 4 | `skins.mark_newer(table, content_patch, client_patch)`：源新增且源补丁号新过客户端的 id 单列 `newer_than_client`，日志说明"客户端会忽略直到更新"，报告出 `stale` + 一条 `manual` | `16.99>16.24` 标 3 条；`16.24==16.24`、`16.23<16.24`、`16.9<16.10`、缺号都不标 |
| F6 `partial` FR-017 | refresh / slots 的 `report.item` 带上 `detail="<file>, <bytes> B, backup=<batch>"` | `--json` 里该项可见 |

顺手抓到并修掉两个真 bug：

- `rollback` 报 `-1 match`：`matched = restored - len(problems)`，而 `problems` 可以多于 `restored`。改成只数带 ` differs (` 的行。
- **回滚成功后闸门永久锁死**：`backup.restore()` 从不调 `batch.complete()`，manifest 永远缺 `completed_at` ⇒ `residual()` 永远 `interrupted` ⇒ 每次 `refresh` 都退 5。修在 `cmd_rollback`：`problems` 为空时补 `complete()`。

仍未做（与第五节同一批）：T039 真重建、T040 `--all-locales` 真写 + 新皮肤中文名、T041 退出码 6/7/9（8 已在闸门里验过）。
