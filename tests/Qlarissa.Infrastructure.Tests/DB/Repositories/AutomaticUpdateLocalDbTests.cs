using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Qlarissa.Domain.Securities;
using Qlarissa.Infrastructure.DB;
using Qlarissa.Infrastructure.DB.Repositories;

namespace Qlarissa.Infrastructure.Tests.DB.Repositories;

/// <summary>Throw-away LocalDB database per test class instance; tests return early when LocalDB is unavailable.</summary>
public sealed class AutomaticUpdateLocalDbTests : IAsyncLifetime
{
    private const string Server = "(localdb)\\MSSQLLocalDB";
    private readonly string _database = "QlarissaTest_" + Guid.NewGuid().ToString("N");
    private bool _available;

    private string ConnectionString => $"Server={Server};Database={_database};Integrated Security=true;TrustServerCertificate=true;Encrypt=false;Connect Timeout=10";

    public async Task InitializeAsync()
    {
        try
        {
            await using var master = new SqlConnection($"Server={Server};Database=master;Integrated Security=true;TrustServerCertificate=true;Encrypt=false;Connect Timeout=10");
            await master.OpenAsync();
            await using var cmd = master.CreateCommand();
            cmd.CommandText = $"CREATE DATABASE [{_database}]";
            await cmd.ExecuteNonQueryAsync();
            _available = true;
        }
        catch (Exception)
        {
            _available = false;
        }
    }

    public async Task DisposeAsync()
    {
        if (!_available) return;
        SqlConnection.ClearAllPools();
        await using var master = new SqlConnection($"Server={Server};Database=master;Integrated Security=true;TrustServerCertificate=true;Encrypt=false");
        await master.OpenAsync();
        await using var cmd = master.CreateCommand();
        cmd.CommandText = $"ALTER DATABASE [{_database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{_database}]";
        await cmd.ExecuteNonQueryAsync();
    }

