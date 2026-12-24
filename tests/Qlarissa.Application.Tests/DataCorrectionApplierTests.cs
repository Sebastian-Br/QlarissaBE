using FluentResults;
using Qlarissa.Application.DataCorrection;
using Qlarissa.Domain.Securities;
using Qlarissa.Domain.Securities.DataCorrection;
using Qlarissa.Domain.Securities.MarketData;

namespace Qlarissa.Application.Tests;

public class DataCorrectionApplierTests
{
    private static readonly DateOnly Day1 = new(2026, 1, 5);
    private static readonly DateOnly Day2 = new(2026, 1, 6);
    private static readonly DateOnly Day3 = new(2026, 1, 7);
    private static readonly DateOnly LastStoredDay = Day3;
    private static readonly DateTime Now = new(2026, 2, 1, 8, 0, 0, DateTimeKind.Utc);

    private static DailyPrice Price(DateOnly date, double value) =>
        new() { Date = date, Open = value, High = value, Low = value, Close = value, Average = value };

    /// <summary>Three stored days at 100, a payout of 2 on the first day and optionally a split.</summary>
    private static StoredMarketData StoredStock(Split? split = null) => new(new Stock
    {
        Id = 1,
        PriceHistoryLastDataPointDate = LastStoredDay,
        PriceHistory = [Price(Day1, 100), Price(Day2, 100), Price(Day3, 100)],
        DividendPayouts = [new DividendPayout { PayoutDate = Day1, PayoutAmount = 2 }],
        Splits = split is null ? [] : [split],
    });

    private static TRequest Open<TRequest, TData>(TRequest request, TData? original, CorrectionOperation operation, TData? proposed)
        where TRequest : SecurityDataCorrectionRequest<TData>
        where TData : class
    {
        Assert.True(DataCorrectionRules.Open(request, "requester", original, operation, proposed, "explanation", Now).IsSuccess);
        return request;
    }

    private static double[] Averages(StoredMarketData stored) => stored.Prices.OrderBy(price => price.Date).Select(price => price.Average).ToArray();

    [Fact]
    public void AddSplit_DividesPricesAndPayoutsBeforeItsDate_AndRecordsIt()
    {
        var stored = StoredStock();
        var request = Open(new SplitCorrectionRequest(), null, CorrectionOperation.Add, new Split { Date = Day3, SplitRatio = 2 });

        var result = DataCorrectionApplier.Apply(request, 1, stored);

        Assert.True(result.IsSuccess);
        Assert.Equal([50, 50, 100], Averages(stored));
        Assert.Equal(50, stored.Prices[0].Open);
        Assert.Equal(1, Assert.Single(stored.Payouts!).PayoutAmount);
        Assert.Equal((Day3, 2.0), (Assert.Single(stored.Splits!).Date, stored.Splits![0].SplitRatio));
    }

    [Fact]
    public void DeleteSplit_MultipliesTheEarlierRowsBack_AndRemovesIt()
    {
        var stored = StoredStock(new Split { Date = Day3, SplitRatio = 2 });
        var request = Open(new SplitCorrectionRequest(), new Split { Date = Day3, SplitRatio = 2 }, CorrectionOperation.Delete, null);

        Assert.True(DataCorrectionApplier.Apply(request, 1, stored).IsSuccess);

        Assert.Equal([200, 200, 100], Averages(stored));
        Assert.Equal(4, stored.Payouts![0].PayoutAmount);
        Assert.Empty(stored.Splits!);
    }

    [Fact]
    public void ChangedSplitRatio_RescalesTheEarlierRowsByNewOverOld()
    {
        var stored = StoredStock(new Split { Date = Day3, SplitRatio = 2 });
        var request = Open(new SplitCorrectionRequest(), new Split { Date = Day3, SplitRatio = 2 }, CorrectionOperation.Update, new Split { Date = Day3, SplitRatio = 4 });

        Assert.True(DataCorrectionApplier.Apply(request, 1, stored).IsSuccess);

        Assert.Equal([50, 50, 100], Averages(stored));
        Assert.Equal(4, Assert.Single(stored.Splits!).SplitRatio);
    }

    [Fact]
    public void MovedSplitDate_OnlyChangesTheRowsBetweenTheOldAndTheNewDate()
    {
        var stored = StoredStock(new Split { Date = Day3, SplitRatio = 2 });
        var request = Open(new SplitCorrectionRequest(), new Split { Date = Day3, SplitRatio = 2 }, CorrectionOperation.Update, new Split { Date = Day2, SplitRatio = 2 });

        Assert.True(DataCorrectionApplier.Apply(request, 1, stored).IsSuccess);

        // Day 1 stays divided by 2 (before both dates); day 2 is no longer before the split, so it is multiplied back.
        Assert.Equal([100, 200, 100], Averages(stored));
        Assert.Equal(2, stored.Payouts![0].PayoutAmount);
        Assert.Equal(Day2, Assert.Single(stored.Splits!).Date);
    }

