using FluentResults;
using Microsoft.EntityFrameworkCore;
using Qlarissa.Application;
using Qlarissa.Application.DataCorrection;
using Qlarissa.Application.Models;
using Qlarissa.Domain.Securities.DataCorrection;
using Qlarissa.Domain.Securities.MarketData;
using Qlarissa.Infrastructure.DB;
using Qlarissa.Infrastructure.DB.Entities;
using Qlarissa.Infrastructure.DB.Repositories;
using ZiggyCreatures.Caching.Fusion;
using StoredRows = Qlarissa.Infrastructure.DB.Entities.MarketData;

namespace Qlarissa.Infrastructure.Tests.DB.Repositories;

/// <summary>Runs against a throw-away LocalDB database per test (see <see cref="LocalDbTestBase"/>).</summary>
public sealed class DataCorrectionRepositoryLocalDbTests : LocalDbTestBase
{
    private const string Requester = "correction-requester";
    private const string OtherUser = "correction-other";
    private const string Reviewer = "correction-reviewer";

    private static readonly DateTime OpenedAt = new(2026, 6, 15, 8, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly PriceDate = new(2026, 6, 12);

    private static DailyPrice StoredPrice() => new() { Date = PriceDate, Open = 10, High = 12, Low = 9, Close = 11, Average = 9.2 };

    private static DailyPrice RequestersFix() => new() { Date = PriceDate, Open = 10, High = 12, Low = 9, Close = 11, Average = 10.5 };

    private readonly FusionCache _cache = new(new FusionCacheOptions());

    private DataCorrectionRepository NewRepository(ApplicationDbContext context) => new(context, _cache);

    private async Task<int> SeedAsync()
    {
        await using var context = NewContext();
        await context.Database.MigrateAsync();
        var currency = await context.Set<Currency>().OrderBy(c => c.Id).FirstAsync();
        context.Users.Add(new Domain.QlarissaUser { Id = Requester, UserName = "requester", DisplayName = "Rita Requester", DisplayCurrencyId = currency.Id });
        context.Users.Add(new Domain.QlarissaUser { Id = OtherUser, UserName = "other", DisplayCurrencyId = currency.Id });
        context.Users.Add(new Domain.QlarissaUser { Id = Reviewer, UserName = "reviewer", DisplayCurrencyId = currency.Id });
        var stock = new Stock
        {
            Exchange = new Exchange { Name = "NMS name", ShortName = "NMS" },
            CurrencyId = currency.Id,
            Symbol = "AAA",
            Name = "Alpha Inc.",
            ShortName = "Alpha",
        };
        context.Add(stock);
        await context.SaveChangesAsync();
        return stock.Id;
    }

    /// <summary>
    /// Seeds the stored history the correction tests approve against: a daily price on <see cref="PriceDate"/> (the one
    /// <see cref="OpenDailyPriceRequestAsync"/> reports) and on the two days before, a payout of 2 on the first day, and the
    /// last stored day.
    /// </summary>
    private async Task SeedHistoryAsync(int securityId)
    {
        await using var context = NewContext();
        foreach (var date in new[] { PriceDate.AddDays(-2), PriceDate.AddDays(-1) })
            context.DailyPrices.Add(new StoredRows.DailyPrice { SecurityId = securityId, Date = date, Open = 100, High = 100, Low = 100, Close = 100, Average = 100 });
        var stored = StoredPrice();
        context.DailyPrices.Add(new StoredRows.DailyPrice
        {
            SecurityId = securityId, Date = stored.Date, Open = stored.Open, High = stored.High, Low = stored.Low, Close = stored.Close, Average = stored.Average,
        });
        context.Add(new StoredRows.DividendPayout { SecurityId = securityId, PayoutDate = PriceDate.AddDays(-2), PayoutAmount = 2 });
        await context.SaveChangesAsync();
        await context.Set<Qlarissa.Infrastructure.DB.Entities.Base.PubliclyTradedSecurityBase>()
            .Where(security => security.Id == securityId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(security => security.PriceHistoryLastDataPointDate, PriceDate));
    }

    /// <summary>Loads the request in a fresh context, approves the revision and applies it in one transaction.</summary>
    private async Task<Result> ApproveAsync(int requestId, int revisionNumber, DateTime at, string? message = null)
    {
        await using var context = NewContext();
        var repository = NewRepository(context);
        var request = (await repository.GetAsync(requestId, default))!;
        Assert.True(DataCorrectionRules.Approve(request, Reviewer, isReviewer: true, revisionNumber, message, at).IsSuccess);
        return await repository.SaveApprovalAsync(request, stored => DataCorrectionApplier.Apply(request, revisionNumber, stored), default);
    }

    private async Task<List<(DateOnly Date, double Average)>> StoredPricesAsync(int securityId)
    {
        await using var context = NewContext();
        return (await context.DailyPrices.Where(price => price.SecurityId == securityId).OrderBy(price => price.Date).ToListAsync())
            .Select(price => (price.Date, price.Average)).ToList();
    }

    private async Task<int> OpenDailyPriceRequestAsync(int securityId)
    {
        var request = new DailyPriceCorrectionRequest { SecurityId = securityId };
        Assert.True(DataCorrectionRules.Open(
            request, Requester, StoredPrice(), CorrectionOperation.Update, RequestersFix(), "Average is wrong", OpenedAt).IsSuccess);

        await using var context = NewContext();
        Assert.True((await NewRepository(context).SaveAsync(request, default)).IsSuccess);
        Assert.NotEqual(0, request.Id);
        return request.Id;
    }

    /// <summary>Loads the request in a fresh context, applies the change and saves it.</summary>
    private async Task<Result> ChangeAsync<TRequest>(int requestId, Func<TRequest, ResultBase> change)
        where TRequest : SecurityDataCorrectionRequest
    {
        await using var context = NewContext();
        var repository = NewRepository(context);
        var request = Assert.IsType<TRequest>(await repository.GetAsync(requestId, default));
        Assert.True(change(request).IsSuccess);
        return await repository.SaveAsync(request, default);
    }

    private async Task<SecurityDataCorrectionRequest> LoadAsync(int requestId)
    {
        await using var context = NewContext();
        return (await NewRepository(context).GetAsync(requestId, default))!;
    }

    [Fact]
    public async Task Save_RoundTripsTheWholeRequestWithCopiedSnapshots()
    {
        if (!LocalDbAvailable) return;
        var securityId = await SeedAsync();
        await SeedHistoryAsync(securityId);
        var requestId = await OpenDailyPriceRequestAsync(securityId);

        var later = OpenedAt.AddHours(1);
        var saveResult = await ChangeAsync<DailyPriceCorrectionRequest>(requestId, request =>
        {
            DataCorrectionRules.AddMessage(request, OtherUser, "Confirmed by another source", later);
            DataCorrectionRules.AddRevision(request, Reviewer, isReviewer: true, CorrectionOperation.Delete, proposedData: null, later);
            DataCorrectionRules.AddUpvote(request, OtherUser, later);
            return DataCorrectionRules.SetFixCandidate(request, Reviewer, isReviewer: true, revisionNumber: 1, later);
        });
        Assert.True(saveResult.IsSuccess);
        Assert.True((await ApproveAsync(requestId, 1, later.AddMinutes(1), "Fixed")).IsSuccess);

        var stored = Assert.IsType<DailyPriceCorrectionRequest>(await LoadAsync(requestId));
        Assert.Equal((securityId, Requester, OpenedAt, DateTimeKind.Utc), (stored.SecurityId, stored.RequestedByUserId, stored.OpenedAt, stored.OpenedAt.Kind));
        Assert.Equal((CorrectionStatus.Approved, 1, 1, Reviewer), (stored.Status, stored.ApprovedRevisionNumber, stored.FixCandidateRevisionNumber, stored.ClosedByUserId));
        Assert.Equal(later.AddMinutes(1), stored.LastActivityByOthersAt);
        Assert.Equal(9.2, stored.Original!.Average);
        Assert.Equal([9.2, 9.2], stored.Revisions.Select(revision => revision.BaseData!.Average));
        Assert.Equal(PriceDate, stored.Original.Date);
        Assert.Equal(PriceDate, stored.DataPointDate);

        Assert.Equal([1, 2], stored.Revisions.Select(revision => revision.Number));
        Assert.Equal((Requester, CorrectionOperation.Update, 10.5), (stored.Revisions[0].AuthorUserId, stored.Revisions[0].Operation, stored.Revisions[0].ProposedData!.Average));
        Assert.Equal((Reviewer, CorrectionOperation.Delete), (stored.Revisions[1].AuthorUserId, stored.Revisions[1].Operation));
        Assert.Null(stored.Revisions[1].ProposedData);
        Assert.All(stored.Revisions, revision => Assert.NotEqual(0, revision.Id));

        Assert.Equal(["Average is wrong", "Confirmed by another source", "Fixed"], stored.Messages.Select(message => message.Text));
        Assert.Equal(OtherUser, Assert.Single(stored.Upvotes).UserId);
    }

    [Fact]
    public async Task Save_StoresMissingOriginalAsNull_AndKeepsTheKindsApart()
    {
        if (!LocalDbAvailable) return;
        var securityId = await SeedAsync();
        var split = new SplitCorrectionRequest { SecurityId = securityId };
        var payout = new DividendPayoutCorrectionRequest { SecurityId = securityId };
        DataCorrectionRules.Open(split, Requester, original: null, CorrectionOperation.Add, new Split { Date = PriceDate, SplitRatio = 4 }, "Split missing", OpenedAt);
        DataCorrectionRules.Open(payout, Requester, new DividendPayout { Id = 77, PayoutDate = PriceDate, PayoutAmount = 1 },
            CorrectionOperation.Update, new DividendPayout { PayoutDate = PriceDate, PayoutAmount = 1.25 }, "Wrong amount", OpenedAt);
        await using (var context = NewContext())
        {
            var repository = NewRepository(context);
            Assert.True((await repository.SaveAsync(split, default)).IsSuccess);
            Assert.True((await repository.SaveAsync(payout, default)).IsSuccess);
        }

        var storedSplit = Assert.IsType<SplitCorrectionRequest>(await LoadAsync(split.Id));
        var storedPayout = Assert.IsType<DividendPayoutCorrectionRequest>(await LoadAsync(payout.Id));

        Assert.Null(storedSplit.Original);
        Assert.Equal(4, storedSplit.Revisions.Single().ProposedData!.SplitRatio);
        Assert.Equal(1, storedPayout.Original!.PayoutAmount);
        Assert.Equal(0, storedPayout.Original.Id);
        Assert.Equal(1.25, storedPayout.Revisions.Single().ProposedData!.PayoutAmount);
    }

    [Fact]
    public async Task Save_AfterSomeoneElseAddedARevision_FailsWithConflictAndKeepsTheirChange()
    {
        if (!LocalDbAvailable) return;
        var requestId = await OpenDailyPriceRequestAsync(await SeedAsync());
        var later = OpenedAt.AddHours(1);

        await using var reviewerContext = NewContext();
        var reviewerRepository = NewRepository(reviewerContext);
        var reviewersCopy = (await reviewerRepository.GetAsync(requestId, default))!;

        var revisionResult = await ChangeAsync<DailyPriceCorrectionRequest>(requestId,
            request => DataCorrectionRules.AddRevision(request, Requester, isReviewer: false, CorrectionOperation.Delete, proposedData: null, later));
        Assert.True(revisionResult.IsSuccess);

        Assert.True(DataCorrectionRules.Reject(reviewersCopy, Reviewer, isReviewer: true, "Data is correct", later).IsSuccess);
        var rejectResult = await reviewerRepository.SaveAsync(reviewersCopy, default);

        Assert.True(rejectResult.HasError<ConflictError>());
        var stored = await LoadAsync(requestId);
        Assert.Equal(CorrectionStatus.Pending, stored.Status);
        Assert.Equal(2, ((DailyPriceCorrectionRequest)stored).Revisions.Count);
    }

    /// <summary>Loads the request in a fresh context and posts the message the way the manager does.</summary>
    private async Task<Result> PostMessageAsync(int requestId, string userId, string text, DateTime postedAt)
    {
        await using var context = NewContext();
        var repository = NewRepository(context);
        var request = (await repository.GetAsync(requestId, default))!;
        var messageResult = DataCorrectionRules.AddMessage(request, userId, text, postedAt);
        Assert.True(messageResult.IsSuccess);
        var saveResult = await repository.AddMessageAsync(request, messageResult.Value, default);
        if (saveResult.IsSuccess)
            Assert.NotEqual(0, messageResult.Value.Id);
        return saveResult;
    }

    [Fact]
    public async Task AddMessage_ConcurrentPosts_AreAllStoredAndActivityOnlyMovesForward()
    {
        if (!LocalDbAvailable) return;
        var requestId = await OpenDailyPriceRequestAsync(await SeedAsync());

        // Both copies are loaded before either message is stored.
        await using var firstContext = NewContext();
        await using var secondContext = NewContext();
        var firstRepository = NewRepository(firstContext);
        var secondRepository = NewRepository(secondContext);
        var firstCopy = (await firstRepository.GetAsync(requestId, default))!;
        var secondCopy = (await secondRepository.GetAsync(requestId, default))!;
        var laterMessage = DataCorrectionRules.AddMessage(firstCopy, OtherUser, "Second", OpenedAt.AddHours(2)).Value;
        var earlierMessage = DataCorrectionRules.AddMessage(secondCopy, Requester, "First", OpenedAt.AddHours(1)).Value;

        Assert.True((await firstRepository.AddMessageAsync(firstCopy, laterMessage, default)).IsSuccess);
        Assert.True((await secondRepository.AddMessageAsync(secondCopy, earlierMessage, default)).IsSuccess);

        var stored = await LoadAsync(requestId);
        Assert.Equal(["Average is wrong", "First", "Second"], stored.Messages.Select(message => message.Text));
        Assert.Equal((OpenedAt.AddHours(2), OtherUser), (stored.LastActivityAt, stored.LastActivityByUserId));
        Assert.Equal(OpenedAt.AddHours(2), stored.LastActivityByOthersAt);
    }

    [Fact]
    public async Task AddMessage_WhileAReviewerDecides_DoesNotMakeTheDecisionFail()
    {
        if (!LocalDbAvailable) return;
        var requestId = await OpenDailyPriceRequestAsync(await SeedAsync());

        await using var reviewerContext = NewContext();
        var reviewerRepository = NewRepository(reviewerContext);
        var reviewersCopy = (await reviewerRepository.GetAsync(requestId, default))!;

        Assert.True((await PostMessageAsync(requestId, OtherUser, "Please also check the close", OpenedAt.AddHours(1))).IsSuccess);

        Assert.True(DataCorrectionRules.Reject(reviewersCopy, Reviewer, isReviewer: true, "Data is correct", OpenedAt.AddHours(2)).IsSuccess);
        Assert.True((await reviewerRepository.SaveAsync(reviewersCopy, default)).IsSuccess);

        var stored = await LoadAsync(requestId);
        Assert.Equal(CorrectionStatus.Rejected, stored.Status);
        Assert.Equal(["Average is wrong", "Please also check the close", "Data is correct"], stored.Messages.Select(message => message.Text));
        Assert.Equal((OpenedAt.AddHours(2), Reviewer), (stored.LastActivityAt, stored.LastActivityByUserId));
    }

    [Fact]
    public async Task AddMessage_WhileOthersReviseAndSetTheFixCandidate_DoesNotMakeThemFailOrChangeTheRowVersion()
    {
        if (!LocalDbAvailable) return;
        var requestId = await OpenDailyPriceRequestAsync(await SeedAsync());

        await using var requesterContext = NewContext();
        var requesterRepository = NewRepository(requesterContext);
        var requestersCopy = (await requesterRepository.GetAsync(requestId, default))!;
        var rowVersionBefore = await ReadRowVersionAsync(requestId);

        Assert.True((await PostMessageAsync(requestId, OtherUser, "Close looks wrong too", OpenedAt.AddHours(1))).IsSuccess);
        Assert.Equal(rowVersionBefore, await ReadRowVersionAsync(requestId));

        // Both copies were loaded before the message was posted.
        Assert.True(DataCorrectionRules.AddRevision(
            (DailyPriceCorrectionRequest)requestersCopy, Requester, isReviewer: false, CorrectionOperation.Delete, proposedData: null, OpenedAt.AddHours(2)).IsSuccess);
        Assert.True((await requesterRepository.SaveAsync(requestersCopy, default)).IsSuccess);

        await using var reviewerContext = NewContext();
        var reviewerRepository = NewRepository(reviewerContext);
        var reviewersCopy = (await reviewerRepository.GetAsync(requestId, default))!;
        Assert.True((await PostMessageAsync(requestId, OtherUser, "Thanks", OpenedAt.AddHours(3))).IsSuccess);
        Assert.True(DataCorrectionRules.SetFixCandidate(reviewersCopy, Reviewer, isReviewer: true, revisionNumber: 2, OpenedAt.AddHours(4)).IsSuccess);
        Assert.True((await reviewerRepository.SaveAsync(reviewersCopy, default)).IsSuccess);

        var stored = Assert.IsType<DailyPriceCorrectionRequest>(await LoadAsync(requestId));
        Assert.Equal(2, stored.Revisions.Count);
        Assert.Equal(2, stored.FixCandidateRevisionNumber);
        Assert.Equal(["Average is wrong", "Close looks wrong too", "Thanks"], stored.Messages.Select(message => message.Text));
        Assert.Equal((OpenedAt.AddHours(4), Reviewer), (stored.LastActivityAt, stored.LastActivityByUserId));
    }

    [Fact]
    public async Task Save_TwoRevisionsBasedOnTheSameState_SecondFailsWithConflict()
    {
        if (!LocalDbAvailable) return;
        var requestId = await OpenDailyPriceRequestAsync(await SeedAsync());

        await using var reviewerContext = NewContext();
        var reviewerRepository = NewRepository(reviewerContext);
        var reviewersCopy = Assert.IsType<DailyPriceCorrectionRequest>(await reviewerRepository.GetAsync(requestId, default));

        var requesterResult = await ChangeAsync<DailyPriceCorrectionRequest>(requestId,
            request => DataCorrectionRules.AddRevision(request, Requester, isReviewer: false, CorrectionOperation.Delete, proposedData: null, OpenedAt.AddHours(1)));
        Assert.True(requesterResult.IsSuccess);

        var reviewersFix = RequestersFix();
        reviewersFix.Average = 10.4;
        Assert.True(DataCorrectionRules.AddRevision(
            reviewersCopy, Reviewer, isReviewer: true, CorrectionOperation.Update, reviewersFix, OpenedAt.AddHours(2)).IsSuccess);

        Assert.True((await reviewerRepository.SaveAsync(reviewersCopy, default)).HasError<ConflictError>());
        var stored = Assert.IsType<DailyPriceCorrectionRequest>(await LoadAsync(requestId));
        Assert.Equal([Requester, Requester], stored.Revisions.Select(revision => revision.AuthorUserId));
        Assert.Equal(CorrectionOperation.Delete, stored.Revisions[1].Operation);
    }

    private async Task<byte[]> ReadRowVersionAsync(int requestId)
    {
        await using var context = NewContext();
        return await context.SecurityDataCorrectionRequests
            .Where(request => request.Id == requestId)
            .Select(request => request.RowVersion)
            .SingleAsync();
    }

    [Fact]
    public async Task AddMessage_AfterTheRequestWasClosed_FailsWithConflict()
    {
        if (!LocalDbAvailable) return;
        var requestId = await OpenDailyPriceRequestAsync(await SeedAsync());

        await using var context = NewContext();
        var repository = NewRepository(context);
        var staleCopy = (await repository.GetAsync(requestId, default))!;
        var message = DataCorrectionRules.AddMessage(staleCopy, OtherUser, "Too late", OpenedAt.AddHours(2)).Value;

        var withdrawResult = await ChangeAsync<DailyPriceCorrectionRequest>(requestId,
            request => DataCorrectionRules.Withdraw(request, Requester, message: null, OpenedAt.AddHours(1)));
        Assert.True(withdrawResult.IsSuccess);

        Assert.True((await repository.AddMessageAsync(staleCopy, message, default)).HasError<ConflictError>());
        Assert.Single((await LoadAsync(requestId)).Messages);
    }

    [Fact]
    public async Task DeleteUserData_RemovesTheirMessagesAndUpvotes_KeepsTheirProposals_AndAllowsDeletingTheUser()
    {
        if (!LocalDbAvailable) return;
        var securityId = await SeedAsync();
        await SeedHistoryAsync(securityId);
        var requestId = await OpenDailyPriceRequestAsync(securityId);
        await PostMessageAsync(requestId, OtherUser, "Same here", OpenedAt.AddHours(1));
        await ChangeAsync<DailyPriceCorrectionRequest>(requestId, request =>
        {
            DataCorrectionRules.AddUpvote(request, OtherUser, OpenedAt.AddHours(1));
            return DataCorrectionRules.AddRevision(request, Reviewer, isReviewer: true, CorrectionOperation.Delete, proposedData: null, OpenedAt.AddHours(2));
        });
        await PostMessageAsync(requestId, OtherUser, "Still wrong", OpenedAt.AddHours(2.5));
        await using (var context = NewContext())
            await NewRepository(context).MarkSeenAsync(requestId, Requester, OpenedAt.AddHours(3), default);

        foreach (var userId in new[] { Requester, OtherUser })
        {
            await using var context = NewContext();
            await using var transaction = await context.Database.BeginTransactionAsync();
            await NewRepository(context).DeleteUserDataAsync(userId, default);
            await context.Users.Where(user => user.Id == userId).ExecuteDeleteAsync();
            await transaction.CommitAsync();
        }

        var stored = Assert.IsType<DailyPriceCorrectionRequest>(await LoadAsync(requestId));
        Assert.Null(stored.RequestedByUserId);
        Assert.Equal((OpenedAt.AddHours(2.5), (string?)null), (stored.LastActivityAt, stored.LastActivityByUserId));
        Assert.Equal(CorrectionStatus.Pending, stored.Status);
        Assert.Empty(stored.Messages);
        Assert.Empty(stored.Upvotes);
        Assert.Equal([null, Reviewer], stored.Revisions.Select(revision => revision.AuthorUserId));
        Assert.True(stored.Revisions[0].IsByRequester);
        await using (var context = NewContext())
            Assert.Empty(await context.SecurityDataCorrectionSeenStates.ToListAsync());

        // The requester's own proposal is still recognized as such, so approving it is not "approved with changes".
        var approveResult = await ApproveAsync(requestId, 1, OpenedAt.AddHours(4));
        Assert.True(approveResult.IsSuccess);
        Assert.Equal(CorrectionStatus.Approved, (await LoadAsync(requestId)).Status);

        await using (var context = NewContext())
        {
            var summary = Assert.Single(await NewRepository(context).GetSummariesAsync(Reviewer, default));
            Assert.Null(summary.RequestedByUserId);
            Assert.Null(summary.RequesterDisplayName);
        }
    }

    [Fact]
    public async Task Save_SameUpvoteTwiceAtTheSameTime_StoresItOnceAndReportsAConflict()
    {
        if (!LocalDbAvailable) return;
        var requestId = await OpenDailyPriceRequestAsync(await SeedAsync());

        await using var firstContext = NewContext();
        await using var secondContext = NewContext();
        var firstRepository = NewRepository(firstContext);
        var secondRepository = NewRepository(secondContext);
        var firstCopy = (await firstRepository.GetAsync(requestId, default))!;
        var secondCopy = (await secondRepository.GetAsync(requestId, default))!;
        DataCorrectionRules.AddUpvote(firstCopy, OtherUser, OpenedAt);
        DataCorrectionRules.AddUpvote(secondCopy, OtherUser, OpenedAt);

        Assert.True((await firstRepository.SaveAsync(firstCopy, default)).IsSuccess);
        Assert.True((await secondRepository.SaveAsync(secondCopy, default)).HasError<ConflictError>());
        Assert.Single((await LoadAsync(requestId)).Upvotes);

        var removeResult = await ChangeAsync<DailyPriceCorrectionRequest>(requestId, request => DataCorrectionRules.RemoveUpvote(request, OtherUser));
        Assert.True(removeResult.IsSuccess);
        Assert.Empty((await LoadAsync(requestId)).Upvotes);
    }

    [Fact]
    public async Task UpdatedRequests_AreTheRequestersOwnWithActivityByOthersSinceTheyLastViewedThem()
    {
        if (!LocalDbAvailable) return;
        var requestId = await OpenDailyPriceRequestAsync(await SeedAsync());

        async Task<IReadOnlyList<int>> UpdatedIdsAsync(string userId)
        {
            await using var context = NewContext();
            return await NewRepository(context).GetUpdatedRequestIdsAsync(userId, default);
        }

        async Task MarkSeenAsync(string userId, DateTime seenAt)
        {
            await using var context = NewContext();
            await NewRepository(context).MarkSeenAsync(requestId, userId, seenAt, default);
        }

        // A freshly opened request has only the requester's own activity.
        Assert.Empty(await UpdatedIdsAsync(Requester));

        await ChangeAsync<DailyPriceCorrectionRequest>(requestId,
            request => DataCorrectionRules.AddMessage(request, OtherUser, "Same here", OpenedAt.AddHours(1)));
        Assert.Equal([requestId], await UpdatedIdsAsync(Requester));
        Assert.Empty(await UpdatedIdsAsync(OtherUser));

        await MarkSeenAsync(Requester, OpenedAt.AddHours(2));
        await MarkSeenAsync(Requester, OpenedAt.AddMinutes(30)); // an older view must not move the seen time back
        Assert.Empty(await UpdatedIdsAsync(Requester));

        await ChangeAsync<DailyPriceCorrectionRequest>(requestId, request => DataCorrectionRules.AddUpvote(request, Reviewer, OpenedAt.AddHours(3)));
        Assert.Empty(await UpdatedIdsAsync(Requester));

        // Activity by someone else stays an update even if the requester acts afterwards; only a newer view clears it.
        await ChangeAsync<DailyPriceCorrectionRequest>(requestId,
            request => DataCorrectionRules.SetFixCandidate(request, Reviewer, isReviewer: true, revisionNumber: 1, OpenedAt.AddHours(4)));
        await ChangeAsync<DailyPriceCorrectionRequest>(requestId,
            request => DataCorrectionRules.AddMessage(request, Requester, "Thanks for looking", OpenedAt.AddHours(5)));
        Assert.Equal([requestId], await UpdatedIdsAsync(Requester));
        await MarkSeenAsync(Requester, OpenedAt.AddHours(6));
        Assert.Empty(await UpdatedIdsAsync(Requester));

        await ChangeAsync<DailyPriceCorrectionRequest>(requestId,
            request => DataCorrectionRules.Reject(request, Reviewer, isReviewer: true, "Data is correct", OpenedAt.AddHours(7)));
        Assert.Equal([requestId], await UpdatedIdsAsync(Requester));
    }

    [Fact]
    public async Task UnseenPendingRequests_ArePendingRequestsOfOthersTheUserHasNotViewed()
    {
        if (!LocalDbAvailable) return;
        var securityId = await SeedAsync();
        var viewedRequestId = await OpenDailyPriceRequestAsync(securityId);
        var closedRequestId = await OpenDailyPriceRequestAsync(securityId);
        var unseenRequestId = await OpenDailyPriceRequestAsync(securityId);

        async Task<IReadOnlyList<int>> UnseenIdsAsync(string userId)
        {
            await using var context = NewContext();
            return await NewRepository(context).GetUnseenPendingRequestIdsAsync(userId, default);
        }

        Assert.Empty(await UnseenIdsAsync(Requester));
        Assert.Equal([viewedRequestId, closedRequestId, unseenRequestId], await UnseenIdsAsync(Reviewer));

        await using (var context = NewContext())
        {
            await NewRepository(context).MarkSeenAsync(viewedRequestId, Reviewer, OpenedAt.AddHours(1), default);
        }
        await ChangeAsync<DailyPriceCorrectionRequest>(closedRequestId,
            request => DataCorrectionRules.Withdraw(request, Requester, "Never mind", OpenedAt.AddHours(1)));

        Assert.Equal([unseenRequestId], await UnseenIdsAsync(Reviewer));
        Assert.Equal([viewedRequestId, unseenRequestId], await UnseenIdsAsync(OtherUser));
    }

    [Fact]
    public async Task ListStamp_ChangesWithNewRequestsAndActivity()
    {
        if (!LocalDbAvailable) return;
        var securityId = await SeedAsync();

        async Task<DataCorrectionListStamp> StampAsync()
        {
            await using var context = NewContext();
            return await NewRepository(context).GetListStampAsync(default);
        }

        var empty = await StampAsync();
        Assert.Equal(0, empty.RequestCount);
        Assert.Null(empty.LastActivityAt);

        var requestId = await OpenDailyPriceRequestAsync(securityId);
        var opened = await StampAsync();
        Assert.Equal(1, opened.RequestCount);
        Assert.Equal(OpenedAt, opened.LastActivityAt);
        Assert.Equal(DateTimeKind.Utc, opened.LastActivityAt!.Value.Kind);

        await ChangeAsync<DailyPriceCorrectionRequest>(requestId,
            request => DataCorrectionRules.AddMessage(request, OtherUser, "Same here", OpenedAt.AddHours(1)));
        Assert.Equal(OpenedAt.AddHours(1), (await StampAsync()).LastActivityAt);
    }

    [Fact]
    public async Task Summaries_DescribeEachRequestFromTheViewOfTheCurrentUser()
    {
        if (!LocalDbAvailable) return;
        var requestId = await OpenDailyPriceRequestAsync(await SeedAsync());
        await ChangeAsync<DailyPriceCorrectionRequest>(requestId, request =>
        {
            DataCorrectionRules.AddRevision(request, Reviewer, isReviewer: true, CorrectionOperation.Delete, proposedData: null, OpenedAt.AddHours(1));
            return DataCorrectionRules.AddUpvote(request, OtherUser, OpenedAt.AddHours(1));
        });

        await using var context = NewContext();
        var repository = NewRepository(context);
        var requestersView = Assert.Single(await repository.GetSummariesAsync(Requester, default));
        var othersView = Assert.Single(await repository.GetSummariesAsync(OtherUser, default));

        Assert.Equal((requestId, CorrectionDataKind.DailyPrice, CorrectionOperation.Delete, CorrectionStatus.Pending, PriceDate),
            (requestersView.Id, requestersView.Kind, requestersView.Operation, requestersView.Status, requestersView.DataPointDate));
        Assert.Equal(("Alpha Inc.", "AAA", "Rita Requester"), (requestersView.SecurityName, requestersView.SecuritySymbol, requestersView.RequesterDisplayName));
        Assert.Equal((1, 1, OpenedAt.AddHours(1), DateTimeKind.Utc),
            (requestersView.UpvoteCount, requestersView.MessageCount, requestersView.LastActivityAt, requestersView.LastActivityAt.Kind));
        Assert.True(requestersView.HasUpdates);
        Assert.False(requestersView.HasUpvoted);
        Assert.False(othersView.HasUpdates);
        Assert.True(othersView.HasUpvoted);
    }

    [Fact]
    public async Task Save_ExistingRequestThatWasNotLoadedFromThisRepository_Throws()
    {
        if (!LocalDbAvailable) return;
        var requestId = await OpenDailyPriceRequestAsync(await SeedAsync());
        var request = await LoadAsync(requestId);

        await using var context = NewContext();
        await Assert.ThrowsAsync<InvalidOperationException>(() => NewRepository(context).SaveAsync(request, default));
    }

    [Fact]
    public async Task GetDisplayNames_FallsBackToUserNameAndLeavesOutUnknownUsers()
    {
        if (!LocalDbAvailable) return;
        await SeedAsync();

        await using var context = NewContext();
        var userManager = new Moq.Mock<Microsoft.AspNetCore.Identity.UserManager<Domain.QlarissaUser>>(
            Moq.Mock.Of<Microsoft.AspNetCore.Identity.IUserStore<Domain.QlarissaUser>>(), null!, null!, null!, null!, null!, null!, null!, null!);
        var userRepository = new UserRepository(userManager.Object, context, Moq.Mock.Of<Application.Repositories.IWatchlistRepository>());

        var names = await userRepository.GetDisplayNamesAsync([Requester, OtherUser, "deleted-user"], default);

        Assert.Equal(2, names.Count);
        Assert.Equal("Rita Requester", names[Requester]);
        Assert.Equal("other", names[OtherUser]);
    }

    [Fact]
    public async Task Approve_UpdatesTheStoredDailyPrice_ClosesTheRequest_AndInvalidatesTheSecurityCache()
    {
        if (!LocalDbAvailable) return;
        var securityId = await SeedAsync();
        await SeedHistoryAsync(securityId);
        var requestId = await OpenDailyPriceRequestAsync(securityId);
        await _cache.SetAsync("cached-security", "stale", tags: [Tag.Security(securityId)]);
        await _cache.SetAsync("other-security", "kept", tags: [Tag.Security(securityId + 1)]);

        Assert.True((await ApproveAsync(requestId, 1, OpenedAt.AddHours(1))).IsSuccess);

        Assert.Equal(10.5, (await StoredPricesAsync(securityId)).Single(price => price.Date == PriceDate).Average);
        var stored = await LoadAsync(requestId);
        Assert.Equal((CorrectionStatus.Approved, 1, OpenedAt.AddHours(1)), (stored.Status, stored.ApprovedRevisionNumber, stored.ClosedAt));
        Assert.False((await _cache.TryGetAsync<string>("cached-security")).HasValue);
        Assert.True((await _cache.TryGetAsync<string>("other-security")).HasValue);
    }

    [Fact]
    public async Task Approve_MovesAndDeletesDailyPricesByDate()
    {
        if (!LocalDbAvailable) return;
        var securityId = await SeedAsync();
        await SeedHistoryAsync(securityId);
        var moveId = await OpenDailyPriceRequestAsync(securityId);
        // Revision 2 moves the reported price two days back, onto the date of a stored price: not applicable.
        // Revision 3 deletes it instead.
        await ChangeAsync<DailyPriceCorrectionRequest>(moveId, request =>
        {
            var moved = RequestersFix();
            moved.Date = PriceDate.AddDays(-2);
            DataCorrectionRules.AddRevision(request, Reviewer, isReviewer: true, CorrectionOperation.Update, moved, OpenedAt.AddMinutes(1));
            return DataCorrectionRules.AddRevision(request, Reviewer, isReviewer: true, CorrectionOperation.Delete, null, OpenedAt.AddMinutes(2));
        });

        Assert.True((await ApproveAsync(moveId, 2, OpenedAt.AddHours(1))).HasError<ConflictError>());
        Assert.Equal(3, (await StoredPricesAsync(securityId)).Count);
        Assert.Equal(CorrectionStatus.Pending, (await LoadAsync(moveId)).Status);

        Assert.True((await ApproveAsync(moveId, 3, OpenedAt.AddHours(1))).IsSuccess);
        Assert.Equal([PriceDate.AddDays(-2), PriceDate.AddDays(-1)], (await StoredPricesAsync(securityId)).Select(price => price.Date));
        Assert.Equal(CorrectionStatus.ApprovedWithChanges, (await LoadAsync(moveId)).Status);
    }

    [Fact]
    public async Task Approve_OfAMovedDailyPrice_ChangesTheDateOfTheStoredRow()
    {
        if (!LocalDbAvailable) return;
        var securityId = await SeedAsync();
        await SeedHistoryAsync(securityId);
        var request = new DailyPriceCorrectionRequest { SecurityId = securityId };
        var moved = RequestersFix();
        moved.Date = PriceDate.AddDays(-3);
        Assert.True(DataCorrectionRules.Open(request, Requester, StoredPrice(), CorrectionOperation.Update, moved, "Wrong day", OpenedAt).IsSuccess);
        await using (var context = NewContext())
            Assert.True((await NewRepository(context).SaveAsync(request, default)).IsSuccess);

        Assert.True((await ApproveAsync(request.Id, 1, OpenedAt.AddHours(1))).IsSuccess);

        Assert.Equal([(PriceDate.AddDays(-3), 10.5), (PriceDate.AddDays(-2), 100), (PriceDate.AddDays(-1), 100)], await StoredPricesAsync(securityId));
    }

    [Fact]
    public async Task Approve_OfAnAddedSplit_DividesTheEarlierPricesAndPayouts()
    {
        if (!LocalDbAvailable) return;
        var securityId = await SeedAsync();
        await SeedHistoryAsync(securityId);
        var request = new SplitCorrectionRequest { SecurityId = securityId };
        Assert.True(DataCorrectionRules.Open(request, Requester, null, CorrectionOperation.Add, new Split { Date = PriceDate.AddDays(-1), SplitRatio = 4 }, "Missing split", OpenedAt).IsSuccess);
        await using (var context = NewContext())
            Assert.True((await NewRepository(context).SaveAsync(request, default)).IsSuccess);

        Assert.True((await ApproveAsync(request.Id, 1, OpenedAt.AddHours(1))).IsSuccess);

        Assert.Equal([(PriceDate.AddDays(-2), 25), (PriceDate.AddDays(-1), 100), (PriceDate, 9.2)], await StoredPricesAsync(securityId));
        await using (var context = NewContext())
        {
            Assert.Equal(0.5, (await context.Set<StoredRows.DividendPayout>().SingleAsync(payout => payout.SecurityId == securityId)).PayoutAmount);
            var split = await context.Set<StoredRows.Split>().SingleAsync(split => split.SecurityId == securityId);
            Assert.Equal((PriceDate.AddDays(-1), 4.0), (split.Date, split.SplitRatio));
        }
    }

    [Fact]
    public async Task Approve_TwiceAtTheSameTime_AppliesTheCorrectionOnce_AndReportsAConflict()
    {
        if (!LocalDbAvailable) return;
        var securityId = await SeedAsync();
        await SeedHistoryAsync(securityId);
        var request = new SplitCorrectionRequest { SecurityId = securityId };
        Assert.True(DataCorrectionRules.Open(request, Requester, null, CorrectionOperation.Add, new Split { Date = PriceDate, SplitRatio = 2 }, "Missing split", OpenedAt).IsSuccess);
        await using (var context = NewContext())
            Assert.True((await NewRepository(context).SaveAsync(request, default)).IsSuccess);

        // Both reviewers load the pending request before either approval is stored.
        await using var firstContext = NewContext();
        await using var secondContext = NewContext();
        var firstRepository = NewRepository(firstContext);
        var secondRepository = NewRepository(secondContext);
        var firstCopy = (await firstRepository.GetAsync(request.Id, default))!;
        var secondCopy = (await secondRepository.GetAsync(request.Id, default))!;
        Assert.True(DataCorrectionRules.Approve(firstCopy, Reviewer, isReviewer: true, 1, null, OpenedAt.AddHours(1)).IsSuccess);
        Assert.True(DataCorrectionRules.Approve(secondCopy, OtherUser, isReviewer: true, 1, null, OpenedAt.AddHours(1)).IsSuccess);

        var results = await Task.WhenAll(
            Task.Run(() => firstRepository.SaveApprovalAsync(firstCopy, stored => DataCorrectionApplier.Apply(firstCopy, 1, stored), default)),
            Task.Run(() => secondRepository.SaveApprovalAsync(secondCopy, stored => DataCorrectionApplier.Apply(secondCopy, 1, stored), default)));

        Assert.Single(results, result => result.IsSuccess);
        Assert.Single(results, result => result.HasError<ConflictError>());
        // Divided by the ratio exactly once.
        Assert.Equal([(PriceDate.AddDays(-2), 50), (PriceDate.AddDays(-1), 50), (PriceDate, 9.2)], await StoredPricesAsync(securityId));
        await using (var context = NewContext())
            Assert.Single(await context.Set<StoredRows.Split>().Where(split => split.SecurityId == securityId).ToListAsync());
        Assert.Equal(CorrectionStatus.Approved, (await LoadAsync(request.Id)).Status);
    }

    [Fact]
    public async Task Approve_WhenTheStoredDataChangedSinceTheRequestWasOpened_FailsAndChangesNothing()
    {
        if (!LocalDbAvailable) return;
        var securityId = await SeedAsync();
        await SeedHistoryAsync(securityId);
        var requestId = await OpenDailyPriceRequestAsync(securityId);
        await using (var context = NewContext())
            await context.DailyPrices.Where(price => price.SecurityId == securityId && price.Date == PriceDate)
                .ExecuteUpdateAsync(setters => setters.SetProperty(price => price.Average, 4.6));

        var result = await ApproveAsync(requestId, 1, OpenedAt.AddHours(1));

        Assert.True(result.HasError<ConflictError>());
        Assert.Equal(4.6, (await StoredPricesAsync(securityId)).Single(price => price.Date == PriceDate).Average);
        Assert.Equal(CorrectionStatus.Pending, (await LoadAsync(requestId)).Status);
    }

    [Fact]
    public async Task Approve_OfADateAfterTheLastStoredDay_FailsAndChangesNothing()
    {
        if (!LocalDbAvailable) return;
        var securityId = await SeedAsync();
        await SeedHistoryAsync(securityId);
        var request = new DailyPriceCorrectionRequest { SecurityId = securityId };
        var missing = RequestersFix();
        missing.Date = PriceDate.AddDays(1);
        Assert.True(DataCorrectionRules.Open(request, Requester, null, CorrectionOperation.Add, missing, "Missing day", OpenedAt).IsSuccess);
        await using (var context = NewContext())
            Assert.True((await NewRepository(context).SaveAsync(request, default)).IsSuccess);

        var result = await ApproveAsync(request.Id, 1, OpenedAt.AddHours(1));

        Assert.True(result.HasError<ValidationError>());
        Assert.Equal(3, (await StoredPricesAsync(securityId)).Count);
        Assert.Equal(CorrectionStatus.Pending, (await LoadAsync(request.Id)).Status);
    }

    [Fact]
    public async Task Save_OfAnApprovalWithoutApplyingIt_Throws()
    {
        if (!LocalDbAvailable) return;
        var requestId = await OpenDailyPriceRequestAsync(await SeedAsync());
        await using var context = NewContext();
        var repository = NewRepository(context);
        var request = (await repository.GetAsync(requestId, default))!;
        DataCorrectionRules.Approve(request, Reviewer, isReviewer: true, 1, null, OpenedAt.AddHours(1));

        await Assert.ThrowsAsync<InvalidOperationException>(() => repository.SaveAsync(request, default));
    }
}
