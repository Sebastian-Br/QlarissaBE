namespace Qlarissa.Infrastructure.DB.Entities.DataCorrections;

// Copies of market data values, stored as columns of the request or revision that owns them (EF owned types).
// They never reference the live DailyPrices, DividendPayout or Split rows, so later changes to the market data
// do not alter a correction request's history.

public sealed class DailyPriceSnapshot
{
    public DateOnly Date { get; set; }
    public double Open { get; set; }
    public double High { get; set; }
    public double Low { get; set; }
    public double Close { get; set; }
    public double Average { get; set; }

    public static DailyPriceSnapshot FromDomain(Domain.Securities.MarketData.DailyPrice price) => new()
    {
        Date = price.Date,
        Open = price.Open,
        High = price.High,
        Low = price.Low,
        Close = price.Close,
        Average = price.Average,
    };

    public Domain.Securities.MarketData.DailyPrice ToDomain() => new()
    {
        Date = Date,
        Open = Open,
        High = High,
        Low = Low,
        Close = Close,
        Average = Average,
    };
}

public sealed class DividendPayoutSnapshot
{
    public DateOnly PayoutDate { get; set; }
    public double PayoutAmount { get; set; }

    public static DividendPayoutSnapshot FromDomain(Domain.Securities.MarketData.DividendPayout payout) => new()
    {
        PayoutDate = payout.PayoutDate,
        PayoutAmount = payout.PayoutAmount,
    };

    public Domain.Securities.MarketData.DividendPayout ToDomain() => new()
    {
        PayoutDate = PayoutDate,
        PayoutAmount = PayoutAmount,
    };
}

public sealed class SplitSnapshot
{
    public DateOnly Date { get; set; }
    public double SplitRatio { get; set; }

    public static SplitSnapshot FromDomain(Domain.Securities.MarketData.Split split) => new()
    {
        Date = split.Date,
        SplitRatio = split.SplitRatio,
    };

    public Domain.Securities.MarketData.Split ToDomain() => new()
    {
        Date = Date,
        SplitRatio = SplitRatio,
    };
}
