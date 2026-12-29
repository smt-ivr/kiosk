using System.Text.Json;

namespace Kiosk.Core;

/// <summary>What a customer may not do inside one app. Everything is allowed by default.</summary>
public sealed record AppRules
{
    public bool FileDialogs { get; init; }
    public bool OtherPrograms { get; init; }
    public string AllowedPrograms { get; init; } = "";
    public string WindowTitles { get; init; } = "";
    public bool Print { get; init; }
    public bool Save { get; init; }
    public bool Clipboard { get; init; }
    public bool RightClick { get; init; }
    public bool DevTools { get; init; }
    /// <summary>Longest use in minutes; 0 means no limit.</summary>
    public int MaxMinutes { get; init; }

    public static string[] Words(string text) => text.Split([',', '\n', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}

/// <summary>Settings of the customer screen.</summary>
public sealed record KioskOptions
{
    public string Title { get; init; } = "ברוכים הבאים";
    public string Subtitle { get; init; } = "";
    public string Accent { get; init; } = "#2563EB";
    public bool Clock { get; init; } = true;
    public int IdleMinutes { get; init; } = 3;
    public int WarnMinutes { get; init; } = 2;
    /// <summary>Computer room: the customer gets the whole computer instead of a menu of apps.</summary>
    public bool Room { get; init; }
    public long RoomPriceAgorot { get; init; } = 20;
    public int RoomMaxMinutes { get; init; }
    public string Sites { get; init; } = "";

    public static KioskOptions Load(Store store)
    {
        var json = store.GetSetting("options");
        if (json != null) return JsonSerializer.Deserialize<KioskOptions>(json)!;
        return store.GetSetting("title") is { } old ? new KioskOptions { Title = old } : new KioskOptions(); // before 0.5
    }

    public void Save(Store store) => store.SetSetting("options", JsonSerializer.Serialize(this));

    /// <summary>The whole computer, treated as an app so that it is charged the same way.</summary>
    public KioskApp RoomApp => new(0, "שימוש במחשב", "", "", RoomPriceAgorot > 0 ? PricingMode.PerMinute : PricingMode.Free, RoomPriceAgorot,
        true, new AppRules { MaxMinutes = RoomMaxMinutes });
}
