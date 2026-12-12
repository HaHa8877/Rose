# -*- coding: utf-8 -*-
"""命令行（T002、T013–T019、T022–T026）。

退出码（`contracts/cli.md`）：
0 成功 / 3 与期望不一致 / 4 数据过期或缺失 / 5 需要先还原补丁
6 自检失败 / 7 能力缺失（例如上游源码取不到、numpy 缺失）/ 8 游戏在跑 / 9 磁盘不够
"""

from __future__ import annotations

import argparse
import json
import os
import shutil
import subprocess
import sys
import tempfile
import time
from pathlib import Path
from typing import Dict, List, Optional

from . import logs, patch as patch_mod, paths as paths_mod, report, slots, sources, state, vendor

OK, MISMATCH, STALE, DIRTY, CHECK_FAILED, NO_CAPABILITY, GAME_RUNNING, NO_DISK = (
    0, 3, 4, 5, 6, 7, 8, 9,
)

CATALOGUE_URL = "https://raw.githubusercontent.com/HaHa8877/LeagueSkinsNew/main/index.json"
UPSTREAM_URL = "https://github.com/Alban1911/Rose.git"



# ---------------------------------------------------------------- helpers

def _run_git(ctx: paths_mod.Ctx, *args: str) -> subprocess.CompletedProcess:
    """git 一律显式清代理：本机 git config 里存着已死的 127.0.0.1:7897。"""
    cmd = ["git", "-c", "http.proxy=", "-c", "https.proxy="] + list(args)
    return subprocess.run(cmd, cwd=str(ctx.repo_root), capture_output=True, text=True, encoding="utf-8", errors="replace")


def _vendor_dir(ctx: paths_mod.Ctx, ref: str) -> Path:
    dest = ctx.data_dir / "state" / "wadalign-src" / ref.replace("/", "_")
    marker = dest / "injection" / "wadalign" / "build.py"
    if marker.is_file():
        return dest
    listing = _run_git(ctx, "ls-tree", "-r", "--name-only", ref, "--", "injection/wadalign", "utils/core")
    if listing.returncode != 0:
        raise RuntimeError("git ls-tree failed: %s" % listing.stderr.strip())
    wanted = [p for p in listing.stdout.splitlines() if p.endswith(".py") or p.endswith(".json")]
    if not wanted:
        raise RuntimeError("no sources under %s" % ref)
    for relative in wanted:
        text = _run_git(ctx, "show", "%s:%s" % (ref, relative))
        if text.returncode != 0:
            continue
        target = dest / relative
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_text(text.stdout, encoding="utf-8")
    # 仓库里也有 injection/ ，那是我们自己的产品代码；要让它被遮蔽，
    # 供应商目录必须是**常规包**（带 __init__.py），否则 namespace 包竞争不过仓库那份。
    for package in ("injection", "utils"):
        init = dest / package / "__init__.py"
        if init.parent.is_dir() and not init.exists():
            init.write_text("", encoding="utf-8")
    return dest


def _plan_summary(patch) -> Dict[str, object]:
    wads = getattr(patch, "wads", []) or []
    slot_count = sum(len(getattr(w, "slots", []) or []) for w in wads)
    payload = 0
    for wad in wads:
        for slot in getattr(wad, "slots", []) or []:
            data = getattr(slot, "data", None)
            if data is not None:
                payload += len(data)
    return {
        "wads": len(wads),
        "slots": slot_count,
        "patch_bytes": payload,
        "games": [str(getattr(w, "game", "")) for w in wads],
    }


def _stamp(paths: List[Path]) -> Dict[str, tuple]:
    out = {}
    for path in paths:
        try:
            st = path.stat()
            out[str(path)] = (st.st_size, st.st_mtime_ns)
        except OSError:
            continue
    return out


# ---------------------------------------------------------------- commands

