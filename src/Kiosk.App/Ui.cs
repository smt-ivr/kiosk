using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Kiosk.Core;

namespace Kiosk.App;

/// <summary>Shared look and formatting.</summary>
static class Ui
{
    public static readonly IBrush Ink = Brush.Parse("#17324D"), Muted = Brush.Parse("#5B6B7B"), Page = Brush.Parse("#F1F4F7"),
        Accent = Brush.Parse("#0F6E84"), Danger = Brush.Parse("#B3261E"), Line = Brush.Parse("#D5DDE5");

    public static void AddStyles(Styles styles)
    {
        styles.Add(new Style(x => x.OfType<Window>()) { Setters = {
            new Setter(Window.FontFamilyProperty, new FontFamily("Segoe UI, Arial, Liberation Sans, DejaVu Sans")),
            new Setter(Window.FontSizeProperty, 16.0), new Setter(Window.ForegroundProperty, Ink), new Setter(Window.BackgroundProperty, Page) } });
        styles.Add(new Style(x => x.OfType<Button>()) { Setters = {
            new Setter(Avalonia.Controls.Button.PaddingProperty, new Thickness(18, 10)), new Setter(Avalonia.Controls.Button.CornerRadiusProperty, new CornerRadius(8)) } });
        styles.Add(new Style(x => x.OfType<TextBox>()) { Setters = { new Setter(TextBox.VerticalContentAlignmentProperty, VerticalAlignment.Center), new Setter(TextBox.CornerRadiusProperty, new CornerRadius(8)) } });
    }

    public static string Money(long agorot) => "₪" + (agorot / 100m).ToString("0.00", CultureInfo.InvariantCulture);

    /// <summary>Reads a shekel amount such as 12 or 12.50; null when it is not a valid amount.</summary>
    public static long? ParseMoney(string? text) =>
        decimal.TryParse(text?.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var d)
        && d is >= 0 and <= 100_000 && d * 100 == decimal.Truncate(d * 100) ? (long)(d * 100) : null;

    public static string Price(KioskApp a) => a.Pricing switch
    {
        PricingMode.PerMinute => Money(a.PriceAgorot) + " לדקה",
        PricingMode.PerLaunch => Money(a.PriceAgorot) + " לפתיחה",
        _ => "ללא תשלום",
    };

    public static TextBlock Text(string text, double size = 16, bool bold = false, IBrush? color = null) => new()
    {
        Text = text, FontSize = size, FontWeight = bold ? FontWeight.Bold : FontWeight.Normal, Foreground = color ?? Ink,
        TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
    };

    public static Button Button(string text, Action click, bool primary = false)
    {
        var b = new Button { Content = text };
        if (primary) b.Classes.Add("accent");
        b.Click += (_, _) => click();
        return b;
    }

    public static StackPanel Row(params Control[] items) => Stack(Orientation.Horizontal, 12, items);
    public static StackPanel Column(params Control[] items) => Stack(Orientation.Vertical, 14, items);
    private static StackPanel Stack(Orientation o, double gap, Control[] items)
    {
        var p = new StackPanel { Orientation = o, Spacing = gap };
        p.Children.AddRange(items);
        return p;
    }

    public static Border Card(Control child) => new()
    {
        Child = child, Background = Brushes.White, BorderBrush = Line, BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(12), Padding = new Thickness(20),
    };
}
