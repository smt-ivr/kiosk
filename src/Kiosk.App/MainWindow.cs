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
    private static readonly TimeSpan IdleLimit = TimeSpan.FromMinutes(3);
    private readonly Store _store;
    private readonly IAppLauncher _launcher;
    private readonly TimeProvider _clock;
    private readonly bool _locked;
    private readonly AdminPassword _password;
    private readonly AttemptLimiter _codeLimiter, _adminLimiter;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private Session _session;
    private SessionBar? _bar;
    private long _lastInput;
    private bool _exitAllowed;
    private readonly Customers _customers;
    private Func<bool>? _typing; // whether someone is in the middle of signing in
    private Control? _home;

    public MainWindow(Store store, IAppLauncher launcher, TimeProvider clock, bool locked)
    {
        (_store, _launcher, _clock, _locked) = (store, launcher, clock, locked);
        _password = new AdminPassword(store);
        _customers = new Customers(store);
        _codeLimiter = new AttemptLimiter(clock);
        _adminLimiter = new AttemptLimiter(clock);
        Title = "קיוסק";
        FlowDirection = FlowDirection.RightToLeft;
        (Width, Height) = (1280, 800);
        if (locked)
        {
            WindowDecorations = WindowDecorations.None;
            WindowState = WindowState.FullScreen;
            Topmost = true;
            ShowInTaskbar = false;
        }
        _session = NewSession(null);
        _lastInput = clock.GetTimestamp();
        AddHandler(PointerMovedEvent, (_, _) => _lastInput = clock.GetTimestamp(), RoutingStrategies.Tunnel, true);
        AddHandler(KeyDownEvent, (_, _) => _lastInput = clock.GetTimestamp(), RoutingStrategies.Tunnel, true);
        Closing += (_, e) => { if (_locked && !_exitAllowed) e.Cancel = true; };
        Closed += (_, _) => { _timer.Stop(); _session.StopApp(); _bar?.Close(); };
        _timer.Tick += (_, _) => OnTick();
        _timer.Start();
        if (_password.IsSet) ShowHome(); else ShowFirstRun();
    }

    private Session NewSession(long? customer)
    {
        var s = new Session(_store, _launcher, _clock, customer);
        s.AppEnded += OnAppEnded;
        return s;
    }

    internal void OnTick()
    {
        _session.Tick();
        if (_session.Current != null) { _bar?.Refresh(); return; }
        // Show changes that the owner makes from another account, without erasing what a customer is typing.
        if (_store.ChangedElsewhere() && Content == _home && _home != null && _typing?.Invoke() != true) ShowHome();
        if (_password.IsSet && _clock.GetElapsedTime(_lastInput) > IdleLimit && (_session.CustomerId != null || Content != _home || _typing?.Invoke() == true)) Logout();
    }

    private void Logout()
    {
        _session = NewSession(null);
        _lastInput = _clock.GetTimestamp();
        ShowHome();
    }

    // ---- first run ----
    private void ShowFirstRun()
    {
        var one = new TextBox { PasswordChar = '●', PlaceholderText = "סיסמת מנהל" };
        var two = new TextBox { PasswordChar = '●', PlaceholderText = "הקלדה חוזרת" };
        var error = Ui.Text("", color: Ui.Danger);
        Content = Centered(Ui.Column(
            Ui.Text("הגדרה ראשונה", 26, true),
            Ui.Text($"בחרו סיסמת מנהל, לפחות {AdminPassword.MinLength} תווים. היא תידרש לניהול וליציאה מהקיוסק.", color: Ui.Muted),
            one, two, error,
            Ui.Row(Ui.Button("שמירה והמשך", () =>
            {
                if ((one.Text ?? "").Length < AdminPassword.MinLength) error.Text = "הסיסמה קצרה מדי.";
                else if (one.Text != two.Text) error.Text = "הסיסמאות אינן זהות.";
                else { _password.Set(one.Text!); ShowAdmin(); }
            }, true), Ui.Button("סגירה בלי להגדיר", Exit))));
    }

    // ---- customer screen ----
    internal void ShowHome(string message = "")
    {
        Topmost = _locked;
        var error = Ui.Text(message, 18, color: Ui.Danger);
        Control account;
        _typing = null;
        if (_session.CustomerId is { } id && _store.GetCustomer(id) is { } c)
            account = Ui.Row(Ui.Text($"{c.Name}   |   יתרה: {Ui.Money(_session.Balance)}", 20, true),
                Ui.Button("אזור אישי", () => ShowPersonalArea(), true), Ui.Button("יציאה", Logout));
        else
        {
            var login = new TextBox { PlaceholderText = CustomerPages.LoginHint(_customers.Mode), Width = 210, MaxLength = 16, Name = "Login" };
            var password = CustomerPages.Password("סיסמה");
            (password.Width, password.Name) = (150, "LoginPassword");
            void Login()
            {
                if (_codeLimiter.IsLocked) { error.Text = "יותר מדי ניסיונות. נסו שוב בעוד דקה."; return; }
                if (_customers.SignIn(login.Text ?? "", password.Text ?? "") is not { } found)
                {
                    _codeLimiter.Failed();
                    error.Text = "הפרטים אינם נכונים.";
                    return;
                }
                _codeLimiter.Succeeded();
                SignedIn(found);
            }
            login.KeyDown += (_, e) => { if (e.Key == Key.Enter) password.Focus(); };
            password.KeyDown += (_, e) => { if (e.Key == Key.Enter) Login(); };
            var row = Ui.Row(login, password, Ui.Button("כניסה", Login, true));
            if (_customers.SelfSignUp) row.Children.Add(Ui.Button("פתיחת חשבון", () => Content = Centered(CustomerPages.SignUp(_customers, SignedIn, () => ShowHome()))));
            _typing = () => !string.IsNullOrEmpty(login.Text) || !string.IsNullOrEmpty(password.Text);
            account = row;
        }

        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        DockPanel.SetDock(account, Dock.Right);
        header.Children.Add(account);
        header.Children.Add(Ui.Text(_store.GetSetting("title") ?? "ברוכים הבאים", 30, true));

        var tiles = new WrapPanel();
        foreach (var app in _store.GetApps(true)) tiles.Children.Add(Tile(app));
        if (tiles.Children.Count == 0) tiles.Children.Add(Ui.Text("עדיין לא הוגדרו תוכנות. מוסיפים אותן במסך הניהול.", 18, color: Ui.Muted));

        var admin = Ui.Button("ניהול", ShowAdminLogin);
        admin.HorizontalAlignment = HorizontalAlignment.Left;
        var root = new DockPanel { Margin = new Thickness(40, 28) };
        DockPanel.SetDock(header, Dock.Top); DockPanel.SetDock(error, Dock.Top); DockPanel.SetDock(admin, Dock.Bottom);
        root.Children.AddRange([header, error, admin, new ScrollViewer { Content = tiles, Margin = new Thickness(0, 16) }]);
        Content = _home = root;
    }

    private void SignedIn(Customer c)
    {
        _session = NewSession(c.Id);
        ShowHome();
    }

    private void ShowPersonalArea(string message = "") => Content =
        CustomerPages.PersonalArea(_store, _customers, _codeLimiter, _session.CustomerId!.Value, () => ShowHome(), message, ShowPersonalArea);

    private Button Tile(KioskApp app)
    {
        var letter = new Border
        {
            Width = 64, Height = 64, CornerRadius = new CornerRadius(14), Background = Ui.Accent, HorizontalAlignment = HorizontalAlignment.Center,
            Child = new TextBlock { Text = app.Name[..1], FontSize = 32, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        var name = Ui.Text(app.Name, 19, true);
        var price = Ui.Text(Ui.Price(app), 15, color: Ui.Muted);
        name.TextAlignment = price.TextAlignment = TextAlignment.Center;
        name.MaxLines = 2;
        var b = new Button
        {
            Width = 210, Height = 190, Margin = new Thickness(0, 0, 0, 18), Background = Brushes.White, BorderBrush = Ui.Line, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14), HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            Content = Ui.Column(letter, name, price), Tag = app,
        };
        b.Margin = new Thickness(9);
        b.Click += (_, _) => Launch(app);
        return b;
    }

    internal void Launch(KioskApp app)
    {
        if (app.Pricing != PricingMode.Free && _session.CustomerId == null) { ShowHome("כדי לפתוח תוכנה בתשלום יש להיכנס לחשבון."); return; }
        try { _session.Launch(app); }
        catch (InsufficientFundsException) { ShowHome("היתרה אינה מספיקה לפתיחת התוכנה."); return; }
        catch (Exception) { ShowHome("התוכנה לא נפתחה, והתשלום הוחזר. נא לפנות למפעיל."); return; }

        Topmost = false; // the app opens above this window, which stays behind it as the desktop
        Content = Centered(Ui.Column(
            Ui.Text(app.Name + " פועלת", 26, true),
            Ui.Button("חזרה לתוכנה", () => _session.ActivateApp(), true),
            Ui.Button("סיום וסגירת התוכנה", () => _session.StopApp())));
        _bar = new SessionBar(_session);
        _bar.Show();
        _bar.Refresh();
    }

    private void OnAppEnded(bool outOfFunds)
    {
        _bar?.Close();
        _bar = null;
        _lastInput = _clock.GetTimestamp();
        if (_locked) Activate();
        ShowHome(outOfFunds ? "היתרה הסתיימה והתוכנה נסגרה." : "");
    }

    // ---- admin ----
    private void ShowAdminLogin()
    {
        var box = new TextBox { PasswordChar = '●', PlaceholderText = "סיסמת מנהל", Name = "Password" };
        var error = Ui.Text("", color: Ui.Danger);
        void Enter()
        {
            if (_adminLimiter.IsLocked) { error.Text = "יותר מדי ניסיונות. נסו שוב בעוד דקה."; return; }
            if (!_password.Verify(box.Text ?? "")) { _adminLimiter.Failed(); error.Text = "הסיסמה שגויה."; return; }
            _adminLimiter.Succeeded();
            ShowAdmin();
        }
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) Enter(); };
        Content = Centered(Ui.Column(Ui.Text("כניסת מנהל", 26, true), box, error,
            Ui.Row(Ui.Button("כניסה", Enter, true), Ui.Button("ביטול", () => ShowHome()))));
        box.AttachedToVisualTree += (_, _) => box.Focus();
        box.Focus();
    }

    internal void ShowAdmin()
    {
        _session = NewSession(null);
        Content = new AdminView(this, _store, _password, _locked, Logout, Exit, File.Exists(Uninstaller) ? Uninstall : null,
            !_locked && OperatingSystem.IsWindows() && File.Exists(SetupScript) ? CreateKioskUser : null, Unlock);
    }

    private static string SetupScript => Path.Combine(AppContext.BaseDirectory, "setup-kiosk.ps1");

    /// <summary>Creates a locked Windows user that shares this data, then restarts on the shared data. Returns an error.</summary>
    private async Task<string> CreateKioskUser(string user)
    {
        if (!OperatingSystem.IsWindows()) return "";
        if (!AdminView.IsUserName(user)) return "שם המשתמש יכול להכיל עד 20 אותיות באנגלית וספרות.";
        var owner = System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value;
        IsEnabled = false; // nothing may change while the data is being copied
        var error = await RunElevated(SetupScript, $"-User {user} -Create -Owner {owner} -CopyFrom \"{Program.DatabaseDir}\"");
        IsEnabled = true;
        if (error != "") return error;
        System.Diagnostics.Process.Start(Environment.ProcessPath!, ["--ready", user]);
        Close();
        return "";
    }

    private static async Task<string> Unlock()
    {
        var error = await RunElevated(Path.Combine(AppContext.BaseDirectory, "rescue.ps1"), "-Action Desktop");
        return error != "" ? error : "הנעילה בוטלה. בכניסה הבאה המשתמש יקבל שולחן עבודה רגיל.";
    }

    private static async Task<string> RunElevated(string script, string arguments)
    {
        try
        {
            using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
                Arguments = $"-NoProfile -ExecutionPolicy Bypass -File \"{script}\" {arguments}",
                UseShellExecute = true, Verb = "runas", WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden,
            })!;
            await p.WaitForExitAsync();
            return p.ExitCode == 0 ? "" : "הפעולה נכשלה. ודאו שמשתמש הקיוסק אינו מנהל ואינו מחובר כעת.";
        }
        catch (System.ComponentModel.Win32Exception) { return "הפעולה לא התחילה. נדרש אישור של מנהל Windows."; }
    }

    private static string Uninstaller => Path.Combine(AppContext.BaseDirectory, "unins000.exe");

    /// <summary>Opens the Windows uninstaller, which asks for confirmation, closes this program and deletes everything. Returns an error or "".</summary>
    private string Uninstall()
    {
        Topmost = false; // otherwise the uninstaller would open behind the kiosk
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Uninstaller) { UseShellExecute = true, Verb = "runas" });
            return "";
        }
        catch (System.ComponentModel.Win32Exception)
        {
            Topmost = _locked;
            return "ההסרה לא התחילה. נדרש אישור של מנהל Windows.";
        }
    }

    private void Exit()
    {
        _exitAllowed = true;
        Close();
        Program.SignOutIfShell();
    }

    private static Control Centered(Control c)
    {
        var card = Ui.Card(c);
        (card.Width, card.HorizontalAlignment, card.VerticalAlignment) = (460, HorizontalAlignment.Center, VerticalAlignment.Center);
        return card;
    }
}

