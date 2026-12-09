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

import json
import os
import shutil
import subprocess
import threading
import time
import zipfile
from pathlib import Path
from typing import Callable, Dict, List, Optional

from utils.core.logging import get_logger

from ..loadingname.loading_name import build as build_loading_name, set_cslol_mode, set_locale_hint

log = get_logger()

INJECTOR_EXE = "RoseCslol.exe"

#: Everything the injector and Rose share lives next to the user's Rose data.
BRIDGE_DIR = Path(os.environ.get("LOCALAPPDATA", "")) / "Rose" / "cslol-bridge"
WORK_MODS = BRIDGE_DIR / "work" / "mods"
PENDING_FILE = BRIDGE_DIR / "pending.json"
SKINS_DIR = Path(os.environ.get("LOCALAPPDATA", "")) / "Rose" / "skins"

#: Client language discovered while building the loading-name mod (E2 ``locale``).
_LAST_LOCALE: Optional[str] = None

# On by default since 007: builds take 1–2 s now that packages carry no model files, so the
# extra loading-name mod no longer costs the skin itself. Set ROSE_LOADING_NAME=0 to opt out.
LOADING_NAME_ENABLED = os.environ.get("ROSE_LOADING_NAME", "1").strip().lower() not in ("0", "false", "no", "off")

#: Monotonic counter: a thread whose generation is no longer current must not
#: publish its payload, otherwise the older pick overwrites the newer one (R16).
_NAME_GENERATION = 0
_NAME_LOCK = threading.Lock()


def _next_name_generation() -> int:
    global _NAME_GENERATION
    with _NAME_LOCK:
        _NAME_GENERATION += 1
        return _NAME_GENERATION


def _resolve_fantome(champion_id: int, skin_id: int) -> Optional[Path]:
    """Locate a skin archive, including the ones Rose stores inside a bundle.

    Rose imports skins two ways: ``skins/<champ>/<skin>/<skin>.fantome`` and
    ``skins/<champ>/<bundle>/<skin>/<skin>.fantome``. The injector learned this the
    hard way (78% of the library lives in the second layout); the loading-name mod
    needs the same lookup or it never sees the archive.
    """
    champ_dir = SKINS_DIR / str(champion_id)
    canonical = champ_dir / str(skin_id) / f"{skin_id}.fantome"
    if canonical.is_file():
        return canonical
    if champ_dir.is_dir():
        for candidate in champ_dir.rglob(f"{skin_id}.fantome"):
            if candidate.parent.name == str(skin_id):
                return candidate
    return canonical


#: The catalogue and the packages come from the remote library (spec 007). One snapshot is
#: reused for the whole session; setting ``ROSE_REMOTE_SKINS=0`` turns the download off and
#: leaves the local folder as the only source.
REMOTE_SKINS_ENABLED = os.environ.get("ROSE_REMOTE_SKINS", "1").strip().lower() not in ("0", "false", "no", "off")

_CATALOGUE = None
_CATALOGUE_LOCK = threading.Lock()


def _remote_catalogue():
    """Load the catalogue once, from the snapshot on disk when there is one."""
    global _CATALOGUE
    with _CATALOGUE_LOCK:
        if _CATALOGUE is not None:
            return _CATALOGUE
    try:
        from skinlib import catalog as skinlib_catalog
        from skinlib import ensure as skinlib_ensure

        tools_dir = None
        for candidate in _candidate_tools_dirs():
            json_path = candidate / "rose-cslol" / "champions.json"
            if json_path.is_file():
                tools_dir = json_path
                break
        if tools_dir is None:
            log.debug("[SKINLIB] champions.json not found; remote skins are unavailable")
            return None
        root = str(Path(os.environ.get("LOCALAPPDATA", "")) / "Rose")
        store = skinlib_catalog.SnapshotStore(root)
        catalogue = skinlib_ensure.load_catalogue(str(tools_dir), store, log=log.info)
    except Exception as exc:
        log.warning(f"[SKINLIB] catalogue could not be loaded: {exc}")
        return None
    with _CATALOGUE_LOCK:
        _CATALOGUE = catalogue
    return catalogue


