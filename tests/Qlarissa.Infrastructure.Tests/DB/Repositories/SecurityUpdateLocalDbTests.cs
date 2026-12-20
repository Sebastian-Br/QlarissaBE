using Microsoft.EntityFrameworkCore;
using Qlarissa.Application.Updates;
using Qlarissa.Domain.Securities;
using Entities = Qlarissa.Infrastructure.DB.Entities;

namespace Qlarissa.Infrastructure.Tests.DB.Repositories;

/// <summary>
/// Security updates that also advance an exchange-transition outbox cursor: both are saved together or not at all.
/// Also covers the cached reads that must reflect an update.
/// </summary>
public sealed class SecurityUpdateLocalDbTests : AutomaticUpdateLocalDbTestBase
{
    [Fact]
    public async Task UpdateSecurity_WithProgress_CommitsSecurityWriteAndCursorTogether()
    {
        if (!LocalDbAvailable) return;
        var seeded = await SeedTwoSecuritiesWithOutboxAsync();
        var update = DomainStock("AAA", 1, 3);
        update.Id = seeded.SecurityId;
        await using (var ctx = NewContext())
        {
            update.Currency.Id = await FirstCurrencyIdAsync(ctx);
            Assert.True((await NewRepositoryWithFreshCache(ctx).UpdateSecurityAsync(update, default, new OutboxProgress(seeded.OutboxId))).IsSuccess);
        }

        var stored = await ReadStoredStateAsync(seeded.SecurityId);
        Assert.Equal(January2026(3), stored.Security.PriceHistoryLastDataPointDate);
        Assert.Equal(3, stored.Averages.Count);
        Assert.Equal(seeded.SecurityId, await ReadOutboxCursorAsync(seeded.OutboxId));
    }

    [Fact]
    public async Task UpdateSecurity_WhenTheWriteFails_NeitherSecurityNorCursorIsPartiallyCommitted()
    {
        if (!LocalDbAvailable) return;
        var seeded = await SeedTwoSecuritiesWithOutboxAsync();
        // Taking over another security's unique symbol makes SaveChanges fail after the cursor change was staged.
        var update = DomainStock("BBB", 1, 3);
        update.Id = seeded.SecurityId;
        await using (var ctx = NewContext())
        {
            update.Currency.Id = await FirstCurrencyIdAsync(ctx);
            var result = await NewRepositoryWithFreshCache(ctx).UpdateSecurityAsync(update, default, new OutboxProgress(seeded.OutboxId));
            Assert.True(result.IsFailed);
        }

        var stored = await ReadStoredStateAsync(seeded.SecurityId);
        Assert.Equal("AAA", stored.Security.Symbol);
        Assert.Equal(January2026(2), stored.Security.PriceHistoryLastDataPointDate);
        Assert.Equal(2, stored.Averages.Count);
        Assert.Equal(0, await ReadOutboxCursorAsync(seeded.OutboxId));
        Assert.NotEqual(seeded.SecurityId, seeded.OtherSecurityId);
    }

    [Fact]
    public async Task UpdateSecurity_EveryFailurePath_LeavesNothingStagedForALaterSave()
    {
        if (!LocalDbAvailable) return;
        var seeded = await SeedTwoSecuritiesWithOutboxAsync();
        var id = seeded.SecurityId;
        await using (var ctx = NewContext())
            Assert.True((await NewRepositoryWithSharedCache(ctx).UpdateSecurityAsync(SplitUpdate(id, false, [], [], [SplitOn(5, 2)]), default)).IsSuccess);

        // Database failure: taking over another security's unique symbol makes SaveChanges fail after the cursor change was staged.
        var takeOverSymbol = DomainStock("BBB", 1, 3);
        takeOverSymbol.Id = id;
        await using (var ctx = NewContext())
        {
            takeOverSymbol.Currency.Id = await FirstCurrencyIdAsync(ctx);
            Assert.True((await NewRepositoryWithFreshCache(ctx).UpdateSecurityAsync(takeOverSymbol, default, new OutboxProgress(seeded.OutboxId))).IsFailed);

            Assert.Empty(ctx.ChangeTracker.Entries());
            Assert.Equal(0, await ctx.SaveChangesAsync());
        }

        // Inconsistent incoming data: a conflicting ratio for an already recorded split.
        await using (var ctx = NewContext())
        {
            Assert.True((await NewRepositoryWithSharedCache(ctx).UpdateSecurityAsync(SplitUpdate(id, false, [6], [9.0], [SplitOn(5, 3)]), default)).IsFailed);

            Assert.Empty(ctx.ChangeTracker.Entries());
            Assert.Equal(0, await ctx.SaveChangesAsync());
        }

        Assert.Equal("AAA", (await ReadStoredStateAsync(id)).Security.Symbol);
        Assert.Equal(0, await ReadOutboxCursorAsync(seeded.OutboxId));
    }

    [Fact]
    public async Task SplitOnlyWithOutbox_CommitsAdjustmentAndCursorTogether_ThenReplayIsNoNewHistory()
    {
        if (!LocalDbAvailable) return;
        var seeded = await SeedTwoSecuritiesWithOutboxAsync();
        var id = seeded.SecurityId;
        await using (var ctx = NewContext())
            Assert.True((await NewRepositoryWithSharedCache(ctx).UpdateSecurityAsync(SplitUpdate(id, false, [], [], [SplitOn(5, 2)]), default, new OutboxProgress(seeded.OutboxId))).IsSuccess);

        var stored = await ReadStoredStateAsync(id);
        Assert.Equal([5.5, 6.0], stored.Averages);
        Assert.Equal([(5, 2.0)], stored.Splits);
        Assert.Equal(January2026(2), stored.Security.PriceHistoryLastDataPointDate);
        Assert.Equal(id, await ReadOutboxCursorAsync(seeded.OutboxId));

        await using var replayContext = NewContext();
        var replay = await NewRepositoryWithSharedCache(replayContext).UpdateSecurityAsync(SplitUpdate(id, false, [], [], [SplitOn(5, 2)]), default, new OutboxProgress(seeded.OutboxId));
        Assert.True(replay.HasError<NoNewHistoryError>());
        Assert.Equal([5.5, 6.0], (await ReadStoredStateAsync(id)).Averages);
    }

