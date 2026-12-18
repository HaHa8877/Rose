# -*- coding: utf-8 -*-
"""命令行（T010/T011/T013/T018/T023/T024/T025/T026）。

五个子命令：`status` / `refresh` / `slots` / `rollback` / `report`。
退出码见 `contracts/cli.md`，全部可复现。

写法上的两条规矩（008 踩出来的）：
1. 全局开关（`--json` / `--rose-home` / `--data-home` / `--game`）既挂在顶层 parser 上，
   也挂在每个子命令上——否则 `status --json` 会报 `unrecognized arguments`。
2. 任何"这一项做不了"的分支都要 `refuse`/`failed` 一行，带 reason 与 retry，
   不许安静地跳过（宪法 I）。
"""

from __future__ import annotations

import argparse
import json
import os
import subprocess
import sys
import time
from pathlib import Path
from typing import Dict, List, Optional
from concurrent.futures import ThreadPoolExecutor

from . import backup as backup_mod
from . import logs
from . import patch as patch_mod
from . import paths as paths_mod
from . import report as report_mod
from . import skins as skins_mod
from . import slots as slots_mod
from . import sources as sources_mod
from . import state as state_mod

OK = 0
MISMATCH = 3
STALE = 4
DIRTY = 5
SOURCE_FAILED = 6
NO_CAPABILITY = 7
GAME_RUNNING = 8
NO_DISK = 9
ROLLBACK_FAILED = 10

MARKS_NAME = "data-state.json"


# ---------------------------------------------------------------- 小工具

def _marks_path(ctx) -> Path:
    return ctx.state_dir / MARKS_NAME


