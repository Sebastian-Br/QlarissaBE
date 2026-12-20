using Qlarissa.Application.Updates;
using Qlarissa.Domain.Securities;
using Qlarissa.Domain.Securities.MarketData;
using Entities = Qlarissa.Infrastructure.DB.Entities;

namespace Qlarissa.Infrastructure.Tests.DB.Repositories;

/// <summary>
/// A newly observed split adjusts the stored prices and payouts exactly once, together with any new history, or not at all.
/// Every test starts from <see cref="AutomaticUpdateLocalDbTestBase.SeedSplitSecurityAsync"/>: averages 11 (January 1) and
/// 12 (January 2) and a payout of 4 on January 2.
/// </summary>
public sealed class SplitAdjustmentLocalDbTests : AutomaticUpdateLocalDbTestBase
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SplitOnlyUpdate_AdjustsStoredPricesAndPayoutsOnce_KeepsMarkerAndTimestamp_AndReplayIsANoOp(bool etf)
    {
        if (!LocalDbAvailable) return;
        var id = await SeedSplitSecurityAsync(etf);
        var before = (await ReadStoredStateAsync(id)).Security;
        await using (var ctx = NewContext())
            await NewRepositoryWithSharedCache(ctx).GetSecurityFromCacheAsync(id, default); // populate the cache

        for (var attempt = 0; attempt < 2; attempt++)
        {
            await using var ctx = NewContext();
            var result = await NewRepositoryWithSharedCache(ctx).UpdateSecurityAsync(SplitUpdate(id, etf, [], [], [SplitOn(5, 2)]), default);
            if (attempt == 0)
                Assert.True(result.IsSuccess);
            else
                Assert.True(result.HasError<NoNewHistoryError>());
        }

        var after = await ReadStoredStateAsync(id);
        Assert.Equal([5.5, 6.0], after.Averages);
        Assert.Equal([2.0], after.Payouts);
        Assert.Equal([(5, 2.0)], after.Splits);
        Assert.Equal(before.PriceHistoryLastDataPointDate, after.Security.PriceHistoryLastDataPointDate);
        Assert.Equal(before.LastUpdatedTimeUtc, after.Security.LastUpdatedTimeUtc);
        Assert.Equal(before.PriceLastUpdatedTime, after.Security.PriceLastUpdatedTime);
        await using var cacheCtx = NewContext();
        var cached = await NewRepositoryWithSharedCache(cacheCtx).GetSecurityFromCacheAsync(id, default);
        Assert.Equal([5.5, 6.0], cached!.PriceHistory.Select(p => p.Average));
    }

    [Fact]
    public async Task FinalRowArrivingAfterSplitOnlyUpdate_DoesNotAdjustAgainOrAlterIncomingRows()
    {
        if (!LocalDbAvailable) return;
        var id = await SeedSplitSecurityAsync();
        await using (var ctx = NewContext())
            Assert.True((await NewRepositoryWithSharedCache(ctx).UpdateSecurityAsync(SplitUpdate(id, false, [], [], [SplitOn(5, 2)]), default)).IsSuccess);
        var lastUpdatedAfterSplit = (await ReadStoredStateAsync(id)).Security.LastUpdatedTimeUtc;

        await using (var ctx = NewContext())
            Assert.True((await NewRepositoryWithSharedCache(ctx).UpdateSecurityAsync(SplitUpdate(id, false, [5], [6.5], [SplitOn(5, 2)], [PayoutOn(5, 1)]), default)).IsSuccess);

        var stored = await ReadStoredStateAsync(id);
        Assert.Equal([5.5, 6.0, 6.5], stored.Averages);
        Assert.Equal([2.0, 1.0], stored.Payouts);
        Assert.Equal([(5, 2.0)], stored.Splits);
        Assert.Equal(January2026(5), stored.Security.PriceHistoryLastDataPointDate);
        Assert.True(stored.Security.LastUpdatedTimeUtc > lastUpdatedAfterSplit);
    }

    [Fact]
    public async Task MultipleSplitsCompound_AndAreAppliedWithNewPricesAtomically()
    {
        if (!LocalDbAvailable) return;
        var id = await SeedSplitSecurityAsync();
        await using (var ctx = NewContext())
            Assert.True((await NewRepositoryWithSharedCache(ctx).UpdateSecurityAsync(SplitUpdate(id, false, [6], [3.0], [SplitOn(4, 2), SplitOn(5, 3)]), default)).IsSuccess);

        var stored = await ReadStoredStateAsync(id);
        Assert.Equal(new[] { 11.0 / 6, 12.0 / 6, 3.0 }, stored.Averages);
        Assert.Equal(new[] { 4.0 / 6 }, stored.Payouts);
        Assert.Equal([(4, 2.0), (5, 3.0)], stored.Splits);
        Assert.Equal(January2026(6), stored.Security.PriceHistoryLastDataPointDate);
    }

    [Fact]
    public async Task ConflictingRatioForRecordedSplit_FailsAndChangesNothing()
    {
        if (!LocalDbAvailable) return;
        var id = await SeedSplitSecurityAsync();
        await using (var ctx = NewContext())
            Assert.True((await NewRepositoryWithSharedCache(ctx).UpdateSecurityAsync(SplitUpdate(id, false, [], [], [SplitOn(5, 2)]), default)).IsSuccess);

        await using (var ctx = NewContext())
        {
            var result = await NewRepositoryWithSharedCache(ctx).UpdateSecurityAsync(SplitUpdate(id, false, [6], [9.0], [SplitOn(5, 3)]), default);
            Assert.True(result.IsFailed);
            Assert.False(result.HasError<NoNewHistoryError>());
        }

        var stored = await ReadStoredStateAsync(id);
        Assert.Equal([5.5, 6.0], stored.Averages);
        Assert.Equal([(5, 2.0)], stored.Splits);
    }

    [Fact]
    public async Task SplitOnlyUpdate_WhenTheWriteFails_RollsBackAdjustmentsSplitAndCursor()
    {
        if (!LocalDbAvailable) return;
        var id = await SeedSplitSecurityAsync();
        await using (var ctx = NewContext())
        {
            ctx.Set<Entities.MarketData.DividendPayout>().Add(new() { SecurityId = id, PayoutDate = January2026(9), PayoutAmount = 1 });
            await ctx.SaveChangesAsync();
        }

        // The incoming payout collides with the stored payout on 2026-01-09 (unique security/date) when SaveChanges runs.
        await using (var ctx = NewContext())
            Assert.True((await NewRepositoryWithSharedCache(ctx).UpdateSecurityAsync(SplitUpdate(id, false, [], [], [SplitOn(5, 2)], [PayoutOn(9, 5)]), default)).IsFailed);

        var stored = await ReadStoredStateAsync(id);
        Assert.Equal([11.0, 12.0], stored.Averages);
        Assert.Equal([4.0, 1.0], stored.Payouts);
        Assert.Empty(stored.Splits);
    }

    [Fact]
    public async Task ReverseSplit_MultipliesStoredPricesAndPayouts()
    {
        if (!LocalDbAvailable) return;
        var id = await SeedSplitSecurityAsync();
        await using (var ctx = NewContext())
            Assert.True((await NewRepositoryWithSharedCache(ctx).UpdateSecurityAsync(SplitUpdate(id, false, [], [], [SplitOn(5, 0.1)]), default)).IsSuccess);

        var stored = await ReadStoredStateAsync(id);
        Assert.Equal(new[] { 110.0, 120.0 }, stored.Averages.Select(a => Math.Round(a, 9)));
        Assert.Equal(new[] { 40.0 }, stored.Payouts.Select(a => Math.Round(a, 9)));
        Assert.Equal([(5, 0.1)], stored.Splits);
    }

    [Fact]
    public async Task MixedHistoryWithNewSplit_RestatedStoredRowsReplaceAdjustedOnes_WithoutDoubleAdjustment()
    {
        if (!LocalDbAvailable) return;
        var id = await SeedSplitSecurityAsync();
        await using (var ctx = NewContext())
            Assert.True((await NewRepositoryWithSharedCache(ctx).UpdateSecurityAsync(SplitUpdate(id, false, [2, 5], [6.25, 6.5], [SplitOn(5, 2)], [PayoutOn(2, 1.5)]), default)).IsSuccess);

        var stored = await ReadStoredStateAsync(id);
        Assert.Equal([5.5, 6.25, 6.5], stored.Averages);
        Assert.Equal([1.5], stored.Payouts);
        Assert.Equal(January2026(5), stored.Security.PriceHistoryLastDataPointDate);
    }

    [Fact]
    public async Task OldRowsWithoutANewSplit_AndDuplicateIncomingSplitEvents_FailWithoutChanges()
    {
        if (!LocalDbAvailable) return;
        var id = await SeedSplitSecurityAsync();
        await using (var ctx = NewContext())
            Assert.True((await NewRepositoryWithSharedCache(ctx).UpdateSecurityAsync(SplitUpdate(id, false, [2, 5], [6.0, 7.0], []), default)).IsFailed);
        await using (var ctx = NewContext())
            Assert.True((await NewRepositoryWithSharedCache(ctx).UpdateSecurityAsync(SplitUpdate(id, false, [5], [7.0], [SplitOn(5, 2), SplitOn(5, 3)]), default)).IsFailed);
        await using (var ctx = NewContext())
            Assert.True((await NewRepositoryWithSharedCache(ctx).UpdateSecurityAsync(SplitUpdate(id, false, [], [], [SplitOn(5, -2)]), default)).IsFailed);

        var stored = await ReadStoredStateAsync(id);
        Assert.Equal([11.0, 12.0], stored.Averages);
        Assert.Equal([4.0], stored.Payouts);
        Assert.Empty(stored.Splits);
        Assert.Equal(January2026(2), stored.Security.PriceHistoryLastDataPointDate);
    }

    [Theory]
    [InlineData(2.0)]
    [InlineData(0.1)]
    public async Task TotalReturn_AfterSplitOnlyUpdateAndNewPrice_EqualsTheSeriesOfUnsplitData(double ratio)
    {
        if (!LocalDbAvailable) return;
        var id = await SeedSplitSecurityAsync();
        // Old basis: 11, 12 with payout 4 on day 2. After a split the new price 13/ratio continues the series without a jump.
        await using (var ctx = NewContext())
            Assert.True((await NewRepositoryWithSharedCache(ctx).UpdateSecurityAsync(SplitUpdate(id, false, [], [], [SplitOn(4, ratio)]), default)).IsSuccess);
        await using (var ctx = NewContext())
            Assert.True((await NewRepositoryWithSharedCache(ctx).UpdateSecurityAsync(SplitUpdate(id, false, [5], [13.0 / ratio], [SplitOn(4, ratio)], [PayoutOn(5, 1.0 / ratio)]), default)).IsSuccess);

        await using var read = NewContext();
        var stored = await NewRepositoryWithSharedCache(read).GetSecurityAsync(id, default);
        var actual = Application.TotalReturnCalculator.CalculateWithBase100(stored!);

        var unsplit = new Stock
        {
            PriceHistory =
            [
                new DailyPrice { Date = January2026(1), Average = 11.0 },
                new DailyPrice { Date = January2026(2), Average = 12.0 },
                new DailyPrice { Date = January2026(5), Average = 13.0 }
            ],
            DividendPayouts = [PayoutOn(2, 4), PayoutOn(5, 1)]
        };
        var expected = Application.TotalReturnCalculator.CalculateWithBase100(unsplit);

        Assert.Equal(expected.Count, actual.Count);
        for (var i = 0; i < expected.Count; i++)
        {
            Assert.Equal(expected[i].Date, actual[i].Date);
            Assert.Equal(expected[i].Value, actual[i].Value, 6);
        }
    }
}
