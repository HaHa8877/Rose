"""HTTP for the skin library: small, typed, and honest about why it failed.

Uses ``urllib`` rather than ``requests`` on purpose: on Windows ``urllib.request.getproxies``
reads the Internet Settings registry keys, so a user who turned on a system proxy gets it for
free without us ever writing a proxy address into the product.
"""

from __future__ import annotations

import socket
import urllib.error
import urllib.request
from typing import Optional, Tuple

USER_AGENT = "Rose-skinlib/1.0"


class FailureKind:
    """The six ways a fetch can fail. Each one gets its own sentence in the UI."""

    OFFLINE = "offline"
    HTTP_4XX = "http-4xx"
    HTTP_5XX = "http-5xx"
    CHECKSUM = "checksum"
    NO_SPACE = "no-space"
    UNKNOWN = "unknown"


class FetchError(Exception):
    def __init__(self, kind: str, detail: str, status: Optional[int] = None):
        super().__init__("%s: %s" % (kind, detail))
        self.kind = kind
        self.detail = detail
        self.status = status


def http_get(
    url: str,
    etag: Optional[str] = None,
    connect_timeout: float = 10.0,
    read_timeout: float = 30.0,
) -> Tuple[int, Optional[bytes], Optional[str]]:
    """GET ``url``.

    Returns ``(status, body, etag)``. ``status`` 304 means "unchanged" and ``body`` is None.
    Raises :class:`FetchError` with a :class:`FailureKind` for anything else.
    """
    request = urllib.request.Request(url, method="GET")
    request.add_header("User-Agent", USER_AGENT)
    request.add_header("Accept", "application/octet-stream")
    if etag:
        request.add_header("If-None-Match", etag)

    try:
        with urllib.request.urlopen(request, timeout=max(connect_timeout, read_timeout)) as response:
            body = response.read()
            return response.status, body, response.headers.get("ETag")
    except urllib.error.HTTPError as exc:
        if exc.code == 304:
            return 304, None, etag
        kind = FailureKind.HTTP_5XX if exc.code >= 500 else FailureKind.HTTP_4XX
        raise FetchError(kind, "HTTP %d from %s" % (exc.code, _host(url)), exc.code)
    except urllib.error.URLError as exc:
        raise FetchError(FailureKind.OFFLINE, "%s (%s)" % (exc.reason, _host(url)))
    except socket.timeout:
        raise FetchError(FailureKind.OFFLINE, "timed out talking to %s" % _host(url))
    except OSError as exc:
        raise FetchError(FailureKind.UNKNOWN, "%s: %s" % (type(exc).__name__, exc))


def _host(url: str) -> str:
    try:
        from urllib.parse import urlsplit

        return urlsplit(url).hostname or url
    except Exception:
        return url
