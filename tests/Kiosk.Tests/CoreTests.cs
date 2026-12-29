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

    private Session NewSession(long balance) => new(_store, _launcher, _clock, NewCustomer(balance).Id);

    private Customer NewCustomer(long balance)
    {
        var c = new Customers(_store).Create("ישראל", null, "050" + (++_n).ToString("0000000"), "1234");
        _store.TopUp(c.Id, balance);
        return _store.GetCustomer(c.Id)!;
    }
    private int _n;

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
    public void Free_app_needs_no_account_and_paid_app_does()
    {
        var s = new Session(_store, _launcher, _clock, null);
        Assert.Throws<InsufficientFundsException>(() => s.Launch(Timed));
        s.Launch(Free); _launcher.HasExited = true; s.Tick(); Assert.Null(s.Current);
    }

    [Fact]
    public void Blocked_customer_cannot_pay()
    {
        var s = NewSession(100); _store.SetCustomerActive(s.CustomerId!.Value, false);
        Assert.Equal(0, s.Balance);
        Assert.Throws<InsufficientFundsException>(() => s.Launch(Fixed));
    }

    [Fact]
    public void Coupon_moves_to_the_account_once()
    {
        var a = NewCustomer(100); var b = NewCustomer(100);
        var v = _store.CreateVoucher(500);
        Assert.Matches("^[0-9]{10}$", v.Code);
        Assert.Equal(500, _store.Redeem(a.Id, v.Code));
        Assert.Null(_store.Redeem(a.Id, v.Code)); Assert.Null(_store.Redeem(b.Id, v.Code)); Assert.Null(_store.Redeem(b.Id, "nope"));
        _store.Charge(a.Id, 150, "x");
        Assert.Equal(450, _store.GetCustomer(a.Id)!.BalanceAgorot);
        Assert.Equal(450, _store.GetLedger(customer: a.Id).Sum(l => l.AmountAgorot));
        Assert.Equal(100, _store.GetCustomer(b.Id)!.BalanceAgorot);
        var blocked = _store.CreateVoucher(500); _store.SetVoucherActive(blocked.Code, false);
        Assert.Null(_store.Redeem(b.Id, blocked.Code));
    }

    [Fact]
    public void Sign_in_follows_the_chosen_mode()
    {
        var all = new Customers(_store);
        var c = all.Create("א", "123456782", "050-1234567", "1234");
        Assert.Equal(c.Id, all.SignIn("123456782", "1234")!.Id);
        Assert.Equal(c.Id, all.SignIn("+972501234567", "1234")!.Id);
        Assert.Null(all.SignIn("0501234567", "12345"));
        Assert.Throws<DuplicateCustomerException>(() => all.Create("ב", null, "0501234567", "1234"));
        Assert.Throws<ArgumentException>(() => all.Create("ב", "123456789", null, "1234"));
        Assert.Throws<ArgumentException>(() => all.Create("ב", null, "0501112222", "123"));
        all.Mode = LoginMode.Phone;
        Assert.Null(all.SignIn("123456782", "1234")); Assert.NotNull(all.SignIn("0501234567", "1234"));
        Assert.Throws<ArgumentException>(() => all.Create("ב", "000000018", null, "1234"));
        all.Mode = LoginMode.NationalId;
        Assert.Null(all.SignIn("0501234567", "1234"));
        Assert.Null(all.Create("ב", "000000018", "0509999999", "1234").Phone);
        all.SetPassword(c.Id, "9999"); Assert.NotNull(all.SignIn("123456782", "9999"));
        _store.SetCustomerActive(c.Id, false); Assert.Null(all.SignIn("123456782", "9999"));
    }

    [Fact]
    public void Data_of_older_versions_opens()
    {
        var old = _file + ".old";
        using (var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={old};Pooling=False"))
        {
            db.Open();
            using var c = db.CreateCommand();
            c.CommandText = """
                CREATE TABLE vouchers(code TEXT PRIMARY KEY, balance INTEGER NOT NULL, created TEXT NOT NULL, active INTEGER NOT NULL);
                CREATE TABLE ledger(id INTEGER PRIMARY KEY AUTOINCREMENT, at TEXT NOT NULL, code TEXT NOT NULL, kind TEXT NOT NULL, amount INTEGER NOT NULL, note TEXT NOT NULL);
                INSERT INTO vouchers VALUES('0123456789', 700, '2026-12-29T20:00:00.0000000Z', 1);
                INSERT INTO ledger(at,code,kind,amount,note) VALUES('2026-12-29T20:00:00.0000000Z','0123456789','load',700,'');
                """;
            c.ExecuteNonQuery();
        }
        using (var s = new Store(old))
        {
            Assert.Single(s.GetLedger());
            Assert.Equal(700, s.Redeem(new Customers(s).Create("א", null, "0501234567", "1234").Id, "0123456789"));
        }
        using (new Store(old)) { }
        foreach (var x in new[] { "", "-wal", "-shm" }) File.Delete(old + x);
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
