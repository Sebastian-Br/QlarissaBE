using FluentResults;
using Microsoft.EntityFrameworkCore;
using Qlarissa.Application;
using Qlarissa.Application.DataCorrection;
using Qlarissa.Application.Models;
using Qlarissa.Domain.Securities.DataCorrection;
using Qlarissa.Domain.Securities.MarketData;
using Qlarissa.Infrastructure.DB.Entities;
using Qlarissa.Infrastructure.DB.Repositories;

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

    private async Task<int> OpenDailyPriceRequestAsync(int securityId)
    {
        var request = new DailyPriceCorrectionRequest { SecurityId = securityId };
        Assert.True(DataCorrectionRules.Open(
            request, Requester, StoredPrice(), CorrectionOperation.Update, RequestersFix(), "Average is wrong", OpenedAt).IsSuccess);

        await using var context = NewContext();
        Assert.True((await new DataCorrectionRepository(context).SaveAsync(request, default)).IsSuccess);
        Assert.NotEqual(0, request.Id);
        return request.Id;
    }

    /// <summary>Loads the request in a fresh context, applies the change and saves it.</summary>
    private async Task<Result> ChangeAsync<TRequest>(int requestId, Func<TRequest, ResultBase> change)
        where TRequest : SecurityDataCorrectionRequest
    {
        await using var context = NewContext();
        var repository = new DataCorrectionRepository(context);
        var request = Assert.IsType<TRequest>(await repository.GetAsync(requestId, default));
        Assert.True(change(request).IsSuccess);
        return await repository.SaveAsync(request, default);
    }

    private async Task<SecurityDataCorrectionRequest> LoadAsync(int requestId)
    {
        await using var context = NewContext();
        return (await new DataCorrectionRepository(context).GetAsync(requestId, default))!;
    }

    [Fact]
    public async Task Save_RoundTripsTheWholeRequestWithCopiedSnapshots()
    {
        if (!LocalDbAvailable) return;
        var securityId = await SeedAsync();
        var requestId = await OpenDailyPriceRequestAsync(securityId);

        var later = OpenedAt.AddHours(1);
        var saveResult = await ChangeAsync<DailyPriceCorrectionRequest>(requestId, request =>
        {
            DataCorrectionRules.AddMessage(request, OtherUser, "Confirmed by another source", later);
            DataCorrectionRules.AddRevision(request, Reviewer, isReviewer: true, CorrectionOperation.Delete, proposedData: null, later);
            DataCorrectionRules.AddUpvote(request, OtherUser, later);
            DataCorrectionRules.SetFixCandidate(request, Reviewer, isReviewer: true, revisionNumber: 1, later);
            return DataCorrectionRules.Approve(request, Reviewer, isReviewer: true, revisionNumber: 1, "Fixed", later.AddMinutes(1));
        });
        Assert.True(saveResult.IsSuccess);

        var stored = Assert.IsType<DailyPriceCorrectionRequest>(await LoadAsync(requestId));
        Assert.Equal((securityId, Requester, OpenedAt, DateTimeKind.Utc), (stored.SecurityId, stored.RequestedByUserId, stored.OpenedAt, stored.OpenedAt.Kind));
        Assert.Equal((CorrectionStatus.Approved, 1, 1, Reviewer), (stored.Status, stored.ApprovedRevisionNumber, stored.FixCandidateRevisionNumber, stored.ClosedByUserId));
        Assert.Equal(later.AddMinutes(1), stored.LastActivityByOthersAt);
        Assert.Equal(9.2, stored.Original!.Average);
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
            var repository = new DataCorrectionRepository(context);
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
        var reviewerRepository = new DataCorrectionRepository(reviewerContext);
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
        var repository = new DataCorrectionRepository(context);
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
        var firstRepository = new DataCorrectionRepository(firstContext);
        var secondRepository = new DataCorrectionRepository(secondContext);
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
        var reviewerRepository = new DataCorrectionRepository(reviewerContext);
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
        var requesterRepository = new DataCorrectionRepository(requesterContext);
        var requestersCopy = (await requesterRepository.GetAsync(requestId, default))!;
        var rowVersionBefore = await ReadRowVersionAsync(requestId);

        Assert.True((await PostMessageAsync(requestId, OtherUser, "Close looks wrong too", OpenedAt.AddHours(1))).IsSuccess);
        Assert.Equal(rowVersionBefore, await ReadRowVersionAsync(requestId));

        // Both copies were loaded before the message was posted.
        Assert.True(DataCorrectionRules.AddRevision(
            (DailyPriceCorrectionRequest)requestersCopy, Requester, isReviewer: false, CorrectionOperation.Delete, proposedData: null, OpenedAt.AddHours(2)).IsSuccess);
        Assert.True((await requesterRepository.SaveAsync(requestersCopy, default)).IsSuccess);

        await using var reviewerContext = NewContext();
        var reviewerRepository = new DataCorrectionRepository(reviewerContext);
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
        var reviewerRepository = new DataCorrectionRepository(reviewerContext);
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
        var repository = new DataCorrectionRepository(context);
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
        var requestId = await OpenDailyPriceRequestAsync(await SeedAsync());
        await PostMessageAsync(requestId, OtherUser, "Same here", OpenedAt.AddHours(1));
        await ChangeAsync<DailyPriceCorrectionRequest>(requestId, request =>
        {
            DataCorrectionRules.AddUpvote(request, OtherUser, OpenedAt.AddHours(1));
            return DataCorrectionRules.AddRevision(request, Reviewer, isReviewer: true, CorrectionOperation.Delete, proposedData: null, OpenedAt.AddHours(2));
        });
        await PostMessageAsync(requestId, OtherUser, "Still wrong", OpenedAt.AddHours(2.5));
        await using (var context = NewContext())
            await new DataCorrectionRepository(context).MarkSeenAsync(requestId, Requester, OpenedAt.AddHours(3), default);

        foreach (var userId in new[] { Requester, OtherUser })
        {
            await using var context = NewContext();
            await using var transaction = await context.Database.BeginTransactionAsync();
            await new DataCorrectionRepository(context).DeleteUserDataAsync(userId, default);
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
        var approveResult = await ChangeAsync<DailyPriceCorrectionRequest>(requestId,
            request => DataCorrectionRules.Approve(request, Reviewer, isReviewer: true, revisionNumber: 1, message: null, OpenedAt.AddHours(4)));
        Assert.True(approveResult.IsSuccess);
        Assert.Equal(CorrectionStatus.Approved, (await LoadAsync(requestId)).Status);

        await using (var context = NewContext())
        {
            var summary = Assert.Single(await new DataCorrectionRepository(context).GetSummariesAsync(Reviewer, default));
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
        var firstRepository = new DataCorrectionRepository(firstContext);
        var secondRepository = new DataCorrectionRepository(secondContext);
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
            return await new DataCorrectionRepository(context).GetUpdatedRequestIdsAsync(userId, default);
        }

        async Task MarkSeenAsync(string userId, DateTime seenAt)
        {
            await using var context = NewContext();
            await new DataCorrectionRepository(context).MarkSeenAsync(requestId, userId, seenAt, default);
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
            return await new DataCorrectionRepository(context).GetUnseenPendingRequestIdsAsync(userId, default);
        }

        Assert.Empty(await UnseenIdsAsync(Requester));
        Assert.Equal([viewedRequestId, closedRequestId, unseenRequestId], await UnseenIdsAsync(Reviewer));

        await using (var context = NewContext())
        {
            await new DataCorrectionRepository(context).MarkSeenAsync(viewedRequestId, Reviewer, OpenedAt.AddHours(1), default);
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
            return await new DataCorrectionRepository(context).GetListStampAsync(default);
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
        var repository = new DataCorrectionRepository(context);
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
        await Assert.ThrowsAsync<InvalidOperationException>(() => new DataCorrectionRepository(context).SaveAsync(request, default));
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
}
