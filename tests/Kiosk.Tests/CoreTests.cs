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
    public CoreTests()
    {
        _store = new Store(_file);
        _store.SaveApp(new KioskApp(0, "Timed", "x", "", PricingMode.PerMinute, 50));
        _store.SaveApp(new KioskApp(0, "Fixed", "x", "", PricingMode.PerLaunch, 80));
        _store.SaveApp(new KioskApp(0, "Free", "x", "", PricingMode.Free, 0, true, new AppRules { MaxMinutes = 5, Print = true }));
    }
    private const long Timed = 1, Fixed = 2, Free = 3;
    public void Dispose() { _store.Dispose(); foreach (var s in new[] { "", "-wal", "-shm" }) File.Delete(_file + s); }

    private LocalBackend SignedIn(long balance)
    {
        var b = new LocalBackend(_store, _clock);
        Assert.NotNull(b.SignIn(NewCustomer(balance).Phone!, "1234"));
        return b;
    }

    private Customer NewCustomer(long balance)
    {
        var c = new Customers(_store).Create("ישראל", null, "050" + (++_n).ToString("0000000"), "1234");
        _store.TopUp(c.Id, balance);
        return _store.GetCustomer(c.Id)!;
    }
    private int _n;

    [Fact]
    public void PerMinute_charges_in_advance_and_ends_when_money_ends()
    {
        var s = SignedIn(120);
        s.Start(Timed);
        Assert.Equal(70, s.Tick().Balance); Assert.Equal(120, s.Tick().SecondsLeft);
        _clock.Advance(59); Assert.Equal(70, s.Tick().Balance);
        _clock.Advance(1); Assert.Equal(20, s.Tick().Balance);
        _clock.Advance(60); var end = s.Tick();
        Assert.Equal(EndReason.Funds, end.Ended); Assert.False(end.Running); Assert.Equal(20, end.Balance);
    }

    [Fact]
    public void Long_gap_is_charged_as_one_minute()
    {
        var s = SignedIn(1000); s.Start(Timed);
        _clock.Advance(3600); s.Tick(); s.Tick(); _clock.Advance(1);
        Assert.Equal(900, s.Tick().Balance);
    }

    [Fact]
    public void PerLaunch_charges_once_and_a_failed_launch_is_returned()
    {
        var s = SignedIn(100); s.Start(Fixed);
        _clock.Advance(600); Assert.Equal(20, s.Tick().Balance); Assert.Null(s.Tick().SecondsLeft);
        s.Stop(false);
        Assert.Throws<InsufficientFundsException>(() => s.Start(Fixed));
        var t = SignedIn(100); t.Start(Fixed); t.Stop(true); t.Stop(true);
        Assert.Equal(100, t.Tick().Balance);
    }

    [Fact]
    public void Free_app_needs_no_account_but_has_a_time_limit()
    {
        var s = new LocalBackend(_store, _clock);
        Assert.Throws<InsufficientFundsException>(() => s.Start(Timed));
        Assert.True(s.Start(Free).Rules!.Print);
        _clock.Advance(299); Assert.True(s.Tick().Running);
        _clock.Advance(1); Assert.Equal(EndReason.Limit, s.Tick().Ended);
    }

    [Fact]
    public void Computer_room_needs_an_account_and_charges_by_the_minute()
    {
        (KioskOptions.Load(_store) with { Room = true, RoomPriceAgorot = 0 }).Save(_store);
        Assert.Throws<InvalidOperationException>(() => new LocalBackend(_store, _clock).Start(0));
        (KioskOptions.Load(_store) with { RoomPriceAgorot = 30 }).Save(_store);
        var s = SignedIn(100); s.Start(0);
        _clock.Advance(60); Assert.Equal(40, s.Tick().Balance);
    }

    [Fact]
    public void Blocked_customer_cannot_pay()
    {
        var s = SignedIn(100); _store.SetCustomerActive(s.Me()!.Id, false);
        Assert.Null(s.Me()); Assert.Throws<InsufficientFundsException>(() => s.Start(Fixed));
    }

    [Fact]
    public async Task Locked_screen_works_through_the_service()
    {
        var name = "kiosk-test-" + Guid.NewGuid().ToString("N");
        using var listener = new System.IO.Pipes.NamedPipeServerStream(name, System.IO.Pipes.PipeDirection.InOut);
        var requests = 0;
        var server = Task.Run(() => { listener.WaitForConnection(); BackendServer.Serve(listener, new LocalBackend(_store, _clock), () => requests++); });
        var remote = new RemoteBackend(() =>
        {
            var c = new System.IO.Pipes.NamedPipeClientStream(".", name, System.IO.Pipes.PipeDirection.InOut); c.Connect(3000); return c;
        });
        var customer = NewCustomer(100);
        Assert.Equal("ברוכים הבאים", remote.Info().Options.Title); Assert.Equal(3, remote.Info().Apps.Count);
        Assert.Null(remote.SignIn(customer.Phone!, "9999")); Assert.Null(remote.Me());
        Assert.Equal(customer.Name, remote.SignIn(customer.Phone!, "1234")!.Name);
        Assert.Equal(500, remote.Redeem(_store.CreateVoucher(500).Code)); Assert.Null(remote.Redeem("nope"));
        Assert.Equal(80, remote.Start(Fixed).PriceAgorot); Assert.True(remote.Tick().Running); remote.Stop(false);
        Assert.Equal(520, remote.Me()!.BalanceAgorot); Assert.Equal(3, remote.History().Count);
        Assert.Throws<ArgumentException>(() => remote.SignUp("x", null, "12", "1234"));
        Assert.True(requests > 8);
        remote.Dispose(); await server.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void Mistaken_load_can_be_taken_back()
    {
        var c = NewCustomer(100);
        Assert.Equal(100, _store.Reduce(c.Id, 500)); Assert.Equal(0, _store.Reduce(c.Id, 500));
        Assert.Equal(0, _store.LoadedSince(DateTime.UtcNow.AddMinutes(-5)));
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
        var v = _store.DataVersion;
        _store.SetSetting("title", "a"); Assert.Equal(v, _store.DataVersion);
        owner.CreateVoucher(100); Assert.NotEqual(v, _store.DataVersion);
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
