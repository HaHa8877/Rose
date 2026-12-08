# Data Model: Local Skin Swapper

**Feature**: 006-local-skin-swapper | **Date**: 2026-12-07

Entities that cross a process boundary or a run boundary need an explicit identity and a
lifecycle; everything else stays a local variable. Nothing here is persisted unless the field is
listed under "Persisted".

---

## 1. `SkinPackage` — one imported skin

| Field | Type | Persisted | Meaning |
|---|---|---|---|
| `Id` | int | yes | `<championId><skinNum>` as the client sees it (`266033`) |
| `ChampionId` | int | yes | `266` |
| `SkinNum` | int | yes | `33`; `0` means the base skin |
| `DisplayName` | string | yes | What the user typed or what the package declares |
| `SourcePath` | string | yes | Absolute path of the `.fantome`; the file is never modified |
| `SourceSha256` | string | yes | Identity used to detect a replaced package |
| `SourceBytes` | long | yes | Size at import |
| `HasOwnSound` | bool | yes | Whether the package ships SFX banks |
| `ImportedAtUtc` | DateTime | yes | For ordering the library |

**Invariants**: `SourcePath` is read-only from our side; replacing the file at the same path
with different bytes produces a different `SourceSha256` and therefore a different package
identity, which invalidates every derived artifact.

## 2. `PreparedOverlay` — a build result

| Field | Type | Persisted | Meaning |
|---|---|---|---|
| `ChampionId`, `SkinNum` | int | yes (path) | Located at `overlay-cache\<champ>\<skin>` |
| `WadPath` | string | yes | `DATA/FINAL/Champions/<Champ>.wad.client` inside that directory |
| `Entries` | int | yes (marker) | Entry count of the produced archive |
| `Bytes` | long | yes (marker) | Size on disk |
| `GameFingerprint` | string | yes (marker) | Hash of the game's champion archives' `name:size:mtime` |
| `EvalVersion` | int | yes (marker) | Bumped whenever the pairing/patch algorithm changes |
| `PairState` | string | yes (marker) | `ok` / `same` / `untouched` |
| `BuiltAtUtc` | DateTime | yes (marker) | For the byte-budget eviction order |

**Invariants**: a marker with a `GameFingerprint` different from the current one is stale; a
marker with an `EvalVersion` different from the running one is stale; a stale overlay is
deleted, never reused. (Both rules exist because each of them, when missing, produced a
wrong-but-plausible skin.)

## 3. `SuspendWindow` — the pause around a build

Not persisted; lives only in memory and in the log.

| Field | Type | Meaning |
|---|---|---|
| `Pid` | int | The game process that was paused |
| `StartedAtUtc` | DateTime | When `NtSuspendProcess` returned success |
| `DeadlineMs` | int | Hard cap; the window is resumed at the deadline even if the build is unfinished |
| `Reason` | string | `build` (only reason today) |
| `ReleasedAtUtc` | DateTime | When resume succeeded, or `null` if never taken |

**Lifecycle**:

```
idle ──acquire ok──▶ paused ──build done/failed/deadline/exit──▶ resumed ──▶ idle
  │                     │
  └─acquire failed──────┴─▶ idle (build proceeds, log says so)
```

**Invariants**: exactly one window per process at a time; a window is never persisted, so a
launcher crash cannot leave the game paused on the next start; `resumed` is attempted on every
exit path including process shutdown and unhandled exception.

## 4. `NameMod` — the loading-screen text patch

| Field | Type | Persisted | Meaning |
|---|---|---|---|
| `SkinNum` | int | yes (path) | Directory `work\namemod\<skin>` |
| `Locale` | string | yes (marker) | `zh_CN`, `en_US`, … taken from the client |
| `EntryKey` | string | yes (marker) | The string-table key whose value is replaced |
| `Text` | string | yes (marker) | The replacement text, UTF-8 |
| `CacheKey` | string | yes (marker) | `sha256(entryKey + "\n" + text + "\n" + locale + "\n" + globalWadSize + ":" + globalWadTicks)` |
| `Produces` | string | yes (marker) | `DATA/FINAL/Localized/Global.<locale>.wad.client` |

**Invariants**: the mod is only ever consumed by `mod-tools`; we never write the locale archive
ourselves (research R5). A changed `CacheKey` rebuilds; a missing/unreadable string table
degrades to "no name override" with a stated reason, never to a silent no-op.

## 5. `BuildTrace` — what happened, in order

Persisted as one JSON line per build in `injector.log` (not a separate file).

| Field | Type | Meaning |
|---|---|---|
| `ChampionId`, `SkinNum` | int | Subject |
| `Suspended` | bool | Whether the game was paused for this build |
| `Stages` | ordered list of `{name, ms}` | `resolve`, `extract`, `merge`, `mirror`, `suspend-wait` |
| `Bytes` | long | Produced archive size |
| `Outcome` | string | `ok` / `cached` / `untouched` / `failed` |
| `Reason` | string | Required when `Outcome` is not `ok` |

**Invariant**: every non-`ok` outcome carries a reason string that names the subsystem and what
it saw — the constitution forbids empty failure.

## 6. `Readiness` — whether the skin will be in place in time

Computed, not persisted.

| Field | Type | Meaning |
|---|---|---|
| `Needed` | bool | A skin other than the game's own is selected |
| `Prepared` | bool | A valid `PreparedOverlay` exists |
| `CanFinishBeforeLoad` | bool | `Prepared || suspendAvailable` |
| `Warning` | string | Set when `!CanFinishBeforeLoad`; shown before the match starts |

**Invariant**: `Warning` is surfaced to the user before the loading screen, because "it will be
the base skin" is information the player needs while there is still time to act.

## 7. `FootprintReport` — what we take

Computed on demand (`--footprint`).

| Field | Type | Meaning |
|---|---|---|
| `InstallBytes` | long | Sum of the install directory, excluding user data |
| `WorkingSetBytes` | long | `overlay-cache` + `live` + `work` |
| `LibraryBytes` | long | Imported packages |
| `BudgetBytes` | long | Configured cap for the working set (default 800 MB) |
| `OverBudget` | bool | Whether eviction ran and still exceeded |

**Invariant**: `WorkingSetBytes` reflects the byte budget, not an entry count, because a LeeSin
overlay (182 MB) and a Yuumi overlay (~20 MB) cannot share a count-based policy.

---

## Cross-entity rules

1. **Everything derived is invalidated by its inputs.** `PreparedOverlay` by game fingerprint +
   eval version + package sha; `NameMod` by text + locale + game locale-archive stat.
2. **Nothing derived is trusted without a read-back.** A produced archive is opened and its
   entry count / a known entry's bytes are checked before the marker is written.
3. **No entity stores a path into the game directory.** Paths under the game install are
   computed at use time from the configured game root and re-validated against reparse points
   before any write (research R11).
