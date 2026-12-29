using System.Globalization;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Kiosk.Core;
using Path = Avalonia.Controls.Shapes.Path;

namespace Kiosk.App;

/// <summary>Shared look and formatting.</summary>
static class Ui
{
    public static readonly IBrush Ink = Brush.Parse("#0F172A"), Muted = Brush.Parse("#64748B"), Page = Brush.Parse("#F1F5F9"),
        Danger = Brush.Parse("#DC2626"), Good = Brush.Parse("#15803D"), Line = Brush.Parse("#E2E8F0"), Night = Brush.Parse("#0F172A"),
        Soft = Brush.Parse("#F8FAFC"), Pale = Brush.Parse("#CBD5E1");

    public static readonly (string Name, string Hex)[] Accents =
        [("כחול", "#2563EB"), ("טורקיז", "#0F766E"), ("סגול", "#6D28D9"), ("ירוק", "#15803D"), ("כתום", "#C2410C"), ("אפור", "#475569")];

    public static Color AccentColor { get; private set; } = Color.Parse(Accents[0].Hex);
    public static IBrush Accent => new SolidColorBrush(AccentColor);

    private static Color Mix(Color a, Color b, double t) => Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    public static void SetAccent(string hex)
    {
        AccentColor = Color.TryParse(hex, out var c) ? c : Color.Parse(Accents[0].Hex);
        if (Application.Current is not { } app) return;
        app.Resources["SystemAccentColor"] = AccentColor;
        app.Resources["AccentButtonBackground"] = Accent;
        app.Resources["AccentButtonBackgroundPointerOver"] = new SolidColorBrush(Mix(AccentColor, Colors.Black, 0.15));
        app.Resources["AccentButtonBackgroundPressed"] = new SolidColorBrush(Mix(AccentColor, Colors.Black, 0.3));
        app.Resources["AccentButtonForeground"] = app.Resources["AccentButtonForegroundPointerOver"] = app.Resources["AccentButtonForegroundPressed"] = Brushes.White;
    }

