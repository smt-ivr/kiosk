using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Kiosk.Core;

namespace Kiosk.App;

/// <summary>What the management screen may ask of the window around it. Null means not available here.</summary>
sealed record AdminActions(Action Done, Action Exit)
{
    public Func<string>? Uninstall { get; init; }
    public Func<string, bool, Task<string>>? CreateUser { get; init; }
    public Func<Task<string>>? Unlock { get; init; }
    public Func<bool, Task<string>>? LockHere { get; init; }
    public Func<string, Task<string>>? ApplySites { get; init; }
    public bool CanUpdate { get; init; }
}

sealed class AdminView : UserControl
{
    private readonly Window _window;
    private readonly Store _store;
    private readonly AdminActions _actions;
    private readonly AdminPassword _password;
    private readonly Customers _customers;
    private readonly ContentControl _body = new();
    private readonly List<Button> _nav = [];

    public AdminView(Window window, Store store, AdminActions actions, int page = 0)
    {
        (_window, _store, _actions) = (window, store, actions);
        (_password, _customers) = (new AdminPassword(store), new Customers(store));

        var menu = new StackPanel { Spacing = 4 };
        var title = Ui.Text("ניהול הקיוסק", 20, true, Brushes.White);
        title.Margin = new Thickness(14, 6, 14, 20);
        menu.Children.Add(title);
        foreach (var (name, icon) in new[] { ("ראשי", Ui.Home), ("תוכנות", Ui.Apps), ("לקוחות", Ui.Person), ("קופונים", Ui.Ticket), ("דוח", Ui.Chart), ("הגדרות", Ui.Tune) })
        {
            var index = _nav.Count;
            var b = Ui.Button(name, () => Go(index), look: "nav");
            b.Tag = name;
            b.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { Ui.Icon(icon, 20, Ui.Pale), Ui.Text(name, 16, true, Ui.Pale) } };
            (b.HorizontalAlignment, b.HorizontalContentAlignment, b.Padding) = (HorizontalAlignment.Stretch, HorizontalAlignment.Left, new Thickness(14, 12));
            _nav.Add(b);
            menu.Children.Add(b);
        }
        var back = Ui.Button("חזרה לקיוסק", actions.Done, true);
        back.HorizontalAlignment = HorizontalAlignment.Stretch;
        DockPanel.SetDock(back, Dock.Bottom);
        var side = new Border { Background = Ui.Night, Width = 220, Padding = new Thickness(14, 22), Child = new DockPanel { Children = { back, menu } } };
        DockPanel.SetDock(side, Dock.Left); // the right side, in a right-to-left window
        Content = new DockPanel { Background = Ui.Page, Children = { side, _body } };
        Go(page);
    }

    internal void Go(int page)
    {
        for (var i = 0; i < _nav.Count; i++) _nav[i].Background = i == page ? Ui.Accent : Brushes.Transparent;
        _body.Content = page switch { 1 => Apps(), 2 => CustomerList(), 3 => Coupons(), 4 => Report(), 5 => Settings(), _ => Dashboard() };
    }

    private void Show(Control c) => _body.Content = c;

    private static Control Page(string title, params Control[] items)
    {
        var c = Ui.Column(Ui.Text(title, 28, true));
        c.Children.AddRange(items);
        (c.Margin, c.Spacing, c.MaxWidth) = (new Thickness(32, 26), 18, 1100);
        return new ScrollViewer { Content = c };
    }

    private static Border Item(Control info, params Control[] actions) => Ui.Card(Ui.Ends(info, Actions(actions)), 14);

    private static StackPanel Actions(Control[] items)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        p.Children.AddRange(items);
        return p;
    }

    private static Control Two(string main, string detail) => new StackPanel { Spacing = 2, Children = { Ui.Text(main, 16, true), Ui.Text(detail, 13, color: Ui.Muted) } };

    private static string Ids(Customer c) => string.Join("  ·  ", new[] { c.NationalId, c.Phone }.Where(x => x != null)) + (c.Active ? "" : "  ·  חסום");

    // ---- main page ----
    private Control Dashboard()
    {
        var today = DateTime.Today;
        Control Number(string label, string value, string icon) => Ui.Card(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, MinWidth = 190, Children =
            { Ui.Icon(icon, 30, Ui.Accent), new StackPanel { Children = { Ui.Text(label, 14, color: Ui.Muted), Ui.Text(value, 26, true) } } } });
        var page = Ui.Row(
            Number("שימוש היום", Ui.Money(_store.RevenueSince(today)), Ui.Monitor), Number("נטען היום", Ui.Money(_store.LoadedSince(today)), Ui.Ticket),
            Number("שימוש החודש", Ui.Money(_store.RevenueSince(new DateTime(today.Year, today.Month, 1))), Ui.Chart), Number("לקוחות", _store.CustomerCount.ToString(), Ui.Person));
        page.ItemSpacing = page.LineSpacing = 16;
        return Page("ראשי", page, QuickLoad(), Ui.Section("פעולות אחרונות", "", CustomerPages.History(_store.GetLedger(8), Who)));
    }

    private string Who(LedgerEntry l) => l.CustomerId is { } id ? _store.GetCustomer(id)?.Name ?? "לקוח שנמחק" : "";

    /// <summary>Find a customer and load, without opening the customer's page.</summary>
    private Control QuickLoad()
    {
        var find = new TextBox { PlaceholderText = "שם, מספר זהות או טלפון", Width = 340, Name = "QuickFind" };
        var info = Ui.Text("", 15, true, Ui.Good);
        var results = new StackPanel { Spacing = 8 };
        void Search()
        {
            results.Children.Clear();
            var text = (find.Text ?? "").Trim();
            if (text.Length < 2) return;
            var found = _store.SearchCustomers(Identity.Phone(text) ?? text, 5);
            foreach (var c in found)
            {
                var other = new TextBox { PlaceholderText = "סכום אחר", Width = 110, Name = "QuickAmount" };
                void Load(long sum)
                {
                    _store.TopUp(c.Id, sum);
                    info.Text = $"נטענו {Ui.Money(sum)} ל{c.Name}. היתרה: {Ui.Money(_store.GetCustomer(c.Id)!.BalanceAgorot)}";
                    Search();
                }
                results.Children.Add(Item(Two($"{c.Name}  ·  {Ui.Money(c.BalanceAgorot)}", Ids(c)),
                    Ui.Button("₪10", () => Load(1000)), Ui.Button("₪20", () => Load(2000)), Ui.Button("₪50", () => Load(5000)), other,
                    Ui.Button("טעינה", () => { if (Ui.ParseMoney(other.Text) is > 0 and var sum) Load(sum); else info.Text = "הסכום אינו תקין."; }, true)));
            }
            if (found.Count == 0) results.Children.Add(Ui.Text("לא נמצא לקוח מתאים.", color: Ui.Muted));
        }
        find.TextChanged += (_, _) => { info.Text = ""; Search(); };
        return Ui.Section("טעינה מהירה ללקוח", "מקלידים שם, מספר זהות או טלפון, ולוחצים על סכום. טעות מתקנים בדף הלקוח.",
            Ui.Row(find, Ui.Button("לקוח חדש", () => { Go(2); Show(NewCustomer()); })), info, results);
    }

    // ---- apps ----
    private Control Apps(string message = "")
    {
        var info = Ui.Text(message, 15, true, Ui.Accent);
        info.IsVisible = message != "";
        var items = new List<Control> { Ui.Row(Ui.Button("הוספת תוכנה", () => Show(EditApp(null)), true)), info };
        foreach (var app in _store.GetApps())
        {
            var text = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, Children =
                { AppIcons.For(app, 44), Two(app.Name, Ui.Price(app) + (app.Rules != null ? "  ·  עם חסימות" : "") + (app.Enabled ? "" : "  ·  מוסתרת")) } };
            items.Add(Item(text, Ui.Button("עריכה", () => Show(EditApp(app))),
                Ui.Button(app.Enabled ? "הסתרה" : "הצגה", () => { _store.SaveApp(app with { Enabled = !app.Enabled }); Show(Apps()); }),
                Ui.Confirmed("מחיקה", () => { _store.DeleteApp(app.Id); Show(Apps()); })));
        }
        if (items.Count == 2) items.Add(Ui.Text("עדיין אין תוכנות.", color: Ui.Muted));
        return Page("תוכנות", [.. items]);
    }

    private Control EditApp(KioskApp? edit)
    {
        var r = edit?.Rules ?? new AppRules();
        var name = new TextBox { Text = edit?.Name, Width = 260, MaxLength = 40 };
        var path = new TextBox { PlaceholderText = @"C:\Program Files\...\app.exe", Text = edit?.Path, Width = 440, FlowDirection = FlowDirection.LeftToRight };
        var arguments = new TextBox { Text = edit?.Arguments, Width = 260, FlowDirection = FlowDirection.LeftToRight };
        var mode = new ComboBox { ItemsSource = new[] { "ללא תשלום", "תשלום לפי דקה", "תשלום לפתיחה" }, SelectedIndex = (int)(edit?.Pricing ?? PricingMode.PerMinute), Width = 180 };
        var price = new TextBox { Text = edit is { PriceAgorot: > 0 } ? Ui.Money(edit.PriceAgorot)[1..] : "", PlaceholderText = "0.50", Width = 120 };
        var error = Ui.Text("", color: Ui.Danger);

        CheckBox Check(string text, bool on) => new() { Content = text, IsChecked = on, MinWidth = 300 };
        var files = Check("חלונות פתיחה ושמירה של קבצים", r.FileDialogs);
        var save = Check("קיצורי שמירה (Ctrl+S, F12)", r.Save);
        var print = Check("קיצור הדפסה (Ctrl+P)", r.Print);
        var clip = Check("העתקה והדבקה במקלדת", r.Clipboard);
        var right = Check("לחצן ימני בעכבר", r.RightClick);
        var dev = Check("כלי מפתחים בדפדפן (F12)", r.DevTools);
        var others = Check("פתיחת תוכנות אחרות מתוך התוכנה", r.OtherPrograms);
        var allowed = new TextBox { Text = r.AllowedPrograms, PlaceholderText = "למשל: splash.exe, viewer.exe", Width = 420, FlowDirection = FlowDirection.LeftToRight };
        var titles = new TextBox { Text = r.WindowTitles, PlaceholderText = "למשל: אפשרויות, Options, הגדרות", Width = 420 };
        var max = new NumericUpDown { Value = r.MaxMinutes, Minimum = 0, Maximum = 1440, Increment = 5, FormatString = "0", Width = 150 };

        async void Browse()
        {
            var picked = await _window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "בחירת תוכנה", FileTypeFilter = [new FilePickerFileType("תוכנות") { Patterns = ["*.exe"] }],
            });
            if (picked.Count == 0) return;
            path.Text = picked[0].TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(name.Text)) name.Text = Path.GetFileNameWithoutExtension(path.Text);
        }

        void Save()
        {
            var pricing = (PricingMode)mode.SelectedIndex;
            var amount = pricing == PricingMode.Free ? 0 : Ui.ParseMoney(price.Text);
            var file = (path.Text ?? "").Trim().Trim('"');
            if (string.IsNullOrWhiteSpace(name.Text) || file == "") { error.Text = "יש למלא שם ומיקום."; return; }
            if (amount is not { } a || (a == 0 && pricing != PricingMode.Free)) { error.Text = "המחיר אינו תקין. לדוגמה: 0.50"; return; }
            if (!File.Exists(Environment.ExpandEnvironmentVariables(file))) { error.Text = "הקובץ לא נמצא."; return; }
            var rules = new AppRules
            {
                FileDialogs = files.IsChecked == true, Save = save.IsChecked == true, Print = print.IsChecked == true, Clipboard = clip.IsChecked == true,
                RightClick = right.IsChecked == true, DevTools = dev.IsChecked == true, OtherPrograms = others.IsChecked == true,
                AllowedPrograms = (allowed.Text ?? "").Trim(), WindowTitles = (titles.Text ?? "").Trim(), MaxMinutes = (int)(max.Value ?? 0),
            };
            _store.SaveApp(new KioskApp(edit?.Id ?? 0, name.Text.Trim(), file, (arguments.Text ?? "").Trim(), pricing, a, edit?.Enabled ?? true, rules == new AppRules() ? null : rules));
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + Path.DirectorySeparatorChar;
            Show(Apps(Path.GetFullPath(file).StartsWith(home, StringComparison.OrdinalIgnoreCase)
                ? "נשמר, אבל התוכנה מותקנת רק בחשבון שלכם ולא תיפתח אצל משתמש הקיוסק. התקינו אותה לכל המשתמשים במחשב." : "התוכנה נשמרה."));
        }

        return Page(edit == null ? "הוספת תוכנה" : "עריכת " + edit.Name,
            Ui.Section("פרטים", "", Ui.Field("קובץ התוכנה", Ui.Row(path, Ui.Button("בחירה...", Browse))), Ui.Row(Ui.Field("שם", name), Ui.Field("פרמטרים (לא חובה)", arguments)),
                Ui.Row(Ui.Field("תשלום", mode), Ui.Field("מחיר בש\"ח", price), Ui.Field("זמן מרבי בדקות (0 = ללא)", max))),
            Ui.Section("מה לחסום בתוך התוכנה", "חסימת קיצורי מקלדת אינה חוסמת את אותה פעולה בתפריטים. לכן חוסמים גם את החלון שלה. אחרי השמירה כדאי לנסות את התוכנה.",
                Ui.Row(files, save, print, clip, right, dev), others, Ui.Field("תוכנות שמותר לה לפתוח בכל זאת", allowed),
                Ui.Field("סגירה אוטומטית של חלונות שבכותרת שלהם מופיע", titles)),
            error, Ui.Row(Ui.Button("שמירה", Save, true), Ui.Button("ביטול", () => Show(Apps()))));
    }

    // ---- customers ----
    private Control CustomerList(string message = "")
    {
        var info = Ui.Text(message, 15, true, Ui.Accent);
        info.IsVisible = message != "";
        var find = new TextBox { PlaceholderText = "חיפוש לפי שם, מספר זהות או טלפון", Width = 360, Name = "Search" };
        var list = new StackPanel { Spacing = 8 };
        void Fill()
        {
            list.Children.Clear();
            var text = (find.Text ?? "").Trim();
            foreach (var c in _store.SearchCustomers(Identity.Phone(text) ?? text))
            {
                var amount = new TextBox { PlaceholderText = "סכום", Width = 90, Name = "ListAmount" };
                list.Children.Add(Item(Two($"{c.Name}  ·  {Ui.Money(c.BalanceAgorot)}", Ids(c)), amount,
                    Ui.Button("טעינה", () =>
                    {
                        info.IsVisible = true;
                        if (Ui.ParseMoney(amount.Text) is not (> 0 and var sum)) { info.Text = "הסכום אינו תקין."; return; }
                        _store.TopUp(c.Id, sum);
                        info.Text = $"נטענו {Ui.Money(sum)} ל{c.Name}.";
                        Fill();
                    }, true),
                    Ui.Button("פתיחה", () => Show(CustomerCard(c.Id)))));
            }
            if (list.Children.Count == 0) list.Children.Add(Ui.Text(text == "" ? "עדיין אין לקוחות." : "לא נמצא לקוח מתאים.", color: Ui.Muted));
        }
        find.TextChanged += (_, _) => Fill();
        Fill();
        return Page("לקוחות", Ui.Row(find, Ui.Button("לקוח חדש", () => Show(NewCustomer()), true)), info, list);
    }

    private Control NewCustomer()
    {
        var (fields, submit) = CustomerPages.NewAccount(_customers.Mode, false, _customers.Create);
        var card = Ui.Card(Ui.Column(fields,
            Ui.Row(Ui.Button("יצירה", () => { if (submit() is { } c) Show(CustomerCard(c.Id, "החשבון נוצר.")); }, true), Ui.Button("ביטול", () => Show(CustomerList())))));
        (card.Width, card.HorizontalAlignment) = (460, HorizontalAlignment.Left);
        return Page("לקוח חדש", card);
    }

    private Control CustomerCard(long id, string message = "")
    {
        if (_store.GetCustomer(id) is not { } c) return CustomerList();
        void Reload(string m = "") => Show(CustomerCard(id, m));
        var info = Ui.Text(message, 15, true, Ui.Good);
        var amount = new TextBox { PlaceholderText = "סכום בש\"ח", Width = 140, Name = "Load" };
        void Change(bool add)
        {
            if (Ui.ParseMoney(amount.Text) is not (> 0 and var sum)) { info.Text = "הסכום אינו תקין."; return; }
            if (add) { _store.TopUp(id, sum); Reload($"נטענו {Ui.Money(sum)}."); }
            else Reload($"הופחתו {Ui.Money(_store.Reduce(id, sum))}.");
        }
        var password = CustomerPages.Password("סיסמה חדשה");
        password.Width = 200;
        return Page(c.Name, Ui.Row(Ui.Button("חזרה לרשימה", () => Show(CustomerList()))), Ui.Text(Ids(c), color: Ui.Muted), info,
            Ui.Section("יתרה: " + Ui.Money(c.BalanceAgorot), "", Ui.Row(amount, Ui.Button("טעינה", () => Change(true), true), Ui.Button("הפחתה", () => Change(false)))),
            Ui.Section("חשבון", "", Ui.Row(password, Ui.Button("איפוס סיסמה", () =>
                {
                    if ((password.Text ?? "").Length < Customers.MinPassword) { info.Text = $"נדרשים לפחות {Customers.MinPassword} תווים."; return; }
                    _customers.SetPassword(id, password.Text!);
                    Reload("הסיסמה הוחלפה.");
                }),
                Ui.Button(c.Active ? "חסימת הלקוח" : "שחרור הלקוח", () => { _store.SetCustomerActive(id, !c.Active); Reload(); }),
                Ui.Confirmed("מחיקת הלקוח והיתרה", () => { _store.DeleteCustomer(id); Show(CustomerList("הלקוח נמחק.")); }))),
            Ui.Section("פעולות אחרונות", "", CustomerPages.History(_store.GetLedger(50, id))));
    }

    // ---- coupons ----
    private Control Coupons(string message = "")
    {
        void Reload(string m = "") => Show(Coupons(m));
        var amount = new TextBox { PlaceholderText = "20", Width = 140, Name = "Amount" };
        var count = new NumericUpDown { Value = 1, Minimum = 1, Maximum = 200, Increment = 1, FormatString = "0", Width = 140 };
        var info = Ui.Text(message, 18, true, Ui.Good);

        void Create()
        {
            if (Ui.ParseMoney(amount.Text) is not (> 0 and var sum)) { info.Text = "הסכום אינו תקין."; return; }
            var n = (int)(count.Value ?? 1);
            var last = "";
            for (var i = 0; i < n; i++) last = _store.CreateVoucher(sum).Code;
            Reload(n == 1 ? $"נוצר קופון {last} בסך {Ui.Money(sum)}" : $"נוצרו {n} קופונים");
        }

        async void Export()
        {
            var file = await _window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { SuggestedFileName = "coupons.csv", DefaultExtension = "csv" });
            if (file == null) return;
            await using var stream = await file.OpenWriteAsync();
            await using var w = new StreamWriter(stream, new System.Text.UTF8Encoding(true));
            await w.WriteLineAsync("קופון,סכום");
            // The ="..." form keeps Excel from dropping leading zeros.
            foreach (var v in _store.GetVouchers().Where(v => v.Active)) await w.WriteLineAsync($"=\"{v.Code}\",{Ui.Money(v.BalanceAgorot)[1..]}");
        }

        var list = new StackPanel { Spacing = 8 };
        foreach (var v in _store.GetVouchers().Take(200))
        {
            var used = v.BalanceAgorot == 0;
            var text = Two(v.Code, used ? "נוצל" : Ui.Money(v.BalanceAgorot) + (v.Active ? "" : "  ·  חסום"));
            list.Children.Add(used ? Item(text) : Item(text, Ui.Button(v.Active ? "חסימה" : "שחרור", () => { _store.SetVoucherActive(v.Code, !v.Active); Reload(); })));
        }
        return Page("קופונים", Ui.Section("יצירת קופונים", "קופון חד-פעמי, שהלקוח מממש באזור האישי.",
            Ui.Row(Ui.Field("סכום בש\"ח", amount), Ui.Field("כמות", count)), Ui.Row(Ui.Button("יצירה", Create, true), Ui.Button("ייצוא לקובץ", Export)), info), list);
    }

    private Control Report()
    {
        Control Sum(string label, DateTime since) => Ui.Card(new StackPanel { MinWidth = 170, Children = { Ui.Text(label, 14, color: Ui.Muted), Ui.Text("שימוש " + Ui.Money(_store.RevenueSince(since)), 20, true), Ui.Text("נטען " + Ui.Money(_store.LoadedSince(since)), 15) } });
        var today = DateTime.Today;
        return Page("דוח", Ui.Row(Sum("היום", today), Sum("7 ימים", today.AddDays(-6)), Sum("החודש", new DateTime(today.Year, today.Month, 1)), Sum("השנה", new DateTime(today.Year, 1, 1))),
            Ui.Section("200 הפעולות האחרונות", "", CustomerPages.History(_store.GetLedger(), Who)));
    }

    // ---- settings ----
    private Control Settings()
    {
        var o = KioskOptions.Load(_store);
        var saved = Ui.Text("", 15, true, Ui.Good);
        void Keep(KioskOptions fresh) { o = fresh; o.Save(_store); saved.Text = "נשמר."; }
        TextBox Box(string text, double width) => new() { Text = text, Width = width, MaxLength = 80 };
        NumericUpDown Number(int value, int min, int max, Action<int> set)
        {
            var n = new NumericUpDown { Value = value, Minimum = min, Maximum = max, Increment = 1, FormatString = "0", Width = 150 };
            n.ValueChanged += (_, _) => { if (n.Value is { } v) set((int)v); };
            return n;
        }

        // look
        var title = Box(o.Title, 300);
        var subtitle = Box(o.Subtitle, 300);
        var clock = new CheckBox { Content = "הצגת שעון", IsChecked = o.Clock };
        clock.IsCheckedChanged += (_, _) => Keep(o with { Clock = clock.IsChecked == true });
        var colors = Ui.Row();
        foreach (var (name, hex) in Ui.Accents)
        {
            var b = Ui.Button(name, () => { Keep(o with { Accent = hex }); Ui.SetAccent(hex); Go(5); });
            (b.Background, b.Foreground) = (Brush.Parse(hex), Brushes.White);
            if (o.Accent == hex) (b.BorderBrush, b.BorderThickness) = (Ui.Ink, new Thickness(3));
            colors.Children.Add(b);
        }
        var look = Ui.Section("מראה", "", Ui.Row(Ui.Field("כותרת", title), Ui.Field("שורה שנייה (למשל טלפון לעזרה)", subtitle)),
            Ui.Row(Ui.Button("שמירת הטקסטים", () => Keep(o with { Title = string.IsNullOrWhiteSpace(title.Text) ? "ברוכים הבאים" : title.Text, Subtitle = subtitle.Text ?? "" }), true), clock),
            Ui.Field("צבע", colors));

        // sign-in and times
        var mode = new ComboBox { ItemsSource = new[] { "מספר זהות או טלפון", "מספר זהות בלבד", "טלפון בלבד" }, SelectedIndex = (int)_customers.Mode, Width = 220 };
        mode.SelectionChanged += (_, _) => { _customers.Mode = (LoginMode)mode.SelectedIndex; saved.Text = "נשמר."; };
        var signUp = new CheckBox { Content = "לקוחות יכולים לפתוח חשבון בעצמם", IsChecked = _customers.SelfSignUp };
        signUp.IsCheckedChanged += (_, _) => { _customers.SelfSignUp = signUp.IsChecked == true; saved.Text = "נשמר."; };
        var access = Ui.Section("כניסה וזמנים", "אחרי מעבר לשיטת כניסה אחת, לקוח שלא מסר את הפרט הזה לא יוכל להיכנס.",
            Ui.Row(Ui.Field("כניסה עם סיסמה ועם", mode), Ui.Field("יציאה אוטומטית ללא שימוש (דקות)", Number(o.IdleMinutes, 1, 60, v => Keep(o with { IdleMinutes = v }))),
                Ui.Field("אזהרה לפני הסוף (דקות)", Number(o.WarnMinutes, 0, 30, v => Keep(o with { WarnMinutes = v })))), signUp);

        var page = new List<Control> { saved, ModeCard(() => o, Keep, Number), look, access };
        if (_actions.ApplySites != null) page.Add(SitesCard(() => o, Keep));
        page.Add(PasswordCard());
        if (CloudOptions.Available || CloudOptions.Load(_store).Connected) page.Add(SiteCard());
        if (_actions.CanUpdate) page.Add(UpdateCard());
        page.Add(Ui.Section("סגירה", "", Ui.Confirmed("סגירת הקיוסק", _actions.Exit)));
        if (_actions.Uninstall is { } uninstall)
        {
            var result = Ui.Text("", color: Ui.Danger);
            page.Add(Ui.Section("הסרה מהמחשב", "מוחקת את התוכנה, את כל הלקוחות, היתרות והקופונים, את הדוחות ואת הגדרות הנעילה. משתמש Windows שהקיוסק יצר יימחק עם כל הקבצים שבו, אם אינו מחובר. אי אפשר לשחזר אותם. נדרשת הרשאת מנהל Windows.",
                Ui.Confirmed("הסרת הקיוסק מהמחשב", () => result.Text = uninstall()), result));
        }
        return Page("הגדרות", [.. page]);
    }

    private Control ModeCard(Func<KioskOptions> get, Action<KioskOptions> keep, Func<int, int, int, Action<int>, NumericUpDown> number)
    {
        var o = get();
        var kind = new ComboBox { ItemsSource = new[] { "תפריט תוכנות", "חדר מחשבים: גישה מלאה למחשב" }, SelectedIndex = o.Room ? 1 : 0, Width = 300, Name = "Kind" };
        var price = new TextBox { Text = Ui.Money(o.RoomPriceAgorot)[1..], Width = 120, Name = "RoomPrice" };
        var result = Ui.Text("", 15, true, Ui.Accent);
        price.TextChanged += (_, _) =>
        {
            if (Ui.ParseMoney(price.Text) is { } p) { keep(get() with { RoomPriceAgorot = p }); result.Text = ""; } else result.Text = "המחיר אינו תקין ולא נשמר.";
        };
        var room = Ui.Row(Ui.Field("מחיר לדקה בש\"ח (0 = חינם)", price), Ui.Field("זמן מרבי בדקות (0 = ללא)", number(o.RoomMaxMinutes, 0, 1440, v => keep(get() with { RoomMaxMinutes = v }))));
        room.IsVisible = o.Room;
        kind.SelectionChanged += (_, _) => { room.IsVisible = kind.SelectedIndex == 1; keep(get() with { Room = kind.SelectedIndex == 1 }); };
        var card = Ui.Column(Ui.Text("אופן הפעולה והנעילה", 18, true),
            Ui.Text("בתפריט תוכנות הלקוח רואה רק את מה שהגדרתם. בחדר מחשבים המחשב נעול עד שהלקוח נכנס ומתחיל, ואז הוא מקבל את כל המחשב עד שהיתרה או הזמן נגמרים.", 14, color: Ui.Muted), kind, room);

        if (_actions.CreateUser is { } create)
        {
            var name = new TextBox { Text = "kiosk", Width = 180, MaxLength = 20, FlowDirection = FlowDirection.LeftToRight };
            card.Children.Add(Ui.Field("משתמש Windows נפרד ללקוחות (מומלץ)", Ui.Row(name,
                Ui.Button("יצירה ונעילה", async () => { result.Text = "מכין את המשתמש..."; result.Text = await create((name.Text ?? "").Trim(), get().Room); }, true))));
            card.Children.Add(Ui.Text("אחרי החלפה בין תפריט לחדר מחשבים לוחצים שוב על \"יצירה ונעילה\".", 13, color: Ui.Muted));
        }
        if (_actions.Unlock is { } unlock)
            card.Children.Add(Ui.Row(Ui.Button("ביטול הנעילה של משתמש הקיוסק", async () =>
            {
                var error = await unlock();
                result.Text = error != "" ? error : "הנעילה בוטלה. בכניסה הבאה המשתמש יקבל שולחן עבודה רגיל.";
            })));
        if (_actions.LockHere is { } here)
        {
            var warned = false;
            card.Children.Add(Ui.Field("או בחשבון הזה, בלי משתמש נפרד", Ui.Row(Ui.Confirmed("נעילת המחשב הזה עכשיו", async () =>
            {
                if (!warned && OperatingSystem.IsWindows() && Protection.NoPassword())
                {
                    warned = true;
                    result.Text = "לחשבון הזה אין סיסמת Windows, ולכן לקוח שמבין במחשבים יוכל לעקוף את הנעילה. מומלץ להגדיר סיסמה. כדי לנעול בכל זאת, לחצו שוב.";
                    return;
                }
                result.Text = "נועל...";
                result.Text = await here(get().Room);
            }))));
            card.Children.Add(Ui.Text("מנהל המשימות נחסם עד היציאה עם סיסמת המנהל. בחדר מחשבים הלקוח רואה גם את הקבצים שלכם ואת החשבונות הפתוחים בדפדפן.", 13, color: Ui.Muted));
        }
        card.Children.Add(result);
        return Ui.Card(card);
    }

    private Control SitesCard(Func<KioskOptions> get, Action<KioskOptions> keep)
    {
        var sites = new TextBox { Text = get().Sites, PlaceholderText = "example.co.il, gov.il", Width = 520, FlowDirection = FlowDirection.LeftToRight };
        var result = Ui.Text("", 15, true, Ui.Accent);
        async void Apply(string text)
        {
            var list = AppRules.Words(text);
            if (list.Any(s => !IsSite(s))) { result.Text = "יש לכתוב כתובות כמו example.co.il, מופרדות בפסיקים."; return; }
            result.Text = "מחיל...";
            var error = await _actions.ApplySites!(string.Join(",", list));
            if (error == "") keep(get() with { Sites = string.Join(", ", list) });
            result.Text = error != "" ? error : list.Length == 0 ? "כל האתרים פתוחים." : "נשמר. רק האתרים האלה ייפתחו אצל משתמש הקיוסק, אחרי פתיחה מחדש של הדפדפן.";
        }
        return Ui.Section("אתרים מותרים", "חל על Chrome ועל Edge אצל משתמש הקיוסק הנעול. דפדפנים אחרים אינם מוגבלים. רשימה ריקה פותחת הכול.",
            sites, Ui.Row(Ui.Button("החלה", () => Apply(sites.Text ?? ""), true), Ui.Button("פתיחת כל האתרים", () => { sites.Text = ""; Apply(""); })), result);
    }

    private Control PasswordCard()
    {
        var old = CustomerPages.Password("סיסמה נוכחית");
        var fresh = CustomerPages.Password("סיסמה חדשה");
        old.Width = fresh.Width = 220;
        var info = Ui.Text("", 15, true, Ui.Accent);
        return Ui.Section("סיסמת מנהל", "", Ui.Row(old, fresh, Ui.Button("שינוי", () =>
        {
            if (!_password.Verify(old.Text ?? "")) info.Text = "הסיסמה הנוכחית שגויה.";
            else if ((fresh.Text ?? "").Length < AdminPassword.MinLength) info.Text = $"נדרשים לפחות {AdminPassword.MinLength} תווים.";
            else { _password.Set(fresh.Text!); old.Text = fresh.Text = ""; info.Text = "הסיסמה שונתה."; }
        })), info);
    }

    private Control SiteCard()
    {
        var info = Ui.Text("", 15, true, Ui.Accent);
        var about = Ui.Text("רשות בלבד: בלי חיבור הכול ממשיך לעבוד במחשב הזה. החיבור מאפשר ניהול ושחרור מרחוק, וגיבוי מוצפן שרק הסיסמה הזו פותחת.", 14, color: Ui.Muted);
        var card = Ui.Column(Ui.Text("חיבור לאתר הניהול", 18, true), about);

        async Task<bool> Try(string busy, Func<Task> work)
        {
            info.Text = busy;
            try { await work(); return true; }
            catch (CloudException e)
            {
                info.Text = e.Code switch
                {
                    "auth" => "הפרטים אינם נכונים, או שהמחשב הוסר מהחשבון.", "attempts" => "יותר מדי ניסיונות. נסו שוב בעוד רבע שעה.", "taken" => "שם המשתמש תפוס. בחרו שם אחר.",
                    "busy" => "אי אפשר לפתוח עכשיו חשבון חדש. נסו מחר.", "size" => "הנתונים גדולים מדי לגיבוי.", _ => "האתר אינו זמין כעת. נסו שוב מאוחר יותר.",
                };
            }
            catch (System.Security.Cryptography.CryptographicException) { info.Text = "הגיבוי אינו ניתן לפתיחה."; }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException or System.Text.Json.JsonException) { info.Text = "אין חיבור לאתר. בדקו את האינטרנט."; }
            catch (Exception e) { Program.LogError(e); info.Text = "הפעולה נכשלה. פרטי התקלה נשמרו בקובץ errors.log."; } // never closes the program
            return false;
        }
        void Reload() => Go(5);

        var c = CloudOptions.Load(_store);
        if (!c.Connected)
        {
            var user = new TextBox { PlaceholderText = "שם משתמש באנגלית", Width = 220, MaxLength = 30, FlowDirection = FlowDirection.LeftToRight, Name = "SiteUser" };
            var password = CustomerPages.Password($"סיסמה, לפחות {CloudCrypto.MinPassword} תווים");
            (password.Width, password.Name) = (240, "SitePassword");
            var computer = new TextBox { Text = Environment.MachineName, Width = 200, MaxLength = 60 };
            async void Join(bool create)
            {
                var name = (user.Text ?? "").Trim().ToLowerInvariant();
                if (!System.Text.RegularExpressions.Regex.IsMatch(name, @"^[a-z0-9-]{3,30}\z")) { info.Text = "שם המשתמש: 3 עד 30 אותיות באנגלית וספרות."; return; }
                if ((password.Text ?? "").Length < CloudCrypto.MinPassword) { info.Text = "הסיסמה קצרה מדי."; return; }
                var (secret, label) = (password.Text!, computer.Text ?? ""); // read here: another thread may not touch the screen
                if (await Try("מתחבר...", async () => (await Task.Run(() => CloudClient.Join(c, name, secret, create, label))).Save(_store))) Reload();
            }
            card.Children.Add(Ui.Row(Ui.Field("שם משתמש לאתר", user), Ui.Field("סיסמה לאתר", password), Ui.Field("שם המחשב הזה", computer)));
            card.Children.Add(Ui.Row(Ui.Button("פתיחת חשבון חדש", () => Join(true), true), Ui.Button("חיבור לחשבון קיים", () => Join(false))));
            card.Children.Add(info);
            return Ui.Card(card);
        }

        void Keep(Func<CloudOptions, CloudOptions> change) { c = change(CloudOptions.Load(_store)); c.Save(_store); info.Text = "נשמר."; }
        CheckBox Check(string text, bool on, Func<CloudOptions, bool, CloudOptions> change)
        {
            var b = new CheckBox { Content = text, IsChecked = on };
            b.IsCheckedChanged += (_, _) => Keep(o => change(o, b.IsChecked == true));
            return b;
        }
        var last = DateTime.TryParse(_store.GetSetting("lastBackup"), null, System.Globalization.DateTimeStyles.RoundtripKind, out var t) ? $"גיבוי אחרון: {t.ToLocalTime():dd/MM/yyyy HH:mm}" : "עדיין לא נשלח גיבוי.";
        var hours = new ComboBox { ItemsSource = new[] { "בלי גיבוי", "כל שעה", "כל 6 שעות", "פעם ביום", "פעם בשבוע" }, Width = 180 };
        int[] every = [0, 1, 6, 24, 168];
        hours.SelectedIndex = Math.Max(0, Array.IndexOf(every, c.BackupHours));
        hours.SelectionChanged += (_, _) => Keep(o => o with { BackupHours = every[hours.SelectedIndex] });
        card.Children.Add(Ui.Text($"מחובר לחשבון {c.User}. נכנסים לאתר {c.Url[(c.Url.IndexOf("//") + 2)..]}", 15, true));
        card.Children.Add(Check("חיבור פעיל", c.Online, (o, on) => o with { Online = on }));
        card.Children.Add(Check("מותר לשנות מהאתר: יתרות, לקוחות, קופונים, תוכנות והגדרות", c.Manage, (o, on) => o with { Manage = on }));
        card.Children.Add(Check("מותר לשלוט מהאתר: הודעות, סיום שימוש, שחרור הנעילה והפעלה מחדש", c.Control, (o, on) => o with { Control = on }));

        var backups = new StackPanel { Spacing = 8 };
        async void List() => await Try("טוען...", async () =>
        {
            var list = await CloudClient.Backups(c);
            backups.Children.Clear();
            foreach (var b in list.Take(20))
                backups.Children.Add(Item(Two($"{b.Time:dd/MM/yyyy HH:mm}", b.Name), Ui.Confirmed("שחזור", async () =>
                {
                    if (await Try("משחזר...", () => CloudClient.Restore(c, _store, b.Id))) info.Text = "הנתונים שוחזרו. סיסמת המנהל היא זו שהייתה בזמן הגיבוי.";
                })));
            info.Text = list.Count == 0 ? "אין עדיין גיבויים." : "שחזור מחליף את כל הלקוחות, היתרות וההגדרות במחשב הזה.";
        });
        card.Children.Add(Ui.Field("גיבוי אוטומטי", Ui.Row(hours, Ui.Button("גיבוי עכשיו", async () => { if (await Try("מגבה...", () => CloudClient.Backup(c, _store))) info.Text = "הגיבוי נשמר."; }), Ui.Button("שחזור מגיבוי...", List))));
        card.Children.Add(Ui.Text(last, 13, color: Ui.Muted));
        card.Children.Add(backups);

        var fresh = CustomerPages.Password("סיסמה חדשה לאתר");
        fresh.Width = 220;
        card.Children.Add(Ui.Row(fresh, Ui.Button("החלפת הסיסמה", async () =>
        {
            if ((fresh.Text ?? "").Length < CloudCrypto.MinPassword) { info.Text = $"נדרשים לפחות {CloudCrypto.MinPassword} תווים."; return; }
            var secret = fresh.Text!;
            if (await Try("מחליף...", () => Task.Run(() => CloudClient.SetPassword(c, secret)))) { fresh.Text = ""; info.Text = "הסיסמה הוחלפה."; }
        }), Ui.Confirmed("ניתוק מהאתר", async () =>
        {
            // Also without the internet: the computer forgets the account in any case.
            await Try("מנתק...", () => CloudClient.Leave(c));
            new CloudOptions { Url = c.Url }.Save(_store);
            Reload();
        })));
        card.Children.Add(info);
        return Ui.Card(card);
    }

    private Control UpdateCard()
    {
        var info = Ui.Text("", 15, true, Ui.Accent);
        async void Online()
        {
            info.Text = "בודק...";
            try
            {
                if (await Updater.Check() is not { } u) { info.Text = "מותקנת הגרסה האחרונה."; return; }
                info.Text = $"מוריד את גרסה {u.Version}...";
                Start(await Updater.Download(u));
            }
            catch (FileNotFoundException) { info.Text = "קובץ ההתקנה של הגרסה האחרונה עדיין לא מוכן להורדה. נסו שוב בעוד כמה דקות."; }
            catch (InvalidDataException) { info.Text = "הקובץ שהורד אינו תקין, ולכן לא הותקן."; }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException or System.Text.Json.JsonException) { info.Text = "העדכון נכשל. בדקו את החיבור לאינטרנט."; }
        }
        async void FromFile()
        {
            var files = await _window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "בחירת קובץ ההתקנה", FileTypeFilter = [new FilePickerFileType("קובץ התקנה של הקיוסק") { Patterns = ["Kiosk-Setup*.exe"] }],
            });
            if (files.Count > 0 && files[0].TryGetLocalPath() is { } path) Start(path);
        }
        void Start(string file)
        {
            try { Updater.Install(file); info.Text = "ההתקנה מתחילה. הקיוסק ייסגר וייפתח מחדש."; }
            catch (System.ComponentModel.Win32Exception) { info.Text = "ההתקנה לא התחילה. נדרש אישור של מנהל Windows."; }
        }
        return Ui.Section("עדכון התוכנה", $"גרסה מותקנת: {Updater.Current}. משתמש קיוסק מחובר ינותק בזמן העדכון.",
            Ui.Row(Ui.Button("חיפוש עדכון", Online, true), Ui.Button("עדכון מקובץ...", FromFile)), info);
    }

    internal static bool IsUserName(string s) => System.Text.RegularExpressions.Regex.IsMatch(s, @"^[A-Za-z0-9_-]{1,20}\z");
    internal static bool IsSite(string s) => System.Text.RegularExpressions.Regex.IsMatch(s, @"^[A-Za-z0-9-]+(\.[A-Za-z0-9-]+)+\z");
}
