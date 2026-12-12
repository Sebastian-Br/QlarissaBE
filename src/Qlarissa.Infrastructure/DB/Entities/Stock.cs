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

        IncrementalHistoryUpdater.Apply(this, incomingDbEntity, $"Stock {Name}");
    }
}
