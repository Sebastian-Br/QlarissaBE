using FluentResults;
using Qlarissa.Application.Models;
using Qlarissa.Domain.Securities.DataCorrection;

namespace Qlarissa.Application.Repositories;

/// <summary>
/// Stores security data correction requests with their messages, revisions and upvotes, and tracks when users last viewed them.
/// </summary>
public interface IDataCorrectionRepository
{
    /// <summary>Loads the whole request (original data, revisions, messages, upvotes); null if it does not exist.</summary>
    /// <remarks>
    /// The loaded request is remembered by this repository instance, so <see cref="SaveAsync"/> can detect whether someone
    /// else changed the request in the meantime.
    /// </remarks>
    Task<SecurityDataCorrectionRequest?> GetAsync(int requestId, CancellationToken cancellationToken);

    /// <summary>
    /// Saves a new request (Id 0) or the changes to a request that was loaded with <see cref="GetAsync"/> from this repository
    /// instance. Generated Ids are written back to the request, its new messages and its new revisions.
    /// The activity fields are only moved forward, never backwards. Use <see cref="AddMessageAsync"/> for plain messages and
    /// <see cref="SaveApprovalAsync"/> for approvals, which must apply the correction in the same transaction.
    /// </summary>
    /// <returns>
    /// A failed result with a <see cref="ConflictError"/> if someone else added a revision, changed the fix candidate or
    /// decided on the request since it was loaded (or saved the same upvote at the same time); the changes are not saved then.
    /// Messages posted in the meantime do not cause a conflict.
    /// </returns>
    Task<Result> SaveAsync(SecurityDataCorrectionRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// Saves the approval of a request that was loaded with <see cref="GetAsync"/> from this repository instance and approved
    /// with DataCorrectionRules.Approve, and applies the correction to the stored market data, in one transaction. The
    /// transaction takes an update lock on the security row first (automatic updates of the security take the same lock),
    /// loads the security's stored histories, lets applyCorrection change them, writes the changes back and saves the
    /// request with its row version check. After the commit, the security's cache entries are removed.
    /// </summary>
    /// <returns>
    /// The failed result of applyCorrection (nothing is changed then); a <see cref="ConflictError"/> if someone else decided
    /// on or changed the request since it was loaded (for example a second reviewer approved it at the same time), in which
    /// case nothing is applied; or a <see cref="NotFoundError"/> if the security no longer exists.
    /// </returns>
    Task<Result> SaveApprovalAsync(
        SecurityDataCorrectionRequest request,
        Func<DataCorrection.StoredMarketData, Result> applyCorrection,
        CancellationToken cancellationToken);

    /// <summary>
    /// Stores a new message of a pending request and moves the request's activity fields forward to the request's values
    /// (only if they are newer). Unlike <see cref="SaveAsync"/>, this does not check for concurrent changes, so messages
    /// posted at the same time, or while someone else saves another change, never conflict. The message Id is written back.
    /// </summary>
    /// <returns>
    /// A failed result with a <see cref="ConflictError"/> if the request is no longer pending, or with a
    /// <see cref="NotFoundError"/> if it was deleted in the meantime.
    /// </returns>
    Task<Result> AddMessageAsync(SecurityDataCorrectionRequest request, CorrectionMessage message, CancellationToken cancellationToken);

    /// <summary>
    /// Removes a user's correction data before their account is deleted: their messages, upvotes and view records are
    /// deleted, and their requests and revisions are kept with the user reference cleared (shown as a deleted user).
    /// Call it in the same transaction that deletes the user; it joins the current transaction if there is one.
    /// </summary>
    Task DeleteUserDataAsync(string userId, CancellationToken cancellationToken);

    /// <summary>Summaries of all requests, most recently active first, as seen by the given user.</summary>
    Task<IReadOnlyList<DataCorrectionRequestSummary>> GetSummariesAsync(string currentUserId, CancellationToken cancellationToken);

    /// <summary>When the request last changed; null if it does not exist. Cheap enough to be polled.</summary>
    Task<DateTime?> GetLastActivityAtAsync(int requestId, CancellationToken cancellationToken);

    /// <summary>Records that the user viewed the request at the given time. An earlier time never replaces a later one.</summary>
    Task MarkSeenAsync(int requestId, string userId, DateTime seenAt, CancellationToken cancellationToken);

    /// <summary>
    /// The Ids of the user's own requests that someone else changed since the user last viewed them (or since they were
    /// opened, if the user has not viewed them). Upvotes do not count, because they are not request activity.
    /// </summary>
    Task<IReadOnlyList<int>> GetUpdatedRequestIdsAsync(string userId, CancellationToken cancellationToken);

    /// <summary>
    /// The Ids of pending requests of other users that the user has never viewed. Used to notify reviewers of new requests;
    /// viewing a request (<see cref="MarkSeenAsync"/>) removes it.
    /// </summary>
    Task<IReadOnlyList<int>> GetUnseenPendingRequestIdsAsync(string userId, CancellationToken cancellationToken);

    /// <summary>
    /// A cheap fingerprint of the request list: the number of requests and the latest activity of any request. Clients
    /// poll it and offer a refresh when it changes. Upvotes do not change it, because they are not request activity.
    /// </summary>
    Task<DataCorrectionListStamp> GetListStampAsync(CancellationToken cancellationToken);
}
