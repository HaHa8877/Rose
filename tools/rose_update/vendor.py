# -*- coding: utf-8 -*-
"""跟上游版本（T022、T023、T025、T026）。

三件事：
1. `diff` —— 从 base 到 ref 改了什么，其中哪些落在我们 vendored 的白名单里；
2. `missing` —— 白名单代码**依赖**的模块，在目标 ref 上还在不在。上游删掉一个我们还在用的
   东西（比如 `utils/system/windows_account.py`），只有这一步看得出来；
3. `apply` —— 把白名单文件从 ref 检出到工作树，先打回退标记，且默认只预演。
"""

from __future__ import annotations

import ast
import datetime
import re
import subprocess
from dataclasses import dataclass, field
from pathlib import Path
from typing import Dict, Iterable, List, Optional, Tuple

from . import logs

UPSTREAM_URL = "https://github.com/Alban1911/Rose.git"

# 只有这些路径是从上游照抄的。别的一律只看不动（宪法 IV-a 第 6 条：例外不外延）。
VENDOR_WHITELIST = ("injection/wadalign/", "scripts/build_host_slots.py")

# 我们自己产品里**仍然**需要的上游模块。上游把它们删了，就必须在这里看见，
# 否则下次跟版会静默断掉一条我们正在用的能力。
REQUIRED_MODULES = (
    "injection.wadalign.build",
    "injection.wadalign.patch",
    "injection.wadalign.plans",
    "injection.wadalign.propbin",
    "injection.wadalign.wad",
    "injection.wadalign.xxh3_align",
    "injection.loadingname.loading_name",
    "utils.download.hash_updater",
    "utils.system.windows_account",
)


@dataclass
class Diff:
    ref: str
    base: str
    commits: str = "0"
    files: List[str] = field(default_factory=list)
    vendored: List[str] = field(default_factory=list)
    removed: List[str] = field(default_factory=list)
    outside: List[str] = field(default_factory=list)
    imports_of_vendored: List[str] = field(default_factory=list)
    missing: List[str] = field(default_factory=list)
    detail: str = ""
    fetch_note: str = ""

    def as_dict(self) -> dict:
        return {
            "ref": self.ref,
            "base": self.base,
            "commits": self.commits,
            "files": len(self.files),
            "vendored": self.vendored,
            "removed": self.removed,
            "outside_whitelist": self.outside,
            "imports": self.imports_of_vendored,
            "missing_dependencies": self.missing,
        }


def _git(ctx, *args: str) -> subprocess.CompletedProcess:
    """git 一律显式清代理：本机 git config 里存着已死的 127.0.0.1:7897。"""
    cmd = ["git", "-c", "http.proxy=", "-c", "https.proxy="] + list(args)
    return subprocess.run(
        cmd, cwd=str(ctx.repo_root), capture_output=True, text=True,
        encoding="utf-8", errors="replace",
    )


def module_path(name: str) -> str:
    """`injection.loadingname.loading_name` → `injection/loadingname/loading_name`。"""
    return name.replace(".", "/")


def exists_in_ref(ctx, ref: str, name: str) -> bool:
    """这个模块在 ref 上还有没有（.py 或包的 __init__.py 都算）。"""
    stem = module_path(name)
    for candidate in ("%s.py" % stem, "%s/__init__.py" % stem):
        probe = _git(ctx, "cat-file", "-e", "%s:%s" % (ref, candidate))
        if probe.returncode == 0:
            return True
    return False


_IMPORT_RE = re.compile(r"^\s*(?:from|import)\s+([A-Za-z_][\w.]*)", re.MULTILINE)


def imports_in(text: str) -> List[str]:
    """从一份源码里取出它 import 的模块名（ast 优先，语法错误退回正则）。"""
    try:
        tree = ast.parse(text)
    except SyntaxError:
        return sorted(set(_IMPORT_RE.findall(text)))
    names = set()
    for node in ast.walk(tree):
        if isinstance(node, ast.Import):
            for alias in node.names:
                names.add(alias.name)
        elif isinstance(node, ast.ImportFrom) and node.module and node.level == 0:
            names.add(node.module)
    return sorted(names)


def _relevant(name: str) -> bool:
    return name.startswith("injection.") or name.startswith("utils.")