    /// <summary>Background of the customer screen.</summary>
    public static IBrush Backdrop => new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
        GradientStops = { new GradientStop(Color.Parse("#0B1220"), 0), new GradientStop(Mix(Color.Parse("#0F172A"), AccentColor, 0.35), 0.6), new GradientStop(Mix(Color.Parse("#0F172A"), AccentColor, 0.7), 1) },
    };

    public static void AddStyles(Styles styles)
    {
        Style S(Func<Selector?, Selector> on, params (AvaloniaProperty P, object? V)[] set)
        {
            var s = new Style(on);
            foreach (var (p, v) in set) s.Setters.Add(new Setter(p, v));
            styles.Add(s);
            return s;
        }
        S(x => x.OfType<Window>(), (Window.FontFamilyProperty, new FontFamily("Segoe UI, Arial, Liberation Sans, DejaVu Sans")),
            (Window.FontSizeProperty, 15.0), (Window.ForegroundProperty, Ink), (Window.BackgroundProperty, Page));
        S(x => x.OfType<Button>(), (Avalonia.Controls.Button.PaddingProperty, new Thickness(18, 10)), (Avalonia.Controls.Button.CornerRadiusProperty, new CornerRadius(10)),
            (Avalonia.Controls.Button.CursorProperty, new Cursor(StandardCursorType.Hand)), (Avalonia.Controls.Button.FontWeightProperty, FontWeight.SemiBold),
            (Avalonia.Controls.Button.VerticalContentAlignmentProperty, VerticalAlignment.Center), (Avalonia.Controls.Button.HorizontalContentAlignmentProperty, HorizontalAlignment.Center));
        foreach (var box in new Type[] { typeof(TextBox), typeof(ComboBox), typeof(NumericUpDown) })
            S(x => x.OfType(box), (Avalonia.Controls.Primitives.TemplatedControl.CornerRadiusProperty, new CornerRadius(10)),
                (Avalonia.Controls.Primitives.TemplatedControl.BorderBrushProperty, Pale), (Layoutable.MinHeightProperty, 42.0));
        S(x => x.OfType<NumericUpDown>(), (NumericUpDown.VerticalContentAlignmentProperty, VerticalAlignment.Center));
        S(x => x.OfType<TextBox>(), (TextBox.VerticalContentAlignmentProperty, VerticalAlignment.Center), (TextBox.PaddingProperty, new Thickness(12, 8)));

        void Look(string name, IBrush normal, IBrush over, IBrush text)
        {
            S(x => x.OfType<Button>().Class(name), (Avalonia.Controls.Button.BackgroundProperty, normal), (Avalonia.Controls.Button.ForegroundProperty, text));
            foreach (var state in new[] { ":pointerover", ":pressed" })
                S(x => x.OfType<Button>().Class(name).Class(state).Template().OfType<ContentPresenter>(), (ContentPresenter.BackgroundProperty, over), (ContentPresenter.ForegroundProperty, text));
        }
        Look("plain", Brush.Parse("#E8EDF3"), Brush.Parse("#D5DDE7"), Ink);
        Look("glass", Brush.Parse("#26FFFFFF"), Brush.Parse("#40FFFFFF"), Brushes.White);
        Look("nav", Brushes.Transparent, Brush.Parse("#1E293B"), Pale);
        Look("danger", Brush.Parse("#FEE2E2"), Brush.Parse("#FECACA"), Danger);
        Look("tile", Brushes.White, Brush.Parse("#EEF4FF"), Ink);
        S(x => x.OfType<Button>().Class("tile"), (Animatable.TransitionsProperty, new Transitions { new TransformOperationsTransition { Property = Visual.RenderTransformProperty, Duration = TimeSpan.FromMilliseconds(120) } }));
        S(x => x.OfType<Button>().Class("tile").Class(":pointerover"), (Visual.RenderTransformProperty, Avalonia.Media.Transformation.TransformOperations.Parse("translateY(-4px)")));
    }

    // ---- icons (Material Design, Apache 2.0) ----
    public const string Home = "M10 20v-6h4v6h5v-8h3L12 3 2 12h3v8z",
        Apps = "M4 8h4V4H4v4zm6 12h4v-4h-4v4zm-6 0h4v-4H4v4zm0-6h4v-4H4v4zm6 0h4v-4h-4v4zm6-10v4h4V4h-4zm-6 4h4V4h-4v4zm6 6h4v-4h-4v4zm0 6h4v-4h-4v4z",
        Person = "M12 12c2.21 0 4-1.79 4-4s-1.79-4-4-4-4 1.79-4 4 1.79 4 4 4zm0 2c-2.67 0-8 1.34-8 4v2h16v-2c0-2.66-5.33-4-8-4z",
        Ticket = "M22 10V6c0-1.11-.9-2-2-2H4c-1.1 0-1.99.89-1.99 2v4c1.1 0 1.99.9 1.99 2s-.89 2-2 2v4c0 1.1.9 2 2 2h16c1.1 0 2-.9 2-2v-4c-1.1 0-2-.9-2-2s.9-2 2-2zm-9 7.5h-2v-2h2v2zm0-4.5h-2v-2h2v2zm0-4.5h-2v-2h2v2z",
        Chart = "M5 9.2h3V19H5zM10.6 5h2.8v14h-2.8zm5.6 8H19v6h-2.8z",
        Tune = "M3 17v2h6v-2H3zM3 5v2h10V5H3zm10 16v-2h8v-2h-8v-2h-2v6h2zM7 9v2H3v2h4v2h2V9H7zm14 4v-2H11v2h10zm-6-4h2V7h4V5h-4V3h-2v6z",
        Monitor = "M21 2H3c-1.1 0-2 .9-2 2v12c0 1.1.9 2 2 2h7v2H8v2h8v-2h-2v-2h7c1.1 0 2-.9 2-2V4c0-1.1-.9-2-2-2zm0 14H3V4h18v12z",
        Lock = "M18 8h-1V6c0-2.76-2.24-5-5-5S7 3.24 7 6v2H6c-1.1 0-2 .9-2 2v10c0 1.1.9 2 2 2h12c1.1 0 2-.9 2-2V10c0-1.1-.9-2-2-2zm-6 9c-1.1 0-2-.9-2-2s.9-2 2-2 2 .9 2 2-.9 2-2 2zm3.1-9H8.9V6c0-1.71 1.39-3.1 3.1-3.1 1.71 0 3.1 1.39 3.1 3.1v2z";

    public static Path Icon(string data, double size, IBrush color) => new()
    {
        Data = Geometry.Parse(data), Fill = color, Width = size, Height = size, Stretch = Stretch.Uniform, FlowDirection = FlowDirection.LeftToRight,
        VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
    };

    // ---- text ----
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

    public static string Duration(double seconds)
    {
        var t = TimeSpan.FromSeconds(seconds);
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
    }

    public static TextBlock Text(string text, double size = 15, bool bold = false, IBrush? color = null) => new()
    {
        Text = text, FontSize = size, FontWeight = bold ? FontWeight.Bold : FontWeight.Normal, Foreground = color ?? Ink,
        TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
    };

    // ---- controls ----
    public static Button Button(string text, Action click, bool primary = false, string look = "plain")
    {
        var b = new Button { Content = text };
        b.Classes.Add(primary ? "accent" : look);
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>A button that acts only on a second click.</summary>
    public static Button Confirmed(string text, Action action)
    {
        var armed = false;
        Button b = null!;
        b = Button(text, () =>
        {
            if (armed) { (armed, b.Content) = (false, text); action(); return; }
            armed = true;
            b.Content = "לחצו שוב לאישור";
        }, look: "danger");
        b.HorizontalAlignment = HorizontalAlignment.Left;
        return b;
    }

    /// <summary>Items next to each other, continuing on another line when there is no room.</summary>
    public static WrapPanel Row(params Control[] items)
    {
        var p = new WrapPanel { ItemSpacing = 10, LineSpacing = 10 };
        p.Children.AddRange(items);
        return p;
    }

    public static StackPanel Column(params Control[] items)
    {
        var p = new StackPanel { Spacing = 14 };
        p.Children.AddRange(items);
        return p;
    }

    /// <summary>Main content at the start of the line and actions at its end.</summary>
    public static DockPanel Ends(Control start, Control end)
    {
        DockPanel.SetDock(end, Dock.Right);
        end.VerticalAlignment = VerticalAlignment.Center;
        return new DockPanel { Children = { end, start } };
    }

    public static Control Field(string label, Control input)
    {
        input.HorizontalAlignment = HorizontalAlignment.Left;
        return new StackPanel { Spacing = 5, Children = { Text(label, 13, color: Muted), input } };
    }

    public static Border Card(Control child, double padding = 22) => new()
    {
        Child = child, Background = Brushes.White, BorderBrush = Line, BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(16), Padding = new Thickness(padding), BoxShadow = BoxShadows.Parse("0 2 8 0 #0A0F172A"),
    };

    public static Border Section(string title, string about, params Control[] items)
    {
        var c = Column(Text(title, 18, true));
        if (about != "") c.Children.Add(Text(about, 14, color: Muted));
        c.Children.AddRange(items);
        return Card(c);
    }
}
