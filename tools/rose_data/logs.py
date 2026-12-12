# -*- coding: utf-8 -*-
"""日志约定（T003）。

探针靠 grep 这些行判断状态，格式必须稳定：

    data: patch=16.24 content=16.24 built=16.24 verdict=same
    data: tables=21 fresh=21 stale=0 missing=0
    data: pool=fine count=3185 valid=1.000 generated=2026-12-09
    refresh: zh added=12 changed=0 kept=2988 in 812 ms
    refresh: wrote 1 file(s) 445,120 B, backup=20261212-175430
    slots: self-check 3185/3185 paths exist in Global.wad.client
    rollback: restored 3 file(s), 3 match, 0 differ

前缀只有五个：data / refresh / slots / rollback / report。
失败一律落一行并带原因——静默返回空值违反宪法 I。
"""

from __future__ import annotations

import sys

PREFIXES = ("data", "refresh", "slots", "rollback", "report")

#: `--json` 时置真：契约行改走 stderr，stdout 只剩那一份 JSON。
JSON_ONLY = False


def kv(**pairs) -> str:
    """把关键字拼成 `k=v k=v`，None 输出 `unknown`，bool 输出 `true/false`。"""
    out = []
    for key, value in pairs.items():
        if value is None:
            value = "unknown"
        elif isinstance(value, bool):
            value = "true" if value else "false"
        out.append("%s=%s" % (key, value))
    return " ".join(out)


def log(prefix: str, message: str) -> None:
    assert prefix in PREFIXES, prefix
    stream = sys.stderr if JSON_ONLY else sys.stdout
    print("%s: %s" % (prefix, message), file=stream, flush=True)


def note(message: str) -> None:
    """不是契约行的人类可读补充，永远走 stderr。"""
    print(message, file=sys.stderr, flush=True)


def refuse(prefix: str, what: str, reason: str, retry: str) -> None:
    """主动拒绝：不是崩溃，但这一项没做成，必须同时给原因与重试方式。"""
    log(prefix, "refuse %s: %s | retry: %s" % (what, reason, retry))


def failed(prefix: str, step: str, exc: BaseException) -> None:
    log(prefix, "failed %s (%s: %s)" % (step, type(exc).__name__, exc))
