// RoseCslolSuspend.cs - 006 P2: pause the game while an overlay is being built.
//
// The reference launcher does this (research R1: "game suspension monitor started" ... "Game
// resumed", two seconds apart), and it is the only reason its builds always land before the game
// reads its archives. Our builds take about a second now, but "about a second" is still a race
// against a window nobody controls, and losing it shows the player the base skin with no
// explanation.
//
// This is the most dangerous capability in the program: a bug here leaves somebody's game frozen.
// Every guarantee in contracts/suspend.md is an obligation, not a feature. Read that file before
// changing anything in this one.

using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;

namespace RoseCslol
{
    /// <summary>One pause of one game process. Disposable in spirit: Release it.</summary>
    public sealed class SuspendWindow
    {
        public int Pid;
        public DateTime StartedAtUtc;
        public int DeadlineMs;
        public DateTime? ReleasedAtUtc;

        internal IntPtr Handle;
        internal Timer Deadline;
        internal bool DeadlineFired;
    }

    public static class GameSuspend
    {
        private const int PROCESS_SUSPEND_RESUME = 0x0800;
        private const string GameProcess = "League of Legends";

        private static readonly object Gate = new object();
        private static SuspendWindow _held;
        private static Action<string> _log;
        private static bool _apiChecked;
        private static bool _apiOk;
        private static string _apiWhy = "";

        /// <summary>Where the "suspend: ..." lines go. Set once, at startup.</summary>
        public static void AttachLogger(Action<string> log) { _log = log; }

        private static void Say(string format, params object[] args)
        {
            Action<string> sink = _log;
            if (sink == null) return;
            try { sink(args.Length == 0 ? format : string.Format(format, args)); } catch { }
        }

        // ---- capability ---------------------------------------------------------------

        public static bool Available
        {
            get
            {
                EnsureApi();
                if (!_apiOk) return false;
                if (!Elevated()) return false;
                return true;
            }
        }

        public static string UnavailableReason
        {
            get
            {
                EnsureApi();
                if (!_apiOk) return _apiWhy;
                if (!Elevated()) return "not elevated";
                return "";
            }
        }

        private static bool Elevated()
        {
            try {
                using (WindowsIdentity id = WindowsIdentity.GetCurrent()) {
                    return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
                }
            } catch { return false; }
        }

        private static void EnsureApi()
        {
            if (_apiChecked) return;
            lock (Gate) {
                if (_apiChecked) return;
                _apiChecked = true;
                try {
                    IntPtr ntdll = LoadLibraryW("ntdll.dll");
                    if (ntdll == IntPtr.Zero) {
                        _apiWhy = "ntdll.dll did not load";
                        return;
                    }
                    bool haveSuspend = GetProcAddress(ntdll, "NtSuspendProcess") != IntPtr.Zero;
                    bool haveResume = GetProcAddress(ntdll, "NtResumeProcess") != IntPtr.Zero;
                    if (!haveSuspend || !haveResume) {
                        _apiWhy = "ntdll.dll has no NtSuspendProcess/NtResumeProcess";
                        return;
                    }
                    _apiOk = true;
                } catch (Exception ex) {
                    _apiWhy = ex.GetType().Name + ": " + ex.Message;
                }
            }
        }

        // ---- acquire ------------------------------------------------------------------

        /// <summary>
        /// Pause the game, if that is possible and safe. Returns null with a reason instead of
        /// throwing: a skipped pause is an expected outcome, not an error.
        /// </summary>
        public static SuspendWindow Acquire(int deadlineMs, out string reason)
        {
            reason = "";
            EnsureApi();
            if (!_apiOk) { reason = _apiWhy; Say("suspend: not pausing, {0}", reason); return null; }
            if (!Elevated()) { reason = "not elevated"; Say("suspend: not pausing, {0}", reason); return null; }

            Process[] procs;
            try { procs = Process.GetProcessesByName(GameProcess); } catch { procs = new Process[0]; }
            if (procs == null || procs.Length == 0) {
                reason = "no game process";
                Say("suspend: not pausing, {0}", reason);
                return null;
            }
            // More than one match means we cannot tell the match from a leftover; refuse rather
            // than freeze something arbitrary.
            if (procs.Length > 1) {
                reason = "no game process";
                Say("suspend: not pausing, {0} ({1} processes named \"{2}\")", reason, procs.Length, GameProcess);
                return null;
            }
            return PausePid(procs[0].Id, deadlineMs, out reason);
        }

