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
    # (variantId, name) for every chroma and form, so the window can offer them one by one
    # instead of only telling the player how many there are.
    variant_items: tuple = ()

    def to_json(self) -> dict:
        return {
            "championId": self.champion_id,
            "champion": self.champion_key,
            "skinId": self.skin_id,
            "name": self.name,
            "downloaded": self.downloaded,
            "variants": self.variants,
            "isDefault": self.is_default,
            "variantItems": [[vid, vname] for vid, vname in self.variant_items],
        }


def full_skin_id(champion_id: int, skin_number: int) -> int:
    """The id the game uses: ``champId * 1000 + skinNumber`` (a chroma's number is its own).

    The catalogue keys skins by that short number because that is how the game files name them;
    everything on disk, in the injector and in the client uses the full id.
    """
    return int(champion_id) * 1000 + int(skin_number)


def _downloaded(skins_root: str, champion_id: int, skin_number: int) -> bool:
    full = full_skin_id(champion_id, skin_number)
    path = os.path.join(skins_root, str(champion_id), str(full), f"{full}.fantome")
    return os.path.isfile(path)


def is_downloaded(skins_root: str, champion_id: int, skin_number: int) -> bool:
    """Whether this exact package (a skin or one of its chromas) is already on disk."""
    return _downloaded(skins_root, champion_id, skin_number)


def build_rows(snapshot: CatalogSnapshot, skins_root: str,
               champion_ids: Optional[Dict[str, int]] = None,
               names: Optional[Dict[int, str]] = None) -> List[SkinRow]:
    """One row per skin, champions in catalogue order, skins by id.

    A champion whose name we cannot map to a game id is skipped: without the id we cannot
    build a download path or tell the injector what to look for, so a row for it would be a
    button that cannot work.

    `names` holds the client's own names (see `skinlib.names`); the catalogue's English name
    stands in wherever the client has nothing to say, so a row never disappears or blanks.
    """
    ids = champion_ids or {}
    localised = names or {}
    rows: List[SkinRow] = []

    for key in sorted(snapshot.champions):
        entry = snapshot.champions[key]
        champion_id = entry.champion_id or ids.get(key.lower(), 0)
        if not champion_id:
            continue
        for skin_id in sorted(entry.skins):
            skin = entry.skins[skin_id]
            items = tuple(
                (v.variant_id, v.name)
                for v in list(skin.chromas) + list(skin.forms)
            )
            rows.append(SkinRow(
                champion_id=champion_id,
                champion_key=key,
                skin_id=skin_id,
                name=localised.get(full_skin_id(champion_id, skin_id)) or skin.name,
                downloaded=_downloaded(skins_root, champion_id, skin_id),
                variants=len(items),
                is_default=skin.is_default,
                variant_items=items,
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
