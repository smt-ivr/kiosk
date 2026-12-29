using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Kiosk.Core;

/// <summary>The connection of this computer to the management site. Everything works without it.</summary>
public sealed record CloudOptions
{
    public const string Site = "https://smti.uk/kiosk";
    /// <summary>The program offers the connection only once the site is open.</summary>
    public const bool Available = false;
    public string Url { get; init; } = Site;
    public string User { get; init; } = "";
    public string Device { get; init; } = "";
    public string Token { get; init; } = "";
    /// <summary>Encrypts the backups. The site has it only wrapped with the owner's password, which it never receives.</summary>
    public string Key { get; init; } = "";
    public bool Online { get; init; } = true;
    /// <summary>Changing customers, balances, coupons, apps and settings from the site.</summary>
    public bool Manage { get; init; } = true;
    /// <summary>Messages, ending a use, unlocking and restarting from the site.</summary>
    public bool Control { get; init; } = true;
    /// <summary>Hours between backups; 0 means none.</summary>
    public int BackupHours { get; init; } = 24;

    public bool Connected => Token != "";

    public static CloudOptions Load(Store store) => store.GetSetting(Store.CloudSetting) is { } json ? JsonSerializer.Deserialize<CloudOptions>(json)! : new CloudOptions();
    public void Save(Store store) => store.SetSetting(Store.CloudSetting, JsonSerializer.Serialize(this));
}

public sealed record BackupInfo(string Id, string Device, string Name, long At, long Size)
{
    public DateTime Time => DateTimeOffset.FromUnixTimeMilliseconds(At).LocalDateTime;
}

/// <summary>Code is the site's error: auth, attempts, taken, busy, full, offline.</summary>
public sealed class CloudException(string code) : Exception("The site answered: " + code) { public string Code => code; }

public static class CloudCrypto
{
    public const int MinPassword = 8;

    // The site sees only the "auth" value, from which neither the password nor the "backup" value can be computed.
    public static byte[] Derive(string user, string password, string purpose) =>
        Rfc2898DeriveBytes.Pbkdf2(password, Encoding.UTF8.GetBytes($"kiosk:{user}:{purpose}"), 300_000, HashAlgorithmName.SHA256, 32);

    public static string Auth(string user, string password) => Convert.ToHexStringLower(Derive(user, password, "auth"));

    public static byte[] Seal(byte[] key, byte[] data)
    {
        var all = new byte[28 + data.Length]; // nonce, tag, data
        RandomNumberGenerator.Fill(all.AsSpan(0, 12));
        using var aes = new AesGcm(key, 16);
        aes.Encrypt(all.AsSpan(0, 12), data, all.AsSpan(28), all.AsSpan(12, 16));
        return all;
    }

    /// <summary>Throws CryptographicException when the key is wrong or the data was changed.</summary>
    public static byte[] Open(byte[] key, byte[] all)
    {
        if (all.Length < 28) throw new CryptographicException("Too short");
        var data = new byte[all.Length - 28];
        using var aes = new AesGcm(key, 16);
        aes.Decrypt(all.AsSpan(0, 12), all.AsSpan(28), all.AsSpan(12, 16), data);
        return data;
    }
}

/// <summary>Requests to the site.</summary>
public static class CloudClient
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };

    private static async Task<HttpResponseMessage> Send(CloudOptions c, HttpMethod method, string path, HttpContent? content = null)
    {
        using var q = new HttpRequestMessage(method, $"{c.Url}/api/device/{path}") { Content = content };
        if (c.Connected) q.Headers.Authorization = new("Bearer", $"{c.User}.{c.Token}");
        var r = await Http.SendAsync(q);
        if (r.IsSuccessStatusCode) return r;
        using (r)
        {
            var code = "other";
            try { code = (await r.Content.ReadFromJsonAsync<JsonObject>())?["error"]?.GetValue<string>() ?? code; }
            catch (Exception e) when (e is JsonException or InvalidOperationException) { } // not an answer of the site itself
            throw new CloudException(code);
        }
    }

    /// <summary>Opens a new account, or adds this computer to an existing one.</summary>
    public static async Task<CloudOptions> Join(CloudOptions c, string user, string password, bool create, string name)
    {
        user = user.Trim().ToLowerInvariant();
        var kek = CloudCrypto.Derive(user, password, "backup");
        var wrap = create ? Convert.ToBase64String(CloudCrypto.Seal(kek, RandomNumberGenerator.GetBytes(32))) : "";
        using var r = await Send(c with { Token = "" }, HttpMethod.Post, "join", JsonContent.Create(new { user, auth = CloudCrypto.Auth(user, password), wrap, name, create }));
        var a = (await r.Content.ReadFromJsonAsync<JsonObject>())!;
        var key = CloudCrypto.Open(kek, Convert.FromBase64String((string)a["wrap"]!));
        return c with { User = user, Device = (string)a["device"]!, Token = (string)a["token"]!, Key = Convert.ToBase64String(key) };
    }

    /// <summary>The backups stay readable, because only the wrapping of their key changes.</summary>
    public static async Task SetPassword(CloudOptions c, string password)
    {
        var wrap = Convert.ToBase64String(CloudCrypto.Seal(CloudCrypto.Derive(c.User, password, "backup"), Convert.FromBase64String(c.Key)));
        using var r = await Send(c, HttpMethod.Post, "password", JsonContent.Create(new { auth = CloudCrypto.Auth(c.User, password), wrap }));
    }

    public static async Task Leave(CloudOptions c) { using var r = await Send(c, HttpMethod.Post, "leave"); }

    public static async Task<List<BackupInfo>> Backups(CloudOptions c)
    {
        using var r = await Send(c, HttpMethod.Get, "backups");
        return (await r.Content.ReadFromJsonAsync<JsonObject>())!["backups"].Deserialize<List<BackupInfo>>(JsonSerializerOptions.Web)!;
    }

    public static async Task Backup(CloudOptions c, Store store)
    {
        using var packed = new MemoryStream();
        using (var gzip = new GZipStream(packed, CompressionLevel.Optimal, true)) gzip.Write(store.Snapshot());
        using var r = await Send(c, HttpMethod.Put, "backup", new ByteArrayContent(CloudCrypto.Seal(Convert.FromBase64String(c.Key), packed.ToArray())));
        store.SetSetting(Store.BackupSetting, DateTime.UtcNow.ToString("O"));
    }

    public static async Task Restore(CloudOptions c, Store store, string id)
    {
        using var r = await Send(c, HttpMethod.Get, "backup/" + id);
        using var gzip = new GZipStream(new MemoryStream(CloudCrypto.Open(Convert.FromBase64String(c.Key), await r.Content.ReadAsByteArrayAsync())), CompressionMode.Decompress);
        using var data = new MemoryStream();
        gzip.CopyTo(data);
        store.Restore(data.ToArray());
    }
}

