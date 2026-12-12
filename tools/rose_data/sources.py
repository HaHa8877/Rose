# -*- coding: utf-8 -*-
"""数据源探测（T005）。

数据全部来自 CommunityDragon 的 `latest` 镜像（research R4）：

    https://raw.communitydragon.org/latest/content-metadata.json
    https://raw.communitydragon.org/latest/plugins/rcp-be-lol-game-data/global/{locale}/v1/skins.json

用标准库 `urllib`（不用 requests）：Windows 上 `urllib.request.getproxies`
会读 Internet Settings，用户开系统代理就自动生效，产品里不写死代理地址。

**304 必须判成 current**：urllib 把 304 当异常抛（`HTTPError`），第一版把它
误判成 `missing` 会让人以为数据源没了。404 才是 missing。
"""

from __future__ import annotations

import json
import urllib.error
import urllib.request
from dataclasses import dataclass
from pathlib import Path
from typing import Dict, Optional

CDN = "https://raw.communitydragon.org/latest"
META_URL = CDN + "/content-metadata.json"
SKINS_URL = CDN + "/plugins/rcp-be-lol-game-data/global/%s/v1/skins.json"

UA = "rose-data/1.0 (+local tool)"
TIMEOUT = 15

#: 一次性探测的项：名字 → URL。皮肤表按语言动态加。
FIXED = {
    "content-metadata": META_URL,
}


@dataclass
class DataSource:
    name: str
    url: str
    state: str          # current | stale | missing | unreachable | skipped
    etag: Optional[str] = None
    detail: str = ""

    def as_dict(self) -> dict:
        return {"name": self.name, "url": self.url, "state": self.state,
                "etag": self.etag, "detail": self.detail}


def _request(url: str, etag: Optional[str] = None, method: str = "GET") -> "tuple[int, Optional[str], bytes]":
    """返回 (status, etag, body)。异常原样抛给调用方分类。"""
    request = urllib.request.Request(url, method=method)
    request.add_header("User-Agent", UA)
    request.add_header("Accept", "*/*")
    if etag:
        request.add_header("If-None-Match", etag)
    try:
        with urllib.request.urlopen(request, timeout=TIMEOUT) as response:
            return (
                getattr(response, "status", 200),
                response.headers.get("ETag"),
                b"" if method == "HEAD" else response.read(),
            )
    except urllib.error.HTTPError as exc:
        if exc.code == 304:
            return 304, etag, b""
        raise


def _load_state(ctx) -> Dict[str, str]:
    path: Path = ctx.sources_state_path
    if not path.exists():
        return {}
    try:
        data = json.loads(path.read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return {}
    etags = data.get("etags") if isinstance(data, dict) else None
    return {str(k): str(v) for k, v in etags.items()} if isinstance(etags, dict) else {}


def save_state(ctx, etags: Dict[str, str]) -> None:
    path: Path = ctx.sources_state_path
    try:
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(
            json.dumps({"etags": etags}, ensure_ascii=False, indent=2),
            encoding="utf-8",
        )
    except OSError:
        pass  # 指纹存不下不影响本次判断


def probe(ctx, name: str, url: str, etags: Optional[Dict[str, str]] = None) -> DataSource:
    """HEAD + If-None-Match。304 → current（不重下）。"""
    store = etags if etags is not None else _load_state(ctx)
    known = store.get(name)
    try:
        status, new_etag, _ = _request(url, etag=known, method="HEAD")
    except urllib.error.HTTPError as exc:
        if exc.code == 404:
            return DataSource(name, url, "missing", known, "404")
        return DataSource(name, url, "unreachable", known, "HTTP %d" % exc.code)
    except Exception as exc:  # URLError / timeout / ssl
        return DataSource(name, url, "unreachable", known, "%s: %s" % (type(exc).__name__, exc))

    if status == 304:
        return DataSource(name, url, "current", known, "not modified")
    if new_etag:
        store[name] = new_etag
    return DataSource(name, url, "stale", new_etag or known, "")


def fetch_json(url: str) -> object:
    """真正把内容取回来；失败抛异常，由调用方记 refused/failed。"""
    status, _etag, body = _request(url, method="GET")
    if status != 200:
        raise RuntimeError("GET %s returned %d" % (url, status))
    return json.loads(body.decode("utf-8"))


def probe_skins(ctx, dir_name: str, etags: Optional[Dict[str, str]] = None) -> DataSource:
    """一个语言目录：按 `paths.cdn_locales_for` 的顺序试，第一个 200/304 的胜出。"""
    from . import paths as paths_mod

    last = None
    for cdn_locale in paths_mod.cdn_locales_for(dir_name):
        name = "skins:%s" % cdn_locale
        found = probe(ctx, name, SKINS_URL % cdn_locale, etags)
        if found.state in ("current", "stale"):
            return found
        last = found
    if last is not None:
        last.name = "skins:%s" % dir_name
    return last or DataSource("skins:%s" % dir_name, SKINS_URL % dir_name, "unreachable", None, "")


def content_version(ctx, etags: Optional[Dict[str, str]] = None) -> Optional[str]:
    """`16.24.8469498+branch…`；取不到返回 None（不阻断其它判断）。"""
    try:
        payload = fetch_json(META_URL)
    except Exception:
        return None
    if isinstance(payload, dict):
        value = payload.get("version")
        return str(value) if value else None
    return None
