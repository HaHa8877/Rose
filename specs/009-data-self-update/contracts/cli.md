# Contract: `tools.rose_data` CLI

调用方式：`python -m tools.rose_data <command> [options]`（工作目录 `D:\cslol\_repo\Rose`）。
全局开关：`--json`（stdout 只留一份 JSON，契约行改走 stderr）、`--rose-home <dir>`（覆盖安装目录，默认 `D:\cslol\Rose`）、`--data-home <dir>`（覆盖 `%LOCALAPPDATA%\Rose`）、`--game <dir>`（覆盖客户端路径，默认读 `config.ini` 的 `leaguepath`）。

---

## 退出码

| 码 | 名称 | 含义 |
|---|---|---|
| 0 | `OK` | 数据全部 current，无待办 |
| 3 | `MISMATCH` | 数据源与客户端补丁号不一致（`client_ahead` / `data_ahead`） |
| 4 | `STALE` | 有数据过期且可修（需 `refresh`） |
| 5 | `DIRTY` | 拒绝写入：游戏在运行 / 有未完成批次 / 目标被占用 |
| 6 | `SOURCE_FAILED` | 数据源不可达或返回不可解析内容 |
| 7 | `NO_CAPABILITY` | 缺少必要能力：无权限写安装目录、槽位池自检不过、缺少 `numpy`/`xxhash` |
| 8 | `GAME_RUNNING` | 游戏或 Rose 正在运行，写入一律拒绝 |
| 9 | `NO_DISK` | 可用空间低于 0.30 GB |
| 10 | `ROLLBACK_FAILED` | 回滚后校验不一致 |

---

## `status`

只读。不写任何文件（`--save` 只写报告到 `logs\`）。

```
data: patch=16.24 content=16.24 built=16.24 verdict=same
data: client=16.24.847.876 locale=zh_CN locale_wads=2
data: tables=21 fresh=21 stale=0 missing=0
data: pool=fine count=3185 valid=1.000 generated=2026-12-09
data: disk free_gb=48.42 game=not running
data: dirty=clean
```

- `verdict=client_ahead` 时追加一行 `data: note, the data source is behind the client by <n> patch(es); nothing will be written`
- 有残局时：`data: dirty=interrupted batch=20261212-171233 (run rollback to restore)`
- **断言**：任何 `status` 调用结束后，被测文件的 `size` 与 `LastWriteTime` 集合完全不变。

---

## `refresh`

重建皮肤表。默认只重建客户端语言（`zh` ↔ `zh_CN` 由显式映射表决定）；`--all-locales` 重建全部 21 个。

```
refresh: source en=current (not modified)
refresh: source zh_cn=current (not modified)
refresh: zh added=12 changed=0 kept=2988 in 812 ms
refresh: wrote 1 file(s) 445,120 B, backup=20261212-175430
refresh: 0 skipped, 0 failed
```

- `--dry-run`：只算差集，打印 `refresh: zh would add=12 change=0 keep=2988`，不写。
- 数据源 304 → `refresh: source zh_cn=current (not modified)` 并**跳过重建**（不重写同内容文件）。
- 单个语言失败不阻断其它语言；最后一行汇总 `skipped`/`failed`。
- 写前必做：备份批次 + `manifest.json` 落盘；若备份失败 → 退 5，一行 `refresh: refuse, the backup could not be written: <reason> | retry: <cmd>`。

---

## `slots`

槽位池自检与重建。`--rebuild` 才写，且必须同时给 `--allow-install-dir`。

```
slots: pool=fine count=3185 valid=1.000 (no rebuild needed)
```

重建时：

```
slots: this needs the path hashes (9 parts, 223.6 MB) in a temporary folder
slots: downloaded 9 parts 234,480,444 B in 18.4 s, removed after use
slots: generated 3185 entries in 96.4 s
slots: self-check 3185/3185 paths exist in Global.wad.client
slots: wrote _internal/injection/wadalign/host_slots.json 240,466 B, backup=20261212-180210
```

- 缺 `--allow-install-dir` → `slots: refuse, this writes inside the Rose installation | retry: slots --rebuild --allow-install-dir`
- 无权限 → 退 7，`slots: failed, cannot write <path>: <winerror>`（**明确失败**，不是安静地只更新数据目录）
- 自检 < 95% → 丢弃产物、恢复备份、退 7。

---

## `rollback`

```
rollback: latest batch 20261212-180210 holds 3 file(s)
rollback: restored 3 file(s), 3 match, 0 differ
```

- 无批次 → 退 3，`rollback: refuse, there is no backup to restore | retry: status`
- 有批次但 `completed_at` 缺失 → 先提示 `rollback: note, this batch was interrupted`，仍允许回滚
- 校验不一致 → 退 10，逐文件列出 `rollback: <rel> differs (expected <sha8>, found <sha8>)`

---

## `report`

`report`（无参）= 渲染最近一份报告为 Markdown 到 stdout；`report --save` 落 `logs\data-<YYYYMMDD-HHMMSS>.{json,md}`。

---

## 探针契约（`tests/bugs/`）

| 探针 | 必须证明的事 |
|---|---|
| `probe-data-status.ps1` | 补丁三态被正确推导；21 张表被枚举；`status` 前后被测文件 size+mtime 完全不变；报告 JSON 可解析 |
| `probe-data-skins.ps1` | 用固定 fixture（小号 `skins.json`）驱动重建：新增入表、改名生效、客户端多出的条目**不被删**、21 语言互不污染、304 时不写文件 |
| `probe-data-slots.ps1` | 缺 `--allow-install-dir` 时拒绝；给出后先备份再写；自检失败时恢复原文件；`valid_ratio` 计算与阈值判定正确 |
| `probe-data-rollback.ps1` | 回滚后逐文件 `sha256` 等于批次前；残局（无 `completed_at`）被识别；无批次时退 3 |

所有探针必须能在**没有联网**时通过（用 fixture 与本地文件），联网部分单独标 skip——这是 008 学到的"假绿不行、假红也不行"。
