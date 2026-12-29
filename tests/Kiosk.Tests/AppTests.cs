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
            var w = new MainWindow(new LocalBackend(store, clock), store, launcher, clock, ScreenMode.Window, null);
            w.Show();
            Shot(w, "1-first-run");
            var boxes = All<TextBox>(w);
            boxes[0].Text = boxes[1].Text = "secret1";
            Click(w, "שמירה והמשך");
            store.SaveApp(new KioskApp(0, "עורך מסמכים", "x", "", PricingMode.PerMinute, 50, true, new AppRules { Print = true }));
            store.SaveApp(new KioskApp(0, "סריקה והדפסה", "x", "", PricingMode.PerLaunch, 300));
            store.SaveApp(new KioskApp(0, "מחשבון", "x", "", PricingMode.Free, 0));
            (KioskOptions.Load(store) with { Title = "מרכז המחשבים", Subtitle = "לעזרה פנו לדלפק" }).Save(store);
            Click(w, "תוכנות"); Shot(w, "2-apps");
            Click(w, "עריכה"); Shot(w, "2b-rules"); Click(w, "ביטול");
            Click(w, "קופונים"); Box(w, "Amount").Text = "1.00"; Click(w, "יצירה"); Shot(w, "3-coupons");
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
            Box(w, "Coupon").Text = code; Click(w, "מימוש");
            Shot(w, "4c-personal");
            Assert.Equal(100, Assert.Single(store.SearchCustomers("0501")).BalanceAgorot);
            Click(w, "חזרה"); Shot(w, "4d-signed-in"); Click(w, "יציאה");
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
            Assert.Contains(All<TextBox>(w), t => t.Name == "Login"); // signed out when idle

            w.ShowAdmin();
            Box(w, "QuickFind").Text = "0501"; Click(w, "₪20");
            Assert.Equal(2000, store.SearchCustomers("")[0].BalanceAgorot);
            Shot(w, "6-dashboard");
            Click(w, "לקוחות"); Box(w, "ListAmount").Text = "5"; Click(w, "טעינה");
            Assert.Equal(2500, store.SearchCustomers("")[0].BalanceAgorot);
            Click(w, "פתיחה"); Box(w, "Load").Text = "5"; Click(w, "הפחתה");
            Assert.Equal(2000, store.SearchCustomers("")[0].BalanceAgorot);
            Shot(w, "6b-customer");
            Click(w, "דוח"); Shot(w, "6c-report");
            w.Content = new AdminView(w, store, new AdminActions(() => { }, () => { })
            {
                Uninstall = () => "", CreateUser = (_, _) => Task.FromResult(""), Unlock = () => Task.FromResult(""), LockHere = _ => Task.FromResult(""), ApplySites = _ => Task.FromResult(""), CanUpdate = true,
            }, 5);
            All<ComboBox>(w).First(x => x.Name == "Kind").SelectedIndex = 1;
            Box(w, "RoomPrice").Text = "0.25";
            Shot(w, "7-settings");
            w.Height = 2700; Shot(w, "7b-settings-all"); w.Height = 800;
            // Connecting to the site: the real one when site/test/site.mjs runs this, otherwise an address where nothing answers.
            var site = Environment.GetEnvironmentVariable("KIOSK_SITE");
            new CloudOptions { Url = site ?? "http://127.0.0.1:9/kiosk" }.Save(store);
            Click(w, "הגדרות");
            var owner = "ui-" + Guid.NewGuid().ToString("N")[..10];
            Box(w, "SiteUser").Text = owner; Box(w, "SitePassword").Text = "password1";
            Click(w, "פתיחת חשבון חדש");
            WaitFor(w, site == null ? "אין חיבור לאתר" : "מחובר לחשבון " + owner);
            if (site != null)
            {
                Click(w, "גיבוי עכשיו"); WaitFor(w, "הגיבוי נשמר");
                Click(w, "שחזור מגיבוי..."); WaitFor(w, "שחזור מחליף");
                w.Height = 2900; Shot(w, "7c-settings-connected"); w.Height = 800;
                Click(w, "שחזור"); Click(w, "לחצו שוב לאישור"); WaitFor(w, "הנתונים שוחזרו");
                Click(w, "ניתוק מהאתר"); Click(w, "לחצו שוב לאישור"); WaitFor(w, "שם משתמש לאתר");
            }
            new CloudOptions().Save(store);
            Assert.Equal((true, 25L), (KioskOptions.Load(store).Room, KioskOptions.Load(store).RoomPriceAgorot));
            w.Close();

            // The computer room, on a locked screen
            var room = new MainWindow(new LocalBackend(store, clock), store, launcher, clock, ScreenMode.Room, null);
            room.Show();
            Shot(room, "8-room");
            Box(room, "Login").Text = "0501234567"; Box(room, "LoginPassword").Text = "1234"; Click(room, "כניסה");
            Shot(room, "8b-room-start");
            Click(room, "התחלת שימוש");
            Assert.False(room.IsVisible); Assert.Equal(1975, store.SearchCustomers("")[0].BalanceAgorot);
            clock.Advance(61); room.OnTick(); Assert.Equal(1950, store.SearchCustomers("")[0].BalanceAgorot);
            store.Reduce(store.SearchCustomers("")[0].Id, 100000);
            clock.Advance(61); room.OnTick();
            Assert.True(room.IsVisible); Assert.Contains(All<TextBox>(room), t => t.Name == "Login"); // locked again, next customer
            // Task Manager was closed: a notice, and a warning from the third time
            Window Message() => (Window)typeof(MainWindow).Assembly.GetType("Kiosk.App.MessageWindow")!.GetField("_open", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
            room.TaskManagerClosed(1); Shot(Message(), "9-notice"); Assert.Contains(All<TextBlock>(Message()), t => t.Text == "שימו לב");
            room.TaskManagerClosed(2); room.TaskManagerClosed(3); Shot(Message(), "9b-warning");
            Assert.Contains(All<TextBlock>(Message()), t => t.Text == "אזהרה");
            Click(Message(), "סגירה");
            // Leaving needs only the manager password
            Click(room, "ניהול"); Shot(room, "9c-leave");
            Box(room, "Password").Text = "wrong"; Click(room, "יציאה מהנעילה"); Assert.True(room.IsVisible);
            Box(room, "Password").Text = "secret1"; Click(room, "יציאה מהנעילה"); Assert.False(room.IsVisible);
        }, CancellationToken.None);
    }

    private static TextBox Box(Window w, string name) => All<TextBox>(w).First(t => t.Name == name);

    private static List<T> All<T>(Window w) where T : Control
    {
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        w.UpdateLayout();
        return w.GetVisualDescendants().OfType<T>().ToList();
    }

    /// <summary>Lets work in the background go on until the text is shown.</summary>
    private static void WaitFor(Window w, string text)
    {
        for (var i = 0; i < 150; i++)
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            if (All<TextBlock>(w).Any(t => t.Text?.Contains(text) == true)) return;
            Thread.Sleep(100);
        }
        Assert.Fail("Not shown: " + text);
    }

    private static void Click(Window w, string text) =>
        All<Button>(w).First(b => b.Content as string == text || b.Tag as string == text || (b.Tag as KioskApp)?.Name == text).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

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
    public void Leaving_keys_are_blocked_and_typing_is_not()
    {
        Assert.True(InputLock.Leaves(0x5B, false, false)); Assert.True(InputLock.Leaves(0x09, true, false)); Assert.True(InputLock.Leaves(0x1B, false, true));
        Assert.False(InputLock.Leaves(0x09, false, false)); Assert.False(InputLock.Leaves(0x1B, false, false));
    }

    [Fact]
    public void App_rules_block_only_what_was_chosen()
    {
        var none = new AppRules();
        foreach (var key in new[] { 'P', 'S', 'O', 'C', 'V' }) Assert.False(InputLock.Forbidden(key, true, false, none));
        Assert.True(InputLock.Forbidden('P', true, false, none with { Print = true })); Assert.False(InputLock.Forbidden('P', false, false, none with { Print = true }));
        Assert.True(InputLock.Forbidden('V', true, false, none with { Clipboard = true })); Assert.True(InputLock.Forbidden(0x2D, false, true, none with { Clipboard = true }));
        Assert.False(InputLock.Forbidden('V', false, true, none with { Clipboard = true }));
        Assert.True(InputLock.Forbidden('O', true, false, none with { FileDialogs = true })); Assert.True(InputLock.Forbidden(0x7B, false, false, none with { DevTools = true }));
    }

    [Theory]
    [InlineData("gov.il", true)] [InlineData("a b.il", false)] [InlineData("https://gov.il", false)] [InlineData("x.il\" -Y", false)] [InlineData("gov", false)]
    public void Site_names(string site, bool ok) => Assert.Equal(ok, AdminView.IsSite(site));

    [WindowsFact]
    [SupportedOSPlatform("windows")]
    public void Windows_app_may_not_start_other_programs()
    {
        var cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        var app = new KioskApp(1, "x", cmd, "/k ping -n 60 127.0.0.1", PricingMode.Free, 0, true, new AppRules { OtherPrograms = true });
        var running = new WindowsLauncher().Launch(app);
        try
        {
            bool Ping() => running.ProcessIds.Any(id => { try { return Process.GetProcessById(id).ProcessName.Equals("ping", StringComparison.OrdinalIgnoreCase); } catch (ArgumentException) { return false; } });
            Assert.True(SpinWait.SpinUntil(Ping, 15000));
            using (var shell = Process.GetProcessesByName("cmd").First(p => running.ProcessIds.Contains(p.Id))) Assert.True(Protection.Shield(shell.Handle));
            Assert.True(SpinWait.SpinUntil(() => { AppGuard.Enforce(running, app); return !Ping(); }, 10000));
            Assert.False(running.HasExited); // the app itself goes on
        }
        finally { running.Kill(); }
        Assert.True(AppGuard.MayRun(@"C:\Apps\Word\helper.exe", @"C:\Apps\Word\word.exe", "")); Assert.False(AppGuard.MayRun(@"C:\Apps\Other\x.exe", @"C:\Apps\Word\word.exe", ""));
        Assert.True(AppGuard.MayRun(@"C:\Apps\Other\x.exe", @"C:\Apps\Word\word.exe", "y.exe, X.exe"));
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
        using var input = new InputLock { Rules = new AppRules { RightClick = true } };
    }
}
