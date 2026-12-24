using FluentResults;
using Qlarissa.Domain.Securities.DataCorrection;
using Qlarissa.Domain.Securities.MarketData;

namespace Qlarissa.Application.DataCorrection;

/// <summary>
/// The business rules for opening and changing security data correction requests. The domain request types only hold
/// data, so every change to a request should go through this class. It checks who may make a change and whether the
/// request is still pending, applies the change, and records the activity.
/// </summary>
/// <remarks>
/// Rule violations are returned as failed results with a <see cref="ForbiddenError"/>, <see cref="ConflictError"/>, or
/// <see cref="ValidationError"/>; a failed operation leaves the request unchanged.
/// The original data point and each revision's proposed data are stored as copies, so later changes to the live market
/// data or to the caller's objects do not alter a request's history.
/// Approving a request records the decision; DataCorrectionApplier applies the approved revision to the stored market data,
/// and the repository stores both in one transaction.
/// The maximum message length is configuration and is checked by the caller.
/// </remarks>
public static class DataCorrectionRules
{
    /// <summary>
    /// Fills a newly created request with the requester's initial proposal (revision 1) and explanation (the first message).
    /// The caller sets <see cref="SecurityDataCorrectionRequest.SecurityId"/>.
    /// </summary>
    /// <param name="original">The stored data point the requester considers incorrect, or null if the requester reports a missing data point.</param>
    /// <param name="proposedData">The proposed data point; must be null for a Delete operation.</param>
    public static Result Open<TData>(
        SecurityDataCorrectionRequest<TData> newRequest,
        string requesterUserId,
        TData? original,
        CorrectionOperation operation,
        TData? proposedData,
        string explanation,
        DateTime now)
        where TData : class
    {
        ArgumentNullException.ThrowIfNull(newRequest);
        if (newRequest.Revisions.Count > 0 || newRequest.Messages.Count > 0)
            throw new ArgumentException("The request has already been opened.", nameof(newRequest));

        var proposalResult = CheckProposal(original, operation, proposedData, now);
        var explanationResult = TrimAndRequireText(explanation);
        var combinedResult = Result.Merge(proposalResult, explanationResult.ToResult());
        if (combinedResult.IsFailed)
            return combinedResult;

        newRequest.RequestedByUserId = requesterUserId;
        newRequest.DataPointDate = GetDataPointDate((original ?? proposedData)!);
        newRequest.OpenedAt = now;
        newRequest.Status = CorrectionStatus.Pending;
        newRequest.Original = original is null ? null : CopyOf(original);
        AppendRevision(newRequest, requesterUserId, operation, proposedData, original, now);
        AppendMessage(newRequest, requesterUserId, explanationResult.Value, now);
        RecordActivity(newRequest, requesterUserId, now);
        return Result.Ok();
    }

    /// <summary>
    /// Appends a message to the trail. Any user may post messages while the request is pending. Store the result with
    /// IDataCorrectionRepository.AddMessageAsync, which does not conflict with concurrent changes.
    /// </summary>
    public static Result<CorrectionMessage> AddMessage(SecurityDataCorrectionRequest request, string userId, string text, DateTime now)
    {
        if (CheckIsPending(request) is Error closedError)
            return Result.Fail(closedError);

        var textResult = TrimAndRequireText(text);
        if (textResult.IsFailed)
            return textResult.ToResult<CorrectionMessage>();

        var message = AppendMessage(request, userId, textResult.Value, now);
        RecordActivity(request, userId, now);
        return message;
    }

    /// <summary>
    /// Appends a new revision of the suggested fix. Only the requester or a reviewer may do this while the request is pending.
    /// This overload assumes that the stored data point still equals the request's original; use the overload with
    /// currentStoredData when the stored data may have changed since the request was opened.
    /// </summary>
    /// <param name="proposedData">The proposed data point; must be null for a Delete operation.</param>
    public static Result<CorrectionRevision<TData>> AddRevision<TData>(
        SecurityDataCorrectionRequest<TData> request,
        string userId,
        bool isReviewer,
        CorrectionOperation operation,
        TData? proposedData,
        DateTime now)
        where TData : class =>
        AddRevision(request, userId, isReviewer, operation, proposedData, request.Original, now);

