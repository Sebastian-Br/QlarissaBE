using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Qlarissa.Infrastructure.DB.Entities.MarketData;

namespace Qlarissa.Infrastructure.DB.Entities.Base;

public abstract class PubliclyTradedSecurityBase : SecurityBase
{
    public int ExchangeId { get; set; }

    public Exchange Exchange { get; set; }

    public string Symbol { get; set; } = string.Empty;

    public double Price { get; set; }

    public DateTime PriceLastUpdatedTime { get; set; }

    /// <summary>
    /// The date of the last price data point in the PriceHistory collection. This is used to determine if the price history is up to date.
    /// It is different from PriceLastUpdatedTime, which may be updated more frequently.
    /// </summary>
    public DateOnly PriceHistoryLastDataPointDate { get; set; }

    public DateTime LastUpdatedTimeUtc { get; set; }

    public ICollection<DailyPrice> PriceHistory { get; set; } = [];

    /// <summary>
    /// Dividend payouts for ETFs and Stocks. Conversion is handled in Stock/ETF entities.
    /// </summary>
    public ICollection<DividendPayout> DividendPayouts { get; set; } = [];

    /// <summary>
    /// Split events for Stocks/ETFs.Conversion is handled in Stock/ETF entities.
    /// </summary>
    public ICollection<Split> Splits { get; set; } = [];

    protected static void FromDomainEntity(Domain.Securities.Base.PubliclyTradedSecurityBase domainEntity, PubliclyTradedSecurityBase dbEntity)
    {
        SecurityBase.FromDomainEntity(domainEntity, dbEntity);
        // Exchange is set separately.
        dbEntity.Symbol = domainEntity.Symbol;
        dbEntity.Price = domainEntity.Price;
        dbEntity.PriceLastUpdatedTime = domainEntity.PriceLastUpdatedTime;
        var orderedPrices = domainEntity.PriceHistory.OrderBy(x => x.Date).ToList();
        dbEntity.PriceHistoryLastDataPointDate = orderedPrices.LastOrDefault()?.Date ?? default;
        dbEntity.LastUpdatedTimeUtc = domainEntity.LastUpdatedTimeUtc;
        dbEntity.PriceHistory = orderedPrices.Select(x => DailyPrice.FromDomainEntity(x, domainEntity)).ToList();
    }

    public static PubliclyTradedSecurityBase FromDomainEntity(Domain.Securities.Base.PubliclyTradedSecurityBase domainEntity)
    {
        return domainEntity switch
        {
            Domain.Securities.Stock stock => Stock.FromDomainEntity(stock),
            Domain.Securities.ETF etf => ETF.FromDomainEntity(etf),
            Domain.Securities.CryptoCurrency cryptoCurrency => CryptoCurrency.FromDomainEntity(cryptoCurrency),
            Domain.Securities.CurrencyPair currencyPair => CurrencyPair.FromDomainEntity(currencyPair),
            _ => throw new NotImplementedException($"Unsupported security type '{domainEntity.GetType().Name}'.")
        };
    }

    protected static void ToDomainEntity(Domain.Securities.Base.PubliclyTradedSecurityBase domainEntity, PubliclyTradedSecurityBase dbEntity)
    {
        SecurityBase.ToDomainEntity(domainEntity, dbEntity);
        domainEntity.Exchange = dbEntity.Exchange.ToDomainEntity();
        domainEntity.Symbol = dbEntity.Symbol;
        domainEntity.Price = dbEntity.Price;
        domainEntity.PriceLastUpdatedTime = dbEntity.PriceLastUpdatedTime;
        domainEntity.PriceHistoryLastDataPointDate = dbEntity.PriceHistoryLastDataPointDate;
        domainEntity.LastUpdatedTimeUtc = dbEntity.LastUpdatedTimeUtc;
        // sorted by the repository.
        domainEntity.PriceHistory = dbEntity.PriceHistory.Select(DailyPrice.ToDomainEntity).ToList();
    }

