using Qlarissa.Domain.Securities;
using Qlarissa.Domain.Securities.Base;
using Qlarissa.Domain.Securities.MarketData;

namespace Qlarissa.Application.DataCorrection;

/// <summary>
/// The stored histories of one security, as mutable lists that <see cref="DataCorrectionApplier"/> changes in place. The
/// repository builds it from the rows it locked for the approval and writes the changes back: removed objects are deleted,
/// changed objects updated and new objects inserted.
/// </summary>
public sealed class StoredMarketData
{
    /// <summary>
    /// Wraps a security that carries only its histories. Its history properties are replaced by the mutable lists of this
    /// object (with the same data point objects), so <see cref="SecurityHistoryValidator"/> sees every change.
    /// </summary>
    public StoredMarketData(PubliclyTradedSecurityBase security)
    {
        Security = security ?? throw new ArgumentNullException(nameof(security));
        Prices = [.. security.PriceHistory];
        security.PriceHistory = Prices;

        switch (security)
        {
            case Stock stock:
                Payouts = [.. stock.DividendPayouts];
                Splits = [.. stock.Splits];
                stock.DividendPayouts = Payouts;
                stock.Splits = Splits;
                break;
            case ETF etf:
                Payouts = [.. etf.DistributionEvents];
                Splits = [.. etf.Splits];
                etf.DistributionEvents = Payouts;
                etf.Splits = Splits;
                break;
        }
    }

    public PubliclyTradedSecurityBase Security { get; }

    public List<DailyPrice> Prices { get; }

    /// <summary>Dividend payouts (stocks) or distribution events (ETFs); null for securities that have none.</summary>
    public List<DividendPayout>? Payouts { get; }

    /// <summary>Null for securities that have no splits (only stocks and ETFs have them).</summary>
    public List<Split>? Splits { get; }
}
