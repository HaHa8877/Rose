#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
Skin ID Mapping
Handles loading and finding skin IDs by name
"""

import json
import logging
import threading
from tools.rose_data import local_names
from typing import Optional
from pathlib import Path

from utils.core.paths import get_user_data_dir

log = logging.getLogger(__name__)


class SkinMapping:
    """Manages skin ID to name mappings"""
    
    def __init__(self, shared_state):
        """Initialize skin mapping
        
        Args:
            shared_state: Shared application state
        """
        self.shared_state = shared_state
        self.skin_id_mapping: dict[str, int] = {}
        self.skin_id_name_mapping: dict[int, str] = {}  # Normalized (lowercase) names for backward compatibility
        self.skin_id_original_name_mapping: dict[int, str] = {}  # Original names with proper case
        self.skin_mapping_loaded = False
        self._lock = threading.RLock()
        self._loaded_key = None

    def _key(self):
        return getattr(self.shared_state, "current_language", None), local_names.generation()

    def load_mapping(self) -> bool:
        with self._lock:
            self.clear()
            key = self._key()
            if not self._load_mapping() or key != self._key():
                self.clear()
                return False
            self._loaded_key = key
            return True

    def _load_mapping(self) -> bool:
        """Load skin ID mapping from file
        
        Returns:
            True if loaded successfully, False otherwise
        """
        language = getattr(self.shared_state, "current_language", None)
        if not language:
            log.warning("[SkinMonitor] No language detected; cannot load mapping")
            return False
        
        mapping_path = (
            get_user_data_dir()
            / "resources"
            / language
            / "skin_ids.json"
        )
        
        if not mapping_path.exists():
            log.warning(
                "[SkinMonitor] Skin mapping file missing: %s", mapping_path
            )
            return False
        
        try:
            with open(mapping_path, "r", encoding="utf-8") as handle:
                data = json.load(handle)
        except Exception as exc:  # noqa: BLE001
            log.error(
                "[SkinMonitor] Failed to load skin mapping %s: %s",
                mapping_path,
                exc,
            )
            return False
        
        if not isinstance(data, dict):
            log.error("Invalid name table %s", mapping_path)
            return False
        if language == "zh":
            try:
                data.update(local_names.additions(get_user_data_dir()))
            except (ValueError, OSError) as exc:
                log.warning("Local Chinese names unavailable, using original table: %s", exc)
        for skin_id_str, name in data.items():
            try:
                skin_id = int(skin_id_str)
            except (TypeError, ValueError):
                continue
            original_name = name.strip() if isinstance(name, str) else ""
            normalized = original_name.lower()
            if normalized:
                self.skin_id_mapping.setdefault(normalized, skin_id)
                self.skin_id_name_mapping[skin_id] = normalized
                self.skin_id_original_name_mapping[skin_id] = original_name  # Store original case
        
        self.skin_mapping_loaded = True
        log.info(
            "[SkinMonitor] Loaded %s skin mappings for '%s'",
            len(self.skin_id_mapping),
            language,
        )
        return True
    
    def find_skin_id_by_name(self, skin_name: str) -> Optional[int]:
        """Find skin ID by name using mapping
        
        Args:
            skin_name: Skin name to look up
            
        Returns:
            Skin ID if found, None otherwise
        """
        with self._lock:
            if self._loaded_key != self._key() and not self.load_mapping():
                return None
            return self.skin_id_mapping.get(skin_name.strip().lower())

    def find_skin_name_by_skin_id(self, skin_id: int) -> Optional[str]:
        """Look up by ID without discarding IDs that share a localized name."""
        with self._lock:
            if self._loaded_key != self._key() and not self.load_mapping():
                return None
            return self.skin_id_original_name_mapping.get(skin_id)

    def clear(self) -> None:
        with self._lock:
            self._loaded_key = None
            self.skin_mapping_loaded = False
            self.skin_id_mapping.clear()
            self.skin_id_name_mapping.clear()
            self.skin_id_original_name_mapping.clear()
