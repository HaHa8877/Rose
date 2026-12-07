# Feature Specification: Fast Skin Swap for Every Champion

**Feature Branch**: `005-fast-skin-swap`

**Created**: 2026-12-06

**Status**: Draft

**Input**: User description: "我需要的是全英雄换肤快，并且本地不留特别大的缓存，我希望可以做到像 aatrox 一样的速度和内存量，同时做到体验好（皮肤、声效、台词、加载画面的名称，加载画面某些英雄的框）"

## Problem Evidence *(measured on the current build)*

| Observation | Measured |
|---|---|
| Injections recorded | 161 |
| Slow injections (> 1 s) | 38 (24%) |
| Worst single injection | 36,232 ms |
| First pick of a new skin (Camille 164011) | 14,871 ms |
| Repeat pick of a cached skin | 0–7 ms |
| Best-case first build (Aatrox 266033) | 1,362–1,555 ms |
| Champion wad unpack on first touch | 11–13 s |
| Skin package unpack on first touch | 8–13 s |
| Overlay cache after prefetching 14 skins | 17 entries / 2,169 MB |
| `%LOCALAPPDATA%\Rose` total | 7.61 GB |
| Skins with working voice lines | **0** |
| Loading screen art / border rewritten by us | **0** |

Three gaps, each with a different cause:

**Speed.** Today the build unpacks a whole champion wad (up to 125 MB, thousands of files) in order to replace a handful of entries, then unpacks the skin package, then merges everything into a patch wad. Only 14 skins are prefetched, so any other pick pays the full cost and usually loses the race against the game starting. A single skin needs roughly 5 files replaced (model, skeleton, skin parameters, sound, voice) while thousands are copied and re-packed.

**Cache size.** Two costs dominate: overlays keep map wads that no skin touches (up to 3.9 GB per build before being deleted), and every prefetched skin keeps its own full copy of the champion's patched wad. Aatrox 266033 shows the floor — 107 MB for a complete overlay — and that is the target posture for all champions.

**Experience.** Only the model and sound bank are ever replaced:

| Element | Handled today | Where it lives |
|---|---|---|
| Champion model / textures | yes | `assets/characters/<champ>/skins/<skin>/` |
| Skill sound effects | yes (paired with its events bank) | `assets/sounds/wwise2016/sfx/...` |
| Voice lines | **no** — no code path touches `_VO_` or `.wpk` | separate language wad, `assets/sounds/wwise2016/vo/<locale>/...` |
| Loading screen art | **no** | `assets/characters/<champ>/skins/<skin>/<champ>loadscreen_<NN>.tex` (86,252 B each) |
| Loading screen border (`_le`) | **no** | same folder, `<champ>loadscreen_<NN>_le.tex` |
| Loading screen display name | **no** — follows the client's skin id | `data/menu/<locale>/lol.stringtable` (contains e.g. `腥红之月 亚托克斯`) |

Voice audio is not in the champion wad at all: `wad-extract Aatrox.zh_CN.wad.client` yields `aatrox_base_vo_audio.bnk` (48 B, an empty index), `aatrox_base_vo_audio.wpk` (17,870,810 B, the real audio) and `aatrox_base_vo_events.bnk` (27,807 B). The skin package already declares exactly which three files to move (`META/rose_sounds.json` → `copies`, `localized: true`), and the game ships both `Aatrox.en_US.wad.client` (101 MB) and `Aatrox.zh_CN.wad.client` (125 MB) next to the 115 MB main wad.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Any champion, any skin, first pick, no wait (Priority: P1)

A player picks any skin of any champion — one they have never used, on a champion they have never played — and the match starts with that skin applied.

**Why this priority**: The current design only covers the 13 skins in the player's history. Every other pick costs 11–36 s, which is longer than the window before the game starts, so the skin silently fails. "Fast for the skins I happened to use before" is not the feature the player asked for.

**Independent Test**: For ten champions never touched before, pick a skin each time from a cold cache and measure the time from pick to overlay ready.

**Acceptance Scenarios**:

1. **Given** a champion and skin with nothing cached, **When** the player picks it, **Then** the overlay is ready within 2 s and the injection lands.
2. **Given** the same champion but a different skin, **When** the player picks it, **Then** the build reuses the champion work already done and takes no longer than 1 s.
3. **Given** a skin used earlier in the session, **When** it is picked again, **Then** it is applied within 50 ms.
4. **Given** a pick that arrives after the game has started reading, **When** the build finishes, **Then** the player is told this match runs the default skin.