        /// <summary>
        /// Test seam for probe-suspend.ps1: pause a named pid instead of the game, so the pause
        /// path can be exercised without a real match (contracts/suspend.md C6). Same rules and
        /// same logging as Acquire, including the elevation and deadline obligations.
        /// </summary>
        public static SuspendWindow AcquirePid(int pid, int deadlineMs, out string reason)
        {
            reason = "";
            EnsureApi();
            if (!_apiOk) { reason = _apiWhy; Say("suspend: not pausing, {0}", reason); return null; }
            if (!Elevated()) { reason = "not elevated"; Say("suspend: not pausing, {0}", reason); return null; }
            if (pid <= 0) { reason = "no game process"; Say("suspend: not pausing, {0}", reason); return null; }
            return PausePid(pid, deadlineMs, out reason);
        }

        private static SuspendWindow PausePid(int pid, int deadlineMs, out string reason)
        {
            reason = "";
            lock (Gate) {
                // Single: a second build cannot pause twice, the build lock already serialises
                // them and this makes the invariant local as well.
                if (_held != null) { reason = "already paused"; return _held; }

                IntPtr handle = OpenProcess(PROCESS_SUSPEND_RESUME, false, pid);
                if (handle == IntPtr.Zero) {
                    int err = Marshal.GetLastWin32Error();
                    reason = "open process failed (" + err + ")";
                    Say("suspend: not pausing, {0}", reason);
                    return null;
                }

                int status = NtSuspendProcess(handle);
                if (status != 0) {
                    CloseHandle(handle);
                    reason = "open process failed (" + status + ")";
                    Say("suspend: not pausing, {0}", reason);
                    return null;
                }

                SuspendWindow w = new SuspendWindow();
                w.Pid = pid;
                w.Handle = handle;
                w.StartedAtUtc = DateTime.UtcNow;
                w.DeadlineMs = deadlineMs > 0 ? deadlineMs : 15000;
                _held = w;
                Say("suspend: paused pid {0} for up to {1} ms", w.Pid, w.DeadlineMs);

                // Bounded: the deadline fires whether or not the build finished. A frozen game is
                // worse than an unprotected build.
                if (w.DeadlineMs > 0) {
                    w.Deadline = new Timer(delegate(object state) { OnDeadline(w); }, null, w.DeadlineMs, Timeout.Infinite);
                }
                return w;
            }
        }

        private static void OnDeadline(SuspendWindow w)
        {
            lock (Gate) {
                if (w == null || w.ReleasedAtUtc.HasValue) return;
                w.DeadlineFired = true;
                string error;
                ReleaseLocked(w, out error);
                Say("suspend: resumed pid {0} at the {1} ms deadline, the build was still running", w.Pid, w.DeadlineMs);
            }
        }

        // ---- release ------------------------------------------------------------------

        public static bool Release(SuspendWindow window, out string error)
        {
            error = "";
            if (window == null) return true;
            lock (Gate) { return ReleaseLocked(window, out error); }
        }

        private static bool ReleaseLocked(SuspendWindow w, out string error)
        {
            error = "";
            if (w.ReleasedAtUtc.HasValue) return true;   // idempotent
            w.ReleasedAtUtc = DateTime.UtcNow;

            if (w.Deadline != null) {
                try { w.Deadline.Dispose(); } catch { }
                w.Deadline = null;
            }

            bool ok = true;
            if (w.Handle != IntPtr.Zero) {
                int status = NtResumeProcess(w.Handle);
                if (status != 0) {
                    ok = false;
                    error = "0x" + status.ToString("X8");
                }
                CloseHandle(w.Handle);
                w.Handle = IntPtr.Zero;
            }

            double ms = (DateTime.UtcNow - w.StartedAtUtc).TotalMilliseconds;
            if (ok) Say("suspend: resumed pid {0} after {1:N0} ms", w.Pid, ms);
            else Say("suspend: resume failed for pid {0} ({1}); the game may stay paused", w.Pid, error);

            if (ReferenceEquals(_held, w)) _held = null;
            return ok;
        }

        // ---- win32 --------------------------------------------------------------------

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(int access, bool inherit, int pid);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr LoadLibraryW(string name);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Ansi)]
        private static extern IntPtr GetProcAddress(IntPtr module, string name);

        [DllImport("ntdll.dll")]
        private static extern int NtSuspendProcess(IntPtr process);

        [DllImport("ntdll.dll")]
        private static extern int NtResumeProcess(IntPtr process);
    }
}
