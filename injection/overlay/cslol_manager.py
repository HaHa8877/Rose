#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
Cslol Overlay Manager

Replacement for ``OverlayManager`` (the LTK Manager leg). Rose's pick is turned
into an overlay by ``rose-cslol/RoseCslol.exe`` and injected into the game with
the cslol core (``cslol-dll.dll``), which hooks ``CreateFileA`` and redirects
the game's ``*.wad.client`` reads to the overlay. No LTK Manager is detected,
started, or talked to.

The injector already knows which skin to bake: it reads ``historic.json`` (Rose
writes it as soon as a skin is picked) and it also accepts an HTTP push from the
client plugin (``http://127.0.0.1:47312/?champ=<id>[&skin=<id>]``). This class
only has to keep it running and stay alive for the duration of the match, so the
overlay exists before the game reads its wads.
"""

import subprocess
import time
from pathlib import Path
from typing import Callable, Dict, List, Optional

from utils.core.logging import get_logger

log = get_logger()

INJECTOR_EXE = "RoseCslol.exe"


def _candidate_paths(tools_dir: Path) -> List[Path]:
    bases = [tools_dir, tools_dir.parent, tools_dir.parent.parent, tools_dir.parent.parent.parent]
    return [base / "rose-cslol" / INJECTOR_EXE for base in bases]


class CslolOverlayManager:
    """Talks to the cslol injector instead of an LTK Manager bridge."""

    #: Nothing is staged ahead of time: the overlay is built on demand.
    staging_supported = False

    def __init__(self, tools_dir: Path, mods_dir: Path, game_dir: Optional[Path], process_manager) -> None:
        self.tools_dir = Path(tools_dir)
        self.mods_dir = Path(mods_dir)
        self.game_dir = Path(game_dir) if game_dir else None
        self.process_manager = process_manager
        self.last_injection_timing: Optional[dict] = None
        self._process: Optional[subprocess.Popen] = None
        self._hydrated = False
        self._pending_skin: Optional[int] = None
        self._pending_champion: Optional[int] = None
        self._phase: Optional[str] = None
        self._game_dir_logged = False
        # Kept for parity with OverlayManager: nothing hosts an LTK Manager here.
        self._holds_ltk_manager = lambda: False

    # -- discovery -----------------------------------------------------------

    def injector_path(self) -> Optional[Path]:
        for candidate in _candidate_paths(self.tools_dir):
            if candidate.is_file():
                return candidate
        return None

    def _is_running(self) -> bool:
        if self._process is not None and self._process.poll() is None:
            return True
        try:
            out = subprocess.run(
                ["tasklist", "/FI", f"IMAGENAME eq {INJECTOR_EXE}", "/NH"],
                capture_output=True, text=True, timeout=10,
                creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
            )
            return INJECTOR_EXE.lower() in (out.stdout or "").lower()
        except Exception:
            return False

    # -- OverlayManager-compatible surface ------------------------------------

    def set_pending_skin(self, skin_id: Optional[int], champion_id: Optional[int] = None) -> None:
        """The skin Rose is injecting now (informational: the injector resolves
        it from historic.json / the client push)."""
        self._pending_skin = skin_id
        self._pending_champion = champion_id
        if skin_id:
            log.info(f"[INJECT] cslol: pending skin {skin_id} (champion {champion_id})")

    def start_patcher_early(self) -> None:
        """Bring the injector up while the loadout countdown runs, so the
        overlay can be built before the game starts reading wads."""
        if self.game_dir is None:
            log.warning("[INJECT] cslol: no game directory, injection skipped")
            return
        if not self._game_dir_logged:
            log.info(f"[INJECT] cslol: game dir {self.game_dir}")
            self._game_dir_logged = True
        self._ensure_running()

    def note_gameflow_phase(self, phase) -> None:
        self._phase = phase

    def discard_early_patcher(self) -> None:
        """A countdown that ended without an injection: the injector keeps
        waiting for the match, it costs nothing."""
        self._pending_skin = None

    # -- staging (unused) -----------------------------------------------------

    def open_staging(self) -> None:
        return None

    def close_staging(self) -> None:
        return None

    def pack_mods(self, stage_dir, mod_names, *args, **kwargs) -> Dict[str, Path]:
        return {}

    def stage_mods(self, stage_dir, mod_names, *args, **kwargs) -> bool:
        return False

    def mk_overlay_only(self, mod_names=None, timeout: int = 120, stop_callback: Optional[Callable] = None) -> int:
        self.start_patcher_early()
        return 0

    # -- the real thing -------------------------------------------------------

    def mk_run_overlay(self, mod_names: List[str], timeout: int = 120,
                       stop_callback: Optional[Callable] = None) -> int:
        """Start the injector (if needed) and stay alive while the game runs.

        Returns 0 once the match is over, 127 when there is no game directory,
        1 when the injector could not be started at all.
        """
        if self.game_dir is None:
            log.error("[INJECT] cslol: no game directory")
            return 127

        started = time.time()
        if not self._ensure_running():
            return 1

        log.info("[INJECT] cslol: waiting for the match (overlay is built by the injector)")
        deadline = started + max(600, timeout * 6)
        while True:
            time.sleep(1.0)
            if stop_callback is not None:
                try:
                    if stop_callback():
                        break
                except Exception as exc:
                    log.debug(f"[INJECT] cslol: stop callback raised: {exc}")
            if time.time() > deadline:
                log.warning("[INJECT] cslol: match wait timed out")
                break
        self.last_injection_timing = {"import_duration": 0.0, "session_duration": time.time() - started}
        log.info(f"[INJECT] cslol: match finished after {time.time() - started:.1f}s")
        return 0

    # -- internals ------------------------------------------------------------

    def _ensure_running(self) -> bool:
        if self._is_running():
            return True
        exe = self.injector_path()
        if exe is None:
            log.error(f"[INJECT] cslol: {INJECTOR_EXE} not found next to Rose in {self.tools_dir}")
            return False
        self._launch(exe)
        # Give the injector a moment to open its push port before the game starts.
        for _ in range(40):
            time.sleep(0.15)
            if self._is_running():
                return True
        return self._is_running()

    def _launch(self, exe: Path) -> None:
        """Start the injector, elevated when possible.

        ``runoverlay`` has to reach the game process, and WeGame starts the
        game as administrator, so an unelevated injector cannot patch it.
        Windows shows the usual consent prompt the first time; after that the
        injector keeps running and later matches reuse the same process.
        """
        try:
            import ctypes

            rc = ctypes.windll.shell32.ShellExecuteW(
                None, "runas", str(exe), None, str(exe.parent), 0
            )
            if rc > 32:
                log.info(f"[INJECT] cslol: started {exe.name} elevated (rc={rc})")
                return
            # 5 = access denied, 1223 = the user cancelled the prompt.
            log.warning(f"[INJECT] cslol: elevation refused (rc={rc}), starting unelevated")
        except Exception as exc:
            log.warning(f"[INJECT] cslol: could not elevate {exe.name}: {exc}")
        try:
            flags = getattr(subprocess, "CREATE_NO_WINDOW", 0) | getattr(subprocess, "DETACHED_PROCESS", 0)
            self._process = subprocess.Popen(
                [str(exe)], cwd=str(exe.parent),
                stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
                creationflags=flags, close_fds=True,
            )
            log.info(f"[INJECT] cslol: started {exe.name} pid={self._process.pid} unelevated")
        except Exception as exc:
            log.error(f"[INJECT] cslol: could not start {exe}: {exc}")
            self._process = None
