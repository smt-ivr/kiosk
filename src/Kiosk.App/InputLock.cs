using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Kiosk.Core;

namespace Kiosk.App;

/// <summary>
/// Swallows key combinations and right clicks: those that leave the locked screen, and those that the running app's rules forbid.
/// Ctrl+Alt+Del is reserved by Windows and cannot be blocked by any program; setup-kiosk.ps1 removes the risky options from its screen.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class InputLock : IDisposable
{
    private delegate nint HookProc(int code, nint wParam, nint lParam);
    private readonly HookProc _key, _mouse; // kept in fields so that they are not garbage collected
    private readonly nint _keyHook;
    private nint _mouseHook;
    private AppRules? _rules;

    /// <summary>Whether the keys that switch away from the screen are blocked.</summary>
    public bool System { get; set; }

    public AppRules? Rules
    {
        get => _rules;
        set
        {
            _rules = value;
            // The mouse is watched only when needed.
            if (value?.RightClick == true && _mouseHook == 0) _mouseHook = SetWindowsHookExW(14, _mouse, GetModuleHandleW(null), 0);
            else if (value?.RightClick != true && _mouseHook != 0) { UnhookWindowsHookEx(_mouseHook); _mouseHook = 0; }
        }
    }

    public InputLock()
    {
        (_key, _mouse) = (OnKey, OnMouse);
        _keyHook = SetWindowsHookExW(13, _key, GetModuleHandleW(null), 0); // WH_KEYBOARD_LL
        if (_keyHook == 0) throw new Win32Exception();
    }

    /// <summary>Keys that leave the screen, by virtual key code and modifiers.</summary>
    public static bool Leaves(int key, bool alt, bool ctrl) => key switch
    {
        0x5B or 0x5C => true,        // Windows keys
        0x09 => alt,                 // Alt+Tab
        0x1B => alt || ctrl,         // Alt+Esc, Ctrl+Esc, Ctrl+Shift+Esc
        _ => false,
    };

    public static bool Forbidden(int key, bool ctrl, bool shift, AppRules r) =>
        r.Print && ctrl && key == 'P'
        || r.Save && (ctrl && key == 'S' || key == 0x7B)                                   // F12 is Save As in Office
        || r.FileDialogs && ctrl && (key == 'O' || key == 'S')
        || r.Clipboard && (ctrl && (key == 'C' || key == 'X' || key == 'V' || key == 0x2D) || shift && (key == 0x2D || key == 0x2E)) // Insert, Delete
        || r.DevTools && (key == 0x7B || ctrl && (key == 'U' || shift && (key == 'I' || key == 'J' || key == 'C')));

    private nint OnKey(int code, nint wParam, nint lParam)
    {
        if (code >= 0)
        {
            var key = Marshal.ReadInt32(lParam);
            var alt = (Marshal.ReadInt32(lParam, 8) & 0x20) != 0; // LLKHF_ALTDOWN
            var ctrl = (GetAsyncKeyState(0x11) & 0x8000) != 0;
            var shift = (GetAsyncKeyState(0x10) & 0x8000) != 0;
            if (System && Leaves(key, alt, ctrl) || _rules != null && Forbidden(key, ctrl, shift, _rules)) return 1;
        }
        return CallNextHookEx(_keyHook, code, wParam, lParam);
    }

    private nint OnMouse(int code, nint wParam, nint lParam) =>
        code >= 0 && (wParam == 0x204 || wParam == 0x205) ? 1 : CallNextHookEx(_mouseHook, code, wParam, lParam); // right button down and up

    public void Dispose() { Rules = null; UnhookWindowsHookEx(_keyHook); }

    [DllImport("user32", SetLastError = true)] private static extern nint SetWindowsHookExW(int id, HookProc proc, nint module, uint thread);
    [DllImport("user32")] private static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32")] private static extern nint CallNextHookEx(nint hook, int code, nint w, nint l);
    [DllImport("user32")] private static extern short GetAsyncKeyState(int key);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandleW(string? name);
}
