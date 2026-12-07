using Qlarissa.Infrastructure.DB.Entities;
using Qlarissa.Infrastructure.DB.Entities.MarketData;

namespace Qlarissa.Infrastructure.Tests.DB.Mappers;

public class SecurityOrderingTests
{
    private static Domain.Securities.MarketData.DailyPrice DomainPrice(int day) => new() { Date = new DateOnly(2025, 1, day), Average = 1 };

    private static DailyPrice DbPrice(int day) => new() { Date = new DateOnly(2025, 1, day), Average = 1 };

    [Fact]
    public void Stock_FromDomainEntity_StoresHistoriesInChronologicalOrder()
    {
        var stock = new Domain.Securities.Stock
        {
            Currency = new Domain.Currency { Symbol = "USD" },
            PriceHistory = [DomainPrice(3), DomainPrice(1), DomainPrice(2)],
            DividendPayouts = [new() { PayoutDate = new DateOnly(2025, 1, 3) }, new() { PayoutDate = new DateOnly(2025, 1, 2) }],
            Splits = [new() { Date = new DateOnly(2025, 1, 3) }, new() { Date = new DateOnly(2025, 1, 2) }]
        };

        var db = Stock.FromDomainEntity(stock);

        Assert.Equal([1, 2, 3], db.PriceHistory.Select(p => p.Date.Day));
        Assert.Equal([2, 3], db.DividendPayouts.Select(p => p.PayoutDate.Day));
        Assert.Equal([2, 3], db.Splits.Select(s => s.Date.Day));
        Assert.Equal(3, db.PriceHistoryLastDataPointDate.Day);
    }

    [Fact]
    public void Etf_ToDomainEntity_ReturnsUnorderedDbRowsInChronologicalOrder()
    {
        var db = new ETF
        {
            Currency = new Infrastructure.DB.Entities.Currency { Symbol = "USD" },
            Exchange = new() { Id = 3, Name = "NasdaqGS", ShortName = "NMS" },
            PriceHistory = [DbPrice(3), DbPrice(1), DbPrice(2)],
            DividendPayouts = [new() { PayoutDate = new DateOnly(2025, 1, 3) }, new() { PayoutDate = new DateOnly(2025, 1, 2) }],
            Splits = [new() { Date = new DateOnly(2025, 1, 3) }, new() { Date = new DateOnly(2025, 1, 2) }]
        };

        var domain = db.ToDomainEntity();

        // Price history order on read comes from the repository query (Include ... OrderBy), not the mapper.
        Assert.Equal([2, 3], domain.DistributionEvents.Select(p => p.PayoutDate.Day));
        Assert.Equal([2, 3], domain.Splits.Select(s => s.Date.Day));
    }
}
