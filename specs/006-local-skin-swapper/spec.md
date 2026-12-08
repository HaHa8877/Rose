# Feature Specification: Local Skin Swapper

**Feature Branch**: `006-local-skin-swapper`

**Created**: 2026-12-07

**Status**: Draft

**Input**: User description: "做一款和aatrox一样的软件，但是换肤在本地运行。你可以查看aatrox的代码和方式去构建"

## Context and Problem Evidence

This project has spent two days making skin swapping fast and correct, and it is still
slower than a third-party launcher the user runs side by side on the same machine. That
launcher was measured directly, and the difference is mechanism, not skill.

**Measured, same machine, same game version (2026-12-07).**

| Observation | Third-party launcher | This project today |
|---|---|---|
| Overlay build for one skin | **2 s** (their own log: `21:36:10` begin → `21:36:12` finished) | 8–16 s cold, 0 ms warm |
| What the build writes | `Global.en_US`, `Global.zh_CN`, one champion wad — **no maps** | champion wad + `Map11` 2,071 MB + `Map12` 1,320 MB, deleted afterwards |
| When the build starts | champion select, ~60 s before the game reads anything | after the game asks for a skin, ~13 s window |
| What the game does during the build | **frozen** (their binary imports `NtSuspendProcess`, `NtResumeProcess`; log: `[monitor] game suspension monitor started` … `Game resumed`) | keeps running, races the build |
| Loading screen name | written into `Global.<locale>` and shown correctly | not implemented |
| Skin packages | downloaded from a Gitee repository by id (`{skinId}.zip`) | imported from local `.fantome` files |
| Account / authorisation | requires a key, validated against a remote API (third-party server, plaintext token in a config file) | none |

Two conclusions drive this feature:

1. **The speed the user is comparing against does not come from a faster algorithm.** It
   comes from freezing the game while the build runs. A 2-second build and a 16-second
   build feel identical to a player when the game is not allowed to read the old files
   during either.
2. **Everything that makes the third-party launcher work is mechanism we can reproduce
   locally**, except its dependence on an author's server. That dependence is the part
   the user explicitly does not want: this launcher MUST work with no account, no remote
   catalogue, no licence check, and no traffic other than the game's own.

The user's request is therefore a product, not a patch: a standalone local skin launcher
with the third-party launcher's behaviour, and none of its network dependencies.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Skin is live the moment the game loads (Priority: P1)

A player opens the launcher, it sits in the tray. They queue, hover a champion in
champion select, and pick a skin. When the loading screen appears the skin is already
theirs: model, textures, ability effects, and ability sounds. If the build is not finished
the moment the game would read its files, the game waits for the build instead of showing
the wrong skin.

**Why this priority**: this is the whole point. Every previous round of this project failed
here — the skin existed, was correct, and arrived 2 seconds too late. A slow launcher that
works is worth more than a fast one that sometimes shows the default skin, but a launcher
that is reliably instant is the product.

**Independent Test**: pick a skin the launcher has never built for, enter a real match, and
confirm the applied skin appears in the loading screen and in game; measure the delay between
skin selection and the game becoming ready.

**Acceptance Scenarios**:

1. **Given** a warm launcher and a skin already built once, **When** the player selects that
   skin in champion select, **Then** the game enters the match with that skin applied and the
   player perceives no delay beyond normal loading.
2. **Given** a skin never built before, **When** the player selects it, **Then** the game
   either enters the match with the skin applied, or — if the build cannot finish in time —
   the player is told before the match starts that this skin will not be applied, and the
   match proceeds with the default skin rather than a corrupted one.
3. **Given** the game is already running when the player selects a skin, **When** the launcher
   needs to build, **Then** the game is paused for the duration of the build and resumes with
   the skin applied, and the pause is bounded and reported.
4. **Given** the player changes champion or skin repeatedly during champion select, **When**
   each new selection arrives, **Then** only the final selection is built, and no earlier
   build blocks the last one.

---

### User Story 2 - Everything is local, and stays local (Priority: P1)

A player installs the launcher and adds skin packages they already have on disk. The
launcher organises them by champion, shows what is installed, and never contacts a server
to decide whether the player may use them. It keeps working with the network unplugged.

**Why this priority**: the user's explicit condition. It is also the difference between a
tool that keeps working and a tool that dies when its author's server does — the launcher
this feature replaces already returned `502` from its own authorisation endpoint during
this investigation.

**Independent Test**: disconnect the network, start the launcher, import a local skin
package, apply it in a match, and confirm it works; monitor outbound connections and confirm
there is no traffic to any host other than the game's own.

**Acceptance Scenarios**:

1. **Given** no network connection, **When** the launcher starts, **Then** it becomes fully
   usable and reports its state without any network attempt.
2. **Given** a skin package file on disk, **When** the player imports it, **Then** it appears
   under its champion with its name and is selectable, and its files are not modified.
