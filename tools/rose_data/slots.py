# -*- coding: utf-8 -*-
"""槽位池（T012）：只读自检 + 重建。

官方 1.6.3 的 `_internal\\injection\\wadalign\\host_slots.json`（240,466 B / 3,185 条）
是"可以借用的空槽位"清单，它里面的路径必须能在游戏当前 wad 里找到。游戏打补丁后
wad 变了，池子就可能过期——判据是**命中率**，不是 `generated` 的日期
（008 的教训：日期旧不等于失效）。

wad 的 TOC 起点因文件而异（主 wad 272 或 304、语言 wad 272），所以按 005 的算法
动态定位：在 0..1024 上按步长 16 试起点，取"连续合法条目最多"的那个。
"""

from __future__ import annotations

import json
import struct
from dataclasses import dataclass
from pathlib import Path
from typing import List, Optional, Set

ENTRY_SIZE = 32
FINE = 0.95
THIN = 0.50


def _try_toc(blob: bytes, start: int, size: int) -> int:
    """从 start 起连续解析出多少条合法条目。"""
    count = 0
    offset = start
    while offset + ENTRY_SIZE <= len(blob):
        _hash, data_off, csz, usz = struct.unpack_from("<QIII", blob, offset)
        if csz == 0 or usz == 0 or data_off < start or data_off + csz > size:
            break
        count += 1
        offset += ENTRY_SIZE
    return count


def toc_hashes(path: Path) -> Set[int]:
    """读一个 wad 的所有条目路径哈希；失败返回空集合。"""
    try:
        size = path.stat().st_size
        with path.open("rb") as handle:
            blob = handle.read(min(size, 1 << 22))   # 前 4 MB 足够覆盖 TOC
    except OSError:
        return set()
    if len(blob) < ENTRY_SIZE * 2:
        return set()

    best_start, best_count = 0, 0
    for start in range(0, min(1024, len(blob) - ENTRY_SIZE) + 1, 16):
        count = _try_toc(blob, start, size)
        if count > best_count:
            best_start, best_count = start, count
    if best_count < 4:
        return set()

    hashes: Set[int] = set()
    offset = best_start
    for _ in range(best_count):
        value, _data_off, csz, usz = struct.unpack_from("<QIII", blob, offset)
        if csz == 0 or usz == 0:
            break
        hashes.add(value & 0xFFFFFFFFFFFFFFFF)
        offset += ENTRY_SIZE
    return hashes


def path_hash(name: str) -> int:
    """与游戏一致的路径哈希：XXH64(小写路径, seed 0)。"""
    import xxhash

    normalised = name.replace("\\", "/").strip().lower()
    return xxhash.xxh64(normalised.encode("utf-8"), seed=0).intdigest()


@dataclass
class SlotPool:
    path: Path
    entries: List[str]
    generated: Optional[str]
    valid_ratio: float
    verdict: str

    def as_dict(self) -> dict:
        return {
            "path": str(self.path),
            "count": len(self.entries),
            "generated": self.generated,
            "valid_ratio": round(self.valid_ratio, 3),
            "verdict": self.verdict,
        }


def read_pool(path: Path) -> "tuple[List[str], Optional[str]]":
    if not path.exists():
        return [], None
    try:
        data = json.loads(path.read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return [], None
    if isinstance(data, list):                      # 纯数组形式
        return [str(x) for x in data], None
    if not isinstance(data, dict):
        return [], None
    slots = data.get("slots") or data.get("hosts") or []
    entries = [str(x) for x in slots] if isinstance(slots, list) else []
    generated = data.get("generated")
    return entries, (str(generated) if generated else None)


def verdict_of(ratio: float) -> str:
    if ratio >= FINE:
        return "fine"
    if ratio >= THIN:
        return "thin"
    return "rebuild"


def detect(ctx) -> SlotPool:
    """只读：把池里的路径逐个哈希，与游戏当前 wad 的条目集合求交。"""
    entries, generated = read_pool(ctx.slot_pool_path)
    if not entries:
        return SlotPool(ctx.slot_pool_path, [], generated, 0.0, "rebuild")

    available = toc_hashes(ctx.global_wad)
    if not available:
        # 读不到 wad 时不能谎称"过期"——那是 unknown，交给调用方报告
        return SlotPool(ctx.slot_pool_path, entries, generated, -1.0, "unknown")

    hits = 0
    for name in entries:
        try:
            if path_hash(name) in available:
                hits += 1
        except Exception:
            continue
    return SlotPool(ctx.slot_pool_path, entries, generated,
                    hits / float(len(entries)), verdict_of(hits / float(len(entries))))
