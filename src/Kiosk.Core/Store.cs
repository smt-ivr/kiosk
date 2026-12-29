using System.Globalization;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace Kiosk.Core;

/// <summary>SQLite persistence. Every balance change is written with its ledger entry in one transaction.</summary>
public sealed class Store : IDisposable
{
    private readonly SqliteConnection _db;
    private readonly object _gate = new();

    public Store(string path)
    {
        _db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        _db.Open();
        Exec("""
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS settings(key TEXT PRIMARY KEY, value TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS apps(id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL, path TEXT NOT NULL,
                arguments TEXT NOT NULL, pricing INTEGER NOT NULL, price INTEGER NOT NULL CHECK(price >= 0), enabled INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS vouchers(code TEXT PRIMARY KEY, balance INTEGER NOT NULL CHECK(balance >= 0),
                created TEXT NOT NULL, active INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS ledger(id INTEGER PRIMARY KEY AUTOINCREMENT, at TEXT NOT NULL, code TEXT NOT NULL,
                kind TEXT NOT NULL, amount INTEGER NOT NULL, note TEXT NOT NULL);
            """);
    }

    private SqliteCommand Cmd(string sql, params (string, object)[] args)
    {
        var c = _db.CreateCommand();
        c.CommandText = sql;
        foreach (var (k, v) in args) c.Parameters.AddWithValue(k, v);
        return c;
    }

    private int Exec(string sql, params (string, object)[] args)
    {
        lock (_gate) { using var c = Cmd(sql, args); return c.ExecuteNonQuery(); }
    }

    private List<T> Query<T>(string sql, Func<SqliteDataReader, T> map, params (string, object)[] args)
    {
        lock (_gate)
        {
            using var c = Cmd(sql, args);
            using var r = c.ExecuteReader();
            var list = new List<T>();
            while (r.Read()) list.Add(map(r));
            return list;
        }
    }

    private static string Now() => DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
    private static DateTime Date(string s) => DateTime.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    private long _version = -1;

    /// <summary>True when another program (the owner managing from another Windows user) changed the data since the last call.</summary>
    public bool ChangedElsewhere()
    {
        var now = Query("PRAGMA data_version", r => r.GetInt64(0))[0];
        var changed = _version != -1 && now != _version;
        _version = now;
        return changed;
    }

    // ---- settings ----
    public string? GetSetting(string key) =>
        Query("SELECT value FROM settings WHERE key=$k", r => r.GetString(0), ("$k", key)).FirstOrDefault();

    public void SetSetting(string key, string value) =>
        Exec("INSERT INTO settings VALUES($k,$v) ON CONFLICT(key) DO UPDATE SET value=$v", ("$k", key), ("$v", value));

