using FluentResults;
using Qlarissa.Application.DataCorrection;
using Qlarissa.Application.Interfaces;
using Qlarissa.Application.Models;
using Qlarissa.Application.Repositories;
using Qlarissa.Application.Settings;
using Qlarissa.Domain.Securities;
using Qlarissa.Domain.Securities.Base;
using Qlarissa.Domain.Securities.DataCorrection;
using Qlarissa.Domain.Securities.MarketData;

namespace Qlarissa.Application;

/// <summary>
/// Loads correction requests, applies <see cref="DataCorrectionRules"/> to them and stores the result. All times are the
/// server's UTC time when the operation arrives, so messages are ordered by arrival.
/// </summary>
public sealed class DataCorrectionManager(
    IDataCorrectionRepository repository,
    ISecurityRepository securityRepository,
    IUserRepository userRepository,
    DataCorrectionOptions options,
    TimeProvider? timeProvider = null) : IDataCorrectionManager
{
    private readonly IDataCorrectionRepository _repository = repository ?? throw new ArgumentNullException(nameof(repository));
    private readonly ISecurityRepository _securityRepository = securityRepository ?? throw new ArgumentNullException(nameof(securityRepository));
    private readonly IUserRepository _userRepository = userRepository ?? throw new ArgumentNullException(nameof(userRepository));
    private readonly DataCorrectionOptions _options = options ?? throw new ArgumentNullException(nameof(options));
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;

    private DateTime UtcNow => _time.GetUtcNow().UtcDateTime;

    public async Task<Result<SecurityDataCorrectionRequest>> CreateAsync<TData>(
        string userId,
        int securityId,
        DateOnly dataPointDate,
        CorrectionOperation operation,
        TData? proposedData,
        string explanation,
        CancellationToken cancellationToken)
        where TData : class
    {
        var lengthResult = CheckMessageLength(explanation);
        if (lengthResult.IsFailed)
            return lengthResult;
        if (operation == CorrectionOperation.Add && proposedData is not null && DataCorrectionRules.GetDataPointDate(proposedData) != dataPointDate)
            return Result.Fail(new ValidationError("The date of the proposed data point must match the date of the missing data point."));

        var security = await _securityRepository.GetSecurityFromCacheAsync(securityId, cancellationToken);
        if (security is null)
            return Result.Fail(new NotFoundError($"Security with ID '{securityId}' not found."));

        var originalResult = FindStoredDataPoint<TData>(security, dataPointDate);
        if (originalResult.IsFailed)
            return originalResult.ToResult<SecurityDataCorrectionRequest>();
        if (operation == CorrectionOperation.Add && originalResult.Value is not null)
            return Result.Fail(AlreadyStored<TData>(dataPointDate));

        var request = CreateEmptyRequest<TData>();
        request.SecurityId = securityId;
        // The rules copy the stored data point, so the request never shares an object with the cached security.
        var openResult = DataCorrectionRules.Open(request, userId, originalResult.Value, operation, proposedData, explanation, UtcNow);
        if (openResult.IsFailed)
            return openResult;

        var saveResult = await _repository.SaveAsync(request, cancellationToken);
        if (saveResult.IsFailed)
            return saveResult;
        return request;
    }

    public Task<IReadOnlyList<DataCorrectionRequestSummary>> GetSummariesAsync(string userId, CancellationToken cancellationToken) =>
        _repository.GetSummariesAsync(userId, cancellationToken);

    public async Task<Result<DataCorrectionRequestDetails>> GetDetailsAsync(int requestId, string userId, bool isReviewer, CancellationToken cancellationToken)
    {
        var loadResult = await LoadAsync(requestId, cancellationToken);
        if (loadResult.IsFailed)
            return loadResult.ToResult<DataCorrectionRequestDetails>();
        var request = loadResult.Value;

        var security = await _securityRepository.GetSecurityBasicAsync(request.SecurityId, cancellationToken);
        var displayNames = await _userRepository.GetDisplayNamesAsync(GetParticipantUserIds(request), cancellationToken);
        var canRevise = DataCorrectionRules.CanRevise(request, userId, isReviewer);

        // Revisions of a request for a missing data point must not move it onto a date that already has one; the client
        // needs the stored dates to say so before submitting.
        IReadOnlyList<DateOnly>? storedDates = null;
        var isAddition = request.RevisionsOfAnyKind.Any(revision => revision.Operation == CorrectionOperation.Add);
        if (canRevise && isAddition
            && await _securityRepository.GetSecurityFromCacheAsync(request.SecurityId, cancellationToken) is PubliclyTradedSecurityBase fullSecurity)
            storedDates = GetStoredDates(request, fullSecurity);

        return new DataCorrectionRequestDetails
        {
            Request = request,
            SecurityName = security?.Name ?? string.Empty,
            SecuritySymbol = security?.Symbol ?? string.Empty,
            UserDisplayNames = displayNames,
            HasUpvoted = request.HasUpvoted(userId),
            StoredDataPointDates = storedDates,
            Permissions = new DataCorrectionPermissions
            {
                CanPostMessage = DataCorrectionRules.CanPostMessage(request),
                CanRevise = canRevise,
                CanWithdraw = DataCorrectionRules.CanWithdraw(request, userId),
                CanReview = DataCorrectionRules.CanReview(request, isReviewer),
                CanUpvote = DataCorrectionRules.CanUpvote(request, userId),
            },
        };
    }

    public async Task<Result<CorrectionMessage>> AddMessageAsync(int requestId, string userId, string text, CancellationToken cancellationToken)
    {
        var lengthResult = CheckMessageLength(text);
        if (lengthResult.IsFailed)
            return lengthResult;

        var loadResult = await LoadAsync(requestId, cancellationToken);
        if (loadResult.IsFailed)
            return loadResult.ToResult<CorrectionMessage>();
        var request = loadResult.Value;

        var messageResult = DataCorrectionRules.AddMessage(request, userId, text, UtcNow);
        if (messageResult.IsFailed)
            return messageResult;

        // Stored without the concurrency check, so messages never conflict with other changes.
        var saveResult = await _repository.AddMessageAsync(request, messageResult.Value, cancellationToken);
        if (saveResult.IsFailed)
            return saveResult;
        return messageResult.Value;
    }

    public async Task<Result<CorrectionRevision<TData>>> AddRevisionAsync<TData>(
        int requestId,
        string userId,
        bool isReviewer,
        CorrectionOperation operation,
        TData? proposedData,
        CancellationToken cancellationToken)
        where TData : class
    {
        var loadResult = await LoadAsync(requestId, cancellationToken);
        if (loadResult.IsFailed)
            return loadResult.ToResult<CorrectionRevision<TData>>();
        if (loadResult.Value is not SecurityDataCorrectionRequest<TData> request)
            return Result.Fail(new ValidationError($"This request is about {loadResult.Value.Kind} data, so it cannot get a {typeof(TData).Name} revision."));

        var revisionResult = DataCorrectionRules.AddRevision(request, userId, isReviewer, operation, proposedData, UtcNow);
        if (revisionResult.IsFailed)
            return revisionResult;

        // A missing data point may only be added at a date that has no stored data point of that kind (same rule as on Create).
        if (request.Original is null && operation == CorrectionOperation.Add && proposedData is not null)
        {
            var storedDateResult = await CheckDateIsFreeAsync<TData>(request.SecurityId, DataCorrectionRules.GetDataPointDate(proposedData), cancellationToken);
            if (storedDateResult.IsFailed)
                return storedDateResult;
        }

        var saveResult = await _repository.SaveAsync(request, cancellationToken);
        if (saveResult.IsFailed)
            return saveResult;
        return revisionResult.Value;
    }

    public Task<Result> WithdrawAsync(int requestId, string userId, string? message, CancellationToken cancellationToken) =>
        ChangeAsync(requestId, message,
            (request, now) => DataCorrectionRules.Withdraw(request, userId, message, now), cancellationToken);

    public Task<Result> SetFixCandidateAsync(int requestId, string userId, bool isReviewer, int revisionNumber, CancellationToken cancellationToken) =>
        ChangeAsync(requestId, messageToCheck: null,
            (request, now) => DataCorrectionRules.SetFixCandidate(request, userId, isReviewer, revisionNumber, now), cancellationToken);

    public Task<Result> ClearFixCandidateAsync(int requestId, string userId, bool isReviewer, CancellationToken cancellationToken) =>
        ChangeAsync(requestId, messageToCheck: null,
            (request, now) => DataCorrectionRules.ClearFixCandidate(request, userId, isReviewer, now), cancellationToken);

    public Task<Result> ApproveAsync(int requestId, string userId, bool isReviewer, int revisionNumber, string? message, CancellationToken cancellationToken) =>
        ChangeAsync(requestId, message,
            (request, now) => DataCorrectionRules.Approve(request, userId, isReviewer, revisionNumber, message, now), cancellationToken);

    public Task<Result> RejectAsync(int requestId, string userId, bool isReviewer, string reason, CancellationToken cancellationToken) =>
        ChangeAsync(requestId, reason,
            (request, now) => DataCorrectionRules.Reject(request, userId, isReviewer, reason, now), cancellationToken);

    public Task<Result> AddUpvoteAsync(int requestId, string userId, CancellationToken cancellationToken) =>
        ChangeAsync(requestId, messageToCheck: null,
            (request, now) => DataCorrectionRules.AddUpvote(request, userId, now), cancellationToken);

    public Task<Result> RemoveUpvoteAsync(int requestId, string userId, CancellationToken cancellationToken) =>
        ChangeAsync(requestId, messageToCheck: null,
            (request, _) => DataCorrectionRules.RemoveUpvote(request, userId), cancellationToken);

    public async Task<Result> MarkSeenAsync(int requestId, string userId, CancellationToken cancellationToken)
    {
        if (await _repository.GetLastActivityAtAsync(requestId, cancellationToken) is null)
            return Result.Fail(NotFound(requestId));

        await _repository.MarkSeenAsync(requestId, userId, UtcNow, cancellationToken);
        return Result.Ok();
    }

    public async Task<DataCorrectionUpdateSummary> GetUpdateSummaryAsync(string userId, bool isReviewer, CancellationToken cancellationToken) => new()
    {
        UpdatedOwnRequestIds = await _repository.GetUpdatedRequestIdsAsync(userId, cancellationToken),
        UnseenPendingRequestIds = isReviewer ? await _repository.GetUnseenPendingRequestIdsAsync(userId, cancellationToken) : [],
    };

    public Task<DataCorrectionListStamp> GetListStampAsync(CancellationToken cancellationToken) =>
        _repository.GetListStampAsync(cancellationToken);

    public async Task<Result<DateTime>> GetLastActivityAtAsync(int requestId, CancellationToken cancellationToken)
    {
        if (await _repository.GetLastActivityAtAsync(requestId, cancellationToken) is DateTime lastActivityAt)
            return lastActivityAt;
        return Result.Fail(NotFound(requestId));
    }

    /// <summary>Loads the request, checks the length of the message the change adds (if any), applies the change and saves it.</summary>
    private async Task<Result> ChangeAsync(
        int requestId,
        string? messageToCheck,
        Func<SecurityDataCorrectionRequest, DateTime, Result> change,
        CancellationToken cancellationToken)
    {
        var lengthResult = CheckMessageLength(messageToCheck);
        if (lengthResult.IsFailed)
            return lengthResult;

        var loadResult = await LoadAsync(requestId, cancellationToken);
        if (loadResult.IsFailed)
            return loadResult.ToResult();

        var changeResult = change(loadResult.Value, UtcNow);
        if (changeResult.IsFailed)
            return changeResult;

        return await _repository.SaveAsync(loadResult.Value, cancellationToken);
    }

    private async Task<Result<SecurityDataCorrectionRequest>> LoadAsync(int requestId, CancellationToken cancellationToken)
    {
        if (await _repository.GetAsync(requestId, cancellationToken) is SecurityDataCorrectionRequest request)
            return request;
        return Result.Fail(NotFound(requestId));
    }

    private static NotFoundError NotFound(int requestId) => new($"Data correction request with ID '{requestId}' not found.");

    /// <summary>
    /// The maximum message length is configuration, so it is checked here rather than in <see cref="DataCorrectionRules"/>.
    /// The length is counted after trimming, the way the message is stored. A missing text passes; the rules decide whether one is required.
    /// </summary>
    private Result CheckMessageLength(string? text)
    {
        var length = text?.Trim().Length ?? 0;
        if (length > _options.MaxMessageLength)
            return Result.Fail(new ValidationError(
                $"The message is {length} characters long, but it must not be longer than {_options.MaxMessageLength} characters."));
        return Result.Ok();
    }

    private static SecurityDataCorrectionRequest<TData> CreateEmptyRequest<TData>() where TData : class
    {
        SecurityDataCorrectionRequest request = typeof(TData) switch
        {
            var type when type == typeof(DailyPrice) => new DailyPriceCorrectionRequest(),
            var type when type == typeof(DividendPayout) => new DividendPayoutCorrectionRequest(),
            var type when type == typeof(Split) => new SplitCorrectionRequest(),
            _ => throw new NotSupportedException($"Correction requests for {typeof(TData).Name} are not supported."),
        };
        return (SecurityDataCorrectionRequest<TData>)request;
    }

    /// <summary>The error for adding a data point at a date that already has one; the client shows the same wording.</summary>
    private static ValidationError AlreadyStored<TData>(DateOnly date) where TData : class =>
        new($"A {DescribeDataKind<TData>()} is already stored for {date:yyyy-MM-dd}. Report it as a correction (update) instead.");

    /// <summary>Fails if the security already has a stored data point of the kind at the date, i.e. it cannot be added.</summary>
    private async Task<Result> CheckDateIsFreeAsync<TData>(int securityId, DateOnly date, CancellationToken cancellationToken) where TData : class
    {
        var security = await _securityRepository.GetSecurityFromCacheAsync(securityId, cancellationToken);
        if (security is null)
            return Result.Fail(new NotFoundError($"Security with ID '{securityId}' not found."));

        var storedResult = FindStoredDataPoint<TData>(security, date);
        if (storedResult.IsFailed)
            return storedResult.ToResult();
        return storedResult.Value is null ? Result.Ok() : Result.Fail(AlreadyStored<TData>(date));
    }

    /// <summary>The dates of all stored data points of the request's kind in the security, oldest first.</summary>
    private static IReadOnlyList<DateOnly> GetStoredDates(SecurityDataCorrectionRequest request, PubliclyTradedSecurityBase security)
    {
        IEnumerable<DateOnly> dates = request.Kind switch
        {
            CorrectionDataKind.DailyPrice => security.PriceHistory.Select(price => price.Date),
            CorrectionDataKind.DividendPayout => security switch
            {
                Stock stock => stock.DividendPayouts.Select(payout => payout.PayoutDate),
                ETF etf => etf.DistributionEvents.Select(payout => payout.PayoutDate),
                _ => [],
            },
            CorrectionDataKind.Split => security switch
            {
                Stock stock => stock.Splits.Select(split => split.Date),
                ETF etf => etf.Splits.Select(split => split.Date),
                _ => [],
            },
            _ => [],
        };
        return dates.Order().ToList();
    }

    private static string DescribeDataKind<TData>() where TData : class
    {
        if (typeof(TData) == typeof(DailyPrice))
            return "daily price";
        if (typeof(TData) == typeof(DividendPayout))
            return "dividend payout";
        return "split";
    }

    /// <summary>
    /// Finds the stored data point of the given kind at the given date; the value is null if there is none.
    /// Fails if the security cannot have data points of that kind (only stocks and ETFs have dividend payouts and splits).
    /// </summary>
    private static Result<TData?> FindStoredDataPoint<TData>(PubliclyTradedSecurityBase security, DateOnly date) where TData : class
    {
        if (typeof(TData) == typeof(DailyPrice))
            return Result.Ok((TData?)(object?)security.PriceHistory.FirstOrDefault(price => price.Date == date));

        if (typeof(TData) == typeof(DividendPayout))
        {
            IEnumerable<DividendPayout>? payouts = security switch
            {
                Stock stock => stock.DividendPayouts,
                ETF etf => etf.DistributionEvents,
                _ => null,
            };
            if (payouts is null)
                return Result.Fail(new ValidationError("This security has no dividend payouts."));
            return Result.Ok((TData?)(object?)payouts.FirstOrDefault(payout => payout.PayoutDate == date));
        }

        if (typeof(TData) == typeof(Split))
        {
            IEnumerable<Split>? splits = security switch
            {
                Stock stock => stock.Splits,
                ETF etf => etf.Splits,
                _ => null,
            };
            if (splits is null)
                return Result.Fail(new ValidationError("This security has no splits."));
            return Result.Ok((TData?)(object?)splits.FirstOrDefault(split => split.Date == date));
        }

        throw new NotSupportedException($"Correction requests for {typeof(TData).Name} are not supported.");
    }

    private static List<string> GetParticipantUserIds(SecurityDataCorrectionRequest request)
    {
        IEnumerable<string?> userIds =
        [
            request.RequestedByUserId,
            request.LastActivityByUserId,
            request.ClosedByUserId,
            .. request.Messages.Select(message => message.AuthorUserId),
            .. request.RevisionsOfAnyKind.Select(revision => revision.AuthorUserId),
        ];
        return userIds.OfType<string>().Distinct().ToList();
    }
}