    /// <summary>
    /// Appends a new revision of the suggested fix. Only the requester or a reviewer may do this while the request is pending.
    /// The revision is made against the currently stored data point (its base): for a correction of an existing data point,
    /// the proposal must differ from it, and the revision can only be approved while the stored data point still equals it.
    /// This is how a request whose stored data changed after it was opened (for example rescaled by a new split) becomes
    /// approvable again: someone revises it against the current values.
    /// </summary>
    /// <param name="proposedData">The proposed data point; must be null for a Delete operation.</param>
    /// <param name="currentStoredData">
    /// The data point currently stored at the request's data point date; null if there is none. Ignored for requests about a
    /// missing data point.
    /// </param>
    public static Result<CorrectionRevision<TData>> AddRevision<TData>(
        SecurityDataCorrectionRequest<TData> request,
        string userId,
        bool isReviewer,
        CorrectionOperation operation,
        TData? proposedData,
        TData? currentStoredData,
        DateTime now)
        where TData : class
    {
        if (CheckCanRevise(request, userId, isReviewer) is Error permissionError)
            return Result.Fail(permissionError);

        var isCorrectionOfStoredData = request.Original is not null;
        if (isCorrectionOfStoredData && currentStoredData is null)
            return Result.Fail(new ConflictError(
                $"The disputed data point of {request.DataPointDate:yyyy-MM-dd} is no longer stored, so the request cannot be revised. Reject it instead."));

        var baseData = isCorrectionOfStoredData ? currentStoredData : null;
        var proposalResult = CheckProposal(baseData, operation, proposedData, now);
        if (proposalResult.IsFailed)
            return proposalResult.ToResult<CorrectionRevision<TData>>();

        var revision = AppendRevision(request, userId, operation, proposedData, baseData, now);
        RecordActivity(request, userId, now);
        return revision;
    }

    /// <summary>Closes the request as withdrawn. Only the requester may withdraw, optionally explaining why.</summary>
    public static Result Withdraw(SecurityDataCorrectionRequest request, string userId, string? message, DateTime now)
    {
        if (CheckCanWithdraw(request, userId) is Error permissionError)
            return Result.Fail(permissionError);

        if (TrimOptionalText(message) is string closingMessage)
            AppendMessage(request, userId, closingMessage, now);
        Close(request, CorrectionStatus.Withdrawn, userId, now);
        return Result.Ok();
    }

    /// <summary>Flags a revision as the most likely fix, replacing any previously flagged revision. Only reviewers may do this.</summary>
    public static Result SetFixCandidate(SecurityDataCorrectionRequest request, string userId, bool isReviewer, int revisionNumber, DateTime now)
    {
        if (CheckCanReview(request, isReviewer) is Error permissionError)
            return Result.Fail(permissionError);
        if (request.FindRevision(revisionNumber) is null)
            return Result.Fail(new ValidationError($"Revision {revisionNumber} does not exist."));
        if (request.FixCandidateRevisionNumber == revisionNumber)
            return Result.Ok();

        request.FixCandidateRevisionNumber = revisionNumber;
        RecordActivity(request, userId, now);
        return Result.Ok();
    }

    /// <summary>Removes the fix candidate flag, if any revision is flagged. Only reviewers may do this.</summary>
    public static Result ClearFixCandidate(SecurityDataCorrectionRequest request, string userId, bool isReviewer, DateTime now)
    {
        if (CheckCanReview(request, isReviewer) is Error permissionError)
            return Result.Fail(permissionError);
        if (request.FixCandidateRevisionNumber is null)
            return Result.Ok();

        request.FixCandidateRevisionNumber = null;
        RecordActivity(request, userId, now);
        return Result.Ok();
    }

    /// <summary>
    /// Approves the request with the chosen revision. The outcome is <see cref="CorrectionStatus.Approved"/> when the requester
    /// authored that revision and <see cref="CorrectionStatus.ApprovedWithChanges"/> otherwise. Only reviewers may approve.
    /// </summary>
    public static Result Approve(
        SecurityDataCorrectionRequest request,
        string userId,
        bool isReviewer,
        int revisionNumber,
        string? message,
        DateTime now)
    {
        if (CheckCanReview(request, isReviewer) is Error permissionError)
            return Result.Fail(permissionError);
        if (request.FindRevision(revisionNumber) is not CorrectionRevision approvedRevision)
            return Result.Fail(new ValidationError($"Revision {revisionNumber} does not exist."));

        if (TrimOptionalText(message) is string closingMessage)
            AppendMessage(request, userId, closingMessage, now);
        request.ApprovedRevisionNumber = approvedRevision.Number;
        Close(request, GetApprovalOutcome(approvedRevision), userId, now);
        return Result.Ok();
    }

