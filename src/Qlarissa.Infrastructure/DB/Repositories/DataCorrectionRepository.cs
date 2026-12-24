using FluentResults;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Qlarissa.Application;
using Qlarissa.Application.Models;
using Qlarissa.Application.Repositories;
using Qlarissa.Infrastructure.DB.Entities.DataCorrections;
using ZiggyCreatures.Caching.Fusion;
using DomainCorrections = Qlarissa.Domain.Securities.DataCorrection;

namespace Qlarissa.Infrastructure.DB.Repositories;

public sealed class DataCorrectionRepository(ApplicationDbContext context, IFusionCache cache) : IDataCorrectionRepository
{
    private const int SqlServerUniqueIndexViolation = 2601;
    private const int SqlServerUniqueConstraintViolation = 2627;

    private readonly ApplicationDbContext _context = context ?? throw new ArgumentNullException(nameof(context));
    private readonly IFusionCache _cache = cache ?? throw new ArgumentNullException(nameof(cache));

    public async Task<DomainCorrections.SecurityDataCorrectionRequest?> GetAsync(int requestId, CancellationToken cancellationToken)
    {
        // Tracked on purpose: SaveAsync applies the changes to this entity, whose row version then detects concurrent changes.
        var entity = await _context.SecurityDataCorrectionRequests
            .Include(request => request.Activity)
            .Include(request => request.Messages)
            .Include(request => request.Revisions)
            .Include(request => request.Upvotes)
            .AsSplitQuery()
            .FirstOrDefaultAsync(request => request.Id == requestId, cancellationToken);

        return entity?.ToDomain();
    }

    public async Task<Result> SaveAsync(DomainCorrections.SecurityDataCorrectionRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        SecurityDataCorrectionRequest entity;
        var isNew = request.Id == 0;
        if (isNew)
        {
            entity = SecurityDataCorrectionRequest.CreateFrom(request);
            _context.SecurityDataCorrectionRequests.Add(entity);
        }
        else
        {
            entity = _context.SecurityDataCorrectionRequests.Local.FirstOrDefault(stored => stored.Id == request.Id)
                ?? throw new InvalidOperationException(
                    $"Correction request {request.Id} must be loaded with {nameof(GetAsync)} from this repository before it can be saved.");
            if (entity.Status == DomainCorrections.CorrectionStatus.Pending && IsApproved(request.Status))
                throw new InvalidOperationException(
                    $"An approval must apply the correction in the same transaction; save it with {nameof(SaveApprovalAsync)}.");
        }

        var idAssignments = entity.ApplyChangesFrom(request);
        if (!isNew)
            CheckRowVersionForNewRevisions(entity);

        await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            await _context.SaveChangesAsync(cancellationToken);
            if (!isNew)
                await AdvanceActivityAsync(request, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return FailWithConflict();
        }
        catch (DbUpdateException exception) when (IsUniqueKeyViolation(exception))
        {
            return FailWithConflict();
        }

        foreach (var assignId in idAssignments)
            assignId();
        return Result.Ok();
    }

