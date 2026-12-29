using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Kiosk.Core;

namespace Kiosk.App;

public sealed class MainWindow : Window
{
    private readonly IBackend _backend;
    private readonly Store? _store; // null on the screen of a locked user, which is managed from the owner's account
    private readonly IAppLauncher _launcher, _room = new RoomLauncher();
    private readonly TimeProvider _clock;
    private readonly ScreenMode _mode;
    private readonly InputLock? _input;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) }, _guard = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private readonly List<Window> _covers = [];
    private readonly TextBlock _time = Ui.Text("", 20, true, Brushes.White);
    private KioskInfo _info = new(true, new KioskOptions(), LoginMode.Either, false, []);
    private Customer? _customer;
    private KioskApp? _app;
    private IRunningApp? _running;
    private SessionBar? _bar;
    private Func<bool>? _typing; // whether someone is in the middle of signing in
    private Control? _home;
    private long _lastInput, _stamp = -1;
    private bool _exitAllowed, _connecting;

    private bool Locked => _mode != ScreenMode.Window;

    public MainWindow(IBackend backend, Store? store, IAppLauncher launcher, TimeProvider clock, ScreenMode mode, InputLock? input)
    {
        (_backend, _store, _launcher, _clock, _mode, _input) = (backend, store, launcher, clock, mode, input);
        Title = "קיוסק";
        FlowDirection = FlowDirection.RightToLeft;
        (Width, Height, MinWidth, MinHeight) = (1280, 800, 800, 560);
        if (Locked)
        {
            WindowDecorations = WindowDecorations.None;
            WindowState = WindowState.FullScreen;
            Topmost = true;
            ShowInTaskbar = false;
            Opened += (_, _) => Cover(true);
        }
        _lastInput = clock.GetTimestamp();
        AddHandler(PointerMovedEvent, (_, _) => _lastInput = clock.GetTimestamp(), RoutingStrategies.Tunnel, true);
        AddHandler(KeyDownEvent, (_, _) => _lastInput = clock.GetTimestamp(), RoutingStrategies.Tunnel, true);
        Closing += (_, e) => { if (Locked && !_exitAllowed && e.CloseReason != WindowCloseReason.OSShutdown) e.Cancel = true; };
        Closed += (_, _) => { _timer.Stop(); if (_app != null) Finish(EndReason.None, false); Dispatcher.UIThread.UnhandledException -= OnError; Cover(false); };
        // Any request can find the service restarting, for example during an update.
        Dispatcher.UIThread.UnhandledException += OnError;
        _timer.Tick += (_, _) => OnTick();
        _timer.Start();
        _guard.Tick += (_, _) => { if (OperatingSystem.IsWindows() && _running != null && _app != null) AppGuard.Enforce(_running, _app); };
        try { ShowHome(); }
        catch (BackendUnavailableException) { ShowConnecting(); }
    }

    private void OnError(object? sender, DispatcherUnhandledExceptionEventArgs e)
    {
        if (e.Exception is not BackendUnavailableException) return;
        e.Handled = true;
        ShowConnecting();
    }

    internal void OnTick()
    {
        _time.Text = DateTime.Now.ToString("HH:mm");
        if (OperatingSystem.IsWindows() && Program.Mode != ScreenMode.Window && !Program.Client && Protection.Closed is { } closed) TaskManagerClosed(closed);
        Usage u;
        try { u = _backend.Tick(); }
        catch (BackendUnavailableException) { if (!_connecting) ShowConnecting(); return; }
        if (_connecting) { _connecting = false; ShowHome(); }
        if (u.Order is { } order && Obey(order)) return;
        if (_app != null)
        {
            if (!u.Running) Finish(u.Ended, true);
            else if (_running!.HasExited) Finish(EndReason.None, false);
            else _bar?.Refresh(u);
            return;
        }
        // Show changes that the owner makes from another account, without erasing what a customer is typing.
        if (u.Stamp != _stamp && Content == _home && _typing?.Invoke() != true) ShowHome();
        _stamp = u.Stamp;
        if (_info.Ready && _clock.GetElapsedTime(_lastInput) > TimeSpan.FromMinutes(Math.Max(1, _info.Options.IdleMinutes))
            && (_customer != null || Content != _home || _typing?.Invoke() == true)) SignOut();
    }

    private int _closed, _attempts;

    /// <summary>Tells the customer that Task Manager was closed, and warns from the third time. Counted again for each customer.</summary>
    internal void TaskManagerClosed(int total)
    {
        if (total <= _closed) return;
        _attempts += total - _closed;
        _closed = total;
        if (_attempts < 3) MessageWindow.Open("מנהל המשימות אינו זמין במחשב הזה, ולכן הוא נסגר.", "שימו לב", false, TimeSpan.FromSeconds(6));
        else MessageWindow.Open($"ניסית לפתוח את מנהל המשימות {_attempts} פעמים. הפעולה אסורה במחשב הזה. נא להפסיק.", "אזהרה", true);
    }

    /// <summary>Does what the owner asked from the site. True when the screen has changed.</summary>
    private bool Obey(Order order)
    {
        switch (order.Kind)
        {
            case OrderKind.Message: MessageWindow.Open(order.Text); return false;
            case OrderKind.End: if (_app != null) Finish(EndReason.None, false); else SignOut(); return true;
            case OrderKind.Exit: Exit(); return true;
            case OrderKind.Free when _app == null && _mode == ScreenMode.Room:
                Launch(_info.Options.RoomApp with { Pricing = PricingMode.Free, PriceAgorot = 0 });
                return true;
            default: return false;
        }
    }

    private void SignOut()
    {
        _attempts = 0;
        _backend.SignOut();
        _customer = null;
        _lastInput = _clock.GetTimestamp();
        ShowHome();
    }

    // ---- shared layout ----
    private Control Screen(Control body, Control? corner = null)
    {
        var o = _info.Options;
        _time.IsVisible = o.Clock;
        (_time.Parent as Panel)?.Children.Remove(_time);
        var names = new StackPanel { Spacing = 2, Children = { Ui.Text(o.Title, 32, true, Brushes.White) } };
        if (o.Subtitle != "") names.Children.Add(Ui.Text(o.Subtitle, 16, color: Ui.Pale));
        var end = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14 };
        if (corner != null) end.Children.Add(corner);
        end.Children.Add(_time);
        _time.Text = DateTime.Now.ToString("HH:mm");
        var header = Ui.Ends(names, end);
        header.Margin = new Thickness(40, 28, 40, 12);
        DockPanel.SetDock(header, Dock.Top);
        return new Border { Background = Ui.Backdrop, Child = new DockPanel { Children = { header, body } } };
    }

    private static Border Panel(Control c, double width = 400)
    {
        var card = Ui.Card(c, 30);
        (card.Width, card.HorizontalAlignment, card.VerticalAlignment, card.Margin) = (width, HorizontalAlignment.Center, VerticalAlignment.Center, new Thickness(20));
        card.CornerRadius = new CornerRadius(22);
        card.BoxShadow = BoxShadows.Parse("0 20 50 0 #60000000");
        return card;
    }

    private static Control Center(Control c, double width = 400) => new ScrollViewer { Content = Panel(c, width) };

    private void ShowConnecting()
    {
        _connecting = true;
        _customer = null;
        if (_app != null) { _app = null; CloseRunning(); }
        Content = Screen(Center(Ui.Column(Ui.Text("הקיוסק נטען...", 24, true), Ui.Text("אם זה נמשך יותר מדקה, נא לפנות למפעיל.", color: Ui.Muted))));
    }

    // ---- first run ----
    private void ShowFirstRun()
    {
        if (_store == null) { Content = Screen(Center(Ui.Text("הקיוסק עדיין לא הוגדר. מגדירים אותו מהחשבון של המנהל.", 18))); return; }
        var one = CustomerPages.Password("סיסמת מנהל");
        var two = CustomerPages.Password("הקלדה חוזרת");
        var error = Ui.Text("", color: Ui.Danger);
        Content = Screen(Center(Ui.Column(
            Ui.Icon(Ui.Lock, 40, Ui.Accent), Ui.Text("הגדרה ראשונה", 26, true),
            Ui.Text($"בחרו סיסמת מנהל, לפחות {AdminPassword.MinLength} תווים. היא תידרש לניהול וליציאה מהקיוסק.", color: Ui.Muted),
            one, two, error,
            Ui.Row(Ui.Button("שמירה והמשך", () =>
            {
                if ((one.Text ?? "").Length < AdminPassword.MinLength) error.Text = "הסיסמה קצרה מדי.";
                else if (one.Text != two.Text) error.Text = "הסיסמאות אינן זהות.";
                else { new AdminPassword(_store).Set(one.Text!); _info = _backend.Info(); ShowAdmin(); }
            }, true), Ui.Button("סגירה", Exit)))));
    }

    // ---- customer screen ----
    internal void ShowHome(string message = "")
    {
        _info = _backend.Info();
        Ui.SetAccent(_info.Options.Accent);
        if (!_info.Ready) { ShowFirstRun(); return; }
        Topmost = Locked;
        _typing = null;
        _customer = _customer == null ? null : _backend.Me();

        var room = _mode == ScreenMode.Room || _mode == ScreenMode.Window && _info.Options.Room;
        var notice = Ui.Text(message, 17, true, Brushes.White);
        (notice.IsVisible, notice.Margin, notice.HorizontalAlignment) = (message != "", new Thickness(40, 0), HorizontalAlignment.Center);
        Control? corner = null;
        if (_customer is { } c)
            corner = Ui.Row(new Border
                {
                    Background = Brush.Parse("#26FFFFFF"), CornerRadius = new CornerRadius(10), Padding = new Thickness(16, 9),
                    Child = Ui.Text($"{c.Name}   ·   {Ui.Money(c.BalanceAgorot)}", 16, true, Brushes.White),
                },
                Ui.Button("אזור אישי", () => ShowPersonalArea(), true), Ui.Button("יציאה", SignOut, look: "glass"));

        Control body;
        if (room) body = _customer == null ? new ScrollViewer { Content = Panel(LoginForm(notice)) } : RoomStart(_customer);
        else
        {
            var tiles = new WrapPanel { ItemSpacing = 18, LineSpacing = 18, HorizontalAlignment = HorizontalAlignment.Center };
            foreach (var app in _info.Apps) tiles.Children.Add(Tile(app));
            if (tiles.Children.Count == 0) tiles.Children.Add(Ui.Text("עדיין לא הוגדרו תוכנות.", 18, color: Brushes.White));
            var list = new ScrollViewer { Content = new Border { Padding = new Thickness(30, 24), Child = tiles } };
            if (_customer != null) body = list;
            else
            {
                var form = Panel(LoginForm(notice), 340);
                DockPanel.SetDock(form, Dock.Left); // the right side, in a right-to-left window
                body = new DockPanel { Children = { form, list } };
            }
        }
        DockPanel.SetDock(notice, Dock.Top);
        var admin = Ui.Button("ניהול", ShowAdminLogin, look: "glass");
        (admin.HorizontalAlignment, admin.Margin, admin.FontSize) = (HorizontalAlignment.Right, new Thickness(40, 0, 40, 22), 13);
        DockPanel.SetDock(admin, Dock.Bottom);
        Content = _home = Screen(new DockPanel { Children = { notice, admin, body } }, corner);
    }

    private Control LoginForm(TextBlock notice)
    {
        var login = new TextBox { PlaceholderText = CustomerPages.LoginHint(_info.Login), MaxLength = 16, Name = "Login" };
        var password = CustomerPages.Password("סיסמה");
        password.Name = "LoginPassword";
        void Login()
        {
            try
            {
                if (_backend.SignIn(login.Text ?? "", password.Text ?? "") is { } found) { _customer = found; ShowHome(); return; }
                notice.Text = "הפרטים אינם נכונים.";
            }
            catch (TooManyAttemptsException) { notice.Text = CustomerPages.Attempts; }
            notice.IsVisible = true;
        }
        login.KeyDown += (_, e) => { if (e.Key == Key.Enter) password.Focus(); };
        password.KeyDown += (_, e) => { if (e.Key == Key.Enter) Login(); };
        _typing = () => !string.IsNullOrEmpty(login.Text) || !string.IsNullOrEmpty(password.Text);
        var enter = Ui.Button("כניסה", Login, true);
        enter.HorizontalAlignment = HorizontalAlignment.Stretch;
        var form = Ui.Column(Ui.Icon(Ui.Person, 44, Ui.Accent), Ui.Text("כניסה לחשבון", 24, true), login, password, enter);
        if (_info.SelfSignUp)
        {
            var open = Ui.Button("פתיחת חשבון", ShowSignUp);
            open.HorizontalAlignment = HorizontalAlignment.Stretch;
            form.Children.Add(open);
        }
        return form;
    }

    private void ShowSignUp()
    {
        var (fields, submit) = CustomerPages.NewAccount(_info.Login, true, _backend.SignUp);
        Content = Screen(Center(Ui.Column(Ui.Text("פתיחת חשבון", 26, true), fields,
            Ui.Row(Ui.Button("פתיחת חשבון", () => { if (submit() is { } c) { _customer = c; ShowHome(); } }, true), Ui.Button("ביטול", () => ShowHome())))));
    }

    private void ShowPersonalArea(string message = "")
    {
        if (_backend.Me() is not { } c) { SignOut(); return; }
        _customer = c;
        Content = new Border { Background = Ui.Backdrop, Child = CustomerPages.PersonalArea(_backend, c, () => ShowHome(), message, ShowPersonalArea) };
    }

    private Control RoomStart(Customer c)
    {
        var app = _info.Options.RoomApp;
        var time = app.Pricing == PricingMode.Free ? "השימוש ללא תשלום" : $"{Ui.Price(app)}, והיתרה מספיקה ל-{c.BalanceAgorot / app.PriceAgorot} דקות";
        var start = Ui.Button("התחלת שימוש", () => Launch(app), true);
        (start.FontSize, start.Padding, start.HorizontalAlignment) = (22, new Thickness(40, 16), HorizontalAlignment.Stretch);
        return Center(Ui.Column(Ui.Icon(Ui.Monitor, 64, Ui.Accent), Ui.Text("המחשב מוכן", 28, true), Ui.Text(time, 16, color: Ui.Muted), start,
            Ui.Text("בסיום ייסגרו כל התוכנות שפתחת. כדאי לשמור את העבודה, ולצאת מחשבונות באתרים.", 14, color: Ui.Muted)), 440);
    }

    private Button Tile(KioskApp app)
    {
        var name = Ui.Text(app.Name, 17, true);
        var price = Ui.Text(Ui.Price(app), 14, color: Ui.Muted);
        name.TextAlignment = price.TextAlignment = TextAlignment.Center;
        name.MaxLines = 2;
        var b = new Button { Width = 190, Height = 190, CornerRadius = new CornerRadius(20), Content = Ui.Column(AppIcons.For(app, 72), name, price), Tag = app };
        b.Classes.Add("tile");
        b.Click += (_, _) => Launch(app);
        return b;
    }

    // ---- running an app or the whole computer ----
    internal void Launch(KioskApp app)
    {
        var room = app.Id == 0;
        if (room && !Locked) { ShowHome("חדר מחשבים פועל רק במסך נעול. מפעילים אותו בניהול, בהגדרות."); return; }
        if (app.Pricing != PricingMode.Free && _customer == null) { ShowHome("כדי לפתוח תוכנה בתשלום יש להיכנס לחשבון."); return; }
        try { app = _backend.Start(app.Id); }
        catch (InsufficientFundsException) { ShowHome("היתרה אינה מספיקה."); return; }
        try { _running = (room ? _room : _launcher).Launch(app); }
        catch (Exception e) when (e is not BackendUnavailableException) { _backend.Stop(true); ShowHome("התוכנה לא נפתחה, והתשלום הוחזר. נא לפנות למפעיל."); return; }
        _app = app;

        if (OperatingSystem.IsWindows() && _input != null) (_input.Rules, _input.System) = (app.Rules, Locked && !room);
        if (app.Rules != null && !room) _guard.Start();
        Topmost = false; // the app opens above this window, which stays behind it as the desktop
        Content = Screen(Center(Ui.Column(
            AppIcons.For(app, 72), Ui.Text(app.Name + " פועלת", 24, true),
            Ui.Button("חזרה לתוכנה", () => _running?.Activate(), true),
            Ui.Button("סיום וסגירת התוכנה", () => Finish(EndReason.None, false)))));
        if (room) { Cover(false); Hide(); }
        _bar = new SessionBar(app, _info.Options.WarnMinutes, _customer != null, () => Finish(EndReason.None, false));
        _bar.Show();
        _bar.Refresh(_backend.Tick());
    }

    /// <summary>Ended by the service: it has already stopped charging.</summary>
    private void Finish(EndReason reason, bool byService)
    {
        var room = _app?.Id == 0;
        _app = null;
        CloseRunning();
        if (!byService) _backend.Stop(false);
        if (_exitAllowed) return;
        _lastInput = _clock.GetTimestamp();
        var message = reason switch { EndReason.Funds => "היתרה הסתיימה.", EndReason.Limit => "הזמן המרבי הסתיים.", _ => "" };
        if (room) { _backend.SignOut(); _customer = null; _attempts = 0; } // the next customer finds a clean sign-in screen
        ShowHome(message);
        if (Locked) Activate();
    }

    private void CloseRunning()
    {
        _guard.Stop();
        if (OperatingSystem.IsWindows() && _input != null) (_input.Rules, _input.System) = (null, Locked);
        if (!IsVisible && !_exitAllowed)
        {
            Show();
            WindowState = WindowState.FullScreen;
        }
        Topmost = Locked;
        if (Locked && !_exitAllowed) Cover(true);
        var app = _running;
        _running = null;
        _bar?.End();
        _bar = null;
        app?.Kill();
    }

    /// <summary>Blank windows over the other monitors while the computer is locked.</summary>
    private void Cover(bool on)
    {
        foreach (var w in _covers) w.Close();
        _covers.Clear();
        if (!on) return;
        foreach (var s in Screens.All.Where(s => !s.IsPrimary))
        {
            var w = new Window { WindowDecorations = WindowDecorations.None, Topmost = true, ShowInTaskbar = false, ShowActivated = false, CanResize = false,
                Background = Ui.Night, Position = s.Bounds.Position, Width = s.Bounds.Width / s.Scaling, Height = s.Bounds.Height / s.Scaling };
            _covers.Add(w);
            w.Show();
        }
    }

    // ---- admin ----
    private void ShowAdminLogin()
    {
        var box = CustomerPages.Password("סיסמת מנהל");
        box.Name = "Password";
        var error = Ui.Text("", color: Ui.Danger);
        void Enter(bool leave = false)
        {
            try
            {
                if (!_backend.VerifyAdmin(box.Text ?? "")) { error.Text = "הסיסמה שגויה."; return; }
                if (leave) Exit(); else if (_store != null) ShowAdmin(); else ShowLeave();
            }
            catch (TooManyAttemptsException) { error.Text = CustomerPages.Attempts; }
        }
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) Enter(); };
        Content = Screen(Center(Ui.Column(Ui.Icon(Ui.Lock, 40, Ui.Accent), Ui.Text("כניסת מנהל", 26, true), box, error,
            Locked && _store != null
                ? Ui.Row(Ui.Button("כניסה", () => Enter(), true), Ui.Button("יציאה מהנעילה", () => Enter(true)), Ui.Button("ביטול", () => ShowHome()))
                : Ui.Row(Ui.Button("כניסה", () => Enter(), true), Ui.Button("ביטול", () => ShowHome())))));
        box.AttachedToVisualTree += (_, _) => box.Focus();
        box.Focus();
    }

    private void ShowLeave() => Content = Screen(Center(Ui.Column(Ui.Text("יציאה מהקיוסק", 26, true),
        Ui.Text("תוכנות, לקוחות והגדרות מנהלים מהחשבון שלכם ב-Windows. היציאה חוזרת למסך הכניסה של Windows.", color: Ui.Muted),
        Ui.Row(Ui.Button("יציאה ל-Windows", Exit, true), Ui.Button("ביטול", () => ShowHome())))));

    internal void ShowAdmin(int page = 0)
    {
        _backend.SignOut();
        _customer = null;
        var installed = OperatingSystem.IsWindows() && File.Exists(Script("setup-kiosk.ps1"));
        Content = new AdminView(this, _store!, new AdminActions(SignOut, Exit)
        {
            Uninstall = File.Exists(Uninstaller) ? Uninstall : null,
            CreateUser = installed && !Locked ? CreateKioskUser : null,
            Unlock = installed && !Locked ? () => RunElevated("rescue.ps1", "-Action Desktop") : null,
            LockHere = installed && !Locked ? LockHere : null,
            ApplySites = installed && !Locked ? s => RunElevated("web-policy.ps1", $"-Sites \"{s}\"") : null,
            CanUpdate = OperatingSystem.IsWindows() && !Locked,
        }, page);
    }

    private void Exit()
    {
        _exitAllowed = true;
        Close();
        Program.SignOutIfLockedUser();
    }

    private static string Script(string name) => Path.Combine(AppContext.BaseDirectory, name);
    private static string Uninstaller => Script("unins000.exe");

    /// <summary>
    /// Locks this Windows account: lock-here.ps1 closes Task Manager whenever it opens, and this program starts again as
    /// the locked screen. Returns an error.
    /// </summary>
    private async Task<string> LockHere(bool room)
    {
        if (!OperatingSystem.IsWindows()) return "";
        const string refused = "הנעילה לא התחילה. נדרש אישור של מנהל Windows.";
        try
        {
            using var p = Process.Start(Elevated("lock-here.ps1", ""))!;
            // It goes on running for as long as the screen is locked.
            for (var i = 0; Protection.Closed == null; i++)
            {
                if (i == 120 || p.HasExited) return refused;
                await Task.Delay(250);
            }
        }
        catch (System.ComponentModel.Win32Exception) { return refused; }
        Process.Start(Environment.ProcessPath!, [room ? "--room" : "--kiosk", "--reopened"]);
        Close();
        return "";
    }

    /// <summary>Opens the Windows uninstaller, which asks for confirmation, closes this program and deletes everything. Returns an error or "".</summary>
    private string Uninstall()
    {
        Topmost = false; // otherwise the uninstaller would open behind the kiosk
        try
        {
            Process.Start(new ProcessStartInfo(Uninstaller) { UseShellExecute = true, Verb = "runas" });
            return "";
        }
        catch (System.ComponentModel.Win32Exception)
        {
            Topmost = Locked;
            return "ההסרה לא התחילה. נדרש אישור של מנהל Windows.";
        }
    }

    /// <summary>Creates a locked Windows user, moves the data to the protected folder and restarts on it. Returns an error.</summary>
    private async Task<string> CreateKioskUser(string user, bool room)
    {
        if (!OperatingSystem.IsWindows()) return "";
        if (!AdminView.IsUserName(user)) return "שם המשתמש יכול להכיל עד 20 אותיות באנגלית וספרות.";
        var owner = System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value;
        IsEnabled = false; // nothing may change while the data is being copied
        var error = await RunElevated("setup-kiosk.ps1", $"-User {user} -Create -Mode {(room ? "Room" : "Apps")} -Owner {owner} -CopyFrom \"{Program.DatabaseDir}\"");
        IsEnabled = true;
        if (error != "") return error;
        Process.Start(Environment.ProcessPath!, ["--ready", user]);
        Close();
        return "";
    }

    private static ProcessStartInfo Elevated(string script, string arguments) => new()
    {
        FileName = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
        Arguments = $"-NoProfile -ExecutionPolicy Bypass -File \"{Script(script)}\" {arguments}",
        UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden,
    };

    private static async Task<string> RunElevated(string script, string arguments)
    {
        try
        {
            using var p = Process.Start(Elevated(script, arguments))!;
            await p.WaitForExitAsync();
            return p.ExitCode == 0 ? "" : p.ExitCode == 5 ? "עדיין אין משתמש קיוסק נעול. קודם לוחצים על \"יצירה ונעילה\"." : "הפעולה נכשלה. ודאו שמשתמש הקיוסק אינו מנהל ואינו מחובר כעת.";
        }
        catch (System.ComponentModel.Win32Exception) { return "הפעולה לא התחילה. נדרש אישור של מנהל Windows."; }
    }
}