    public Domain.Securities.Base.PubliclyTradedSecurityBase ToDomainEntity()
    {
        return this switch
        {
            Stock stock => stock.ToDomainEntity(),
            ETF etf => etf.ToDomainEntity(),
            CryptoCurrency cryptoCurrency => cryptoCurrency.ToDomainEntity(),
            CurrencyPair currencyPair => currencyPair.ToDomainEntity(),
            _ => throw new NotImplementedException($"Unsupported security type '{this.GetType().Name}'.")
        };
    }

    /// <summary>
    /// Merges an incremental fetch. Splits are identified by their stored records; a split-only fetch (no price after
    /// <see cref="PriceHistoryLastDataPointDate"/>) adjusts the stored history but leaves the marker, price and timestamps alone.
    /// Throws <see cref="InvalidOperationException"/> before modifying anything when the incoming data is inconsistent.
    /// </summary>
    internal SecurityUpdateKind UpdateFromDomainEntity(Domain.Securities.Base.PubliclyTradedSecurityBase domainEntity)
    {
        var incomingDbEntity = FromDomainEntity(domainEntity);
        var hasNewPrices = incomingDbEntity.PriceHistory.Any(p => p.Date > PriceHistoryLastDataPointDate);
        if (!hasNewPrices)
            return ApplyNewSplitsOnly(incomingDbEntity);

        ApplyFullUpdate(incomingDbEntity);
        return SecurityUpdateKind.Full;
    }

    /// <summary>
    /// No new prices: only newly observed splits (stocks and ETFs) are applied to the stored history. The marker, price and timestamps
    /// stay as they are.
    /// </summary>
    private SecurityUpdateKind ApplyNewSplitsOnly(PubliclyTradedSecurityBase incomingDbEntity)
    {
        var newSplitCount = this switch
        {
            Stock => IncrementalHistoryUpdater.Apply(this, incomingDbEntity, $"Stock {Name}"),
            ETF => IncrementalHistoryUpdater.Apply(this, incomingDbEntity, $"ETF {Name}"),
            _ => 0
        };
        return newSplitCount > 0 ? SecurityUpdateKind.SplitsOnly : SecurityUpdateKind.NoChange;
    }

    /// <summary>New prices: updates the descriptive fields, merges the history and moves the marker to the newest incoming price.</summary>
    private void ApplyFullUpdate(PubliclyTradedSecurityBase incomingDbEntity)
    {
        Name = incomingDbEntity.Name;
        ShortName = incomingDbEntity.ShortName;
        Symbol = incomingDbEntity.Symbol;

        switch (this)
        {
            case Stock stock:
                stock.UpdateFromDbEntity((Stock)incomingDbEntity);
                break;
            case ETF etf:
                etf.UpdateFromDbEntity((ETF)incomingDbEntity);
                break;
            case CryptoCurrency cryptoCurrency:
                cryptoCurrency.UpdateFromDbEntity((CryptoCurrency)incomingDbEntity);
                break;
            case CurrencyPair currencyPair:
                currencyPair.UpdateFromDbEntity((CurrencyPair)incomingDbEntity);
                break;
        }

        Price = incomingDbEntity.Price;
        var now = DateTime.UtcNow;
        PriceLastUpdatedTime = now;
        LastUpdatedTimeUtc = now;
        PriceHistoryLastDataPointDate = incomingDbEntity.PriceHistory.Max(p => p.Date);
    }
}
public class PubliclyTradedSecurityBaseConfiguration : IEntityTypeConfiguration<PubliclyTradedSecurityBase>
{
    public void Configure(EntityTypeBuilder<PubliclyTradedSecurityBase> builder)
    {
        builder.HasIndex(s => s.Symbol).IsUnique();

        builder.HasOne(s => s.Exchange)
                .WithMany()
                .HasForeignKey(s => s.ExchangeId)
                // Deleting an exchange must never delete its securities.
                .OnDelete(DeleteBehavior.Restrict);
    }
}