def cmd_status(args, ctx: paths_mod.Ctx) -> int:
    rep = report.new_report("status")
    patch_state = patch_mod.detect(ctx, args.locale)
    rep["patch"], rep["locale"] = patch_state.patch, patch_state.locale
    logs.log("update", logs.kv(
        patch=patch_state.patch or "unknown",
        client=patch_state.client_version or "unknown",
        locale=patch_state.locale or "unconfigured",
        locale_wads=len(patch_state.locale_wads),
    ))

    pool = slots.detect(ctx)
    rep["slot_pool"] = pool.as_dict()
    logs.log("update", logs.kv(slot_pool=pool.verdict, count=pool.count,
                               valid=("%.3f" % pool.valid_ratio) if pool.valid_ratio is not None else "unknown",
                               generated=pool.generated or "unknown"))

    dirty = state.detect(ctx.data_dir)
    rep["dirty"] = dirty.as_dict()
    logs.log("update", logs.kv(dirty=dirty.verdict, skins=len(dirty.skins), detail=dirty.detail))

    free_gb = state.free_bytes(ctx.data_dir) / float(1 << 30)
    running = state.game_running()
    rep["disk"] = {"free_gb": round(free_gb, 2), "threshold_gb": state.DISK_THRESHOLD_GB}
    rep["game"] = {"running": running}
    logs.log("update", logs.kv(free_gb="%.2f" % free_gb, game=("running:%s" % running) if running else "not running"))

    manual = []
    if pool.verdict == "rebuild":
        manual.append("槽位池需要重建：`rose_update refresh --rebuild-slots`")
    if dirty.verdict == "orphaned":
        manual.append("先让 Rose 还原旧补丁，再刷新（记录与游戏 wad 不符：%s）" % dirty.detail)
    if not patch_state.locale:
        # 列候选但不替人选（D7）：玩家看到 "zh_CN, en_US" 就知道该写哪个。
        suggest = (", ".join(patch_state.locale_wads) if patch_state.locale_wads
                   else "游戏目录里没找到语言 wad")
        manual.append("没读到客户端语言（候选 %s）：加 `--locale zh_CN` 或在 config.ini 写 locale="
                      % suggest)
    rep["manual_todo"] = manual
    logs.log("update", "manual=%s" % ("; ".join(manual) if manual else "none"))

    latest = report.latest(ctx.data_dir)
    if latest:
        logs.log("update", logs.kv(last_report=Path(latest).name))

    code = OK
    if dirty.verdict == "orphaned":
        code = DIRTY
    elif pool.verdict == "rebuild" or not patch_state.patch:
        code = STALE

    # 报告里必须有东西可看：只有表头的一页报告等于没写（T027/T030）。
    report.item(rep, "patch", "ok" if patch_state.patch else "refused",
                after=patch_state.patch or "unknown",
                detail="client %s, locale %s, %d locale wad(s)"
                       % (patch_state.client_version or "unknown",
                          patch_state.locale or "unconfigured",
                          len(patch_state.locale_wads)),
                retry=None if patch_state.patch else "rose_update status --locale zh_CN")
    report.item(rep, "slot pool", "ok" if pool.verdict != "rebuild" else "refused",
                after="%s (%d slot(s), %s valid)"
                      % (pool.verdict, pool.count,
                         ("%.3f" % pool.valid_ratio) if pool.valid_ratio is not None else "unknown"),
                detail="generated %s" % (pool.generated or "unknown"),
                retry=None if pool.verdict != "rebuild" else "rose_update refresh --rebuild-slots")
    report.item(rep, "dirty state", "ok" if dirty.verdict != "orphaned" else "refused",
                after=dirty.verdict,
                detail=dirty.detail or "no patch is recorded as applied",
                retry=None if dirty.verdict != "orphaned" else "rose_update status")
    report.item(rep, "disk", "ok" if free_gb >= state.DISK_THRESHOLD_GB else "refused",
                after="%.2f GB free" % free_gb,
                detail="at least %.2f GB is needed" % state.DISK_THRESHOLD_GB,
                retry=None if free_gb >= state.DISK_THRESHOLD_GB else "rose_update status")
    _emit(args, rep)
    return code