3. **Given** an installed skin, **When** the player applies it, **Then** nothing is uploaded,
   and no identifier, key, or usage record leaves the machine.
4. **Given** a package that is corrupt, for another game version, or for a champion it does
   not match, **When** the player imports it, **Then** it is rejected with a specific reason
   and nothing is written into the launcher's usable set.

---

### User Story 3 - Sound and voice follow the skin (Priority: P1)

When a skin replaces a champion's look, its ability sounds and its voice lines come with it.
A skin whose sounds cannot be paired correctly is not applied half-way: the player gets
either the complete skin or the game's own sound, never a silent champion.

**Why this priority**: a skin with no ability sound is unusable in a real match, and this
project has already shipped exactly that failure twice. Voice lines are the part players
notice immediately.

**Independent Test**: apply a skin that ships both effects and voice, use every ability and
trigger a taunt, and confirm each sound is the skin's; then apply a skin that ships no
sound at all and confirm the champion still sounds normal.

**Acceptance Scenarios**:

1. **Given** a skin whose sound bank addresses its own effects, **When** it is applied,
   **Then** every ability plays that skin's sound.
2. **Given** a skin that ships a rewritten event bank pointing at another skin's audio,
   **When** it is applied, **Then** the launcher finds that audio and pairs them, and the
   result is verified before the match rather than assumed.
3. **Given** a skin with no sound of its own, **When** it is applied, **Then** the game's
   original sound is left untouched and the player is not left with a silent champion.
4. **Given** a skin whose voice files are present, **When** it is applied, **Then** the
   champion's voice lines are the skin's, in the client's own language.

---

### User Story 4 - The loading screen belongs to the skin (Priority: P2)

The loading screen shows the skin's splash art, the skin's border if it has one, and the
name the player expects — either the package's own name or a name the player typed.

**Why this priority**: it is the first thing eight other players see, and it is the most
visible sign that a skin was applied correctly. It matters less than playing correctly.

**Independent Test**: apply a skin with splash art and a custom name, enter a match, and
confirm the loading screen shows that art and that name to the player.

**Acceptance Scenarios**:

1. **Given** a skin that ships splash art, **When** it is applied, **Then** the loading
   screen shows that art.
2. **Given** a skin that ships a bordered splash variant, **When** it is applied, **Then**
   the bordered variant is used.
3. **Given** the player typed a display name for the skin, **When** it is applied, **Then**
   the loading screen shows that text; **Given** no name was typed, **Then** the package's
   own name is used.

---

### User Story 5 - The player can see and undo everything (Priority: P2)

One window shows whether the launcher's helper is running, whether the game is detected,
which skin is currently prepared, and what went wrong if something did not. One button
stops all injection and restores the game; another removes every trace of the launcher.

**Why this priority**: this launcher runs elevated next to an anti-cheat. A player who
cannot tell what it is doing, or cannot stop it, will not keep it installed.

**Independent Test**: break a prerequisite on purpose (close the game client, remove a
package) and confirm the window explains it; then use the stop and uninstall actions and
confirm the game and the machine are as they were.

**Acceptance Scenarios**:

1. **Given** the launcher is running, **When** the player looks at the window, **Then** each
   subsystem shows a definite state with the reason when it is not ready.
2. **Given** something failed, **When** the player opens the window, **Then** the most recent
   failure is shown in plain language with the action that failed.
3. **Given** the player stops the launcher, **When** they next start the game, **Then** the
   game runs with no skin and no leftover files, and nothing about the launcher remains in
   the game's own files.
4. **Given** the player uninstalls, **When** uninstall completes, **Then** caches, prepared
   overlays, and helper processes are gone, and the game directory is byte-identical to
   before first use.

---

### Edge Cases

- The player selects a skin in the last second of champion select, after the game has already
  begun reading its files.
- The game is frozen for a build and the build fails; the game must still be resumed, and the
  failure reported, with no half-written file left where the game can read it.
- The game is patched between launcher start and match start, invalidating prepared data.
- The player's disk is nearly full while a build needs gigabytes of temporary space.
- The game directory is on a different volume from the launcher's cache.
- The skin package targets a champion the player does not own, or an older game version.
- The anti-cheat or an antivirus blocks the helper library.
- Two instances of the launcher are started.
- The game is not running at all, or the player is not queued.
- A skin is uninstalled while it is the currently prepared one.

## Requirements *(mandatory)*

### Functional Requirements

**Applying a skin**

- **FR-001**: The launcher MUST be able to apply any skin in its local library to the
  champion it belongs to, in a live match, without modifying any file inside the game
  directory.
- **FR-002**: The launcher MUST have the skin ready before the game reads champion data, or
  MUST NOT let the game read the unprepared state: if a build is still running when the game
  would read, the game MUST be paused until the build finishes or is abandoned.
- **FR-003**: A pause under FR-002 MUST be bounded, MUST be reported in the window, and MUST
  always be released — including when the build fails, the launcher is closed, or the game
  exits.
