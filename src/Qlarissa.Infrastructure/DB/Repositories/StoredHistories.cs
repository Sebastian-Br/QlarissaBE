using Qlarissa.Application.DataCorrection;
using Qlarissa.Infrastructure.DB.Entities;
using Qlarissa.Infrastructure.DB.Entities.Base;
using DomainMarketData = Qlarissa.Domain.Securities.MarketData;
using DomainSecurities = Qlarissa.Domain.Securities;
using Rows = Qlarissa.Infrastructure.DB.Entities.MarketData;

namespace Qlarissa.Infrastructure.DB.Repositories;

/// <summary>
/// The tracked history rows of one security as <see cref="StoredMarketData"/>, so the Application layer can change them as
/// domain objects, and the write-back of those changes: data points removed from the lists are deleted, kept ones are
/// updated (including a changed date, so a moved data point keeps its row), and new ones are inserted.
/// </summary>
internal sealed class StoredHistories
{
    private readonly PubliclyTradedSecurityBase _security;
    private readonly Dictionary<DomainMarketData.DailyPrice, Rows.DailyPrice> _priceRows = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<DomainMarketData.DividendPayout, Rows.DividendPayout> _payoutRows = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<DomainMarketData.Split, Rows.Split> _splitRows = new(ReferenceEqualityComparer.Instance);

    private StoredHistories(PubliclyTradedSecurityBase security, StoredMarketData marketData)
    {
        _security = security;
        MarketData = marketData;
    }

    public StoredMarketData MarketData { get; }

    /// <summary>Wraps the tracked security, which must be loaded with its price history, payouts and splits.</summary>
    public static StoredHistories Load(PubliclyTradedSecurityBase security)
    {
        var priceRows = security.PriceHistory.OrderBy(price => price.Date).ToDictionary(row => row.ToDomain(), row => row);
        var payoutRows = security.DividendPayouts.OrderBy(payout => payout.PayoutDate).ToDictionary(row => row.ToDomain(), row => row);
        var splitRows = security.Splits.OrderBy(split => split.Date).ToDictionary(row => row.ToDomain(), row => row);

        // Only the histories are needed; the security type decides which kinds of data it can have.
        DomainSecurities.Base.PubliclyTradedSecurityBase historyOnly = security switch
        {
            Stock => new DomainSecurities.Stock { DividendPayouts = [.. payoutRows.Keys], Splits = [.. splitRows.Keys] },
            ETF => new DomainSecurities.ETF { DistributionEvents = [.. payoutRows.Keys], Splits = [.. splitRows.Keys] },
            CryptoCurrency => new DomainSecurities.CryptoCurrency(),
            CurrencyPair => new DomainSecurities.CurrencyPair(),
            _ => throw new NotSupportedException($"Unsupported security type '{security.GetType().Name}'."),
        };
        historyOnly.Id = security.Id;
        historyOnly.PriceHistoryLastDataPointDate = security.PriceHistoryLastDataPointDate;
        historyOnly.PriceHistory = [.. priceRows.Keys];

        var histories = new StoredHistories(security, new StoredMarketData(historyOnly));
        foreach (var (domain, row) in priceRows)
            histories._priceRows.Add(domain, row);
        foreach (var (domain, row) in payoutRows)
            histories._payoutRows.Add(domain, row);
        foreach (var (domain, row) in splitRows)
            histories._splitRows.Add(domain, row);
        return histories;
    }

    /// <summary>Stages the changes made to <see cref="MarketData"/> on the tracked rows; the caller saves them.</summary>
    public void WriteBack(ApplicationDbContext context)
    {
        WriteBack(context, _priceRows, MarketData.Prices, _security.PriceHistory,
            (domain, row) =>
            {
                row.Date = domain.Date;
                row.Open = domain.Open;
                row.High = domain.High;
                row.Low = domain.Low;
                row.Close = domain.Close;
                row.Average = domain.Average;
            },
            domain => Rows.DailyPrice.FromDomain(domain, _security.Id));

        WriteBack(context, _payoutRows, MarketData.Payouts ?? [], _security.DividendPayouts,
            (domain, row) =>
            {
                row.PayoutDate = domain.PayoutDate;
                row.PayoutAmount = domain.PayoutAmount;
            },
            domain => new Rows.DividendPayout { PayoutDate = domain.PayoutDate, PayoutAmount = domain.PayoutAmount, SecurityId = _security.Id });

        WriteBack(context, _splitRows, MarketData.Splits ?? [], _security.Splits,
            (domain, row) =>
            {
                row.Date = domain.Date;
                row.SplitRatio = domain.SplitRatio;
            },
            domain => new Rows.Split { Date = domain.Date, SplitRatio = domain.SplitRatio, SecurityId = _security.Id });
    }

    private static void WriteBack<TDomain, TRow>(
        ApplicationDbContext context,
        Dictionary<TDomain, TRow> rowsByDataPoint,
        IReadOnlyList<TDomain> dataPoints,
        ICollection<TRow> rows,
        Action<TDomain, TRow> copyValues,
        Func<TDomain, TRow> createRow)
        where TDomain : class
        where TRow : class
    {
        var keptDataPoints = new HashSet<TDomain>(dataPoints, ReferenceEqualityComparer.Instance);
        foreach (var (dataPoint, row) in rowsByDataPoint)
        {
            if (keptDataPoints.Contains(dataPoint))
            {
                // EF only writes the columns whose values actually changed.
                copyValues(dataPoint, row);
            }
            else
            {
                rows.Remove(row);
                context.Remove(row);
            }
        }

        foreach (var dataPoint in dataPoints.Where(dataPoint => !rowsByDataPoint.ContainsKey(dataPoint)))
            rows.Add(createRow(dataPoint));
    }
}
