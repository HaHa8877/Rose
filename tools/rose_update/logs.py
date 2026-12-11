# -*- coding: utf-8 -*-
"""日志约定（T004）。

探针靠 grep 这些行来判断状态，所以格式必须稳定：

    update: patch=16.24 client=16.24.847.876 locale=zh_CN locale_wads=2
    check: plan wads=5 slots=6 patch_bytes=866775 build_ms=1269
    check: wrote_game=false game_unchanged=true

前缀只有五个：update / check / refresh / version / vendor。
失败一律落一行并带原因——静默返回空值违反宪法 I。
"""

from __future__ import annotations

import sys

PREFIXES = ("update", "check", "refresh", "version", "vendor")


def kv(**pairs) -> str:
    """把关键字拼成 `k=v k=v`，None 输出成 `unknown`。"""
    out = []
    for key, value in pairs.items():
        if value is None:
            value = "unknown"
        elif isinstance(value, bool):
            value = "true" if value else "false"
        out.append("%s=%s" % (key, value))
    return " ".join(out)


JSON_ONLY = False


def log(prefix: str, message: str) -> None:
    """契约行。`--json` 时改走 stderr，让 stdout 只剩那一份 JSON。"""
    assert prefix in PREFIXES, prefix
    stream = sys.stderr if JSON_ONLY else sys.stdout
    print("%s: %s" % (prefix, message), file=stream, flush=True)


def note(message: str) -> None:
    """不是契约行的人类可读补充，走 stderr，不污染 stdout 的 JSON。"""
    print(message, file=sys.stderr, flush=True)


def failed(prefix: str, step: str, exc: BaseException) -> None:
    log(prefix, "failed %s (%s: %s)" % (step, type(exc).__name__, exc))