def cmd_check(args, ctx: paths_mod.Ctx) -> int:
    rep = report.new_report("check")
    patch_state = patch_mod.detect(ctx, args.locale)
    rep["patch"], rep["locale"] = patch_state.patch, patch_state.locale

    running = state.game_running()
    if running:
        logs.log("check", "refused, the game is running (pid unknown) (%s)" % running)
        code = GAME_RUNNING
        _emit(args, rep)
        return code

    package = Path(args.package) if args.package else _first_package(ctx)
    if package is None or not package.is_file():
        detail = ("no file at %s" % args.package) if args.package else "no .fantome in the library"
        logs.log("check", "refused, %s" % detail)
        report.item(rep, "package", "refused", before=args.package or "none", detail=detail,
                    retry="rose_update check --package <path to a .fantome>")
        rep["blocked"].append(rep["items"][-1])
        _emit(args, rep)
        return NO_CAPABILITY
    logs.log("check", logs.kv(package=package.name, bytes=package.stat().st_size))

    try:
        vendor = _vendor_dir(ctx, args.ref)
    except Exception as exc:  # noqa: BLE001 - 明确报告能力缺失
        logs.failed("check", "vendor the upstream sources", exc)
        _emit(args, rep)
        return NO_CAPABILITY
    if str(vendor) not in sys.path:
        sys.path.insert(0, str(vendor))
    try:
        from injection.wadalign.build import build_patch  # type: ignore
    except Exception as exc:  # noqa: BLE001
        logs.failed("check", "import build_patch (numpy missing?)", exc)
        _emit(args, rep)
        return NO_CAPABILITY

    watched = sorted(ctx.final_dir.glob("*.wad.client"))
    before = _stamp(watched)
    started = time.perf_counter()
    try:
        plan = build_patch([package], ctx.final_dir, args.map or None)
    except Exception as exc:  # noqa: BLE001
        logs.failed("check", "build a patch in memory", exc)
        report.item(rep, "patch", "failed", detail=str(exc), retry="rose_update check --package %s" % package)
        rep["blocked"].append(rep["items"][-1])
        _emit(args, rep)
        return CHECK_FAILED
    ms = int((time.perf_counter() - started) * 1000)
    if plan is None:
        logs.log("check", "failed, the builder returned nothing for %s" % package.name)
        report.item(rep, "patch", "failed", detail="build_patch returned None",
                    retry="rose_update check --package %s" % package)
        rep["blocked"].append(rep["items"][-1])
        _emit(args, rep)
        return CHECK_FAILED

    summary = _plan_summary(plan)
    after = _stamp(watched)
    unchanged = before == after
    logs.log("check", logs.kv(wads=summary["wads"], slots=summary["slots"],
                              patch_bytes=summary["patch_bytes"], build_ms=ms))
    logs.log("check", logs.kv(wrote_game="false", game_unchanged=("true" if unchanged else "false")))
    report.item(rep, "patch", "ok", before=package.name, after="%d wad(s)" % summary["wads"], ms=ms,
                detail="%d slot(s), %d bytes" % (summary["slots"], summary["patch_bytes"]))
    report.item(rep, "game files", "ok" if unchanged else "failed",
                before=len(before), after=len(after),
                detail="none of the game's wads changed" if unchanged else "a wad changed during a read-only check",
                retry="rose_update check --package %s" % package)
    if not unchanged:
        rep["blocked"].append(rep["items"][-1])
    _emit(args, rep)
    return OK if unchanged else CHECK_FAILED


def cmd_refresh(args, ctx: paths_mod.Ctx) -> int:
    rep = report.new_report("refresh")
    patch_state = patch_mod.detect(ctx, args.locale)
    rep["patch"], rep["locale"] = patch_state.patch, patch_state.locale

    # 与 `check` 共用同一个判定：游戏在跑时改共享状态（cache/plans/槽位池）等于在别人脚下换地板。
    running = state.game_running()
    if running and not args.force:
        detail = "the game is running"
        logs.log("refresh", "refused, %s" % detail)
        report.item(rep, "game", "refused", after="running", detail=detail,
                    retry="rose_update refresh --only %s" % (args.only or "catalog"))
        rep["blocked"].append(rep["items"][-1])
        _emit(args, rep)
        return GAME_RUNNING

    dirty = state.detect(ctx.data_dir)
    if dirty.verdict == "orphaned" and not args.force:
        logs.log("refresh", "refused, a patch is applied that no longer matches the game (%s)" % dirty.detail)
        _emit(args, rep)
        return DIRTY
    free_gb = state.free_bytes(ctx.data_dir) / float(1 << 30)
    need_gb = 0.30 if args.rebuild_slots else 0.02
    if free_gb < need_gb:
        logs.log("refresh", logs.kv(refused="not enough disk", free_gb="%.2f" % free_gb, need_gb="%.2f" % need_gb))
        _emit(args, rep)
        return NO_DISK

    wanted = [x.strip() for x in (args.only or "").split(",") if x.strip()]
    if args.rebuild_slots:
        wanted.append("slots")
    if not wanted:
        wanted = ["catalog", "index", "plans", "names"]

    code = OK
    for name in wanted:
        try:
            status, detail = _refresh_one(ctx, name, args)
        except Exception as exc:  # noqa: BLE001
            logs.failed("refresh", name, exc)
            report.item(rep, name, "failed", detail=str(exc), retry="rose_update refresh --only %s" % name)
            rep["blocked"].append(rep["items"][-1])
            code = STALE
            continue
        logs.log("refresh", logs.kv(step=name, state=status, detail=detail))
        report.item(rep, name, status, detail=detail, retry=None if status != "failed" else "rose_update refresh --only %s" % name)
        if status == "failed":
            code = STALE
    _emit(args, rep)
    return code