/// <summary>Small strip that stays above the running app and shows what is left.</summary>
sealed class SessionBar : Window
{
    private readonly Session _session;
    private readonly TextBlock _status = Ui.Text("", 16, true, Brushes.White);

    public SessionBar(Session session)
    {
        _session = session;
        FlowDirection = FlowDirection.RightToLeft;
        WindowDecorations = WindowDecorations.None;
        (Topmost, ShowInTaskbar, ShowActivated, CanResize) = (true, false, false, false);
        (Width, Height) = (460, 48);
        var end = Ui.Button("סיום", session.StopApp);
        end.Background = Brushes.White;
        end.Padding = new Thickness(16, 5);
        end.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(end, Dock.Right);
        Content = new DockPanel { Margin = new Thickness(14, 0), Children = { end, _status } };
        Closing += (_, _) => { if (_session.Current != null) _session.StopApp(); };
        Opened += (_, _) =>
        {
            if (Screens.Primary is { } s) Position = new PixelPoint(s.Bounds.X + (int)(s.Bounds.Width - Width * s.Scaling) / 2, s.Bounds.Y);
        };
    }

    public void Refresh()
    {
        var left = _session.TimeLeft;
        _status.Text = left is { } t ? $"זמן שנותר: {(int)t.TotalMinutes}:{t.Seconds:00}   יתרה: {Ui.Money(_session.Balance)}"
            : _session.CustomerId == null ? _session.Current?.Name ?? "" : "יתרה: " + Ui.Money(_session.Balance);
        var ending = left < TimeSpan.FromMinutes(2);
        if (ending) _status.Text += "   נא לשמור!";
        Background = ending ? Ui.Danger : Ui.Ink;
    }
}