    // ---- apps ----
    public List<KioskApp> GetApps(bool onlyEnabled = false) =>
        Query("SELECT id,name,path,arguments,pricing,price,enabled FROM apps" + (onlyEnabled ? " WHERE enabled=1" : "") + " ORDER BY id",
            r => new KioskApp(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), (PricingMode)r.GetInt32(4), r.GetInt64(5), r.GetBoolean(6)));

    /// <summary>Inserts when Id is 0, otherwise updates.</summary>
    public void SaveApp(KioskApp a)
    {
        if (string.IsNullOrWhiteSpace(a.Name) || string.IsNullOrWhiteSpace(a.Path)) throw new ArgumentException("Name and path are required");
        if (a.PriceAgorot < 0 || (a.Pricing != PricingMode.Free && a.PriceAgorot == 0)) throw new ArgumentException("Price must be positive");
        var args = new (string, object)[] { ("$i", a.Id), ("$n", a.Name), ("$p", a.Path), ("$a", a.Arguments), ("$m", (int)a.Pricing), ("$c", a.PriceAgorot), ("$e", a.Enabled) };
        Exec(a.Id == 0
            ? "INSERT INTO apps(name,path,arguments,pricing,price,enabled) VALUES($n,$p,$a,$m,$c,$e)"
            : "UPDATE apps SET name=$n,path=$p,arguments=$a,pricing=$m,price=$c,enabled=$e WHERE id=$i", args);
    }

    public void DeleteApp(long id) => Exec("DELETE FROM apps WHERE id=$i", ("$i", id));

    // ---- vouchers ----
    public Voucher CreateVoucher(long agorot)
    {
        if (agorot <= 0) throw new ArgumentException("Amount must be positive");
        var code = "";
        do
        {
            code = "";
            for (var i = 0; i < 10; i++) code += (char)('0' + RandomNumberGenerator.GetInt32(10));
        } while (FindVoucher(code) != null);
        InTransaction(() =>
        {
            Exec("INSERT INTO vouchers VALUES($c,$b,$t,1)", ("$c", code), ("$b", agorot), ("$t", Now()));
            Log(code, "load", agorot, "");
        });
        return FindVoucher(code)!;
    }

    public Voucher? FindVoucher(string code) =>
        Query("SELECT code,balance,created,active FROM vouchers WHERE code=$c", MapVoucher, ("$c", code)).FirstOrDefault();

    public List<Voucher> GetVouchers() =>
        Query("SELECT code,balance,created,active FROM vouchers ORDER BY created DESC", MapVoucher);

    private static Voucher MapVoucher(SqliteDataReader r) => new(r.GetString(0), r.GetInt64(1), Date(r.GetString(2)), r.GetBoolean(3));

    public void SetVoucherActive(string code, bool active) =>
        Exec("UPDATE vouchers SET active=$a WHERE code=$c", ("$a", active), ("$c", code));

    public void TopUp(string code, long agorot, string note = "")
    {
        if (agorot <= 0) throw new ArgumentException("Amount must be positive");
        InTransaction(() =>
        {
            if (Exec("UPDATE vouchers SET balance=balance+$a WHERE code=$c", ("$a", agorot), ("$c", code)) == 0)
                throw new KeyNotFoundException("Unknown code");
            Log(code, "load", agorot, note);
        });
    }

    /// <summary>Charges the full amount or nothing at all.</summary>
    public void Charge(string code, long agorot, string note)
    {
        if (agorot <= 0) throw new ArgumentException("Amount must be positive");
        InTransaction(() =>
        {
            if (Exec("UPDATE vouchers SET balance=balance-$a WHERE code=$c AND active=1 AND balance>=$a", ("$a", agorot), ("$c", code)) == 0)
                throw new InsufficientFundsException();
            Log(code, "charge", -agorot, note);
        });
    }

    /// <summary>Returns a charge, for example when the application failed to start.</summary>
    public void Refund(string code, long agorot, string note) => InTransaction(() =>
    {
        Exec("UPDATE vouchers SET balance=balance+$a WHERE code=$c", ("$a", agorot), ("$c", code));
        Log(code, "refund", agorot, note);
    });

    public List<LedgerEntry> GetLedger(int limit = 200) =>
        Query("SELECT at,code,kind,amount,note FROM ledger ORDER BY id DESC LIMIT $l",
            r => new LedgerEntry(Date(r.GetString(0)), r.GetString(1), r.GetString(2), r.GetInt64(3), r.GetString(4)), ("$l", limit));

    /// <summary>Net usage revenue (charges minus refunds) since the given time.</summary>
    public long RevenueSince(DateTime utc) =>
        Query("SELECT COALESCE(-SUM(amount),0) FROM ledger WHERE kind IN ('charge','refund') AND at>=$t",
            r => r.GetInt64(0), ("$t", utc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)))[0];

    private void Log(string code, string kind, long amount, string note) =>
        Exec("INSERT INTO ledger(at,code,kind,amount,note) VALUES($t,$c,$k,$a,$n)", ("$t", Now()), ("$c", code), ("$k", kind), ("$a", amount), ("$n", note));

    private void InTransaction(Action body)
    {
        lock (_gate)
        {
            Exec("BEGIN IMMEDIATE");
            try { body(); Exec("COMMIT"); }
            catch { Exec("ROLLBACK"); throw; }
        }
    }

    public void Dispose() => _db.Dispose();
}
