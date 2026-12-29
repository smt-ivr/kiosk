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
    /// How many times lock-here.ps1 has closed Task Manager since this account was locked, or null when it is not running.
    /// </summary>
    public static int? Closed => Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\KioskWatch", "Closed", null) as int?;

    [DllImport("kernel32")] private static extern nint GetCurrentProcess();
    [DllImport("kernel32")] private static extern nint LocalFree(nint memory);
    [DllImport("advapi32", SetLastError = true)] private static extern bool SetKernelObjectSecurity(nint handle, int kind, nint descriptor);
    [DllImport("advapi32", SetLastError = true, CharSet = CharSet.Unicode)] private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string text, int revision, out nint descriptor, nint size);
}
