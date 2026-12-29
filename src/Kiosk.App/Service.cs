using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Kiosk.Core;
using Microsoft.Win32;

namespace Kiosk.App;

/// <summary>
/// The background service, run by Windows as SYSTEM (a scheduled task that setup-kiosk.ps1 creates). It is the only one that touches
/// the data on behalf of locked users, so a customer with full access to the computer cannot read or change it.
/// It also signs a locked user out when the kiosk screen there is closed by force or stops responding.
/// </summary>
[SupportedOSPlatform("windows")]
public static class Service
{
    private const string PipeName = "KioskService";
    private static readonly TimeSpan Silence = TimeSpan.FromSeconds(20), Startup = TimeSpan.FromSeconds(90);
    private static readonly Dictionary<int, long> LastHeard = [];

    public static int Run(Store store)
    {
        var clock = TimeProvider.System;
        var (customers, admins) = (new AttemptLimiter(clock), new AttemptLimiter(clock)); // shared, so reconnecting does not reset them
        var hub = new ScreenHub(clock);
        using var agent = new CloudAgent(store, new Management(store, hub, Updater.Current.ToString(), Release, Restart), Updater.Current.ToString());
        agent.Start();
        new Thread(Watch) { IsBackground = true }.Start();

        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.InteractiveSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        while (true)
        {
            var pipe = NamedPipeServerStreamAcl.Create(PipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                PipeTransmissionMode.Byte, PipeOptions.None, 0, 0, security);
            try { pipe.WaitForConnection(); }
            catch (IOException) { pipe.Dispose(); continue; } // the other side has already left
            new Thread(() =>
            {
                using (pipe)
                {
                    // Only the installed program itself may talk to the service.
                    if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle.DangerousGetHandle(), out var pid) || ImagePath(pid) is not { } path
                        || !path.Equals(Environment.ProcessPath, StringComparison.OrdinalIgnoreCase) || !ProcessIdToSessionId(pid, out var session)) return;
                    BackendServer.Serve(pipe, new LocalBackend(store, clock, customers, admins, hub), () => { lock (LastHeard) LastHeard[session] = Environment.TickCount64; });
                    // A closed screen gets three seconds to come back, instead of the time allowed for a slow one.
                    lock (LastHeard) if (LastHeard.ContainsKey(session)) LastHeard[session] = Environment.TickCount64 - (long)Silence.TotalMilliseconds + 3000;
                }
            }) { IsBackground = true }.Start();
        }
    }

    /// <summary>Gives the regular desktop back to the locked users, like the first choice of rescue.cmd, and signs them out.</summary>
    private static async Task Release()
    {
        var users = LockedUsers();
        var locked = Sessions().Where(s => s.Id != 0 && users.Contains(s.User)).ToList();
        using (var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
        {
            ArgumentList = { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(AppContext.BaseDirectory, "rescue.ps1"), "-Action", "Desktop" }, CreateNoWindow = true,
        })!)
        {
            await p.WaitForExitAsync();
            if (p.ExitCode != 0) throw new InvalidOperationException("The desktop was not restored");
        }
        foreach (var s in locked) WTSLogoffSession(0, s.Id, false);
    }

    public static void Restart() => Process.Start(Path.Combine(Environment.SystemDirectory, "shutdown.exe"), "/r /t 5");

    public static Stream Connect()
    {
        var c = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut);
        c.Connect(1500);
        // Session 0 is reserved for Windows services, so another user's program cannot pretend to be the service.
        if (GetNamedPipeServerSessionId(c.SafePipeHandle.DangerousGetHandle(), out var session) && session == 0) return c;
        c.Dispose();
        throw new UnauthorizedAccessException();
    }

    /// <summary>Windows users that setup-kiosk.ps1 locked.</summary>
    private static HashSet<string> LockedUsers()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Kiosk\Users");
        return key == null ? [] : key.GetValueNames().Select(sid => key.GetValue(sid) as string ?? "").ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private static void Watch()
    {
        var firstSeen = new Dictionary<int, long>();
        var last = Environment.TickCount64;
        while (true)
        {
            Thread.Sleep(1000);
            var now = Environment.TickCount64;
            if (now - last > 10_000) { firstSeen.Clear(); lock (LastHeard) LastHeard.Clear(); } // the computer slept: start counting again
            last = now;
            var users = LockedUsers();
            var sessions = Sessions().Where(s => s.Id != 0 && users.Contains(s.User)).Select(s => s.Id).ToList();
            foreach (var gone in firstSeen.Keys.Except(sessions).ToList()) { firstSeen.Remove(gone); lock (LastHeard) LastHeard.Remove(gone); }
            foreach (var id in sessions)
            {
                firstSeen.TryAdd(id, now);
                long heard;
                lock (LastHeard) if (!LastHeard.TryGetValue(id, out heard)) heard = -1;
                if (heard >= 0 ? now - heard < Silence.TotalMilliseconds : now - firstSeen[id] < Startup.TotalMilliseconds) continue;
                WTSLogoffSession(0, id, false);
                firstSeen[id] = now;
                lock (LastHeard) LastHeard.Remove(id);
            }
        }
    }

    private static List<(int Id, string User)> Sessions()
    {
        var list = new List<(int, string)>();
        if (!WTSEnumerateSessionsW(0, 0, 1, out var buffer, out var count)) return list;
        try
        {
            for (var i = 0; i < count; i++)
            {
                var id = Marshal.PtrToStructure<SessionInfo>(buffer + i * Marshal.SizeOf<SessionInfo>()).Id;
                if (!WTSQuerySessionInformationW(0, id, 5, out var name, out _)) continue; // WTSUserName
                list.Add((id, Marshal.PtrToStringUni(name) ?? ""));
                WTSFreeMemory(name);
            }
        }
        finally { WTSFreeMemory(buffer); }
        return list;
    }

    private static string? ImagePath(int pid)
    {
        var process = OpenProcess(0x1000, false, pid); // PROCESS_QUERY_LIMITED_INFORMATION
        if (process == 0) return null;
        try
        {
            var text = new StringBuilder(1024);
            var size = text.Capacity;
            return QueryFullProcessImageNameW(process, 0, text, ref size) ? text.ToString() : null;
        }
        finally { CloseHandle(process); }
    }

    [StructLayout(LayoutKind.Sequential)] private struct SessionInfo { public int Id; public nint Name; public int State; }
    [DllImport("kernel32", SetLastError = true)] private static extern bool GetNamedPipeClientProcessId(nint pipe, out int pid);
    [DllImport("kernel32", SetLastError = true)] private static extern bool GetNamedPipeServerSessionId(nint pipe, out int session);
    [DllImport("kernel32")] private static extern bool ProcessIdToSessionId(int pid, out int session);
    [DllImport("kernel32")] private static extern nint OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32")] private static extern bool CloseHandle(nint handle);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageNameW(nint process, uint flags, StringBuilder text, ref int size);
    [DllImport("wtsapi32")] private static extern bool WTSEnumerateSessionsW(nint server, int reserved, int version, out nint buffer, out int count);
    [DllImport("wtsapi32")] private static extern bool WTSQuerySessionInformationW(nint server, int session, int kind, out nint buffer, out int bytes);
    [DllImport("wtsapi32")] private static extern void WTSFreeMemory(nint buffer);
    [DllImport("wtsapi32")] private static extern bool WTSLogoffSession(nint server, int session, bool wait);
}