def _load_marks(ctx) -> dict:
    path = _marks_path(ctx)
    if not path.exists():
        return {}
    try:
        data = json.loads(path.read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return {}
    return data if isinstance(data, dict) else {}


def _save_marks(ctx, marks: dict) -> None:
    path = _marks_path(ctx)
    try:
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(json.dumps(marks, ensure_ascii=False, indent=2), encoding="utf-8")
    except OSError:
        pass


def _dir_for(locale: Optional[str]) -> Optional[str]:
    """`zh_CN` / `zh` / `ZH_CN` 都能接受。"""
    if not locale:
        return None
    raw = locale.strip()
    if raw in paths_mod.LOCALE_DIRS:
        return raw
    return paths_mod.dir_for_client_locale(raw)


def _client_locale(ctx, explicit: Optional[str]) -> "tuple[Optional[str], str]":
    """返回 (locale, 来源)。命令行 > config.ini > 系统 UI 语言。

    绝不从"`Localized` 下有几个语言 wad"推断——实测同时存在 `Global.en_US`
    与 `Global.zh_CN`，数出来只会猜错（research R6 的同源问题）。
    """
    if explicit:
        if explicit in paths_mod.LOCALE_DIRS:
            return paths_mod.client_locale_for(explicit), "argument"
        return explicit, "argument"
    configured = ctx.configured_locale()
    if configured:
        return configured, "config.ini"
    system = paths_mod.system_locale()
    if system:
        return system, "system-ui"
    return None, "unknown"


def _ctx(args) -> "paths_mod.Ctx":
    return paths_mod.resolve(
        game=getattr(args, "game", None),
        data=getattr(args, "data_home", None),
        rose_home=getattr(args, "rose_home", None),
    )


def _gate(ctx, report: dict, prefix: str, what: str,
          need_game_closed: bool = False, check_residual: bool = False,
          check_upgrade: bool = False,
          allow_running: bool = False, ignore_residual: bool = False) -> Optional[int]:
    """四道闸门：客户端正在升级、游戏在跑、上次没写完、磁盘不够。

    升级排在第一位：客户端正在重写 `DATA\\FINAL` 的 wad 时，其它检查的结论都
    不可信，而此时写进去的东西可能立刻被它覆盖。

    凡是会写盘的命令都要求游戏先退出：Rose 在游戏跑着时正读这些表与池，写到
    一半被杀就留下坏 JSON，读的一侧拿到的就是半个文件（FR-015）。越过要显式
    `--allow-running`，且日志记下"是越过去的"。

    上一次批次没写完整时，新的写入会覆盖掉"回滚到那一批"的唯一入口，所以先要求
    `rollback`（`--ignore-residual` 才能越过）。回滚自己不检查这一条——它就是解药。
    """
    if check_upgrade and not allow_running:
        busy = state_mod.upgrading(ctx.final_dir)
        if busy:
            logs.refuse(prefix, what,
                        "the client looks like it is being updated (%s)" % busy,
                        "wait for the patch to finish, then run the same command again"
                        " (or add --allow-running)")
            report_mod.item(report, "client update", "refused",
                            detail=busy,
                            retry="wait for the patch to finish")
            return DIRTY

    if need_game_closed:
        running = state_mod.game_running()
        if running and not allow_running:
            logs.refuse(prefix, what, "the game is running (%s)" % running,
                        "close Rose and the client, then run the same command again"
                        " (or add --allow-running)")
            report_mod.item(report, "game", "refused",
                            detail="%s is running" % running,
                            retry="close Rose and the client, then run the same command again")
            return GAME_RUNNING
        if running and allow_running:
            logs.log(prefix, "the game is running (%s); writing anyway because"
                             " --allow-running was given" % running)

    if check_residual:
        run_state = state_mod.residual(ctx.backup_root)
        if run_state.residual == "interrupted":
            if ignore_residual:
                logs.log(prefix, "ignoring the unfinished batch %s because"
                                 " --ignore-residual was given" % run_state.last_run)
            else:
                logs.refuse(prefix, what,
                            "batch %s was never completed" % run_state.last_run,
                            "run rollback first, then repeat this command"
                            " (or add --ignore-residual)")
                report_mod.item(report, "last run", "refused",
                                detail="batch %s was never completed, so writing now would"
                                       " bury the only way back" % run_state.last_run,
                                retry="rollback")
                report["blocked"].append({
                    "name": "last run", "state": "refused",
                    "detail": "batch %s was never completed" % run_state.last_run,
                    "retry": "rollback"})
                return DIRTY

    free = state_mod.free_bytes(ctx.data_home)
    if free < state_mod.DISK_THRESHOLD_GB * (1 << 30):
        logs.refuse(prefix, what, "only %.2f GB free" % (free / float(1 << 30)),
                    "free some space on the drive that holds %s" % ctx.data_home)
        report_mod.item(report, "disk", "refused",
                        detail="only %.2f GB free" % (free / float(1 << 30)),
                        retry="free some space on the drive that holds %s" % ctx.data_home)
        return NO_DISK
    return None


def _emit(report: dict, args) -> None:
    if getattr(args, "json", False):
        print(report_mod.to_json(report), flush=True)
    if getattr(args, "save", False):
        json_path, md_path = report_mod.save(report, _ctx(args).logs_dir)
        logs.note("report: %s" % md_path)
        logs.note("report: %s" % json_path)


# ---------------------------------------------------------------- status

def cmd_status(args) -> int:
    ctx = _ctx(args)
    report = report_mod.new("status")

    locale, locale_source = _client_locale(ctx, getattr(args, "locale", None))
    dir_name = _dir_for(locale) if locale else None

    content = sources_mod.content_version(ctx)
    ps = patch_mod.detect(ctx, content)
    report["patch"] = ps.as_dict()

    logs.log("data", logs.kv(patch=ps.client_patch or "unknown",
                             content=ps.content_patch or "unknown",
                             built=ps.built_patch or "unknown",
                             verdict=ps.verdict))
    logs.log("data", logs.kv(client=ps.client_version or "unknown",
                             locale=locale or "unconfigured",
                             dir=dir_name or "unknown",
                             locale_source=locale_source))

    if ps.verdict == "client_ahead":
        logs.log("data", "note, the data source is behind the client; nothing will be written")
    elif ps.verdict == "data_ahead":
        logs.log("data", "note, the data source is ahead of the client; run the client updater first")
    elif ps.verdict == "unknown":
        logs.log("data", "note, the patch number could not be read on one side")

    # ---- 皮肤表 ----
    marks = _load_marks(ctx)
    versions = marks.get("table_versions", {})
    tables: List[dict] = []
    fresh = stale = missing = 0
    for candidate in paths_mod.LOCALE_DIRS:
        recorded = versions.get(candidate, marks.get("content_version"))
        path = ctx.skin_table(candidate)
        local = skins_mod.load_local(path)
        if not path.exists() or not local:
            table_state = "missing"
            missing += 1
        elif recorded and ps.content_version and recorded != ps.content_version:
            table_state = "stale"
            stale += 1
        else:
            table_state = "current"
            fresh += 1
        tables.append({"locale": candidate, "entries": len(local), "state": table_state})
    report["tables"] = tables
    logs.log("data", logs.kv(tables=len(paths_mod.LOCALE_DIRS), fresh=fresh,
                             stale=stale, missing=missing))

    if stale or missing:
        report_mod.item(report, "skin tables", "stale",
                        detail="%d stale, %d missing" % (stale, missing),
                        retry="rose_data refresh")
        report_mod.manual(report, "皮肤表有 %d 张过期、%d 张缺失，跑 `refresh` 重建。"
                          % (stale, missing))

    # ---- 槽位池 ----
    pool = slots_mod.detect(ctx)
    report["pool"] = pool.as_dict()
    logs.log("data", logs.kv(pool=pool.verdict, count=len(pool.entries),
                             valid=("%.3f" % pool.valid_ratio) if pool.valid_ratio >= 0 else "unknown",
                             generated=pool.generated or "unknown"))
    if pool.verdict == "rebuild":
        report_mod.item(report, "slot pool", "stale",
                        detail="only %.1f%% of its paths exist in Global.wad.client"
                               % (pool.valid_ratio * 100),
                        retry="rose_data slots --rebuild --allow-install-dir")
        report_mod.manual(report, "槽位池只剩 %.0f%% 有效，需要重建（约 2 分钟）。"
                          % (pool.valid_ratio * 100))
    elif pool.verdict == "thin":
        report_mod.item(report, "slot pool", "stale",
                        detail="only %.1f%% of its paths still exist"
                               % (pool.valid_ratio * 100),
                        retry="rose_data slots --rebuild --allow-install-dir")
    elif pool.verdict == "unknown":
        report_mod.item(report, "slot pool", "skipped",
                        detail="could not read %s" % ctx.global_wad,
                        retry="check --game points at the real client")
    else:
        report_mod.item(report, "slot pool", "ok", detail="%d paths all present"
                        % len(pool.entries))

    # ---- 磁盘 / 残局 / 游戏 ----
    free = state_mod.free_bytes(ctx.data_home)
    running = state_mod.game_running()
    run_state = state_mod.residual(ctx.backup_root)
    logs.log("data", logs.kv(disk=("%.2f GB free" % (free / float(1 << 30))),
                             game=("running (%s)" % running) if running else "not running"))
    if run_state.residual == "interrupted":
        logs.log("data", "dirty=interrupted batch=%s (run rollback to restore)" % run_state.last_run)
        report_mod.item(report, "last run", "stopped",
                        detail="batch %s was never completed" % run_state.last_run,
                        retry="rose_data rollback")
        report_mod.manual(report, "上次运行没写完（批次 %s），可以 `rollback` 还原。"
                          % run_state.last_run)
    else:
        logs.log("data", "dirty=clean")
    report_mod.item(report, "disk", "ok", detail="%.2f GB free" % (free / float(1 << 30)))

    if locale is None:
        candidates = ", ".join(paths_mod.LOCALE_DIRS)
        report_mod.manual(report, "没读到客户端语言（候选 %s）：加 --locale zh_CN 重跑。" % candidates)
        logs.log("data", "note, the client locale is unknown (candidates: %s)" % candidates)

    _emit(report, args)

    if run_state.residual == "interrupted":
        return DIRTY
    if content is None:
        return SOURCE_FAILED
    if ps.verdict == "client_ahead":
        return MISMATCH
    if stale or missing:
        return STALE
    if pool.verdict in ("rebuild", "thin"):
        return STALE
    return OK


# ---------------------------------------------------------------- refresh

def cmd_refresh(args) -> int:
    ctx = _ctx(args)
    report = report_mod.new("refresh")

    gate = _gate(ctx, report, "refresh", "rebuild the skin tables",
                 need_game_closed=True, check_residual=True, check_upgrade=True,
                 allow_running=bool(getattr(args, "allow_running", False)),
                 ignore_residual=bool(getattr(args, "ignore_residual", False)))
    if gate is not None:
        _emit(report, args)
        return gate

    wanted: List[str] = []
    if getattr(args, "all_locales", False):
        wanted = list(paths_mod.LOCALE_DIRS)
    else:
        locale, _source = _client_locale(ctx, getattr(args, "locale", None))
        dir_name = _dir_for(locale) if locale else None
        if not dir_name:
            candidates = ", ".join(paths_mod.LOCALE_DIRS)
            logs.refuse("refresh", "skin tables",
                        "the client locale is unknown",
                        "refresh --locale zh_CN  (candidates: %s)" % candidates)
            report_mod.item(report, "skin tables", "refused",
                            detail="the client locale is unknown",
                            retry="refresh --locale zh_CN")
            _emit(report, args)
            return NO_CAPABILITY
        wanted = [dir_name]

    etags = sources_mod._load_state(ctx)
    marks = _load_marks(ctx)
    fingerprints = marks.get("table_sha256", {})
    # Edge Case 4：源比客户端新时，新增的 id 客户端还不认识，要单独说出来。
    ps = patch_mod.detect(ctx, sources_mod.content_version(ctx))
    dry = bool(getattr(args, "dry_run", False))
    batch = None
    planned = []
    skipped = failed = 0

    def _one(dir_name: str):
        """只读地取一个语言：探测源、拉取、与本地比差。

        网络是这段里最贵的部分（21 个语言串着跑要一分钟），所以调用方并发跑它。
        这里不写任何文件：写盘留给主线程按顺序做，备份也只有一条批次。
        """
        source = sources_mod.probe_skins(ctx, dir_name, etags)
        local_path = ctx.skin_table(dir_name)
        if (source.state == "current" and not getattr(args, "force", False)
                and local_path.is_file() and fingerprints.get(dir_name) == backup_mod.sha256_of(local_path)):
            return (dir_name, "current", source, None, None)
        if source.state in ("missing", "unreachable"):
            return (dir_name, source.state, source, None, None)
        started = time.time()
        parsed, used, error = skins_mod.source_for(ctx, dir_name)
        if parsed is None:
            return (dir_name, "fetch_failed", source, None, error)
        local = skins_mod.load_local(local_path)
        if local_path.is_file() and not local:
            try:
                if json.loads(local_path.read_text("utf-8")) != {}:
                    raise ValueError("not a name table")
            except (OSError, ValueError) as exc:
                return (dir_name, "fetch_failed", source, None, f"invalid local table {local_path}: {exc}")
        table = skins_mod.diff(local, parsed, dir_name)
        table.source_locale = used
        return (dir_name, "ok", source, table, int((time.time() - started) * 1000))

    workers = min(8, max(1, len(wanted)))
    if workers > 1:
        with ThreadPoolExecutor(max_workers=workers) as pool:
            results = list(pool.map(_one, wanted))
    else:
        results = [_one(name) for name in wanted]

    for dir_name, kind, source, table, extra in results:
        if kind == "current":
            logs.log("refresh", "%s source=%s (%s)"
                     % (dir_name, source.state, source.detail or "not modified"))
            skipped += 1
            continue
        if kind in ("missing", "unreachable"):
            logs.refuse("refresh", "locale %s" % dir_name,
                        "the source answered %s (%s)" % (source.state, source.detail),
                        "check your connection and run refresh again")
            report_mod.item(report, "skin table %s" % dir_name, source.state,
                            detail=source.detail or source.state,
                            retry="refresh --locale %s" % dir_name)
            failed += 1
            continue
        if kind == "fetch_failed":
            logs.refuse("refresh", "locale %s" % dir_name, extra,
                        "check your connection and run refresh again")
            report_mod.item(report, "skin table %s" % dir_name, "unreachable",
                            detail=extra, retry="refresh --locale %s" % dir_name)
            failed += 1
            continue

        logs.log("refresh", "%s added=%d changed=%d kept=%d in %d ms"
                 % (dir_name, table.added, table.changed, table.kept, extra))
        if table.dropped_in_source:
            logs.log("refresh", "%s keeps %d entry(ies) the source does not have"
                     % (dir_name, len(table.dropped_in_source)))
        newer = skins_mod.mark_newer(table, ps.content_patch, ps.client_patch)
        if newer:
            logs.log("refresh", "%s %d added entrie(s) are newer than the client"
                                " (%s > %s); it will ignore them until it updates"
                     % (dir_name, len(newer), ps.content_patch, ps.client_patch))
            report_mod.item(report, "skin table %s" % dir_name, "stale",
                            detail="%d entrie(s) come from patch %s, the client is on %s"
                                   % (len(newer), ps.content_patch, ps.client_patch),
                            retry="let the client update first, then refresh again")
            report_mod.manual(report, "%s 里有 %d 条来自补丁 %s，客户端还是 %s；"
                                      "先让客户端更新，否则这些名字显示不出来。"
                              % (dir_name, len(newer), ps.content_patch, ps.client_patch))

        if dry:
            if table.needs_write:
                logs.log("refresh", "%s would add %d and change %d, keeping %d"
                         % (dir_name, table.added, table.changed, table.kept))
                report_mod.item(report, "skin table %s" % dir_name, "skipped",
                                detail="dry run, would add %d and change %d"
                                       % (table.added, table.changed))
            else:
                logs.log("refresh", "%s already up to date (%d entries)" % (dir_name, table.total))
                report_mod.item(report, "skin table %s" % dir_name, "current")
            continue

        if not table.needs_write and ctx.skin_table(dir_name).exists():
            logs.log("refresh", "%s already up to date" % dir_name)
            report_mod.item(report, "skin table %s" % dir_name, "current")
            continue
        planned.append(table)

    if planned and not dry:
        # Downloading can take long enough for Rose or a client update to start.
        gate = _gate(ctx, report, "refresh", "write the skin tables",
                     need_game_closed=True, check_residual=True, check_upgrade=True,
                     allow_running=args.allow_running, ignore_residual=args.ignore_residual)
        if gate is not None:
            _emit(report, args)
            return gate
        if batch is None:
            batch = backup_mod.begin(ctx.backup_root)
        try:
            for table in planned:
                batch.add(ctx.skin_table(table.locale_dir))
            batch.commit()
        except OSError as exc:
            logs.refuse("refresh", "skin tables",
                        "the backup could not be written (%s)" % exc,
                        "free some space, then run refresh again")
            report_mod.item(report, "backup", "refused",
                            detail="the backup could not be written (%s)" % exc,
                            retry="free some space, then run refresh again")
            _emit(report, args)
            return DIRTY

        write_failed = False
        written = 0
        total_bytes = 0
        for table in planned:
            path = ctx.skin_table(table.locale_dir)
            text = skins_mod.serialise(table.table)
            try:
                backup_mod.replace_checked(path, text.encode("utf-8"))
            except OSError as exc:
                failed += 1
                write_failed = True
                logs.refuse("refresh", "locale %s" % table.locale_dir,
                            "could not write %s (%s)" % (path, exc),
                            "check that the file is not open, then run refresh again")
                report_mod.item(report, "skin table %s" % table.locale_dir, "failed",
                                detail=str(exc), retry="refresh --locale %s" % table.locale_dir)
                continue
            written += 1
            total_bytes += len(text.encode("utf-8"))
            logs.log("refresh", "%s wrote %d entrie(s) %d B"
                     % (table.locale_dir, table.total, len(text.encode("utf-8"))))
            report_mod.item(report, "skin table %s" % table.locale_dir, "current",
                            before="%d entries" % (table.total - table.added - table.changed),
                            after="%d entries" % table.total,
                            detail="%s, %d B, backup=%s"
                                   % (path.name, len(text.encode("utf-8")), batch.batch))
        if not write_failed:
            batch.complete()
        logs.log("refresh", "wrote %d file(s) %d B, backup=%s"
                 % (written, total_bytes, batch.batch))

    if not dry and not failed:
        versions = marks.setdefault("table_versions", {})
        for name in wanted:
            fingerprints[name] = backup_mod.sha256_of(ctx.skin_table(name))
            if ps.content_version:
                versions[name] = ps.content_version
        marks["table_sha256"] = fingerprints
        marks["schema"] = "rose-tables/2"
        if marks != _load_marks(ctx):
            _save_marks(ctx, marks)
        if etags != sources_mod._load_state(ctx):
            sources_mod.save_state(ctx, etags)

    logs.log("refresh", "%d skipped, %d failed" % (skipped, failed))
    _emit(report, args)
    if failed:
        return SOURCE_FAILED
    return OK


# ---------------------------------------------------------------- slots

def cmd_slots(args) -> int:
    ctx = _ctx(args)
    report = report_mod.new("slots")
    pool = slots_mod.detect(ctx)
    report["pool"] = pool.as_dict()
    logs.log("slots", logs.kv(pool=pool.verdict, count=len(pool.entries),
                              valid=("%.3f" % pool.valid_ratio) if pool.valid_ratio >= 0 else "unknown"))

    if not getattr(args, "rebuild", False):
        if pool.verdict == "fine":
            logs.log("slots", "pool is fine (no rebuild needed)")
            report_mod.item(report, "slot pool", "ok")
            _emit(report, args)
            return OK
        report_mod.item(report, "slot pool", "stale", detail=pool.verdict,
                        retry="slots --rebuild --allow-install-dir")
        _emit(report, args)
        return STALE if pool.verdict in ("thin", "rebuild") else OK

    if not getattr(args, "allow_install_dir", False):
        logs.refuse("slots", "slot pool",
                    "this writes inside the Rose installation",
                    "slots --rebuild --allow-install-dir")
        report_mod.item(report, "slot pool", "refused",
                        detail="this writes inside the Rose installation",
                        retry="slots --rebuild --allow-install-dir")
        _emit(report, args)
        return DIRTY

    gate = _gate(ctx, report, "slots", "rebuild the slot pool", need_game_closed=True,
                 check_upgrade=True,
                 check_residual=True,
                 allow_running=bool(getattr(args, "allow_running", False)),
                 ignore_residual=bool(getattr(args, "ignore_residual", False)))
    if gate is not None:
        _emit(report, args)
        return gate

    generator = ctx.repo_root / "scripts" / "build_host_slots.py"
    if not generator.exists():
        logs.refuse("slots", "slot pool",
                    "the upstream generator is missing (%s)" % generator,
                    "run vendor-diff to bring scripts/build_host_slots.py in")
        report_mod.item(report, "slot pool", "failed",
                        detail="generator missing: %s" % generator,
                        retry="rose_update vendor-diff --apply")
        _emit(report, args)
        return NO_CAPABILITY

    hashes_dir = ctx.state_dir / "hashes-tmp"
    try:
        merged = _download_hashes(ctx, hashes_dir, report)
    except Exception as exc:
        logs.refuse("slots", "path hashes",
                    "the nine parts could not be fetched (%s)" % exc,
                    "check your connection, then run slots --rebuild again")
        report_mod.item(report, "path hashes", "unreachable",
                        detail=str(exc), retry="slots --rebuild --allow-install-dir")
        _emit(report, args)
        return SOURCE_FAILED
    if merged is None:
        _emit(report, args)
        return SOURCE_FAILED

    out_path = ctx.state_dir / "host_slots.new.json"
    started = time.time()
    command = [sys.executable, str(generator), "--hashes", str(merged), "--game", str(ctx.game_dir),
               "--out", str(out_path)]
    try:
        proc = subprocess.run(command, cwd=str(ctx.repo_root), capture_output=True,
                              text=True, timeout=600)
    except (OSError, subprocess.SubprocessError) as exc:
        logs.refuse("slots", "slot pool", "the generator could not run (%s)" % exc,
                    "run slots --rebuild --allow-install-dir again")
        report_mod.item(report, "slot pool", "failed", detail=str(exc),
                        retry="slots --rebuild --allow-install-dir")
        _emit(report, args)
        return NO_CAPABILITY

    elapsed = int(time.time() - started)
    if proc.returncode != 0 or not out_path.exists():
        reason = (proc.stderr or proc.stdout or "").strip().splitlines()[-1:] or ["no output"]
        logs.refuse("slots", "slot pool",
                    "the generator exited %d (%s)" % (proc.returncode, reason[0]),
                    "run slots --rebuild --allow-install-dir again")
        report_mod.item(report, "slot pool", "failed",
                        detail="generator exit %d: %s" % (proc.returncode, reason[0]),
                        retry="slots --rebuild --allow-install-dir")
        _emit(report, args)
        return NO_CAPABILITY

    entries, generated = slots_mod.read_pool(out_path)
    available = slots_mod.toc_hashes(ctx.global_wad)
    hits = sum(1 for name in entries if slots_mod.path_hash(name) in available)
    ratio = (hits / float(len(entries))) if entries else 0.0
    logs.log("slots", "generated %d entries in %d s" % (len(entries), elapsed))
    logs.log("slots", "self-check %d/%d paths exist in Global.wad.client" % (hits, len(entries)))
    if not entries or ratio < slots_mod.FINE:
        try:
            out_path.unlink()
        except OSError:
            pass
        logs.refuse("slots", "slot pool",
                    "the new pool only matches %.1f%% of Global.wad.client" % (ratio * 100),
                    "keep the old pool; report this with the log line above")
        report_mod.item(report, "slot pool", "failed",
                        detail="self-check %.1f%% (%d/%d)" % (ratio * 100, hits, len(entries)),
                        retry="slots --rebuild --allow-install-dir")
        _emit(report, args)
        return NO_CAPABILITY

    batch = backup_mod.begin(ctx.backup_root)
    batch.add(ctx.slot_pool_path)
    try:
        batch.commit()
    except OSError as exc:
        logs.refuse("slots", "slot pool", "the backup could not be written (%s)" % exc,
                    "free some space, then run slots --rebuild again")
        report_mod.item(report, "slot pool", "refused", detail=str(exc),
                        retry="slots --rebuild --allow-install-dir")
        _emit(report, args)
        return DIRTY

    try:
        ctx.slot_pool_path.parent.mkdir(parents=True, exist_ok=True)
        data = json.loads(out_path.read_text(encoding="utf-8"))
        ctx.slot_pool_path.write_text(json.dumps(data, ensure_ascii=False, indent=2),
                                      encoding="utf-8")
    except (OSError, ValueError) as exc:
        logs.refuse("slots", "slot pool",
                    "cannot write %s (%s)" % (ctx.slot_pool_path, exc),
                    "run an elevated terminal, then run slots --rebuild again")
        report_mod.item(report, "slot pool", "failed",
                        detail="cannot write %s: %s" % (ctx.slot_pool_path, exc),
                        retry="run as administrator: slots --rebuild --allow-install-dir")
        _emit(report, args)
        return NO_CAPABILITY
    batch.complete()

    logs.log("slots", "wrote %s %d B, backup=%s"
             % (ctx.slot_pool_path.name, ctx.slot_pool_path.stat().st_size, batch.batch))
    report_mod.item(report, "slot pool", "ok", after="%d entries" % len(entries),
                    detail="%s, %d B, backup=%s"
                           % (ctx.slot_pool_path.name,
                              ctx.slot_pool_path.stat().st_size, batch.batch))
    try:
        out_path.unlink()
    except OSError:
        pass
    _emit(report, args)
    return OK


def _download_hashes(ctx, dest_dir: Path, report: dict) -> Optional[Path]:
    """九个分片下到临时目录，合并成一份，返回合并结果路径。"""
    dest_dir.mkdir(parents=True, exist_ok=True)
    merged = dest_dir / "hashes.game.txt"
    chunks: List[bytes] = []
    total = 0
    started = time.time()
    for part in patch_mod.HASH_PARTS:
        url = "https://raw.githubusercontent.com/CommunityDragon/Data/master/hashes/lol/%s" % part
        try:
            _status, _etag, body = sources_mod._request(url, method="GET")
        except Exception as exc:
            logs.failed("slots", "download %s" % part, exc)
            return None
        chunks.append(body)
        total += len(body)
    elapsed = time.time() - started
    merged.write_bytes(b"".join(chunks))
    logs.log("slots", "downloaded %d parts %d B in %.1f s"
             % (len(chunks), total, elapsed))
    report_mod.item(report, "path hashes", "ok", after="%d B" % total)
    return merged


# ---------------------------------------------------------------- rollback

def cmd_rollback(args) -> int:
    ctx = _ctx(args)
    report = report_mod.new("rollback")
    # 回滚是写盘（把旧字节放回去），所以同样要游戏先退；但残批不拦它——
    # 它就是解药，拦下来就没有出路了。
    gate = _gate(ctx, report, "rollback", "restore the backup", need_game_closed=True,
                 check_upgrade=True,
                 check_residual=False,
                 allow_running=bool(getattr(args, "allow_running", False)))
    if gate is not None:
        _emit(report, args)
        return gate
    try:
        allowed = {ctx.skin_table(name).absolute() for name in paths_mod.LOCALE_DIRS}
        if not getattr(args, "tables_only", False):
            allowed.add(ctx.slot_pool_path.absolute())
        batch, problems = backup_mod.restore(ctx.backup_root, getattr(args, "batch", None), allowed=allowed)
    except FileNotFoundError as exc:
        logs.refuse("rollback", "backup", str(exc), "rollback after the first write")
        report_mod.item(report, "backup", "refused", detail=str(exc),
                        retry="status (nothing has been written yet)")
        _emit(report, args)
        return MISMATCH
    except (OSError, ValueError) as exc:
        logs.failed("rollback", "restore", exc)
        report_mod.item(report, "backup", "failed", detail=str(exc),
                        retry="rollback --batch <name>")
        _emit(report, args)
        return ROLLBACK_FAILED

    restored = len(batch.files)
    differ = sum(1 for line in problems if " differs (" in line)
    matched = restored if not problems else 0
    logs.log("rollback", "restored %d file(s), %d match, %d differ"
             % (restored, matched, differ))
    for line in problems:
        logs.log("rollback", line)
    if not problems:
        # 还原干净了才算这一批"写完"；否则 unfinished 标记留着，写入闸门继续拦。
        batch.complete()
        marks = _load_marks(ctx)
        for record in batch.files:
            name = Path(record.target).parent.name
            if name in paths_mod.LOCALE_DIRS:
                marks.get("table_sha256", {}).pop(name, None)
                marks.setdefault("table_versions", {})[name] = "restored"
        if marks:
            _save_marks(ctx, marks)
    report_mod.item(report, "backup", "ok" if not problems else "failed",
                    detail="batch %s" % batch.batch,
                    retry="" if not problems else "rollback --batch %s" % batch.batch)
    _emit(report, args)
    return OK if not problems else ROLLBACK_FAILED


# ---------------------------------------------------------------- report

def cmd_report(args) -> int:
    ctx = _ctx(args)
    latest = report_mod.latest(ctx.logs_dir)
    if latest is None:
        logs.refuse("report", "latest report", "no report has been saved yet",
                    "status --save")
        return MISMATCH
    if latest.suffix == ".json":
        try:
            payload = json.loads(latest.read_text(encoding="utf-8"))
        except (OSError, ValueError) as exc:
            logs.failed("report", "read %s" % latest.name, exc)
            return MISMATCH
        markdown = report_mod.to_markdown(payload)
    else:
        markdown = latest.read_text(encoding="utf-8")
    print(markdown, flush=True)
    return OK


# ---------------------------------------------------------------- parser

def _common(parser: argparse.ArgumentParser) -> None:
    parser.add_argument("--json", action="store_true", help="stdout 只留一份 JSON")
    parser.add_argument("--rose-home", dest="rose_home", default=None,
                        help="Rose 安装目录（默认 %s）" % paths_mod.DEFAULT_ROSE_HOME)
    parser.add_argument("--data-home", dest="data_home", default=None,
                        help="Rose 数据目录（默认 %%LOCALAPPDATA%%\\Rose）")
    parser.add_argument("--game", default=None, help="客户端 Game 目录")
    parser.add_argument("--save", action="store_true", help="把报告落盘")


def _write_switches(parser: argparse.ArgumentParser) -> None:
    """三个写命令共用的两道"明知故犯"开关。"""
    parser.add_argument("--allow-running", dest="allow_running", action="store_true",
                        help="即使游戏/客户端在跑也写（会记下越过了闸门）")
    parser.add_argument("--ignore-residual", dest="ignore_residual", action="store_true",
                        help="忽略上次没写完的批次，直接覆盖它")


def build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(prog="rose_data",
                                     description="维护官方 Rose 1.6.3 的数据")
    _common(parser)
    subs = parser.add_subparsers(dest="command", required=True)

    status = subs.add_parser("status", help="只读：补丁号、数据新鲜度、槽位池")
    _common(status)
    status.add_argument("--locale", default=None, help="客户端语言，如 zh_CN")
    status.set_defaults(func=cmd_status)

    refresh = subs.add_parser("refresh", help="重建皮肤表")
    _common(refresh)
    refresh.add_argument("--locale", default=None, help="客户端语言，如 zh_CN")
    refresh.add_argument("--all-locales", dest="all_locales", action="store_true",
                         help="重建全部 21 种语言")
    refresh.add_argument("--dry-run", dest="dry_run", action="store_true",
                         help="只算差集，不写文件")
    refresh.add_argument("--force", action="store_true", help="即使源说未变也重建")
    _write_switches(refresh)
    refresh.set_defaults(func=cmd_refresh)

    slots = subs.add_parser("slots", help="槽位池自检与重建")
    _common(slots)
    slots.add_argument("--rebuild", action="store_true", help="重建（需要 --allow-install-dir）")
    slots.add_argument("--allow-install-dir", dest="allow_install_dir", action="store_true",
                       help="允许写 Rose 安装目录里的 host_slots.json")
    _write_switches(slots)
    slots.set_defaults(func=cmd_slots)

    rollback = subs.add_parser("rollback", help="回滚到上次更新之前")
    _common(rollback)
    rollback.add_argument("--batch", default=None, help="指定批次名（默认最近一次）")
    rollback.add_argument("--tables-only", action="store_true", help="仅允许恢复名称表")
    _write_switches(rollback)
    rollback.set_defaults(func=cmd_rollback)

    report = subs.add_parser("report", help="渲染最近一份报告")
    _common(report)
    report.set_defaults(func=cmd_report)

    return parser


def main(argv: Optional[List[str]] = None) -> int:
    parser = build_parser()
    args = parser.parse_args(argv)
    logs.JSON_ONLY = bool(getattr(args, "json", False))
    try:
        return int(args.func(args))
    except KeyboardInterrupt:
        logs.note("interrupted")
        return DIRTY
    except Exception as exc:      # 兜底：任何未预期异常都要留下原因
        logs.failed("data", "unexpected", exc)
        return NO_CAPABILITY