/// <summary>A message above everything. Only the newest one is shown.</summary>
static class MessageWindow
{
    private static Window? _open;

    public static void Open(string text, string title = "הודעה מהמפעיל", bool warning = false, TimeSpan? closeAfter = null)
    {
        _open?.Close();
        var w = new Window { Title = "הודעה", FlowDirection = FlowDirection.RightToLeft, Topmost = true, ShowInTaskbar = false, CanResize = false,
            SizeToContent = SizeToContent.WidthAndHeight, WindowStartupLocation = WindowStartupLocation.CenterScreen, WindowDecorations = WindowDecorations.None, Background = warning ? Ui.Danger : Ui.Night };
        var message = Ui.Text(text, 22, true, Brushes.White);
        message.MaxWidth = 560;
        w.Content = new Border { Padding = new Thickness(36), Child = Ui.Column(Ui.Text(title, 15, true, warning ? Brushes.White : Ui.Pale), message, Ui.Button("סגירה", w.Close, true)) };
        _open = w;
        w.Closed += (_, _) => { if (_open == w) _open = null; };
        w.Show();
        if (closeAfter is { } time) DispatcherTimer.RunOnce(w.Close, time);
    }
}

/// <summary>Small strip that stays above the running app and shows what is left. It can be dragged aside.</summary>
sealed class SessionBar : Window
{
    private readonly TextBlock _status = Ui.Text("", 16, true, Brushes.White);
    private readonly Border _frame = new() { CornerRadius = new CornerRadius(0, 0, 14, 14), Padding = new Thickness(16, 0) };
    private readonly KioskApp _app;
    private readonly int _warn;
    private readonly bool _account;
    private bool _ended;

