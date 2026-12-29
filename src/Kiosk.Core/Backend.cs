namespace Kiosk.Core;

public enum EndReason { None, Funds, Limit }

/// <summary>What the customer screen shows before anyone signs in.</summary>
public sealed record KioskInfo(bool Ready, KioskOptions Options, LoginMode Login, bool SelfSignUp, List<KioskApp> Apps);

/// <summary>Stamp changes when the owner changed something from another Windows user.</summary>
public sealed record Usage(bool Running, EndReason Ended, double? SecondsLeft, long Balance, long Stamp, Order? Order = null);

public sealed class TooManyAttemptsException() : Exception("Too many attempts");

/// <summary>
/// Everything a customer screen can do. It acts only for the customer who signed in through it.
/// The screen of a locked Windows user reaches this through <see cref="RemoteBackend"/>, and has no access to the data itself.
/// </summary>
public interface IBackend
{
    KioskInfo Info();
    Customer? SignIn(string login, string password);
    Customer SignUp(string name, string? nationalId, string? phone, string password);
    void SignOut();
    Customer? Me();
    List<LedgerEntry> History();
    long? Redeem(string code);
    bool ChangePassword(string old, string fresh);
    /// <summary>Charges the first minute or the launch. App 0 is the whole computer.</summary>
    KioskApp Start(long app);
    /// <summary>Ends the use; failed means that the app did not open, so its charge is returned.</summary>
    void Stop(bool failed);
    /// <summary>Called about once a second, also when nothing runs.</summary>
    Usage Tick();
    bool VerifyAdmin(string password);
}

public sealed class LocalBackend(Store store, TimeProvider clock, AttemptLimiter customerLimiter, AttemptLimiter adminLimiter, ScreenHub? hub = null) : IBackend
{
    private readonly Customers _customers = new(store);
    private readonly object _gate = new();
    private long? _customer;
    private KioskApp? _current;
    private readonly string _screen = Guid.NewGuid().ToString("N");
    private int _granted; // free minutes that the owner gave from the site
    private long _started, _paidUntil; // monotonic, so changing the system clock has no effect

    public LocalBackend(Store store, TimeProvider clock, ScreenHub? hub = null) : this(store, clock, new AttemptLimiter(clock), new AttemptLimiter(clock), hub) { }

    public KioskInfo Info() => new(new AdminPassword(store).IsSet, KioskOptions.Load(store), _customers.Mode, _customers.SelfSignUp, store.GetApps(true));

    public Customer? SignIn(string login, string password)
    {
        lock (_gate)
        {
            if (customerLimiter.IsLocked) throw new TooManyAttemptsException();
            var c = _customers.SignIn(login, password);
            if (c == null) { customerLimiter.Failed(); return null; }
            customerLimiter.Succeeded();
            _customer = c.Id;
            return c;
        }
    }

    public Customer SignUp(string name, string? nationalId, string? phone, string password)
    {
        lock (_gate)
        {
            if (!_customers.SelfSignUp) throw new ArgumentException("Sign-up is closed");
            var c = _customers.Create(name, nationalId, phone, password);
            _customer = c.Id;
            return c;
        }
    }

    public void SignOut() { lock (_gate) { _current = null; _customer = null; } }

    public Customer? Me() => _customer is { } id && store.GetCustomer(id) is { Active: true } c ? c : null;

    public List<LedgerEntry> History() => _customer is { } id ? store.GetLedger(50, id) : [];

    public long? Redeem(string code)
    {
        lock (_gate)
        {
            if (customerLimiter.IsLocked) throw new TooManyAttemptsException();
            var sum = store.Redeem(Required, code);
            if (sum == null) customerLimiter.Failed(); else customerLimiter.Succeeded();
            return sum;
        }
    }

    public bool ChangePassword(string old, string fresh)
    {
        lock (_gate)
        {
            if (customerLimiter.IsLocked) throw new TooManyAttemptsException();
            if (!_customers.Verify(Required, old)) { customerLimiter.Failed(); return false; }
            _customers.SetPassword(Required, fresh);
            return true;
        }
    }

    private long Required => _customer ?? throw new InvalidOperationException("Nobody is signed in");
    private static long Price(KioskApp a) => a.Pricing == PricingMode.Free ? 0 : a.PriceAgorot;

    public KioskApp Start(long app)
    {
        lock (_gate)
        {
            if (_current != null) throw new InvalidOperationException("An app is already running");
            var a = app == 0 ? KioskOptions.Load(store).RoomApp : store.GetApps(true).First(x => x.Id == app);
            if (app == 0 && _granted > 0)
            {
                a = a with { Pricing = PricingMode.Free, PriceAgorot = 0, Rules = new AppRules { MaxMinutes = _granted } };
                _granted = 0;
            }
            else if (app == 0) _ = Required; // the whole computer always needs an account
            if (Price(a) > 0) store.Charge(_customer ?? throw new InsufficientFundsException(), a.PriceAgorot, a.Name);
            _current = a;
            _started = clock.GetTimestamp();
            _paidUntil = _started + clock.TimestampFrequency * 60;
            return a;
        }
    }

    public void Stop(bool failed)
    {
        lock (_gate)
        {
            if (failed && _current is { } a && Price(a) > 0 && clock.GetElapsedTime(_started) < TimeSpan.FromSeconds(60))
                store.Refund(Required, a.PriceAgorot, a.Name);
            _current = null;
        }
    }

    public Usage Tick()
    {
        lock (_gate)
        {
            var ended = EndReason.None;
            if (_current is { } a)
            {
                var max = a.Rules?.MaxMinutes ?? 0;
                if (max > 0 && clock.GetElapsedTime(_started) >= TimeSpan.FromMinutes(max)) ended = EndReason.Limit;
                else if (a.Pricing == PricingMode.PerMinute && clock.GetTimestamp() >= _paidUntil)
                {
                    try
                    {
                        store.Charge(Required, a.PriceAgorot, a.Name);
                        // A long gap (sleep, hang) is charged as one minute, never in arrears.
                        _paidUntil = Math.Max(_paidUntil, clock.GetTimestamp() - clock.TimestampFrequency) + clock.TimestampFrequency * 60;
                    }
                    catch (InsufficientFundsException) { ended = EndReason.Funds; }
                }
                if (ended != EndReason.None) _current = null;
            }
            var me = Me();
            var balance = me?.BalanceAgorot ?? 0;
            var left = SecondsLeft(balance);
            var order = hub?.Report(new ScreenState(_screen, me?.Name ?? "", _current?.Name ?? "", left, balance));
            if (order?.Kind == OrderKind.Free) _granted = order.Minutes;
            return new Usage(_current != null, ended, left, balance, store.DataVersion, order);
        }
    }

    private double? SecondsLeft(long balance)
    {
        if (_current is not { } a) return null;
        double? left = null;
        if (a.Pricing == PricingMode.PerMinute)
            left = Math.Max(0, clock.GetElapsedTime(clock.GetTimestamp(), _paidUntil).TotalSeconds) + balance / a.PriceAgorot * 60;
        if (a.Rules?.MaxMinutes is > 0 and var max)
            left = Math.Min(left ?? double.MaxValue, Math.Max(0, max * 60 - clock.GetElapsedTime(_started).TotalSeconds));
        return left;
    }

    public bool VerifyAdmin(string password)
    {
        lock (_gate)
        {
            if (adminLimiter.IsLocked) throw new TooManyAttemptsException();
            var ok = new AdminPassword(store).Verify(password);
            if (ok) adminLimiter.Succeeded(); else adminLimiter.Failed();
            return ok;
        }
    }
}
