"""What the catalogue window shows.

The list is built from the remote catalogue and the packages on disk, never from a scan of
the library: a champion has to appear even when nothing is downloaded yet, and a row has to
know whether its package is already here so the button can say "use" instead of "download".

Kept free of Tk so it can be tested without a display.
"""

from __future__ import annotations

import os
from dataclasses import dataclass
from typing import Dict, Iterable, List, Optional, Sequence

from .catalog import CatalogSnapshot, SkinEntry


@dataclass(frozen=True)
class SkinRow:
    champion_id: int
    champion_key: str
    skin_id: int
    name: str
    downloaded: bool
    variants: int          # chromas + forms, for the "12 variants" hint
    is_default: bool

    def to_json(self) -> dict:
        return {
            "championId": self.champion_id,
            "champion": self.champion_key,
            "skinId": self.skin_id,
            "name": self.name,
            "downloaded": self.downloaded,
            "variants": self.variants,
            "isDefault": self.is_default,
        }


def _downloaded(skins_root: str, champion_id: int, skin_id: int) -> bool:
    path = os.path.join(skins_root, str(champion_id), str(skin_id), f"{skin_id}.fantome")
    return os.path.isfile(path)


def build_rows(snapshot: CatalogSnapshot, skins_root: str,
               champion_ids: Optional[Dict[str, int]] = None) -> List[SkinRow]:
    """One row per skin, champions in catalogue order, skins by id.

    A champion whose name we cannot map to a game id is skipped: without the id we cannot
    build a download path or tell the injector what to look for, so a row for it would be a
    button that cannot work.
    """
    ids = champion_ids or {}
    rows: List[SkinRow] = []

    for key in sorted(snapshot.champions):
        entry = snapshot.champions[key]
        champion_id = entry.champion_id or ids.get(key.lower(), 0)
        if not champion_id:
            continue
        for skin_id in sorted(entry.skins):
            skin = entry.skins[skin_id]
            rows.append(SkinRow(
                champion_id=champion_id,
                champion_key=key,
                skin_id=skin_id,
                name=skin.name,
                downloaded=_downloaded(skins_root, champion_id, skin_id),
                variants=len(skin.chromas) + len(skin.forms),
                is_default=skin.is_default,
            ))
    return rows


def search(rows: Sequence[SkinRow], text: str) -> List[SkinRow]:
    """Case-insensitive substring over champion and skin name; empty text keeps everything."""
    needle = (text or "").strip().lower()
    if not needle:
        return list(rows)
    return [r for r in rows if needle in r.name.lower() or needle in r.champion_key.lower()]


def champions(rows: Sequence[SkinRow]) -> List[dict]:
    """The left-hand list: one entry per champion with its skin count and download count."""
    seen: Dict[int, dict] = {}
    for r in rows:
        slot = seen.setdefault(r.champion_id, {
            "championId": r.champion_id,
            "champion": r.champion_key,
            "skins": 0,
            "downloaded": 0,
        })
        slot["skins"] += 1
        if r.downloaded:
            slot["downloaded"] += 1
    return sorted(seen.values(), key=lambda d: d["champion"].lower())


def summary(rows: Iterable[SkinRow]) -> dict:
    rows = list(rows)
    return {
        "skins": len(rows),
        "downloaded": sum(1 for r in rows if r.downloaded),
        "champions": len({r.champion_id for r in rows}),
    }