- **FR-004**: A build for one skin MUST NOT be attempted more than once for the same inputs;
  a second match with the same skin MUST apply with no build.
- **FR-005**: The launcher MUST detect that the game has changed (patched or repaired) and
  MUST discard prepared data that depended on the previous game state.
- **FR-006**: If the launcher cannot apply the selected skin in time, it MUST tell the player
  before the match visibly starts, and the match MUST proceed with the game's own skin.

**Local library**

- **FR-007**: The launcher MUST import skin packages from local files, MUST identify the
  champion and skin each package targets, and MUST list them by champion.
- **FR-008**: The launcher MUST NOT require an account, a key, or any remote service to
  import, list, or apply a skin, and MUST remain fully usable with no network connection.
- **FR-009**: Imported package files MUST be left byte-identical; derived data MUST live
  outside the package.
- **FR-010**: The launcher MUST reject a package it cannot validate, with a reason naming
  what failed, and MUST NOT add it to the usable library.

**Sound, voice, loading screen**

- **FR-011**: When applying a skin, the launcher MUST replace the champion's ability audio
  and the events that address it as a matched pair, and MUST verify the pair before the
  match is allowed to use it.
- **FR-012**: When a skin provides voice files, the launcher MUST apply the voice set in the
  client's own language, and MUST apply all of a set or none of it.
- **FR-013**: When a skin provides no sound of its own, the launcher MUST leave the game's
  original sound untouched and MUST report that the skin has no sound rather than applying
  silence.
- **FR-014**: When a skin provides loading-screen art, the launcher MUST apply it, including
  the bordered variant when the package has one.
- **FR-015**: The launcher MUST apply a player-supplied display name for a skin on the
  loading screen, falling back to the package's own name.

**Footprint and safety**

- **FR-016**: The launcher MUST keep its total on-disk footprint bounded, MUST evict prepared
  data by recency, and MUST NOT require the player to clear it manually.
- **FR-017**: The launcher MUST NOT write to the game directory, MUST NOT alter system proxy
  settings, and MUST NOT leave anything behind after uninstall except the player's own
  package files.
- **FR-018**: The launcher MUST show the state of each subsystem and the most recent failure
  in plain language, and MUST provide a single action that stops all injection and restores
  default behaviour.
- **FR-019**: Every failure the player can encounter MUST name the subsystem and the action
  that failed; no failure may present as "not working" with no explanation.

### Key Entities

- **Skin Package**: a local file the player supplies; carries a champion identity, a display
  name, replacement art and models, and optionally sound and voice; never modified.
- **Library Entry**: the launcher's record of one package — which champion, which skin id it
  claims, whether it is usable, and why not if it is not.
- **Prepared Skin**: the derived, ready-to-inject data for one skin, valid only for a specific
  game state; can be discarded and rebuilt at any time.
- **Game State**: the identity of the installed game (version, file sizes and timestamps);
  changing it invalidates every Prepared Skin.
- **Subsystem Status**: the observable state of each moving part — helper process, game
  detection, library, prepared set — with a reason when not ready.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: In 20 consecutive matches with a previously unused skin, the skin is applied
  in at least 19, and in the remaining one the player is told before the match that it will
  not be applied. Zero matches show the wrong skin without telling the player.
- **SC-002**: A skin used for the second time in a session adds no perceptible delay to the
  player's entry into the match.
- **SC-003**: A skin that ships sound never produces a champion with missing ability sound:
  20 out of 20 ability uses carry the skin's audio.
- **SC-004**: With the network disconnected, a player can start the launcher, import a local
  package, and apply it — 100% of the flow works offline.
- **SC-005**: No outbound connection to any host other than the game's own is observed during
  a full session (start, import, apply, match, exit).
- **SC-006**: Total on-disk footprint stays under 1 GB after 50 distinct skins have been used,
  with no manual cleanup.
- **SC-007**: After uninstall, the game directory is byte-identical to its state before first
  use, and no launcher file remains outside the player's package folder.
- **SC-008**: Every failure a tester can provoke during a session is explained in the window
  within one refresh; no failure presents as silence.

## Assumptions

- The launcher is a Windows desktop application for one game, targeting the same operating
  environment this project already supports.
- The existing injection engine, archive reader, and sound pairing work in this repository
  are reused rather than rewritten; this feature is a new front end and a new local library,
  not a second engine.
- Skin packages are the format this project already imports; packages from other launchers
  are out of scope unless they happen to match.
- The game's own anti-cheat tolerates file redirection of the kind already in use; this
  feature does not add any new category of process manipulation beyond pausing and resuming
  the game while preparing data.
- The player owns the champions they apply skins to; the launcher does not grant ownership
  and does not bypass the game's own entitlements.
- "Local" means the launcher performs no network access of its own; the game's own traffic is
  unaffected and out of scope.
