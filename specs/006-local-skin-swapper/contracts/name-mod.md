# Contract: Loading-Screen Name Mod

**Owner**: `injection/overlay/name_mod.py` (build) + `RoseCslolWad.StringTable` (read/verify)
**Consumers**: `RoseCslolInjector` (merge), the application shell (user input)

The reference launcher shows the skin's own name on the loading screen — its log reads
`加载页名称: 霸天战士 雷恩加尔 (Global.zh_CN.wad.client)` and its `mkoverlay` writes both
`Global.en_US.wad.client` and `Global.zh_CN.wad.client`. That is the behaviour to match.

---

## C1 — Delivery mechanism (not negotiable)

The name is delivered as **a mod that `mod-tools mkoverlay` merges**, never by authoring a
locale archive ourselves.

Rationale: `Global.<locale>.wad.client` is a game archive. Our own archive writer produces
files the game rejects — measured, not theorised:

```
ALE-18967994 FATAL ERROR - Installation is corrupt. WadFile mount failed.
  WadFile: DATA/FINAL/Champions/LeeSin.wad.client - Problem: Inconsistent
```

`mkoverlay`'s output is accepted because it reproduces a 256-byte header field we cannot rebuild
(research R20/R21). The name therefore rides on the writer that works.

## C2 — Artifact layout

```
%LOCALAPPDATA%\Rose\cslol-bridge\work\namemod\<skin>\
  META\info.json                      {"Author":"Rose","Description":"...","Name":"...","Version":"1"}
  data\menu\en_us\lol.stringtable     the patched string table, same format as the game's
  namemod.json                        our marker: locale, entryKey, text, cacheKey, source stat
```

`META\info.json` is mandatory: without it `mkoverlay` refuses the directory with
`error: Not valid mod!` (measured, research R19).

## C3 — String table (format to confirm in P3)

Measured facts only:

- The table is a single file inside `Global.<locale>.wad.client`: `data\menu\en_us\lol.stringtable`
  (plus `tft.stringtable`, not ours).
- `Global.zh_CN.wad.client` is 4,175,519 B and contains exactly those two files.
- Champion and skin display names live here: `腥红之月 亚托克斯` (offset 15,795,441),
  `亚托克斯` (1,117,637), `阿卡丽` (1,119,108), `卡蜜尔` (5,865,043).
- The champion archive contains no display name (`skin0.bin` carries parameters and SFX event
  names only).

**Open**: the exact key for a skin row (per-skin key vs champion key plus index) is unresolved
(data-model R12). P3 resolves it by diffing the table before and after selecting a known owned
skin in the client, and records the answer here before the feature ships.

## C4 — Cache identity

```
cacheKey = sha256( entryKey \n text \n locale \n globalWadSize : globalWadTicks )
```

A different text, locale, or game patch produces a different directory; the old one is evicted
by the normal byte budget. No stale reuse is possible because every input is in the key.

## C5 — Degradation

| Condition | Behaviour |
|---|---|
| No text supplied | No mod is built; the game's own name shows. Log `name: none requested for {champ}/{skin}` |
| String table unreadable | No mod; log `name: could not read the string table from {archive} ({reason})` |
| Entry key not found | No mod; log `name: the string table has no entry matching {champ}/{skin}, leaving the game's name` |
| Merge produced no locale archive | Name absent, skin still applied; log `name: {locale} archive missing from the merge result` |
| Client not owned / name is server-side | Not attempted: the name we change is the loading-screen text, not the client's owned-skin label |

Every degradation states its reason. A missing name is never silent.

## C6 — Verification (before the marker is written)

1. Read the produced `DATA/FINAL/Localized/Global.<locale>.wad.client` from the merge output.
2. Extract `data/menu/en_us/lol.stringtable` through `RoseCslolWad`.
3. Assert the target entry's value equals the requested text, byte for byte after UTF-8 encode.
4. Only then write `namemod.json` and report `name: wrote {text} into {locale} for {champ}/{skin}`.

If step 3 fails the mod directory is deleted and the build proceeds without the name — a wrong
name is worse than the game's own.

## C7 — Probe assertions (`probe-name-mod.ps1`)

1. Building a name mod for a skin produces the artifact with the three files and a valid
   `META\info.json`.
2. `mkoverlay` accepts it (no `Not valid mod!`) and the merged output contains
   `DATA/FINAL/Localized/Global.<locale>.wad.client`.
3. Reading that archive back yields the requested text for the entry key.
4. Changing the text changes the cache key and rebuilds; unchanged text hits the cache in
   < 50 ms.
5. A skin built with no text produces no `namemod` directory and a `name: none requested` line.
6. An unreadable table produces the stated failure line and no artifact.
