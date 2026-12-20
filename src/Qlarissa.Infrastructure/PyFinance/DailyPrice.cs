using System.Text.Json.Serialization;

namespace Qlarissa.Infrastructure.PyFinance;

[JsonNumberHandling(JsonNumberHandling.AllowReadingFromString | JsonNumberHandling.AllowNamedFloatingPointLiterals)]
public class DailyPrice
{
    public DateOnly Date { get; set; }
    public double High { get; set; }
    public double Low { get; set; }
    public double Open { get; set; }
    public double Close { get; set; }
    public double Dividends { get; set; }
    
    [JsonPropertyName("Stock Splits")]
    public double StockSplits { get; set; }

    /// <summary>Whether the prices and the dividend are all finite numbers. The split value is not part of this check.</summary>
    public bool HasFinitePriceAndPayout()
        => double.IsFinite(High) && double.IsFinite(Low) && double.IsFinite(Open) && double.IsFinite(Close) && double.IsFinite(Dividends);

    public Domain.Securities.MarketData.DailyPrice ToDomainEntity()
    {
        return new Domain.Securities.MarketData.DailyPrice
        {
            Date = Date,
            High = High,
            Low = Low,
            Open = Open,
            Close = Close,
            Average = (Open + Close) / 2.0
        };
    }
}