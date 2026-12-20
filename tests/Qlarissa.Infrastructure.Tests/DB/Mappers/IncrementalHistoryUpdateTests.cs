using Qlarissa.Infrastructure.DB.Entities;
using Qlarissa.Infrastructure.DB.Entities.Base;
using Qlarissa.Infrastructure.DB.Entities.MarketData;

namespace Qlarissa.Infrastructure.Tests.DB.Mappers;

/// <summary>
/// Pins the incremental update rules without a database: which old rows are accepted, the exact error texts, that validation happens
/// before anything changes, and which update kind is reported.
/// </summary>
public class IncrementalHistoryUpdateTests
{
    private static readonly DateOnly LastStoredDate = new(2025, 1, 10);

    private static DateOnly Day(int day) => new(2025, 1, day);

    /// <summary>A stored stock with prices on days 8-10 (Average 10, 20, 30), payouts on days 8 and 9 (1 and 2) and a recorded split on day 5.</summary>
    private static Stock StoredStock() => new()
    {
        Name = "Test",
        PriceHistoryLastDataPointDate = LastStoredDate,
        PriceHistory = [StoredPrice(8, 10), StoredPrice(9, 20), StoredPrice(10, 30)],
        DividendPayouts = [new DividendPayout { PayoutDate = Day(8), PayoutAmount = 1 }, new DividendPayout { PayoutDate = Day(9), PayoutAmount = 2 }],
        Splits = [new Split { Date = Day(5), SplitRatio = 2 }]
    };

    private static DailyPrice StoredPrice(int day, double average)
        => new() { Date = Day(day), Open = average, Close = average, High = average, Low = average, Average = average };

    private static Domain.Securities.Stock Incoming(int[] priceDays, (int Day, double Ratio)[] splits, (int Day, double Amount)[]? payouts = null) => new()
    {
        Name = "Test",
        ShortName = "Test",
        Symbol = "TST",
        Currency = new Domain.Currency { Id = 1, Symbol = "USD", Name = "US Dollar" },
        PriceHistory = priceDays.Select(day => new Domain.Securities.MarketData.DailyPrice { Date = Day(day), Open = 100, Close = 100, High = 100, Low = 100, Average = 100 }).ToList(),
        Splits = splits.Select(split => new Domain.Securities.MarketData.Split { Date = Day(split.Day), SplitRatio = split.Ratio }).ToList(),
        DividendPayouts = (payouts ?? []).Select(payout => new Domain.Securities.MarketData.DividendPayout { PayoutDate = Day(payout.Day), PayoutAmount = payout.Amount }).ToList()
    };

    private static double[] StoredAverages(Stock stock) => stock.PriceHistory.OrderBy(p => p.Date).Select(p => p.Average).ToArray();

    private static double[] StoredPayouts(Stock stock) => stock.DividendPayouts.OrderBy(p => p.PayoutDate).Select(p => p.PayoutAmount).ToArray();

    [Fact]
    public void NothingNew_IsReportedAsNoChange_AndChangesNothing()
    {
        var stock = StoredStock();

        var kind = stock.UpdateFromDomainEntity(Incoming([], [(5, 2)]));

        Assert.Equal(SecurityUpdateKind.NoChange, kind);
        Assert.Equal([10, 20, 30], StoredAverages(stock));
        Assert.Single(stock.Splits);
    }

    [Fact]
    public void NewSplitWithoutNewPrices_AdjustsStoredRowsOnce_AndKeepsTheMarker()
    {
        var stock = StoredStock();

        var kind = stock.UpdateFromDomainEntity(Incoming([], [(5, 2), (11, 4)]));

        Assert.Equal(SecurityUpdateKind.SplitsOnly, kind);
        Assert.Equal([2.5, 5, 7.5], StoredAverages(stock));
        Assert.Equal([0.25, 0.5], StoredPayouts(stock));
        Assert.Equal([Day(5), Day(11)], stock.Splits.Select(s => s.Date).OrderBy(d => d));
        Assert.Equal(LastStoredDate, stock.PriceHistoryLastDataPointDate);
    }

