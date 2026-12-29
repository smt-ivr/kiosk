using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Kiosk.Core;

namespace Kiosk.App;

/// <summary>The real icon of each program, or its first letter when there is none.</summary>
static class AppIcons
{
    private static readonly Dictionary<string, Bitmap?> Cache = [];

    public static Control For(KioskApp app, double size)
    {
        if (!Cache.TryGetValue(app.Path, out var image))
        {
            if (OperatingSystem.IsWindowsVersionAtLeast(6, 1)) image = Extract(Environment.ExpandEnvironmentVariables(app.Path));
            Cache[app.Path] = image;
        }
        if (image != null) return new Image { Source = image, Width = size, Height = size, FlowDirection = FlowDirection.LeftToRight };
        return new Border
        {
            Width = size, Height = size, CornerRadius = new Avalonia.CornerRadius(size / 4), Background = Ui.Accent, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            Child = new TextBlock { Text = app.Name[..1], FontSize = size / 2, Foreground = Brushes.White, FontWeight = FontWeight.Bold,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center },
        };
    }

    [SupportedOSPlatform("windows6.1")]
    private static Bitmap? Extract(string path)
    {
        var icons = new nint[1];
        if (!File.Exists(path) || PrivateExtractIconsW(path, 0, 128, 128, icons, 0, 1, 0) is 0 or uint.MaxValue || icons[0] == 0) return null;
        try
        {
            using var icon = System.Drawing.Icon.FromHandle(icons[0]);
            using var bitmap = icon.ToBitmap();
            using var png = new MemoryStream();
            bitmap.Save(png, ImageFormat.Png);
            png.Position = 0;
            return new Bitmap(png);
        }
        catch (Exception e) when (e is ExternalException or ArgumentException) { return null; }
        finally { DestroyIcon(icons[0]); }
    }

    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern uint PrivateExtractIconsW(string file, int index, int cx, int cy, [Out] nint[] icons, nint ids, uint count, uint flags);
    [DllImport("user32")] private static extern bool DestroyIcon(nint icon);
}