def diff(ctx, ref: str, base: str) -> Diff:
    out = Diff(ref=ref, base=base)
    fetched = _git(ctx, "fetch", UPSTREAM_URL, "+refs/heads/*:refs/remotes/uptmp/*")
    if fetched.returncode != 0:
        # 网络断了不该等于"什么都不知道"：上次拉过的上游还躺在本地 ref 里。
        # 拿它比对，并在报告里说清是哪一份，比什么都不说有用得多。
        cached = _git(ctx, "rev-parse", "--verify", "--quiet", ref)
        if cached.returncode != 0:
            out.detail = "fetch failed and %s is not cached locally: %s" % (
                ref, fetched.stderr.strip()[:200])
            return out
        out.fetch_note = ("the upstream could not be reached (%s), so this compares against the "
                          "copy fetched earlier, at %s"
                          % (fetched.stderr.strip()[:120] or "no detail", cached.stdout.strip()[:12]))

    out.commits = _git(ctx, "rev-list", "--count", "%s..%s" % (base, ref)).stdout.strip() or "0"
    out.files = [f for f in _git(ctx, "diff", "--name-only", base, ref).stdout.splitlines() if f]
    out.vendored = [f for f in out.files if any(f.startswith(w) for w in VENDOR_WHITELIST)]
    out.removed = [f for f in _git(ctx, "diff", "--diff-filter=D", "--name-only", base, ref)
                   .stdout.splitlines() if f]
    out.outside = [f for f in out.files if not any(f.startswith(w) for w in VENDOR_WHITELIST)]

    wanted: set = set()
    for relative in out.vendored:
        if not relative.endswith(".py"):
            continue
        shown = _git(ctx, "show", "%s:%s" % (ref, relative))
        if shown.returncode != 0:
            continue
        for name in imports_in(shown.stdout):
            if _relevant(name):
                wanted.add(name)
    out.imports_of_vendored = sorted(wanted)

    # 既查"白名单代码依赖的"，也查"我们自己产品还需要的"——后者上游看不到
    out.missing = sorted(n for n in wanted.union(REQUIRED_MODULES) if not exists_in_ref(ctx, ref, n))
    return out


def available_refs(ctx) -> List[str]:
    listed = _git(ctx, "for-each-ref", "--format=%(refname:short)", "refs/remotes/uptmp")
    return [line.strip() for line in listed.stdout.splitlines() if line.strip()]


def _dirty_paths(ctx, paths: Iterable[str]) -> List[str]:
    """这些路径在工作树里有没有未提交的改动。有就不许覆盖。"""
    dirty: List[str] = []
    status = _git(ctx, "status", "--porcelain", "--untracked-files=no")
    changed = {line[3:].strip().replace("\\", "/") for line in status.stdout.splitlines() if len(line) > 3}
    for path in paths:
        if path in changed:
            dirty.append(path)
    return dirty


def tag_name(from_version: Optional[str], to_version: Optional[str]) -> str:
    stamp = datetime.date.today().strftime("%Y%m%d")
    left = (from_version or "unknown").lstrip("v")
    right = (to_version or "unknown").lstrip("v")
    return "upgrade/%s-%s-%s" % (left, right, stamp)


def make_tag(ctx, tag: str, message: str) -> Tuple[bool, str]:
    """把当前 HEAD 标成回退点。已存在就强制指向 HEAD（同一天重跑不该失败）。"""
    created = _git(ctx, "tag", "-f", "-a", tag, "-m", message, "HEAD")
    if created.returncode != 0:
        return False, created.stderr.strip()[:200] or "git tag failed"
    return True, tag


def rollback_command(tag: str) -> str:
    return ("git reset --hard %s && git clean -fd injection/wadalign scripts && "
            "rose_update status" % tag)


def apply(ctx, ref: str, paths: List[str], dry_run: bool = True) -> Tuple[List[str], List[str]]:
    """把 ref 上的这些文件写进工作树。返回 (写入的, 跳过的)。

    默认只预演；真要写必须显式 dry_run=False。写之前拒绝覆盖未提交的改动。
    """
    written: List[str] = []
    skipped: List[str] = []
    if not paths:
        return written, skipped
    dirty = _dirty_paths(ctx, paths)
    if dirty:
        raise RuntimeError("these files have uncommitted changes: %s" % ", ".join(dirty[:5]))
    for relative in paths:
        if not any(relative.startswith(w) for w in VENDOR_WHITELIST):
            skipped.append(relative)
            continue
        shown = _git(ctx, "show", "%s:%s" % (ref, relative))
        if shown.returncode != 0:
            skipped.append(relative)
            continue
        if dry_run:
            written.append(relative)
            continue
        target = ctx.repo_root / relative
        target.parent.mkdir(parents=True, exist_ok=True)
        with open(target, "w", encoding="utf-8", newline="\n") as handle:
            handle.write(shown.stdout)
        written.append(relative)
    return written, skipped


def report_lines(out: Diff) -> None:
    if out.fetch_note:
        logs.log("vendor", "note, %s" % out.fetch_note)
    logs.log("vendor", "%s commits, %s files, vendored=%d paths"
             % (out.commits, len(out.files), len(out.vendored)))
    logs.log("vendor", logs.kv(base=out.base, ref=out.ref,
                               updated=len(out.vendored),
                               outside_whitelist=len(out.outside),
                               missing=len(out.missing)))
    for name in out.missing:
        logs.log("vendor", "missing %s (the vendored code or our product still needs it)" % name)
