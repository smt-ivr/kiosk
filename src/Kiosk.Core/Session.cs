namespace Kiosk.Core;

public interface IRunningApp { bool HasExited { get; } void Kill(); void Activate() { } }
public interface IAppLauncher { IRunningApp Launch(KioskApp app); }

/// <summary>
/// One customer's use of the kiosk. Minutes are charged in advance: the first on launch,
/// the next when the paid minute ends. Call <see cref="Tick"/> about once a second.
/// </summary>
public sealed class Session(Store store, IAppLauncher launcher, TimeProvider clock, long? customer)
{
    private IRunningApp? _running;
    private long _paidUntil; // monotonic timestamp, so changing the system clock has no effect

    public long? CustomerId => customer;
    public KioskApp? Current { get; private set; }
    public long Balance => customer == null ? 0 : store.GetCustomer(customer.Value) is { Active: true } v ? v.BalanceAgorot : 0;

    /// <summary>Raised when the app is over; true means that it was closed because the balance ran out.</summary>
    public event Action<bool>? AppEnded;

    /// <summary>Time left in the running per-minute app, or null when it is not timed.</summary>
    public TimeSpan? TimeLeft
    {
        get
        {
            if (Current is not { Pricing: PricingMode.PerMinute } a) return null;
            var paid = clock.GetElapsedTime(clock.GetTimestamp(), _paidUntil);
            return (paid > TimeSpan.Zero ? paid : TimeSpan.Zero) + TimeSpan.FromMinutes(Balance / a.PriceAgorot);
        }
    }

    public void Launch(KioskApp app)
    {
        if (Current != null) throw new InvalidOperationException("An app is already running");
        var price = app.Pricing == PricingMode.Free ? 0 : app.PriceAgorot;
        if (price > 0)
        {
            if (customer == null) throw new InsufficientFundsException();
            store.Charge(customer.Value, price, app.Name);
        }
        try { _running = launcher.Launch(app); }
        catch
        {
            if (price > 0) store.Refund(customer!.Value, price, app.Name);
            throw;
        }
        Current = app;
        _paidUntil = clock.GetTimestamp() + clock.TimestampFrequency * 60;
    }

    public void Tick()
    {
        if (Current == null) return;
        if (_running!.HasExited) { End(false); return; }
        if (Current.Pricing != PricingMode.PerMinute || clock.GetTimestamp() < _paidUntil) return;
        try
        {
            store.Charge(customer!.Value, Current.PriceAgorot, Current.Name);
            // A long gap (sleep, hang) is charged as one minute, never in arrears.
            _paidUntil = Math.Max(_paidUntil, clock.GetTimestamp() - clock.TimestampFrequency) + clock.TimestampFrequency * 60;
        }
        catch (InsufficientFundsException) { End(true); }
    }

    public void ActivateApp() => _running?.Activate();

    public void StopApp() { if (Current != null) End(false); }

    private void End(bool outOfFunds)
    {
        var app = _running;
        _running = null;
        Current = null;
        try { app?.Kill(); } finally { AppEnded?.Invoke(outOfFunds); }
    }
}
