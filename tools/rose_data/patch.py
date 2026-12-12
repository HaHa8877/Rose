# -*- coding: utf-8 -*-
"""补丁号与本地数据指纹（T004）。

补丁号：`LeagueClient.exe` 的文件版本四段取前两段（实测 16.24.847.876 → 16.24）。
数据源补丁号：`content-metadata.json` 的 `version` 形如
`16.24.8469498+branch.releases-16-24.content.release`，取 `+` 前的前两段。

官方 1.6.3 **不记录自己的补丁号**：`hash_updater_state.json` 只有九个 ETag
（`{"etags": {"hashes.game.txt.0": "W/\"feff77…\""}}`），`host_slots.json` 只有
`generated: 2026-12-09` 这个日期。所以内置补丁号一律 `unknown`，新鲜度改用
"内容指纹 vs 源指纹"，不靠 mtime（FR-007）。
"""

from __future__ import annotations

import ctypes
import json
from dataclasses import dataclass
from pathlib import Path
from typing import Dict, Optional

from . import paths as paths_mod

HASH_PARTS = tuple("hashes.game.txt.%d" % i for i in range(9))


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
    """`16.24.847.876`；读不到返回 None（`Rose.exe` 就是读不到的）。"""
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
    """前两段就是补丁号。"""
    if not version:
        return None
    parts = version.split(".")
    if len(parts) < 2:
        return version
    return "%s.%s" % (parts[0], parts[1])


def client_executable(game_dir: Path) -> Optional[Path]:
    """客户端 exe：WeGame 与官方两种布局都试。"""
    for candidate in (
        game_dir.parent / "LeagueClient" / "LeagueClient.exe",
        game_dir / "LeagueClient.exe",
        game_dir.parent / "LeagueClient.exe",
        game_dir.parent / "英雄联盟" / "LeagueClient" / "LeagueClient.exe",
    ):
        if candidate.exists():
            return candidate
    return None


def content_patch(version: Optional[str]) -> Optional[str]:
    """`16.24.8469498+branch…` → `16.24`。"""
    if not version:
        return None
    head = version.split("+", 1)[0].strip()
    return patch_of(head)


def _tuple(text: Optional[str]):
    if not text:
        return None
    try:
        return tuple(int(part) for part in text.split("."))
    except ValueError:
        return None


def compare(client: Optional[str], content: Optional[str]) -> str:
    """`same` / `client_ahead` / `data_ahead` / `unknown`。"""
    left, right = _tuple(client), _tuple(content)
    if left is None or right is None:
        return "unknown"
    if left == right:
        return "same"
    return "client_ahead" if left > right else "data_ahead"


def hash_etags(ctx: "paths_mod.Ctx") -> Dict[str, str]:
    """读官方 1.6.3 已经存下的九个 ETag；读不到返回空字典。"""
    path = ctx.hash_state_path
    if not path.exists():
        return {}
    try:
        data = json.loads(path.read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return {}
    etags = data.get("etags") if isinstance(data, dict) else None
    if not isinstance(etags, dict):
        return {}
    return {str(k): str(v) for k, v in etags.items()}


@dataclass
class PatchState:
    """补丁三态。`built_patch` 官方没有，通常 None。"""

    client_version: Optional[str]
    client_patch: Optional[str]
    content_version: Optional[str]
    content_patch: Optional[str]
    built_patch: Optional[str]
    verdict: str
    hash_etags: Dict[str, str]

    def as_dict(self) -> dict:
        return {
            "client_version": self.client_version,
            "client_patch": self.client_patch,
            "content_version": self.content_version,
            "content_patch": self.content_patch,
            "built_patch": self.built_patch,
            "verdict": self.verdict,
            "hash_etags": len(self.hash_etags),
        }


def detect(ctx: "paths_mod.Ctx", content_version: Optional[str] = None) -> PatchState:
    """客户端版本来自实际安装路径（FR-006），内容版本由调用方从数据源取。"""
    exe = client_executable(ctx.game_dir)
    client_version = executable_version(exe) if exe else None
    client = patch_of(client_version)
    content = content_patch(content_version)
    return PatchState(
        client_version=client_version,
        client_patch=client,
        content_version=content_version,
        content_patch=content,
        built_patch=None,
        verdict=compare(client, content),
        hash_etags=hash_etags(ctx),
    )
