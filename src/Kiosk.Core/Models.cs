namespace Kiosk.Core;

public enum PricingMode { Free, PerMinute, PerLaunch }

/// <summary>An application offered on the kiosk. Prices are in agorot (1/100 of a shekel).</summary>
public sealed record KioskApp(
    long Id, string Name, string Path, string Arguments, PricingMode Pricing, long PriceAgorot, bool Enabled = true, AppRules? Rules = null);

/// <summary>A one-time coupon. Its whole value moves to the account that redeems it.</summary>
public sealed record Voucher(string Code, long BalanceAgorot, DateTime CreatedUtc, bool Active);

public sealed record LedgerEntry(DateTime AtUtc, long? CustomerId, string Code, string Kind, long AmountAgorot, string Note);

public sealed class InsufficientFundsException() : Exception("Insufficient balance");

public interface IRunningApp
{
    bool HasExited { get; }
    void Kill();
    void Activate() { }
    IReadOnlyList<int> ProcessIds => [];
}
public interface IAppLauncher { IRunningApp Launch(KioskApp app); }
