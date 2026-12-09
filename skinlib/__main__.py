"""Command line surface for the probes.

Three verbs, each printing one line of JSON, so a PowerShell probe never has to import Python:

    python -m skinlib catalog  --champions <champions.json> [--root <rose data>]
    python -m skinlib url      --champions <json> --champion <id|name> --skin <id>
    python -m skinlib ensure   --champions <json> --skins-root <dir> --champion <id> --skin <id>
    python -m skinlib verify   --path <fantome>

Exit codes: 0 ok, 3 not found, 4 failed.
"""

from __future__ import annotations

import argparse
import json
import os
import sys

from . import cache, catalog, client, downloader, ensure, names, rows, source


def _snapshot(champions_json: str, root: str = None, refresh: bool = False):
    ids = catalog.load_champion_ids(champions_json)
    store = catalog.SnapshotStore(root or os.path.join(os.environ.get("LOCALAPPDATA", ""), "Rose"))
    if not refresh:
        snapshot = store.load("skins", ids)
        if snapshot is not None:
            return snapshot, store
    status, body, etag = client.http_get(source.DEFAULT.catalog_url("skins"))
    if status != 200 or not body:
        raise client.FetchError(client.FailureKind.UNKNOWN, "catalogue answered %s" % status)
    snapshot = catalog.parse_index(body, "skins", ids)
    store.save("skins", body, etag, snapshot)
    return snapshot, store


def _cmd_catalog(args) -> int:
    snapshot, _store = _snapshot(args.champions, args.root, args.refresh)
    print(
        json.dumps(
            {
                "ok": True,
                "patch": snapshot.patch,
                "champions": len(snapshot.champions),
                "skins": snapshot.skin_count(),
                "bytes": snapshot.raw_bytes,
                "skipped": snapshot.skipped,
                "monkeyking": (snapshot.champion("MonkeyKing").champion_id if snapshot.champion("MonkeyKing") else None),
                "nunu": (snapshot.champion("Nunu").champion_id if snapshot.champion("Nunu") else None),
            }
        )
    )
    return 0


def _cmd_url(args) -> int:
    snapshot, _store = _snapshot(args.champions, args.root)
    catalogue = ensure.Catalogue(snapshot)
    champion_id = int(args.champion) if str(args.champion).isdigit() else None
    if champion_id is None:
        entry = snapshot.champion(args.champion)
        if entry is None:
            print(json.dumps({"ok": False, "error": "unknown champion"}))
            return 3
        champion_id = entry.champion_id
    found = catalogue.lookup(champion_id, int(args.skin))
    if found is None:
        print(json.dumps({"ok": False, "error": "not in the catalogue", "champion": champion_id, "skin": int(args.skin)}))
        return 3
    key, skin, variant = found
    url = (
        source.DEFAULT.package_url(key, skin.name)
        if variant is None
        else source.DEFAULT.package_url(key, skin.name, variant.name)
    )
    print(json.dumps({"ok": True, "champion": champion_id, "skin": int(args.skin), "name": skin.name,
                      "variant": None if variant is None else variant.name, "url": url}))
    return 0


def _cmd_ensure(args) -> int:
    snapshot, _store = _snapshot(args.champions, args.root)
    catalogue = ensure.Catalogue(snapshot)
    result = ensure.ensure_skin(int(args.champion), int(args.skin), args.skins_root, catalogue)
    if not result.ok and result.state == "missing" and result.detail == "not in the catalogue":
        # The catalogue keys skins by the full id the game uses (236009), not the short number the
        # window shows (9). Saying so beats "not in the catalogue" when the skin is right there.
        full = rows.full_skin_id(int(args.champion), int(args.skin))
        found = catalogue.lookup(int(args.champion), full)
        if full != int(args.skin) and found is not None and found[0] is not None:
            result.detail = "not in the catalogue; the id is the full one, try %d" % full
    print(
        json.dumps(
            {
                "ok": result.ok,
                "state": result.state,
                "path": result.path,
                "bytes": result.bytes,
                "failureKind": result.failure_kind,
                "detail": result.detail,
            }
        )
    )
    if result.ok:
        return 0
    return 4 if result.state == "failed" else 3


