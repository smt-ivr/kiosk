using System.Text.Json;
using System.Text.Json.Nodes;

namespace Kiosk.Core;

/// <summary>
/// Everything the site may ask of this computer. The owner's choices in the program are enforced here, not on the site.
/// The program file of an app cannot be set from the site, so someone who gets into the site cannot run anything of their own here.
/// </summary>
public sealed class Management(Store store, ScreenHub screens, string version, Func<Task>? release = null, Action? restart = null)
{
    private const string Note = "דרך האתר";
    private readonly Customers _customers = new(store);

    private sealed class NotAllowedException : Exception;

    public static string Code(Exception e) => e switch
    {
        NotAllowedException => "denied", DuplicateCustomerException => "duplicate", KeyNotFoundException => "missing",
        ArgumentException or JsonException or InvalidOperationException or FormatException => "argument", _ => "other",
    };

    public async Task<object?> Call(string method, JsonObject a)
    {
        var allowed = CloudOptions.Load(store);
        void Manage() { if (!allowed.Manage) throw new NotAllowedException(); }
        void Control() { if (!allowed.Control) throw new NotAllowedException(); }
        T Get<T>(string name) => a[name] is { } v ? v.Deserialize<T>(JsonSerializerOptions.Web)! : throw new ArgumentException("Missing " + name);
        string? Text(string name) => (string?)a[name];
        long Sum() => Get<long>("sum") is > 0 and <= 10_000_000 and var s ? s : throw new ArgumentException("Bad amount");
        Customer Who() => store.GetCustomer(Get<long>("id")) ?? throw new KeyNotFoundException();

        switch (method)
        {
            case "overview":
                var today = DateTime.Today;
                var month = new DateTime(today.Year, today.Month, 1);
                return new
                {
                    version, allowed.Manage, allowed.Control, canRelease = release != null, canRestart = restart != null, room = KioskOptions.Load(store).Room,
                    usedToday = store.RevenueSince(today), usedMonth = store.RevenueSince(month), usedYear = store.RevenueSince(new DateTime(today.Year, 1, 1)),
                    loadedToday = store.LoadedSince(today), loadedMonth = store.LoadedSince(month), customers = store.CustomerCount,
                    screens = screens.List(), ledger = Ledger(null, 10), backup = store.GetSetting(Store.BackupSetting),
                };
            case "ledger": return Ledger(null, 200);
            case "screens": return screens.List();

            // ---- customers ----
            case "customers":
                var find = (Text("find") ?? "").Trim();
                return store.SearchCustomers(Identity.Phone(find) ?? find);
            case "customer": return new { customer = Who(), ledger = Ledger(Who().Id, 50) };
            case "load": Manage(); store.TopUp(Who().Id, Sum(), Note); return Who();
            case "reduce": Manage(); store.Reduce(Who().Id, Sum()); return Who();
            case "addCustomer": Manage(); return _customers.Create(Text("name") ?? "", Text("nationalId"), Text("phone"), Text("password") ?? "");
            case "setPassword": Manage(); _customers.SetPassword(Who().Id, Get<string>("password")); return null;
            case "blockCustomer": Manage(); store.SetCustomerActive(Who().Id, !Get<bool>("on")); return Who();
            case "deleteCustomer": Manage(); store.DeleteCustomer(Who().Id); return null;

            // ---- coupons ----
            case "coupons": return store.GetVouchers().Take(200);
            case "addCoupons":
                Manage();
                var (value, count) = (Sum(), Get<int>("count"));
                if (count is < 1 or > 200) throw new ArgumentException("Bad count");
                return Enumerable.Range(0, count).Select(_ => store.CreateVoucher(value).Code).ToList();
            case "blockCoupon": Manage(); store.SetVoucherActive(Get<string>("code"), !Get<bool>("on")); return null;

            // ---- apps ----
            case "apps": return store.GetApps();
            case "saveApp":
                Manage();
                var app = store.GetApps().FirstOrDefault(x => x.Id == Get<long>("id")) ?? throw new KeyNotFoundException();
                var pricing = Get<PricingMode>("pricing");
                if (!Enum.IsDefined(pricing)) throw new ArgumentException("Bad pricing");
                var rules = a["rules"].Deserialize<AppRules>(JsonSerializerOptions.Web) ?? new AppRules();
                // Which programs an app may open is, like its file, chosen only at the computer.
                rules = rules with { AllowedPrograms = app.Rules?.AllowedPrograms ?? "", MaxMinutes = Math.Clamp(rules.MaxMinutes, 0, 1440) };
                store.SaveApp(app with { Name = Get<string>("name").Trim(), Pricing = pricing, PriceAgorot = pricing == PricingMode.Free ? 0 : Get<long>("price"), Enabled = Get<bool>("enabled"), Rules = rules == new AppRules() ? null : rules });
                return null;
            case "deleteApp": Manage(); store.DeleteApp(Get<long>("id")); return null;

            // ---- settings ----
            case "settings": return new { options = KioskOptions.Load(store), login = _customers.Mode, signUp = _customers.SelfSignUp };
            case "saveSettings":
                Manage();
                var (o, now) = (Get<KioskOptions>("options"), KioskOptions.Load(store));
                var login = Get<LoginMode>("login");
                if (!Enum.IsDefined(login) || o.RoomPriceAgorot is < 0 or > 10_000_000 || !System.Text.RegularExpressions.Regex.IsMatch(o.Accent, "^#[0-9A-Fa-f]{6}$")) throw new ArgumentException("Bad settings");
                // The mode and the sites also need changes in Windows, which are made at the computer.
                (o with
                {
                    Room = now.Room, Sites = now.Sites, Title = string.IsNullOrWhiteSpace(o.Title) ? now.Title : o.Title.Trim(), Subtitle = (o.Subtitle ?? "").Trim(),
                    IdleMinutes = Math.Clamp(o.IdleMinutes, 1, 60), WarnMinutes = Math.Clamp(o.WarnMinutes, 0, 30), RoomMaxMinutes = Math.Clamp(o.RoomMaxMinutes, 0, 1440),
                }).Save(store);
                (_customers.Mode, _customers.SelfSignUp) = (login, Get<bool>("signUp"));
                return null;

            // ---- the computer ----
            case "order":
                Control();
                var order = new Order(Get<OrderKind>("kind"), Text("text") ?? "", (int?)a["minutes"] ?? 0);
                if (!Enum.IsDefined(order.Kind) || order.Text.Length > 300 || order.Kind == OrderKind.Free && order.Minutes is < 1 or > 1440
                    || order.Kind == OrderKind.Message && string.IsNullOrWhiteSpace(order.Text)) throw new ArgumentException("Bad order");
                if (order.Kind == OrderKind.Free && !KioskOptions.Load(store).Room) throw new ArgumentException("Only in a computer room");
                return screens.Send(Get<string>("screen"), order) ? null : throw new KeyNotFoundException();
            case "release": Control(); await (release ?? throw new NotAllowedException())(); return null;
            case "restart": Control(); (restart ?? throw new NotAllowedException())(); return null;
            case "backup": Manage(); await CloudClient.Backup(allowed, store); return null;
            default: throw new ArgumentException("Unknown request");
        }
    }

    private object Ledger(long? customer, int limit) => store.GetLedger(limit, customer).Select(l => new
    {
        at = l.AtUtc, l.Kind, sum = l.AmountAgorot, l.Note, l.Code, who = l.CustomerId is { } id && customer == null ? store.GetCustomer(id)?.Name ?? "לקוח שנמחק" : "",
    }).ToList();
}
