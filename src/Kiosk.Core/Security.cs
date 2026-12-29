using System.Security.Cryptography;

namespace Kiosk.Core;

public static class PasswordHash
{
    private const int Iterations = 300_000;

    public static string Create(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        return Convert.ToBase64String(salt) + ":" + Convert.ToBase64String(Hash(password, salt));
    }

    public static bool Verify(string password, string stored) =>
        stored.Split(':') is [var salt, var hash]
        && CryptographicOperations.FixedTimeEquals(Hash(password, Convert.FromBase64String(salt)), Convert.FromBase64String(hash));

    private static byte[] Hash(string p, byte[] salt) => Rfc2898DeriveBytes.Pbkdf2(p, salt, Iterations, HashAlgorithmName.SHA256, 32);
}

public sealed class AdminPassword(Store store)
{
    public const int MinLength = 6;

    public bool IsSet => store.GetSetting("admin") != null;

    public void Set(string password)
    {
        if (password.Length < MinLength) throw new ArgumentException("Password too short");
        store.SetSetting("admin", PasswordHash.Create(password));
    }

    public bool Verify(string password) => store.GetSetting("admin") is { } h && PasswordHash.Verify(password, h);
}

/// <summary>Blocks guessing: after a number of failures, attempts are refused for a while.</summary>
public sealed class AttemptLimiter(TimeProvider clock, int maxFailures = 5, int lockSeconds = 60)
{
    private int _failures;
    private DateTimeOffset _until;

    public bool IsLocked => clock.GetUtcNow() < _until;

    public void Failed()
    {
        if (++_failures < maxFailures) return;
        _failures = 0;
        _until = clock.GetUtcNow().AddSeconds(lockSeconds);
    }

    public void Succeeded() => _failures = 0;
}
