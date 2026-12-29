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

    /// <summary>--windowed runs in an ordinary window without locking the computer, for trying things out.</summary>
    public static bool Locked { get; private set; }

    [STAThread]
    public static int Main(string[] args)
    {
        Locked = OperatingSystem.IsWindows() && !args.Contains("--windowed");
        Directory.CreateDirectory(DataDir);
        var mutex = new Mutex(true, "Local\\KioskApp", out var first);
        if (!first) return 1;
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
            var store = new Store(Path.Combine(Program.DataDir, "kiosk.db"));
            IAppLauncher launcher = OperatingSystem.IsWindows() ? new WindowsLauncher() : new BasicLauncher();
            var hook = Program.Locked && OperatingSystem.IsWindows() ? new KeyboardLock() : null;
            desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
            desktop.MainWindow = new MainWindow(store, launcher, TimeProvider.System, Program.Locked);
            desktop.Exit += (_, _) => { if (OperatingSystem.IsWindows()) hook?.Dispose(); store.Dispose(); };
        }
        base.OnFrameworkInitializationCompleted();
    }
}