    public async Task<Result> SaveApprovalAsync(
        DomainCorrections.SecurityDataCorrectionRequest request,
        Func<Application.DataCorrection.StoredMarketData, Result> applyCorrection,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(applyCorrection);
        if (!IsApproved(request.Status))
            throw new ArgumentException("The request must be approved before its approval can be saved.", nameof(request));
        var entity = _context.SecurityDataCorrectionRequests.Local.FirstOrDefault(stored => stored.Id == request.Id)
            ?? throw new InvalidOperationException(
                $"Correction request {request.Id} must be loaded with {nameof(GetAsync)} from this repository before it can be saved.");

        await using (var transaction = await _context.Database.BeginTransactionAsync(cancellationToken))
        {
            try
            {
                // Taken before the histories are read, so an automatic update of the security cannot change them until this
                // transaction ends, and a second approval of the same security waits and then sees this one's result.
                if (!await SecurityRowLock.AcquireAsync(_context, request.SecurityId, cancellationToken))
                    return Discard(Result.Fail(new NotFoundError($"Security with ID '{request.SecurityId}' not found.")));

                // A concurrent approval of this request has committed by now if it took the lock first; say so clearly instead of
                // reporting changed data. Other concurrent decisions are caught by the RowVersion check when saving.
                var currentStatus = await _context.SecurityDataCorrectionRequests
                    .Where(stored => stored.Id == request.Id)
                    .Select(stored => stored.Status)
                    .FirstAsync(cancellationToken);
                if (currentStatus != DomainCorrections.CorrectionStatus.Pending)
                    return FailWithConflict();

                var security = await _context.Set<Entities.Base.PubliclyTradedSecurityBase>()
                    .Include(stored => stored.PriceHistory)
                    .Include(stored => stored.DividendPayouts)
                    .Include(stored => stored.Splits)
                    .AsSplitQuery()
                    .FirstAsync(stored => stored.Id == request.SecurityId, cancellationToken);

                var storedHistories = StoredHistories.Load(security);
                var applyResult = applyCorrection(storedHistories.MarketData);
                if (applyResult.IsFailed)
                    return Discard(applyResult);
                storedHistories.WriteBack(_context);

                var idAssignments = entity.ApplyChangesFrom(request);
                // One save: the corrected histories and the request (checked against its RowVersion), or nothing.
                await _context.SaveChangesAsync(cancellationToken);
                await AdvanceActivityAsync(request, cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                foreach (var assignId in idAssignments)
                    assignId();
            }
            catch (DbUpdateConcurrencyException)
            {
                return FailWithConflict();
            }
            catch (DbUpdateException exception) when (IsUniqueKeyViolation(exception))
            {
                return FailWithConflict();
            }
        }

        // Removes all cache entries of the security (full, total return and basic), so the corrected history is read again.
        // Watchlists and their previous close are queried live, so they need no invalidation.
        await _cache.RemoveByTagAsync(Tag.Security(request.SecurityId), token: cancellationToken);
        return Result.Ok();
    }

    /// <summary>Discards the loaded and changed rows (the transaction is rolled back when it is disposed) and returns the result.</summary>
    private Result Discard(Result result)
    {
        _context.ChangeTracker.Clear();
        return result;
    }

    private static bool IsApproved(DomainCorrections.CorrectionStatus status) =>
        status == DomainCorrections.CorrectionStatus.Approved || status == DomainCorrections.CorrectionStatus.ApprovedWithChanges;

    public async Task<Result> AddMessageAsync(
        DomainCorrections.SecurityDataCorrectionRequest request,
        DomainCorrections.CorrectionMessage message,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(message);

        await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);

        // Reads the status with an update lock that is held until the transaction ends. A decision that closes the request at
        // the same time therefore either commits first (then the request is no longer pending) or waits until this message is
        // stored. The lock does not change the request row, so its RowVersion stays the same and concurrent revisions and
        // decisions do not fail because of this message. Only the message row and the activity row are written.
        var statuses = await _context.Database
            .SqlQueryRaw<string>(
                $"SELECT [Status] AS [Value] FROM [{SecurityDataCorrectionRequestConfiguration.TableName}] WITH (UPDLOCK, ROWLOCK) WHERE [Id] = {{0}}",
                request.Id)
            .ToListAsync(cancellationToken);
        if (statuses.Count == 0)
            return Result.Fail(new NotFoundError($"Correction request {request.Id} does not exist."));
        if (statuses[0] != nameof(DomainCorrections.CorrectionStatus.Pending))
            return Result.Fail(new ConflictError("The request was closed in the meantime, so no more messages can be posted."));

        var messageEntity = CorrectionMessage.FromDomain(message);
        messageEntity.RequestId = request.Id;
        _context.Add(messageEntity);
        await _context.SaveChangesAsync(cancellationToken);
        await AdvanceActivityAsync(request, cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        message.Id = messageEntity.Id;
        return Result.Ok();
    }

    public async Task DeleteUserDataAsync(string userId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(userId);

        // Joins the caller's transaction (for example the one that deletes the user) if there is one.
        var ownTransaction = _context.Database.CurrentTransaction is null
            ? await _context.Database.BeginTransactionAsync(cancellationToken)
            : null;
        try
        {
            await _context.Set<CorrectionMessage>().Where(message => message.AuthorUserId == userId).ExecuteDeleteAsync(cancellationToken);
            await _context.Set<CorrectionUpvote>().Where(upvote => upvote.UserId == userId).ExecuteDeleteAsync(cancellationToken);
            await _context.SecurityDataCorrectionSeenStates.Where(seenState => seenState.UserId == userId).ExecuteDeleteAsync(cancellationToken);

            await _context.Set<CorrectionRevision>()
                .Where(revision => revision.AuthorUserId == userId)
                .ExecuteUpdateAsync(setters => setters.SetProperty(revision => revision.AuthorUserId, (string?)null), cancellationToken);
            await _context.Set<CorrectionRequestActivity>()
                .Where(activity => activity.LastActivityByUserId == userId)
                .ExecuteUpdateAsync(setters => setters.SetProperty(activity => activity.LastActivityByUserId, (string?)null), cancellationToken);
            await _context.SecurityDataCorrectionRequests
                .Where(request => request.RequestedByUserId == userId || request.ClosedByUserId == userId)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(request => request.RequestedByUserId, request => request.RequestedByUserId == userId ? null : request.RequestedByUserId)
                    .SetProperty(request => request.ClosedByUserId, request => request.ClosedByUserId == userId ? null : request.ClosedByUserId),
                    cancellationToken);

            if (ownTransaction is not null)
                await ownTransaction.CommitAsync(cancellationToken);
        }
        finally
        {
            if (ownTransaction is not null)
                await ownTransaction.DisposeAsync();
        }
    }

