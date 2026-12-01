#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
Tools Manager

The LTK Manager leg is gone in this build: injection runs through the cslol
bridge (``rose-cslol/RoseCslol.exe``). Nothing here looks for, starts or
validates an LTK Manager install any more; the compat attributes below only
exist so older modules keep importing cleanly.
"""

from pathlib import Path
from typing import Dict, Optional

from utils.core.logging import get_logger

log = get_logger()

# Historical names, no longer used for any check.
LTF_LAUNCHER = "ltk_launcher.exe"
LTF_BRIDGE_DLL = "LeagueToolFlop.dll"

INJECTOR_EXE = "RoseCslol.exe"


def injector_candidates(tools_dir: Path) -> list[Path]:
    """Places RoseCslol.exe lives, next to the tools folder or beside Rose.exe."""
    dirs = [tools_dir]
    try:
        for base in (tools_dir.parent, tools_dir.parent.parent, tools_dir.parent.parent.parent):
            dirs.append(base)
    except Exception:
        pass
    return [d / "rose-cslol" / INJECTOR_EXE for d in dirs]


class ToolsManager:
    """Reports whether the cslol injector this build needs is present."""

    def __init__(self, tools_dir: Path):
        self.tools_dir = tools_dir

    def detect_injector(self) -> Optional[Path]:
        for candidate in injector_candidates(self.tools_dir):
            if candidate.is_file():
                return candidate
        return None

    def check_tools_available(self) -> bool:
        found = self.detect_injector()
        if found is None:
            log.warning(f"Missing cslol injector ({INJECTOR_EXE}) next to Rose in {self.tools_dir}")
            log.warning("Reinstall Rose, or allow its files through your antivirus.")
            return False
        log.debug(f"[INJECT] cslol injector: {found}")
        return True

    def detect_tools(self) -> Dict[str, Path]:
        tools: Dict[str, Path] = {}
        found = self.detect_injector()
        if found is not None:
            tools["injector"] = found
        else:
            log.error(f"[INJECTOR] Missing tool: {INJECTOR_EXE}")
        return tools
