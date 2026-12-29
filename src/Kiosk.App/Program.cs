using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Kiosk.Core;

namespace Kiosk.App;

public static class Program
{
    public static string DataDir { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Kiosk");

    /// <summary>
    /// Once a kiosk user exists, setup-kiosk.ps1 moves the data to a folder shared with the owner's account.
    /// The registry value can be written only by a Windows administrator, so a customer cannot redirect it.
    /// </summary>
    public static string DatabaseDir { get; } =
        OperatingSystem.IsWindows() && Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Kiosk", "DataDir", null) is string shared
            ? shared : DataDir;

    /// <summary>Only --kiosk locks the computer; opening the program normally never does.</summary>
    public static bool Locked { get; private set; }

    [STAThread]
    public static int Main(string[] args)
    {
        Locked = OperatingSystem.IsWindows() && args.Contains("--kiosk");
        if (args is ["--set-password", var db]) return SetPassword(db);
        Directory.CreateDirectory(DataDir);
        var mutex = new Mutex(false, "Local\\KioskApp");
        // After a restart by the program itself, the previous copy may need a moment to close.
        try { if (!mutex.WaitOne(TimeSpan.FromSeconds(args.Contains("--ready") || args.Contains("--reopened") ? 15 : 0))) return 1; }
        catch (AbandonedMutexException) { }
        var uptime = Stopwatch.StartNew();
        try { return AppBuilder.Configure<KioskApplication>().UsePlatformDetect().StartWithClassicDesktopLifetime(args); }
        catch (Exception e)
        {
            File.AppendAllText(Path.Combine(DataDir, "errors.log"), $"{DateTime.Now:s} {e}\n");
            mutex.Dispose();
            // Come back after a crash, but do not loop when startup itself is failing.
            if (uptime.Elapsed > TimeSpan.FromSeconds(30)) Process.Start(Environment.ProcessPath!, args);
            return 2;
        }
    }

    /// <summary>
    /// Used by rescue.ps1 for a forgotten password. Needs a Windows administrator, so a customer cannot use it.
    /// The new password arrives on standard input as base64 UTF-8, which keeps it off the command line.
    /// </summary>
    private static int SetPassword(string db)
    {
        if (!Environment.IsPrivilegedProcess || !File.Exists(db)) return 3;
        try
        {
            // Windows PowerShell may put a byte order mark before the text.
            var line = string.Concat((Console.In.ReadLine() ?? "").Where(char.IsAscii));
            using var store = new Store(db);
            new AdminPassword(store).Set(System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(line)));
            return 0;
        }
        catch (ArgumentException) { return 4; }
    }

    /// <summary>When the kiosk replaces the desktop there is nothing behind it, so closing it signs out to the Windows sign-in screen.</summary>
    public static void SignOutIfShell()
    {
        if (OperatingSystem.IsWindows() && Locked && GetShellWindow() == 0)
            Process.Start(Path.Combine(Environment.SystemDirectory, "shutdown.exe"), "/l");
    }

    [System.Runtime.InteropServices.DllImport("user32")] private static extern nint GetShellWindow();
}

public sealed class KioskApplication : Application
{
    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        RequestedThemeVariant = ThemeVariant.Light;
        Ui.AddStyles(Styles);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var store = new Store(Path.Combine(Program.DatabaseDir, "kiosk.db"));
            IAppLauncher launcher = OperatingSystem.IsWindows() ? new WindowsLauncher() : new BasicLauncher();
            var hook = Program.Locked && OperatingSystem.IsWindows() ? new KeyboardLock() : null;
            desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
            var window = new MainWindow(store, launcher, TimeProvider.System, Program.Locked);
            if (desktop.Args is ["--ready", var user]) window.ShowHome($"המשתמש {user} מוכן ונעול. מתנתקים מ-Windows ונכנסים אליו. את הניהול ממשיכים מכאן.");
            desktop.MainWindow = window;
            desktop.Exit += (_, _) => { if (OperatingSystem.IsWindows()) hook?.Dispose(); store.Dispose(); };
        }
        base.OnFrameworkInitializationCompleted();
    }
}
