using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

namespace Kiosk.App;

public sealed record Update(Version Version, string Url, string Sha256);

/// <summary>Finds a newer version among the project's GitHub releases, checks the file and starts the installer.</summary>
public static class Updater
{
    private const string Latest = "https://api.github.com/repos/smt-ivr/kiosk/releases/latest";
    public const string InstallerName = "Kiosk-Setup.exe";

    public static Version Current { get; } = Normal(typeof(Updater).Assembly.GetName().Version!);
    private static Version Normal(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0));

    private static HttpClient Client()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Kiosk-Updater");
        return c;
    }

    /// <summary>Null when there is nothing newer. Throws FileNotFoundException when no version is published for download.</summary>
    public static async Task<Update?> Check()
    {
        using var http = Client();
        using var r = await http.GetAsync(Latest);
        if (r.StatusCode == HttpStatusCode.NotFound) throw new FileNotFoundException();
        r.EnsureSuccessStatusCode();
        var found = Parse(await r.Content.ReadAsStringAsync()) ?? throw new FileNotFoundException();
        return found.Version > Current ? found : null;
    }

    /// <summary>Accepts only a release with an installer whose SHA-256 is known.</summary>
    public static Update? Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!Version.TryParse(doc.RootElement.GetProperty("tag_name").GetString()?.TrimStart('v'), out var version)) return null;
        foreach (var a in doc.RootElement.GetProperty("assets").EnumerateArray())
        {
            if (a.GetProperty("name").GetString() != InstallerName) continue;
            var url = a.GetProperty("browser_download_url").GetString()!;
            var digest = a.TryGetProperty("digest", out var d) ? d.GetString() : null;
            if (url.StartsWith("https://github.com/smt-ivr/kiosk/") && digest?.StartsWith("sha256:") == true) return new Update(Normal(version), url, digest[7..]);
        }
        return null;
    }

    public static async Task<string> Download(Update u)
    {
        var file = Path.Combine(Directory.CreateTempSubdirectory("kiosk-update-").FullName, InstallerName);
        using var http = Client();
        await using (var to = File.Create(file))
        await using (var from = await http.GetStreamAsync(u.Url)) await from.CopyToAsync(to);
        await using var check = File.OpenRead(file);
        if (!Convert.ToHexString(await SHA256.HashDataAsync(check)).Equals(u.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The downloaded file does not match");
        return file;
    }

    /// <summary>The installer asks for a Windows administrator, closes the kiosk, replaces it and opens it again in the same mode.</summary>
    public static void Install(string file, bool locked) =>
        Process.Start(new ProcessStartInfo(file, "/SILENT /SUPPRESSMSGBOXES /NORESTART /REOPEN=" + (locked ? "kiosk" : "window")) { UseShellExecute = true });
}
