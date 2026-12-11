# Contract: `rose-update` 命令行

五条子命令。除 `refresh` 外全部只读。任何一条都不得要求管理员（只读诊断不需要提权，宪法 IV）。

## `rose-update status`

```
rose-update status [--game DIR] [--data DIR] [--json]
```

- 输出：补丁号、客户端路径、客户端语言、该英雄目录的语言 wad 名单、每项 `DataSource` 的 `state`、`DirtyState.verdict`、磁盘余量。
- 退出码：`0` 全部 `current`；`3` 存在 `stale`/`missing`；`4` 网络 `unreachable`；`5` 脏状态为 `orphaned`。
- 日志（可被探针断言）：
  - `update: patch=16.24 client=… locale=zh_CN locale_wads=2`
  - `update: slot_pool count=3185 valid=…% verdict=fine`
  - `update: dirty=clean pack=absent`
  - `update: free=…GB (need 0.30GB to rebuild slots)`
- 必须打印一行 `update: manual=none` 或 `update: manual=rebuild-slots,version-check`（FR-017）。

## `rose-update check`

```
rose-update check --package PATH [--game DIR] [--json]
```

- 行为：调 `wadalign.build_patch([package], final_dir, map_id)` **只构建计划**；记录游戏目录下所有被触及 wad 的 `size` + `mtime` 前后值。
- 输出：`SelfCheckReport`。
- 退出码：`0` ok；`6` 构建失败；`7` 写出去了（`wrote_game=true`，视为严重失败）；`8` 游戏在运行（拒绝执行）。
- 日志：
  - `check: package=… bytes=585609`
  - `check: plan wads=5 slots=6 patch_bytes=866775 build_ms=1269`
  - `check: wrote_game=false game_unchanged=true`
  - 游戏在跑时：`check: refused, the game is running (pid …)`

## `rose-update refresh`

```
rose-update refresh [--only KEY[,KEY]] [--rebuild-slots] [--force] [--json]
```

- `KEY` ∈ `slots|index|plans|names|catalog`。
- 行为：逐项条件请求/重建；每项独立 try，失败写 `detail` 继续下一项。
- `--rebuild-slots`：下载 `hashes.game.txt.{0..8}` 到临时目录 → 合并 → 调上游 `scripts/build_host_slots.py --hashes … --game …` → 校验产物（`slots` 非空、`valid_ratio` 计算）→ 原子替换 `host_slots.json` → 删除临时哈希表。
- 退出码：`0` 全部成功；`3` 部分失败（有 `state∈{stale,missing}`）；`4` 网络不可达导致未执行；`9` 磁盘不足。
- 幂等契约：相同补丁 + 相同指纹的第二次运行，**不得写入任何文件**（`--force` 除外），`elapsed_ms` 应为首次的 20% 以内（SC-002）。
- 日志：
  - `refresh: slots unchanged (ETag matched)`
  - `refresh: slots rebuilt count=3185 valid=97.2% (…ms)`
  - `refresh: names key=names-16.24.json state=missing`
  - `refresh: refused, free=0.08GB need=0.30GB`
  - `refresh: hashes downloaded 9 parts 233920134 B in tmp, removed after use`

## `rose-update version-check`

```
rose-update version-check [--expect 1.6.3] [--json]
```

- 三个来源：`installed_version`（`config.ini`）、手册标题、安装包名/`VersionInfoVersion`。
- `Rose.exe` 版本资源为空 → 输出 `version: source=exe skipped (no version resource)`，**不计失败**（R5）。
- 退出码：`0` 一致；`3` 不一致（列出哪个来源不同）。

## `rose-update vendor-diff`

```
rose-update vendor-diff --remote URL [--from REF] [--to REF] [--json]
```

- 行为：`git fetch`（**必须显式 `-c http.proxy= -c https.proxy=`**，本机 git config 存着已死的 `127.0.0.1:7897`）→ 统计提交数、文件数、`touched_vendored`、`removed_deps`。
- 判定 vendored 白名单：`injection/wadalign/**`、`scripts/build_host_slots.py`、`injection/wadalign/**/test_*.py`。其余只报告，不正确。
- `removed_deps` 判定：把白名单服务过的 import（如 `from injection.wadalign.mods import …`、`hash_updater`、`loadingname`）在目标 ref 上逐个查存在性。
- 退出码：`0` 无被删依赖；`3` 有被删依赖（必须人工决定）。
- 日志：`vendor: 27 commits, 212 files, vendored=14 paths`, `vendor: removed=injection/loadingname` (若有)。

## 全局契约

- 所有子命令支持 `--json`，输出即为 `data-model.md` 里的对象，stdout 只有一份 JSON。
- 所有时间戳 ISO 8601 带时区；所有字节数带单位或纯整数（JSON 用整数）。
- 不写游戏目录的命令（`status`/`version-check`/`vendor-diff`）在游戏运行时也允许；`check`/`refresh` 在游戏运行时拒绝并说明 pid。
- 任何异常都必须落一行 `update: failed <step> (<exception type>: <message>)` 并给退出码，禁止静默返回空。