def _refresh_one(ctx: paths_mod.Ctx, name: str, args) -> tuple:
    if name == "catalog":
        source = sources.probe("catalogue", CATALOGUE_URL, ctx.data_dir)
        return (source.state, source.detail)
    if name == "index":
        folder = ctx.wadalign_dir / "index"
        if not folder.is_dir():
            return ("skipped", "no index folder")
        removed = 0
        for index_file in folder.glob("*.idx"):
            index_file.unlink()
            removed += 1
        return ("refreshed" if removed else "skipped", "%d cached table(s) dropped" % removed)
    if name == "plans":
        folder = ctx.wadalign_dir / "plans"
        if not folder.is_dir():
            return ("skipped", "no plans folder")
        skins_root = ctx.data_dir / "skins"
        known = {p.stem for p in skins_root.glob("*/*/*.fantome")} if skins_root.is_dir() else set()
        dropped = 0
        for plan in folder.glob("*.json"):
            stem = plan.stem.split("_")[0]
            if known and stem.isdigit() and stem not in known:
                plan.unlink()
                dropped += 1
        return ("refreshed" if dropped else "skipped", "%d stale plan(s) dropped" % dropped)
    if name == "names":
        folder = ctx.data_dir / "cache" / "names"
        if not folder.is_dir():
            return ("skipped", "no name cache")
        keep = "names-%s.json" % (ctx_patch(ctx) or "unknown")
        dropped = 0
        for cached in folder.glob("names-*.json"):
            if cached.name != keep:
                cached.unlink()
                dropped += 1
        return ("refreshed" if dropped else "skipped", "%d name cache(s) dropped" % dropped)
    if name == "slots":
        return _rebuild_slots(ctx, args)
    raise ValueError("unknown refresh target %r" % name)


def ctx_patch(ctx: paths_mod.Ctx) -> Optional[str]:
    return patch_mod.detect(ctx).patch


def _rebuild_slots(ctx: paths_mod.Ctx, args) -> tuple:
    script = args.slots_script
    if not script:
        return ("skipped", "pass --slots-script <path to build_host_slots.py> to rebuild the pool")
    script_path = Path(script)
    if not script_path.is_file():
        raise FileNotFoundError(str(script_path))
    table = args.hashes or None
    tmp_dir = None
    try:
        if table is None:
            tmp_dir = tempfile.mkdtemp(prefix="rose-hashes-")
            table = Path(tmp_dir) / "hashes.game.txt"
            parts = 0
            with open(table, "wb") as out:
                for i in range(9):
                    url = ("https://raw.githubusercontent.com/CommunityDragon/Data/master/"
                           "hashes/lol/hashes.game.txt.%d" % i)
                    with _open_url(url) as response:
                        shutil.copyfileobj(response, out)
                    parts += 1
            logs.log("refresh", "hashes downloaded %d part(s) %d B in tmp, removed after use"
                     % (parts, table.stat().st_size))
        result = subprocess.run(
            [sys.executable, str(script_path), "--hashes", str(table), "--game", str(ctx.game_dir)],
            capture_output=True, text=True, encoding="utf-8", errors="replace",
            cwd=str(script_path.parent),
        )
        if result.returncode != 0:
            raise RuntimeError((result.stderr or result.stdout or "").strip()[:400] or "script failed")
        produced = script_path.parent.parent / "injection" / "wadalign" / "host_slots.json"
        if not produced.is_file():
            raise FileNotFoundError("the script did not write %s" % produced)
        target = ctx.wadalign_dir / "host_slots.json"
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(produced, target)
        pool = slots.detect(ctx)
        return ("refreshed", "rebuilt %d slot(s), valid ratio %s"
                % (pool.count, ("%.3f" % pool.valid_ratio) if pool.valid_ratio is not None else "unknown"))
    finally:
        if tmp_dir:
            shutil.rmtree(tmp_dir, ignore_errors=True)