    [Fact]
    public void NewPrices_AreAFullUpdate_AndMoveTheMarker()
    {
        var stock = StoredStock();

        var kind = stock.UpdateFromDomainEntity(Incoming([11, 12], []));

        Assert.Equal(SecurityUpdateKind.Full, kind);
        Assert.Equal([10, 20, 30, 100, 100], StoredAverages(stock));
        Assert.Equal(Day(12), stock.PriceHistoryLastDataPointDate);
    }

    [Fact]
    public void WithANewSplit_StoredRowsMayBeRestated_AndReplaceTheAdjustedRow()
    {
        var stock = StoredStock();

        stock.UpdateFromDomainEntity(Incoming([9, 11], [(11, 2)], [(9, 7)]));

        // Day 9 is replaced by the incoming (already adjusted) row instead of being divided again; day 8 and 10 are divided once.
        Assert.Equal([5, 100, 15, 100], StoredAverages(stock));
        Assert.Equal([0.5, 7], StoredPayouts(stock));
    }

    [Fact]
    public void OldPriceWithoutANewSplit_IsRejectedWithItsDate_BeforeAnythingChanges()
    {
        var stock = StoredStock();

        var ex = Assert.Throws<InvalidOperationException>(() => stock.UpdateFromDomainEntity(Incoming([9], [])));

        Assert.Equal("Incoming price history for Stock Test contains an entry for 2025-01-09, attempting to insert entries before or at 2025-01-10.", ex.Message);
        Assert.Equal([10, 20, 30], StoredAverages(stock));
    }

    [Fact]
    public void OldPriceThatIsNotStored_IsRejectedEvenWithANewSplit_AndTheSplitIsNotApplied()
    {
        var stock = StoredStock();

        var ex = Assert.Throws<InvalidOperationException>(() => stock.UpdateFromDomainEntity(Incoming([7, 11], [(11, 2)])));

        Assert.Equal("Incoming price history for Stock Test contains an entry for 2025-01-07, attempting to insert entries before or at 2025-01-10.", ex.Message);
        Assert.Equal([10, 20, 30], StoredAverages(stock));
        Assert.Single(stock.Splits);
    }

    [Fact]
    public void OldPayoutThatIsNotStored_IsRejectedEvenWithANewSplit()
    {
        var stock = StoredStock();

        var ex = Assert.Throws<InvalidOperationException>(() => stock.UpdateFromDomainEntity(Incoming([], [(11, 2)], [(10, 3)])));

        Assert.Equal("Incoming payout history for Stock Test contains an entry for 2025-01-10, attempting to insert entries before or at 2025-01-10.", ex.Message);
        Assert.Equal([1, 2], StoredPayouts(stock));
        Assert.Single(stock.Splits);
    }

    [Fact]
    public void RecordedSplitWithAnotherRatio_IsRejected()
    {
        var stock = StoredStock();

        var ex = Assert.Throws<InvalidOperationException>(() => stock.UpdateFromDomainEntity(Incoming([], [(5, 3), (11, 2)])));

        Assert.Equal("The split of Stock Test on 2025-01-05 is already recorded with ratio 2, but the incoming ratio is 3.", ex.Message);
        Assert.Equal([10, 20, 30], StoredAverages(stock));
    }

    [Fact]
    public void RecordedSplitWithinTheRatioTolerance_IsTheSameSplit()
    {
        var stock = StoredStock();

        Assert.Equal(SecurityUpdateKind.NoChange, stock.UpdateFromDomainEntity(Incoming([], [(5, 2 * (1 + 1e-10))])));
    }

    [Fact]
    public void UnrecordedSplitAtOrBeforeTheMarker_IsRejected()
    {
        var stock = StoredStock();

        var ex = Assert.Throws<InvalidOperationException>(() => stock.UpdateFromDomainEntity(Incoming([], [(10, 2)])));

        Assert.Equal("Incoming split of Stock Test on 2025-01-10 is not recorded but is not after 2025-01-10; it can not be applied reliably.", ex.Message);
        Assert.Equal([10, 20, 30], StoredAverages(stock));
    }
}