    /// <summary>Tells which status approving the given revision would result in, so the outcome can be shown before approving.</summary>
    public static CorrectionStatus GetApprovalOutcome(CorrectionRevision revision) =>
        revision.IsByRequester ? CorrectionStatus.Approved : CorrectionStatus.ApprovedWithChanges;

    /// <summary>Rejects the request. Only reviewers may reject, and they must give a reason, which is appended to the trail.</summary>
    public static Result Reject(SecurityDataCorrectionRequest request, string userId, bool isReviewer, string reason, DateTime now)
    {
        if (CheckCanReview(request, isReviewer) is Error permissionError)
            return Result.Fail(permissionError);

        var reasonResult = TrimAndRequireText(reason);
        if (reasonResult.IsFailed)
            return reasonResult.ToResult();

        AppendMessage(request, userId, reasonResult.Value, now);
        Close(request, CorrectionStatus.Rejected, userId, now);
        return Result.Ok();
    }

    /// <summary>
    /// Adds the user's upvote. Upvoting again has no effect. Requesters cannot upvote their own request.
    /// Upvotes do not count as activity, so they do not mark the request as updated for the requester.
    /// </summary>
    public static Result AddUpvote(SecurityDataCorrectionRequest request, string userId, DateTime now)
    {
        if (CheckCanUpvote(request, userId) is Error permissionError)
            return Result.Fail(permissionError);
        if (request.HasUpvoted(userId))
            return Result.Ok();

        request.Upvotes.Add(new CorrectionUpvote { UserId = userId, CreatedAt = now });
        return Result.Ok();
    }

    /// <summary>Removes the user's upvote. Removing an upvote that does not exist has no effect. This does not count as activity either.</summary>
    public static Result RemoveUpvote(SecurityDataCorrectionRequest request, string userId)
    {
        if (CheckCanUpvote(request, userId) is Error permissionError)
            return Result.Fail(permissionError);

        request.Upvotes.RemoveAll(upvote => upvote.UserId == userId);
        return Result.Ok();
    }

    public static bool CanPostMessage(SecurityDataCorrectionRequest request) => CheckIsPending(request) is null;

    public static bool CanRevise(SecurityDataCorrectionRequest request, string userId, bool isReviewer) =>
        CheckCanRevise(request, userId, isReviewer) is null;

    public static bool CanWithdraw(SecurityDataCorrectionRequest request, string userId) => CheckCanWithdraw(request, userId) is null;

    /// <summary>Whether the user may flag a fix candidate, approve, or reject the request.</summary>
    public static bool CanReview(SecurityDataCorrectionRequest request, bool isReviewer) => CheckCanReview(request, isReviewer) is null;

    public static bool CanUpvote(SecurityDataCorrectionRequest request, string userId) => CheckCanUpvote(request, userId) is null;

    private static Error? CheckIsPending(SecurityDataCorrectionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request.IsPending ? null : new ConflictError($"The request is already closed ({request.Status}).");
    }

    private static Error? CheckCanRevise(SecurityDataCorrectionRequest request, string userId, bool isReviewer)
    {
        if (CheckIsPending(request) is Error closedError)
            return closedError;
        if (userId != request.RequestedByUserId && !isReviewer)
            return new ForbiddenError("Only the requester or a reviewer can change the suggested data.");
        return null;
    }

    private static Error? CheckCanWithdraw(SecurityDataCorrectionRequest request, string userId)
    {
        if (CheckIsPending(request) is Error closedError)
            return closedError;
        if (userId != request.RequestedByUserId)
            return new ForbiddenError("Only the requester can withdraw the request.");
        return null;
    }