def _open_url(url: str):
    import urllib.request

    return urllib.request.urlopen(url, timeout=sources.TIMEOUT_S * 4)


def cmd_version_check(args, ctx: paths_mod.Ctx) -> int:
    rep = report.new_report("version-check")
    expect = args.expect
    sites: List[dict] = []

    cp = ctx.config()
    installed = None
    for section in ("general", "General", "rose", "Rose"):
        if cp.has_option(section, "installed_version"):
            installed = (cp.get(section, "installed_version") or "").strip() or None
            break
    sites.append({"site": "config.ini", "value": installed, "ok": installed == expect if expect else None})

    manual = ctx.repo_root / "cslol-bridge" / "docs" / "使用与更新手册.md"
    title_version = None
    if manual.is_file():
        for line in manual.read_text(encoding="utf-8", errors="replace").splitlines()[:40]:
            marker = line.find("1.6.")
            if marker >= 0:
                token = line[marker:marker + 8].strip(" .)）")
                title_version = token or None
                break
    if title_version is None:
        sites.append({"site": "manual title", "value": None, "ok": None,
                      "skipped": "the manual has no version in its first lines"})
    else:
        sites.append({"site": "manual title", "value": title_version,
                      "ok": (title_version == ("v" + expect) or title_version == expect) if expect else None})

    installer = None
    for candidate in sorted((ctx.app_dir.parent / "_pack").glob("Rose*setup*.exe")) if (ctx.app_dir.parent / "_pack").is_dir() else []:
        installer = candidate.name
        break
    sites.append({"site": "installer", "value": installer, "ok": None,
                  **({} if installer else {"skipped": "no installer found next to the app"})})

    rose = ctx.data_dir / "Rose.exe"
    sites.append({"site": "Rose.exe", "value": None, "ok": None, "skipped": "no version resource"})

    for site in sites:
        logs.log("version", logs.kv(site=site["site"], value=site["value"] or "unknown",
                                    state=("skipped" if site.get("skipped") else
                                           ("match" if site["ok"] else ("mismatch" if site["ok"] is False else "unknown")))))
    rep["items"] = sites
    bad = [s for s in sites if s["ok"] is False]
    _emit(args, rep)
    return MISMATCH if bad else OK


def cmd_vendor_diff(args, ctx: paths_mod.Ctx) -> int:
    rep = report.new_report("vendor-diff")
    out = vendor.diff(ctx, args.ref, args.base)
    if out.detail:
        logs.log("vendor", "failed %s" % out.detail)
        _emit(args, rep)
        return NO_CAPABILITY

    vendor.report_lines(out)
    for row in out.removed:
        logs.log("vendor", "removed %s" % row)
    rep["items"] = [
        {"name": "commits", "status": "ok", "after": out.commits},
        {"name": "files", "status": "ok", "after": len(out.files)},
        {"name": "vendored", "status": "ok", "after": out.vendored},
        {"name": "removed", "status": "ok", "after": out.removed},
        {"name": "missing_dependencies",
         "status": "ok" if not out.missing else "failed", "after": out.missing,
         "detail": "" if not out.missing else "上游删了这些，我们还在用",
         "retry": "rose_update vendor-diff"} if out.missing else
        {"name": "missing_dependencies", "status": "ok", "after": []},
    ]
    code = MISMATCH if out.missing else OK

    if args.vendor:
        tag = vendor.tag_name(args.from_version, args.to_version)
        tagged, detail = vendor.make_tag(ctx, tag, "before vendoring %s" % out.ref)
        if tagged:
            logs.log("vendor", logs.kv(rollback_tag=tag))
            logs.log("vendor", "undo: %s" % vendor.rollback_command(tag))
        else:
            logs.log("vendor", "could not mark a rollback point (%s)" % detail)
            code = NO_CAPABILITY
        verb = "wrote" if args.apply else "would write"
        try:
            written, skipped = vendor.apply(ctx, out.ref, out.vendored, dry_run=not args.apply)
        except Exception as exc:  # noqa: BLE001 - 拒绝覆盖是本命令的正常出口
            logs.log("vendor", "refused to touch the worktree: %s" % exc)
            _emit(args, rep)
            return DIRTY
        logs.log("vendor", logs.kv(verb=verb, files=len(written), skipped=len(skipped)))
        for relative in written:
            logs.log("vendor", "%s %s" % (verb, relative))
        rep["items"].append({"name": "worktree", "status": "ok", "before": "unchanged",
                             "after": "%d file(s) %s" % (len(written), verb),
                             "detail": "" if args.apply else "预演，加 --apply 才真的写"})
    _emit(args, rep)
    return code


