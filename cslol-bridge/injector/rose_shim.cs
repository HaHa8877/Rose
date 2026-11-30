// Rose injection-leg shim.
// Rose spawns this file (originally LTK's launcher, which drives LTK Manager and its
// ltk_patcher_dll) whenever it wants to inject. That patcher cannot install its integrity
// hook on the Tencent/ACE client, so this shim hands the job to RoseCslol.exe instead:
// the Aatrox-style path (mod-tools mkoverlay + runoverlay / cslol-dll CreateFileA redirect).
// The shim returns immediately so Rose does not block waiting for LTK Manager.
using System;
using System.Diagnostics;
using System.IO;
using System.Text;

static class RoseLauncherShim
{
    static readonly string ToolsDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
    static readonly string LogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Rose", "cslol-bridge", "launcher.log");

    static void Log(string fmt, params object[] a)
    {
        string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " - " + string.Format(fmt, a);
        try {
            Directory.CreateDirectory(Path.GetDirectoryName(LogPath));
            File.AppendAllText(LogPath, line + Environment.NewLine, new UTF8Encoding(false));
        } catch { }
        Console.WriteLine("[rose-shim] " + string.Format(fmt, a));
    }

    static int Main(string[] args)
    {
        Log("shim start args={0}", string.Join(" ", args));
        string exe = Path.GetFullPath(Path.Combine(ToolsDir, "..", "..", "rose-cslol", "RoseCslol.exe"));
        if (!File.Exists(exe)) { Log("ERROR missing {0}", exe); return 2; }

        bool running = false;
        try {
            foreach (var p in Process.GetProcessesByName("RoseCslol")) { running = true; break; }
        } catch { }

        if (running) { Log("RoseCslol already running"); return 0; }

        try {
            var psi = new ProcessStartInfo(exe);
            psi.WorkingDirectory = Path.GetDirectoryName(exe);
            // Detach: the injector writes its own log, and a child holding our stdio
            // handles would keep the caller's console pipeline open forever.
            psi.UseShellExecute = true;
            psi.WindowStyle = ProcessWindowStyle.Hidden;
            var p = new Process();
            p.StartInfo = psi;
            p.Start();
            Log("started RoseCslol pid={0}", p.Id);
        } catch (Exception ex) {
            Log("ERROR spawn failed {0}", ex.Message);
            return 3;
        }
        return 0;
    }
}
