using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Kiosk.App;

/// <summary>
/// Swallows the key combinations that leave the kiosk. Ctrl+Alt+Del is reserved by Windows and
/// cannot be blocked by any program; scripts/setup-kiosk.ps1 removes the risky options from its screen.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class KeyboardLock : IDisposable
{
    private delegate nint HookProc(int code, nint wParam, nint lParam);
    private readonly HookProc _proc; // kept in a field so that it is not garbage collected
    private readonly nint _hook;

    public KeyboardLock()
    {
        _proc = OnKey;
        _hook = SetWindowsHookExW(13, _proc, GetModuleHandleW(null), 0); // WH_KEYBOARD_LL
        if (_hook == 0) throw new Win32Exception();
    }

    /// <summary>Decides by virtual key code and modifiers.</summary>
    public static bool IsBlocked(int key, bool alt, bool ctrl) => key switch
    {
        0x5B or 0x5C => true,        // Windows keys
        0x09 => alt,                 // Alt+Tab
        0x1B => alt || ctrl,         // Alt+Esc, Ctrl+Esc, Ctrl+Shift+Esc
        _ => false,
    };

    private nint OnKey(int code, nint wParam, nint lParam)
    {
        if (code >= 0)
        {
            var key = Marshal.ReadInt32(lParam);
            var alt = (Marshal.ReadInt32(lParam, 8) & 0x20) != 0; // LLKHF_ALTDOWN
            var ctrl = (GetAsyncKeyState(0x11) & 0x8000) != 0;
            if (IsBlocked(key, alt, ctrl)) return 1;
        }
        return CallNextHookEx(_hook, code, wParam, lParam);
    }

    public void Dispose() => UnhookWindowsHookEx(_hook);

    [DllImport("user32", SetLastError = true)] private static extern nint SetWindowsHookExW(int id, HookProc proc, nint module, uint thread);
    [DllImport("user32")] private static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32")] private static extern nint CallNextHookEx(nint hook, int code, nint w, nint l);
    [DllImport("user32")] private static extern short GetAsyncKeyState(int key);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandleW(string? name);
}
