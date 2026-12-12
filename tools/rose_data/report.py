# -*- coding: utf-8 -*-
"""报告（T008）：一份数据，两种渲染。

`failed` / `refused` 必须同时给 `detail`（为什么）与 `retry`（怎么再做一次），
否则构造时就抛错——报告不许出现"失败了"这种没有下文的话（FR-016）。
"""

from __future__ import annotations

import json
from datetime import datetime
from pathlib import Path
from typing import List, Optional

SCHEMA = "rose-data/1"

STATES = ("ok", "current", "stale", "missing", "skipped",
          "refused", "failed", "stopped", "unreachable")

KIND_LABEL = {
    "ok": "正常",
    "current": "最新",
    "stale": "过期",
    "missing": "缺失",
    "skipped": "跳过",
    "refused": "拒绝",
    "failed": "失败",
    "stopped": "中断",
    "unreachable": "连不上",
}


def new(command: str) -> dict:
    return {
        "schema": SCHEMA,
        "command": command,
        "ran_at": datetime.now().isoformat(timespec="seconds"),
        "patch": {},
        "tables": [],
        "pool": {},
        "items": [],
        "manual": [],
        "blocked": [],
    }


def item(report: dict, name: str, state: str,
         detail: str = "", retry: str = "",
         before: Optional[str] = None, after: Optional[str] = None) -> dict:
    if state not in STATES:
        raise ValueError("unknown report state: %s" % state)
    if state in ("failed", "refused") and (not detail or not retry):
        raise ValueError("%s needs both detail and retry" % name)
    entry = {"name": name, "state": state, "detail": detail, "retry": retry,
             "before": before, "after": after}
    report["items"].append(entry)
    if state in ("failed", "refused", "unreachable", "stopped"):
        report["blocked"].append(entry)
    return entry


def manual(report: dict, text: str) -> None:
    report["manual"].append(text)


def to_json(report: dict) -> str:
    return json.dumps(report, ensure_ascii=False, indent=2)


def _table(rows: List[List[str]]) -> str:
    if not rows:
        return ""
    head = rows[0]
    lines = ["| " + " | ".join(head) + " |",
             "|" + "|".join(["---"] * len(head)) + "|"]
    for row in rows[1:]:
        lines.append("| " + " | ".join(row) + " |")
    return "\n".join(lines)


def to_markdown(report: dict) -> str:
    patch = report.get("patch") or {}
    out = ["# Rose 数据报告", ""]
    out.append("命令：`%s`　时间：%s" % (report.get("command", "?"),
                                       report.get("ran_at", "?")))
    out.append("")
    if patch:
        out.append("补丁：客户端 `%s` / 数据源 `%s` / 判断 `%s`" % (
            patch.get("client_patch") or "unknown",
            patch.get("content_patch") or "unknown",
            patch.get("verdict") or "unknown"))
        out.append("")

    rows = [["项", "状态", "依据"]]
    for entry in report.get("items") or []:
        rows.append([
            entry.get("name", ""),
            KIND_LABEL.get(entry.get("state", ""), entry.get("state", "")),
            (entry.get("detail") or "").replace("\n", " "),
        ])
    table = _table(rows)
    if table:
        out.append(table)
        out.append("")

    decided = report.get("manual") or []
    out.append("## 需要你决定的")
    out.append("")
    if decided:
        for line in decided:
            out.append("- %s" % line)
    else:
        out.append("- 没有，工具能自己处理。")
    out.append("")

    out.append("## 被卡住的")
    out.append("")
    blocked = report.get("blocked") or []
    if blocked:
        for entry in blocked:
            out.append("- **%s**：%s 重试 `%s`" % (
                entry.get("name", ""),
                entry.get("detail", "") or "没有说明",
                entry.get("retry", "") or "无"))
    else:
        out.append("- 没有。")
    out.append("")
    return "\n".join(out)


def save(report: dict, logs_dir: Path) -> "tuple[Path, Path]":
    logs_dir.mkdir(parents=True, exist_ok=True)
    base = "data-%s" % datetime.now().strftime("%Y%m%d-%H%M%S")
    json_path = logs_dir / (base + ".json")
    md_path = logs_dir / (base + ".md")
    json_path.write_text(to_json(report), encoding="utf-8")
    md_path.write_text(to_markdown(report), encoding="utf-8")
    return json_path, md_path


def latest(logs_dir: Path) -> Optional[Path]:
    """最近一份报告（JSON 优先，其次 MD）。"""
    if not logs_dir.exists():
        return None
    candidates = sorted(
        [p for p in logs_dir.iterdir() if p.name.startswith("data-")],
        reverse=True,
    )
    return candidates[0] if candidates else None
