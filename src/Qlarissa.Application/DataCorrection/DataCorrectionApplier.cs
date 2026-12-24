using FluentResults;
using Qlarissa.Domain.Securities;
using Qlarissa.Domain.Securities.Base;
using Qlarissa.Domain.Securities.DataCorrection;
using Qlarissa.Domain.Securities.MarketData;

namespace Qlarissa.Application.DataCorrection;

/// <summary>
/// Applies an approved revision to the stored market data of the request's security. The repository calls
/// <see cref="Apply"/> inside the approval transaction, on rows it holds an update lock on, and stores the request's
/// decision in the same transaction, so a correction is applied exactly once or not at all.
/// </summary>
/// <remarks>
/// Data points are identified by security, kind and date. Entered values are on the current split-adjusted basis (the same
/// as the charts) and are stored as they are. Stored prices and payouts are split-adjusted: every row before a split's date
/// is divided by the split ratio, as the incremental update does when it records a new split. A split correction therefore
/// rescales the rows before the affected dates (see <see cref="RescaleHistoryForSplitChange"/>).
/// The revision is only applied if the stored data still is what the revision was made against (its base data, see
/// <see cref="CorrectionRevision{TData}.BaseData"/>); otherwise the reviewer has to add a revision based on the current values.
/// </remarks>
public static class DataCorrectionApplier
{
    /// <summary>
    /// Checks that the revision can be applied to the stored data and applies it in place. On failure, the stored data may
    /// be partly changed; the caller must discard it (the repository rolls the transaction back).
    /// </summary>
    public static Result Apply(SecurityDataCorrectionRequest request, int revisionNumber, StoredMarketData stored)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(stored);
        if (request.FindRevision(revisionNumber) is not CorrectionRevision revision)
            return Result.Fail(new ValidationError($"Revision {revisionNumber} does not exist."));

        var applicableResult = CheckApplicable(request, revision, stored.Security);
        if (applicableResult.IsFailed)
            return applicableResult;

        switch (request)
        {
            case DailyPriceCorrectionRequest priceRequest:
                ApplyToDataPoints(priceRequest, (CorrectionRevision<DailyPrice>)revision, stored.Prices, CopyPriceValues);
                break;
            case DividendPayoutCorrectionRequest payoutRequest:
                ApplyToDataPoints(payoutRequest, (CorrectionRevision<DividendPayout>)revision, stored.Payouts!, CopyPayoutValues);
                break;
            case SplitCorrectionRequest splitRequest:
                var splitRevision = (CorrectionRevision<Split>)revision;
                var currentSplit = splitRequest.Original is null ? null : FindAt(stored.Splits!, splitRequest.DataPointDate);
                RescaleHistoryForSplitChange(stored, currentSplit, splitRevision.ProposedData);
                ApplyToDataPoints(splitRequest, splitRevision, stored.Splits!, CopySplitValues);
                break;
            default:
                throw new NotSupportedException($"Correction requests of type {request.GetType().Name} cannot be applied.");
        }