    private static Error? CheckCanReview(SecurityDataCorrectionRequest request, bool isReviewer)
    {
        if (CheckIsPending(request) is Error closedError)
            return closedError;
        if (!isReviewer)
            return new ForbiddenError("Only reviewers can do this.");
        return null;
    }

    private static Error? CheckCanUpvote(SecurityDataCorrectionRequest request, string userId)
    {
        if (CheckIsPending(request) is Error closedError)
            return closedError;
        if (userId == request.RequestedByUserId)
            return new ForbiddenError("You cannot upvote your own request.");
        return null;
    }

    /// <summary>
    /// Checks that the operation fits the original data point (missing data can only be added, existing data can only be
    /// updated or deleted) and that the proposed data is valid and actually changes something. The proposed data may have
    /// another date than the original, for example to correct the date of a split.
    /// </summary>
    private static Result CheckProposal<TData>(TData? original, CorrectionOperation operation, TData? proposedData, DateTime now)
        where TData : class
    {
        if (!Enum.IsDefined(operation))
            return Result.Fail(new ValidationError($"The operation {operation} is unknown."));
        if (original is null && operation != CorrectionOperation.Add)
            return Result.Fail(new ValidationError("This data point does not exist yet, so it can only be added."));
        if (original is not null && operation == CorrectionOperation.Add)
            return Result.Fail(new ValidationError("This data point already exists, so it can only be updated or deleted."));

        if (operation == CorrectionOperation.Delete)
        {
            return proposedData is null
                ? Result.Ok()
                : Result.Fail(new ValidationError("A deletion must not propose any data."));
        }

        if (proposedData is null)
            return Result.Fail(new ValidationError("Please provide the proposed data."));

        var dataErrors = GetValidationErrors(proposedData, DateOnly.FromDateTime(now));
        if (dataErrors.Count > 0)
            return Result.Fail(dataErrors.Select(message => new ValidationError(message)));

        if (original is not null && HasSameValues(proposedData, original))
            return Result.Fail(new ValidationError("The proposed data is identical to the existing data."));

        return Result.Ok();
    }

    /// <summary>The date that identifies a daily price, dividend payout or split within its security.</summary>
    public static DateOnly GetDataPointDate(object data) => data switch
    {
        DailyPrice price => price.Date,
        DividendPayout payout => payout.PayoutDate,
        Split split => split.Date,
        _ => throw new NotSupportedException($"Correction requests for {data.GetType().Name} are not supported."),
    };

    private static List<string> GetValidationErrors(object data, DateOnly today)
    {
        var errors = new List<string>();
        switch (data)
        {
            case DailyPrice price:
                AddErrorIfDateIsInFuture(errors, price.Date, today);
                AddErrorIfNotPositive(errors, price.Open, "open price");
                AddErrorIfNotPositive(errors, price.High, "high price");
                AddErrorIfNotPositive(errors, price.Low, "low price");
                AddErrorIfNotPositive(errors, price.Close, "close price");
                AddErrorIfNotPositive(errors, price.Average, "average price");
                if (price.Low > price.High)
                    errors.Add($"The low price ({price.Low}) must not be greater than the high price ({price.High}).");
                AddErrorIfOutsideLowHighRange(errors, price.Open, "open price", price);
                AddErrorIfOutsideLowHighRange(errors, price.Close, "close price", price);
                AddErrorIfOutsideLowHighRange(errors, price.Average, "average price", price);
                break;

            case DividendPayout payout:
                AddErrorIfDateIsInFuture(errors, payout.PayoutDate, today);
                AddErrorIfNotPositive(errors, payout.PayoutAmount, "payout amount");
                break;

            case Split split:
                AddErrorIfDateIsInFuture(errors, split.Date, today);
                AddErrorIfNotPositive(errors, split.SplitRatio, "split ratio");
                if (split.SplitRatio == 1)
                    errors.Add("A split ratio of 1 does not change anything, so it is not a valid split.");
                break;

            default:
                throw new NotSupportedException($"Correction requests for {data.GetType().Name} are not supported.");
        }

        return errors;
    }

    private static void AddErrorIfDateIsInFuture(List<string> errors, DateOnly date, DateOnly today)
    {
        if (date > today)
            errors.Add($"The date {date:yyyy-MM-dd} is in the future.");
    }

