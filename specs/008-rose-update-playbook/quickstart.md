# Quickstart: 008 Rose 更新手册

两条真实路径，照抄即可。前提：游戏没在跑（`check`/`refresh` 会拒绝）。

## A. 游戏打完补丁（16.24 → 新的）

```powershell
cd D:\cslol\_repo\Rose

# 1) 看现状：补丁号、每项数据归属、脏状态、磁盘
& 'D:\cslol\_build\venv312\Scripts\python.exe' -X utf8 -m tools.rose_update status

# 2) 只读自检：用你已下载的一个包构建一次补丁计划（不写游戏）
& 'D:\cslol\_build\venv312\Scripts\python.exe' -X utf8 -m tools.rose_update check `
    --package "$env:LOCALAPPDATA\Rose\skins\266\266033\266033.fantome"

# 3) 只有 status 说 stale 时才刷新
& 'D:\cslol\_build\venv312\Scripts\python.exe' -X utf8 -m tools.rose_update refresh --only index,plans,names

# 4) 槽位池只在 verdict=thin|rebuild 时才重建（要网络 + 约 300 MB 临时空间 + 全量扫描）
& 'D:\cslol\_build\venv312\Scripts\python.exe' -X utf8 -m tools.rose_update refresh --rebuild-slots
```

看到这三行就算成功：

```
check: plan wads=5 slots=6 patch_bytes=866775 build_ms=1269
check: wrote_game=false game_unchanged=true
update: manual=none
```

然后进一局人机，确认：皮肤、技能音效、台词、加载画面名字。

**脏状态为 `orphaned` 时不要继续**：说明游戏文件里还留着上一局的补丁且记录已对不上。先还原（`originals.pack` → 反序写回），再重跑 `status`。

## B. 上游发版（1.6.3 → 新的）

```powershell
cd D:\cslol\_repo\Rose

# 1) 上游改了什么、有没有删掉我们依赖的东西
& 'D:\cslol\_build\venv312\Scripts\python.exe' -X utf8 -m tools.rose_update vendor-diff `
    --remote https://github.com/Alban1911/Rose.git

# 2) 只替换白名单里的 vendored 路径（injection/wadalign/**、scripts/build_host_slots.py）
#    removed_deps 非空 → 先停下来人工决定，不要连锁删除

# 3) 改版本号（两处 + 安装包）
#    - %LOCALAPPDATA%\Rose\config.ini 的 installed_version 由安装器写，不需手改
#    - cslol-bridge\docs\使用与更新手册.md 标题
#    - 打完包检查 exe 文件名与 VersionInfoVersion

# 4) 校验一致
& 'D:\cslol\_build\venv312\Scripts\python.exe' -X utf8 -m tools.rose_update version-check --expect 1.6.4

# 5) 回归
powershell -NoProfile -ExecutionPolicy Bypass -File .\tests\bugs\run-all.ps1
```

任一探针失败即视为升级未完成；`git tag` 不推进。

## 回退

```powershell
git -C D:\cslol\_repo\Rose reset --hard <rollback_tag>
# 并删除本次产生的未跟踪构建产物（dist/、_pack/、_internal/ 里的新旧 exe）
```

## 已知坑（别重新踩）

| 现象 | 原因 | 处理 |
|---|---|---|
| `git fetch` 报 `127.0.0.1:7897` 连不上 | git config 里存着已死的代理 | 命令里显式 `-c http.proxy= -c https.proxy=` |
| `raw.githubusercontent.com` 解析成 `0.0.0.0` | 主网卡 DNS 指 127.0.0.1，代理没起 | 开代理；`status` 会报 `unreachable` 而不是"已最新" |
| 台词变英文 | 本机 `en_US` 与 `zh_CN` 语言 wad 并存，上游按"只有一个"推断语言 | `status` 会打出 `locale_wads=2`；要改的是上游 `build.py:1236` 的判定 |
| 换肤不生效且日志无报错 | 槽位池太旧，可借槽不够 | `refresh --rebuild-slots` |
| 探针"绿"但其实没测到 | 缓存命中让失败没发生（006 的教训） | 探针必须先删缓存再断言 |
