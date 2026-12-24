using FluentResults;
using Qlarissa.Application.Models;
using Qlarissa.Domain.Securities.DataCorrection;

namespace Qlarissa.Application.Interfaces;

/// <summary>
/// Security data correction requests: users report incorrect, missing or superfluous market data (daily prices, dividend
/// payouts, splits), discuss them, and reviewers decide on them. Applying an approved fix to the market data is not part
/// of this yet.
/// </summary>
/// <remarks>
/// The caller passes the acting user's Id and whether that user has the Reviewer role. Rule violations are returned as
/// failed results with typed errors: <see cref="NotFoundError"/>, <see cref="ForbiddenError"/>, <see cref="ConflictError"/>
/// (closed request or concurrent change) and <see cref="ValidationError"/>.
/// The market data type parameter (TData) is DailyPrice, DividendPayout or Split.
/// </remarks>
public interface IDataCorrectionManager
{
    /// <summary>
    /// Opens a request. The original data point is copied from the stored market data of the security at the given date
    /// (none for a missing data point, which can only be added).
    /// </summary>
    /// <param name="dataPointDate">The date of the reported data point; for an addition, the date of the proposed data point.</param>
    /// <param name="proposedData">The proposed data point; null for a deletion.</param>
    /// <param name="explanation">The first message of the trail; required.</param>
    Task<Result<SecurityDataCorrectionRequest>> CreateAsync<TData>(
        string userId,
        int securityId,
        DateOnly dataPointDate,
        CorrectionOperation operation,
        TData? proposedData,
        string explanation,
        CancellationToken cancellationToken)
        where TData : class;

    /// <summary>Summaries of all requests, most recently active first, as seen by the given user.</summary>
    Task<IReadOnlyList<DataCorrectionRequestSummary>> GetSummariesAsync(string userId, CancellationToken cancellationToken);

    Task<Result<DataCorrectionRequestDetails>> GetDetailsAsync(int requestId, string userId, bool isReviewer, CancellationToken cancellationToken);

    /// <summary>Posts a message. Any user may post while the request is pending; posting never conflicts with concurrent changes.</summary>
    Task<Result<CorrectionMessage>> AddMessageAsync(int requestId, string userId, string text, CancellationToken cancellationToken);

    /// <summary>Adds a revision of the suggested data. Only the requester or a reviewer may do this.</summary>
    Task<Result<CorrectionRevision<TData>>> AddRevisionAsync<TData>(
        int requestId,
        string userId,
        bool isReviewer,
        CorrectionOperation operation,
        TData? proposedData,
        CancellationToken cancellationToken)
        where TData : class;

    /// <summary>Withdraws the request. Only the requester may do this, optionally with a closing message.</summary>
    Task<Result> WithdrawAsync(int requestId, string userId, string? message, CancellationToken cancellationToken);

    Task<Result> SetFixCandidateAsync(int requestId, string userId, bool isReviewer, int revisionNumber, CancellationToken cancellationToken);

    Task<Result> ClearFixCandidateAsync(int requestId, string userId, bool isReviewer, CancellationToken cancellationToken);

    /// <summary>Approves the request with the chosen revision ("approved" or "approved with changes"), optionally with a closing message.</summary>
    Task<Result> ApproveAsync(int requestId, string userId, bool isReviewer, int revisionNumber, string? message, CancellationToken cancellationToken);

    /// <summary>Rejects the request; the reason is required and is added to the message trail.</summary>
    Task<Result> RejectAsync(int requestId, string userId, bool isReviewer, string reason, CancellationToken cancellationToken);

    Task<Result> AddUpvoteAsync(int requestId, string userId, CancellationToken cancellationToken);

    Task<Result> RemoveUpvoteAsync(int requestId, string userId, CancellationToken cancellationToken);

    /// <summary>Records that the user viewed the request now, which clears its "has updates" state for the requester.</summary>
    Task<Result> MarkSeenAsync(int requestId, string userId, CancellationToken cancellationToken);

    /// <summary>
    /// What the update badge counts for the user: their own requests that someone else changed since they last viewed them,
    /// and, for reviewers, pending requests of other users they have never viewed. Viewing a request clears both.
    /// </summary>
    Task<DataCorrectionUpdateSummary> GetUpdateSummaryAsync(string userId, bool isReviewer, CancellationToken cancellationToken);

    /// <summary>A cheap fingerprint of the request list, for clients to poll and offer a refresh when it changes.</summary>
    Task<DataCorrectionListStamp> GetListStampAsync(CancellationToken cancellationToken);

    /// <summary>When the request last changed; cheap enough for clients to poll and reload the details only when it changed.</summary>
    Task<Result<DateTime>> GetLastActivityAtAsync(int requestId, CancellationToken cancellationToken);
}