def _cmd_prune(args) -> int:
    keep = set()
    for pair in args.keep or []:
        champ, _, skin = pair.partition("/")
        if champ.isdigit() and skin.isdigit():
            keep.add((int(champ), int(skin)))
    before = cache.total_bytes(args.skins_root)
    freed, removed = cache.prune(args.skins_root, int(args.budget_mb) * 1024 * 1024, keep)
    print(
        json.dumps(
            {
                "ok": True,
                "before": before,
                "freed": freed,
                "after": before - freed,
                "removed": [{"champion": p.champion_id, "skin": p.skin_id, "bytes": p.bytes} for p in removed],
                "kept": sorted("/".join(str(x) for x in pair) for pair in keep),
            }
        )
    )
    return 0


def _cmd_verify(args) -> int:
    try:
        with open(args.path, "rb") as handle:
            body = handle.read()
        downloader._verify_package(args.path, body)
    except client.FetchError as exc:
        print(json.dumps({"ok": False, "kind": exc.kind, "detail": exc.detail}))
        return 4
    except OSError as exc:
        print(json.dumps({"ok": False, "kind": "unknown", "detail": str(exc)}))
        return 3
    print(json.dumps({"ok": True, "bytes": len(body)}))
    return 0


def _cmd_names(args) -> int:
    """Report the localised names the window would use, and cache them when asked."""
    cached = names.load(args.user_data, args.patch)
    state = "cached"
    entries = cached
    if not entries and args.fetch:
        fetched = names.fetch()
        if fetched:
            names.save(args.user_data, args.patch, fetched)
            entries, state = fetched, "fetched"
        else:
            state = "unavailable"
    elif not entries:
        state = "empty"
    print(json.dumps({"ok": True, "state": state, "patch": args.patch,
                      "count": len(entries), "sample": dict(list(sorted(entries.items()))[:3])},
                     ensure_ascii=False))
    return 0


def main(argv=None) -> int:
    parser = argparse.ArgumentParser(prog="skinlib")
    sub = parser.add_subparsers(dest="verb", required=True)

    p = sub.add_parser("catalog")
    p.add_argument("--champions", required=True)
    p.add_argument("--root")
    p.add_argument("--refresh", action="store_true")
    p.set_defaults(func=_cmd_catalog)

    p = sub.add_parser("url")
    p.add_argument("--champions", required=True)
    p.add_argument("--root")
    p.add_argument("--champion", required=True)
    p.add_argument("--skin", required=True)
    p.set_defaults(func=_cmd_url)

    p = sub.add_parser("ensure")
    p.add_argument("--champions", required=True)
    p.add_argument("--root")
    p.add_argument("--skins-root", required=True)
    p.add_argument("--champion", required=True)
    p.add_argument("--skin", required=True)
    p.set_defaults(func=_cmd_ensure)

    p = sub.add_parser("prune")
    p.add_argument("--skins-root", required=True)
    p.add_argument("--budget-mb", required=True)
    p.add_argument("--keep", action="append")
    p.set_defaults(func=_cmd_prune)

    p = sub.add_parser("verify")
    p.add_argument("--path", required=True)
    p.set_defaults(func=_cmd_verify)

    p = sub.add_parser("names")
    p.add_argument("--user-data", required=True)
    p.add_argument("--patch")
    p.add_argument("--fetch", action="store_true",
                   help="ask the client when the cache is empty (needs a running client)")
    p.set_defaults(func=_cmd_names)

    args = parser.parse_args(argv)
    try:
        return args.func(args)
    except client.FetchError as exc:
        print(json.dumps({"ok": False, "kind": exc.kind, "detail": exc.detail}))
        return 4


if __name__ == "__main__":
    sys.exit(main())
