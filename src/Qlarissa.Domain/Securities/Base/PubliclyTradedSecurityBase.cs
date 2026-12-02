using Qlarissa.Domain.Securities.MarketData;

namespace Qlarissa.Domain.Securities.Base;

public abstract class PubliclyTradedSecurityBase : SecurityBase
{
    public string ExchangeName { get; set; } = string.Empty;

    public string ExchangeShortName { get; set; } = string.Empty;

    /// <summary>
    /// e.g. MSFT for Microsoft.
    /// </summary>
    public string Symbol { get; set; } = string.Empty;

    public IReadOnlyList<DailyPrice> PriceHistory {  get; set; } = [];

    /// <summary>Calculated total-return series; only filled when requested via the graph settings and never persisted.</summary>
    public IReadOnlyList<TotalReturnPoint> PriceHistoryAsTotalReturns { get; set; } = [];

    /// <summary>Returns a shallow copy with a different price history; other referenced data remains shared. Used to ensure the cached security is not modified.</summary>
    public PubliclyTradedSecurityBase WithPriceHistory(IReadOnlyList<DailyPrice> priceHistory, IReadOnlyList<TotalReturnPoint>? totalReturns = null)
    {
        var copy = (PubliclyTradedSecurityBase)MemberwiseClone();
        copy.PriceHistory = priceHistory;
        copy.PriceHistoryAsTotalReturns = totalReturns ?? [];
        return copy;
    }

    /// <summary>
    /// The current market price.
    /// </summary>
    public double Price { get; set; }

    /// <summary>
    /// The UTC time at which the Price property has last been updated. This is unrelated to the other properties.
    /// </summary>
    public DateTime PriceLastUpdatedTime {  get; set; }

    /// <summary>
    /// The Date of the last DailyPrice data point in the PriceHistory collection. This is used to determine if the price history is up to date.
    /// </summary>
    public DateOnly PriceHistoryLastDataPointDate {  get; set; }

    /// <summary>
    /// DateTime at which information (like the BusinessSummary, NetExpense ratio, etc.) were last updated, excluding the Price and price/split/dividend histories.
    /// </summary>
    public DateTime InformationLastUpdatedTime { get; set; }
}