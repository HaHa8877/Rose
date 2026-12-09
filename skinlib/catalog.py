"""The catalogue: one JSON file from the repository, parsed into something we can draw.

Nothing here downloads skin packages, and nothing here touches the local skin folder. The
catalogue says *what exists*; the downloader decides what to fetch.
"""

from __future__ import annotations

import json
import os
import time
from dataclasses import dataclass, field
from typing import Dict, List, Optional, Tuple

from . import source

#: How old a snapshot may be before a background refresh is worth doing.
SNAPSHOT_TTL_S = 24 * 60 * 60


@dataclass(frozen=True)
class Variant:
    """A chroma or a form: a package that lives in a subdirectory of its parent."""

    variant_id: int
    name: str
    package_path: str


@dataclass(frozen=True)
class SkinEntry:
    skin_id: int
    name: str
    package_path: str
    chromas: Tuple[Variant, ...] = ()
    forms: Tuple[Variant, ...] = ()

    @property
    def is_default(self) -> bool:
        """True for the champion's own skin, which is never a download."""
        return self.skin_id % 1000 == 0


@dataclass(frozen=True)
class ChampionEntry:
    key: str
    champion_id: int
    skins: Dict[int, SkinEntry] = field(default_factory=dict)

    def ordered(self) -> List[SkinEntry]:
        """Skins in id order, default first — the order the UI draws them in."""
        return [self.skins[k] for k in sorted(self.skins)]


@dataclass(frozen=True)
class CatalogSnapshot:
    collection: str
    patch: str
    champions: Dict[str, ChampionEntry]
    raw_bytes: int
    fetched_at: float
    etag: Optional[str] = None
    skipped: int = 0

    def champion(self, name: str) -> Optional[ChampionEntry]:
        if not name:
            return None
        lowered = name.lower()
        for key, entry in self.champions.items():
            if key.lower() == lowered:
                return entry
        return None

    def skin(self, champion_name: str, skin_id: int) -> Optional[SkinEntry]:
        entry = self.champion(champion_name)
        if entry is None:
            return None
        return entry.skins.get(int(skin_id))

    def skin_count(self) -> int:
        return sum(len(c.skins) for c in self.champions.values())


# --------------------------------------------------------------------------------------
# Champion ids
# --------------------------------------------------------------------------------------


def load_champion_ids(path: str) -> Dict[str, int]:
    """Read ``champions.json``: lowercase alias -> numeric champion id.

    The file the injector already ships has 261 aliases (including 88 ``jade_*`` ones for the
    classic collection). Using it keeps one source of truth for "which number is this champion".
    """
    with open(path, "r", encoding="utf-8") as handle:
        raw = json.load(handle)
    out: Dict[str, int] = {}
    for alias, value in raw.items():
        try:
            out[str(alias).lower()] = int(value)
        except (TypeError, ValueError):
            continue
    return out


def resolve_champion(catalog_key: str, champion_ids: Dict[str, int]) -> Optional[int]:
    """Turn a catalogue key into a champion id, or None when the two lists disagree.

    Catalogue keys are display names (``MonkeyKing``, ``Nunu``); the id file is lowercase.
    """
    return champion_ids.get(str(catalog_key or "").lower())


# --------------------------------------------------------------------------------------
# Parsing
# --------------------------------------------------------------------------------------


def parse_index(data: bytes, collection: str = "skins", champion_ids: Optional[Dict[str, int]] = None) -> CatalogSnapshot:
    """Parse one catalogue file.

    A champion or a skin that does not look right is skipped and counted, never fatal: the
    catalogue is somebody else's file and half of it is still useful.
    """
    document = json.loads(data.decode("utf-8-sig"))
    patch = str(document.get("patch") or "")
    champions_raw = document.get("champions") or {}
    ids = champion_ids if champion_ids is not None else {}

    champions: Dict[str, ChampionEntry] = {}
    skipped = 0
    for key, body in champions_raw.items():
        if not isinstance(body, dict):
            skipped += 1
            continue
        champion_id = resolve_champion(key, ids)
        if champion_id is None:
            skipped += 1
            continue
        try:
            skins = _parse_skins(key, body)
        except Exception:
            skipped += 1
            continue
        champions[key] = ChampionEntry(key=key, champion_id=champion_id, skins=skins)

    return CatalogSnapshot(
        collection=collection,
        patch=patch,
        champions=champions,
        raw_bytes=len(data),
        fetched_at=time.time(),
        skipped=skipped,
    )