def _ensure_package(champion_id: int, skin_id: int) -> None:
    """Download one package if the injector cannot find it (spec 007 US1)."""
    try:
        from skinlib import ensure as skinlib_ensure

        catalogue = _remote_catalogue()
        if catalogue is None:
            return
        result = skinlib_ensure.ensure_skin(
            int(champion_id), int(skin_id), str(SKINS_DIR), catalogue, log=log.info
        )
        if result.state == "downloaded":
            log.info(
                f"[SKINLIB] downloaded skin {skin_id} (champion {champion_id}) "
                f"in one pass: {result.bytes} bytes"
            )
        elif result.state == "failed":
            log.warning(
                f"[SKINLIB] 皮肤下载失败 skin={skin_id} 原因={result.failure_kind} ({result.detail})"
            )
        elif result.state == "missing":
            log.info(f"[SKINLIB] skin {skin_id} is not in the library catalogue ({result.detail})")
    except Exception as exc:
        log.warning(f"[SKINLIB] could not prepare skin {skin_id}: {exc}")


def _ensure_package_async(champion_id: int, skin_id: int) -> None:
    if not REMOTE_SKINS_ENABLED or not champion_id or not skin_id:
        return
    if _resolve_fantome(champion_id, skin_id).is_file():
        return
    log.info(f"[SKINLIB] skin {skin_id} is not on disk; asking the library for it")
    threading.Thread(
        target=_ensure_package, args=(int(champion_id), int(skin_id)), daemon=True
    ).start()


def _candidate_paths(tools_dir: Path) -> List[Path]:
    bases = [tools_dir, tools_dir.parent, tools_dir.parent.parent, tools_dir.parent.parent.parent]
    return [base / "rose-cslol" / INJECTOR_EXE for base in bases]


