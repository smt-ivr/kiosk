using Avalonia.Controls;
using Avalonia.Input;
using Kiosk.Core;

namespace Kiosk.App;

/// <summary>Screens the customer uses: opening an account and the personal area.</summary>
static class CustomerPages
{
    public static string LoginHint(LoginMode m) => m switch
    {
        LoginMode.NationalId => "מספר זהות", LoginMode.Phone => "מספר טלפון", _ => "מספר זהות או טלפון",
    };

    public static TextBox Password(string hint) => new() { PasswordChar = '●', PlaceholderText = hint, MaxLength = 64 };

    /// <summary>Fields for a new account. Submit returns the customer, or null with the reason shown.</summary>
    public static (Control Fields, Func<Customer?> Submit) NewAccount(Customers customers, bool repeatPassword)
    {
        var name = new TextBox { PlaceholderText = "שם מלא", MaxLength = 60, Name = "NewName" };
        var id = new TextBox { PlaceholderText = "מספר זהות", MaxLength = 11, Name = "NewId", IsVisible = customers.Mode != LoginMode.Phone };
        var phone = new TextBox { PlaceholderText = "טלפון", MaxLength = 16, Name = "NewPhone", IsVisible = customers.Mode != LoginMode.NationalId };
        var one = Password($"סיסמה, לפחות {Customers.MinPassword} תווים");
        one.Name = "NewPassword";
        var two = Password("הקלדה חוזרת של הסיסמה");
        two.Name = "NewPassword2";
        two.IsVisible = repeatPassword;
        var error = Ui.Text("", color: Ui.Danger);
        var hint = Ui.Text("אפשר למלא מספר זהות, טלפון או את שניהם.", 14, color: Ui.Muted);
        hint.IsVisible = customers.Mode == LoginMode.Either;

        Customer? Submit()
        {
            var hasId = id.IsVisible && !string.IsNullOrWhiteSpace(id.Text);
            var hasPhone = phone.IsVisible && !string.IsNullOrWhiteSpace(phone.Text);
            error.Text =
                string.IsNullOrWhiteSpace(name.Text) ? "יש למלא שם."
                : !hasId && !hasPhone ? $"יש למלא {LoginHint(customers.Mode)}."
                : hasId && Identity.NationalId(id.Text) == null ? "מספר הזהות אינו תקין."
                : hasPhone && Identity.Phone(phone.Text) == null ? "מספר הטלפון אינו תקין."
                : (one.Text ?? "").Length < Customers.MinPassword ? "הסיסמה קצרה מדי."
                : repeatPassword && one.Text != two.Text ? "הסיסמאות אינן זהות." : "";
            if (error.Text != "") return null;
            try { return customers.Create(name.Text!, id.Text, phone.Text, one.Text!); }
            catch (DuplicateCustomerException) { error.Text = "כבר קיים חשבון עם הפרטים האלה."; return null; }
        }
        return (Ui.Column(name, id, phone, hint, one, two, error), Submit);
    }

    public static Control SignUp(Customers customers, Action<Customer> done, Action cancel)
    {
        var (fields, submit) = NewAccount(customers, true);
        return Ui.Column(Ui.Text("פתיחת חשבון", 26, true), fields,
            Ui.Row(Ui.Button("פתיחת חשבון", () => { if (submit() is { } c) done(c); }, true), Ui.Button("ביטול", cancel)));
    }

    public static Control PersonalArea(Store store, Customers customers, AttemptLimiter limiter, long id, Action back, string message = "", Action<string>? reload = null)
    {
        var c = store.GetCustomer(id)!;
        var info = Ui.Text(message, 18, true, Ui.Accent);
        var coupon = new TextBox { PlaceholderText = "קוד קופון", Width = 220, MaxLength = 10, Name = "Coupon" };
        void Redeem()
        {
            if (limiter.IsLocked) { info.Text = "יותר מדי ניסיונות. נסו שוב בעוד דקה."; return; }
            if (store.Redeem(id, (coupon.Text ?? "").Trim()) is not { } sum) { limiter.Failed(); info.Text = "הקופון אינו תקין או שכבר נוצל."; return; }
            limiter.Succeeded();
            reload?.Invoke($"נוספו {Ui.Money(sum)} ליתרה.");
        }
        coupon.KeyDown += (_, e) => { if (e.Key == Key.Enter) Redeem(); };

        var old = Password("סיסמה נוכחית"); var fresh = Password("סיסמה חדשה");
        old.Width = fresh.Width = 220;
        void Change()
        {
            if (limiter.IsLocked) { info.Text = "יותר מדי ניסיונות. נסו שוב בעוד דקה."; return; }
            if (!customers.Verify(id, old.Text ?? "")) { limiter.Failed(); info.Text = "הסיסמה הנוכחית שגויה."; return; }
            if ((fresh.Text ?? "").Length < Customers.MinPassword) { info.Text = $"נדרשים לפחות {Customers.MinPassword} תווים."; return; }
            customers.SetPassword(id, fresh.Text!);
            reload?.Invoke("הסיסמה שונתה.");
        }

        var close = Ui.Button("חזרה לתוכנות", back, true);
        DockPanel.SetDock(close, Dock.Right);
        var header = new DockPanel { Children = { close, Ui.Text("שלום, " + c.Name, 28, true) } };
        var page = Ui.Column(header, info,
            Ui.Row(Ui.Card(Ui.Column(Ui.Text("יתרה", color: Ui.Muted), Ui.Text(Ui.Money(c.BalanceAgorot), 30, true))),
                Ui.Card(Ui.Column(Ui.Text("מימוש קופון", 20, true), Ui.Row(coupon, Ui.Button("מימוש", Redeem, true))))),
            Ui.Card(Ui.Column(Ui.Text("שינוי סיסמה", 20, true), Ui.Row(old, fresh, Ui.Button("שינוי", Change)))),
            Ui.Text("פעולות אחרונות", 20, true), History(store, id));
        page.Margin = new Avalonia.Thickness(40, 28);
        return new ScrollViewer { Content = page };
    }

    public static Control History(Store store, long id)
    {
        var list = new StackPanel { Spacing = 8 };
        foreach (var l in store.GetLedger(50, id)) list.Children.Add(Ui.Text(Describe(l)));
        if (list.Children.Count == 0) list.Children.Add(Ui.Text("עדיין אין פעולות.", color: Ui.Muted));
        return list;
    }

    public static string Describe(LedgerEntry l)
    {
        var kind = l.Kind switch { "load" => "טעינה", "refund" => "החזר", "coupon" => "קופון", "issue" => "הנפקת קופון", _ => "שימוש" };
        return $"{l.AtUtc.ToLocalTime():dd/MM/yyyy HH:mm}   |   {kind}   |   {Ui.Money(Math.Abs(l.AmountAgorot))}   {(l.Note != "" ? "|   " + l.Note : l.Code != "" ? "|   " + l.Code : "")}";
    }
}
