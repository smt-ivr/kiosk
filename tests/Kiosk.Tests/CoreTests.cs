using Kiosk.Core;

namespace Kiosk.Tests;

sealed class FakeClock : TimeProvider
{
    private DateTimeOffset _now = DateTimeOffset.UtcNow;
    public override DateTimeOffset GetUtcNow() => _now;
    public override long GetTimestamp() => _now.UtcTicks;
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public void Advance(double seconds) => _now = _now.AddSeconds(seconds);
}

sealed class FakeLauncher : IAppLauncher, IRunningApp
{
    public bool Fail, Killed;
    public bool HasExited { get; set; }
    public IRunningApp Launch(KioskApp app) => Fail ? throw new FileNotFoundException() : this;
    public void Kill() => Killed = true;
}

public sealed class CoreTests : IDisposable
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".db");
    private readonly Store _store;
    private readonly FakeClock _clock = new();
    private readonly FakeLauncher _launcher = new();
    private static readonly KioskApp Timed = new(1, "Timed", "x", "", PricingMode.PerMinute, 50);
    private static readonly KioskApp Fixed = new(2, "Fixed", "x", "", PricingMode.PerLaunch, 80);
    private static readonly KioskApp Free = new(3, "Free", "x", "", PricingMode.Free, 0);

    public CoreTests() => _store = new Store(_file);
    public void Dispose() { _store.Dispose(); foreach (var s in new[] { "", "-wal", "-shm" }) File.Delete(_file + s); }

    private Session NewSession(long balance) => new(_store, _launcher, _clock, _store.CreateVoucher(balance).Code);

    [Fact]
    public void PerMinute_charges_in_advance_and_closes_when_money_ends()
    {
        var s = NewSession(120); bool? ended = null; s.AppEnded += b => ended = b;
        s.Launch(Timed);
        Assert.Equal(70, s.Balance);
        Assert.Equal(TimeSpan.FromMinutes(2), s.TimeLeft);
        _clock.Advance(59); s.Tick(); Assert.Equal(70, s.Balance);
        _clock.Advance(1); s.Tick(); Assert.Equal(20, s.Balance);
        _clock.Advance(60); s.Tick();
        Assert.True(ended); Assert.True(_launcher.Killed); Assert.Null(s.Current); Assert.Equal(20, s.Balance);
    }

    [Fact]
    public void Long_gap_is_charged_as_one_minute()
    {
        var s = NewSession(1000); s.Launch(Timed);
        _clock.Advance(3600); s.Tick(); s.Tick(); _clock.Advance(1); s.Tick();
        Assert.Equal(900, s.Balance);
    }

    [Fact]
    public void PerLaunch_charges_once()
    {
        var s = NewSession(100); s.Launch(Fixed);
        _clock.Advance(600); s.Tick();
        Assert.Equal(20, s.Balance); Assert.Null(s.TimeLeft);
        s.StopApp();
        Assert.Throws<InsufficientFundsException>(() => s.Launch(Fixed));
        Assert.Equal(20, s.Balance);
    }

    [Fact]
    public void Failed_launch_is_refunded()
    {
        var s = NewSession(100); _launcher.Fail = true;
        Assert.Throws<FileNotFoundException>(() => s.Launch(Fixed));
        Assert.Equal(100, s.Balance); Assert.Equal(0, _store.RevenueSince(DateTime.UtcNow.AddDays(-1)));
    }

    [Fact]
    public void Free_app_needs_no_code_and_paid_app_does()
    {
        var s = new Session(_store, _launcher, _clock, null);
        Assert.Throws<InsufficientFundsException>(() => s.Launch(Timed));
        s.Launch(Free); _launcher.HasExited = true; s.Tick(); Assert.Null(s.Current);
    }

    [Fact]
    public void Disabled_code_cannot_pay()
    {
        var s = NewSession(100); _store.SetVoucherActive(s.Code!, false);
        Assert.Equal(0, s.Balance);
        Assert.Throws<InsufficientFundsException>(() => s.Launch(Fixed));
    }

    [Fact]
    public void Topup_and_ledger_match_balance()
    {
        var v = _store.CreateVoucher(500); _store.TopUp(v.Code, 250); _store.Charge(v.Code, 100, "x");
        Assert.Equal(650, _store.FindVoucher(v.Code)!.BalanceAgorot);
        Assert.Equal(650, _store.GetLedger().Sum(l => l.AmountAgorot));
        Assert.Throws<KeyNotFoundException>(() => _store.TopUp("nope", 5));
        Assert.Matches("^[0-9]{10}$", v.Code);
    }

    [Fact]
    public void Owner_changes_are_seen_by_the_kiosk()
    {
        using var owner = new Store(_file);
        Assert.False(_store.ChangedElsewhere());
        _store.SetSetting("title", "a"); Assert.False(_store.ChangedElsewhere());
        owner.CreateVoucher(100); Assert.True(_store.ChangedElsewhere()); Assert.False(_store.ChangedElsewhere());
        Assert.Single(_store.GetVouchers());
    }

    [Fact]
    public void Password_and_limiter()
    {
        var p = new AdminPassword(_store); Assert.False(p.IsSet); Assert.False(p.Verify(""));
        p.Set("secret1"); Assert.True(p.Verify("secret1")); Assert.False(p.Verify("secret2"));
        var l = new AttemptLimiter(_clock);
        for (var i = 0; i < 5; i++) { Assert.False(l.IsLocked); l.Failed(); }
        Assert.True(l.IsLocked); _clock.Advance(61); Assert.False(l.IsLocked);
    }
}
