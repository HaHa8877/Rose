# -*- coding: utf-8 -*-
"""报告（T009、T027–T030）。

同一份数据渲染成 JSON 与一页 Markdown：两者不许各写一遍（D6）。
每个数据项一条：名字、旧值、新值、状态、耗时；失败项必须有
**为什么失败 / 保留了哪个旧值 / 重试命令** 三要素（SC-004）。
"""

from __future__ import annotations

import json
import time
from pathlib import Path
from typing import Dict, List, Optional

from . import SCHEMA


def new_report(command: str) -> dict:
    return {
        "schema": SCHEMA,
        "command": command,
        "started": time.strftime("%Y-%m-%dT%H:%M:%S"),
        "patch": None,
        "locale": None,
        "items": [],
        "manual_todo": [],
        "blocked": [],
    }


def item(report: dict, name: str, status: str, before=None, after=None,
         ms: Optional[int] = None, detail: str = "", retry: Optional[str] = None) -> dict:
    row = {
        "name": name,
        "status": status,
        "before": before,
        "after": after,
        "ms": ms,
        "detail": detail,
        "retry": retry,
    }
    if status in ("failed", "refused") and not (detail and retry):
        raise ValueError("a failed item needs a reason and a retry command: %s" % name)
    report["items"].append(row)
    return row


def to_json(report: dict) -> str:
    return json.dumps(report, ensure_ascii=False, indent=1, sort_keys=False)


def to_markdown(report: dict) -> str:
    lines = [
        "# Rose 更新报告",
        "",
        "- 命令：`%s`" % report.get("command"),
        "- 开始：%s" % report.get("started"),
        "- 补丁：%s　语言：%s" % (report.get("patch") or "未知", report.get("locale") or "未配置"),
        "",
        "| 项目 | 状态 | 之前 | 之后 | 耗时 | 说明 |",
        "|---|---|---|---|---|---|",
    ]
    for row in report.get("items", []):
        lines.append(
            "| %s | %s | %s | %s | %s | %s |"
            % (
                row["name"],
                row["status"],
                _cell(row.get("before")),
                _cell(row.get("after")),
                ("%d ms" % row["ms"]) if row.get("ms") is not None else "—",
                _cell(row.get("detail")),
            )
        )
    manual = report.get("manual_todo") or []
    lines += ["", "## 需要你决定的", ""]
    lines += ["- %s" % m for m in manual] or ["（没有）"]
    blocked = report.get("blocked") or []
    if blocked:
        lines += ["", "## 被卡住的", ""]
        for row in blocked:
            lines.append(
                "- **%s**：%s；保留了 %s；重试 `%s`"
                % (row.get("name"), row.get("detail"), row.get("before") or "旧值", row.get("retry"))
            )
    return "\n".join(lines) + "\n"


def _cell(value) -> str:
    if value is None:
        return "—"
    text = str(value)
    return text.replace("|", "\\|")


def save(report: dict, data_dir: Path) -> Dict[str, str]:
    """写到 `%LOCALAPPDATA%\\Rose\\logs\\update-<ts>.{json,md}`，返回两个路径。"""
    logs_dir = data_dir / "logs"
    logs_dir.mkdir(parents=True, exist_ok=True)
    stamp = time.strftime("%Y%m%d-%H%M%S", time.localtime())
    json_path = logs_dir / ("update-%s.json" % stamp)
    md_path = logs_dir / ("update-%s.md" % stamp)
    json_path.write_text(to_json(report), encoding="utf-8")
    md_path.write_text(to_markdown(report), encoding="utf-8")
    return {"json": str(json_path), "markdown": str(md_path)}


def latest(data_dir: Path) -> Optional[str]:
    logs_dir = data_dir / "logs"
    if not logs_dir.is_dir():
        return None
    files: List[Path] = sorted(logs_dir.glob("update-*.json"))
    return str(files[-1]) if files else None