---

### User Story 2 - The disk stays small (Priority: P1)

Whatever the player picks, the local cache stays within a fixed budget and does not grow with the number of champions played.

**Why this priority**: The player explicitly asked for "本地不留特别大的缓存" and named Aatrox's footprint as the reference. The current 2.1 GB of overlays plus a 7.6 GB data directory is the thing they object to. A fast build that costs 3 GB is not a solution.

**Independent Test**: Play ten different champions and skins, then measure the cache directory and the largest single overlay.

**Acceptance Scenarios**:

1. **Given** any build, **When** it completes, **Then** the overlay for one skin is no larger than 150 MB.
2. **Given** more skins than the cache budget allows, **When** a new one is built, **Then** the least recently used overlay is evicted and total cache stays under 500 MB.
3. **Given** a skin package that overrides no map, **When** its overlay is built, **Then** no map data is retained.
4. **Given** a champion wad unpacked for one skin, **When** another skin of that champion is built, **Then** the unpacked data is not duplicated per skin.

---

### User Story 3 - The skin speaks with its own voice (Priority: P1)

A player picks a skin and hears that skin's voice lines, in the client's language, instead of the base champion's.

**Why this priority**: The user states voice lines are "根本没有匹配". A skin that keeps the base voice reads as broken, and this is the one part of the sound work that was never implemented at all.

**Independent Test**: For skins whose packages declare voice copies, confirm the overlay's language wad holds that skin's voice index, event bank and audio package, then listen in a match.

**Acceptance Scenarios**:

1. **Given** a skin declares voice copies, **When** the overlay is built, **Then** the base voice slot holds that skin's voice files.
2. **Given** the client runs in Chinese, **When** the overlay is built, **Then** the Chinese language wad carries the replacement, and only that one.
3. **Given** a skin declares no voice copies, **When** the overlay is built, **Then** the base voice is left byte-identical and nothing is written.
4. **Given** the voice index and event bank disagree about media ids, **When** the pair is classified, **Then** the whole voice replacement is dropped rather than applied partially.

---

### User Story 4 - The loading screen shows the skin (Priority: P2)

The loading screen shows the picked skin's splash art and, for skins that have one, its border.

**Why this priority**: The player named it explicitly ("加载画面的名称，加载画面某些英雄的框"). It is visible to every player in the match for the whole loading phase, so a wrong splash makes the swap look unfinished even when the model is correct.

**Independent Test**: Build a skin that ships its own splash, then compare the overlay's base-slot splash against the skin's own file byte for byte, and confirm the border file for skins that have one.

**Acceptance Scenarios**:

1. **Given** a skin ships its own loading screen art, **When** the overlay is built, **Then** the base slot holds that skin's art.
2. **Given** a skin ships a border variant, **When** the overlay is built, **Then** the border is placed as well.
3. **Given** a skin ships no loading screen art, **When** the overlay is built, **Then** the base art is untouched and no art file is written.
4. **Given** the supplied art is not a valid texture of the expected size, **When** the build verifies it, **Then** the art replacement is dropped and the skin still applies.

---

### User Story 5 - The loading screen name matches when it can (Priority: P2)

When the client knows the picked skin, the loading screen shows that skin's name; when it cannot, the player is told which part of the mismatch is expected.

**Why this priority**: The display name is read from the client's skin id, not from the model files. For a skin the account does not own, the client cannot be told to display it, so the name stays the base champion's. Leaving that unexplained is what makes the player think the whole swap failed.

**Independent Test**: Apply a skin the account owns and confirm the name; apply a mod skin the account does not own and confirm the app states that the name will stay the base one.

**Acceptance Scenarios**:

1. **Given** the account owns the picked skin, **When** the match loads, **Then** the loading screen shows that skin's own name.
2. **Given** the account does not own the picked skin, **When** the skin is applied, **Then** the app states once, before the match, that the model, effects, voice and splash are swapped while the name stays the base champion's.

---

### Edge Cases

