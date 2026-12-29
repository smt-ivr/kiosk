using System.Security.Cryptography;

namespace Kiosk.Core;

public sealed class AdminPassword(Store store)
{
    private const int Iterations = 300_000;
    public const int MinLength = 6;

    public bool IsSet => store.GetSetting("admin") != null;

    public void Set(string password)
    {
        if (password.Length < MinLength) throw new ArgumentException("Password too short");
        var salt = RandomNumberGenerator.GetBytes(16);
        store.SetSetting("admin", Convert.ToBase64String(salt) + ":" + Convert.ToBase64String(Hash(password, salt)));
    }

    public bool Verify(string password)
    {
        if (store.GetSetting("admin")?.Split(':') is not [var salt, var hash]) return false;
        return CryptographicOperations.FixedTimeEquals(Hash(password, Convert.FromBase64String(salt)), Convert.FromBase64String(hash));
    }

    private static byte[] Hash(string p, byte[] salt) => Rfc2898DeriveBytes.Pbkdf2(p, salt, Iterations, HashAlgorithmName.SHA256, 32);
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
