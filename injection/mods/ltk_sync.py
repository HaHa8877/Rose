#!/usr/bin/env python3
# -*- coding: utf-8 -*-

from __future__ import annotations

import threading
import zipfile
from dataclasses import dataclass, field
from pathlib import Path
from typing import List, Optional

from utils.core.logging import get_logger
from utils.threading.thread_manager import create_daemon_thread

from ..overlay.ltk_data import IndexEntry, library_index_mtime, read_library_index
from .manifest import MANIFEST_WRITERS_LOCK, SavedMod, find_saved_mod, ltk_library_mods, update_saved_mod
from .migration import delete_copy
from .mod_facts import read_mod_facts, stamp_of
from .storage import ModStorageService

log = get_logger()

_ONE_SYNC_AT_A_TIME = threading.Lock()
_last_synced_index_mtime: Optional[float] = None


@dataclass
class SyncReport:
    """What a sync changed, by the mods' names."""

    gone_from_library: List[str] = field(default_factory=list)
    listed_again: List[str] = field(default_factory=list)
    facts_reread: List[str] = field(default_factory=list)
    copies_deleted: List[str] = field(default_factory=list)

    def __bool__(self) -> bool:
        """Whether the sync changed anything."""
        return bool(self.gone_from_library or self.listed_again or self.facts_reread or self.copies_deleted)


def sync_saved_mods(storage: Optional[ModStorageService] = None, *,
                    only_if_changed: bool) -> Optional[SyncReport]:
    """No-op: this build keeps no LTK Manager library, so saved mods have
    nothing to be reconciled with. Always reports "nothing changed"."""
    return None


def start_saved_mods_sync(*, only_if_changed: bool) -> threading.Thread:
    """No-op: the LTK library sync went away with the LTK injection leg.
    Returns an already-finished thread so callers can join() it safely."""
    thread = threading.Thread(target=lambda: None, name="mods-sync", daemon=True)
    thread.start()
    return thread


def _sync_mod(storage: ModStorageService, mod: SavedMod, entry: Optional[IndexEntry], report: SyncReport) -> None:
    """Bring one saved mod LTK Manager holds in line with its index *entry*
    (None: gone), in one manifest write, then delete Rose's leftover copy of
    a listed one: under the manifests' lock, and only while its manifest
    entry is still the one the sync read."""
    fields: dict = {}
    if (entry is None) != mod.missing:
        fields["missing"] = True if entry is None else None
    if entry is not None:
        fields.update(_changed_facts(mod, entry))
    with MANIFEST_WRITERS_LOCK:
        if not _unchanged(storage.mods_root, mod):
            log.debug(f"[MODS] {mod.name} was deleted or added again during the sync: left to the next one")
            return
        if fields and not update_saved_mod(storage.mods_root, mod.identity, **fields):
            return
        if "missing" in fields:
            if entry is None:
                report.gone_from_library.append(mod.name)
                log.info(f"[MODS] {mod.name} is no longer in LTK Manager's library: shown as missing until it "
                         "is added again")
            else:
                report.listed_again.append(mod.name)
                log.info(f"[MODS] {mod.name} is in LTK Manager's library again")
        if "ltkStamp" in fields:
            report.facts_reread.append(mod.name)
            log.info(f"[MODS] LTK Manager changed {mod.name}: read what Rose needs to know about it again")
        if entry is not None and mod.rose_copy is not None and delete_copy(storage, mod):
            report.copies_deleted.append(mod.name)


def _unchanged(mods_root: Path, mod: SavedMod) -> bool:
    """Whether the manifest entry *mod* came from is still under its name,
    with the same LTK Manager entry: one deleted and added again under that
    name is another mod, whatever the sync read of the first."""
    current = find_saved_mod(mods_root, mod.identity, match_content=False)
    return current is not None and (current.key, current.ltk_id) == (mod.key, mod.ltk_id)


def _changed_facts(mod: SavedMod, entry: IndexEntry) -> dict:
    """The facts of *mod* read again from LTK Manager's archive, with its
    stamp, as manifest fields: {} while the archive is the one they were read
    from (or there is no archive to read). One that cannot be read now is
    left for the next sync, its stamp not recorded."""
    stamp = stamp_of(entry.archive) if entry.archive is not None else None
    if stamp is None or (mod.facts is not None and stamp == mod.metadata.get("ltkStamp")):
        return {}
    try:
        facts = read_mod_facts(entry.archive)
    except (OSError, ValueError, zipfile.BadZipFile) as e:
        log.warning(f"[MODS] Could not read {mod.name} in LTK Manager's library ({entry.archive}): {e}")
        return {}
    return {**facts.to_manifest(), "ltkStamp": stamp}
