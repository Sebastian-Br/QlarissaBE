namespace Qlarissa.Domain.Securities;

/// <summary>Market states as reported by yfinance (the "marketState" field).</summary>
public enum MarketState
{
    PrePre = 0,
    Pre = 1,
    Regular = 2,
    Post = 3,
    PostPost = 4,
    Closed = 5
}

public static class MarketStateNames
{
    /// <summary>Parses only the exact upper-case provider names (e.g. "PREPRE"); numbers and other spellings are rejected.</summary>
    public static bool TryParse(string? value, out MarketState state)
    {
        switch (value)
        {
            case "PREPRE": state = MarketState.PrePre; return true;
            case "PRE": state = MarketState.Pre; return true;
            case "REGULAR": state = MarketState.Regular; return true;
            case "POST": state = MarketState.Post; return true;
            case "POSTPOST": state = MarketState.PostPost; return true;
            case "CLOSED": state = MarketState.Closed; return true;
            default: state = default; return false;
        }
    }

    public static string ToName(this MarketState state) => state switch
    {
        MarketState.PrePre => "PREPRE",
        MarketState.Pre => "PRE",
        MarketState.Regular => "REGULAR",
        MarketState.Post => "POST",
        MarketState.PostPost => "POSTPOST",
        MarketState.Closed => "CLOSED",
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "Unknown market state.")
    };
}

/// <summary>A market state observed by the poller at <see cref="ObservedAtUtc"/>; this is not the exact transition time.</summary>
public class ExchangeMarketObservation
{
    public long Id { get; set; }

    public string ExchangeShortName { get; set; } = string.Empty;

    public MarketState State { get; set; }

    public DateTime ObservedAtUtc { get; set; }
}
