"""
Skin Sync Sequence — retired by spec 007.

Rose used to mirror a whole skin library onto disk before the window opened: 4 GB of packages
the player might never use, plus a scan of that folder on every start. The library is now read
from the remote catalogue and each package is fetched the first time a skin is picked, so there
is nothing to mirror here.

The class and its method stay because the launcher calls them; they now do the cheap equivalent:
make sure the catalogue snapshot exists, so the first skin pick does not wait for a download.
"""

from __future__ import annotations

import time
from typing import Optional

from state import AppStatus
from utils.core.logging import get_logger, get_named_logger

log = get_logger()
updater_log = get_named_logger("updater", prefix="log_updater")


class SkinSyncSequence:
    """Warms the catalogue; no longer downloads skins at startup."""

    def perform_skin_sync(self, dialog, test_fail: bool = False) -> None:
        updater_log.info("Skin library: on-demand mode, nothing to mirror at startup.")
        dialog.clear_transfer_text()
        dialog.set_status("皮肤库：按需下载")
        dialog.set_detail("Skin library: packages are fetched when you pick a skin.")
        dialog.set_marquee(True)
        dialog.pump_messages()

        warmed = False
        if not test_fail:
            try:
                warmed = self._warm_catalogue()
            except Exception as exc:  # noqa: BLE001 - startup must never die here
                log.warning(f"Could not warm the skin catalogue: {exc}")
                updater_log.warning(f"Catalogue warm-up failed: {exc}")

        dialog.set_marquee(False)
        dialog.set_progress(100)
        dialog.clear_transfer_text()
        dialog.pump_messages()
        time.sleep(0.2)

        try:
            AppStatus().update_status(force=True)
        except Exception as exc:  # noqa: BLE001
            log.debug(f"Status refresh skipped: {exc}")

        if warmed:
            dialog.set_status("皮肤库已就绪")
            updater_log.info("Catalogue snapshot is ready; skins download on demand.")
        else:
            dialog.set_status("皮肤库将在首次选择皮肤时下载")
            updater_log.info("Catalogue not warmed (offline?); skins will download on first pick.")

    def _warm_catalogue(self) -> bool:
        """Fetch the catalogue once if there is no snapshot yet. Never raises."""
        import os
        from pathlib import Path

        from skinlib import catalog as skinlib_catalog
        from skinlib import ensure as skinlib_ensure

        json_path = None
        for base in (Path(os.environ.get("LOCALAPPDATA", "")) / "Rose",
                     Path(__file__).resolve().parent.parent.parent):
            for candidate in base.rglob("champions.json"):
                if "rose-cslol" in candidate.parts:
                    json_path = candidate
                    break
            if json_path is not None:
                break
        if json_path is None:
            updater_log.info("champions.json not found; catalogue warm-up skipped.")
            return False

        root = str(Path(os.environ.get("LOCALAPPDATA", "")) / "Rose")
        store = skinlib_catalog.SnapshotStore(root)
        ids = skinlib_catalog.load_champion_ids(str(json_path))
        existing = store.load("skins", ids)
        if existing is not None and not store.is_stale(existing):
            updater_log.info(f"Catalogue snapshot is fresh ({len(existing.champions)} champions).")
            return True

        catalogue = skinlib_ensure.load_catalogue(str(json_path), store, log=updater_log.info)
        if catalogue is None:
            return False
        updater_log.info(
            "Catalogue refreshed: %d champions, %d skins."
            % (len(catalogue.snapshot.champions), catalogue.snapshot.skin_count())
        )
        return True