    [Fact]
    public void UpdatedDailyPrice_KeepsTheStoredObject_AndCanMoveItsDate()
    {
        var stored = new StoredMarketData(new Stock
        {
            Id = 1,
            PriceHistoryLastDataPointDate = LastStoredDay,
            PriceHistory = [Price(Day1, 100), Price(Day3, 100)],
        });
        var storedObject = stored.Prices[0];
        var request = Open(new DailyPriceCorrectionRequest(), Price(Day1, 100), CorrectionOperation.Update, Price(Day2, 101));

        Assert.True(DataCorrectionApplier.Apply(request, 1, stored).IsSuccess);

        Assert.Same(storedObject, stored.Prices[0]);
        Assert.Equal((Day2, 101.0), (storedObject.Date, storedObject.Average));
    }

    [Fact]
    public void AddedAndDeletedDailyPrices_ChangeTheStoredList()
    {
        var stored = new StoredMarketData(new Stock { Id = 1, PriceHistoryLastDataPointDate = LastStoredDay, PriceHistory = [Price(Day1, 100), Price(Day3, 100)] });
        var add = Open(new DailyPriceCorrectionRequest(), null, CorrectionOperation.Add, Price(Day2, 100));
        var delete = Open(new DailyPriceCorrectionRequest(), Price(Day3, 100), CorrectionOperation.Delete, null);

        Assert.True(DataCorrectionApplier.Apply(add, 1, stored).IsSuccess);
        Assert.True(DataCorrectionApplier.Apply(delete, 1, stored).IsSuccess);

        Assert.Equal([Day1, Day2], stored.Prices.Select(price => price.Date).Order());
    }

    [Fact]
    public void MovingOntoAStoredDate_IsConflict_AndChangesNothing()
    {
        var stored = StoredStock();
        var request = Open(new DailyPriceCorrectionRequest(), Price(Day1, 100), CorrectionOperation.Update, Price(Day2, 90));

        var result = DataCorrectionApplier.Apply(request, 1, stored);

        Assert.True(result.HasError<ConflictError>());
        Assert.Equal([100, 100, 100], Averages(stored));
    }

    [Fact]
    public void StoredDataChangedSinceTheRevision_IsConflict_AndChangesNothing()
    {
        var stored = StoredStock();
        stored.Payouts![0].PayoutAmount = 1; // e.g. a split rescaled it after the request was opened
        var request = Open(new DividendPayoutCorrectionRequest(), new DividendPayout { PayoutDate = Day1, PayoutAmount = 2 },
            CorrectionOperation.Update, new DividendPayout { PayoutDate = Day1, PayoutAmount = 2.5 });

        var result = DataCorrectionApplier.Apply(request, 1, stored);

        Assert.True(result.HasError<ConflictError>());
        Assert.Contains("changed after revision 1", result.Errors[0].Message);
        Assert.Equal(1, stored.Payouts[0].PayoutAmount);
    }

    [Fact]
    public void RevisionBasedOnTheCurrentStoredData_MakesAStaleRequestApplicable()
    {
        var stored = StoredStock();
        stored.Payouts![0].PayoutAmount = 1;
        var request = Open(new DividendPayoutCorrectionRequest(), new DividendPayout { PayoutDate = Day1, PayoutAmount = 2 },
            CorrectionOperation.Update, new DividendPayout { PayoutDate = Day1, PayoutAmount = 2.5 });
        var revisionResult = DataCorrectionRules.AddRevision(request, "reviewer", isReviewer: true, CorrectionOperation.Update,
            new DividendPayout { PayoutDate = Day1, PayoutAmount = 1.25 }, currentStoredData: stored.Payouts[0], Now.AddHours(1));
        Assert.True(revisionResult.IsSuccess);

        Assert.True(DataCorrectionApplier.Apply(request, 1, stored).IsFailed);
        Assert.True(DataCorrectionApplier.Apply(request, 2, stored).IsSuccess);
        Assert.Equal(1.25, stored.Payouts[0].PayoutAmount);
    }

    [Fact]
    public void DatesAfterTheLastStoredDay_AreRejectedForEveryKind()
    {
        var after = LastStoredDay.AddDays(1);
        var stored = StoredStock(new Split { Date = after, SplitRatio = 2 });
        var addPrice = Open(new DailyPriceCorrectionRequest(), null, CorrectionOperation.Add, Price(after, 100));
        var movePayout = Open(new DividendPayoutCorrectionRequest(), new DividendPayout { PayoutDate = Day1, PayoutAmount = 2 },
            CorrectionOperation.Update, new DividendPayout { PayoutDate = after, PayoutAmount = 2 });
        var deleteLaterSplit = Open(new SplitCorrectionRequest(), new Split { Date = after, SplitRatio = 2 }, CorrectionOperation.Delete, null);

        foreach (var result in new[] { DataCorrectionApplier.Apply(addPrice, 1, stored), DataCorrectionApplier.Apply(movePayout, 1, stored), DataCorrectionApplier.Apply(deleteLaterSplit, 1, stored) })
        {
            Assert.True(result.HasError<ValidationError>());
            Assert.Contains("last stored day", result.Errors[0].Message);
        }
        Assert.Equal([100, 100, 100], Averages(stored));
        Assert.Single(stored.Splits!);
    }
}
