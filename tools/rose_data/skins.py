# -*- coding: utf-8 -*-
"""皮肤表（T016/T017）。

官方格式（实测 `resources\\zh\\skin_ids.json`，433,030 B）：

    {"1000": "黑暗之女", "1001": "哥特萝莉 安妮", "1002": "小红帽 安妮", …}

键 = `championId*1000 + skinNumber`，与 CommunityDragon 的 `skins.json` id 编码
完全一致（`"1000"` 就是安妮的 base）。所以重建只是"换名字"，不需要换算。

重建策略是**补 + 修，不删**（FR-010）：`latest` 镜像可能比客户端新，也可能
短暂落后；客户端里已有多出的条目一律保留并在报告里单列，否则会把玩家能用的
皮肤从列表里抹掉。
"""

from __future__ import annotations

import json
from dataclasses import dataclass, field
from pathlib import Path
from typing import Dict, Optional, Tuple

from . import paths as paths_mod
from . import sources as sources_mod


@dataclass
class SkinEntry:
    id: int
    name: str
    is_base: bool = False
    chroma_path: str = ""
    load_screen_path: str = ""
    skin_lines: tuple = ()

    @classmethod
    def from_json(cls, payload: dict) -> Optional["SkinEntry"]:
        try:
            skin_id = int(payload.get("id"))
        except (TypeError, ValueError):
            return None
        lines = payload.get("skinLines")
        return cls(
            id=skin_id,
            name=str(payload.get("name") or ""),
            is_base=bool(payload.get("isBase")),
            chroma_path=str(payload.get("chromaPath") or ""),
            load_screen_path=str(payload.get("loadScreenPath") or ""),
            skin_lines=tuple(lines) if isinstance(lines, list) else (),
        )


def parse_source(payload: object) -> Dict[int, SkinEntry]:
    """`skins.json` 既可能是 id→对象，也可能是对象数组。"""
    out: Dict[int, SkinEntry] = {}
    if isinstance(payload, dict):
        for key, value in payload.items():
            if not isinstance(value, dict):
                continue
            entry = SkinEntry.from_json(value)
            if entry is None:
                try:
                    entry = SkinEntry(id=int(key), name=str(value.get("name") or ""))
                except (TypeError, ValueError):
                    continue
            out[entry.id] = entry
    elif isinstance(payload, list):
        for value in payload:
            if isinstance(value, dict):
                entry = SkinEntry.from_json(value)
                if entry is not None:
                    out[entry.id] = entry
    return out


def load_local(path: Path) -> Dict[int, str]:
    if not path.exists():
        return {}
    try:
        payload = json.loads(path.read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return {}
    if not isinstance(payload, dict):
        return {}
    out: Dict[int, str] = {}
    for key, value in payload.items():
        try:
            out[int(key)] = str(value)
        except (TypeError, ValueError):
            continue
    return out


@dataclass
class TableDiff:
    locale_dir: str
    added: int = 0
    changed: int = 0
    kept: int = 0
    dropped_in_source: list = field(default_factory=list)   # 客户端有、源没有
    table: Dict[int, str] = field(default_factory=dict)
    source_locale: str = ""

    @property
    def total(self) -> int:
        return len(self.table)

    @property
    def needs_write(self) -> bool:
        return self.added > 0 or self.changed > 0

    def as_dict(self) -> dict:
        return {
            "locale": self.locale_dir,
            "source_locale": self.source_locale,
            "added": self.added,
            "changed": self.changed,
            "kept": self.kept,
            "total": self.total,
            "client_only": len(self.dropped_in_source),
        }


def diff(local: Dict[int, str], source: Dict[int, SkinEntry], locale_dir: str) -> TableDiff:
    """源为准更新，客户端多出的保留。"""
    result = TableDiff(locale_dir=locale_dir)
    table: Dict[int, str] = {}

    for skin_id, entry in source.items():
        name = entry.name or local.get(skin_id, "")
        if not name:
            continue
        table[skin_id] = name
        if skin_id not in local:
            result.added += 1
        elif local[skin_id] != name:
            result.changed += 1
        else:
            result.kept += 1

    for skin_id, name in local.items():
        if skin_id in table:
            continue
        table[skin_id] = name                 # FR-010：不删客户端侧条目
        result.dropped_in_source.append(skin_id)
        result.kept += 1

    result.table = table
    return result


def serialise(table: Dict[int, str]) -> str:
    """与官方文件同形：键是十进制字符串，按数字升序，两空格缩进。"""
    ordered = {str(key): table[key] for key in sorted(table)}
    return json.dumps(ordered, ensure_ascii=False, indent=2)


def source_for(ctx, dir_name: str) -> "tuple[Optional[Dict[int, SkinEntry]], str, str]":
    """返回 (源表, 用到的 cdn locale, 失败原因)。"""
    last_error = ""
    for cdn_locale in paths_mod.cdn_locales_for(dir_name):
        url = sources_mod.SKINS_URL % cdn_locale
        try:
            payload = sources_mod.fetch_json(url)
        except Exception as exc:
            last_error = "%s: %s" % (type(exc).__name__, exc)
            continue
        parsed = parse_source(payload)
        if parsed:
            return parsed, cdn_locale, ""
        last_error = "the source answered but held no skins"
    return None, "", last_error or "no source answered"
