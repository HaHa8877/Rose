"""Fetching one package, or a handful, without lying about what happened.

The repository publishes no checksums, so "verifying" here means: the bytes arrived, they are
a ZIP, the archive opens, and its member list is plausible. That catches truncation and HTML
error pages, which are the two failure modes actually seen in the wild.
"""

from __future__ import annotations

import hashlib
import os
import threading
import time
import zipfile
from concurrent.futures import Future, ThreadPoolExecutor
from typing import Dict, List, Optional

from . import client, source

#: How many packages may be in flight at once. Three keeps the CDN happy and the UI responsive.
MAX_PARALLEL = 3

#: Packages are ZIPs; a fantome starts with this and nothing else does.
ZIP_MAGIC = b"PK\x03\x04"


class JobState:
    QUEUED = "queued"
    FETCHING = "fetching"
    VERIFYING = "verifying"
    DONE = "done"
    FAILED = "failed"


class DownloadJob:
    """One package, from "we would like it" to "it is on disk" (or not)."""

    def __init__(self, champion_id: int, skin_id: int, url: str, dest: str):
        self.champion_id = champion_id
        self.skin_id = skin_id
        self.url = url
        self.dest = dest
        self.state = JobState.QUEUED
        self.bytes = 0
        self.sha256: Optional[str] = None
        self.failure_kind: Optional[str] = None
        self.failure_detail: Optional[str] = None
        self.started_at: Optional[float] = None
        self.finished_at: Optional[float] = None

    @property
    def ok(self) -> bool:
        return self.state == JobState.DONE

    def __repr__(self) -> str:
        return "<DownloadJob %s/%s %s%s>" % (
            self.champion_id,
            self.skin_id,
            self.state,
            "" if self.ok else " (%s)" % (self.failure_kind or "?"),
        )


class Downloader:
    """A small, honest queue.

    The same destination is never fetched twice at the same time; a second request for it
    attaches to the first job instead of starting another download.
    """

    def __init__(self, config: source.SourceConfig = None, log=None, max_parallel: int = MAX_PARALLEL):
        self.config = config or source.DEFAULT
        self._log = log or (lambda line: None)
        self._pool = ThreadPoolExecutor(max_workers=max_parallel, thread_name_prefix="skinlib")
        self._lock = threading.Lock()
        self._running: Dict[str, Future] = {}
        self._cancelled = False

    # -- paths ---------------------------------------------------------------------

    def target_path(self, skins_root: str, champion_id: int, skin_id: int) -> str:
        """Where a package has to live for the injector to find it.

        Shallow layout: ``skins\\<champ>\\<skin>\\<skin>.fantome``. ``RoseCslol.resolve`` already
        understands this and the deeper bundle layout, so nothing in C# has to move.
        """
        return os.path.join(skins_root, str(champion_id), str(skin_id), "%d.fantome" % skin_id)

    # -- one package ---------------------------------------------------------------

    def fetch(self, url: str, dest: str, job: DownloadJob = None) -> DownloadJob:
        """Download ``url`` to ``dest``. Blocking; safe to call from a worker thread."""
        job = job or DownloadJob(0, 0, url, dest)
        job.state = JobState.FETCHING
        job.started_at = time.time()
        part = dest + ".part"
        try:
            os.makedirs(os.path.dirname(dest), exist_ok=True)
            status, body, _etag = client.http_get(url)
            if status == 304 or body is None:
                raise client.FetchError(client.FailureKind.UNKNOWN, "server said unchanged for a package")
            job.state = JobState.VERIFYING
            with open(part, "wb") as handle:
                handle.write(body)
                handle.flush()
                os.fsync(handle.fileno())
            job.bytes = len(body)
            job.sha256 = hashlib.sha256(body).hexdigest()
            _verify_package(part, body)
            os.replace(part, dest)
            job.state = JobState.DONE
            job.finished_at = time.time()
            self._log(
                "skinlib: fetch %s -> %s (%d B, %d ms)"
                % (_short(url), os.path.basename(dest), job.bytes, int((job.finished_at - job.started_at) * 1000))
            )
            return job
        except client.FetchError as exc:
            return self._fail(job, exc.kind, exc.detail, part)
        except OSError as exc:
            kind = client.FailureKind.NO_SPACE if getattr(exc, "errno", None) == 28 else client.FailureKind.UNKNOWN
            return self._fail(job, kind, "%s: %s" % (type(exc).__name__, exc), part)
        except Exception as exc:  # never let a worker die silently
            return self._fail(job, client.FailureKind.UNKNOWN, repr(exc), part)

    def _fail(self, job: DownloadJob, kind: str, detail: str, part: str) -> DownloadJob:
        job.state = JobState.FAILED
        job.failure_kind = kind
        job.failure_detail = detail
        job.finished_at = time.time()
        try:
            if os.path.exists(part):
                os.remove(part)
        except OSError:
            pass
        self._log("skinlib: fetch failed %s (%s) %s" % (_short(job.url), kind, detail))
        return job

    # -- many packages -------------------------------------------------------------

    def enqueue(self, jobs: List[DownloadJob]) -> Dict[str, Future]:
        """Start (or join) a download per destination. Returns dest -> Future."""
        out: Dict[str, Future] = {}
        for job in jobs:
            with self._lock:
                existing = self._running.get(job.dest)
                if existing is not None:
                    out[job.dest] = existing
                    continue
                if self._cancelled:
                    job.state = JobState.FAILED
                    job.failure_kind = "cancelled"
                    continue
                future = self._pool.submit(self.fetch, job.url, job.dest, job)
                self._running[job.dest] = future
            out[job.dest] = future
        return out

    def cancel_pending(self, reason: str = "the user picked another champion") -> int:
        """Stop accepting work and forget the queue.

        Jobs already in flight are left alone: killing a half-written file is worse than letting
        it finish, and the destination is written through ``.part`` so nothing is half-visible.
        """
        with self._lock:
            self._cancelled = True
            count = len(self._running)
            self._running.clear()
        if count:
            self._log("skinlib: cancelled %d pending download(s): %s" % (count, reason))
        return count

    def resume(self) -> None:
        with self._lock:
            self._cancelled = False

    def wait(self, futures: Dict[str, Future], timeout: Optional[float] = None) -> List[DownloadJob]:
        return [f.result(timeout=timeout) for f in futures.values()]

    def close(self) -> None:
        self._pool.shutdown(wait=False)


def _verify_package(path: str, body: bytes) -> None:
    """Reject anything that is not a readable fantome, before it replaces a good file."""
    if len(body) < 4 or body[:4] != ZIP_MAGIC:
        raise client.FetchError(client.FailureKind.CHECKSUM, "not a ZIP (%r)" % (body[:4],))
    if len(body) < 512:
        raise client.FetchError(client.FailureKind.CHECKSUM, "implausibly small package (%d B)" % len(body))
    try:
        with zipfile.ZipFile(path) as archive:
            names = archive.namelist()
    except zipfile.BadZipFile as exc:
        raise client.FetchError(client.FailureKind.CHECKSUM, "broken ZIP: %s" % exc)
    if not any(name.upper().startswith(("WAD/", "META/")) for name in names):
        raise client.FetchError(client.FailureKind.CHECKSUM, "ZIP has neither WAD/ nor META/ (%d member(s))" % len(names))


def _short(url: str) -> str:
    try:
        from urllib.parse import urlsplit

        return urlsplit(url).path.lstrip("/").split("/", 3)[-1]
    except Exception:
        return url
