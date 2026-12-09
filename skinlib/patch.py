"""Which patch the player's own client runs, read from the install.

The catalogue says which patch its packages were built for. The client knows its own
version only through the LCU, which needs the client running - and the window is exactly
the place the player looks at while the client is still closed. The same number sits in
the executable's version resource, which can be read from the file, so the window can say
"these differ" without asking anyone.

Nothing here touches the network and nothing runs the game: only `GetFileVersionInfo`,
which reads a resource out of a file on disk.
"""

from __future__ import annotations

import ctypes
import os
from typing import Optional, Tuple

#: Where each install layout keeps an executable that carries the patch number.
#: WeGame puts the client in `<...>\LeagueClient` and the game in `<...>\Game`; the
#: official launcher uses the same shape one level up from the client folder.
_CANDIDATES = (
    ("LeagueClient.exe",),
    ("LeagueClientUx.exe",),
    ("Game", "League of Legends.exe"),
    ("..", "Game", "League of Legends.exe"),
)


class _FixedFileInfo(ctypes.Structure):
    _fields_ = [
        ("dwSignature", ctypes.c_ulong),
        ("dwStrucVersion", ctypes.c_ulong),
        ("dwFileVersionMS", ctypes.c_ulong),
        ("dwFileVersionLS", ctypes.c_ulong),
        ("dwProductVersionMS", ctypes.c_ulong),
        ("dwProductVersionLS", ctypes.c_ulong),
        ("dwFileFlagsMask", ctypes.c_ulong),
        ("dwFileFlags", ctypes.c_ulong),
        ("dwFileOS", ctypes.c_ulong),
        ("dwFileType", ctypes.c_ulong),
        ("dwFileSubtype", ctypes.c_ulong),
        ("dwFileDateMS", ctypes.c_ulong),
        ("dwFileDateLS", ctypes.c_ulong),
    ]


def version_of_executable(path: str) -> Optional[Tuple[int, int, int, int]]:
    """The four numbers in the file's version resource, or None when it has none."""
    if os.name != "nt" or not path or not os.path.isfile(path):
        return None
    try:
        api = ctypes.windll.version
        size = api.GetFileVersionInfoSizeW(str(path), None)
        if not size:
            return None
        buffer = ctypes.create_string_buffer(size)
        if not api.GetFileVersionInfoW(str(path), 0, size, buffer):
            return None
        pointer = ctypes.c_void_p()
        length = ctypes.c_uint()
        if not api.VerQueryValueW(buffer, "\\", ctypes.byref(pointer), ctypes.byref(length)):
            return None
        if not length.value:
            return None
        info = ctypes.cast(pointer, ctypes.POINTER(_FixedFileInfo)).contents
        ms, ls = info.dwFileVersionMS, info.dwFileVersionLS
        return (ms >> 16 & 0xFFFF, ms & 0xFFFF, ls >> 16 & 0xFFFF, ls & 0xFFFF)
    except Exception:
        return None


def patch_of(version: Optional[Tuple[int, int, int, int]]) -> Optional[str]:
    """`16.23.844.8884` is both patch and build; the player only knows `16.23`."""
    if not version:
        return None
    major, minor = version[0], version[1]
    if major <= 0:
        return None
    return "%d.%d" % (major, minor)


def executable_for(league_path: str) -> Optional[str]:
    """The first executable under `league_path` that exists, so the caller can name it in a log."""
    if not league_path:
        return None
    for parts in _CANDIDATES:
        candidate = os.path.normpath(os.path.join(league_path, *parts))
        if os.path.isfile(candidate):
            return candidate
    return None


def client_patch(league_path: str) -> Optional[Tuple[str, str]]:
    """`(patch, executable)` for the install at `league_path`, or None when it cannot be read."""
    executable = executable_for(league_path)
    if not executable:
        return None
    patch = patch_of(version_of_executable(executable))
    if not patch:
        return None
    return (patch, executable)


def describe(catalogue_patch: Optional[str], league_path: str) -> Tuple[str, bool]:
    """The line for the header, and whether it should be flagged.

    A catalogue one patch ahead is normal - packages are published before the client
    updates - so a difference is worth showing but not worth blocking the pick with.
    """
    local = client_patch(league_path)
    if catalogue_patch and local:
        if local[0] == catalogue_patch:
            return ("目录版本 %s · 客户端 %s" % (catalogue_patch, local[0]), False)
        return ("目录版本 %s · 客户端 %s（版本不同，皮肤可能对不上）" % (catalogue_patch, local[0]), True)
    if catalogue_patch:
        return ("目录版本 %s · 客户端版本未知" % catalogue_patch, False)
    if local:
        return ("客户端 %s" % local[0], False)
    return ("", False)
