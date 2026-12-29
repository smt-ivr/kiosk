namespace Kiosk.Core;

/// <summary>What customers may identify themselves with.</summary>
public enum LoginMode { Either, NationalId, Phone }

public sealed record Customer(long Id, string Name, string? NationalId, string? Phone, long BalanceAgorot, bool Active);

public sealed class DuplicateCustomerException() : Exception("The identity number or phone is already registered");

public static class Identity
{
    /// <summary>Nine digits with a correct check digit, or null.</summary>
    public static string? NationalId(string? text)
    {
        var s = (text ?? "").Trim().Replace("-", "");
        if (s.Length is < 5 or > 9 || !s.All(char.IsAsciiDigit)) return null;
        s = s.PadLeft(9, '0');
        var sum = 0;
        for (var i = 0; i < 9; i++)
        {
            var d = (s[i] - '0') * (i % 2 + 1);
            sum += d > 9 ? d - 9 : d;
        }
        return sum > 0 && sum % 10 == 0 ? s : null;
    }

    /// <summary>An Israeli number in local form, such as 0501234567, or null.</summary>
    public static string? Phone(string? text)
    {
        var s = (text ?? "").Trim().Replace("-", "").Replace(" ", "");
        if (s.StartsWith("+972")) s = "0" + s[4..].TrimStart('0');
        return s.Length is 9 or 10 && s[0] == '0' && s.All(char.IsAsciiDigit) ? s : null;
    }
}

/// <summary>Customer accounts: registration, sign-in and passwords.</summary>
public sealed class Customers(Store store)
{
    public const int MinPassword = 4;

    public LoginMode Mode
    {
        get => Enum.TryParse<LoginMode>(store.GetSetting("login"), out var m) ? m : LoginMode.Either;
        set => store.SetSetting("login", value.ToString());
    }

    /// <summary>Whether customers may open an account by themselves.</summary>
    public bool SelfSignUp
    {
        get => store.GetSetting("signup") != "0";
        set => store.SetSetting("signup", value ? "1" : "0");
    }

    /// <summary>Identity numbers and phones that the current mode does not use are not accepted, so they are never stored.</summary>
    public Customer Create(string name, string? nationalId, string? phone, string password)
    {
        var id = Mode == LoginMode.Phone ? null : Parse(nationalId, Identity.NationalId, "Invalid identity number");
        var tel = Mode == LoginMode.NationalId ? null : Parse(phone, Identity.Phone, "Invalid phone");
        if (id == null && tel == null) throw new ArgumentException("An identity number or phone is required");
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("A name is required");
        return store.AddCustomer(name.Trim(), id, tel, HashNew(password));
    }

    private static string? Parse(string? text, Func<string?, string?> parse, string error) =>
        string.IsNullOrWhiteSpace(text) ? null : parse(text) ?? throw new ArgumentException(error);

    public Customer? SignIn(string login, string password)
    {
        var id = Mode == LoginMode.Phone ? null : Identity.NationalId(login);
        var tel = Mode == LoginMode.NationalId ? null : Identity.Phone(login);
        // Nine digits can be both an identity number and a phone, of two different people.
        return store.FindCustomers(id, tel).FirstOrDefault(c => c.Active && Verify(c.Id, password));
    }

    public bool Verify(long id, string password) => store.GetPasswordHash(id) is { } h && PasswordHash.Verify(password, h);

    public void SetPassword(long id, string password) => store.SetPasswordHash(id, HashNew(password));

    private static string HashNew(string password) =>
        password.Length >= MinPassword ? PasswordHash.Create(password) : throw new ArgumentException("Password too short");
}
