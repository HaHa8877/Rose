# -*- coding: utf-8 -*-
"""WAD 只读访问（008 基元的底座）。

格式（本机 16.24 客户端实测，与上游 WadAlign 常量一致）：
- 0..267 是 268 字节不透明头；
- 268 处 u32 = 条目数；TOC 从 272 开始；
- 每条 32 字节：`u64 hash | u32 off | u32 csz | u32 usz | u32 type | u64 checksum`；
- 名字哈希 = `xxh64(lower(path))`，seed 0。

只需要"读"，不写。写游戏 wad 是 IV-a 的例外，由上游 patch.py 负责。
"""

from __future__ import annotations

import hashlib
import struct
from dataclasses import dataclass
from pathlib import Path
from typing import List, Optional

HEADER_SIZE = 272
ENTRY_SIZE = 32
COUNT_OFFSET = 268


@dataclass
class Entry:
    path_hash: int
    offset: int
    csize: int
    usize: int
    kind: int
    checksum: int


def path_hash(name: str) -> int:
    import xxhash

    return xxhash.xxh64(name.lower().replace("\\", "/").encode("utf-8"), seed=0).intdigest()


def read_head_and_toc(path: Path) -> tuple:
    """返回 (header:bytes, toc:bytes)，两者合起来的 sha256 就是 TOC 身份。"""
    with open(path, "rb") as f:
        header = f.read(HEADER_SIZE)
        if len(header) < HEADER_SIZE:
            raise ValueError("%s is too short to be a wad" % path.name)
        count = struct.unpack_from("<I", header, COUNT_OFFSET)[0]
        toc = f.read(count * ENTRY_SIZE)
        if len(toc) != count * ENTRY_SIZE:
            raise ValueError("%s: table of contents is short" % path.name)
    return header, toc


def toc_id(path: Path) -> str:
    header, toc = read_head_and_toc(path)
    return hashlib.sha256(header + toc).hexdigest()


def entries(path: Path) -> List[Entry]:
    header, toc = read_head_and_toc(path)
    count = len(toc) // ENTRY_SIZE
    out = []
    for i in range(count):
        out.append(Entry(*struct.unpack_from("<QIIIIQ", toc, i * ENTRY_SIZE)))
    return out


def entry_count(path: Path) -> int:
    with open(path, "rb") as f:
        header = f.read(HEADER_SIZE)
    if len(header) < HEADER_SIZE:
        return 0
    return struct.unpack_from("<I", header, COUNT_OFFSET)[0]


def has_path(path: Path, name: str) -> bool:
    """这个 wad 里有没有某个条目（按名字哈希）。"""
    want = path_hash(name)
    with open(path, "rb") as f:
        header = f.read(HEADER_SIZE)
        if len(header) < HEADER_SIZE:
            return False
        count = struct.unpack_from("<I", header, COUNT_OFFSET)[0]
        for i in range(count):
            chunk = f.read(ENTRY_SIZE)
            if len(chunk) != ENTRY_SIZE:
                return False
            if struct.unpack_from("<Q", chunk, 0)[0] == want:
                return True
    return False


def describe(path: Path) -> dict:
    """给报告用的概览。"""
    info = {"wad": path.name, "bytes": path.stat().st_size, "entries": 0, "toc": None}
    try:
        info["entries"] = entry_count(path)
        info["toc"] = toc_id(path)[:16]
    except (OSError, ValueError):
        pass
    return info


def find_entry(path: Path, name: str) -> Optional[Entry]:
    want = path_hash(name)
    for e in entries(path):
        if e.path_hash == want:
            return e
    return None
