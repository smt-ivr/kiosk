using System.Text;
using System.Text.Json;

namespace Kiosk.Core;

/// <summary>The background service cannot be reached.</summary>
public sealed class BackendUnavailableException(Exception? inner = null) : Exception("The kiosk service is not available", inner);

/// <summary>One JSON line per request and per answer.</summary>
static class Wire
{
    public const int MaxLine = 8192;
    public sealed record Request(string M, JsonElement[] A);
    public sealed record Answer(JsonElement? R, string? E);
    public static readonly UTF8Encoding Utf8 = new(false);
}

/// <summary>Runs in the background service, on one connection from a customer screen.</summary>
public static class BackendServer
{
    public static void Serve(Stream stream, IBackend backend, Action? onRequest = null)
    {
        using var writer = new StreamWriter(stream, Wire.Utf8, leaveOpen: true) { AutoFlush = true, NewLine = "\n" };
        try
        {
            while (ReadLine(stream) is { } line)
            {
                onRequest?.Invoke();
                Wire.Answer answer;
                try
                {
                    var q = JsonSerializer.Deserialize<Wire.Request>(line)!;
                    answer = new(JsonSerializer.SerializeToElement(Call(backend, q.M, q.A)), null);
                }
                catch (Exception e) when (e is not IOException) { answer = new(null, Code(e)); }
                writer.WriteLine(JsonSerializer.Serialize(answer));
            }
        }
        catch (IOException) { } // the screen closed
        finally { backend.SignOut(); }
    }

    private static string? ReadLine(Stream s)
    {
        var bytes = new List<byte>();
        for (int b; (b = s.ReadByte()) != -1;)
        {
            if (b == '\n') return Wire.Utf8.GetString([.. bytes]);
            if (bytes.Count == Wire.MaxLine) return null;
            bytes.Add((byte)b);
        }
        return null;
    }

    private static object? Call(IBackend b, string method, JsonElement[] a)
    {
        string S(int i) => a[i].GetString() ?? "";
        switch (method)
        {
            case nameof(IBackend.Info): return b.Info();
            case nameof(IBackend.SignIn): return b.SignIn(S(0), S(1));
            case nameof(IBackend.SignUp): return b.SignUp(S(0), a[1].GetString(), a[2].GetString(), S(3));
            case nameof(IBackend.SignOut): b.SignOut(); return null;
            case nameof(IBackend.Me): return b.Me();
            case nameof(IBackend.History): return b.History();
            case nameof(IBackend.Redeem): return b.Redeem(S(0));
            case nameof(IBackend.ChangePassword): return b.ChangePassword(S(0), S(1));
            case nameof(IBackend.Start): return b.Start(a[0].GetInt64());
            case nameof(IBackend.Stop): b.Stop(a[0].GetBoolean()); return null;
            case nameof(IBackend.Tick): return b.Tick();
            case nameof(IBackend.VerifyAdmin): return b.VerifyAdmin(S(0));
            default: throw new ArgumentException("Unknown request");
        }
    }

    private static string Code(Exception e) => e switch
    {
        InsufficientFundsException => "funds", TooManyAttemptsException => "attempts", DuplicateCustomerException => "duplicate", ArgumentException => "argument", _ => "other",
    };
}

/// <summary>Used by the screen of a locked Windows user. Connects again by itself after the service restarts.</summary>
public sealed class RemoteBackend(Func<Stream> connect) : IBackend, IDisposable
{
    private Stream? _stream;
    private StreamReader? _reader;

    private T? Ask<T>(string method, params object?[] args)
    {
        string? line;
        try
        {
            if (_stream == null) { _stream = connect(); _reader = new StreamReader(_stream, Wire.Utf8); }
            _stream.Write(Wire.Utf8.GetBytes(JsonSerializer.Serialize(new { M = method, A = args }) + "\n"));
            _stream.Flush();
            line = _reader!.ReadLine();
        }
        catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException or ObjectDisposedException)
        {
            Dispose();
            throw new BackendUnavailableException(e);
        }
        if (line == null) { Dispose(); throw new BackendUnavailableException(); }
        var answer = JsonSerializer.Deserialize<Wire.Answer>(line)!;
        if (answer.E != null)
            throw answer.E switch
            {
                "funds" => new InsufficientFundsException(), "attempts" => new TooManyAttemptsException(), "duplicate" => new DuplicateCustomerException(),
                "argument" => new ArgumentException("Refused by the service"), _ => new InvalidOperationException("Refused by the service"),
            };
        return answer.R is { ValueKind: not JsonValueKind.Null } r ? r.Deserialize<T>() : default;
    }

    public KioskInfo Info() => Ask<KioskInfo>(nameof(Info))!;
    public Customer? SignIn(string login, string password) => Ask<Customer>(nameof(SignIn), login, password);
    public Customer SignUp(string name, string? nationalId, string? phone, string password) => Ask<Customer>(nameof(SignUp), name, nationalId, phone, password)!;
    public void SignOut() => Ask<object>(nameof(SignOut));
    public Customer? Me() => Ask<Customer>(nameof(Me));
    public List<LedgerEntry> History() => Ask<List<LedgerEntry>>(nameof(History))!;
    public long? Redeem(string code) => Ask<long?>(nameof(Redeem), code);
    public bool ChangePassword(string old, string fresh) => Ask<bool>(nameof(ChangePassword), old, fresh);
    public KioskApp Start(long app) => Ask<KioskApp>(nameof(Start), app)!;
    public void Stop(bool failed) => Ask<object>(nameof(Stop), failed);
    public Usage Tick() => Ask<Usage>(nameof(Tick))!;
    public bool VerifyAdmin(string password) => Ask<bool>(nameof(VerifyAdmin), password);

    public void Dispose() { _stream?.Dispose(); _stream = null; _reader = null; }
}