    private static void AddErrorIfNotPositive(List<string> errors, double value, string valueName)
    {
        if (!double.IsFinite(value) || value <= 0)
            errors.Add($"The {valueName} is {value}, but it must be a finite number greater than 0.");
    }

    private static void AddErrorIfOutsideLowHighRange(List<string> errors, double value, string valueName, DailyPrice price)
    {
        if (value < price.Low || value > price.High)
            errors.Add($"The {valueName} ({value}) must lie between the low price ({price.Low}) and the high price ({price.High}).");
    }

    /// <summary>Compares the market data values and ignores the Id, which has no meaning in a snapshot.</summary>
    internal static bool HasSameValues(object proposedData, object originalData) => proposedData switch
    {
        DailyPrice proposed => originalData is DailyPrice original
            && proposed.Date == original.Date
            && proposed.Open == original.Open
            && proposed.High == original.High
            && proposed.Low == original.Low
            && proposed.Close == original.Close
            && proposed.Average == original.Average,
        DividendPayout proposed => originalData is DividendPayout original
            && proposed.PayoutDate == original.PayoutDate
            && proposed.PayoutAmount == original.PayoutAmount,
        Split proposed => originalData is Split original
            && proposed.Date == original.Date
            && proposed.SplitRatio == original.SplitRatio,
        _ => throw new NotSupportedException($"Correction requests for {proposedData.GetType().Name} are not supported.")
    };

    /// <summary>Copies the market data values so the request does not share an object with the caller. The Id is not copied.</summary>
    internal static TData CopyOf<TData>(TData data)
        where TData : class
    {
        object copy = data switch
        {
            DailyPrice price => new DailyPrice
            {
                Date = price.Date,
                Open = price.Open,
                High = price.High,
                Low = price.Low,
                Close = price.Close,
                Average = price.Average,
            },
            DividendPayout payout => new DividendPayout { PayoutDate = payout.PayoutDate, PayoutAmount = payout.PayoutAmount },
            Split split => new Split { Date = split.Date, SplitRatio = split.SplitRatio },
            _ => throw new NotSupportedException($"Correction requests for {data.GetType().Name} are not supported.")
        };
        return (TData)copy;
    }

    private static Result<string> TrimAndRequireText(string? text)
    {
        var trimmedText = text?.Trim() ?? string.Empty;
        if (trimmedText.Length == 0)
            return Result.Fail(new ValidationError("The message must not be empty."));
        return trimmedText;
    }

    /// <summary>Trims an optional message; returns null when the text is missing or only whitespace.</summary>
    private static string? TrimOptionalText(string? text) =>
        string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static CorrectionRevision<TData> AppendRevision<TData>(
        SecurityDataCorrectionRequest<TData> request,
        string authorUserId,
        CorrectionOperation operation,
        TData? proposedData,
        TData? baseData,
        DateTime now)
        where TData : class
    {
        var nextNumber = request.Revisions.Count == 0 ? 1 : request.Revisions.Max(revision => revision.Number) + 1;
        var revision = new CorrectionRevision<TData>
        {
            Number = nextNumber,
            AuthorUserId = authorUserId,
            IsByRequester = authorUserId == request.RequestedByUserId,
            CreatedAt = now,
            Operation = operation,
            ProposedData = proposedData is null ? null : CopyOf(proposedData),
            BaseData = baseData is null ? null : CopyOf(baseData),
        };
        request.Revisions.Add(revision);
        return revision;
    }

    private static CorrectionMessage AppendMessage(SecurityDataCorrectionRequest request, string authorUserId, string text, DateTime now)
    {
        var message = new CorrectionMessage { AuthorUserId = authorUserId, CreatedAt = now, Text = text };
        request.Messages.Add(message);
        return message;
    }

    private static void Close(SecurityDataCorrectionRequest request, CorrectionStatus outcome, string userId, DateTime now)
    {
        request.Status = outcome;
        request.ClosedAt = now;
        request.ClosedByUserId = userId;
        RecordActivity(request, userId, now);
    }

    private static void RecordActivity(SecurityDataCorrectionRequest request, string userId, DateTime now)
    {
        request.LastActivityAt = now;
        request.LastActivityByUserId = userId;
        if (userId != request.RequestedByUserId)
            request.LastActivityByOthersAt = now;
    }
}
