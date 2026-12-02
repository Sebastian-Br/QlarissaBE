namespace Qlarissa.Domain.Securities.MarketData;

/// <summary>A calculated, non-persisted point of a total-return series.</summary>
public sealed class TotalReturnPoint
{
    public DateOnly Date { get; set; }

    public double Value { get; set; }

    /// <summary>The Average price of the underlying daily price on this date.</summary>
    public double Average { get; set; }
}

