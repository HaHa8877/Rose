"""Make sure the package for one skin is on disk, downloading it if needed.

This is the only entry point the rest of Rose should call. It answers one question — "can the
injector find this skin?" — and does the minimum work to make the answer yes.

Game skin ids encode the champion: ``champion_id * 1000 + skin_number``. Chromas use the same
shape with their own number, which is why the reverse map below is keyed on that arithmetic
rather than on the catalogue's nesting.
"""

from __future__ import annotations

import os
from dataclasses import dataclass
from typing import Dict, Optional, Tuple

from . import catalog, client, downloader, source

#: Preview PNGs used to come from `darkseal-org/lol-skins`, and Rose asked it for a picture on
#: every download. That repository is retired: every path under it answers 404, and so does
#: `skins/<champ>/<skin>/<skin>.png` in the library the packages come from (all tried on
#: 2026-12-10). A preview is therefore used when it is already on disk and nothing reaches the
#: network for one - the pictures the old library left behind keep working, and a missing one
#: costs nothing instead of a guaranteed round trip. `ROSE_PREVIEW_FETCH=1` re-arms the old
#: request for the day a source exists again.
PREVIEW_REPO = "darkseal-org/lol-skins"
PREVIEW_RAW = "https://raw.githubusercontent.com"
PREVIEW_FETCH_ENABLED = os.environ.get("ROSE_PREVIEW_FETCH", "").strip().lower() in ("1", "true", "yes")

_preview_missing_logged = set()


@dataclass
class EnsureResult:
    champion_id: int
    skin_id: int
    state: str  # cached | downloaded | missing | failed
    path: Optional[str] = None
    failure_kind: Optional[str] = None
    detail: Optional[str] = None
    bytes: int = 0

    @property
    def ok(self) -> bool:
        return self.state in ("cached", "downloaded")

    def __bool__(self) -> bool:  # convenience: `if ensure_skin(...)`
        return self.ok


class Catalogue:
    """A parsed catalogue plus the lookups ``ensure_skin`` needs."""

    def __init__(self, snapshot: catalog.CatalogSnapshot):
        self.snapshot = snapshot
        self._by_skin: Dict[int, Tuple[str, catalog.SkinEntry]] = {}
        self._variants: Dict[int, Tuple[str, catalog.SkinEntry, catalog.Variant]] = {}
        for entry in snapshot.champions.values():
            base = entry.champion_id * 1000
            for skin in entry.skins.values():
                self._by_skin[base + skin.skin_id] = (entry.key, skin)
                for variant in skin.chromas + skin.forms:
                    self._variants[base + variant.variant_id] = (entry.key, skin, variant)

    def lookup(self, champion_id: int, skin_id: int):
        """Return ``(champion_key, skin, variant_or_None)`` or None."""
        hit = self._variants.get(skin_id)
        if hit is not None:
            key, skin, variant = hit
            return key, skin, variant
        hit = self._by_skin.get(skin_id)
        if hit is not None:
            key, skin = hit
            return key, skin, None
        # A skin id that is not in the catalogue (a brand new skin, or a chroma the catalogue
        # has not caught up with) is not an error: it just cannot be downloaded.
        return None


def load_catalogue(champions_json: str, store: Optional[catalog.SnapshotStore] = None,
                   config: source.SourceConfig = None, log=None) -> Optional[Catalogue]:
    """Load the catalogue from the snapshot, fetching it once when the snapshot is missing."""
    config = config or source.DEFAULT
    ids = catalog.load_champion_ids(champions_json)
    if store is not None:
        snapshot = store.load("skins", ids)
        if snapshot is not None:
            return Catalogue(snapshot)
    try:
        status, body, etag = client.http_get(config.catalog_url("skins"))
        if status == 200 and body:
            snapshot = catalog.parse_index(body, "skins", ids)
            if store is not None:
                store.save("skins", body, etag, snapshot)
            return Catalogue(snapshot)
    except client.FetchError as exc:
        if log:
            log("[SKINLIB] catalogue unavailable (%s): %s" % (exc.kind, exc.detail))
    return None


def ensure_skin(
    champion_id: int,
    skin_id: int,
    skins_root: str,
    catalogue: Optional[Catalogue],
    config: source.SourceConfig = None,
    downloader_: Optional[downloader.Downloader] = None,
    log=None,
) -> EnsureResult:
    """Make ``skins_root\\<champ>\\<skin>\\<skin>.fantome`` exist, if we can."""
    config = config or source.DEFAULT
    path = os.path.join(skins_root, str(champion_id), str(skin_id), "%d.fantome" % skin_id)
    if os.path.isfile(path) and os.path.getsize(path) > 0:
        return EnsureResult(champion_id, skin_id, "cached", path=path, bytes=os.path.getsize(path))

    if catalogue is None:
        return EnsureResult(champion_id, skin_id, "missing", detail="no catalogue")

    found = catalogue.lookup(champion_id, skin_id)
    if found is None:
        return EnsureResult(champion_id, skin_id, "missing", detail="not in the catalogue")

    key, skin, variant = found
    if variant is None:
        url = config.package_url(key, skin.name)
    else:
        url = config.package_url(key, skin.name, variant.name)

    own = downloader_ is None
    worker = downloader_ or downloader.Downloader(config=config, log=log)
    try:
        job = worker.fetch(url, path)
        if job.ok:
            _fetch_preview(champion_id, skin_id, skins_root, log=log)
            return EnsureResult(champion_id, skin_id, "downloaded", path=path, bytes=job.bytes)
        return EnsureResult(
            champion_id, skin_id, "failed", failure_kind=job.failure_kind, detail=job.failure_detail
        )
    finally:
        if own:
            worker.close()


def _fetch_preview(champion_id: int, skin_id: int, skins_root: str, log=None) -> bool:
    """Best effort: the grid looks better with a picture, but a missing one is not a failure."""
    dest = os.path.join(skins_root, str(champion_id), str(skin_id), "%d.png" % skin_id)
    if os.path.isfile(dest):
        return True
    if not PREVIEW_FETCH_ENABLED:
        # One line per champion, not per skin: a champion has ten skins and the answer is the same.
        if log and champion_id not in _preview_missing_logged:
            _preview_missing_logged.add(champion_id)
            log("[SKINLIB] no preview for %d/%d (the preview source is retired; local pictures only)"
                % (champion_id, skin_id))
        return False
    url = "%s/%s/main/skins/%d/%d/%d.png" % (PREVIEW_RAW, PREVIEW_REPO, champion_id, skin_id, skin_id)
    try:
        status, body, _etag = client.http_get(url)
        if status == 200 and body and len(body) > 512:
            os.makedirs(os.path.dirname(dest), exist_ok=True)
            tmp = dest + ".part"
            with open(tmp, "wb") as handle:
                handle.write(body)
            os.replace(tmp, dest)
            return True
    except Exception as exc:
        if log:
            log("[SKINLIB] no preview for %d/%d (%s)" % (champion_id, skin_id, type(exc).__name__))
    return False
