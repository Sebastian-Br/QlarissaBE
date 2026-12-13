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

        IncrementalHistoryUpdater.Apply(this, incomingDbEntity, $"ETF {Name}");
    }
}
