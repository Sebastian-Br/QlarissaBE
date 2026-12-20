using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Qlarissa.Domain.Securities;
using Qlarissa.Infrastructure.DB;
using Qlarissa.Infrastructure.DB.Repositories;
using System.Data.Common;

namespace Qlarissa.Infrastructure.Tests.DB.Repositories;

/// <summary>
/// Market-state recording that creates exchange-transition outbox records, the outbox repository, the batched security ids
/// the outbox processor walks through, the state summaries and the migrated schema.
/// </summary>
public sealed class ExchangeTransitionOutboxLocalDbTests : AutomaticUpdateLocalDbTestBase
{
    private async Task<List<int>> OutboxExchangeIdsAsync()
    {
        await using var ctx = NewContext();
        return await ctx.ExchangeTransitionOutbox.OrderBy(o => o.Id).Select(o => o.ExchangeId).ToListAsync();
    }

    [Fact]
    public async Task Outbox_IsCreatedOnlyForRegularToNonRegularTransitions()
    {
        if (!LocalDbAvailable) return;
        var id = await SeedExchangeAsync("NMS", 0);

        await RecordMarketStateAsync("NMS", MarketState.Closed, 0);   // first observation: no outbox
        await RecordMarketStateAsync("NMS", MarketState.Regular, 1);  // entering REGULAR: no outbox
        await RecordMarketStateAsync("NMS", MarketState.Regular, 2);  // unchanged
        await RecordMarketStateAsync("NMS", MarketState.Pre, 0);      // stale (older than latest)
        await RecordMarketStateAsync("XXX", MarketState.Closed, 3);   // unknown exchange
        Assert.Empty(await OutboxExchangeIdsAsync());

        await RecordMarketStateAsync("NMS", MarketState.Post, 5);     // REGULAR -> non-REGULAR
        Assert.Equal([id], await OutboxExchangeIdsAsync());

        await RecordMarketStateAsync("NMS", MarketState.Closed, 6);   // non-REGULAR -> non-REGULAR
        Assert.Single(await OutboxExchangeIdsAsync());

        await using var ctx = NewContext();
        var entry = await ctx.ExchangeTransitionOutbox.SingleAsync();
        Assert.Equal(ObservationStart.AddMinutes(5), entry.ObservedAtUtc);
        Assert.Equal(0, entry.LastProcessedSecurityId);
    }

    [Fact]
    public async Task Outbox_ConcurrentIdenticalTransitions_CreateExactlyOneRecord()
    {
        if (!LocalDbAvailable) return;
        await SeedExchangeAsync("NMS", 0);
        await RecordMarketStateAsync("NMS", MarketState.Regular, 0);

        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => RecordMarketStateAsync("NMS", MarketState.Closed, 1)));

        Assert.Single(await OutboxExchangeIdsAsync());
    }

    [Fact]
    public async Task OutboxRepository_OldestFirst_CursorOnlyMovesForward_CompleteRemoves()
    {
        if (!LocalDbAvailable) return;
        await SeedExchangeAsync("NMS", 0);
        await SeedExchangeAsync("LSE", 0);
        await RecordMarketStateAsync("NMS", MarketState.Regular, 0);
        await RecordMarketStateAsync("NMS", MarketState.Closed, 1);
        await RecordMarketStateAsync("LSE", MarketState.Regular, 0);
        await RecordMarketStateAsync("LSE", MarketState.Closed, 1);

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

    [Fact]
    public async Task SecurityIds_AreReturnedInIdOrderAfterTheCursor_PerExchangeOnly()
    {
        if (!LocalDbAvailable) return;
        const int batchSize = 2;
        var nms = await SeedExchangeAsync("NMS", 5);
        await SeedExchangeAsync("LSE", 2);

        await using var ctx = NewContext();
        var repo = NewRepositoryWithFreshCache(ctx);
        var all = new List<int>();
        var cursor = 0;
        while (true)
        {
            var batch = await repo.GetSecurityIdsOfExchangeAsync(nms, cursor, batchSize, default);
            if (batch.Count == 0) break;
            Assert.True(batch.Count <= batchSize);
            all.AddRange(batch);
            cursor = batch[^1];
        }

        Assert.Equal(5, all.Count);
        Assert.Equal(all.OrderBy(i => i), all);
    }

    [Fact]
    public async Task StateSummaries_ReportBaselineWindowAndLatest_ForExchangesWithSecuritiesOnly()
    {
        if (!LocalDbAvailable) return;
        await SeedExchangeAsync("LONG", 1);      // single longstanding REGULAR row
        await SeedExchangeAsync("NEW", 1);       // REGULAR only within the window
        await SeedExchangeAsync("FLAP", 1);      // non-REGULAR within the window
        await SeedExchangeAsync("EMPTY", 0);     // no securities: not listed
        var cutoff = ObservationStart;
        await using (var ctx = NewContext())
        {
            var repo = new ExchangeRepository(ctx);
            await repo.RecordMarketStateAsync("LONG", MarketState.Regular, cutoff.AddDays(-30), MaxStoredObservations, default);
            await repo.RecordMarketStateAsync("NEW", MarketState.Regular, cutoff.AddHours(1), MaxStoredObservations, default);
            await repo.RecordMarketStateAsync("FLAP", MarketState.Regular, cutoff.AddDays(-30), MaxStoredObservations, default);
            await repo.RecordMarketStateAsync("FLAP", MarketState.Closed, cutoff.AddHours(2), MaxStoredObservations, default);
            await repo.RecordMarketStateAsync("FLAP", MarketState.Regular, cutoff.AddHours(3), MaxStoredObservations, default);
            await repo.RecordMarketStateAsync("EMPTY", MarketState.Regular, cutoff.AddDays(-30), MaxStoredObservations, default);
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
        if (!LocalDbAvailable) return;
        var cutoff = ObservationStart;
        var tie = await SeedExchangeAsync("TIE", 1);              // two baseline rows exactly at the cutoff: the later-inserted one wins
        var older = await SeedExchangeAsync("OLDER", 2);          // several rows before the cutoff: the newest is the baseline
        var windowTie = await SeedExchangeAsync("WINTIE", 1);     // two window rows at the same time: the later-inserted one is the latest
        var unordered = await SeedExchangeAsync("UNORDERED", 1);  // window rows inserted out of time order: time decides, not id
        await SeedExchangeAsync("NOHISTORY", 1);                  // securities but no history at all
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

    [Fact]
    public async Task MigratedSchema_HasRenamedColumnOutboxTable_AndNoPendingModelChanges()
    {
        if (!LocalDbAvailable) return;
        await SeedExchangeAsync("NMS", 0);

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

    private sealed class CommandCounter : DbCommandInterceptor
    {
        public int Count { get; private set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Count++;
            return ValueTask.FromResult(result);
        }
    }
}
