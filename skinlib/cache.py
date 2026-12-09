"""Keeping the skin folder small.

The old library was 4 GB because it mirrored everything. Now the folder only holds what the
player actually used, and this module enforces the upper bound: when it grows past the budget,
the least recently used packages go first.

Two things are never deleted:

* a package the caller asked to keep (the one being injected right now);
* a package marked ``.imported`` — the player put it there by hand, and re-downloading is not
  possible for something that came from a file they no longer have.
"""

from __future__ import annotations

import os
import shutil
from dataclasses import dataclass
from pathlib import Path
from typing import Iterable, List, Optional, Sequence, Tuple

#: Default ceiling for the package folder. One package is ~0.3–2 MB, so this is hundreds of
#: skins — far more than a player uses in a season.
DEFAULT_BUDGET_BYTES = 1_500 * 1024 * 1024

IMPORTED_MARKER = ".imported"


@dataclass
class PackageDir:
    path: str
    champion_id: int
    skin_id: int
    bytes: int
    used_at: float
    imported: bool
    keep: bool = False


def scan_packages(skins_root: str, keep: Optional[Iterable[Tuple[int, int]]] = None) -> List[PackageDir]:
    """List every ``<champ>/<skin>`` package folder with its size and last use."""
    keep_set = set(keep or ())
    out: List[PackageDir] = []
    if not os.path.isdir(skins_root):
        return out
    for champ in sorted(os.listdir(skins_root)):
        champ_dir = os.path.join(skins_root, champ)
        if not champ.isdigit() or not os.path.isdir(champ_dir):
            continue
        for skin in sorted(os.listdir(champ_dir)):
            skin_dir = os.path.join(champ_dir, skin)
            if not skin.isdigit() or not os.path.isdir(skin_dir):
                continue
            total = 0
            newest = 0.0
            for dirpath, _dirnames, filenames in os.walk(skin_dir):
                for name in filenames:
                    full = os.path.join(dirpath, name)
                    try:
                        stat = os.stat(full)
                    except OSError:
                        continue
                    total += stat.st_size
                    newest = max(newest, stat.st_mtime)
            out.append(
                PackageDir(
                    path=skin_dir,
                    champion_id=int(champ),
                    skin_id=int(skin),
                    bytes=total,
                    used_at=newest or os.path.getmtime(skin_dir),
                    imported=os.path.isfile(os.path.join(skin_dir, IMPORTED_MARKER)),
                    keep=(int(champ), int(skin)) in keep_set,
                )
            )
    return out


def total_bytes(skins_root: str) -> int:
    return sum(p.bytes for p in scan_packages(skins_root))


def prune(
    skins_root: str,
    budget_bytes: int = DEFAULT_BUDGET_BYTES,
    keep: Optional[Iterable[Tuple[int, int]]] = None,
    log=None,
) -> Tuple[int, List[PackageDir]]:
    """Delete least-recently-used packages until the folder fits ``budget_bytes``.

    Returns ``(freed_bytes, removed)``. Never deletes a kept or imported package; if those
    alone exceed the budget, the folder stays over budget and that is reported, not hidden.
    """
    packages = scan_packages(skins_root, keep)
    total = sum(p.bytes for p in packages)
    if total <= budget_bytes:
        return 0, []

    candidates = [p for p in packages if not p.keep and not p.imported]
    candidates.sort(key=lambda p: p.used_at)  # oldest first

    freed = 0
    removed: List[PackageDir] = []
    for package in candidates:
        if total - freed <= budget_bytes:
            break
        try:
            shutil.rmtree(package.path)
        except OSError as exc:
            if log:
                log("skinlib: could not remove %s (%s)" % (package.path, exc))
            continue
        freed += package.bytes
        removed.append(package)
        if log:
            log(
                "skinlib: evicted %d/%d (%d B, last used %s)"
                % (package.champion_id, package.skin_id, package.bytes,
                   _when(package.used_at))
            )

    if log and total - freed > budget_bytes:
        log(
            "skinlib: still %d B over the %d B budget; the rest is imported or in use"
            % (total - freed - budget_bytes, budget_bytes)
        )
    return freed, removed


def _when(stamp: float) -> str:
    import datetime

    try:
        return datetime.datetime.fromtimestamp(stamp).strftime("%Y-%m-%d %H:%M")
    except Exception:
        return "?"


def as_json(packages: Sequence[PackageDir]) -> List[dict]:
    return [
        {
            "champion": p.champion_id,
            "skin": p.skin_id,
            "bytes": p.bytes,
            "usedAt": int(p.used_at),
            "imported": p.imported,
            "keep": p.keep,
        }
        for p in packages
    ]

def mark_imported(package) -> bool:
    """Say that these bytes came from the user, not from the library.

    ``prune`` protects packages carrying this marker, because evicting something the player
    dragged in themselves is not a cache decision. The marker is a file in the package folder,
    so it survives a move of the whole ``skins`` tree and costs one stat to check.
    """
    try:
        path = Path(package)
        folder = path if path.is_dir() else path.parent
        if not folder or not folder.is_dir():
            return False
        marker = folder / IMPORTED_MARKER
        if marker.exists():
            return True
        marker.write_text("imported by the player\n", encoding="utf-8")
        return True
    except OSError:
        return False