    public async Task<IReadOnlyList<DataCorrectionRequestSummary>> GetSummariesAsync(string currentUserId, CancellationToken cancellationToken)
    {
        var summaries = await _context.SecurityDataCorrectionRequests
            .OrderByDescending(request => request.Activity.LastActivityAt)
            .ThenByDescending(request => request.Id)
            .Select(request => new DataCorrectionRequestSummary
            {
                Id = request.Id,
                Kind = request.RequestType,
                DataPointDate = request.DataPointDate,
                Operation = request.Revisions.OrderByDescending(revision => revision.Number).Select(revision => revision.Operation).FirstOrDefault(),
                Status = request.Status,
                SecurityId = request.SecurityId,
                SecurityName = request.Security.Name,
                SecuritySymbol = request.Security.Symbol,
                RequestedByUserId = request.RequestedByUserId,
                RequesterDisplayName = _context.Users
                    .Where(user => user.Id == request.RequestedByUserId)
                    .Select(user => user.DisplayName != "" ? user.DisplayName : user.UserName)
                    .FirstOrDefault(),
                OpenedAt = request.OpenedAt,
                LastActivityAt = request.Activity.LastActivityAt,
                ClosedAt = request.ClosedAt,
                UpvoteCount = request.Upvotes.Count,
                HasUpvoted = request.Upvotes.Any(upvote => upvote.UserId == currentUserId),
                MessageCount = request.Messages.Count,
            })
            .ToListAsync(cancellationToken);

        var updatedRequestIds = (await GetUpdatedRequestIdsAsync(currentUserId, cancellationToken)).ToHashSet();
        foreach (var summary in summaries)
        {
            summary.OpenedAt = SecurityDataCorrectionRequest.AsUtc(summary.OpenedAt);
            summary.LastActivityAt = SecurityDataCorrectionRequest.AsUtc(summary.LastActivityAt);
            summary.ClosedAt = summary.ClosedAt is DateTime closedAt ? SecurityDataCorrectionRequest.AsUtc(closedAt) : null;
            summary.HasUpdates = updatedRequestIds.Contains(summary.Id);
        }

        return summaries;
    }

    public async Task<DateTime?> GetLastActivityAtAsync(int requestId, CancellationToken cancellationToken)
    {
        var lastActivityAt = await _context.Set<CorrectionRequestActivity>()
            .Where(activity => activity.RequestId == requestId)
            .Select(activity => (DateTime?)activity.LastActivityAt)
            .FirstOrDefaultAsync(cancellationToken);

        return lastActivityAt is DateTime value ? SecurityDataCorrectionRequest.AsUtc(value) : null;
    }