        var historyErrors = SecurityHistoryValidator.GetErrors(stored.Security);
        if (historyErrors.Count > 0)
            return Result.Fail(historyErrors.Select(error => new ValidationError($"The corrected history would be invalid: {error}")));
        return Result.Ok();
    }

    /// <summary>
    /// Whether the revision can be applied to the security's stored data as it is now, without changing anything. Fails
    /// with a <see cref="ConflictError"/> when the stored data changed since the revision was made (the stored data point
    /// differs from the revision's base or no longer exists, a data point to add or a moved date's target is stored by now),
    /// and with a <see cref="ValidationError"/> when the revision cannot be applied at all.
    /// </summary>
    public static Result CheckApplicable(SecurityDataCorrectionRequest request, CorrectionRevision revision, PubliclyTradedSecurityBase security)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(revision);
        ArgumentNullException.ThrowIfNull(security);

        switch (request)
        {
            case DailyPriceCorrectionRequest priceRequest:
                return CheckStoredState(priceRequest, (CorrectionRevision<DailyPrice>)revision, security.PriceHistory, security.PriceHistoryLastDataPointDate, "daily price");

            case DividendPayoutCorrectionRequest payoutRequest:
                if (GetPayouts(security) is not IReadOnlyList<DividendPayout> payouts)
                    return Result.Fail(new ValidationError("This security has no dividend payouts."));
                return CheckStoredState(payoutRequest, (CorrectionRevision<DividendPayout>)revision, payouts, security.PriceHistoryLastDataPointDate, "dividend payout");

            case SplitCorrectionRequest splitRequest:
                if (GetSplits(security) is not IEnumerable<Split> splits)
                    return Result.Fail(new ValidationError("This security has no splits."));
                return CheckStoredState(splitRequest, (CorrectionRevision<Split>)revision, splits.ToList(), security.PriceHistoryLastDataPointDate, "split");

            default:
                throw new NotSupportedException($"Correction requests of type {request.GetType().Name} cannot be applied.");
        }
    }

    /// <summary>
    /// Corrections must not affect days after the security's last stored day (its last persisted daily price): the automatic
    /// updates fetch only those days, so a correction never overlaps incoming data. This holds for every kind and operation,
    /// for the reported data point's date as well as for every proposed date. Returns the error, or null if the date is fine.
    /// </summary>
    public static ValidationError? CheckDateNotAfterLastStoredDay(DateOnly date, DateOnly lastStoredDay) =>
        date > lastStoredDay
            ? new ValidationError(
                $"{date:yyyy-MM-dd} is after the security's last stored day ({lastStoredDay:yyyy-MM-dd}). " +
                "Corrections cannot affect days that the automatic updates have not stored yet.")
            : null;

    /// <summary>
    /// <see cref="CheckDateNotAfterLastStoredDay"/> for a request's reported data point (if it is stored, i.e. not a missing
    /// one) and for the proposed data point (if any).
    /// </summary>
    public static Result CheckDatesNotAfterLastStoredDay<TData>(DateOnly? reportedDate, TData? proposedData, DateOnly lastStoredDay)
        where TData : class
    {
        if (reportedDate is DateOnly reported && CheckDateNotAfterLastStoredDay(reported, lastStoredDay) is ValidationError reportedError)
            return Result.Fail(reportedError);
        if (proposedData is not null
            && CheckDateNotAfterLastStoredDay(DataCorrectionRules.GetDataPointDate(proposedData), lastStoredDay) is ValidationError proposedError)
            return Result.Fail(proposedError);
        return Result.Ok();
    }

    private static Result CheckStoredState<TData>(
        SecurityDataCorrectionRequest<TData> request,
        CorrectionRevision<TData> revision,
        IReadOnlyList<TData> stored,
        DateOnly lastStoredDay,
        string kindName)
        where TData : class
    {
        DateOnly? reportedDate = request.Original is null ? null : request.DataPointDate;
        var datesResult = CheckDatesNotAfterLastStoredDay(reportedDate, revision.ProposedData, lastStoredDay);
        if (datesResult.IsFailed)
            return datesResult;

        if (request.Original is null)
        {
            // A missing data point: the revision is an addition, which needs a free date.
            var addedDate = DataCorrectionRules.GetDataPointDate(revision.ProposedData!);
            return FindAt(stored, addedDate) is null
                ? Result.Ok()
                : Result.Fail(new ConflictError(
                    $"A {kindName} is stored for {addedDate:yyyy-MM-dd} by now, so it cannot be added. Reject the request, or report the stored {kindName} as a correction."));
        }

        if (FindAt(stored, request.DataPointDate) is not TData current)
            return Result.Fail(new ConflictError(
                $"The {kindName} of {request.DataPointDate:yyyy-MM-dd} is no longer stored, so revision {revision.Number} cannot be applied. Reject the request instead."));

        if (!DataCorrectionRules.HasSameValues(current, request.BaseOf(revision)!))
            return Result.Fail(new ConflictError(
                $"The stored {kindName} of {request.DataPointDate:yyyy-MM-dd} changed after revision {revision.Number} was made " +
                "(for example because a split rescaled it). Add a revision based on the current values, then approve that one."));

        if (revision.ProposedData is TData proposed)
        {
            var targetDate = DataCorrectionRules.GetDataPointDate(proposed);
            if (targetDate != request.DataPointDate && FindAt(stored, targetDate) is not null)
                return Result.Fail(new ConflictError(
                    $"A {kindName} is already stored for {targetDate:yyyy-MM-dd}, so the {kindName} of {request.DataPointDate:yyyy-MM-dd} cannot be moved there."));
        }

        return Result.Ok();
    }

    /// <summary>
    /// Adds, updates (possibly moving its date) or deletes the data point. The stored row keeps its identity on an update,
    /// so a moved date simply changes the row's date.
    /// </summary>
    private static void ApplyToDataPoints<TData>(
        SecurityDataCorrectionRequest<TData> request,
        CorrectionRevision<TData> revision,
        List<TData> stored,
        Action<TData, TData> copyValues)
        where TData : class
    {
        switch (revision.Operation)
        {
            case CorrectionOperation.Add:
                stored.Add(DataCorrectionRules.CopyOf(revision.ProposedData!));
                break;
            case CorrectionOperation.Update:
                copyValues(revision.ProposedData!, FindAt(stored, request.DataPointDate)!);
                break;
            case CorrectionOperation.Delete:
                stored.Remove(FindAt(stored, request.DataPointDate)!);
                break;
            default:
                throw new NotSupportedException($"The operation {revision.Operation} is unknown.");
        }
    }

    /// <summary>
    /// Keeps the stored prices and payouts split-adjusted when a split is added, removed or changed: the removed or old split
    /// is undone (rows before its date are multiplied by its ratio) and the new split is applied (rows before its date are
    /// divided by its ratio). Only rows whose factor changes are touched, so for a moved date only the rows between the old and
    /// the new date change, plus all earlier rows if the ratio changed as well.
    /// </summary>
    private static void RescaleHistoryForSplitChange(StoredMarketData stored, Split? undoneSplit, Split? appliedSplit)
    {
        (double Undo, double Apply) FactorsAt(DateOnly date) =>
        (
            undoneSplit is Split undone && date < undone.Date ? undone.SplitRatio : 1,
            appliedSplit is Split applied && date < applied.Date ? applied.SplitRatio : 1
        );

        foreach (var price in stored.Prices)
        {
            var (undo, apply) = FactorsAt(price.Date);
            if (undo == apply)
                continue;
            price.Open = price.Open * undo / apply;
            price.High = price.High * undo / apply;
            price.Low = price.Low * undo / apply;
            price.Close = price.Close * undo / apply;
            price.Average = price.Average * undo / apply;
        }

        foreach (var payout in stored.Payouts ?? [])
        {
            var (undo, apply) = FactorsAt(payout.PayoutDate);
            if (undo != apply)
                payout.PayoutAmount = payout.PayoutAmount * undo / apply;
        }
    }

    private static TData? FindAt<TData>(IReadOnlyList<TData> stored, DateOnly date) where TData : class =>
        stored.FirstOrDefault(dataPoint => DataCorrectionRules.GetDataPointDate(dataPoint) == date);

    private static void CopyPriceValues(DailyPrice source, DailyPrice target)
    {
        target.Date = source.Date;
        target.Open = source.Open;
        target.High = source.High;
        target.Low = source.Low;
        target.Close = source.Close;
        target.Average = source.Average;
    }

    private static void CopyPayoutValues(DividendPayout source, DividendPayout target)
    {
        target.PayoutDate = source.PayoutDate;
        target.PayoutAmount = source.PayoutAmount;
    }

    private static void CopySplitValues(Split source, Split target)
    {
        target.Date = source.Date;
        target.SplitRatio = source.SplitRatio;
    }

    private static IReadOnlyList<DividendPayout>? GetPayouts(PubliclyTradedSecurityBase security) => security switch
    {
        Stock stock => stock.DividendPayouts,
        ETF etf => etf.DistributionEvents,
        _ => null,
    };

    private static IEnumerable<Split>? GetSplits(PubliclyTradedSecurityBase security) => security switch
    {
        Stock stock => stock.Splits,
        ETF etf => etf.Splits,
        _ => null,
    };
}