def _parse_skins(champion_key: str, body: dict) -> Dict[int, SkinEntry]:
    skins_raw = body.get("skins") or {}
    chromas_raw = body.get("chromas") or {}
    forms_raw = body.get("forms") or {}

    out: Dict[int, SkinEntry] = {}
    for skin_id_text, display in skins_raw.items():
        try:
            skin_id = int(skin_id_text)
        except (TypeError, ValueError):
            continue
        name = str(display or "").strip()
        if not name:
            continue
        variants_chroma = _parse_variants(chromas_raw.get(skin_id_text) or chromas_raw.get(str(skin_id)), champion_key, name)
        variants_form = _parse_variants(forms_raw.get(skin_id_text) or forms_raw.get(str(skin_id)), champion_key, name)
        out[skin_id] = SkinEntry(
            skin_id=skin_id,
            name=name,
            package_path=_package_path(champion_key, name),
            chromas=variants_chroma,
            forms=variants_form,
        )
    return out


def _parse_variants(raw: dict, champion_key: str, parent_name: str) -> Tuple[Variant, ...]:
    out: List[Variant] = []
    if not isinstance(raw, dict):
        return ()
    for variant_id_text, display in raw.items():
        try:
            variant_id = int(variant_id_text)
        except (TypeError, ValueError):
            continue
        name = str(display or "").strip()
        if not name:
            continue
        out.append(Variant(variant_id=variant_id, name=name, package_path=_package_path(champion_key, parent_name, name)))
    out.sort(key=lambda v: v.variant_id)
    return tuple(out)


def _package_path(champion_key: str, display_name: str, variant_name: Optional[str] = None) -> str:
    """The repository-relative path of a package, with forward slashes."""
    head = "%s/%s" % (source.SKIN_DIR, champion_key)
    if variant_name is None:
        return "%s/%s.fantome" % (head, display_name)
    return "%s/%s/%s.fantome" % (head, display_name, variant_name)


# --------------------------------------------------------------------------------------
# Snapshots on disk
# --------------------------------------------------------------------------------------


class SnapshotStore:
    """Keeps the last good catalogue, so a cold start never waits for the network."""

    def __init__(self, root: str):
        self.root = root

    def directory(self) -> str:
        return os.path.join(self.root, "cache", "catalog")

    def raw_path(self, collection: str) -> str:
        return os.path.join(self.directory(), "catalog-%s.json" % collection)

    def meta_path(self, collection: str) -> str:
        return os.path.join(self.directory(), "catalog-%s.meta.json" % collection)

    def save(self, collection: str, data: bytes, etag: Optional[str], snapshot: CatalogSnapshot) -> None:
        os.makedirs(self.directory(), exist_ok=True)
        raw = self.raw_path(collection)
        tmp = raw + ".part"
        with open(tmp, "wb") as handle:
            handle.write(data)
            handle.flush()
            os.fsync(handle.fileno())
        os.replace(tmp, raw)
        meta = {
            "collection": collection,
            "patch": snapshot.patch,
            "bytes": len(data),
            "etag": etag,
            "fetchedAt": snapshot.fetched_at,
            "champions": len(snapshot.champions),
            "skins": snapshot.skin_count(),
            "skipped": snapshot.skipped,
        }
        meta_tmp = self.meta_path(collection) + ".part"
        with open(meta_tmp, "w", encoding="utf-8") as handle:
            json.dump(meta, handle, ensure_ascii=False, indent=2)
        os.replace(meta_tmp, self.meta_path(collection))

    def meta(self, collection: str) -> Optional[dict]:
        try:
            with open(self.meta_path(collection), "r", encoding="utf-8") as handle:
                return json.load(handle)
        except Exception:
            return None

    def load(self, collection: str, champion_ids: Dict[str, int]) -> Optional[CatalogSnapshot]:
        """Load the snapshot, or None when there is none we can trust."""
        for path in (self.raw_path(collection), self.raw_path(collection) + ".bak"):
            if not os.path.exists(path):
                continue
            try:
                with open(path, "rb") as handle:
                    data = handle.read()
                snapshot = parse_index(data, collection, champion_ids)
                if not snapshot.champions:
                    continue
                meta = self.meta(collection) or {}
                return CatalogSnapshot(
                    collection=snapshot.collection,
                    patch=snapshot.patch,
                    champions=snapshot.champions,
                    raw_bytes=snapshot.raw_bytes,
                    fetched_at=float(meta.get("fetchedAt") or snapshot.fetched_at),
                    etag=meta.get("etag"),
                    skipped=snapshot.skipped,
                )
            except Exception:
                continue
        return None

    def is_stale(self, snapshot: CatalogSnapshot, ttl_s: int = SNAPSHOT_TTL_S) -> bool:
        return (time.time() - snapshot.fetched_at) > ttl_s
