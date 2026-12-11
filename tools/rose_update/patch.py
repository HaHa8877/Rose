# -*- coding: utf-8 -*-
"""补丁号与语言（T005）。

补丁号：`LeagueClient.exe` 的文件版本四段，取前两段（实测 16.24.847.876 → 16.24）。
语言：**显式取值**（D7）——命令行 `--locale`，其次 `config.ini` 的 `locale`；
两者都没有就返回 None 并说明原因，绝不从"目录里有几个语言 wad"去猜
（上游 build.py:1236 就是这么猜的，结果把英文台词写进 zh_CN，见 research R6）。
"""

from __future__ import annotations

import ctypes
import struct
from dataclasses import dataclass, field
from pathlib import Path
from typing import List, Optional

from . import paths as paths_mod


class _FixedFileInfo(ctypes.Structure):
    _fields_ = [
        ("dwSignature", ctypes.c_uint32),
        ("dwStrucVersion", ctypes.c_uint32),
        ("dwFileVersionMS", ctypes.c_uint32),
        ("dwFileVersionLS", ctypes.c_uint32),
        ("dwProductVersionMS", ctypes.c_uint32),
        ("dwProductVersionLS", ctypes.c_uint32),
        ("dwFileFlagsMask", ctypes.c_uint32),
        ("dwFileFlags", ctypes.c_uint32),
        ("dwFileOS", ctypes.c_uint32),
        ("dwFileType", ctypes.c_uint32),
        ("dwFileSubtype", ctypes.c_uint32),
        ("dwFileDateMS", ctypes.c_uint32),
        ("dwFileDateLS", ctypes.c_uint32),
    ]


def executable_version(exe: Path) -> Optional[str]:
    """`16.24.847.876`，读不到返回 None（Rose.exe 就是读不到的）。"""
    try:
        size = ctypes.windll.version.GetFileVersionInfoSizeW(str(exe), None)
        if not size:
            return None
        buffer = ctypes.create_string_buffer(size)
        if not ctypes.windll.version.GetFileVersionInfoW(str(exe), 0, size, buffer):
            return None
        pointer = ctypes.c_void_p()
        length = ctypes.c_uint()
        if not ctypes.windll.version.VerQueryValueW(
            buffer, "\\", ctypes.byref(pointer), ctypes.byref(length)
        ):
            return None
        info = ctypes.cast(pointer, ctypes.POINTER(_FixedFileInfo)).contents
        return "%d.%d.%d.%d" % (
            info.dwFileVersionMS >> 16,
            info.dwFileVersionMS & 0xFFFF,
            info.dwFileVersionLS >> 16,
            info.dwFileVersionLS & 0xFFFF,
        )
    except OSError:
        return None


def patch_of(version: Optional[str]) -> Optional[str]:
    """前两段就是补丁号；协议版本变化时才需要三段。"""
    if not version:
        return None
    parts = version.split(".")
    if len(parts) < 2:
        return version
    return "%s.%s" % (parts[0], parts[1])


def client_executable(game_dir: Path) -> Optional[Path]:
    """客户端 exe：游戏目录本身，或它的上一级（WeGame 与官方两种布局）。"""
    for candidate in (
        game_dir.parent / "LeagueClient" / "LeagueClient.exe",
        game_dir / "LeagueClient.exe",
        game_dir.parent / "LeagueClient.exe",
    ):
        if candidate.exists():
            return candidate
    return None


@dataclass
class PatchState:
    """`data-model.md` 的 PatchState。"""

    patch: Optional[str] = None
    client_version: Optional[str] = None
    client_exe: Optional[str] = None
    locale: Optional[str] = None
    locale_source: Optional[str] = None
    locale_wads: List[str] = field(default_factory=list)
    configured_locale: Optional[str] = None

    def as_dict(self) -> dict:
        return {
            "patch": self.patch,
            "client_version": self.client_version,
            "client_exe": self.client_exe,
            "locale": self.locale,
            "locale_source": self.locale_source,
            "locale_wads": self.locale_wads,
        }


def detect(ctx: paths_mod.Ctx, locale_arg: Optional[str] = None) -> PatchState:
    state = PatchState()
    exe = client_executable(ctx.game_dir)
    if exe is not None:
        state.client_exe = str(exe)
        state.client_version = executable_version(exe)
        state.patch = patch_of(state.client_version)

    cp = ctx.config()
    configured = None
    for section in ("general", "General", "rose", "Rose"):
        if cp.has_option(section, "locale"):
            configured = (cp.get(section, "locale") or "").strip() or None
            break
    state.configured_locale = configured

    if locale_arg:
        state.locale, state.locale_source = locale_arg, "command line"
    elif configured:
        state.locale, state.locale_source = configured, "config.ini"
    else:
        state.locale, state.locale_source = None, "not configured"

    # 这个英雄/全局实际存在几个语言 wad，只作为**提示**，不参与 locale 决定
    champions = ctx.final_dir / "Champions"
    if champions.is_dir():
        found = sorted({p.name.split(".")[-3] for p in champions.glob("*.*.wad.client")})
        state.locale_wads = found
    return state
