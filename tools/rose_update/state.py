# -*- coding: utf-8 -*-
"""本机状态：脏补丁、磁盘、游戏是否在跑（T007、T008）。

`applied.json` 存在即"补丁已写进游戏 wad"。它是上游 `patch.py` 写的记录：
`{version, bin_digest, skins, final_dir, applied_at, wads:[{game, size, toc_sha256}]}`。
只要记录里任一 wad 的 `toc_sha256` 与当前文件不符，就是 `orphaned`——游戏更新过，
补丁指向的槽位已经不属于那份 TOC，必须先还原再谈别的（FR-016）。
"""

from __future__ import annotations

import json
import os
import shutil
from dataclasses import dataclass, field
from pathlib import Path
from typing import List, Optional

from . import logs, wadread

DISK_THRESHOLD_GB = 0.30
GAME_PROCESSES = ("League of Legends.exe", "LeagueClientUx.exe", "LeagueClient.exe")


@dataclass
class WadRecord:
    game: str
    size: Optional[int] = None
    toc_sha256: Optional[str] = None
    exists: bool = False
    size_ok: bool = False
    toc_ok: Optional[bool] = None   # None = 没得比

    def as_dict(self) -> dict:
        return {
            "game": self.game,
            "size": self.size,
            "toc_sha256": self.toc_sha256,
            "exists": self.exists,
            "size_ok": self.size_ok,
            "toc_ok": self.toc_ok,
        }


@dataclass
class DirtyState:
    verdict: str = "clean"           # clean | applied | orphaned
    applied_at: Optional[float] = None
    skins: List[str] = field(default_factory=list)
    final_dir: Optional[str] = None
    wads: List[WadRecord] = field(default_factory=list)
    detail: str = ""

    def as_dict(self) -> dict:
        return {
            "verdict": self.verdict,
            "applied_at": self.applied_at,
            "skins": self.skins,
            "final_dir": self.final_dir,
            "wads": [w.as_dict() for w in self.wads],
            "detail": self.detail,
        }


def _records(document: dict) -> List[WadRecord]:
    out: List[WadRecord] = []
    for row in document.get("wads") or []:
        if isinstance(row, dict):
            out.append(
                WadRecord(
                    game=str(row.get("game") or ""),
                    size=row.get("size"),
                    toc_sha256=row.get("toc_sha256"),
                )
            )
    return out


def detect(data_dir: Path) -> DirtyState:
    record = data_dir / "wadalign" / "applied.json"
    if not record.exists():
        return DirtyState(verdict="clean", detail="no applied record")
    try:
        document = json.loads(record.read_text(encoding="utf-8"))
    except (OSError, ValueError) as exc:
        logs.failed("update", "read applied record", exc)
        return DirtyState(verdict="orphaned", detail="applied.json cannot be read")

    state = DirtyState(
        verdict="applied",
        applied_at=document.get("applied_at"),
        skins=list(document.get("skins") or []),
        final_dir=document.get("final_dir") or None,
        wads=_records(document),
        detail="record present",
    )
    if not state.wads:
        state.detail = "record present, no wad list (cannot verify)"
        return state

    broken = []
    for wad in state.wads:
        path = Path(wad.game)
        wad.exists = path.is_file()
        if not wad.exists:
            broken.append("%s is gone" % path.name)
            continue
        actual_size = path.stat().st_size
        wad.size_ok = wad.size is None or actual_size == wad.size
        if wad.toc_sha256:
            try:
                wad.toc_ok = wadread.toc_id(path) == wad.toc_sha256
            except (OSError, ValueError) as exc:
                logs.failed("update", "read table of contents of %s" % path.name, exc)
                wad.toc_ok = False
        if not wad.size_ok or wad.toc_ok is False:
            broken.append("%s changed since the patch" % path.name)

    if broken:
        state.verdict = "orphaned"
        state.detail = "; ".join(broken[:3])
    else:
        state.detail = "%d wad(s) still as the patch left them" % len(state.wads)
    return state


def free_bytes(path: Path) -> int:
    try:
        return shutil.disk_usage(str(path)).free
    except OSError:
        return 0


def game_running() -> Optional[str]:
    """返回进程名（不带 .exe），没在跑返回 None。"""
    try:
        import ctypes

        kernel = ctypes.windll.kernel32
        snapshot = kernel.CreateToolhelp32Snapshot(2, 0)  # TH32CS_SNAPPROCESS
        if not snapshot or snapshot == -1:
            return None

        class PROCESSENTRY32(ctypes.Structure):
            _fields_ = [
                ("dwSize", ctypes.c_uint32),
                ("cntUsage", ctypes.c_uint32),
                ("th32ProcessID", ctypes.c_uint32),
                ("th32DefaultHeapID", ctypes.c_void_p),
                ("th32ModuleID", ctypes.c_uint32),
                ("cntThreads", ctypes.c_uint32),
                ("th32ParentProcessID", ctypes.c_uint32),
                ("pcPriClassBase", ctypes.c_long),
                ("dwFlags", ctypes.c_uint32),
                ("szExeFile", ctypes.c_char * 260),
            ]

        entry = PROCESSENTRY32()
        entry.dwSize = ctypes.sizeof(PROCESSENTRY32)
        try:
            more = kernel.Process32First(snapshot, ctypes.byref(entry))
            while more:
                name = entry.szExeFile.decode("mbcs", "replace")
                if name in GAME_PROCESSES:
                    return name[:-4]
                more = kernel.Process32Next(snapshot, ctypes.byref(entry))
        finally:
            kernel.CloseHandle(snapshot)
    except OSError:
        return None
    return None