- A skin package whose champion wad is missing from the game (region or version mismatch).
- Two skins of one champion across consecutive matches — the second must not re-unpack the champion.
- A language wad present for one locale only (some champions ship `en_US` without `zh_CN`).
- A voice package (15–27 MB) larger than the champion's model files.
- Fewer than 2 GB free on disk — the build must fail with a clear message rather than leave a partial overlay.
- A skin that changes only skin parameters (`skinNN.bin`) and nothing else.
- Loading screen art whose texture dimensions differ from the base file.
- A cache entry whose underlying game wad changed under a patch.

## Requirements *(mandatory)*

### Functional Requirements

**Speed**

- **FR-001**: A build for a previously unseen skin MUST be ready within 2 s of the pick reaching the injector, measured on the reference machine.
- **FR-002**: A build MUST read only the entries it needs from a champion wad; it MUST NOT require unpacking the whole wad.
- **FR-003**: A build for a second skin of the same champion MUST reuse the work of the first, and MUST complete within 1 s.
- **FR-004**: A repeat pick of an already built skin MUST resolve within 50 ms.

**Cache**

- **FR-005**: A single skin's overlay MUST NOT exceed 150 MB.
- **FR-006**: Total overlay cache MUST NOT exceed 500 MB, evicting least-recently-used entries to stay inside it.
- **FR-007**: Map data MUST NOT be retained unless the skin package itself overrides a map.
- **FR-008**: Unpacked champion data MUST NOT be duplicated per skin; the per-champion footprint MUST be bounded and stated.

**Experience**

- **FR-009**: The system MUST apply the sound replacement and the events bank that addresses it as one pair, as it does today.
- **FR-010**: The system MUST apply the three voice files a skin declares (index, event bank, audio package) together or not at all.
- **FR-011**: Voice replacements MUST go into the language wad matching the client's language, leaving other languages untouched.
- **FR-012**: The system MUST verify every replacement by re-reading the produced wad and confirming its media ids, dropping only the failing part.
- **FR-013**: The system MUST replace the loading screen art and, when supplied, the border variant, into the base slot.
- **FR-014**: When the account does not own the picked skin, the system MUST state that the display name will remain the base champion's, before the match starts.
- **FR-015**: When a build finishes after the game began reading its data, the system MUST report that this match runs the default skin.

### Key Entities

- **Skin Package**: the downloaded archive for one skin; declares wad overrides and the file copies it needs (sound, voice, art).
- **Champion Data**: the per-champion files — main wad plus one wad per installed language.
- **Overlay**: the directory the game is redirected into; holds only what differs from the base game.
- **Build Record**: which champion, which skin, what was replaced, and the game data state it was built against.
- **Replacement Slot**: a named position inside a wad (base sound, base voice, base splash, base border) that an overlay may occupy.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: First pick of a never-used skin completes within 2,000 ms at the 95th percentile across ten champions; the current worst case is 36,232 ms.
- **SC-002**: A second skin of the same champion completes within 1,000 ms.
- **SC-003**: A repeat pick completes within 50 ms.
- **SC-004**: Over the last 200 injections, injections slower than 1,000 ms drop from 24% to under 1%.
- **SC-005**: A single skin's overlay is at most 150 MB (Aatrox 266033 measures 107 MB today and is the reference).
- **SC-006**: Total overlay cache stays at or below 500 MB after playing ten champions, against 2,169 MB today.
- **SC-007**: In a sample of 20 skins declaring voice copies, 20 of 20 keep that skin's voice in the base slot.
- **SC-008**: In a sample of 10 skins shipping loading screen art, 10 of 10 show that art in the base slot.
- **SC-009**: A skin declaring no voice or art leaves those slots byte-identical — 0 files written.
- **SC-010**: Zero injections end in a silent miss: every pick either applies or produces an explicit notice.

## Assumptions

- The reference machine stays the one used for these measurements (SSD; game at `D:\wegameapps\英雄联盟\Game`).
- The game's wad container format is stable within a patch cycle; a change is handled by failing the build, not by guessing.
- Language wads are named `<Champion>.<locale>.wad.client` beside the champion wad, as observed.
- A skin package's declared copies are trustworthy for *which* files to move; the result is still verified rather than trusted.
- The loading screen display name follows the client's skin id, so it can only match for skins the account owns.
- Voice and splash assets are large (16 MB voice, 86 KB per splash) but small relative to a champion wad, so including them does not threaten the 150 MB budget.
