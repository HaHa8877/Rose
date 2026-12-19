"""Offline RST v5 localization experiment. No game or archive I/O."""
import re
import struct

import xxhash

MASK = (1 << 38) - 1


def _key(label: str) -> int:
    return xxhash.xxh3_64_intdigest(label.lower().encode("ascii")) & MASK


def preview_name(table: bytes, alias: str, skin_number: int) -> bytes:
    """Return an in-memory preview. The champion label is shared across UI surfaces.

    Pass a clean table of the intended language and a champion-relative skin number.
    Always start from that clean table when changing the selection.
    """
    if not re.fullmatch(r"[A-Za-z0-9_]+", alias):
        raise ValueError("invalid champion alias")
    if type(skin_number) is not int or not 0 <= skin_number < 1000:
        raise ValueError("expected a champion-relative skin number")
    if len(table) < 8 or table[:4] != b"RST\x05":
        raise ValueError("expected RST v5")
    count = struct.unpack_from("<I", table, 4)[0]
    start = 8 + count * 8
    if start > len(table):
        raise ValueError("truncated index")
    if not skin_number:
        return table

    champion = _key(f"game_character_displayname_{alias}")
    skin = _key(f"game_character_skin_displayname_{alias}_{skin_number}")
    found = {}
    for pos in range(8, start, 8):
        entry = struct.unpack_from("<Q", table, pos)[0]
        key = entry & MASK
        if key not in (champion, skin):
            continue
        if key in found:
            raise ValueError("ambiguous label")
        offset = entry >> 38
        at = start + offset
        end = table.find(b"\0", at)
        if end <= at or not table[at:end].decode("utf-8").strip():
            raise ValueError("missing or invalid label")
        found[key] = pos, offset
    if len(found) != 2:
        raise ValueError("champion or skin label unavailable")
    # Reuse the localized string without growing the table or replacing shared text.
    out = bytearray(table)
    struct.pack_into("<Q", out, found[champion][0], champion | (found[skin][1] << 38))
    return bytes(out)