def _candidate_tools_dirs() -> List[Path]:
    """Where the injector may live relative to Rose's own installation.

    Frozen builds keep their sources in a zip, so the module path is useless
    there: the executable's directory is the reliable anchor.
    """
    roots: List[Path] = []
    override = os.environ.get("ROSE_CSLOL_TOOLS")
    if override:
        roots.append(Path(override))
    try:
        import sys

        exe_dir = Path(sys.executable).parent
        roots.extend([exe_dir / "_internal", exe_dir])
    except Exception:
        pass
    try:
        here = Path(__file__).resolve()
        roots.extend([here.parent, here.parent.parent, here.parent.parent.parent,
                      here.parent.parent.parent.parent])
    except Exception:
        pass
    dirs: List[Path] = []
    for root in roots:
        for name in ("injection\\tools", "injection/tools"):
            candidate = root / name
            if candidate not in dirs:
                dirs.append(candidate)
        if root not in dirs:
            dirs.append(root)
    return dirs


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
        if not LOADING_NAME_ENABLED:
            # A pending.json left by an older run would make the injector merge a
            # stale name into the next pick, so it is dropped when the feature is off.
            try:
                stale = PENDING_FILE
                if stale.is_file():
                    stale.unlink()
            except OSError:
                pass

    # -- discovery -----------------------------------------------------------

    def injector_path(self) -> Optional[Path]:
        for candidate in _candidate_paths(self.tools_dir):
            if candidate.is_file():
                return candidate
        return None

    @staticmethod
    def _probe_paths_static() -> dict:
        """Read the injector's ``--probe`` contract (spec 002 R8/E1).

        Seven ``key=value`` lines; exit code 3 means "game or lockfile missing",
        which is still a parseable answer, not an error.
        """
        cached = getattr(CslolOverlayManager, "_probe_cache", None)
        if cached is not None:
            return cached
        result: dict = {}
        for tools_dir in _candidate_tools_dirs():
            exe = next((p for p in _candidate_paths(tools_dir) if p.is_file()), None)
            if exe is None:
                continue
            try:
                out = subprocess.run(
                    [str(exe), "--probe"], capture_output=True, text=True, timeout=5,
                    encoding="utf-8", errors="replace",
                    creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
                )
            except Exception:
                continue
            for line in (out.stdout or "").splitlines():
                key, _, value = line.partition("=")
                if key:
                    result[key.strip()] = value.strip()
            if result:
                break
        CslolOverlayManager._probe_cache = result
        return result

    def _probe_paths(self) -> dict:
        return CslolOverlayManager._probe_paths_static()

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
            # Spec 007: the library is remote, so the package for this pick may not exist yet.
            # Ask for it now — champ select is the only window wide enough to download in.
            _ensure_package_async(champion_id, skin_id)
            if LOADING_NAME_ENABLED:
                self._prepare_loading_name(skin_id, champion_id)
            else:
                log.debug("[INJECT] cslol: loading-screen name is off; skins keep their wad only")

    # -- loading screen name --------------------------------------------------

    def _prepare_loading_name(self, skin_id: Optional[int], champion_id: Optional[int]) -> None:
        """Hand the injector a mod that shows the skin's name on the loading screen.

        This is the one thing the cslol bridge cannot do by itself: the name lives
        in a text table that Rose knows how to edit (injection/loadingname), so
        Rose builds a small extra mod and the injector merges it with the skin.
        """
        if champion_id is None or not skin_id:
            return
        thread = threading.Thread(
            target=self._build_loading_name, args=(int(skin_id), int(champion_id)), daemon=True
        )
        thread.start()

    def _build_loading_name(self, skin_id: int, champion_id: int) -> None:
        generation = _next_name_generation()
        try:
            locale = self._client_locale()
            global _LAST_LOCALE
            if locale:
                _LAST_LOCALE = locale
                set_locale_hint(locale)
            set_cslol_mode(True)
            fantome = _resolve_fantome(champion_id, skin_id)
            if not fantome.is_file():
                # Spec 007: a package that is not on disk is usually still downloading. Give it
                # a few seconds before giving up — the pick happened seconds ago.
                deadline = time.time() + 4.0
                while not fantome.is_file() and time.time() < deadline:
                    time.sleep(0.2)
                    fantome = _resolve_fantome(champion_id, skin_id)
            if not fantome.is_file():
                # No fantome means the skin could not be fetched: say so in Chinese and
                # leave the current overlay alone instead of writing an empty pending
                # (spec 002 US2 / FR-07).
                log.warning(
                    f"[INJECT] cslol: 皮肤未下载 skin={skin_id}（英雄 {champion_id}），请先在 Rose 里导入"
                )
                return
            cache = WORK_MODS / f"rose_{skin_id}"
            source = cache
            temp: Optional[Path] = None
            if not (cache / ".ok").is_file():
                temp = WORK_MODS / f"_name_src_{skin_id}"
                shutil.rmtree(temp, ignore_errors=True)
                (temp / "WAD").mkdir(parents=True, exist_ok=True)
                with zipfile.ZipFile(fantome) as archive:
                    for entry in archive.namelist():
                        if entry.lower().startswith("wad/") and entry.lower().endswith(".wad.client"):
                            with archive.open(entry) as src, open(temp / "WAD" / Path(entry).name, "wb") as dst:
                                shutil.copyfileobj(src, dst)
                source = temp
            try:
                folder = build_loading_name(self.game_dir, WORK_MODS, source, skin_id)
            finally:
                if temp is not None:
                    shutil.rmtree(temp, ignore_errors=True)
            if generation != _NAME_GENERATION:
                # A later pick finished first; its payload is the current truth.
                log.info(f"[INJECT] cslol: loading name for {skin_id} discarded (newer pick pending)")
                return
            if folder:
                self._pack_table_wad(WORK_MODS / folder, skin_id)
            if generation != _NAME_GENERATION:
                return
            self._write_pending(champion_id, skin_id, [folder] if folder else [])
        except Exception as exc:
            log.warning(f"[INJECT] cslol: loading name skipped: {exc}")

    def _pack_table_wad(self, mod_dir: Path, skin_id: int) -> None:
        """Turn Rose's RAW/ string table into a wad mod the injector can merge.

        cslol refuses a mod without a wad ("Failed to find base wad for: _raw"),
        and the table lives in the client's language wad, so pack it into
        WAD/Global.<locale>.wad.client and let the overlay replace that wad.
        """
        try:
            raw = mod_dir / "RAW"
            if not raw.is_dir():
                return
            tables = list(raw.glob("DATA/Menu/*/lol.stringtable"))
            if not tables:
                return
            locale = tables[0].parent.name
            injector = self.injector_path()
            wad_make = (injector.parent if injector else self.tools_dir) / "wad-make.exe"
            if not wad_make.is_file():
                log.warning("[INJECT] cslol: wad-make.exe missing, loading name skipped")
                return
            stage = WORK_MODS.parent / f"wadstage_{skin_id}"
            shutil.rmtree(stage, ignore_errors=True)
            target = stage / "data" / "menu" / locale
            target.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(tables[0], target / "lol.stringtable")
            (mod_dir / "WAD").mkdir(parents=True, exist_ok=True)
            out = mod_dir / "WAD" / f"Global.{locale}.wad.client"
            result = subprocess.run([str(wad_make), str(stage), str(out)],
                                    capture_output=True, text=True, timeout=120,
                                    creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
            if result.returncode != 0 or not out.is_file():
                log.warning(f"[INJECT] cslol: wad-make failed for the loading name: {result.stdout[-200:]}")
                return
            shutil.rmtree(raw, ignore_errors=True)
            shutil.rmtree(stage, ignore_errors=True)
            log.info(f"[INJECT] cslol: loading name packed into {out.name} ({out.stat().st_size:,} B)")
        except Exception as exc:
            log.warning(f"[INJECT] cslol: could not pack the loading name: {exc}")

    @staticmethod
    def _client_locale() -> Optional[str]:
        """The client's UI language, read from the LCU API when it is up.

        The game only ships a handful of language wads and Tencent's client keeps
        its locale out of the file Rose looks at, so ask the client itself. The
        lockfile comes from the injector's own path profile (``--probe``) instead of
        a directory list hardcoded for one machine (spec 002 US1/R4).
        """
        candidates: List[Path] = []
        try:
            probe = CslolOverlayManager._probe_paths_static()
            lockfile = probe.get("lockfile")
            if lockfile:
                candidates.append(Path(lockfile))
        except Exception:
            pass
        if not candidates:
            log.info("[INJECT] cslol: no lockfile from --probe, the loading name keeps the default locale")
            return None
        for lockfile in candidates:
            if not lockfile.is_file():
                continue
            try:
                parts = lockfile.read_text(encoding="utf-8", errors="replace").split(":")
                port, password = int(parts[2]), parts[3]
            except (OSError, ValueError, IndexError):
                continue
            try:
                import urllib3
                import requests

                urllib3.disable_warnings()
                response = requests.get(
                    f"https://127.0.0.1:{port}/riotclient/region-locale",
                    auth=("riot", password), verify=False, timeout=2,
                )
                if response.ok:
                    locale = (response.json() or {}).get("locale")
                    if locale:
                        log.info(f"[INJECT] cslol: client locale {locale}")
                        return locale
            except Exception:
                continue
        return None

    @staticmethod
    def _write_pending(champion_id: int, skin_id: int, extras: List[str]) -> None:
        """Publish the extras for one pick (E2 ``LoadingNameRequest``, R6/R16).

        ``version`` lets the injector reject pre-002 payloads, and ``builtAt`` makes
        a stale file obvious in the log. The write is atomic: a concurrent rebuild
        must never observe half a JSON document.
        """
        try:
            BRIDGE_DIR.mkdir(parents=True, exist_ok=True)
            payload = {
                "version": 2,
                "champ": champion_id,
                "skin": skin_id,
                "locale": _LAST_LOCALE or "unknown",
                "extras": extras,
                "builtAt": time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime()),
            }
            tmp = PENDING_FILE.with_suffix(".json.tmp")
            tmp.write_text(json.dumps(payload), encoding="utf-8")
            os.replace(tmp, PENDING_FILE)
            log.info(f"[INJECT] cslol: loading name mods for {skin_id}: {extras or 'none'}")
        except Exception as exc:
            log.warning(f"[INJECT] cslol: could not write pending.json: {exc}")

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

    def _running_elevated(self) -> Optional[bool]:
        """Ask the running injector whether its token is elevated.

        A left-over unelevated instance is the classic reason a game shows the
        default skin while every log line says "injected": runoverlay cannot
        patch a process started by WeGame as administrator, so the hook is
        installed into nothing.
        """
        exe = self.injector_path()
        if exe is None:
            return None
        try:
            out = subprocess.run(
                [str(exe), "--elevated"],
                capture_output=True, text=True, timeout=10,
                creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
            )
            text = (out.stdout or "").strip()
            if "elevated=1" in text:
                return True
            if "elevated=0" in text:
                return False
        except Exception:
            pass
        return None

    def stop_injector(self, reason: str) -> None:
        """Stop the bridge and drop what it prepared (FR-018 / T056).

        Killing the process alone is not stopping: live/ and overlay/ still point at the last skin
        and the next pick rebuilds them. Clearing them makes "stopped" mean the game behaves as if
        nothing had ever been applied, and flipping the config switch off keeps anything from
        restarting the bridge behind the player's back.
        """
        self._stop_injector(reason)
        self.set_disabled(True)
        for folder in (BRIDGE_DIR / "live", BRIDGE_DIR / "overlay"):
            # overlay is a junction into overlay-cache; rmdir the link, never the target.
            if folder.is_symlink():
                try:
                    folder.unlink()
                except OSError as exc:
                    log.warning(f"[INJECT] cslol: could not drop {folder}: {exc}")
                continue
            if folder.exists():
                try:
                    shutil.rmtree(folder)
                except OSError as exc:
                    log.warning(f"[INJECT] cslol: could not drop {folder}: {exc}")
        log.info(f"[INJECT] cslol: stopped and cleared the prepared overlay ({reason})")

    def set_disabled(self, disabled: bool) -> None:
        """Write the switch the bridge itself reads (T057).

        The bridge answers "disabled" and refuses to build, so a switch that only the Python side
        believed in would have been theatre.
        """
        cfg = BRIDGE_DIR.parent / "config.ini"
        try:
            text = cfg.read_text(encoding="utf-8", errors="surrogateescape") if cfg.exists() else ""
            lines = text.split(nl)
            out, seen = [], False
            for line in lines:
                if line.strip().lower().startswith("disabled"):
                    out.append(f"disabled ={1 if disabled else 0}")
                    seen = True
                else:
                    out.append(line)
            if not seen:
                out.insert(1 if out and out[0].startswith("[") else 0, f"disabled ={1 if disabled else 0}")
            cfg.write_text(nl.join(out), encoding="utf-8", errors="surrogateescape")
            log.info(f"[INJECT] cslol: disabled = {1 if disabled else 0}")
        except Exception as exc:
            log.warning(f"[INJECT] cslol: could not write the disabled switch: {exc}")

    def _stop_injector(self, reason: str) -> None:
        log.info(f"[INJECT] cslol: stopping the injector ({reason})")
        try:
            subprocess.run(
                ["taskkill", "/F", "/IM", INJECTOR_EXE],
                capture_output=True, text=True, timeout=15,
                creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
            )
        except Exception as exc:
            log.warning(f"[INJECT] cslol: could not stop {INJECTOR_EXE}: {exc}")
        self._process = None

    def _ensure_running(self) -> bool:
        if self._is_running():
            elevated = self._running_elevated()
            if elevated is False:
                # Replace it: an unelevated injector silently patches nothing.
                self._stop_injector("it is not elevated, so runoverlay cannot patch the game")
            else:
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
