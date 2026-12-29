using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Kiosk.Core;

/// <summary>SQLite persistence. Every balance change is written with its ledger entry in one transaction.</summary>
public sealed class Store : IDisposable
{
    public const string CloudSetting = "cloud", BackupSetting = "lastBackup";
    private readonly SqliteConnection _db;
    private readonly string _path;
    private readonly object _gate = new();

    public Store(string path)
    {
        _path = path;
        _db = Open(path);
        Prepare();
    }

    private static SqliteConnection Open(string path)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        db.Open();
        return db;
    }

    private void Prepare()
    {
        Exec("""
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS settings(key TEXT PRIMARY KEY, value TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS apps(id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL, path TEXT NOT NULL,
                arguments TEXT NOT NULL, pricing INTEGER NOT NULL, price INTEGER NOT NULL CHECK(price >= 0), enabled INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS vouchers(code TEXT PRIMARY KEY, balance INTEGER NOT NULL CHECK(balance >= 0),
                created TEXT NOT NULL, active INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS ledger(id INTEGER PRIMARY KEY AUTOINCREMENT, at TEXT NOT NULL, code TEXT NOT NULL,
                kind TEXT NOT NULL, amount INTEGER NOT NULL, note TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS customers(id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL, national_id TEXT UNIQUE,
                phone TEXT UNIQUE, password TEXT NOT NULL, balance INTEGER NOT NULL DEFAULT 0 CHECK(balance >= 0),
                active INTEGER NOT NULL DEFAULT 1, created TEXT NOT NULL);
            """);
        // Databases of versions before 0.4 have no customers.
        if (Query("SELECT COUNT(*) FROM pragma_table_info('ledger') WHERE name='customer'", r => r.GetInt64(0))[0] == 0)
            Exec("ALTER TABLE ledger ADD COLUMN customer INTEGER");
        if (Query("SELECT COUNT(*) FROM pragma_table_info('apps') WHERE name='rules'", r => r.GetInt64(0))[0] == 0)
            Exec("ALTER TABLE apps ADD COLUMN rules TEXT NOT NULL DEFAULT ''");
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

    /// <summary>Changes when another program changed the data.</summary>
    public long DataVersion => Query("PRAGMA data_version", r => r.GetInt64(0))[0];

    // ---- settings ----
    public string? GetSetting(string key) =>
        Query("SELECT value FROM settings WHERE key=$k", r => r.GetString(0), ("$k", key)).FirstOrDefault();

    public void SetSetting(string key, string value) =>
        Exec("INSERT INTO settings VALUES($k,$v) ON CONFLICT(key) DO UPDATE SET value=$v", ("$k", key), ("$v", value));

    // ---- apps ----
    public List<KioskApp> GetApps(bool onlyEnabled = false) =>
        Query("SELECT id,name,path,arguments,pricing,price,enabled,rules FROM apps" + (onlyEnabled ? " WHERE enabled=1" : "") + " ORDER BY id",
            r => new KioskApp(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), (PricingMode)r.GetInt32(4), r.GetInt64(5), r.GetBoolean(6),
                r.GetString(7) is { Length: > 0 } rules ? JsonSerializer.Deserialize<AppRules>(rules) : null));

    /// <summary>Inserts when Id is 0, otherwise updates.</summary>
    public void SaveApp(KioskApp a)
    {
        if (string.IsNullOrWhiteSpace(a.Name) || string.IsNullOrWhiteSpace(a.Path)) throw new ArgumentException("Name and path are required");
        if (a.PriceAgorot < 0 || (a.Pricing != PricingMode.Free && a.PriceAgorot == 0)) throw new ArgumentException("Price must be positive");
        var args = new (string, object)[] { ("$i", a.Id), ("$n", a.Name), ("$p", a.Path), ("$a", a.Arguments), ("$m", (int)a.Pricing), ("$c", a.PriceAgorot), ("$e", a.Enabled), ("$r", a.Rules == null ? "" : JsonSerializer.Serialize(a.Rules)) };
        Exec(a.Id == 0
            ? "INSERT INTO apps(name,path,arguments,pricing,price,enabled,rules) VALUES($n,$p,$a,$m,$c,$e,$r)"
            : "UPDATE apps SET name=$n,path=$p,arguments=$a,pricing=$m,price=$c,enabled=$e,rules=$r WHERE id=$i", args);
    }

    public void DeleteApp(long id) => Exec("DELETE FROM apps WHERE id=$i", ("$i", id));

    // ---- coupons ----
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
            Log(code, "issue", agorot, "");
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

    // ---- customers ----
    private const string CustomerColumns = "SELECT id,name,national_id,phone,balance,active FROM customers ";

    private static Customer MapCustomer(SqliteDataReader r) => new(r.GetInt64(0), r.GetString(1),
        r.IsDBNull(2) ? null : r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3), r.GetInt64(4), r.GetBoolean(5));

    internal Customer AddCustomer(string name, string? nationalId, string? phone, string passwordHash)
    {
        try
        {
            return GetCustomer(Query("INSERT INTO customers(name,national_id,phone,password,created) VALUES($n,$i,$p,$h,$t) RETURNING id", r => r.GetInt64(0),
                ("$n", name), ("$i", (object?)nationalId ?? DBNull.Value), ("$p", (object?)phone ?? DBNull.Value), ("$h", passwordHash), ("$t", Now()))[0])!;
        }
        catch (SqliteException e) when (e.SqliteErrorCode == 19) { throw new DuplicateCustomerException(); }
    }

    public Customer? GetCustomer(long id) => Query(CustomerColumns + "WHERE id=$i", MapCustomer, ("$i", id)).FirstOrDefault();

    internal List<Customer> FindCustomers(string? nationalId, string? phone) => Query(CustomerColumns + "WHERE national_id=$n OR phone=$p", MapCustomer,
        ("$n", (object?)nationalId ?? DBNull.Value), ("$p", (object?)phone ?? DBNull.Value));

    /// <summary>Customers whose name, identity number or phone contains the text.</summary>
    public List<Customer> SearchCustomers(string text, int limit = 100) => Query(CustomerColumns +
        "WHERE instr(name,$t)>0 OR instr(COALESCE(national_id,''),$t)>0 OR instr(COALESCE(phone,''),$t)>0 ORDER BY name LIMIT $l", MapCustomer, ("$t", text), ("$l", limit));

    internal string? GetPasswordHash(long id) => Query("SELECT password FROM customers WHERE id=$i", r => r.GetString(0), ("$i", id)).FirstOrDefault();
    internal void SetPasswordHash(long id, string hash) => Exec("UPDATE customers SET password=$h WHERE id=$i", ("$h", hash), ("$i", id));
    public void SetCustomerActive(long id, bool active) => Exec("UPDATE customers SET active=$a WHERE id=$i", ("$a", active), ("$i", id));

    /// <summary>Deletes the personal details. Past amounts stay in the report without them.</summary>
    public void DeleteCustomer(long id) => Exec("DELETE FROM customers WHERE id=$i", ("$i", id));

    public void TopUp(long customer, long agorot, string note = "")
    {
        if (agorot <= 0) throw new ArgumentException("Amount must be positive");
        InTransaction(() => AddBalance(customer, agorot, "load", "", note));
    }

    /// <summary>Takes back a mistaken load, down to zero at most. Returns what was taken.</summary>
    public long Reduce(long customer, long agorot)
    {
        long taken = 0;
        InTransaction(() =>
        {
            taken = Math.Min(agorot, GetCustomer(customer)?.BalanceAgorot ?? 0);
            if (taken <= 0) return;
            Exec("UPDATE customers SET balance=balance-$a WHERE id=$c", ("$a", taken), ("$c", customer));
            Log("", "reduce", -taken, "", customer);
        });
        return taken;
    }

    public long CustomerCount => Query("SELECT COUNT(*) FROM customers", r => r.GetInt64(0))[0];

    /// <summary>Net amount that the owner loaded since the given time.</summary>
    public long LoadedSince(DateTime utc) =>
        Query("SELECT COALESCE(SUM(amount),0) FROM ledger WHERE kind IN ('load','reduce') AND customer IS NOT NULL AND at>=$t",
            r => r.GetInt64(0), ("$t", utc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)))[0];

    /// <summary>Moves the coupon's value to the account; null when the coupon is unknown, blocked or used.</summary>
    public long? Redeem(long customer, string code)
    {
        long? value = null;
        InTransaction(() =>
        {
            if (FindVoucher(code) is not { Active: true, BalanceAgorot: > 0 } v) return;
            Exec("UPDATE vouchers SET balance=0, active=0 WHERE code=$c", ("$c", code));
            AddBalance(customer, v.BalanceAgorot, "coupon", code, "");
            value = v.BalanceAgorot;
        });
        return value;
    }

    private void AddBalance(long customer, long agorot, string kind, string code, string note)
    {
        if (Exec("UPDATE customers SET balance=balance+$a WHERE id=$c", ("$a", agorot), ("$c", customer)) == 0)
            throw new KeyNotFoundException("Unknown customer");
        Log(code, kind, agorot, note, customer);
    }

    /// <summary>Charges the full amount or nothing at all.</summary>
    public void Charge(long customer, long agorot, string note)
    {
        if (agorot <= 0) throw new ArgumentException("Amount must be positive");
        InTransaction(() =>
        {
            if (Exec("UPDATE customers SET balance=balance-$a WHERE id=$c AND active=1 AND balance>=$a", ("$a", agorot), ("$c", customer)) == 0)
                throw new InsufficientFundsException();
            Log("", "charge", -agorot, note, customer);
        });
    }

    /// <summary>Returns a charge, for example when the application failed to start.</summary>
    public void Refund(long customer, long agorot, string note) => InTransaction(() => AddBalance(customer, agorot, "refund", "", note));

    // ---- ledger ----
    public List<LedgerEntry> GetLedger(int limit = 200, long? customer = null) =>
        Query("SELECT at,customer,code,kind,amount,note FROM ledger" + (customer == null ? "" : " WHERE customer=$c") + " ORDER BY id DESC LIMIT $l",
            r => new LedgerEntry(Date(r.GetString(0)), r.IsDBNull(1) ? null : r.GetInt64(1), r.GetString(2), r.GetString(3), r.GetInt64(4), r.GetString(5)),
            ("$l", limit), ("$c", customer ?? 0));

    /// <summary>Net usage revenue (charges minus refunds) since the given time.</summary>
    public long RevenueSince(DateTime utc) =>
        Query("SELECT COALESCE(-SUM(amount),0) FROM ledger WHERE kind IN ('charge','refund') AND at>=$t",
            r => r.GetInt64(0), ("$t", utc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)))[0];

    private void Log(string code, string kind, long amount, string note, long? customer = null) =>
        Exec("INSERT INTO ledger(at,code,kind,amount,note,customer) VALUES($t,$c,$k,$a,$n,$u)", ("$t", Now()), ("$c", code), ("$k", kind),
            ("$a", amount), ("$n", note), ("$u", (object?)customer ?? DBNull.Value));

    private void InTransaction(Action body)
    {
        lock (_gate)
        {
            Exec("BEGIN IMMEDIATE");
            try { body(); Exec("COMMIT"); }
            catch { Exec("ROLLBACK"); throw; }
        }
    }

    // ---- backup ----
    /// <summary>A copy of the whole data, without the keys of the connection to the site.</summary>
    public byte[] Snapshot() => WithTemporaryFile(file =>
    {
        using (var copy = Open(file))
        {
            lock (_gate) _db.BackupDatabase(copy);
            using var c = copy.CreateCommand();
            c.CommandText = $"PRAGMA journal_mode=DELETE; DELETE FROM settings WHERE key IN ('{CloudSetting}','{BackupSetting}'); VACUUM;";
            c.ExecuteNonQuery();
        }
        return File.ReadAllBytes(file);
    });

    /// <summary>Replaces everything except the connection to the site. The replaced data is kept in a file next to it.</summary>
    public void Restore(byte[] data)
    {
        File.WriteAllBytes(_path + ".before-restore", Snapshot());
        WithTemporaryFile(file =>
        {
            File.WriteAllBytes(file, data);
            using var from = Open(file);
            using (var check = from.CreateCommand())
            {
                check.CommandText = "SELECT COUNT(*) FROM settings"; // throws when this is not kiosk data
                check.ExecuteScalar();
            }
            lock (_gate)
            {
                var (cloud, backup) = (GetSetting(CloudSetting), GetSetting(BackupSetting));
                from.BackupDatabase(_db);
                Prepare();
                if (cloud != null) SetSetting(CloudSetting, cloud);
                if (backup != null) SetSetting(BackupSetting, backup);
            }
            return data;
        });
    }

    // Next to the data, because that folder is protected and the temporary folder of Windows is not.
    private byte[] WithTemporaryFile(Func<string, byte[]> work)
    {
        var file = $"{_path}.{Guid.NewGuid():N}.tmp";
        try { return work(file); }
        finally { foreach (var end in new[] { "", "-wal", "-shm", "-journal" }) File.Delete(file + end); }
    }

    public void Dispose() => _db.Dispose();
}
