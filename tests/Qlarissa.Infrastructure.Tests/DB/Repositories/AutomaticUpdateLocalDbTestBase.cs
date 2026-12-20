using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Qlarissa.Domain;
using Qlarissa.Domain.Securities;
using Qlarissa.Domain.Securities.MarketData;
using Qlarissa.Infrastructure.DB;
using Qlarissa.Infrastructure.DB.Repositories;
using ZiggyCreatures.Caching.Fusion;
using Entities = Qlarissa.Infrastructure.DB.Entities;
using PubliclyTradedSecurityBase = Qlarissa.Domain.Securities.Base.PubliclyTradedSecurityBase;

namespace Qlarissa.Infrastructure.Tests.DB.Repositories;

/// <summary>Seeding and builders shared by the automatic-update LocalDB tests.</summary>
public abstract class AutomaticUpdateLocalDbTestBase : LocalDbTestBase
{
    /// <summary>Time of the first market-state observation; tests record later observations as minutes after it.</summary>
    protected static readonly DateTime ObservationStart = new(2026, 1, 10, 12, 0, 0, DateTimeKind.Utc);

    /// <summary>Large enough that no observation is pruned in these tests.</summary>
    protected const int MaxStoredObservations = 10_000;

    // Shared by every repository from NewRepositoryWithSharedCache, so cache invalidation across contexts can be observed.
    private readonly FusionCache _sharedCache = new(new FusionCacheOptions());

    /// <summary>Both a stored security and another security on the same exchange, plus the outbox record of its REGULAR to CLOSED transition.</summary>
    protected sealed record SecuritiesWithOutbox(int SecurityId, int OtherSecurityId, long OutboxId);

    /// <summary>The stored security with its price averages, payout amounts and splits, each in date order.</summary>
    protected sealed record StoredSecurityState(
        Entities.Base.PubliclyTradedSecurityBase Security,
        List<double> Averages,
        List<double> Payouts,
        List<(int Day, double Ratio)> Splits);

    protected static DateOnly January2026(int day) => new(2026, 1, day);

    protected static Split SplitOn(int day, double ratio) => new() { Date = January2026(day), SplitRatio = ratio };

    protected static DividendPayout PayoutOn(int day, double amount) => new() { PayoutDate = January2026(day), PayoutAmount = amount };

    protected static Task<int> FirstCurrencyIdAsync(ApplicationDbContext context) =>
        context.Set<Entities.Currency>().Select(c => c.Id).FirstAsync();

    /// <summary>Migrates the database and adds an exchange with the given number of stocks; returns the exchange id.</summary>
    protected async Task<int> SeedExchangeAsync(string shortName, int securityCount)
    {
        await using var ctx = NewContext();
        await ctx.Database.MigrateAsync();
        var exchange = new Entities.Exchange { Name = shortName + " name", ShortName = shortName };
        ctx.Exchanges.Add(exchange);
        var currencyId = await FirstCurrencyIdAsync(ctx);
        for (var i = 0; i < securityCount; i++)
        {
            ctx.Set<Entities.Stock>().Add(new Entities.Stock
            {
                Exchange = exchange,
                CurrencyId = currencyId,
                Symbol = $"{shortName}{i}",
                Name = $"{shortName}{i}",
                ShortName = $"{shortName}{i}"
            });
        }
        await ctx.SaveChangesAsync();
        return exchange.Id;
    }

    protected async Task<Application.Repositories.RecordObservationOutcome> RecordMarketStateAsync(string exchange, MarketState state, int minutesAfterStart)
    {
        await using var ctx = NewContext();
        return await new ExchangeRepository(ctx).RecordMarketStateAsync(exchange, state, ObservationStart.AddMinutes(minutesAfterStart), MaxStoredObservations, CancellationToken.None);
    }

    protected static SecurityRepository NewRepositoryWithFreshCache(ApplicationDbContext ctx) =>
        new(NullLogger<SecurityRepository>.Instance, new FusionCache(new FusionCacheOptions()), ctx);

    protected SecurityRepository NewRepositoryWithSharedCache(ApplicationDbContext ctx) =>
        new(NullLogger<SecurityRepository>.Instance, _sharedCache, ctx);

    /// <summary>A stock on NMS with an average price of 10 + day on each given day of January 2026.</summary>
    protected static Stock DomainStock(string symbol, int currencyId, params int[] days) => new()
    {
        Symbol = symbol,
        Name = symbol,
        ShortName = symbol,
        ISIN = "isin-" + symbol,
        Currency = new Currency { Id = currencyId, Symbol = "X", Name = "X" },
        Exchange = new Exchange { Name = "NMS name", ShortName = "NMS" },
        Price = 1,
        PriceHistory = days.Select(d => new DailyPrice { Date = January2026(d), Average = 10 + d }).ToList()
    };

