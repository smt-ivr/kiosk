using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Kiosk.Core;

namespace Kiosk.App;

/// <summary>Enforces the rules that need looking at an app's windows and at the programs it starts. Called several times a second.</summary>
[SupportedOSPlatform("windows")]
public static class AppGuard
{
    // Parts of Windows that ordinary programs need.
    private static readonly string[] Harmless = ["conhost", "splwow64", "werfault"];

    /// <summary>Whether a program that the app started may go on running.</summary>
    public static bool MayRun(string path, string appPath, string allowed)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        var folder = Path.GetDirectoryName(appPath)!;
        // Programs of Windows itself share one folder, so there only the app's own file counts as part of it.
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var own = folder.StartsWith(windows, StringComparison.OrdinalIgnoreCase)
            ? path.Equals(appPath, StringComparison.OrdinalIgnoreCase)
            : path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        return own || Harmless.Concat(AppRules.Words(allowed).Select(Path.GetFileNameWithoutExtension)).Contains(name, StringComparer.OrdinalIgnoreCase);
    }

    public static void Enforce(IRunningApp running, KioskApp app)
    {
        if (app.Rules is not { } r) return;
        var ids = running.ProcessIds.ToHashSet();
        if (r.OtherPrograms)
            foreach (var id in ids)
            {
                try
                {
                    using var p = Process.GetProcessById(id);
                    if (p.MainModule?.FileName is { } path && !MayRun(path, Path.GetFullPath(Environment.ExpandEnvironmentVariables(app.Path)), r.AllowedPrograms)) p.Kill();
                }
                catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { } // exited, or protected by Windows
            }
        var words = AppRules.Words(r.WindowTitles);
        if (!r.FileDialogs && words.Length == 0) return;
        EnumWindows((window, _) =>
        {
            GetWindowThreadProcessId(window, out var pid);
            if (!ids.Contains(pid) || !IsWindowVisible(window)) return true;
            var text = new StringBuilder(256);
            GetWindowTextW(window, text, 256);
            var title = text.ToString();
            var blocked = words.Any(w => title.Contains(w, StringComparison.CurrentCultureIgnoreCase));
            if (!blocked && r.FileDialogs)
            {
                GetClassNameW(window, text, 256);
                // The Windows dialog for choosing files: a dialog that holds a file list.
                blocked = text.ToString() == "#32770"
                    && (FindWindowExW(window, 0, "DUIViewWndClassName", null) != 0 || FindWindowExW(window, 0, "SHELLDLL_DefView", null) != 0);
            }
            if (blocked) PostMessageW(window, 0x10, 0, 0); // WM_CLOSE
            return true;
        }, 0);
    }

    private delegate bool EnumProc(nint window, nint l);
    [DllImport("user32")] private static extern bool EnumWindows(EnumProc proc, nint l);
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(nint window, out int pid);
    [DllImport("user32")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(nint window, StringBuilder text, int max);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(nint window, StringBuilder text, int max);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern nint FindWindowExW(nint parent, nint after, string? cls, string? title);
    [DllImport("user32")] private static extern bool PostMessageW(nint window, uint message, nint w, nint l);
}

/// <summary>Computer room: the customer uses the desktop itself. At the end, the programs opened since the start are closed.</summary>
public sealed class RoomLauncher : IAppLauncher
{
    // The desktop itself, which Windows would start again anyway.
    private static readonly string[] Desktop = ["explorer", "sihost", "taskhostw", "ctfmon", "StartMenuExperienceHost", "ShellExperienceHost", "SearchHost", "SearchApp", "TextInputHost", "RuntimeBroker", "Kiosk"];

    public IRunningApp Launch(KioskApp app) => new Use();

    private sealed class Use : IRunningApp
    {
        private readonly DateTime _start = DateTime.Now;
        public bool HasExited => false;

        public void Kill()
        {
            if (!OperatingSystem.IsWindows()) return;
            using var me = Process.GetCurrentProcess();
            foreach (var p in Process.GetProcesses())
                using (p)
                {
                    try
                    {
                        if (p.SessionId == me.SessionId && p.Id != me.Id && p.StartTime > _start && !Desktop.Contains(p.ProcessName, StringComparer.OrdinalIgnoreCase)) p.Kill();
                    }
                    catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { } // exited, or belongs to Windows
                }
        }
    }
}
