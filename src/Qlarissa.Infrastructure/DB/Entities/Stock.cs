using Qlarissa.Infrastructure.DB.Entities.Base;
using Qlarissa.Infrastructure.DB.Entities.MarketData;

namespace Qlarissa.Infrastructure.DB.Entities;

public sealed class Stock : PubliclyTradedSecurityBase
{
    public string ISIN { get; set; } = string.Empty;
    public string InvestorRelationsURL { get; set; } = string.Empty;

    public string BusinessSummary { get; set; } = string.Empty;

    public long SharesOutstanding { get; set; }

    public double DividendRate { get; set; }

    public double TargetMeanPrice { get; set; }

    public double RecommendationMean { get; set; }

    internal static Stock FromDomainEntity(Domain.Securities.Stock domainEntity)
    {
        Stock stock = new();
        FromDomainEntity(domainEntity, stock);
        stock.DividendPayouts = domainEntity.DividendPayouts.OrderBy(x => x.PayoutDate).Select(x => DividendPayout.FromDomainEntity(x, domainEntity)).ToList();
        stock.Splits = domainEntity.Splits.OrderBy(x => x.Date).Select(x => Split.FromDomainEntity(x, domainEntity)).ToList();
        stock.ISIN = domainEntity.ISIN;
        stock.InvestorRelationsURL = domainEntity.InvestorRelationsURL;
        stock.BusinessSummary = domainEntity.BusinessSummary;
        stock.SharesOutstanding = domainEntity.SharesOutstanding;
        stock.DividendRate = domainEntity.DividendRate;
        stock.TargetMeanPrice = domainEntity.TargetMeanPrice;
        stock.RecommendationMean = domainEntity.RecommendationMean;
        return stock;
    }

    internal new Domain.Securities.Stock ToDomainEntity()
    {
        Domain.Securities.Stock domainEntity = new();
        ToDomainEntity(domainEntity, this);
        // payouts and splits sorted by repository/database
        domainEntity.DividendPayouts = DividendPayouts.Select(DividendPayout.ToDomainEntity).ToList();
        domainEntity.Splits = Splits.Select(Split.ToDomainEntity).ToList();
        domainEntity.ISIN = ISIN;
        domainEntity.InvestorRelationsURL = InvestorRelationsURL;
        domainEntity.BusinessSummary = BusinessSummary;
        domainEntity.SharesOutstanding = SharesOutstanding;
        domainEntity.DividendRate = DividendRate;
        domainEntity.TargetMeanPrice = TargetMeanPrice;
        domainEntity.RecommendationMean = RecommendationMean;
        return domainEntity;
    }

    internal void UpdateFromDbEntity(Stock incomingDbEntity)
    {
        ISIN = incomingDbEntity.ISIN;
        InvestorRelationsURL = incomingDbEntity.InvestorRelationsURL;
        BusinessSummary = incomingDbEntity.BusinessSummary;
        SharesOutstanding = incomingDbEntity.SharesOutstanding;
        DividendRate = incomingDbEntity.DividendRate;
        TargetMeanPrice = incomingDbEntity.TargetMeanPrice;
        RecommendationMean = incomingDbEntity.RecommendationMean;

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
                        throw new InvalidOperationException($"Incoming price history for Stock {Name} contains an entry for {incomingPrice.Date:yyyy-MM-dd}, attempting to insert entries before or at {PriceHistoryLastDataPointDate:yyyy-MM-dd}.");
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
                        throw new InvalidOperationException($"Incoming dividend history for Stock {Name} contains an entry for {incomingPayout.PayoutDate:yyyy-MM-dd}, attempting to insert entries before or at {PriceHistoryLastDataPointDate:yyyy-MM-dd}.");
                    }

                    DividendPayouts.Add(incomingPayout);
                }
            }

            // history and splits are updated at the same time, we can trust that no new splits occur before PriceHistoryLastDataPointDate
            var newSplits = incomingDbEntity.Splits.Where(split => split.Date > PriceHistoryLastDataPointDate);
            foreach (var newSplit in newSplits)
            {
                Splits.Add(newSplit);
            }
        }
        else // No new splits - just add new data instead of updating existing history.
        {
            // collections are ordered by repository, it suffices to check the first element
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