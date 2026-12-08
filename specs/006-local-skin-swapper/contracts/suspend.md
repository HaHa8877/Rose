# Contract: Suspending the Game

**Owner**: `cslol-bridge/injector/RoseCslolSuspend.cs`
**Consumers**: `RoseCslolInjector.BuildBaseOverlay`

The only reason this exists is that a build takes longer than the window between "the player
picked a skin" and "the game reads its archives". The reference launcher solves it by pausing
the game (research R1); so do we.

This is the most dangerous capability in the program: a bug leaves the player's game frozen.
The contract below is therefore written as obligations, not features.

---

## C1 — Preconditions

A pause is taken only when **all** of these hold:

1. The process is elevated. A non-elevated launcher cannot open a handle to an elevated game;
   attempting it and ignoring the failure would produce a silent no-op.
2. Exactly one process named `League of Legends` exists, and its main window belongs to the
   match (not the launcher's helper).
3. A build is actually required: no valid `PreparedOverlay`, or the prepared one is stale.
4. No pause is already held by this process.

If any precondition fails, the build proceeds **without** a pause and the log says which
precondition failed.

## C2 — Guarantees

| Guarantee | How |
|---|---|
| **Bounded** | Every window carries a deadline (default 15 s). On expiry the process is resumed even if the build is still running, and the build continues without protection. |
| **Released on every exit path** | Resume is attempted in `finally`, in the unhandled-exception handler, and on launcher shutdown. A resume failure is logged with the handle's last error. |
| **Never persisted** | No file records "the game is paused". If the launcher dies, the OS releases the pause when the handle closes or the game process ends. |
| **Idempotent** | Resuming an already-resumed window is a no-op that returns success. |
| **Single** | A second acquire while held returns the same window rather than pausing twice. |
| **Observable** | Both the acquire and the release appear in `injector.log` with a duration. |

## C3 — Interface

```csharp
static class GameSuspend
{
    static bool     Available { get; }          // elevation + API present
    static string   UnavailableReason { get; }
    static SuspendWindow Acquire(int deadlineMs, out string reason);
    static bool     Release(SuspendWindow window, out string error);
}

sealed class SuspendWindow
{
    int      Pid;
    DateTime StartedAtUtc;
    int      DeadlineMs;
    DateTime? ReleasedAtUtc;
}
```

`Acquire` returns `null` with a non-empty `reason` when it declines; it never throws for an
expected condition (no process, no rights, already paused).

## C4 — Log lines (exact shapes)

Required when a pause is taken and released:

```
suspend: paused pid {pid} for up to {deadline} ms (skin {champ}/{skin})
suspend: resumed pid {pid} after {ms} ms
```

Required when a pause is skipped:

```
suspend: not pausing, {reason}
```

`{reason}` is one of: `not elevated`, `no game process`, `nothing to build`, `already paused`,
`open process failed ({win32})`.

Required when the deadline fires:

```
suspend: resumed pid {pid} at the {deadline} ms deadline, the build was still running
```

Forbidden: any log line that implies a pause happened without the corresponding acquire line.

## C5 — Failure modes and their handling

| Failure | Handling |
|---|---|
| `OpenProcess` denied | Skip the pause, log `not elevated`, build unprotected, `Readiness.Warning` set |
| `NtSuspendProcess` missing from `ntdll` | `Available=false` with `UnavailableReason`, skip, log once per run |
| Game exits while paused | Handle invalid; resume returns false with `ERROR_INVALID_HANDLE`; logged as `resume skipped, the game is gone` |
| Build throws | `finally` resumes, then the exception propagates |
| Launcher killed | OS closes the handle; if the game was suspended by us it stays suspended until its own handle closes — accepted residual risk, documented in quickstart |
| Two builds overlap | Impossible: the build lock is taken before the pause |

## C6 — Probe assertions (`probe-suspend.ps1`)

1. With the game absent: `Acquire` declines, reason names the cause, build still succeeds.
2. With a stand-in process paused by the probe itself via the same API: the log shows
   `suspend: paused pid` and `suspend: resumed pid` with a duration, and the stand-in runs
   again afterwards (its own heartbeat file advances).
3. Deadline path: acquire with a 200 ms deadline, sleep 1 s, assert exactly one
   `at the 200 ms deadline` line and that the stand-in resumed.
4. After a forced build failure, the stand-in is resumed (no leak).
5. `injector.log` never contains `resumed` without a preceding `paused` for the same pid.
