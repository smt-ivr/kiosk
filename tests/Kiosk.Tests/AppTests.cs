using System.Diagnostics;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Kiosk.App;
using Kiosk.Core;

namespace Kiosk.Tests;

public static class HeadlessSetup
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<KioskApplication>()
        .UseSkia().UseHarfBuzz().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

sealed class WindowsFactAttribute : FactAttribute
{
    public WindowsFactAttribute() { if (!OperatingSystem.IsWindows()) Skip = "Windows only"; }
}

public sealed class AppTests
{
    /// <summary>Walks through the whole flow; set KIOSK_SHOTS to a folder to keep screenshots.</summary>
    [Fact]
    public async Task Customer_and_admin_flow()
    {
        using var ui = HeadlessUnitTestSession.StartNew(typeof(HeadlessSetup));
        await ui.Dispatch(() =>
        {
            var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".db");
            using var store = new Store(file);
            var clock = new FakeClock();
            var launcher = new FakeLauncher();
            var w = new MainWindow(store, launcher, clock, false);
            w.Show();
            Shot(w, "1-first-run");
            var boxes = All<TextBox>(w);
            boxes[0].Text = boxes[1].Text = "secret1";
            Click(w, "שמירה והמשך");
            store.SaveApp(new KioskApp(0, "עורך מסמכים", "x", "", PricingMode.PerMinute, 50));
            store.SaveApp(new KioskApp(0, "סריקה והדפסה", "x", "", PricingMode.PerLaunch, 300));
            store.SaveApp(new KioskApp(0, "מחשבון", "x", "", PricingMode.Free, 0));
            w.ShowAdmin();
            Shot(w, "2-admin-apps");
            All<TabControl>(w)[0].SelectedIndex = 1; Shot(w, null);
            All<TextBox>(w).First(t => t.Name == "Amount").Text = "1.00";
            Click(w, "יצירה");
            Shot(w, "3-admin-codes");
            var code = Assert.Single(store.GetVouchers()).Code;
            Click(w, "חזרה לקיוסק");

            Click(w, "עורך מסמכים");
            Assert.Contains(All<TextBlock>(w), t => t.Text!.Contains("יש להיכנס לחשבון"));
            Shot(w, "4-home");
            Click(w, "פתיחת חשבון");
            Box(w, "NewName").Text = "ישראל ישראלי"; Box(w, "NewPhone").Text = "0501234567";
            Box(w, "NewPassword").Text = Box(w, "NewPassword2").Text = "1234";
            Shot(w, "4b-signup");
            Click(w, "פתיחת חשבון");
            Click(w, "אזור אישי");
            Box(w, "Coupon").Text = code;
            Click(w, "מימוש");
            Shot(w, "4c-personal");
            Assert.Equal(100, Assert.Single(store.SearchCustomers("0501")).BalanceAgorot);
            Click(w, "חזרה לתוכנות"); Click(w, "יציאה");
            Box(w, "Login").Text = "050-1234567"; Box(w, "LoginPassword").Text = "0000"; Click(w, "כניסה");
            Assert.Contains(All<TextBlock>(w), t => t.Text!.Contains("אינם נכונים"));
            Box(w, "LoginPassword").Text = "1234"; Click(w, "כניסה");
            Click(w, "עורך מסמכים");
            Assert.Equal(50, store.SearchCustomers("")[0].BalanceAgorot);
            Shot(w, "5-running");
            clock.Advance(61); w.OnTick();
            clock.Advance(61); w.OnTick();
            Assert.True(launcher.Killed);
            Assert.Contains(All<TextBlock>(w), t => t.Text!.Contains("היתרה הסתיימה"));
            clock.Advance(200); w.OnTick();
            Assert.Contains(All<TextBox>(w), t => t.Name == "Login"); // logged out when idle
            w.ShowAdmin(); Shot(w, null);
            All<TabControl>(w)[0].SelectedIndex = 2; Shot(w, null);
            Click(w, "פתיחה"); Box(w, "Load").Text = "20"; Click(w, "טעינה");
            Assert.Equal(2000, store.SearchCustomers("")[0].BalanceAgorot);
            Shot(w, "6b-customer");
            All<TabControl>(w)[0].SelectedIndex = 3;
            Shot(w, "6-report");
            w.Content = new AdminView(w, store, new AdminPassword(store), false, () => { }, () => { }, () => "", _ => Task.FromResult(""), () => Task.FromResult("")) { Tab = 4 };
            Shot(w, "7-settings");
            w.Close();
        }, CancellationToken.None);
    }

    private static TextBox Box(Window w, string name) => All<TextBox>(w).First(t => t.Name == name);

    private static List<T> All<T>(Window w) where T : Control
    {
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        w.UpdateLayout();
        return w.GetVisualDescendants().OfType<T>().ToList();
    }

    private static void Click(Window w, string text) =>
        All<Button>(w).First(b => b.Content as string == text || (b.Tag as KioskApp)?.Name == text).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void Shot(Window w, string? name)
    {
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        var frame = w.CaptureRenderedFrame();
        if (name != null && Environment.GetEnvironmentVariable("KIOSK_SHOTS") is { Length: > 0 } dir) frame!.Save(Path.Combine(dir, name + ".png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
    }

    [Fact]
    public void Update_needs_an_installer_with_a_known_hash()
    {
        string Json(string extra, string host = "github.com") => $$"""{"tag_name":"v9.1.0","assets":[{"name":"Kiosk-Setup.exe","browser_download_url":"https://{{host}}/smt-ivr/kiosk/releases/download/v9.1.0/Kiosk-Setup.exe"{{extra}}}]}""";
        Assert.Equal(new Version(9, 1, 0), Updater.Parse(Json(",\"digest\":\"sha256:ab\""))!.Version);
        Assert.Null(Updater.Parse(Json("")));
        Assert.Null(Updater.Parse(Json(",\"digest\":\"sha256:ab\"", "example.com")));
        Assert.Null(Updater.Parse("""{"tag_name":"v9.1.0","assets":[]}"""));
    }

    [Theory]
    [InlineData("12", 1200L)] [InlineData("0.50", 50L)] [InlineData("0.505", null)] [InlineData("-1", null)] [InlineData("abc", null)] [InlineData(null, null)]
    public void Money_parsing(string? text, long? expected) => Assert.Equal(expected, Ui.ParseMoney(text));

    [Theory]
    [InlineData("kiosk", true)] [InlineData("a b", false)] [InlineData("x\" -Exe y", false)] [InlineData("", false)] [InlineData("kiosk\n", false)]
    public void Windows_user_names(string name, bool ok) => Assert.Equal(ok, AdminView.IsUserName(name));

#pragma warning disable CA1416
    [Fact]
    public void Escape_keys_are_blocked_and_typing_is_not()
    {
        Assert.True(KeyboardLock.IsBlocked(0x5B, false, false));
        Assert.True(KeyboardLock.IsBlocked(0x09, true, false));
        Assert.True(KeyboardLock.IsBlocked(0x1B, false, true));
        Assert.False(KeyboardLock.IsBlocked(0x09, false, false));
        Assert.False(KeyboardLock.IsBlocked(0x1B, false, false));
    }

    [WindowsFact]
    [SupportedOSPlatform("windows")]
    public void Windows_job_closes_child_processes_too()
    {
        var cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        var before = Process.GetProcessesByName("PING").Select(p => p.Id).ToHashSet();
        var app = new WindowsLauncher().Launch(new KioskApp(1, "x", cmd, "/c ping -n 60 127.0.0.1", PricingMode.Free, 0));
        Process? child = null;
        Assert.True(SpinWait.SpinUntil(() => (child = Process.GetProcessesByName("PING").FirstOrDefault(p => !before.Contains(p.Id))) != null, 15000));
        Assert.False(app.HasExited);
        app.Kill();
        Assert.True(child!.WaitForExit(10000));
        Assert.True(app.HasExited);
    }

    [WindowsFact]
    [SupportedOSPlatform("windows")]
    public void Windows_app_that_exits_is_noticed_and_hook_installs()
    {
        var cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        var app = new WindowsLauncher().Launch(new KioskApp(1, "x", cmd, "/c exit", PricingMode.Free, 0));
        Assert.True(SpinWait.SpinUntil(() => app.HasExited, 15000));
        new KeyboardLock().Dispose();
    }
}
