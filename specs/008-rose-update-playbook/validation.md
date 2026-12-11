# Validation — 008 Rose 更新手册

记录实测，不记录意图。每条都写清"在什么机器上、用什么命令、看到了什么数"。

---

## 2026-12-12 — `status` 与 `check` 第一次跑通（只读）

**机器**：本机，游戏补丁 **16.24**（客户端 `16.24.847.876`），安装的是作者官方 **1.6.3**
（`D:\cslol\Rose\Rose.exe` 7,883,384 B），`_internal` 里没有 `rose-cslol`。

### `status`

```
update: patch=16.24 client=16.24.847.876 locale=zh_CN locale_wads=2
update: slot_pool=fine count=3185 valid=1.000 generated=2026-12-09
update: dirty=clean skins=0 detail=no applied record
update: free_gb=58.24 game=not running
update: manual=none
```

- 槽位池从 `_internal\injection\wadalign\host_slots.json` 读（240,466 B，3,185 条），**3,185/3,185 仍存在于 `Global.wad.client` 的 TOC** ⇒ `fine`。生成日期 12-09 早于当前补丁，但判定按"还在不在"而不是日期（research R2）。
- 语言 `zh_CN` 来自命令行；`config.ini` 里没有 `locale` 键，所以**没有**从"目录里有两个语言 wad"去猜（D7）。不传 `--locale` 时输出 `locale=unconfigured` 并把这一项列进 `manual_todo`。
- `dirty=clean`：没有 `wadalign\applied.json`。

### `check`（真实包，内存构建，不写盘）

| 包 | wad | 槽位 | 补丁字节 | 耗时 |
|---|---|---|---|---|
| `222999.fantome`（11,293,750 B，真实模型包） | 5 | 7 | 233,491 | 843–1,065 ms |
| `266033.fantome`（21,493 B，仓库新桩包） | 2 | 2 | 104,065 | 236 ms |

```
check: wads=5 slots=7 patch_bytes=233491 build_ms=843
check: wrote_game=false game_unchanged=true
```

- "没写盘"不是命令自己说的：探针对 `DATA\FINAL` 下 **33 个 `*.wad.client`** 逐个数 `size` 与 `mtime`，构建前后完全一致（`probe-update-check.ps1` 的 `not one game wad changed on disk`）。
- 构建器自己报了两条会丢弃的内容，我们如实透传：`left out …Jinx_Skin60_VO_audio.wpk (11,256,008 B): no slot holds it` —— 台词 wpk 太大，槽放不下，这正是 007 里"台词要单独处理"的同一个物理限制。

### `refresh`

```
refresh: step=catalog state=current detail=not modified      # 304 视作"没变过"
refresh: step=index state=refreshed detail=576 cached table(s) dropped
refresh: step=plans state=skipped detail=0 stale plan(s) dropped
refresh: step=names state=skipped detail=no name cache
```

第二次运行：`index 0 dropped`、其余同 ⇒ 幂等（数据目录文件数与总字节不变）。

### `version-check`（`--expect 1.6.3`）

```
version: site=config.ini value=1.6.3 state=match
version: site=manual title value=unknown state=skipped
version: site=installer value=unknown state=skipped
version: site=Rose.exe value=unknown state=skipped
```

`Rose.exe` 没有版本资源（PyInstaller 未写），所以它永远是 `skipped` 并写明原因——不是"通过"（research R5）。

### `vendor-diff`

```
vendor: 38 commits, 219 files, vendored=14 paths
vendor: base=3b86d84 ref=uptmp/main updated=14 outside_whitelist=0
vendor: removed docs/ltf-vrf-host-verification.md
vendor: removed injection/baseskin/__init__.py … audio.py / bnk.py / library.py / mesh.py
vendor: removed utils/download/hashes_downloader.py
vendor: removed utils/system/windows_account.py
```

上游从 27 个提交长到 38 个；白名单外 `0` 处改动；被删的正是我们**不能跟**的几个
（`baseskin`、`hashes_downloader`、`windows_account`）。fetch 用 `-c http.proxy= -c https.proxy=`，本机 git config 里那条死掉的 `127.0.0.1:7897` 才不会再挡路。

### 探针

```
ok   probe-update-status.ps1
ok   probe-update-check.ps1
probes: 4 passed, 0 failed, 23 skipped
```

**23 个 skip 是环境事实，不是懒惰**：那些探针测的是我们的构建（C# 桥、皮肤库、注入器），
而本机现在装的是作者官方 1.6.3——`_internal\rose-cslol\champions.json` 根本不存在。
所以 `run-all.ps1` 在这种情况下**跳过**它们并打印原因（`our build is not installed here`）：
假绿不行，假红也不行（research R8）。

---

## 已知缺口（本轮未做）

- `refresh --rebuild-slots` 已实现但**未实测**：需要 `--slots-script` 指向上游 `scripts/build_host_slots.py`，下载九分片 233 MB 并跑全量扫描。留到第一次真的要重建时验证。
- `check` 的"游戏在跑则拒绝"路径本轮**没有触发过**，因为验证时游戏没开；探针在这种情况下会自己说明 `refusal path untested`，而不是假装通过。
- `bearer`：`venv312` 原本缺 numpy（`xxh3_align.py` 硬依赖），已把 2.5.5 装进它的 `site-packages`；这不是产品依赖，只是自检工具的运行前提。