    /// <summary>Stores stocks AAA and BBB on NMS (prices on January 1 and 2) and records a REGULAR to CLOSED transition.</summary>
    protected async Task<SecuritiesWithOutbox> SeedTwoSecuritiesWithOutboxAsync()
    {
        await SeedExchangeAsync("NMS", 0);
        int currencyId;
        await using (var ctx = NewContext())
        {
            currencyId = await FirstCurrencyIdAsync(ctx);
            Assert.True((await NewRepositoryWithFreshCache(ctx).AddSecurityAsync(DomainStock("AAA", currencyId, 1, 2), default)).IsSuccess);
        }
        await using (var ctx = NewContext())
            Assert.True((await NewRepositoryWithFreshCache(ctx).AddSecurityAsync(DomainStock("BBB", currencyId, 1, 2), default)).IsSuccess);
        await RecordMarketStateAsync("NMS", MarketState.Regular, 0);
        await RecordMarketStateAsync("NMS", MarketState.Closed, 1);

        await using var read = NewContext();
        var ids = await read.Set<Entities.Base.PubliclyTradedSecurityBase>().OrderBy(s => s.Symbol).Select(s => s.Id).ToListAsync();
        var outboxId = (await read.ExchangeTransitionOutbox.SingleAsync()).Id;
        return new SecuritiesWithOutbox(SecurityId: ids[0], OtherSecurityId: ids[1], OutboxId: outboxId);
    }

    /// <summary>
    /// Stores AAA (a stock, or an ETF when <paramref name="etf"/> is true) with averages 11 on January 1 and 12 on January 2
    /// and a payout of 4 on January 2; returns its id.
    /// </summary>
    protected async Task<int> SeedSplitSecurityAsync(bool etf = false)
    {
        await SeedExchangeAsync("NMS", 0);
        await using var ctx = NewContext();
        var currencyId = await FirstCurrencyIdAsync(ctx);
        var stock = DomainStock("AAA", currencyId, 1, 2);
        PubliclyTradedSecurityBase toAdd = stock;
        if (etf)
        {
            toAdd = new ETF
            {
                Symbol = "AAA", Name = "AAA", ShortName = "AAA", ISIN = "isin", Currency = stock.Currency, Exchange = stock.Exchange, Price = 1,
                PriceHistory = stock.PriceHistory, DistributionEvents = [PayoutOn(2, 4)]
            };
        }
        else
        {
            stock.DividendPayouts = [PayoutOn(2, 4)];
        }
        Assert.True((await NewRepositoryWithSharedCache(ctx).AddSecurityAsync(toAdd, default)).IsSuccess);
        return await ctx.Set<Entities.Base.PubliclyTradedSecurityBase>().Select(s => s.Id).SingleAsync();
    }

    /// <summary>
    /// An incoming update for AAA: one price row per day in <paramref name="priceDays"/> (all price fields set to the matching
    /// value of <paramref name="averages"/>), plus the given splits and payouts.
    /// </summary>
    protected static PubliclyTradedSecurityBase SplitUpdate(int id, bool etf, int[] priceDays, double[] averages, Split[] splits, DividendPayout[]? payouts = null)
    {
        var prices = priceDays.Select((d, i) => new DailyPrice { Date = January2026(d), Average = averages[i], Open = averages[i], Close = averages[i], High = averages[i], Low = averages[i] }).ToList();
        var currency = new Currency { Id = 1, Symbol = "X", Name = "X" };
        var exchange = new Exchange { Name = "NMS name", ShortName = "NMS" };
        if (etf)
            return new ETF { Id = id, Symbol = "AAA", Name = "AAA", ShortName = "AAA", ISIN = "isin", Currency = currency, Exchange = exchange, Price = 1, PriceHistory = prices, Splits = splits, DistributionEvents = payouts?.ToList() ?? [] };
        return new Stock { Id = id, Symbol = "AAA", Name = "AAA", ShortName = "AAA", ISIN = "isin-AAA", Currency = currency, Exchange = exchange, Price = 1, PriceHistory = prices, Splits = splits, DividendPayouts = payouts?.ToList() ?? [] };
    }

    protected async Task<StoredSecurityState> ReadStoredStateAsync(int id)
    {
        await using var read = NewContext();
        var security = await read.Set<Entities.Base.PubliclyTradedSecurityBase>().Include(x => x.PriceHistory).Include(x => x.DividendPayouts).Include(x => x.Splits).SingleAsync(x => x.Id == id);
        return new StoredSecurityState(
            security,
            Averages: security.PriceHistory.OrderBy(p => p.Date).Select(p => p.Average).ToList(),
            Payouts: security.DividendPayouts.OrderBy(p => p.PayoutDate).Select(p => p.PayoutAmount).ToList(),
            Splits: security.Splits.OrderBy(p => p.Date).Select(p => (p.Date.Day, p.SplitRatio)).ToList());
    }

    protected async Task<int> ReadOutboxCursorAsync(long outboxId)
    {
        await using var read = NewContext();
        return (await read.ExchangeTransitionOutbox.SingleAsync(o => o.Id == outboxId)).LastProcessedSecurityId;
    }
}