/// <summary>Keeps the connection to the site while it is turned on, answers its requests and sends backups.</summary>
public sealed class CloudAgent(Store store, Management management, string version) : IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    public bool Online { get; private set; }

    public void Start() => _ = Task.WhenAll(Task.Run(Connect), Task.Run(Backups));

    private async Task Connect()
    {
        var wait = 2;
        while (!_stop.IsCancellationRequested)
        {
            var c = CloudOptions.Load(store);
            if (c is { Connected: true, Online: true })
            {
                try { if (await Talk(c)) wait = 2; }
                catch (Exception e) when (e is WebSocketException or IOException or HttpRequestException or OperationCanceledException) { }
                Online = false;
            }
            else wait = 2;
            try { await Task.Delay(TimeSpan.FromSeconds(wait + Random.Shared.NextDouble()), _stop.Token); } catch (OperationCanceledException) { }
            if (c.Connected && c.Online) wait = Math.Min(wait * 2, 60);
        }
    }

    /// <summary>Returns after the connection ends; true when it had worked.</summary>
    private async Task<bool> Talk(CloudOptions c)
    {
        using var ws = new ClientWebSocket();
        ws.Options.SetRequestHeader("Authorization", $"Bearer {c.User}.{c.Token}");
        ws.Options.SetRequestHeader("X-Kiosk-Version", version);
        (ws.Options.KeepAliveInterval, ws.Options.KeepAliveTimeout) = (TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(20));
        using var life = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        using (var opening = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token))
        {
            opening.CancelAfter(TimeSpan.FromSeconds(20));
            await ws.ConnectAsync(new Uri(c.Url.Replace("http", "ws") + "/api/device/connect"), opening.Token);
        }
        Online = true;
        // The owner may turn the connection off, or connect to another account, from the program.
        var watch = Task.Run(async () =>
        {
            while (!life.IsCancellationRequested)
            {
                await Task.Delay(2000, life.Token);
                var now = CloudOptions.Load(store);
                if (!now.Online || now.Token != c.Token) life.Cancel();
            }
        });
        try
        {
            var buffer = new byte[128 * 1024];
            while (true)
            {
                var size = 0;
                ValueWebSocketReceiveResult r;
                do
                {
                    r = await ws.ReceiveAsync(buffer.AsMemory(size), life.Token);
                    if (r.MessageType == WebSocketMessageType.Close) return true;
                    size += r.Count;
                    if (size == buffer.Length) return true; // no real request is this long
                } while (!r.EndOfMessage);
                await ws.SendAsync(await Answer(buffer.AsMemory(0, size)), WebSocketMessageType.Text, true, life.Token);
            }
        }
        catch (Exception e) when (e is WebSocketException or IOException or OperationCanceledException) { return true; }
        finally
        {
            life.Cancel();
            try { await watch; } catch (OperationCanceledException) { }
        }
    }

    private async Task<byte[]> Answer(ReadOnlyMemory<byte> message)
    {
        string id = "", error;
        object? result = null;
        try
        {
            var q = JsonNode.Parse(message.Span)!.AsObject();
            id = (string)q["id"]!;
            result = await management.Call((string)q["method"]!, q["args"] as JsonObject ?? []);
            error = "";
        }
        catch (Exception e) { error = Management.Code(e); }
        return JsonSerializer.SerializeToUtf8Bytes(new { id, error, result }, JsonSerializerOptions.Web);
    }

    private async Task Backups()
    {
        while (!_stop.IsCancellationRequested)
        {
            var c = CloudOptions.Load(store);
            var last = DateTime.TryParse(store.GetSetting(Store.BackupSetting), null, System.Globalization.DateTimeStyles.RoundtripKind, out var t) ? t : DateTime.MinValue;
            var pause = 60;
            if (c is { Connected: true, BackupHours: > 0 } && DateTime.UtcNow - last > TimeSpan.FromHours(c.BackupHours))
            {
                try { await CloudClient.Backup(c, store); }
                catch (Exception e) when (e is CloudException or HttpRequestException or TaskCanceledException or IOException) { pause = 600; } // try again later
            }
            try { await Task.Delay(TimeSpan.FromSeconds(pause), _stop.Token); } catch (OperationCanceledException) { }
        }
    }

    public void Dispose() => _stop.Cancel();
}
