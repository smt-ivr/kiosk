namespace Kiosk.Core;

public enum OrderKind { Message, End, Free, Exit }

/// <summary>Something that the owner asked a screen to do from the site.</summary>
public sealed record Order(OrderKind Kind, string Text = "", int Minutes = 0);

/// <summary>A kiosk screen that is open now.</summary>
public sealed record ScreenState(string Id, string Customer, string App, double? SecondsLeft, long Balance);

/// <summary>The open screens, shared by the backends that serve them and by the connection to the site.</summary>
public sealed class ScreenHub(TimeProvider clock)
{
    private sealed class Entry { public required ScreenState State; public long Seen; public Queue<Order> Orders = []; }
    private readonly Dictionary<string, Entry> _all = [];

    /// <summary>Called by a screen about once a second. Returns the next order for it.</summary>
    public Order? Report(ScreenState s)
    {
        lock (_all)
        {
            if (!_all.TryGetValue(s.Id, out var e)) _all[s.Id] = e = new Entry { State = s };
            (e.State, e.Seen) = (s, clock.GetTimestamp());
            return e.Orders.TryDequeue(out var o) ? o : null;
        }
    }

    /// <summary>A closed screen disappears after a few seconds without a report.</summary>
    public List<ScreenState> List()
    {
        lock (_all)
        {
            foreach (var gone in _all.Where(x => clock.GetElapsedTime(x.Value.Seen) > TimeSpan.FromSeconds(8)).Select(x => x.Key).ToList()) _all.Remove(gone);
            return [.. _all.Values.Select(x => x.State)];
        }
    }

    public bool Send(string id, Order order)
    {
        List();
        lock (_all)
        {
            if (!_all.TryGetValue(id, out var e) || e.Orders.Count >= 10) return false;
            e.Orders.Enqueue(order);
            return true;
        }
    }
}
