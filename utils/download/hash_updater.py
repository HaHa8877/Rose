#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
Game Hash File Updater
Checks for updates to CommunityDragon game hash files and downloads/combines them

A file is checked with a HEAD request on raw.githubusercontent.com: its ETag
changes with its content. Raw requests are not GitHub API calls, so they do not
spend the 60 calls an hour GitHub allows without a login (the commit lookups
this used before took 9 calls per start, 18 when the files changed).
"""

import json
import os
import struct
import requests
from pathlib import Path
from typing import Optional, Dict, Callable
from utils.core.logging import get_logger, get_named_logger, log_success
from config import APP_USER_AGENT, get_config_file_path

log = get_logger()
updater_log = get_named_logger("updater", prefix="log_updater")

GITHUB_RAW_BASE = "https://raw.githubusercontent.com/CommunityDragon/Data/master"
HASHES_DIR = "hashes/lol"
HASH_FILES = [f"hashes.game.txt.{i}" for i in range(9)]
TARGET_FILE = "hashes.game.txt"


def get_state_file() -> Path:
    """Get the path to the hash updater state file"""
    config_dir = get_config_file_path().parent
    return config_dir / "hash_updater_state.json"


def load_state() -> Dict:
    """Load local state from state file"""
    state_file = get_state_file()
    if not state_file.exists():
        return {}
    
    try:
        with open(state_file, 'r') as f:
            return json.load(f)
    except (json.JSONDecodeError, IOError) as e:
        log.warning(f"Failed to load hash updater state: {e}")
        return {}


def save_state(state: Dict):
    """Save local state to state file"""
    state_file = get_state_file()
    try:
        state_file.parent.mkdir(parents=True, exist_ok=True)
        with open(state_file, 'w') as f:
            json.dump(state, f, indent=2)
    except IOError as e:
        log.warning(f"Failed to save hash updater state: {e}")


def _file_url(hash_file: str) -> str:
    return f"{GITHUB_RAW_BASE}/{HASHES_DIR}/{hash_file}"


def remote_etags(session: requests.Session) -> Optional[Dict[str, str]]:
    """Each hash file's ETag on raw.githubusercontent.com (HEAD requests), or
    None when one could not be read."""
    etags = {}
    for hash_file in HASH_FILES:
        try:
            response = session.head(_file_url(hash_file), timeout=15, allow_redirects=True)
        except requests.RequestException as e:
            log.warning(f"Could not check {hash_file}: {e}")
            return None
        etag = response.headers.get("ETag")
        if response.status_code != 200 or not etag:
            log.warning(f"Could not check {hash_file} (HTTP {response.status_code})")
            return None
        etags[hash_file] = etag
    return etags


def check_for_updates(target_exists: bool = True) -> bool:
    """Check if hash files have been updated on GitHub

    Args:
        target_exists: whether the combined file is on disk. A state saved by an
            older Rose (commit SHAs, no ETags) is then taken as current: its
            ETags are recorded instead of downloading everything again.

    Returns:
        True if updates are available, False otherwise
    """
    session = requests.Session()
    session.headers.update({'User-Agent': APP_USER_AGENT})

    remote = remote_etags(session)
    if remote is None:
        return False

    local_state = load_state()
    local_etags = local_state.get('etags') or {}
    if not local_etags:
        if target_exists and local_state.get('files'):
            log.info("Recording the hash files' ETags (checked on raw.githubusercontent.com from now on)")
            save_state({'etags': remote})
            return False
        log.info("No local state for the hash files, they will be downloaded")
        return True

    changed = [name for name in HASH_FILES if remote.get(name) != local_etags.get(name)]
    if changed:
        log.info(f"Hash files updated: {', '.join(changed)}")
        return True

    log.debug("Hash files are up to date")
    return False


def download_file(url: str, session: requests.Session, status_callback: Optional[Callable[[str], None]] = None,
                  etags: Optional[Dict[str, str]] = None) -> Optional[bytes]:
    """Download a file from URL
    
    Args:
        url: URL to download from
        session: Requests session to use
        status_callback: Optional callback for status updates
        etags: Optional dict receiving the file's ETag under its name

    Returns:
        File contents as bytes, or None on error
    """
    try:
        filename = url.split('/')[-1]
        if status_callback:
            status_callback(f"Downloading {filename}...")

        response = session.get(url, timeout=30, stream=True)
        response.raise_for_status()
        if etags is not None and response.headers.get('ETag'):
            etags[filename] = response.headers['ETag']

        # Get total size if available
        total_size = int(response.headers.get('content-length', 0))
        downloaded = 0
        chunks = []
        
        for chunk in response.iter_content(chunk_size=8192):
            if chunk:
                chunks.append(chunk)
                downloaded += len(chunk)
                
                # Update status with progress if callback provided
                if status_callback:
                    size_mb = downloaded / (1024 * 1024)
                    status_callback(f"Downloading {filename}... ({size_mb:.1f} MB)")
        
        content = b''.join(chunks)
        
        size_mb = len(content) / (1024 * 1024)
        updater_log.info(f"Downloaded {filename} ({size_mb:.1f} MB)")
        if status_callback:
            status_callback(f"Downloaded {filename} ({size_mb:.1f} MB)")
        
        return content
    except requests.RequestException as e:
        filename = url.split('/')[-1]
        log.error(f"Failed to download {url}: {e}")
        updater_log.error(f"Failed to download {filename}: {e}")
        if status_callback:
            status_callback(f"Failed to download {filename}")
        return None


def combine_hash_files(contents: list[bytes]) -> bytes:
    """Combine multiple hash files into one
    
    Args:
        contents: List of hash file contents
    
    Returns:
        Combined file content
    """
    texts = [c.decode('utf-8') for c in contents]
    combined = '\n'.join(t.rstrip('\n') for t in texts)
    if combined and not combined.endswith('\n'):
        combined += '\n'
    return combined.encode('utf-8')


RHIX_MAGIC = 0x58494852   # "RHIX", the binary index the injector reads
RHIX_VERSION = 1
SOUND_SUFFIXES = (
    b"_sfx_audio.bnk",
    b"_sfx_events.bnk",
    b"_vo_audio.bnk",
    b"_vo_audio.wpk",
    b"_vo_events.bnk",
)


def write_sound_index(text_bytes: bytes, dst: Path) -> int:
    """Reduce the combined hash table to the sound index the injector ships with.

    The table's first column already *is* the XXH64 of the path, so this is a filter and a
    repack, not a hash computation. Keeping the 223 MB text on disk bought nothing: the injector
    only ever asks it about sound banks, and the whole point of 006 is a small install. The
    injector reads this file as a plain HashIndex (magic "RHIX", version 1).

    Returns the number of entries written.
    """
    rows = []
    for line in text_bytes.splitlines():
        space = line.find(b" ")
        if space <= 0:
            continue
        path = line[space + 1:].strip()
        if not path.endswith(SOUND_SUFFIXES):
            continue
        try:
            value = int(line[:space], 16)
        except ValueError:
            continue
        if not path or len(path) > 0xFFFF:
            continue
        rows.append((value, path))

    buf = bytearray()
    buf += struct.pack("<I", RHIX_MAGIC)
    buf += struct.pack("<I", RHIX_VERSION)
    buf += struct.pack("<I", len(rows))
    buf += struct.pack("<q", len(text_bytes))
    buf += struct.pack("<q", 0)
    for value, path in rows:
        buf += struct.pack("<Q", value)
        buf += struct.pack("<H", len(path))
        buf += path

    dst.parent.mkdir(parents=True, exist_ok=True)
    tmp = dst.with_name(dst.name + ".tmp")
    with open(tmp, "wb") as f:
        f.write(bytes(buf))
    os.replace(tmp, dst)
    return len(rows)


def update_hash_files(status_callback: Optional[Callable[[str], None]] = None, dev_mode: bool = False) -> bool:
    """Check for updates and download/combine hash files if needed
    
    Args:
        status_callback: Optional callback function to report status messages
        dev_mode: If True, skip hash check (for development)
    
    Returns:
        True if files were updated, False otherwise
    """
    import sys
    
    # Skip hash download/verification in dev mode
    if dev_mode:
        log.info("Hash file update skipped (dev mode)")
        updater_log.info("Hash file update skipped (dev mode)")
        if status_callback:
            status_callback("Hash check skipped (dev mode)")
        return False
    
    if status_callback:
        status_callback("Checking game hashes…")
    updater_log.info("Checking game hashes…")

    # Determine target path to check if file already exists on disk
    if getattr(sys, 'frozen', False):
        if hasattr(sys, '_MEIPASS'):
            _tools_dir = Path(sys._MEIPASS) / "injection" / "tools"
        else:
            base_dir = Path(sys.executable).parent
            _tools_dir = None
            for dir_path in [base_dir / "injection" / "tools", base_dir / "_internal" / "injection" / "tools"]:
                if dir_path.exists():
                    _tools_dir = dir_path
                    break
            if not _tools_dir:
                _tools_dir = base_dir / "injection" / "tools"
    else:
        _tools_dir = Path(__file__).parent.parent.parent / "injection" / "tools"
    target_exists = (_tools_dir / TARGET_FILE).exists()

    # Check if updates are available
    if not check_for_updates(target_exists=target_exists):
        if target_exists:
            updater_log.info("Game hashes are valid (no update needed)")
            if status_callback:
                status_callback("Game hashes are valid")
            return False
        else:
            # File doesn't exist on disk — force download even though API check
            # returned no updates (e.g. rate limited or network error)
            log.warning("Hash file missing on disk, forcing download despite update check result")
            updater_log.warning("Hash file missing on disk, forcing download")
    
    log.info("Hash files have been updated, downloading...")
    updater_log.info("Hash files have been updated, downloading...")
    if status_callback:
        status_callback("Updating game hashes…")
    
    session = requests.Session()
    session.headers.update({'User-Agent': APP_USER_AGENT})

    # Download all hash files
    contents = []
    etags: Dict[str, str] = {}
    for hash_file in HASH_FILES:
        url = _file_url(hash_file)
        log.info(f"Downloading {hash_file}...")
        updater_log.info(f"Downloading {hash_file}...")
        if status_callback:
            status_callback(f"Downloading {hash_file}...")
        content = download_file(url, session, status_callback, etags)
        if content is None:
            log.error(f"Failed to download {hash_file}")
            updater_log.error(f"Failed to download {hash_file}")
            if status_callback:
                status_callback(f"Failed to download {hash_file}")
            return False
        contents.append(content)
    
    # Combine files
    log.info("Merging hashes files...")
    updater_log.info("Merging hashes files...")
    if status_callback:
        status_callback("Merging hashes files...")
    combined_content = combine_hash_files(contents)
    
    # Get target path (same logic as injection manager)
    if getattr(sys, 'frozen', False):
        # Running as compiled executable
        if hasattr(sys, '_MEIPASS'):
            # One-file mode: tools are in _MEIPASS
            base_path = Path(sys._MEIPASS)
            tools_dir = base_path / "injection" / "tools"
        else:
            # One-dir mode: tools are alongside executable
            base_dir = Path(sys.executable).parent
            possible_tools_dirs = [
                base_dir / "injection" / "tools",
                base_dir / "_internal" / "injection" / "tools",
            ]
            tools_dir = None
            for dir_path in possible_tools_dirs:
                if dir_path.exists():
                    tools_dir = dir_path
                    break
            if not tools_dir:
                tools_dir = possible_tools_dirs[0]
    else:
        # Running as Python script
        tools_dir = Path(__file__).parent.parent.parent / "injection" / "tools"
    
    tools_dir.mkdir(parents=True, exist_ok=True)
    target_path = tools_dir / TARGET_FILE
    
    # Write combined file
    try:
        updater_log.info(f"Writing {TARGET_FILE}...")
        if status_callback:
            status_callback(f"Writing {TARGET_FILE}...")
        with open(target_path, 'wb') as f:
            f.write(combined_content)
        size_mb = len(combined_content) / (1024 * 1024)
        updater_log.info(f"Successfully created {TARGET_FILE} ({size_mb:.1f} MB)")
    except IOError as e:
        log.error(f"Failed to write {TARGET_FILE}: {e}")
        updater_log.error(f"Failed to write {TARGET_FILE}: {e}")
        if status_callback:
            status_callback(f"Failed to write {TARGET_FILE}")
        return False

    # Then trade the text for the index. The injector only needs the sound rows, so the 223 MB
    # table is rebuilt into a ~6 MB binary and deleted; the features that used to read the text
    # (wad-extract, the whole-wad unpack) left in 006 as well.
    index_path = tools_dir.parent / "rose-cslol" / "hashes.sfx.idx"
    try:
        rows = write_sound_index(combined_content, index_path)
        size_kb = index_path.stat().st_size / 1024
        updater_log.info(f"Wrote {index_path.name}: {rows} sound entries ({size_kb:.0f} KB)")
        log_success(log, f"Sound index ready ({rows} entries)", "")
        if status_callback:
            status_callback(f"Sound index ready ({rows} entries)")
        try:
            target_path.unlink()
            updater_log.info(f"Removed {TARGET_FILE}; the sound index replaces it")
        except OSError as exc:
            updater_log.warning(f"Could not remove {TARGET_FILE}: {exc}")
    except (OSError, struct.error) as exc:
        # A failed index leaves the table in place: a big install beats a silent skin.
        updater_log.error(f"Could not build the sound index, keeping {TARGET_FILE}: {exc}")
        log.error(f"Could not build the sound index: {exc}")
    
    # Record what was downloaded: the next start compares these ETags
    if len(etags) == len(HASH_FILES):
        save_state({'etags': etags})

    updater_log.info("Game hashes updated successfully")
    if status_callback:
        status_callback("Game hashes updated successfully")
    
    return True