    public SessionBar(KioskApp app, int warnMinutes, bool account, Action stop)
    {
        (_app, _warn, _account) = (app, warnMinutes, account);
        FlowDirection = FlowDirection.RightToLeft;
        WindowDecorations = WindowDecorations.None;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        Background = Brushes.Transparent;
        (Topmost, ShowInTaskbar, ShowActivated, CanResize) = (true, false, false, false);
        (Width, Height) = (480, 50);
        var end = Ui.Button("סיום", stop);
        end.Padding = new Thickness(18, 5);
        _frame.Child = Ui.Ends(_status, end);
        Content = _frame;
        PointerPressed += (_, e) => BeginMoveDrag(e);
        Closing += (_, e) => { if (!_ended) e.Cancel = true; };
        Opened += (_, _) =>
        {
            if (Screens.Primary is { } s) Position = new PixelPoint(s.Bounds.X + (int)(s.Bounds.Width - Width * s.Scaling) / 2, s.Bounds.Y);
        };
    }

    public void End() { _ended = true; Close(); }

    public void Refresh(Usage u)
    {
        var parts = new List<string>();
        if (u.SecondsLeft is { } left) parts.Add("נשארו " + Ui.Duration(left)); else parts.Add(_app.Name);
        if (_account) parts.Add("יתרה " + Ui.Money(u.Balance));
        var ending = u.SecondsLeft < _warn * 60;
        if (ending) parts.Add("נא לשמור!");
        _status.Text = string.Join("   ·   ", parts);
        _frame.Background = ending ? Ui.Danger : Ui.Night;
    }
}