    [Fact]
    public async Task SplitOnlyWithOutbox_WhenTheWriteFails_RollsBackAdjustmentSplitAndCursor()
    {
        if (!LocalDbAvailable) return;
        var seeded = await SeedTwoSecuritiesWithOutboxAsync();
        var id = seeded.SecurityId;
        await using (var ctx = NewContext())
        {
            ctx.Set<Entities.MarketData.DividendPayout>().Add(new() { SecurityId = id, PayoutDate = January2026(9), PayoutAmount = 1 });
            await ctx.SaveChangesAsync();
        }

        await using (var ctx = NewContext())
            Assert.True((await NewRepositoryWithSharedCache(ctx).UpdateSecurityAsync(SplitUpdate(id, false, [], [], [SplitOn(5, 2)], [PayoutOn(9, 5)]), default, new OutboxProgress(seeded.OutboxId))).IsFailed);

        var stored = await ReadStoredStateAsync(id);
        Assert.Equal([11.0, 12.0], stored.Averages);
        Assert.Equal([1.0], stored.Payouts);
        Assert.Empty(stored.Splits);
        Assert.Equal(0, await ReadOutboxCursorAsync(seeded.OutboxId));
    }

    [Fact]
    public async Task UpdateSecurity_NeverMovesTheCursorBackwards_AndToleratesAMissingRecord()
    {
        if (!LocalDbAvailable) return;
        var seeded = await SeedTwoSecuritiesWithOutboxAsync();
        var id = seeded.SecurityId;
        Assert.True(seeded.OtherSecurityId > id);
        await using (var ctx = NewContext())
        {
            (await ctx.ExchangeTransitionOutbox.SingleAsync(o => o.Id == seeded.OutboxId)).LastProcessedSecurityId = seeded.OtherSecurityId;
            await ctx.SaveChangesAsync();
        }

        await using (var ctx = NewContext())
        {
            var update = DomainStock("AAA", await FirstCurrencyIdAsync(ctx), 3);
            update.Id = id;
            Assert.True((await NewRepositoryWithFreshCache(ctx).UpdateSecurityAsync(update, default, new OutboxProgress(seeded.OutboxId))).IsSuccess);
        }
        await using (var ctx = NewContext())
        {
            var update = DomainStock("AAA", await FirstCurrencyIdAsync(ctx), 4);
            update.Id = id;
            var missingOutboxId = seeded.OutboxId + 1000;
            Assert.True((await NewRepositoryWithFreshCache(ctx).UpdateSecurityAsync(update, default, new OutboxProgress(missingOutboxId))).IsSuccess);
        }

        Assert.Equal(seeded.OtherSecurityId, await ReadOutboxCursorAsync(seeded.OutboxId));
        Assert.Equal(January2026(4), (await ReadStoredStateAsync(id)).Security.PriceHistoryLastDataPointDate);
    }

    [Fact]
    public async Task Reads_OrderHistoriesByDate_TotalReturnReadDropsPrices_AndBothCachesRefreshAfterAnUpdate()
    {
        if (!LocalDbAvailable) return;
        var id = await SeedSplitSecurityAsync();
        // Rows with earlier dates but higher ids: the reads must order by date, not by insertion.
        await using (var ctx = NewContext())
        {
            ctx.DailyPrices.Add(new() { SecurityId = id, Date = new DateOnly(2025, 12, 31), Average = 10, Close = 10 });
            ctx.Set<Entities.MarketData.DividendPayout>().Add(new() { SecurityId = id, PayoutDate = January2026(1), PayoutAmount = 1 });
            ctx.Set<Entities.MarketData.Split>().AddRange(
                new Entities.MarketData.Split { SecurityId = id, Date = new DateOnly(2025, 12, 20), SplitRatio = 2 },
                new Entities.MarketData.Split { SecurityId = id, Date = new DateOnly(2025, 12, 10), SplitRatio = 3 });
            await ctx.SaveChangesAsync();
        }

        await using (var ctx = NewContext())
        {
            var repository = NewRepositoryWithSharedCache(ctx);
            var full = Assert.IsType<Stock>(await repository.GetSecurityFromCacheAsync(id, default));
            Assert.Equal([new DateOnly(2025, 12, 31), January2026(1), January2026(2)], full.PriceHistory.Select(p => p.Date));
            Assert.Equal([January2026(1), January2026(2)], full.DividendPayouts.Select(p => p.PayoutDate));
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
            Assert.True((await NewRepositoryWithSharedCache(ctx).UpdateSecurityAsync(SplitUpdate(id, false, [5], [13.0], []), default)).IsSuccess);

        await using (var ctx = NewContext())
        {
            var repository = NewRepositoryWithSharedCache(ctx);
            Assert.Equal(January2026(5), (await repository.GetSecurityFromCacheAsync(id, default))!.PriceHistory[^1].Date);
            Assert.Equal(January2026(5), (await repository.GetSecurityAsTotalReturnFromCacheAsync(id, default))!.PriceHistoryAsTotalReturns[^1].Date);
        }
    }
}
