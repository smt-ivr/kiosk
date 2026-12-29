using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Kiosk.Core;

namespace Kiosk.App;

/// <summary>Parts of the customer screen: opening an account and the personal area.</summary>
static class CustomerPages
{
    public static string LoginHint(LoginMode m) => m switch
    {
        LoginMode.NationalId => "מספר זהות", LoginMode.Phone => "מספר טלפון", _ => "מספר זהות או טלפון",
    };

    public static TextBox Password(string hint) => new() { PasswordChar = '●', PlaceholderText = hint, MaxLength = 64 };

    public const string Attempts = "יותר מדי ניסיונות. נסו שוב בעוד דקה.";

    /// <summary>Fields for a new account. Submit returns the customer, or null with the reason shown.</summary>
    public static (Control Fields, Func<Customer?> Submit) NewAccount(LoginMode mode, bool repeatPassword, Func<string, string?, string?, string, Customer> create)
    {
        var name = new TextBox { PlaceholderText = "שם מלא", MaxLength = 60, Name = "NewName" };
        var id = new TextBox { PlaceholderText = "מספר זהות", MaxLength = 11, Name = "NewId", IsVisible = mode != LoginMode.Phone };
        var phone = new TextBox { PlaceholderText = "טלפון", MaxLength = 16, Name = "NewPhone", IsVisible = mode != LoginMode.NationalId };
        var one = Password($"סיסמה, לפחות {Customers.MinPassword} תווים");
        one.Name = "NewPassword";
        var two = Password("הקלדה חוזרת של הסיסמה");
        two.Name = "NewPassword2";
        two.IsVisible = repeatPassword;
        var error = Ui.Text("", color: Ui.Danger);
        var hint = Ui.Text("אפשר למלא מספר זהות, טלפון או את שניהם.", 13, color: Ui.Muted);
        hint.IsVisible = mode == LoginMode.Either;

        Customer? Submit()
        {
            var hasId = id.IsVisible && !string.IsNullOrWhiteSpace(id.Text);
            var hasPhone = phone.IsVisible && !string.IsNullOrWhiteSpace(phone.Text);
            error.Text =
                string.IsNullOrWhiteSpace(name.Text) ? "יש למלא שם."
                : !hasId && !hasPhone ? $"יש למלא {LoginHint(mode)}."
                : hasId && Identity.NationalId(id.Text) == null ? "מספר הזהות אינו תקין."
                : hasPhone && Identity.Phone(phone.Text) == null ? "מספר הטלפון אינו תקין."
                : (one.Text ?? "").Length < Customers.MinPassword ? "הסיסמה קצרה מדי."
                : repeatPassword && one.Text != two.Text ? "הסיסמאות אינן זהות." : "";
            if (error.Text != "") return null;
            try { return create(name.Text!, id.Text, phone.Text, one.Text!); }
            catch (DuplicateCustomerException) { error.Text = "כבר קיים חשבון עם הפרטים האלה."; return null; }
            catch (ArgumentException) { error.Text = "הפרטים לא התקבלו. נא לפנות למפעיל."; return null; }
        }
        return (Ui.Column(name, id, phone, hint, one, two, error), Submit);
    }

    public static Control PersonalArea(IBackend backend, Customer c, Action back, string message, Action<string> reload)
    {
        var info = Ui.Text(message, 17, true, Brushes.White);
        info.IsVisible = message != "";
        void Say(string text) { info.Text = text; info.IsVisible = true; }
        var coupon = new TextBox { PlaceholderText = "קוד קופון", Width = 200, MaxLength = 10, Name = "Coupon" };
        void Redeem()
        {
            try
            {
                if (backend.Redeem((coupon.Text ?? "").Trim()) is { } sum) reload($"נוספו {Ui.Money(sum)} ליתרה.");
                else Say("הקופון אינו תקין או שכבר נוצל.");
            }
            catch (TooManyAttemptsException) { Say(Attempts); }
        }
        coupon.KeyDown += (_, e) => { if (e.Key == Key.Enter) Redeem(); };

        var old = Password("סיסמה נוכחית"); var fresh = Password("סיסמה חדשה");
        old.Width = fresh.Width = 180;
        void Change()
        {
            if ((fresh.Text ?? "").Length < Customers.MinPassword) { Say($"נדרשים לפחות {Customers.MinPassword} תווים."); return; }
            try { if (backend.ChangePassword(old.Text ?? "", fresh.Text!)) reload("הסיסמה שונתה."); else Say("הסיסמה הנוכחית שגויה."); }
            catch (TooManyAttemptsException) { Say(Attempts); }
        }

        var balance = new Border
        {
            Background = Ui.Accent, CornerRadius = new CornerRadius(16), Padding = new Thickness(26, 20), MinWidth = 220,
            Child = Ui.Column(Ui.Text("היתרה שלך", 15, color: Brushes.White), Ui.Text(Ui.Money(c.BalanceAgorot), 36, true, Brushes.White)),
        };
        var page = Ui.Column(Ui.Ends(Ui.Text("שלום, " + c.Name, 30, true, Brushes.White), Ui.Button("חזרה", back, look: "glass")), info,
            Ui.Row(balance, Ui.Section("מימוש קופון", "", Ui.Row(coupon, Ui.Button("מימוש", Redeem, true))),
                Ui.Section("שינוי סיסמה", "", Ui.Row(old, fresh, Ui.Button("שינוי", Change)))),
            Ui.Section("פעולות אחרונות", "", History(backend.History())));
        (page.MaxWidth, page.Margin, page.Spacing) = (1000, new Thickness(32, 28), 18);
        return new ScrollViewer { Content = page };
    }

    public static Control History(List<LedgerEntry> entries, Func<LedgerEntry, string>? who = null)
    {
        var list = new StackPanel();
        foreach (var l in entries)
        {
            var kind = l.Kind switch { "load" => "טעינה", "reduce" => "הפחתה", "refund" => "החזר", "coupon" => "מימוש קופון", "issue" => "הנפקת קופון", _ => "שימוש" };
            var detail = string.Join("  ·  ", new[] { who?.Invoke(l) ?? "", l.Note, l.Code, $"{l.AtUtc.ToLocalTime():dd/MM/yyyy HH:mm}" }.Where(x => x != ""));
            var amount = Ui.Text((l.AmountAgorot < 0 ? "- " : "") + Ui.Money(Math.Abs(l.AmountAgorot)), 16, true, l.AmountAgorot < 0 ? Ui.Ink : Ui.Good);
            list.Children.Add(new Border
            {
                Padding = new Thickness(4, 10), BorderBrush = Ui.Line, BorderThickness = new Thickness(0, 0, 0, 1),
                Child = Ui.Ends(new StackPanel { Spacing = 2, Children = { Ui.Text(kind, 15, true), Ui.Text(detail, 13, color: Ui.Muted) } }, amount),
            });
        }
        if (entries.Count == 0) list.Children.Add(Ui.Text("עדיין אין פעולות.", color: Ui.Muted));
        return list;
    }
}