    private ApplicationDbContext NewContext() =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(ConnectionString).Options);

    private static readonly DateTime T0 = new(2026, 1, 10, 12, 0, 0, DateTimeKind.Utc);

    private async Task<int> SeedAsync(string exchange, int securities)
    {
        await using var ctx = NewContext();
        await ctx.Database.MigrateAsync();
        var ex = new Infrastructure.DB.Entities.Exchange { Name = exchange + " name", ShortName = exchange };
        ctx.Exchanges.Add(ex);
        var currencyId = await ctx.Set<Infrastructure.DB.Entities.Currency>().Select(c => c.Id).FirstAsync();
        for (var i = 0; i < securities; i++)
        {
            ctx.Set<Infrastructure.DB.Entities.Stock>().Add(new Infrastructure.DB.Entities.Stock
            {
                Exchange = ex,
                CurrencyId = currencyId,
                Symbol = $"{exchange}{i}",
                Name = $"{exchange}{i}",
                ShortName = $"{exchange}{i}"
            });
        }
        await ctx.SaveChangesAsync();
        return ex.Id;
    }

    private async Task<Application.Repositories.RecordObservationOutcome> RecordAsync(string exchange, MarketState state, int minutes)
    {
        await using var ctx = NewContext();
        return await new ExchangeRepository(ctx).RecordMarketStateAsync(exchange, state, T0.AddMinutes(minutes), 10_000, CancellationToken.None);
    }

    private async Task<List<int>> OutboxExchangeIdsAsync()
    {
        await using var ctx = NewContext();
        return await ctx.ExchangeTransitionOutbox.OrderBy(o => o.Id).Select(o => o.ExchangeId).ToListAsync();
    }

    [Fact]
    public async Task Outbox_IsCreatedOnlyForRegularToNonRegularTransitions()
    {
        if (!_available) return;
        var id = await SeedAsync("NMS", 0);

        await RecordAsync("NMS", MarketState.Closed, 0);   // first observation: no outbox
        await RecordAsync("NMS", MarketState.Regular, 1);  // entering REGULAR: no outbox
        await RecordAsync("NMS", MarketState.Regular, 2);  // unchanged
        await RecordAsync("NMS", MarketState.Pre, 0);      // stale (older than latest)
        await RecordAsync("XXX", MarketState.Closed, 3);   // unknown exchange
        Assert.Empty(await OutboxExchangeIdsAsync());

        await RecordAsync("NMS", MarketState.Post, 5);     // REGULAR -> non-REGULAR
        Assert.Equal([id], await OutboxExchangeIdsAsync());

        await RecordAsync("NMS", MarketState.Closed, 6);   // non-REGULAR -> non-REGULAR
        Assert.Single(await OutboxExchangeIdsAsync());

        await using var ctx = NewContext();
        var entry = await ctx.ExchangeTransitionOutbox.SingleAsync();
        Assert.Equal(T0.AddMinutes(5), entry.ObservedAtUtc);
        Assert.Equal(0, entry.LastProcessedSecurityId);
    }

    [Fact]
    public async Task Outbox_ConcurrentIdenticalTransitions_CreateExactlyOneRecord()
    {
        if (!_available) return;
        await SeedAsync("NMS", 0);
        await RecordAsync("NMS", MarketState.Regular, 0);

        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => RecordAsync("NMS", MarketState.Closed, 1)));

        Assert.Single(await OutboxExchangeIdsAsync());
    }

    [Fact]
    public async Task OutboxRepository_OldestFirst_CursorOnlyMovesForward_CompleteRemoves()
    {
        if (!_available) return;
        await SeedAsync("NMS", 0);
        await SeedExtraExchangeAsync("LSE");
        await RecordAsync("NMS", MarketState.Regular, 0);
        await RecordAsync("NMS", MarketState.Closed, 1);
        await RecordAsync("LSE", MarketState.Regular, 0);
        await RecordAsync("LSE", MarketState.Closed, 1);

        await using var ctx = NewContext();
        var repo = new ExchangeTransitionOutboxRepository(ctx);
        var first = (await repo.GetOldestPendingAsync(default))!;
        Assert.Equal("NMS", first.ExchangeShortName);

        await repo.AdvanceAsync(first.Id, 10, default);
        await repo.AdvanceAsync(first.Id, 4, default);
        Assert.Equal(10, (await repo.GetOldestPendingAsync(default))!.LastProcessedSecurityId);

        await repo.CompleteAsync(first.Id, default);
        Assert.Equal("LSE", (await repo.GetOldestPendingAsync(default))!.ExchangeShortName);
    }

    private async Task SeedExtraExchangeAsync(string shortName)
    {
        await using var ctx = NewContext();
        ctx.Exchanges.Add(new Infrastructure.DB.Entities.Exchange { Name = shortName + " name", ShortName = shortName });
        await ctx.SaveChangesAsync();
    }

    [Fact]
    public async Task SecurityIds_AreReturnedInIdOrderAfterTheCursor_PerExchangeOnly()
    {
        if (!_available) return;
        var nms = await SeedAsync("NMS", 5);
        await SeedExchangeWithSecuritiesAsync("LSE", 2);

        await using var ctx = NewContext();
        var repo = new SecurityRepository(Microsoft.Extensions.Logging.Abstractions.NullLogger<SecurityRepository>.Instance, new ZiggyCreatures.Caching.Fusion.FusionCache(new ZiggyCreatures.Caching.Fusion.FusionCacheOptions()), ctx);
        var all = new List<int>();
        var cursor = 0;
        while (true)
        {
            var batch = await repo.GetSecurityIdsOfExchangeAsync(nms, cursor, 2, default);
            if (batch.Count == 0) break;
            Assert.True(batch.Count <= 2);
            all.AddRange(batch);
            cursor = batch[^1];
        }

        Assert.Equal(5, all.Count);
        Assert.Equal(all.OrderBy(i => i), all);
    }

    private async Task SeedExchangeWithSecuritiesAsync(string name, int count)
    {
        await using var ctx = NewContext();
        var ex = new Infrastructure.DB.Entities.Exchange { Name = name + " name", ShortName = name };
        ctx.Exchanges.Add(ex);
        var currencyId = await ctx.Set<Infrastructure.DB.Entities.Currency>().Select(c => c.Id).FirstAsync();
        for (var i = 0; i < count; i++)
            ctx.Set<Infrastructure.DB.Entities.Stock>().Add(new Infrastructure.DB.Entities.Stock { Exchange = ex, CurrencyId = currencyId, Symbol = name + i, Name = name + i, ShortName = name + i });
        await ctx.SaveChangesAsync();
    }

    [Fact]
    public async Task StateSummaries_ReportBaselineWindowAndLatest_ForExchangesWithSecuritiesOnly()
    {
        if (!_available) return;
        await SeedAsync("LONG", 1);      // single longstanding REGULAR row
        await SeedAsync("NEW", 1);       // REGULAR only within the window
        await SeedAsync("FLAP", 1);      // non-REGULAR within the window
        await SeedAsync("EMPTY", 0);     // no securities: not listed
        var cutoff = T0;
        await using (var ctx = NewContext())
        {
            var repo = new ExchangeRepository(ctx);
            await repo.RecordMarketStateAsync("LONG", MarketState.Regular, cutoff.AddDays(-30), 100, default);
            await repo.RecordMarketStateAsync("NEW", MarketState.Regular, cutoff.AddHours(1), 100, default);
            await repo.RecordMarketStateAsync("FLAP", MarketState.Regular, cutoff.AddDays(-30), 100, default);
            await repo.RecordMarketStateAsync("FLAP", MarketState.Closed, cutoff.AddHours(2), 100, default);
            await repo.RecordMarketStateAsync("FLAP", MarketState.Regular, cutoff.AddHours(3), 100, default);
            await repo.RecordMarketStateAsync("EMPTY", MarketState.Regular, cutoff.AddDays(-30), 100, default);
        }

        await using var read = NewContext();
        var summaries = (await new ExchangeRepository(read).GetStateSummariesAsync(cutoff, default)).ToDictionary(s => s.ShortName);

        Assert.False(summaries.ContainsKey("EMPTY"));
        Assert.Equal(new(summaries["LONG"].ExchangeId, "LONG", MarketState.Regular, false, MarketState.Regular), summaries["LONG"]);
        Assert.Equal(new(summaries["NEW"].ExchangeId, "NEW", null, false, MarketState.Regular), summaries["NEW"]);
        Assert.Equal(new(summaries["FLAP"].ExchangeId, "FLAP", MarketState.Regular, true, MarketState.Regular), summaries["FLAP"]);
    }

    [Fact]
    public async Task StateSummaries_MultipleExchanges_CutoffIsInclusive_TiesUseTheHigherId_AndTheQueryCountIsFixed()
    {
        if (!_available) return;
        var cutoff = T0;
        var tie = await SeedAsync("TIE", 1);              // two baseline rows exactly at the cutoff: the later-inserted one wins
        var older = await SeedAsync("OLDER", 2);          // several rows before the cutoff: the newest is the baseline
        var windowTie = await SeedAsync("WINTIE", 1);     // two window rows at the same time: the later-inserted one is the latest
        var unordered = await SeedAsync("UNORDERED", 1);  // window rows inserted out of time order: time decides, not id
        await SeedAsync("NOHISTORY", 1);                  // securities but no history at all
        await using (var ctx = NewContext())
        {
            void Add(int exchangeId, MarketState state, DateTime observedAt)
                => ctx.ExchangeHistories.Add(new Infrastructure.DB.Entities.ExchangeHistory { ExchangeId = exchangeId, State = state, ObservedAtUtc = observedAt });

            Add(tie, MarketState.Regular, cutoff);
            await ctx.SaveChangesAsync();
            Add(tie, MarketState.Closed, cutoff);
            Add(older, MarketState.Closed, cutoff.AddDays(-3));
            Add(older, MarketState.Regular, cutoff.AddDays(-2));
            Add(windowTie, MarketState.Regular, cutoff.AddDays(-1));
            await ctx.SaveChangesAsync();
            Add(windowTie, MarketState.Closed, cutoff.AddSeconds(1));
            await ctx.SaveChangesAsync();
            Add(windowTie, MarketState.Regular, cutoff.AddSeconds(1));
            await ctx.SaveChangesAsync();
            Add(unordered, MarketState.Regular, cutoff.AddHours(3));
            await ctx.SaveChangesAsync();
            Add(unordered, MarketState.PostPost, cutoff.AddHours(1));
            await ctx.SaveChangesAsync();
        }

        var commands = new CommandCounter();
        await using var read = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(ConnectionString).AddInterceptors(commands).Options);
        var summaries = await new ExchangeRepository(read).GetStateSummariesAsync(cutoff, default);
        var byName = summaries.ToDictionary(s => s.ShortName);

        Assert.Equal(5, summaries.Count);
        Assert.Equal(new(tie, "TIE", MarketState.Closed, false, MarketState.Closed), byName["TIE"]);
        Assert.Equal(new(older, "OLDER", MarketState.Regular, false, MarketState.Regular), byName["OLDER"]);
        Assert.Equal(new(windowTie, "WINTIE", MarketState.Regular, true, MarketState.Regular), byName["WINTIE"]);
        Assert.Equal(new(unordered, "UNORDERED", null, true, MarketState.Regular), byName["UNORDERED"]);
        Assert.Equal(new(byName["NOHISTORY"].ExchangeId, "NOHISTORY", null, false, null), byName["NOHISTORY"]);
        // Exchanges, window rows and baselines: one query each, however many exchanges there are.
        Assert.Equal(3, commands.Count);
    }

    private sealed class CommandCounter : Microsoft.EntityFrameworkCore.Diagnostics.DbCommandInterceptor
    {
        public int Count { get; private set; }

        public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader>> ReaderExecutingAsync(
            System.Data.Common.DbCommand command, Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Count++;
            return ValueTask.FromResult(result);
        }
    }

    private SecurityRepository NewSecurityRepository(ApplicationDbContext ctx) => new(
        Microsoft.Extensions.Logging.Abstractions.NullLogger<SecurityRepository>.Instance,
        new ZiggyCreatures.Caching.Fusion.FusionCache(new ZiggyCreatures.Caching.Fusion.FusionCacheOptions()),
        ctx);

    private static Qlarissa.Domain.Securities.Stock DomainStock(string symbol, int currencyId, params int[] days) => new()
    {
        Symbol = symbol,
        Name = symbol,
        ShortName = symbol,
        ISIN = "isin-" + symbol,
        Currency = new Qlarissa.Domain.Currency { Id = currencyId, Symbol = "X", Name = "X" },
        Exchange = new Qlarissa.Domain.Securities.Exchange { Name = "NMS name", ShortName = "NMS" },
        Price = 1,
        PriceHistory = days.Select(d => new Qlarissa.Domain.Securities.MarketData.DailyPrice { Date = new DateOnly(2026, 1, d), Average = 10 + d }).ToList()
    };

    private async Task<(int securityId, int otherId, long outboxId)> SeedSecuritiesWithOutboxAsync()
    {
        await SeedAsync("NMS", 0);
        int currencyId;
        await using (var ctx = NewContext())
        {
            currencyId = await ctx.Set<Infrastructure.DB.Entities.Currency>().Select(c => c.Id).FirstAsync();
            var repo = NewSecurityRepository(ctx);
            Assert.True((await repo.AddSecurityAsync(DomainStock("AAA", currencyId, 1, 2), default)).IsSuccess);
        }
        await using (var ctx = NewContext())
            Assert.True((await NewSecurityRepository(ctx).AddSecurityAsync(DomainStock("BBB", currencyId, 1, 2), default)).IsSuccess);
        await RecordAsync("NMS", MarketState.Regular, 0);
        await RecordAsync("NMS", MarketState.Closed, 1);

        await using var read = NewContext();
        var ids = await read.Set<Infrastructure.DB.Entities.Base.PubliclyTradedSecurityBase>().OrderBy(s => s.Symbol).Select(s => s.Id).ToListAsync();
        return (ids[0], ids[1], (await read.ExchangeTransitionOutbox.SingleAsync()).Id);
    }

    [Fact]
    public async Task UpdateSecurity_WithProgress_CommitsSecurityWriteAndCursorTogether()
    {
        if (!_available) return;
        var (id, _, outboxId) = await SeedSecuritiesWithOutboxAsync();
        var update = DomainStock("AAA", 1, 3);
        update.Id = id;
        await using (var ctx = NewContext())
        {
            update.Currency.Id = await ctx.Set<Infrastructure.DB.Entities.Currency>().Select(c => c.Id).FirstAsync();
            Assert.True((await NewSecurityRepository(ctx).UpdateSecurityAsync(update, default, new Application.Updates.OutboxProgress(outboxId))).IsSuccess);
        }

        await using var read = NewContext();
        var security = await read.Set<Infrastructure.DB.Entities.Base.PubliclyTradedSecurityBase>().Include(s => s.PriceHistory).SingleAsync(s => s.Id == id);
        Assert.Equal(new DateOnly(2026, 1, 3), security.PriceHistoryLastDataPointDate);
        Assert.Equal(3, security.PriceHistory.Count);
        Assert.Equal(id, (await read.ExchangeTransitionOutbox.SingleAsync(o => o.Id == outboxId)).LastProcessedSecurityId);
    }

    [Fact]
    public async Task UpdateSecurity_WhenTheWriteFails_NeitherSecurityNorCursorIsPartiallyCommitted()
    {
        if (!_available) return;
        var (id, otherId, outboxId) = await SeedSecuritiesWithOutboxAsync();
        // Taking over another security's unique symbol makes SaveChanges fail after the cursor change was staged.
        var update = DomainStock("BBB", 1, 3);
        update.Id = id;
        await using (var ctx = NewContext())
        {
            update.Currency.Id = await ctx.Set<Infrastructure.DB.Entities.Currency>().Select(c => c.Id).FirstAsync();
            var result = await NewSecurityRepository(ctx).UpdateSecurityAsync(update, default, new Application.Updates.OutboxProgress(outboxId));
            Assert.True(result.IsFailed);
        }

        await using var read = NewContext();
        var security = await read.Set<Infrastructure.DB.Entities.Base.PubliclyTradedSecurityBase>().Include(s => s.PriceHistory).SingleAsync(s => s.Id == id);
        Assert.Equal("AAA", security.Symbol);
        Assert.Equal(new DateOnly(2026, 1, 2), security.PriceHistoryLastDataPointDate);
        Assert.Equal(2, security.PriceHistory.Count);
        Assert.Equal(0, (await read.ExchangeTransitionOutbox.SingleAsync(o => o.Id == outboxId)).LastProcessedSecurityId);
        Assert.NotEqual(id, otherId);
    }

    [Fact]
    public async Task UpdateSecurity_EveryFailurePath_LeavesNothingStagedForALaterSave()
    {
        if (!_available) return;
        var (id, _, outboxId) = await SeedSecuritiesWithOutboxAsync();
        await using (var ctx = NewContext())
            Assert.True((await NewCachedRepository(ctx).UpdateSecurityAsync(SplitUpdate(id, false, [], [], [Split(5, 2)]), default)).IsSuccess);

        // Database failure: taking over another security's unique symbol makes SaveChanges fail after the cursor change was staged.
        var takeOverSymbol = DomainStock("BBB", 1, 3);
        takeOverSymbol.Id = id;
        await using (var ctx = NewContext())
        {
            takeOverSymbol.Currency.Id = await ctx.Set<Infrastructure.DB.Entities.Currency>().Select(c => c.Id).FirstAsync();
            Assert.True((await NewSecurityRepository(ctx).UpdateSecurityAsync(takeOverSymbol, default, new Application.Updates.OutboxProgress(outboxId))).IsFailed);

            Assert.Empty(ctx.ChangeTracker.Entries());
            Assert.Equal(0, await ctx.SaveChangesAsync());
        }

        // Inconsistent incoming data: a conflicting ratio for an already recorded split.
        await using (var ctx = NewContext())
        {
            Assert.True((await NewCachedRepository(ctx).UpdateSecurityAsync(SplitUpdate(id, false, [6], [9.0], [Split(5, 3)]), default)).IsFailed);

            Assert.Empty(ctx.ChangeTracker.Entries());
            Assert.Equal(0, await ctx.SaveChangesAsync());
        }

        await using var read = NewContext();
        Assert.Equal("AAA", (await read.Set<Infrastructure.DB.Entities.Base.PubliclyTradedSecurityBase>().SingleAsync(s => s.Id == id)).Symbol);
        Assert.Equal(0, (await read.ExchangeTransitionOutbox.SingleAsync(o => o.Id == outboxId)).LastProcessedSecurityId);
    }
    private static Qlarissa.Domain.Securities.MarketData.Split Split(int day, double ratio) => new() { Date = new DateOnly(2026, 1, day), SplitRatio = ratio };

    private static Qlarissa.Domain.Securities.MarketData.DividendPayout Payout(int day, double amount) => new() { PayoutDate = new DateOnly(2026, 1, day), PayoutAmount = amount };

    private ZiggyCreatures.Caching.Fusion.FusionCache _cache = new(new ZiggyCreatures.Caching.Fusion.FusionCacheOptions());

    private SecurityRepository NewCachedRepository(ApplicationDbContext ctx) => new(
        Microsoft.Extensions.Logging.Abstractions.NullLogger<SecurityRepository>.Instance, _cache, ctx);

    private async Task<int> SeedSplitSecurityAsync(bool etf = false)
    {
        await SeedAsync("NMS", 0);
        await using var ctx = NewContext();
        var currencyId = await ctx.Set<Infrastructure.DB.Entities.Currency>().Select(c => c.Id).FirstAsync();
        var stock = DomainStock("AAA", currencyId, 1, 2);
        Qlarissa.Domain.Securities.Base.PubliclyTradedSecurityBase toAdd = stock;
        if (etf)
        {
            toAdd = new Qlarissa.Domain.Securities.ETF
            {
                Symbol = "AAA", Name = "AAA", ShortName = "AAA", ISIN = "isin", Currency = stock.Currency, Exchange = stock.Exchange, Price = 1,
                PriceHistory = stock.PriceHistory, DistributionEvents = [Payout(2, 4)]
            };
        }
        else
        {
            stock.DividendPayouts = [Payout(2, 4)];
        }
        Assert.True((await NewCachedRepository(ctx).AddSecurityAsync(toAdd, default)).IsSuccess);
        return await ctx.Set<Infrastructure.DB.Entities.Base.PubliclyTradedSecurityBase>().Select(s => s.Id).SingleAsync();
    }

    private Qlarissa.Domain.Securities.Base.PubliclyTradedSecurityBase SplitUpdate(int id, bool etf, int[] priceDays, double[] averages, Qlarissa.Domain.Securities.MarketData.Split[] splits, Qlarissa.Domain.Securities.MarketData.DividendPayout[]? payouts = null)
    {
        var prices = priceDays.Select((d, i) => new Qlarissa.Domain.Securities.MarketData.DailyPrice { Date = new DateOnly(2026, 1, d), Average = averages[i], Open = averages[i], Close = averages[i], High = averages[i], Low = averages[i] }).ToList();
        var currency = new Qlarissa.Domain.Currency { Id = 1, Symbol = "X", Name = "X" };
        var exchange = new Qlarissa.Domain.Securities.Exchange { Name = "NMS name", ShortName = "NMS" };
        if (etf)
            return new Qlarissa.Domain.Securities.ETF { Id = id, Symbol = "AAA", Name = "AAA", ShortName = "AAA", ISIN = "isin", Currency = currency, Exchange = exchange, Price = 1, PriceHistory = prices, Splits = splits, DistributionEvents = payouts?.ToList() ?? [] };
        return new Qlarissa.Domain.Securities.Stock { Id = id, Symbol = "AAA", Name = "AAA", ShortName = "AAA", ISIN = "isin-AAA", Currency = currency, Exchange = exchange, Price = 1, PriceHistory = prices, Splits = splits, DividendPayouts = payouts?.ToList() ?? [] };
    }

    private async Task<(Infrastructure.DB.Entities.Base.PubliclyTradedSecurityBase s, List<double> averages, List<double> payouts, List<(int day, double ratio)> splits)> ReadSplitStateAsync(int id)
    {
        await using var read = NewContext();
        var s = await read.Set<Infrastructure.DB.Entities.Base.PubliclyTradedSecurityBase>().Include(x => x.PriceHistory).Include(x => x.DividendPayouts).Include(x => x.Splits).SingleAsync(x => x.Id == id);
        return (s, s.PriceHistory.OrderBy(p => p.Date).Select(p => p.Average).ToList(), s.DividendPayouts.OrderBy(p => p.PayoutDate).Select(p => p.PayoutAmount).ToList(),
            s.Splits.OrderBy(p => p.Date).Select(p => (p.Date.Day, p.SplitRatio)).ToList());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SplitOnlyUpdate_AdjustsStoredPricesAndPayoutsOnce_KeepsMarkerAndTimestamp_AndReplayIsANoOp(bool etf)
    {
        if (!_available) return;
        var id = await SeedSplitSecurityAsync(etf);
        var before = (await ReadSplitStateAsync(id)).s;
        await using (var ctx = NewContext())
            await NewCachedRepository(ctx).GetSecurityFromCacheAsync(id, default); // populate the cache

        for (var attempt = 0; attempt < 2; attempt++)
        {
            await using var ctx = NewContext();
            var result = await NewCachedRepository(ctx).UpdateSecurityAsync(SplitUpdate(id, etf, [], [], [Split(5, 2)]), default);
            if (attempt == 0)
                Assert.True(result.IsSuccess);
            else
                Assert.True(result.HasError<Application.Updates.NoNewHistoryError>());
        }

        var (after, averages, payouts, splits) = await ReadSplitStateAsync(id);
        Assert.Equal([5.5, 6.0], averages);
        Assert.Equal([2.0], payouts);
        Assert.Equal([(5, 2.0)], splits);
        Assert.Equal(before.PriceHistoryLastDataPointDate, after.PriceHistoryLastDataPointDate);
        Assert.Equal(before.LastUpdatedTimeUtc, after.LastUpdatedTimeUtc);
        Assert.Equal(before.PriceLastUpdatedTime, after.PriceLastUpdatedTime);
        await using var cacheCtx = NewContext();
        var cached = await NewCachedRepository(cacheCtx).GetSecurityFromCacheAsync(id, default);
        Assert.Equal([5.5, 6.0], cached!.PriceHistory.Select(p => p.Average));
    }

    [Fact]
    public async Task FinalRowArrivingAfterSplitOnlyUpdate_DoesNotAdjustAgainOrAlterIncomingRows()
    {
        if (!_available) return;
        var id = await SeedSplitSecurityAsync();
        await using (var ctx = NewContext())
            Assert.True((await NewCachedRepository(ctx).UpdateSecurityAsync(SplitUpdate(id, false, [], [], [Split(5, 2)]), default)).IsSuccess);
        var afterSplit = (await ReadSplitStateAsync(id)).s.LastUpdatedTimeUtc;

        await using (var ctx = NewContext())
            Assert.True((await NewCachedRepository(ctx).UpdateSecurityAsync(SplitUpdate(id, false, [5], [6.5], [Split(5, 2)], [Payout(5, 1)]), default)).IsSuccess);

        var (s, averages, payouts, splits) = await ReadSplitStateAsync(id);
        Assert.Equal([5.5, 6.0, 6.5], averages);
        Assert.Equal([2.0, 1.0], payouts);
        Assert.Equal([(5, 2.0)], splits);
        Assert.Equal(new DateOnly(2026, 1, 5), s.PriceHistoryLastDataPointDate);
        Assert.True(s.LastUpdatedTimeUtc > afterSplit);
    }

    [Fact]
    public async Task MultipleSplitsCompound_AndAreAppliedWithNewPricesAtomically()
    {
        if (!_available) return;
        var id = await SeedSplitSecurityAsync();
        await using (var ctx = NewContext())
            Assert.True((await NewCachedRepository(ctx).UpdateSecurityAsync(SplitUpdate(id, false, [6], [3.0], [Split(4, 2), Split(5, 3)]), default)).IsSuccess);

        var (s, averages, payouts, splits) = await ReadSplitStateAsync(id);
        Assert.Equal(new[] { 11.0 / 6, 12.0 / 6, 3.0 }, averages);
        Assert.Equal(new[] { 4.0 / 6 }, payouts);
        Assert.Equal([(4, 2.0), (5, 3.0)], splits);
        Assert.Equal(new DateOnly(2026, 1, 6), s.PriceHistoryLastDataPointDate);
    }

    [Fact]
    public async Task ConflictingRatioForRecordedSplit_FailsAndChangesNothing()
    {
        if (!_available) return;
        var id = await SeedSplitSecurityAsync();
        await using (var ctx = NewContext())
            Assert.True((await NewCachedRepository(ctx).UpdateSecurityAsync(SplitUpdate(id, false, [], [], [Split(5, 2)]), default)).IsSuccess);

        await using (var ctx = NewContext())
        {
            var result = await NewCachedRepository(ctx).UpdateSecurityAsync(SplitUpdate(id, false, [6], [9.0], [Split(5, 3)]), default);
            Assert.True(result.IsFailed);
            Assert.False(result.HasError<Application.Updates.NoNewHistoryError>());
        }

        var (_, averages, _, splits) = await ReadSplitStateAsync(id);
        Assert.Equal([5.5, 6.0], averages);
        Assert.Equal([(5, 2.0)], splits);
    }

    [Fact]
    public async Task SplitOnlyUpdate_WhenTheWriteFails_RollsBackAdjustmentsSplitAndCursor()
    {
        if (!_available) return;
        var id = await SeedSplitSecurityAsync();
        await using (var ctx = NewContext())
        {
            ctx.Set<Infrastructure.DB.Entities.MarketData.DividendPayout>().Add(new() { SecurityId = id, PayoutDate = new DateOnly(2026, 1, 9), PayoutAmount = 1 });
            await ctx.SaveChangesAsync();
        }

        // The incoming payout collides with the stored payout on 2026-01-09 (unique security/date) when SaveChanges runs.
        await using (var ctx = NewContext())
            Assert.True((await NewCachedRepository(ctx).UpdateSecurityAsync(SplitUpdate(id, false, [], [], [Split(5, 2)], [Payout(9, 5)]), default)).IsFailed);

        var (_, averages, payouts, splits) = await ReadSplitStateAsync(id);
        Assert.Equal([11.0, 12.0], averages);
        Assert.Equal([4.0, 1.0], payouts);
        Assert.Empty(splits);
    }
    [Fact]
    public async Task ReverseSplit_MultipliesStoredPricesAndPayouts()
    {
        if (!_available) return;
        var id = await SeedSplitSecurityAsync();
        await using (var ctx = NewContext())
            Assert.True((await NewCachedRepository(ctx).UpdateSecurityAsync(SplitUpdate(id, false, [], [], [Split(5, 0.1)]), default)).IsSuccess);

        var (_, averages, payouts, splits) = await ReadSplitStateAsync(id);
        Assert.Equal(new[] { 110.0, 120.0 }, averages.Select(a => Math.Round(a, 9)));
        Assert.Equal(new[] { 40.0 }, payouts.Select(a => Math.Round(a, 9)));
        Assert.Equal([(5, 0.1)], splits);
    }

    [Fact]
    public async Task MixedHistoryWithNewSplit_RestatedStoredRowsReplaceAdjustedOnes_WithoutDoubleAdjustment()
    {
        if (!_available) return;
        var id = await SeedSplitSecurityAsync();
        await using (var ctx = NewContext())
            Assert.True((await NewCachedRepository(ctx).UpdateSecurityAsync(SplitUpdate(id, false, [2, 5], [6.25, 6.5], [Split(5, 2)], [Payout(2, 1.5)]), default)).IsSuccess);

        var (s, averages, payouts, _) = await ReadSplitStateAsync(id);
        Assert.Equal([5.5, 6.25, 6.5], averages);
        Assert.Equal([1.5], payouts);
        Assert.Equal(new DateOnly(2026, 1, 5), s.PriceHistoryLastDataPointDate);
    }

    [Fact]
    public async Task OldRowsWithoutANewSplit_AndDuplicateIncomingSplitEvents_FailWithoutChanges()
    {
        if (!_available) return;
        var id = await SeedSplitSecurityAsync();
        await using (var ctx = NewContext())
            Assert.True((await NewCachedRepository(ctx).UpdateSecurityAsync(SplitUpdate(id, false, [2, 5], [6.0, 7.0], []), default)).IsFailed);
        await using (var ctx = NewContext())
            Assert.True((await NewCachedRepository(ctx).UpdateSecurityAsync(SplitUpdate(id, false, [5], [7.0], [Split(5, 2), Split(5, 3)]), default)).IsFailed);
        await using (var ctx = NewContext())
            Assert.True((await NewCachedRepository(ctx).UpdateSecurityAsync(SplitUpdate(id, false, [], [], [Split(5, -2)]), default)).IsFailed);

        var (s, averages, payouts, splits) = await ReadSplitStateAsync(id);
        Assert.Equal([11.0, 12.0], averages);
        Assert.Equal([4.0], payouts);
        Assert.Empty(splits);
        Assert.Equal(new DateOnly(2026, 1, 2), s.PriceHistoryLastDataPointDate);
    }

    [Fact]
    public async Task SplitOnlyWithOutbox_CommitsAdjustmentAndCursorTogether_ThenReplayIsNoNewHistory()
    {
        if (!_available) return;
        var (id, _, outboxId) = await SeedSecuritiesWithOutboxAsync();
        await using (var ctx = NewContext())
            Assert.True((await NewCachedRepository(ctx).UpdateSecurityAsync(SplitUpdate(id, false, [], [], [Split(5, 2)]), default, new Application.Updates.OutboxProgress(outboxId))).IsSuccess);

        var (s, averages, _, splits) = await ReadSplitStateAsync(id);
        Assert.Equal([5.5, 6.0], averages);
        Assert.Equal([(5, 2.0)], splits);
        Assert.Equal(new DateOnly(2026, 1, 2), s.PriceHistoryLastDataPointDate);
        await using (var read = NewContext())
            Assert.Equal(id, (await read.ExchangeTransitionOutbox.SingleAsync(o => o.Id == outboxId)).LastProcessedSecurityId);

        await using var ctx2 = NewContext();
        var replay = await NewCachedRepository(ctx2).UpdateSecurityAsync(SplitUpdate(id, false, [], [], [Split(5, 2)]), default, new Application.Updates.OutboxProgress(outboxId));
        Assert.True(replay.HasError<Application.Updates.NoNewHistoryError>());
        Assert.Equal([5.5, 6.0], (await ReadSplitStateAsync(id)).averages);
    }

    [Fact]
    public async Task SplitOnlyWithOutbox_WhenTheWriteFails_RollsBackAdjustmentSplitAndCursor()
    {
        if (!_available) return;
        var (id, _, outboxId) = await SeedSecuritiesWithOutboxAsync();
        await using (var ctx = NewContext())
        {
            ctx.Set<Infrastructure.DB.Entities.MarketData.DividendPayout>().Add(new() { SecurityId = id, PayoutDate = new DateOnly(2026, 1, 9), PayoutAmount = 1 });
            await ctx.SaveChangesAsync();
        }

        await using (var ctx = NewContext())
            Assert.True((await NewCachedRepository(ctx).UpdateSecurityAsync(SplitUpdate(id, false, [], [], [Split(5, 2)], [Payout(9, 5)]), default, new Application.Updates.OutboxProgress(outboxId))).IsFailed);

        var (_, averages, payouts, splits) = await ReadSplitStateAsync(id);
        Assert.Equal([11.0, 12.0], averages);
        Assert.Equal([1.0], payouts);
        Assert.Empty(splits);
        await using var read = NewContext();
        Assert.Equal(0, (await read.ExchangeTransitionOutbox.SingleAsync(o => o.Id == outboxId)).LastProcessedSecurityId);
    }

    [Fact]
    public async Task UpdateSecurity_NeverMovesTheCursorBackwards_AndToleratesAMissingRecord()
    {
        if (!_available) return;
        var (id, otherId, outboxId) = await SeedSecuritiesWithOutboxAsync();
        Assert.True(otherId > id);
        await using (var ctx = NewContext())
        {
            (await ctx.ExchangeTransitionOutbox.SingleAsync(o => o.Id == outboxId)).LastProcessedSecurityId = otherId;
            await ctx.SaveChangesAsync();
        }

        await using (var ctx = NewContext())
        {
            var update = DomainStock("AAA", await ctx.Set<Infrastructure.DB.Entities.Currency>().Select(c => c.Id).FirstAsync(), 3);
            update.Id = id;
            Assert.True((await NewSecurityRepository(ctx).UpdateSecurityAsync(update, default, new Application.Updates.OutboxProgress(outboxId))).IsSuccess);
        }
        await using (var ctx = NewContext())
        {
            var update = DomainStock("AAA", await ctx.Set<Infrastructure.DB.Entities.Currency>().Select(c => c.Id).FirstAsync(), 4);
            update.Id = id;
            Assert.True((await NewSecurityRepository(ctx).UpdateSecurityAsync(update, default, new Application.Updates.OutboxProgress(outboxId + 1000))).IsSuccess);
        }

        await using var read = NewContext();
        Assert.Equal(otherId, (await read.ExchangeTransitionOutbox.SingleAsync(o => o.Id == outboxId)).LastProcessedSecurityId);
        Assert.Equal(new DateOnly(2026, 1, 4), (await read.Set<Infrastructure.DB.Entities.Base.PubliclyTradedSecurityBase>().SingleAsync(s => s.Id == id)).PriceHistoryLastDataPointDate);
    }

    [Fact]
    public async Task Reads_OrderHistoriesByDate_TotalReturnReadDropsPrices_AndBothCachesRefreshAfterAnUpdate()
    {
        if (!_available) return;
        var id = await SeedSplitSecurityAsync();
        // Rows with earlier dates but higher ids: the reads must order by date, not by insertion.
        await using (var ctx = NewContext())
        {
            ctx.DailyPrices.Add(new() { SecurityId = id, Date = new DateOnly(2025, 12, 31), Average = 10, Close = 10 });
            ctx.Set<Infrastructure.DB.Entities.MarketData.DividendPayout>().Add(new() { SecurityId = id, PayoutDate = new DateOnly(2026, 1, 1), PayoutAmount = 1 });
            ctx.Set<Infrastructure.DB.Entities.MarketData.Split>().AddRange(
                new Infrastructure.DB.Entities.MarketData.Split { SecurityId = id, Date = new DateOnly(2025, 12, 20), SplitRatio = 2 },
                new Infrastructure.DB.Entities.MarketData.Split { SecurityId = id, Date = new DateOnly(2025, 12, 10), SplitRatio = 3 });
            await ctx.SaveChangesAsync();
        }

        await using (var ctx = NewContext())
        {
            var repository = NewCachedRepository(ctx);
            var full = Assert.IsType<Qlarissa.Domain.Securities.Stock>(await repository.GetSecurityFromCacheAsync(id, default));
            Assert.Equal([new DateOnly(2025, 12, 31), new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 2)], full.PriceHistory.Select(p => p.Date));
            Assert.Equal([new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 2)], full.DividendPayouts.Select(p => p.PayoutDate));
            Assert.Equal([new DateOnly(2025, 12, 10), new DateOnly(2025, 12, 20)], full.Splits.Select(s => s.Date));
            Assert.Equal("NMS", full.Exchange.ShortName);
            Assert.False(string.IsNullOrEmpty(full.Currency.Symbol));

            var totalReturn = await repository.GetSecurityAsTotalReturnFromCacheAsync(id, default);
            Assert.Empty(totalReturn!.PriceHistory);
            Assert.Equal(
                Application.TotalReturnCalculator.CalculateWithBase100(full).Select(p => (p.Date, p.Value)),
                totalReturn.PriceHistoryAsTotalReturns.Select(p => (p.Date, p.Value)));
            Assert.Equal("NMS", totalReturn.Exchange.ShortName);
        }

        await using (var ctx = NewContext())
            Assert.True((await NewCachedRepository(ctx).UpdateSecurityAsync(SplitUpdate(id, false, [5], [13.0], []), default)).IsSuccess);

        await using (var ctx = NewContext())
        {
            var repository = NewCachedRepository(ctx);
            Assert.Equal(new DateOnly(2026, 1, 5), (await repository.GetSecurityFromCacheAsync(id, default))!.PriceHistory[^1].Date);
            Assert.Equal(new DateOnly(2026, 1, 5), (await repository.GetSecurityAsTotalReturnFromCacheAsync(id, default))!.PriceHistoryAsTotalReturns[^1].Date);
        }
    }

    [Theory]
    [InlineData(2.0)]
    [InlineData(0.1)]
    public async Task TotalReturn_AfterSplitOnlyUpdateAndNewPrice_EqualsTheSeriesOfUnsplitData(double ratio)
    {
        if (!_available) return;
        var id = await SeedSplitSecurityAsync();
        // Old basis: 11, 12 with payout 4 on day 2. After a split the new price 13/ratio continues the series without a jump.
        await using (var ctx = NewContext())
            Assert.True((await NewCachedRepository(ctx).UpdateSecurityAsync(SplitUpdate(id, false, [], [], [Split(4, ratio)]), default)).IsSuccess);
        await using (var ctx = NewContext())
            Assert.True((await NewCachedRepository(ctx).UpdateSecurityAsync(SplitUpdate(id, false, [5], [13.0 / ratio], [Split(4, ratio)], [Payout(5, 1.0 / ratio)]), default)).IsSuccess);

        await using var read = NewContext();
        var stored = await NewCachedRepository(read).GetSecurityAsync(id, default);
        var actual = Application.TotalReturnCalculator.CalculateWithBase100(stored!);

        var unsplit = new Qlarissa.Domain.Securities.Stock
        {
            PriceHistory = [.. new[] { (1, 11.0), (2, 12.0), (5, 13.0) }.Select(x => new Qlarissa.Domain.Securities.MarketData.DailyPrice { Date = new DateOnly(2026, 1, x.Item1), Average = x.Item2 })],
            DividendPayouts = [Payout(2, 4), Payout(5, 1)]
        };
        var expected = Application.TotalReturnCalculator.CalculateWithBase100(unsplit);

        Assert.Equal(expected.Count, actual.Count);
        for (var i = 0; i < expected.Count; i++)
        {
            Assert.Equal(expected[i].Date, actual[i].Date);
            Assert.Equal(expected[i].Value, actual[i].Value, 6);
        }
    }
    [Fact]
    public async Task MigratedSchema_HasRenamedColumnOutboxTable_AndNoPendingModelChanges()
    {
        if (!_available) return;
        await SeedAsync("NMS", 0);

        await using var ctx = NewContext();
        Assert.False(ctx.GetService<IMigrationsAssembly>().ModelSnapshot is null);
        Assert.False(ctx.Database.HasPendingModelChanges());

        await using var conn = new SqlConnection(ConnectionString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID('SecurityBase') AND name = 'LastUpdatedTimeUtc'";
        Assert.Equal(1, (int)(await cmd.ExecuteScalarAsync())!);
        cmd.CommandText = "SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID('SecurityBase') AND name = 'InformationLastUpdatedTime'";
        Assert.Equal(0, (int)(await cmd.ExecuteScalarAsync())!);
    }
}
