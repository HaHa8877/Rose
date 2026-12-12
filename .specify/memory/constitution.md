<!--
Sync Impact Report
==================
Version change: TEMPLATE (unratified) → 1.0.0
Modified principles: none (initial ratification; five unused template slots replaced)
Added sections:
  - Core Principles I–V
  - Additional Constraints (Runtime and Toolchain Envelope)
  - Development Workflow (Probes, Records, Release)
  - Governance
Removed sections: none
Deferred TODOs: none

--- Amendment 1.1.0 (2026-12-12, feature 008) ---
Version change: 1.0.0 → 1.1.0 (MINOR: rule materially expanded)
Modified principles: IV. Bounded, Explicit Dependencies — added exception IV-a
Rationale: adopting Alban's WadAlign injector (feature 008) requires writing the game's
own WAD files, which IV previously forbade outright. The prohibition was written in 005
after a self-built WAD was rejected with `Problem: Inconsistent`; WadAlign passes that
check by never changing the table of contents, so the ban is narrowed rather than lifted.
Evidence: spike 2026-12-10, `build_patch` on 266033 → 866,775 B patch, 5 WADs / 6 slots,
1,269 ms cold, and no write performed during the spike.
---
-->

# Rose Constitution

## Core Principles

### I. Observable Failure (NON-NEGOTIABLE)

Every failure MUST state what failed, on what input, and why. A code path that cannot
succeed MUST NOT return a silent empty value.

- No `catch { return null; }`, no `catch { }`, no swallowed `Task`/thread exceptions. A
  handler either rethrows, or logs the exception type, message, and the operation that
  failed, then returns an explicit "not available" signal to its caller.
- Any fallback from a fast path to a slow path MUST log that it happened, with the
  reason. Silent fallback is the single most expensive defect class in this project: a
  two-second performance regression has already been mistaken for "this skin is just
  slow" because the fast path failed quietly.
- Long-running phases MUST be timed and the timings split by stage, so that a regression
  can be attributed to a stage instead of to "the build".
- Log lines that other tools, probes, or users depend on are a contract. Removing or
  rewording such a line is a breaking change and MUST be treated as one.

Rationale: this program drives three opaque external binaries, a game that validates its
own files, and an elevated injector. When something fails, the log is the only evidence
available after the fact.

### II. Verify Artifacts, Not Intentions (NON-NEGOTIABLE)

A step counts as done only when its output has been read back and checked. Exit codes
and log lines alone are not evidence.

- Builders MUST re-read what they wrote: parse the produced archive, decode the target
  entry, and confirm the payload matches the source byte-for-byte or by digest.
- Test probes MUST assert on artifacts (`entry exists`, `size equals`, `hash matches`,
  `state field equals`) rather than on the fact that a command was invoked.
- When an external tool reports success, its exit code, the presence of every expected
  artifact, and each artifact's nonzero size MUST all be checked before the result is
  trusted. A full disk has already produced a zero-byte artifact alongside exit code 0
  and a plausible-looking log, and that artifact then crashed the game.
- A verification that is skipped MUST be reported as skipped. A skipped verification
  MUST NOT be counted as a pass.

Rationale: the only two production incidents in this project both looked successful at
the command level and were destructive at the artifact level.

### III. Versioned State

Every persistent artifact the program reads back — overlay markers, build metadata,
derived caches, scan directories, fingerprints — MUST carry a version, and a change to
the algorithm that produces it MUST change that version.

- A cache entry written by an older version MUST be treated as absent, never as
  trusted-but-stale. Text that cannot be version-checked MUST be rejected wholesale.
- Cache keys MUST include every input that can change the result (source length, source
  modification time, target modification time). A key built from a subset of the inputs
  will collide, and the collision will present as an intermittent wrong answer rather
  than as an error.
- Caches MAY be dropped freely. Correctness MUST NOT depend on a cache being warm.

Rationale: the pairing algorithm changed three times in one week. Each time, stale
markers described the previous algorithm's conclusion in the current algorithm's words,
which is indistinguishable from a correct result.

### IV. Bounded, Explicit Dependencies

The program runs on a player's machine, elevated, next to an anti-cheat. Every
dependency, privilege, and write location MUST be deliberate and documented.

- No new runtime dependency without a recorded justification: its origin, its version,
  its own dependencies, and the size it adds to the installer. Native libraries MUST be
  bound by absolute path so that a same-named library elsewhere on the system cannot be
  loaded instead.
- Nothing outside the install directory and the user's own data directory may be written
  without an explicit, logged decision. Writes into the game directory are NOT permitted:
  the game validates its own files and repairs or refuses them. **(Narrowed by IV-a.)**
- Free space MUST be checked before a step that can allocate gigabytes, and the check
  MUST fail the step with a message rather than let the tool fail mid-write.
- Elevated-only capability MUST be isolated behind a documented boundary. A read-only
  diagnostic command MUST NOT require elevation and MUST NOT mutate state.
- Any path that a symbolic link, junction, or hard link can redirect MUST be resolved to
  its real target before it is used for a destructive or size-sensitive operation.

#### IV-a. Sole exception: checksum-preserving WAD patches (amended 2026-12-12)

Writing the game's own WAD files is permitted **only** through the vendored WadAlign
patcher (`injection/wadalign/`), and only while all of the following hold:

