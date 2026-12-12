# Phase 1 Data Model: 官方 Rose 1.6.3 的数据自更新能力

所有实体都是只读推导出来的纯数据；唯一的持久写入是备份与报告。

---

## 1. `PatchState` — 补丁号三态

| 字段 | 类型 | 来源 | 备注 |
|---|---|---|---|
| `client_version` | str | `LeagueClient.exe` 的文件版本（`ctypes.windll.version`） | 实测 `16.24.847.876` |
| `client_patch` | str | 上者前两段 | `16.24` |
| `content_version` | str | `content-metadata.json` 的 `version` | 实测 `16.24.8469498+branch.releases-16-24.content.release` |
| `content_patch` | str | 上者首段前两段 | `16.24` |
| `built_patch` | str | `hash_updater_state.json` 的 `update_patch`（若无则 `host_slots.json` 的 `generated`） | 数据新鲜度的"依据" |
| `verdict` | enum | 推导 | `same` / `client_ahead` / `data_ahead` / `unknown` |

**规则**
- `client_patch == content_patch` → `same`，一切正常。
- `client_patch > content_patch` → `client_ahead`，说明数据源还没跟上（客户端已更新、镜像未更新），此时**不写任何东西**，只报告。
- `built_patch < client_patch` → 皮肤表与槽位池都可能是旧的 → 整体 `verdict = stale`。

**为什么需要三态**：此前的失败模式是把"客户端升级了"和"数据源没跟上"混为一谈，结果在镜像落后时用旧数据覆盖，反而把好数据弄坏。

---

## 2. `LanguageTable` — 一语言一张皮肤表

| 字段 | 类型 | 说明 |
|---|---|---|
| `locale_dir` | str | 目录名，实测 21 个：`ar cs default de el en es fr hu id it ja ko pl pt ro ru th tr vi zh` |
| `client_locale` | str | 对应客户端 locale（`zh` ↔ `zh_CN`、`default` 无对应） |
| `path` | Path | `%LOCALAPPDATA%\Rose\resources\<locale_dir>\skin_ids.json` |
| `entries` | dict[int,str] | 键 = `championId*1000+skinNumber` |
| `state` | enum | `current` / `stale` / `missing` / `unreachable` / `skipped` |
| `source_etag` | str? | 数据源的 ETag（条件请求用） |
| `added` / `changed` / `kept` | int | 本次重建的差集计数 |

**不变量**
- `entries` 里每个键必须是 1000 的整数倍或 `championId*1000+number`（`number ≥ 1`）；实测客户端表已满足。
- `state == stale` 且数据源不可达 → 保持原文件，不写空表。

---

## 3. `SkinEntry` — 数据源的一条皮肤

| 字段 | 类型 | 对应 `skins.json` 字段 |
|---|---|---|
| `id` | int | `id`（同时是 `skin_ids.json` 的键） |
| `name` | str | `name`（本地化接口给的是本地名，默认接口给英文名） |
| `is_base` | bool | `isBase` |
| `chroma_path` | str? | `chromaPath`（chroma 只能从这里取，`chromas.json` 实测 404） |
| `load_screen_path` | str? | `loadScreenPath` |
| `skin_lines` | list | `skinLines`（同一皮肤的多语言/多形态归属） |

---

## 4. `SlotPool` — 槽位池

| 字段 | 类型 | 说明 |
|---|---|---|
| `path` | Path | `_internal\injection\wadalign\host_slots.json`（唯一安装目录例外） |
| `entries` | list[str] | 实测 3,185 条路径 |
| `generated` | str | 文件内的 `generated` 字段 |
| `valid_ratio` | float | 用游戏 `Global.wad.client` 的路径哈希集合算命中率 |
| `verdict` | enum | `fine`（≥0.95）/ `thin`（0.50–0.95）/ `rebuild`（<0.50） |

**规则**
- 不按 `generated` 的日期判定（008 的教训：日期旧不等于失效）。
- `thin` 只报告、不重建；`rebuild` 才重建，且必须 `--allow-install-dir`。
- 重建失败或自检不过 → 恢复备份，`state = failed`，整体退 `NO_CAPABILITY`。

---

## 5. `Backup` — 备份批次

| 字段 | 类型 | 说明 |
|---|---|---|
| `batch` | str | `<YYYYMMDD-HHMMSS>` |
| `root` | Path | `%LOCALAPPDATA%\Rose\data-backup\<batch>\` |
| `files` | list[{rel, sha256, bytes}] | 每个被改文件一行 |
| `manifest` | Path | `<batch>\manifest.json` |

**不变量**
- 写前必须先完成 `manifest.json` 落盘并 flush，再动原文件；否则拒绝写入。
- 回滚目标 = 最近一个批次；回滚后逐文件比对 `sha256`，不一致即 `ROLLBACK_FAILED`。

---

## 6. `RunState` — 上次运行的残局

| 字段 | 类型 | 说明 |
|---|---|---|
| `last_run` | str? | `<batch>` |
| `last_completed` | bool | manifest 有 `completed_at` 才为真 |
| `residual` | enum | `none` / `interrupted`（有批次无 `completed_at`） |

**规则**：`interrupted` 时不自动回滚（可能已有其它修改），只报告并要求显式 `rollback`。

---

## 7. `DataReport` — 一份报告

| 字段 | 类型 | 说明 |
|---|---|---|
| `schema` | str | `rose-data/1` |
| `command` | str | `status` / `refresh` / `slots` / `rollback` |
| `ran_at` | str | ISO 8601 |
| `patch` | PatchState | 补丁三态 |
| `tables` | list[LanguageTable] | 21 条 |
| `pool` | SlotPool | 槽位池 |
| `items` | list[Item] | 逐项结果（见下） |
| `manual` | list[str] | 必须人做的事 |
| `blocked` | list[str] | 卡住的原因 + 重试命令 |

`Item` = `{name, state, detail, retry, before, after}`——`failed`/`refused` 必须同时有 `detail` 与 `retry`，否则构造时抛错（008 已验证这套约束能让报告不发空话）。

---

## 状态机（每项数据）

```
                 ┌──────────── ┐
   current ──(补丁变了)──► stale ──(刷新成功)──► current
      │                     │
      │                     └──(数据源不可达)──► unreachable  (保持原文件)
      │                     └──(无权限/磁盘紧)──► refused      (带 retry)
      └──(文件缺失)──────────► missing ──(重建成功)──► current
```

整体 `verdict`：
- 全部 `current` → `clean`（退出码 0）
- 有 `stale`/`missing` 且可修 → `needs-refresh`（退出码 4）
- 有 `unreachable`/`refused`/`failed` → `blocked`（退出码 6/7/5，按最先出现的严重度）
