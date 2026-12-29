using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Kiosk.Core;

namespace Kiosk.App;

/// <summary>Window: an ordinary window that locks nothing. Apps: locked menu of apps. Room: locked until a customer pays for the whole computer.</summary>
public enum ScreenMode { Window, Apps, Room }

public static class Program
{
    public static string DataDir { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Kiosk");

    /// <summary>
    /// Once a kiosk user exists, setup-kiosk.ps1 moves the data to a protected folder.
    /// The registry value can be written only by a Windows administrator, so a customer cannot redirect it.
    /// </summary>
    public static string DatabaseDir { get; } =
        OperatingSystem.IsWindows() && Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Kiosk", "DataDir", null) is string shared
            ? shared : DataDir;

    /// <summary>Only --kiosk and --room lock the computer; opening the program normally never does.</summary>
    public static ScreenMode Mode { get; private set; }

    /// <summary>A locked user's screen, which reaches the data only through the service.</summary>
    public static bool Client { get; private set; }

    public static string[] Arguments { get; private set; } = [];

    [STAThread]
    public static int Main(string[] args)
    {
        if (args is ["--set-password", var db]) return SetPassword(db);
        if (OperatingSystem.IsWindows())
        {
            if (args is ["--service"]) { using var data = OpenStore(); return Service.Run(data); }
            if (args is ["--probe"]) return Probe();
            if (args is ["--guard", var watched, .. var original] && int.TryParse(watched, out var pid)) return Protection.Guard(pid, original);
            Mode = args.Contains("--room") ? ScreenMode.Room : args.Contains("--kiosk") ? ScreenMode.Apps : ScreenMode.Window;
            Client = args.Contains("--client");
            Arguments = args;
            if (Mode != ScreenMode.Window) Protection.ShieldThis();
        }
        Directory.CreateDirectory(DataDir);
        var mutex = new Mutex(false, "Local\\KioskApp");
        // After a restart by the program itself, the previous copy may need a moment to close.
        try { if (!mutex.WaitOne(TimeSpan.FromSeconds(args.Contains("--ready") || args.Contains("--reopened") ? 15 : 0))) return 1; }
        catch (AbandonedMutexException) { }
        var uptime = Stopwatch.StartNew();
        try { return AppBuilder.Configure<KioskApplication>().UsePlatformDetect().StartWithClassicDesktopLifetime(args); }
        catch (Exception e)
        {
            LogError(e);
            mutex.Dispose();
            // Come back after a crash, but do not loop when startup itself is failing.
            if (uptime.Elapsed > TimeSpan.FromSeconds(30) && (Mode == ScreenMode.Window || Client)) Process.Start(Environment.ProcessPath!, args);
            return 2;
        }
    }

    public static void LogError(Exception e) => File.AppendAllText(Path.Combine(DataDir, "errors.log"), $"{DateTime.Now:s} {e}\n");

    public static Store OpenStore() => new(Path.Combine(DatabaseDir, "kiosk.db"));

    /// <summary>Exit code 0 when the service answers; used by the installation checks.</summary>
    private static int Probe()
    {
        if (!OperatingSystem.IsWindows()) return 1;
        try { using var r = new RemoteBackend(Service.Connect); return r.Info().Options.Title != "" ? 0 : 1; }
        catch (BackendUnavailableException) { return 1; }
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

    /// <summary>Leaving a locked user goes to the Windows sign-in screen; in the owner's own account it only closes the program.</summary>
    public static void SignOutIfLockedUser()
    {
        if (OperatingSystem.IsWindows() && Mode != ScreenMode.Window && (Client || GetShellWindow() == 0))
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
        Ui.SetAccent(Ui.Accents[0].Hex);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var windows = OperatingSystem.IsWindows();
            var store = Program.Client ? null : Program.OpenStore();
            var hub = new ScreenHub(TimeProvider.System);
            // Once there is a locked user, the background service holds the connection to the site instead.
            var agent = store == null || Program.DatabaseDir != Program.DataDir ? null
                : new CloudAgent(store, new Management(store, hub, Updater.Current.ToString(), null, OperatingSystem.IsWindows() ? Service.Restart : null), Updater.Current.ToString());
            agent?.Start();
            IBackend backend = store != null ? new LocalBackend(store, TimeProvider.System, hub) : new RemoteBackend(windows ? Service.Connect : () => throw new IOException());
            var input = windows ? new InputLock { System = Program.Mode != ScreenMode.Window } : null;
            desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
            var window = new MainWindow(backend, store, windows ? new WindowsLauncher() : new BasicLauncher(), TimeProvider.System, Program.Mode, input);
            if (desktop.Args is ["--ready", var user]) window.ShowHome($"המשתמש {user} מוכן ונעול. מתנתקים מ-Windows ונכנסים אליו. את הניהול ממשיכים מכאן.");
            desktop.MainWindow = window;
            desktop.Exit += (_, _) => { if (OperatingSystem.IsWindows()) input?.Dispose(); agent?.Dispose(); store?.Dispose(); };
        }
        base.OnFrameworkInitializationCompleted();
    }
}
