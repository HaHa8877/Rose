# -*- coding: utf-8 -*-
"""外部数据源与条件请求（T006）。

规则（research R7、D2）：
- 用 `HEAD` + `If-None-Match`，命中 304 就是 `current`，比 `GET` 省 233 MB；
- 网络失败只允许落成 `unreachable`，**不许**变成"已最新"；
- 指纹写进 `state/sources.json`，没有指纹就当作第一次。
"""

from __future__ import annotations

import json
import urllib.error
import urllib.request
from dataclasses import dataclass, field
from pathlib import Path
from typing import Dict, Optional

from . import logs

TIMEOUT_S = 8.0
STATE_FILE = "sources.json"


@dataclass
class DataSource:
    """`data-model.md` 的 DataSource。"""

    name: str
    url: str
    state: str = "unreachable"       # current | stale | missing | unreachable | skipped
    etag: Optional[str] = None
    bytes: int = 0
    detail: str = ""

    def as_dict(self) -> dict:
        return {
            "name": self.name,
            "url": self.url,
            "state": self.state,
            "etag": self.etag,
            "bytes": self.bytes,
            "detail": self.detail,
        }


def _store_path(data_dir: Path) -> Path:
    path = data_dir / "state"
    path.mkdir(parents=True, exist_ok=True)
    return path / STATE_FILE


def load_store(data_dir: Path) -> Dict[str, dict]:
    try:
        return json.loads(_store_path(data_dir).read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return {}


def save_store(data_dir: Path, store: Dict[str, dict]) -> None:
    path = _store_path(data_dir)
    tmp = path.with_suffix(".tmp")
    tmp.write_text(json.dumps(store, ensure_ascii=False, indent=1), encoding="utf-8")
    tmp.replace(path)


def probe(name: str, url: str, data_dir: Path, timeout: float = TIMEOUT_S) -> DataSource:
    """问一次远端：304 → current，200 → stale（内容可能与本地不同），异常 → unreachable。"""
    source = DataSource(name=name, url=url)
    store = load_store(data_dir)
    known = store.get(name) or {}
    headers = {"User-Agent": "Rose-update-check/1"}
    if known.get("etag"):
        headers["If-None-Match"] = known["etag"]
    request = urllib.request.Request(url, method="HEAD", headers=headers)
    try:
        with urllib.request.urlopen(request, timeout=timeout) as response:
            source.bytes = int(response.headers.get("Content-Length") or 0)
            etag = response.headers.get("ETag")
            source.etag = etag or source.etag
            source.state = "stale"
            source.detail = "reachable"
            if etag and etag == known.get("etag"):
                source.state = "current"
                source.detail = "not modified"
    except urllib.error.HTTPError as exc:
        if exc.code == 304:
            # urllib 把 304 当异常抛；对我们它恰恰是"没变过"这个成功答案
            source.state = "current"
            source.detail = "not modified"
        elif exc.code == 404:
            source.state = "missing"
            source.detail = "HTTP 404"
        elif exc.code >= 500:
            source.state = "unreachable"
            source.detail = "HTTP %d" % exc.code
        else:
            source.state = "missing"
            source.detail = "HTTP %d" % exc.code
    except (urllib.error.URLError, OSError, ValueError) as exc:
        source.state = "unreachable"
        source.detail = "%s: %s" % (type(exc).__name__, exc)
    if source.etag:
        store[name] = {"etag": source.etag, "url": url}
        try:
            save_store(data_dir, store)
        except OSError as exc:
            logs.failed("refresh", "write source fingerprints", exc)
    return source
