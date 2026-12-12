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