- **The table of contents is byte-identical.** The patch fills existing slots; compressed
  size, uncompressed size and the per-slot XXH3_64 stay equal to the original, with the
  32 freed bytes carried in a zstd skippable frame. A patch that would change any slot's
  size or checksum MUST be abandoned, not forced.
- **Original bytes are durable before the first write.** `originals.pack` and the applied
  record are flushed to disk first; a run that cannot persist them MUST NOT write.
- **Every patch is reversible.** Restore runs on game exit, on Rose startup
  (`recover_at_startup`), and on demand; hosts are written first and restored last so the
  game never sees a pointer into a missing file.
- **A changed TOC means "do not touch".** If a WAD's TOC differs from the one the patch
  was built against (game update, repair, another tool), that WAD is skipped and reported,
  never guessed at.
- **Every write is logged with its target, slot count and byte count**, and every refusal
  is logged with its reason. A silent skip is a violation of Principle I.
- **The exception does not extend to our own code.** No new write path into the game
  directory may be added outside this patcher; new features must go through it or not at
  all.

Rationale: this is the only mechanism found that survives the game's own validation while
still being undoable. It is narrower than "we may write game files" and wider than
"nothing may ever be written", and it is the difference between a 867 KB patch and a
313 MB overlay per skin.

Rationale: a junction-based staging directory silently resolved to the live game folder,
and a nearly-full system disk turned a 3.4 GB write into a corrupt artifact. Both were
one line away from damaging the user's installation.

### V. Reversible by Default

Every change MUST be undoable without guesswork, and every irreversible-looking decision
MUST have an off switch.

- File edits are preceded by a timestamped backup, and the rollback command is stated
  where the change is made.
- A risky behaviour that cannot yet be proven correct ships behind a constant or flag
  that disables it, with a comment naming the evidence that would justify enabling it.
- Configuration read from the environment MUST tolerate the encodings that actually
  occur (legacy code page, BOM, trailing newline) and MUST round-trip without silently
  rewriting unrelated keys.
- Deleting user data is never a repair step. A corrupted derivative is deleted; a source
  the user supplied is not.

Rationale: the fastest recovery in this project has always been "flip the constant and
rebuild", and it only worked because the constant existed.

## Additional Constraints (Runtime and Toolchain Envelope)

- **Language floor**: the C# injector compiles with the in-box .NET Framework compiler
  and MUST stay within C# 5 as that compiler accepts it. No `out var`, no `out _`, no
  interpolation, no expression-bodied members, no `?.` on the left of an assignment.
- **No package manager**: the injector takes no NuGet dependency. Everything it needs is
  either in the base class library, in the tool directory, or in `runtime/`.
- **External tools are opaque**: `mod-tools.exe`, `wad-extract.exe`, and `wad-make.exe`
  have no usable documentation, no stable CLI for the options this project needs, and at
  least one undocumented failure mode. Their behaviour MUST be established by experiment,
  recorded, and never assumed.
- **Installer parity**: anything the program needs at run time MUST be produced by the
  installer, not by a developer's machine. A build that works only because a file happens
  to exist locally is not a build.
- **Two runtimes, two styles**: the Python application uses a normal exception-based
  style; the C# injector uses explicit return values plus an out-parameter for detail.
  Matching the surrounding file takes precedence over matching a personal preference.

## Development Workflow (Probes, Records, Release)

- **Probe gate**: `tests/bugs/run-all.ps1` is the only accepted definition of "green".
  A change that touches the injector, the overlay pipeline, the sound pipeline, or the
  cache layout MUST leave every probe passing. Adding a probe is the preferred way to
  close a bug.
- **Probes must be honest about the environment**: a probe that needs a privilege, an
  idle game, or free disk MUST skip with a stated reason when that condition is absent.
  A probe that fails because it cannot run is worse than no probe.
- **Every non-obvious decision gets a record.** A behaviour discovered by experiment, a
  format reverse-engineered by hand, and a rejected alternative all belong in the feature's
  `research.md` under a numbered entry, with the measurement that supports it. A record
  that says only "it works now" is not a record.
- **A negative result is a result.** An experiment that failed MUST be recorded with the
  observation that invalidated it — especially when the failure looked like a success
  (an early exit, an empty directory, a zero-byte artifact).
- **Commits are scoped and described by effect**: one concern per commit, imperative
  subject line, body stating what was observed and what changed as a result.
- **Release is a build, not a copy**: packaging runs from a clean tool directory, the
  produced artifact is installed into a scratch location, exercised, uninstalled, and
  only then published.

## Governance

- This constitution outranks local habit, convenience, and any single feature plan. Code
  review, probe results, and release checks all verify compliance with it.
- Amendments require: a written rationale, the affected principle named explicitly, an
  entry in the Sync Impact Report, and a version bump under the policy below.
- Versioning is semantic over governance: **MAJOR** for a removed or redefined principle,
  **MINOR** for a new principle or a materially expanded rule, **PATCH** for wording and
  clarification only. The version line at the bottom of this file is authoritative.
- Complexity must be justified in the plan that introduces it. "It was faster to write"
  is not a justification; a measured trade-off against a named alternative is.
- When a rule here conflicts with an observed runtime fact, the fact wins for that
  release, and the rule MUST be amended in the same change that records the measurement.

**Version**: 1.1.0 | **Ratified**: 2026-12-07 | **Last Amended**: 2026-12-12
