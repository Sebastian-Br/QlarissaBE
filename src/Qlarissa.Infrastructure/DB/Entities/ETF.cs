using Qlarissa.Infrastructure.DB.Entities.Base;
using Qlarissa.Infrastructure.DB.Entities.MarketData;

namespace Qlarissa.Infrastructure.DB.Entities;

public sealed class ETF : PubliclyTradedSecurityBase
{
    public string ISIN { get; set; } = string.Empty;

    public double NetExpenseRatio { get; set; }

    public double DividendYield { get; set; }

    internal static ETF FromDomainEntity(Domain.Securities.ETF domainEntity)
    {
        ETF dbEntity = new();
        FromDomainEntity(domainEntity, dbEntity);
        dbEntity.ISIN = domainEntity.ISIN;
        dbEntity.NetExpenseRatio = domainEntity.NetExpenseRatio;
        dbEntity.DividendYield = domainEntity.DividendYield;
        dbEntity.DividendPayouts = domainEntity.DistributionEvents.OrderBy(x => x.PayoutDate).Select(x => DividendPayout.FromDomainEntity(x, domainEntity)).ToList();
        dbEntity.Splits = domainEntity.Splits.OrderBy(x => x.Date).Select(x => Split.FromDomainEntity(x, domainEntity)).ToList();
        return dbEntity;
    }

    internal new Domain.Securities.ETF ToDomainEntity()
    {
        Domain.Securities.ETF domainEntity = new();
        ToDomainEntity(domainEntity, this);
        domainEntity.ISIN = ISIN;
        domainEntity.NetExpenseRatio = NetExpenseRatio;
        domainEntity.DividendYield = DividendYield;
        domainEntity.DistributionEvents = DividendPayouts.OrderBy(x => x.PayoutDate).Select(DividendPayout.ToDomainEntity).ToList();
        domainEntity.Splits = Splits.OrderBy(x => x.Date).Select(Split.ToDomainEntity).ToList();
        return domainEntity;
    }

    internal void UpdateFromDbEntity(ETF incomingDbEntity)
    {
        ISIN = incomingDbEntity.ISIN;
        NetExpenseRatio = incomingDbEntity.NetExpenseRatio;
        DividendYield = incomingDbEntity.DividendYield;

        if (incomingDbEntity.Splits.Any(split => split.Date > PriceHistoryLastDataPointDate))
        {
            // Update existing price history.
            var existingPriceHistory = PriceHistory.ToDictionary(dailyPrice => dailyPrice.Date);
            foreach (var incomingPrice in incomingDbEntity.PriceHistory)
            {
                if (existingPriceHistory.TryGetValue(incomingPrice.Date, out var existingPrice))
                {
                    existingPrice.UpdateFromDbEntity(incomingPrice);
                }
                else
                {
                    if (incomingPrice.Date <= PriceHistoryLastDataPointDate)
                    {
                        throw new InvalidOperationException($"Incoming price history for ETF {Name} contains an entry for {incomingPrice.Date:yyyy-MM-dd}, attempting to insert entries before or at {PriceHistoryLastDataPointDate:yyyy-MM-dd}.");
                    }

                    PriceHistory.Add(incomingPrice);
                }
            }

            var existingDividendHistory = DividendPayouts.ToDictionary(dp => dp.PayoutDate);
            foreach (var incomingPayout in incomingDbEntity.DividendPayouts)
            {
                if (existingDividendHistory.TryGetValue(incomingPayout.PayoutDate, out var existingDp))
                {
                    existingDp.UpdateFromDbEntity(incomingPayout);
                }
                else
                {
                    if (incomingPayout.PayoutDate <= PriceHistoryLastDataPointDate)
                    {
                        throw new InvalidOperationException($"Incoming payout history for ETF {Name} contains an entry for {incomingPayout.PayoutDate:yyyy-MM-dd}, attempting to insert entries before or at {PriceHistoryLastDataPointDate:yyyy-MM-dd}.");
                    }

                    DividendPayouts.Add(incomingPayout);
                }
            }

            var newSplits = incomingDbEntity.Splits.Where(split => split.Date > PriceHistoryLastDataPointDate);
            foreach (var newSplit in newSplits)
            {
                Splits.Add(newSplit);
            }
        }
        else // No new splits - just add new data instead of updating existing history.
        {
            if (incomingDbEntity.PriceHistory.FirstOrDefault()?.Date <= PriceHistoryLastDataPointDate
                || incomingDbEntity.DividendPayouts.FirstOrDefault()?.PayoutDate <= PriceHistoryLastDataPointDate
                || incomingDbEntity.Splits.FirstOrDefault()?.Date <= PriceHistoryLastDataPointDate)
            {
                // We expect only new data to be present in the incoming entity.
                throw new InvalidOperationException("Incoming history is attempting to update existing entries, but no new splits have occurred.");
            }

            foreach (var price in incomingDbEntity.PriceHistory)
            {
                PriceHistory.Add(price);
            }

            foreach (var dividend in incomingDbEntity.DividendPayouts)
            {
                DividendPayouts.Add(dividend);
            }

            foreach (var split in incomingDbEntity.Splits)
            {
                Splits.Add(split);
            }
        }
    }
}