    public async Task MarkSeenAsync(int requestId, string userId, DateTime seenAt, CancellationToken cancellationToken)
    {
        if (await UpdateLastSeenAtAsync(requestId, userId, seenAt, cancellationToken))
            return;

        var seenState = new CorrectionRequestSeenState { RequestId = requestId, UserId = userId, LastSeenAt = seenAt };
        _context.SecurityDataCorrectionSeenStates.Add(seenState);
        try
        {
            await _context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (IsUniqueKeyViolation(exception))
        {
            // Another request of the same user created the row in the meantime; update that row instead.
            _context.Entry(seenState).State = EntityState.Detached;
            await UpdateLastSeenAtAsync(requestId, userId, seenAt, cancellationToken);
        }
    }

    public async Task<IReadOnlyList<int>> GetUpdatedRequestIdsAsync(string userId, CancellationToken cancellationToken)
    {
        // LastActivityByOthersAt keeps the latest change by anyone other than the requester (upvotes do not count), even if
        // the requester acted afterwards. Only a newer view by the requester (LastSeenAt) clears it.
        return await _context.SecurityDataCorrectionRequests
            .Where(request => request.RequestedByUserId == userId && request.Activity.LastActivityByOthersAt != null)
            .Where(request => request.Activity.LastActivityByOthersAt > (
                request.SeenStates
                    .Where(seenState => seenState.UserId == userId)
                    .Select(seenState => (DateTime?)seenState.LastSeenAt)
                    .FirstOrDefault() ?? request.OpenedAt))
            .OrderBy(request => request.Id)
            .Select(request => request.Id)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<int>> GetUnseenPendingRequestIdsAsync(string userId, CancellationToken cancellationToken)
    {
        return await _context.SecurityDataCorrectionRequests
            .Where(request => request.Status == DomainCorrections.CorrectionStatus.Pending)
            .Where(request => request.RequestedByUserId == null || request.RequestedByUserId != userId)
            .Where(request => !request.SeenStates.Any(seenState => seenState.UserId == userId))
            .OrderBy(request => request.Id)
            .Select(request => request.Id)
            .ToListAsync(cancellationToken);
    }

    public async Task<DataCorrectionListStamp> GetListStampAsync(CancellationToken cancellationToken)
    {
        var activities = _context.Set<CorrectionRequestActivity>();
        var requestCount = await activities.CountAsync(cancellationToken);
        var lastActivityAt = await activities.MaxAsync(activity => (DateTime?)activity.LastActivityAt, cancellationToken);
        return new DataCorrectionListStamp
        {
            RequestCount = requestCount,
            LastActivityAt = lastActivityAt is DateTime value ? SecurityDataCorrectionRequest.AsUtc(value) : null,
        };
    }

    private async Task<bool> UpdateLastSeenAtAsync(int requestId, string userId, DateTime seenAt, CancellationToken cancellationToken)
    {
        var updatedRows = await _context.SecurityDataCorrectionSeenStates
            .Where(seenState => seenState.RequestId == requestId && seenState.UserId == userId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(
                seenState => seenState.LastSeenAt,
                seenState => seenState.LastSeenAt > seenAt ? seenState.LastSeenAt : seenAt), cancellationToken);
        return updatedRows > 0;
    }

    /// <summary>
    /// A new revision is a protected change, but it is a row in another table, so saving it alone would not update the
    /// request row and would skip the RowVersion check. Marking an unchanged column as modified makes EF update the request
    /// row with the RowVersion condition. Changed request columns (status, decision, fix candidate) are checked anyway.
    /// </summary>
    private void CheckRowVersionForNewRevisions(SecurityDataCorrectionRequest entity)
    {
        _context.ChangeTracker.DetectChanges();
        var requestEntry = _context.Entry(entity);
        var hasChangedColumns = requestEntry.Properties.Any(property => property.IsModified);
        var hasNewRevisions = entity.Revisions.Any(revision => revision.Id == 0);
        if (hasNewRevisions && !hasChangedColumns)
            requestEntry.Property(request => request.Status).IsModified = true;
    }

    /// <summary>
    /// Moves the activity fields of the request forward to the domain request's values, but never backwards: a concurrent
    /// message may already have stored a later activity. Only the activity row is written, never the request row.
    /// </summary>
    private Task<int> AdvanceActivityAsync(DomainCorrections.SecurityDataCorrectionRequest request, CancellationToken cancellationToken)
    {
        var requestId = request.Id;
        var activityAt = request.LastActivityAt;
        var activityByUserId = request.LastActivityByUserId;
        var activityByOthersAt = request.LastActivityByOthersAt;

        // SQL Server evaluates every SET expression with the values from before the update, so the order does not matter.
        return _context.Set<CorrectionRequestActivity>()
            .Where(stored => stored.RequestId == requestId)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(stored => stored.LastActivityByUserId,
                    stored => stored.LastActivityAt < activityAt ? activityByUserId : stored.LastActivityByUserId)
                .SetProperty(stored => stored.LastActivityAt,
                    stored => stored.LastActivityAt < activityAt ? activityAt : stored.LastActivityAt)
                .SetProperty(stored => stored.LastActivityByOthersAt,
                    stored => activityByOthersAt != null && (stored.LastActivityByOthersAt == null || stored.LastActivityByOthersAt < activityByOthersAt)
                        ? activityByOthersAt
                        : stored.LastActivityByOthersAt),
                cancellationToken);
    }

    /// <summary>
    /// Discards the failed changes, so a later save in the same scope does not send them again, and reports the conflict.
    /// </summary>
    private Result FailWithConflict()
    {
        _context.ChangeTracker.Clear();
        return Result.Fail(new ConflictError("The request was changed by someone else in the meantime. Reload it and try again."));
    }

    private static bool IsUniqueKeyViolation(DbUpdateException exception) =>
        exception.InnerException is SqlException sqlException
        && (sqlException.Number == SqlServerUniqueIndexViolation || sqlException.Number == SqlServerUniqueConstraintViolation);
}