def _first_package(ctx: paths_mod.Ctx) -> Optional[Path]:
    skins = ctx.data_dir / "skins"
    if not skins.is_dir():
        return None
    for candidate in skins.glob("*/*/*.fantome"):
        return candidate
    return None


def _emit(args, rep: dict) -> None:
    if args.json:
        print(report.to_json(rep))
    elif args.save:
        where = report.save(rep, Path(args.data) if args.data else Path(os.environ.get("LOCALAPPDATA", "")) / "Rose")
        logs.note("report: %s" % where["markdown"])


# ---------------------------------------------------------------- entry

def _common() -> argparse.ArgumentParser:
    """全局开关也挂在每个子命令上：`status --locale zh_CN` 与 `--locale zh_CN status` 都行。"""
    common = argparse.ArgumentParser(add_help=False)
    common.add_argument("--game", help="游戏目录（默认取 config.ini 的 leaguepath）")
    common.add_argument("--data", help="应用数据目录（默认 %%LOCALAPPDATA%%\\Rose）")
    common.add_argument("--locale", help="客户端语言，例如 zh_CN（默认取 config.ini 的 locale）")
    common.add_argument("--json", action="store_true", help="只输出一份 JSON")
    common.add_argument("--save", action="store_true", help="把报告写到 logs/update-<ts>.{json,md}")
    return common


def build_parser() -> argparse.ArgumentParser:
    common = _common()
    parser = argparse.ArgumentParser(
        prog="rose_update", description="Rose 更新手册的只读工具（008）", parents=[common]
    )
    sub = parser.add_subparsers(dest="command", required=True)

    sub.add_parser("status", parents=[common], help="只读：补丁、槽位池、脏补丁、磁盘")

    check = sub.add_parser("check", parents=[common], help="只读自检：用真实包构建一次补丁，不写盘")
    check.add_argument("--package", help="一个 .fantome / .modpkg")
    check.add_argument("--map", type=int, default=None, help="地图 id（默认无）")
    check.add_argument("--ref", default="uptmp/main", help="从哪个 ref 取上游源码（默认 uptmp/main）")

    refresh = sub.add_parser("refresh", parents=[common], help="刷新可自动刷新的项")
    refresh.add_argument("--only", default="", help="catalog,index,plans,names")
    refresh.add_argument("--rebuild-slots", action="store_true", help="重建 host_slots.json")
    refresh.add_argument("--slots-script", help="上游 scripts/build_host_slots.py 的路径")
    refresh.add_argument("--hashes", help="已合并的 hashes.game.txt（省略则临时下载九分片）")
    refresh.add_argument("--force", action="store_true", help="脏补丁状态下也强行刷新")

    version = sub.add_parser("version-check", parents=[common], help="三处版本号是否一致")
    version.add_argument("--expect", help="期望版本，例如 1.6.3")

    vendor = sub.add_parser("vendor-diff", parents=[common], help="上游改了什么（fetch 只更新远端 ref）")
    vendor.add_argument("--ref", default="uptmp/main")
    vendor.add_argument("--base", default="3b86d84")
    vendor.add_argument("--vendor", action="store_true",
                        help="同时预演把白名单文件换成该 ref 的版本，并打回退标记")
    vendor.add_argument("--apply", action="store_true", help="与 --vendor 合用：真的写工作树")
    vendor.add_argument("--from-version", help="当前版本（回退标记用），例如 1.6.3")
    vendor.add_argument("--to-version", help="目标版本（回退标记用），例如 1.6.4")
    return parser


def main(argv: Optional[List[str]] = None) -> int:
    args = build_parser().parse_args(argv)
    if args.json:
        # stdout 只给一份 JSON；契约行去 stderr，仍然可被 grep
        logs.JSON_ONLY = True
    ctx = paths_mod.resolve(args.game, args.data)
    handler = {
        "status": cmd_status,
        "check": cmd_check,
        "refresh": cmd_refresh,
        "version-check": cmd_version_check,
        "vendor-diff": cmd_vendor_diff,
    }[args.command]
    return handler(args, ctx)


if __name__ == "__main__":
    sys.exit(main())
