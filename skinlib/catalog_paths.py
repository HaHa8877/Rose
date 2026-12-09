"""Where the pieces of the skin library live.

Two files matter and neither is installed next to this module. `champions.json` ships inside
the injector's tool directory (it is the game's champion-name table), and the package cache is
under the user's data directory. Both are looked up rather than assumed, so the same code works
from the repository, from a PyInstaller bundle, and from the installed layout.
"""

from __future__ import annotations

import os
import sys
from pathlib import Path
from typing import List, Optional

from utils.core.paths import get_user_data_dir


def _candidates() -> List[Path]:
    out: List[Path] = []
    exe = Path(sys.executable).resolve()
    out.append(exe.parent / "_internal" / "rose-cslol" / "champions.json")
    out.append(exe.parent / "rose-cslol" / "champions.json")
    here = Path(__file__).resolve()
    # <repo>/skinlib/catalog_paths.py -> <repo>
    out.append(here.parents[1] / "_internal" / "rose-cslol" / "champions.json")
    out.append(here.parents[1] / "rose-cslol" / "champions.json")
    try:
        meipass = Path(getattr(sys, "_MEIPASS", ""))
        if str(meipass):
            out.append(meipass / "_internal" / "rose-cslol" / "champions.json")
            out.append(meipass / "rose-cslol" / "champions.json")
    except Exception:
        pass
    return out


def find_champions_json() -> Optional[str]:
    # An explicit override first: the repository has no copy of the game's champion table (it
    # ships inside the injector tools), so tests and probes need a way to point at one.
    forced = os.environ.get("ROSE_CHAMPIONS_JSON", "").strip()
    if forced and os.path.isfile(forced):
        return forced
    for path in _candidates():
        try:
            if path.is_file():
                return str(path)
        except OSError:
            continue
    # Running from the repository: the table only exists once Rose has been installed, so ask
    # the injector's own directory discovery instead of guessing at install locations.
    try:
        from injection.overlay.cslol_manager import _candidate_tools_dirs  # local import: heavy module

        for tools in _candidate_tools_dirs():
            candidate = Path(tools) / "champions.json"
            try:
                if candidate.is_file():
                    return str(candidate)
            except OSError:
                continue
    except Exception:
        pass
    return None


def find_skins_root() -> Path:
    """The package cache the injector already reads. Created on demand, never scanned."""
    return get_user_data_dir() / "skins"
