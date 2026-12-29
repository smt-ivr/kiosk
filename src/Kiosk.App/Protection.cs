using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Kiosk.App;

/// <summary>Keeps a customer from closing the locked screen by force.</summary>
[SupportedOSPlatform("windows")]
public static class Protection
{
    // Windows and administrators keep full access. The account itself may only wait for the process and see its exit code,
    // so Task Manager, taskkill and PowerShell of an ordinary user get "access denied".
    private const string Rights = "D:P(A;;0x1FFFFF;;;SY)(A;;0x1FFFFF;;;BA)(A;;0x101000;;;OW)";

    public static bool Shield(nint process)
    {
        if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(Rights, 1, out var descriptor, 0)) return false;
        try { return SetKernelObjectSecurity(process, 4, descriptor); } // DACL_SECURITY_INFORMATION
        finally { LocalFree(descriptor); }
    }

    public static void ShieldThis() => Shield(GetCurrentProcess());

    /// <summary>
    /// A second process that watches the locked screen in the owner's own account. If the screen is closed by force,
    /// Windows is locked and the screen comes back. A locked kiosk user is watched by the background service instead.
    /// </summary>
    public static int Guard(int pid, string[] args)
    {
        ShieldThis();
        int code;
        try
        {
            using var p = Process.GetProcessById(pid);
            _ = p.SafeHandle; // keeps the exit code available
            p.WaitForExit();
            code = p.ExitCode;
        }
        catch (ArgumentException) { code = 1; } // it is already gone
        if (code == 0) return 0; // closed with the manager password
        LockWorkStation();
        Process.Start(Environment.ProcessPath!, [.. args.Where(a => a != "--reopened"), "--reopened"]);
        return 0;
    }

    private static Process? _guard;
    private static readonly HashSet<int> Seen = [];

    /// <summary>Called about once a second while the owner's own account is locked.</summary>
    public static void Watch(string[] args)
    {
        if (_guard == null || _guard.HasExited)
        {
            _guard?.Dispose();
            _guard = Process.Start(Environment.ProcessPath!, ["--guard", Environment.ProcessId.ToString(), .. args]);
        }
        foreach (var p in Process.GetProcessesByName("Taskmgr"))
            using (p)
            {
                if (!Seen.Add(p.Id)) continue; // already handled: the owner may have opened it after unlocking Windows
                try { p.Kill(); }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { LockWorkStation(); } // in an administrator's account it cannot be closed
            }
    }

    /// <summary>Whether lock-here.ps1 has finished preparing Windows.</summary>
    public static bool Ready => Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Kiosk\Here", "Ready", null) != null;

    /// <summary>Whether this Windows account has an empty password.</summary>
    public static bool NoPassword()
    {
        if (LogonUserW(Environment.UserName, Environment.UserDomainName, "", 3, 0, out var token)) { CloseHandle(token); return true; }
        return Marshal.GetLastWin32Error() == 1327; // the empty password is right, but Windows does not allow it over the network
    }

    [DllImport("advapi32", SetLastError = true, CharSet = CharSet.Unicode)] private static extern bool LogonUserW(string user, string domain, string password, int type, int provider, out nint token);
    [DllImport("kernel32")] private static extern bool CloseHandle(nint handle);
    [DllImport("user32")] private static extern bool LockWorkStation();
    [DllImport("kernel32")] private static extern nint GetCurrentProcess();
    [DllImport("kernel32")] private static extern nint LocalFree(nint memory);
    [DllImport("advapi32", SetLastError = true)] private static extern bool SetKernelObjectSecurity(nint handle, int kind, nint descriptor);
    [DllImport("advapi32", SetLastError = true, CharSet = CharSet.Unicode)] private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string text, int revision, out nint descriptor, nint size);
}
