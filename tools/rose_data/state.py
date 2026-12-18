# -*- coding: utf-8 -*-
"""运行环境探测（T006）：游戏是否在跑、磁盘、上次是否留下残局。

游戏在跑就拒绝写入（FR-015）。判据是进程名，不是窗口标题——窗口标题
随语言变化，进程名不变。
"""

from __future__ import annotations

import ctypes
import json
import shutil
from dataclasses import dataclass
from pathlib import Path
from typing import Optional

TH32CS_SNAPPROCESS = 0x2
INVALID_HANDLE = ctypes.c_void_p(-1).value

GAME_PROCESSES = (
    "League of Legends.exe",
    "LeagueClientUx.exe",
    "LeagueClient.exe",
    "Rose.exe",
)

DISK_THRESHOLD_GB = 0.30


class _PROCESSENTRY32W(ctypes.Structure):
    _fields_ = [
        ("dwSize", ctypes.c_uint32),
        ("cntUsage", ctypes.c_uint32),
        ("th32ProcessID", ctypes.c_uint32),
        ("th32DefaultHeapID", ctypes.POINTER(ctypes.c_ulong)),
        ("th32ModuleID", ctypes.c_uint32),
        ("cntThreads", ctypes.c_uint32),
        ("th32ParentProcessID", ctypes.c_uint32),
        ("pcPriClassBase", ctypes.c_long),
        ("dwFlags", ctypes.c_uint32),
        ("szExeFile", ctypes.c_wchar * 260),
    ]


def running_processes() -> list:
    """当前在跑的、与写入冲突的进程名。"""
    found = []
    try:
        kernel32 = ctypes.windll.kernel32
        snapshot = kernel32.CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0)
        if snapshot == INVALID_HANDLE or snapshot == 0:
            return found
        try:
            entry = _PROCESSENTRY32W()
            entry.dwSize = ctypes.sizeof(entry)
            ok = kernel32.Process32FirstW(snapshot, ctypes.byref(entry))
            while ok:
                name = entry.szExeFile
                if name in GAME_PROCESSES and name not in found:
                    found.append(name)
                ok = kernel32.Process32NextW(snapshot, ctypes.byref(entry))
        finally:
            kernel32.CloseHandle(snapshot)
    except OSError:
        pass
    return found


def game_running() -> Optional[str]:
    """返回第一个在跑的相关进程名，没有则 None。"""
    procs = running_processes()
    return procs[0] if procs else None


def free_bytes(path: Path) -> int:
    """可用空间；路径不存在时退到它的上一级。"""
    probe = path
    while True:
        try:
            return shutil.disk_usage(str(probe)).free
        except OSError:
            if probe.parent == probe:
                return 0
            probe = probe.parent


UPGRADE_WINDOW_S = 120


def upgrading(final_dir: Path) -> Optional[str]:
    """客户端正在往 `DATA\\FINAL` 写字时返回一句说明，否则 None。

    判据只有一条：某个 wad 的 mtime 落在最近 120 秒内。升级中的客户端会成批
    重写这些 wad，而平时它们只在打补丁那一刻变；用 mtime 是因为要判的是"文件
    正在变"，不是"数据是否新鲜"（后者按 FR-007 走内容哈希）。
    """
    import time

    if not final_dir.exists():
        return None
    now = time.time()
    for path in final_dir.glob("*.wad.client"):
        try:
            age = now - path.stat().st_mtime
        except OSError:
            continue
        if age < UPGRADE_WINDOW_S:
            return "%s was written %.0f s ago" % (path.name, age)
    return None


@dataclass
class RunState:
    last_run: Optional[str]
    last_completed: bool
    residual: str            # none | interrupted

    def as_dict(self) -> dict:
        return {"last_run": self.last_run, "last_completed": self.last_completed,
                "residual": self.residual}


def latest_batch(backup_root: Path) -> Optional[Path]:
    if not backup_root.exists():
        return None
    batches = sorted((p for p in backup_root.iterdir() if p.is_dir() and not p.name.startswith(".pending-")), reverse=True)
    return batches[0] if batches else None


def residual(backup_root: Path) -> RunState:
    """有批次但 manifest 里没有 `completed_at` = 上次被打断。"""
    batch = latest_batch(backup_root)
    if batch is None:
        return RunState(None, True, "none")
    manifest = batch / "manifest.json"
    if not manifest.exists():
        return RunState(batch.name, False, "interrupted")
    try:
        data = json.loads(manifest.read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return RunState(batch.name, False, "interrupted")
    completed = bool(data.get("completed_at")) if isinstance(data, dict) else False
    return RunState(batch.name, completed, "none" if completed else "interrupted")
