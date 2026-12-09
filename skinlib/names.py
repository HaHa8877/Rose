"""The client's own skin names, kept on disk so the window does not change language.

The catalogue carries one English name per skin, because that is what the packages
declare. The client knows the same skins in the player's language, behind
`/lol-game-data/assets/v1/skins.json`, which needs the client to be running.

A window that said one language while the client was up and another while it was down
would be worse than either, so the localised names are *cached next to the patch they
belong to*: read once from the client when it is up, then used while the client is
closed. A new patch makes the cache stale and the window quietly falls back to English
until the client is up again. Nothing here ever fails a row: no cache and no client
means the English name, which is what the catalogue gave us.
"""

from __future__ import annotations

import json
import os
from typing import Dict, Optional

_SKINS_PATH = "/lol-game-data/assets/v1/skins.json"


def cache_directory(user_data_dir: str) -> str:
    return os.path.join(user_data_dir, "cache", "names")


def cache_path(user_data_dir: str, patch: Optional[str]) -> str:
    """One file per patch, so an update cannot serve last patch's names."""
    return os.path.join(cache_directory(user_data_dir), "names-%s.json" % (patch or "unknown"))


def load(user_data_dir: str, patch: Optional[str]) -> Dict[int, str]:
    """The cached names for `patch`, or an empty map when there are none yet."""
    path = cache_path(user_data_dir, patch)
    try:
        with open(path, "r", encoding="utf-8") as handle:
            document = json.load(handle)
        names = document.get("names") or {}
        if document.get("patch") != (patch or "unknown"):
            return {}
        return {int(key): str(value) for key, value in names.items() if value}
    except (OSError, ValueError, TypeError):
        return {}


def save(user_data_dir: str, patch: Optional[str], names: Dict[int, str]) -> bool:
    """Write the map atomically; a failure only costs the cache, never the window."""
    if not names:
        return False
    path = cache_path(user_data_dir, patch)
    try:
        os.makedirs(os.path.dirname(path), exist_ok=True)
        temporary = path + ".part"
        with open(temporary, "w", encoding="utf-8") as handle:
            json.dump({"patch": patch or "unknown", "count": len(names),
                       "names": {str(k): v for k, v in sorted(names.items())}},
                      handle, ensure_ascii=False)
        os.replace(temporary, path)
        return True
    except OSError:
        return False


def from_document(document) -> Dict[int, str]:
    """`{skinId: name}` from the client's own skins.json payload, ignoring unusable rows."""
    if isinstance(document, list):
        rows = document
    elif isinstance(document, dict):
        rows = document.get("skins") or document.get("data") or []
    else:
        return {}
    names: Dict[int, str] = {}
    for row in rows:
        if not isinstance(row, dict):
            continue
        try:
            skin_id = int(row.get("id"))
        except (TypeError, ValueError):
            continue
        name = row.get("name")
        if isinstance(name, str) and name.strip():
            names[skin_id] = name.strip()
    return names


def fetch(log=None) -> Dict[int, str]:
    """Ask the running client for its names. Empty when the client is not running.

    The client is the only source, so an exception here is normal (it is closed) and is
    reported at debug level rather than as a failure.
    """
    try:
        from lcu.core.client import LCU
        client = LCU()
        if not client.ok:
            return {}
        document = client.get(_SKINS_PATH, timeout=2.0, use_cache=False)
        return from_document(document)
    except Exception as exc:
        if log:
            log("[SKINLIB] client skin names unavailable (%s)" % type(exc).__name__)
        return {}


def localized(user_data_dir: str, patch: Optional[str], log=None,
              allow_fetch: bool = True) -> Dict[int, str]:
    """Cached names first, the client second, English when neither answers."""
    cached = load(user_data_dir, patch)
    if cached:
        return cached
    if not allow_fetch:
        return {}
    fetched = fetch(log=log)
    if fetched:
        save(user_data_dir, patch, fetched)
    return fetched
