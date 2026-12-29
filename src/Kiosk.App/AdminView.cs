using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Kiosk.Core;

namespace Kiosk.App;

sealed class AdminView : UserControl
{
    private readonly Window _window;
    private readonly Store _store;
    private readonly AdminPassword _password;
    private readonly TabControl _tabs;

    public AdminView(Window window, Store store, AdminPassword password, Action done, Action exit, Func<string>? uninstall, Func<string, Task<string>>? createUser, Func<Task<string>> unlock)
    {
        (_window, _store, _password) = (window, store, password);
        _tabs = new TabControl();
        _tabs.Items.Add(new TabItem { Header = "תוכנות", Content = Apps() });
        _tabs.Items.Add(new TabItem { Header = "קודים", Content = Codes() });
        _tabs.Items.Add(new TabItem { Header = "דוח", Content = Report() });
        _tabs.Items.Add(new TabItem { Header = "הגדרות", Content = Settings(exit, uninstall, createUser, unlock) });
        _tabs.SelectionChanged += (_, e) => { if (e.Source == _tabs && _tabs.SelectedIndex == 2) ((TabItem)_tabs.Items[2]!).Content = Report(); };

        var back = Ui.Button("חזרה לקיוסק", done, true);
        DockPanel.SetDock(back, Dock.Right);
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 16), Children = { back, Ui.Text("ניהול", 28, true) } };
        DockPanel.SetDock(header, Dock.Top);
        Content = new DockPanel { Margin = new Thickness(40, 28), Children = { header, _tabs } };
    }

    internal int Tab { set => _tabs.SelectedIndex = value; }

    private static Control Scroll(params Control[] items)
    {
        var c = Ui.Column(items);
        c.Margin = new Thickness(0, 16, 0, 0);
        return new ScrollViewer { Content = c };
    }

    private static Control Line(Control info, params Control[] actions)
    {
        var row = Ui.Row(actions);
        DockPanel.SetDock(row, Dock.Right);
        var card = Ui.Card(new DockPanel { Children = { row, info } });
        card.Padding = new Thickness(18, 10);
        return card;
    }

    // ---- apps ----
    private Control Apps(KioskApp? edit = null, string message = "")
    {
        void Reload(KioskApp? e = null, string m = "") => ((TabItem)_tabs.Items[0]!).Content = Apps(e, m);
        var name = new TextBox { PlaceholderText = "שם התוכנה", Text = edit?.Name, Width = 200 };
        var path = new TextBox { PlaceholderText = @"C:\Program Files\...\app.exe", Text = edit?.Path, Width = 420, FlowDirection = Avalonia.Media.FlowDirection.LeftToRight };
        var arguments = new TextBox { PlaceholderText = "פרמטרים (לא חובה)", Text = edit?.Arguments, Width = 200 };
        var mode = new ComboBox { ItemsSource = new[] { "ללא תשלום", "תשלום לפי דקה", "תשלום לפתיחה" }, SelectedIndex = (int)(edit?.Pricing ?? PricingMode.PerMinute), Width = 170 };
        var price = new TextBox { PlaceholderText = "מחיר בש\"ח", Text = edit is { PriceAgorot: > 0 } ? Ui.Money(edit.PriceAgorot)[1..] : "", Width = 120 };
        var error = Ui.Text(message, color: Ui.Danger);

        async void Browse()
        {
            var files = await _window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "בחירת תוכנה", FileTypeFilter = [new FilePickerFileType("תוכנות") { Patterns = ["*.exe"] }],
            });
            if (files.Count > 0) path.Text = files[0].TryGetLocalPath();
        }

        void Save()
        {
            var pricing = (PricingMode)mode.SelectedIndex;
            var amount = pricing == PricingMode.Free ? 0 : Ui.ParseMoney(price.Text);
            var file = (path.Text ?? "").Trim().Trim('"');
            if (string.IsNullOrWhiteSpace(name.Text) || file == "") { error.Text = "יש למלא שם ומיקום."; return; }
            if (amount is not { } a || (a == 0 && pricing != PricingMode.Free)) { error.Text = "המחיר אינו תקין. לדוגמה: 0.50"; return; }
            if (!File.Exists(Environment.ExpandEnvironmentVariables(file))) { error.Text = "הקובץ לא נמצא."; return; }
            _store.SaveApp(new KioskApp(edit?.Id ?? 0, name.Text.Trim(), file, (arguments.Text ?? "").Trim(), pricing, a, edit?.Enabled ?? true));
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + Path.DirectorySeparatorChar;
            Reload(null, Path.GetFullPath(file).StartsWith(home, StringComparison.OrdinalIgnoreCase)
                ? "נשמר, אבל התוכנה מותקנת רק בחשבון שלכם ולא תיפתח אצל משתמש הקיוסק. התקינו אותה לכל המשתמשים במחשב." : "");
        }

        var buttons = Ui.Row(Ui.Button(edit == null ? "הוספה" : "שמירה", Save, true));
        if (edit != null) buttons.Children.Add(Ui.Button("ביטול", () => Reload()));
        var items = new List<Control>
        {
            Ui.Card(Ui.Column(Ui.Text(edit == null ? "הוספת תוכנה" : "עריכת תוכנה", 20, true),
                Ui.Row(name, path, Ui.Button("בחירה...", Browse)), Ui.Row(mode, price, arguments), error, buttons)),
        };
        foreach (var app in _store.GetApps())
            items.Add(Line(Ui.Text($"{app.Name}   |   {Ui.Price(app)}{(app.Enabled ? "" : "   |   מוסתרת")}"),
                Ui.Button("עריכה", () => Reload(app)),
                Ui.Button(app.Enabled ? "הסתרה" : "הצגה", () => { _store.SaveApp(app with { Enabled = !app.Enabled }); Reload(); }),
                Confirmed("מחיקה", () => { _store.DeleteApp(app.Id); Reload(); })));
        return Scroll([.. items]);
    }

    // ---- codes ----
    private Control Codes(string message = "")
    {
        void Reload(string m = "") => ((TabItem)_tabs.Items[1]!).Content = Codes(m);
        var amount = new TextBox { PlaceholderText = "סכום בש\"ח", Width = 140, Name = "Amount" };
        var count = new NumericUpDown { Value = 1, Minimum = 1, Maximum = 200, Increment = 1, FormatString = "0", Width = 140 };
        var info = Ui.Text(message, 18, true, Ui.Accent);

        void Create()
        {
            if (Ui.ParseMoney(amount.Text) is not (> 0 and var sum)) { info.Text = "הסכום אינו תקין."; return; }
            var n = (int)(count.Value ?? 1);
            var last = "";
            for (var i = 0; i < n; i++) last = _store.CreateVoucher(sum).Code;
            Reload(n == 1 ? $"נוצר קוד {last} בסך {Ui.Money(sum)}" : $"נוצרו {n} קודים");
        }

        async void Export()
        {
            var file = await _window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { SuggestedFileName = "codes.csv", DefaultExtension = "csv" });
            if (file == null) return;
            await using var stream = await file.OpenWriteAsync();
            await using var w = new StreamWriter(stream, new System.Text.UTF8Encoding(true));
            await w.WriteLineAsync("קוד,יתרה");
            // The ="..." form keeps Excel from dropping leading zeros.
            foreach (var v in _store.GetVouchers().Where(v => v.Active)) await w.WriteLineAsync($"=\"{v.Code}\",{Ui.Money(v.BalanceAgorot)[1..]}");
        }

        var items = new List<Control>
        {
            Ui.Card(Ui.Column(Ui.Text("יצירת קודים", 20, true),
                Ui.Row(amount, Ui.Text("כמות:"), count, Ui.Button("יצירה", Create, true), Ui.Button("ייצוא לקובץ", Export)), info)),
        };
        foreach (var v in _store.GetVouchers().Take(200))
        {
            var add = new TextBox { PlaceholderText = "סכום לטעינה", Width = 130 };
            items.Add(Line(Ui.Text($"{v.Code}   |   {Ui.Money(v.BalanceAgorot)}{(v.Active ? "" : "   |   חסום")}"), add,
                Ui.Button("טעינה", () =>
                {
                    if (Ui.ParseMoney(add.Text) is not (> 0 and var sum)) { info.Text = "הסכום אינו תקין."; return; }
                    _store.TopUp(v.Code, sum);
                    Reload($"נטענו {Ui.Money(sum)} לקוד {v.Code}");
                }),
                Ui.Button(v.Active ? "חסימה" : "שחרור", () => { _store.SetVoucherActive(v.Code, !v.Active); Reload(); })));
        }
        return Scroll([.. items]);
    }

    // ---- report ----
    private Control Report()
    {
        var today = DateTime.Today;
        Control Total(string label, DateTime since) => Ui.Card(Ui.Column(Ui.Text(label, color: Ui.Muted), Ui.Text(Ui.Money(_store.RevenueSince(since)), 26, true)));
        var items = new List<Control>
        {
            Ui.Row(Total("שימוש היום", today), Total("שימוש החודש", new DateTime(today.Year, today.Month, 1))),
            Ui.Text("פעולות אחרונות", 20, true),
        };
        foreach (var l in _store.GetLedger())
        {
            var kind = l.Kind switch { "load" => "טעינה", "refund" => "החזר", _ => "שימוש" };
            items.Add(Ui.Text($"{l.AtUtc.ToLocalTime():dd/MM/yyyy HH:mm}   |   {kind}   |   {Ui.Money(Math.Abs(l.AmountAgorot))}   |   קוד {l.Code}   {l.Note}"));
        }
        return Scroll([.. items]);
    }

    // ---- settings ----
    private Control Settings(Action exit, Func<string>? uninstall, Func<string, Task<string>>? createUser, Func<Task<string>> unlock)
    {
        var title = new TextBox { Text = _store.GetSetting("title") ?? "ברוכים הבאים", Width = 340, MaxLength = 60 };
        var old = new TextBox { PasswordChar = '●', PlaceholderText = "סיסמה נוכחית", Width = 220 };
        var fresh = new TextBox { PasswordChar = '●', PlaceholderText = "סיסמה חדשה", Width = 220 };
        var info = Ui.Text("", color: Ui.Accent);
        var items = new List<Control>
        {
            info,
            Ui.Card(Ui.Column(Ui.Text("כותרת מסך הלקוח", 20, true),
                Ui.Row(title, Ui.Button("שמירה", () => { _store.SetSetting("title", title.Text ?? ""); info.Text = "הכותרת נשמרה."; }, true)))),
            Ui.Card(Ui.Column(Ui.Text("שינוי סיסמת מנהל", 20, true),
                Ui.Row(old, fresh, Ui.Button("שינוי", () =>
                {
                    if (!_password.Verify(old.Text ?? "")) info.Text = "הסיסמה הנוכחית שגויה.";
                    else if ((fresh.Text ?? "").Length < AdminPassword.MinLength) info.Text = $"נדרשים לפחות {AdminPassword.MinLength} תווים.";
                    else { _password.Set(fresh.Text!); old.Text = fresh.Text = ""; info.Text = "הסיסמה שונתה."; }
                }, true)))),
            Confirmed("סגירת הקיוסק", exit),
        };
        if (createUser != null) items.Insert(1, UserCard(createUser, unlock));
        if (uninstall != null)
            items.Add(Ui.Card(Ui.Column(Ui.Text("הסרה מהמחשב", 20, true),
                Ui.Text("מוחקת את התוכנה, את כל הקודים והיתרות, את הדוחות ואת הגדרות הנעילה. משתמש Windows שהקיוסק יצר יימחק עם כל הקבצים שבו, אם אינו מחובר. אי אפשר לשחזר אותם. נדרשת הרשאת מנהל Windows.", color: Ui.Muted),
                Confirmed("הסרת הקיוסק מהמחשב", () => info.Text = uninstall()))));
        return Scroll([.. items]);
    }

    internal static bool IsUserName(string s) => System.Text.RegularExpressions.Regex.IsMatch(s, @"^[A-Za-z0-9_-]{1,20}\z");

    private static Control UserCard(Func<string, Task<string>> createUser, Func<Task<string>> unlock)
    {
        var name = new TextBox { Text = "kiosk", Width = 220, MaxLength = 20 };
        var result = Ui.Text("", color: Ui.Accent);
        var go = Ui.Button("יצירה ונעילה", async () =>
        {
            result.Text = "מכין את המשתמש...";
            result.Text = await createUser((name.Text ?? "").Trim());
        }, true);
        var free = Ui.Button("ביטול הנעילה", async () => result.Text = await unlock());
        return Ui.Card(Ui.Column(Ui.Text("משתמש Windows נעול לקיוסק", 20, true),
            Ui.Text("יוצר משתמש חדש בלי סיסמת Windows, או נועל משתמש קיים, שיראה רק את הקיוסק. הנתונים משותפים: ממשיכים לנהל תוכנות, קודים ודוחות מהחשבון הזה.", color: Ui.Muted),
            Ui.Row(name, go, free), result));
    }

    /// <summary>A button that acts only on a second click.</summary>
    private static Button Confirmed(string text, Action action)
    {
        var armed = false;
        Button b = null!;
        b = Ui.Button(text, () =>
        {
            if (armed) { (armed, b.Content) = (false, text); action(); return; }
            armed = true;
            b.Content = "לחצו שוב לאישור";
            b.Foreground = Ui.Danger;
        });
        b.HorizontalAlignment = HorizontalAlignment.Left;
        return b;
    }
}
