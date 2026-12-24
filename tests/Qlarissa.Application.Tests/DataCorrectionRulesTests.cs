using FluentResults;
using Qlarissa.Application.DataCorrection;
using Qlarissa.Domain.Securities.DataCorrection;
using Qlarissa.Domain.Securities.MarketData;

namespace Qlarissa.Application.Tests;

public class DataCorrectionRulesTests
{
    private const int SecurityId = 7;
    private const string Requester = "requester";
    private const string OtherUser = "other";
    private const string Reviewer = "reviewer";

    private static readonly DateTime OpenedAt = new(2026, 6, 15, 8, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Later = OpenedAt.AddHours(1);
    private static readonly DateOnly Today = DateOnly.FromDateTime(OpenedAt);
    private static readonly DateOnly PayoutDate = new(2026, 5, 1);

    private static DividendPayout StoredPayout() => new() { Id = 99, PayoutDate = PayoutDate, PayoutAmount = 1.00 };

    private static DividendPayout RequestersFix() => new() { PayoutDate = PayoutDate, PayoutAmount = 1.25 };

    private static DividendPayout ReviewersFix() => new() { PayoutDate = PayoutDate, PayoutAmount = 1.30 };

    private static DividendPayoutCorrectionRequest OpenUpdateRequest()
    {
        var request = new DividendPayoutCorrectionRequest { SecurityId = SecurityId };
        var result = DataCorrectionRules.Open(
            request, Requester, StoredPayout(), CorrectionOperation.Update, RequestersFix(), "Amount is wrong", OpenedAt);
        Assert.True(result.IsSuccess);
        return request;
    }

    private static Result OpenRequestToAdd<TData>(SecurityDataCorrectionRequest<TData> request, TData proposedData)
        where TData : class =>
        DataCorrectionRules.Open(request, Requester, original: null, CorrectionOperation.Add, proposedData, "Missing", OpenedAt);

    [Fact]
    public void Open_CreatesPendingRequestWithInitialRevisionAndExplanation()
    {
        var request = OpenUpdateRequest();

        Assert.Equal(CorrectionStatus.Pending, request.Status);
        Assert.Equal(SecurityId, request.SecurityId);
        Assert.Equal(Requester, request.RequestedByUserId);
        Assert.Equal(OpenedAt, request.OpenedAt);
        Assert.Equal(1.00, request.Original!.PayoutAmount);
        var revision = Assert.Single(request.Revisions);
        Assert.Equal(1, revision.Number);
        Assert.Equal(Requester, revision.AuthorUserId);
        Assert.Equal(1.25, revision.ProposedData!.PayoutAmount);
        var message = Assert.Single(request.Messages);
        Assert.Equal("Amount is wrong", message.Text);
        Assert.Equal(OpenedAt, request.LastActivityAt);
        Assert.Equal(Requester, request.LastActivityByUserId);
        Assert.Equal(PayoutDate, request.DataPointDate);
    }

    [Fact]
    public void Proposals_MayChangeTheDate_WhileDataPointDateKeepsIdentifyingTheDisputedDataPoint()
    {
        var otherDate = PayoutDate.AddDays(1);
        var movedFix = new DividendPayout { PayoutDate = otherDate, PayoutAmount = 1.00 };

        var request = new DividendPayoutCorrectionRequest();
        var openResult = DataCorrectionRules.Open(request, Requester, StoredPayout(), CorrectionOperation.Update, movedFix, "Wrong date", OpenedAt);
        Assert.True(openResult.IsSuccess);
        Assert.Equal(PayoutDate, request.DataPointDate);

        var revisionResult = DataCorrectionRules.AddRevision(
            request, Reviewer, isReviewer: true, CorrectionOperation.Update, new DividendPayout { PayoutDate = otherDate.AddDays(1), PayoutAmount = 1.00 }, Later);
        Assert.True(revisionResult.IsSuccess);
        Assert.Equal(PayoutDate, request.DataPointDate);

        // An addition is listed under its initially proposed date; revisions may still move the date.
        var additionRequest = new SplitCorrectionRequest();
        Assert.True(OpenRequestToAdd(additionRequest, new Split { Date = otherDate, SplitRatio = 2 }).IsSuccess);
        var movedSplit = DataCorrectionRules.AddRevision(
            additionRequest, Requester, isReviewer: false, CorrectionOperation.Add, new Split { Date = PayoutDate, SplitRatio = 2 }, Later);
        Assert.True(movedSplit.IsSuccess);
        Assert.Equal(otherDate, additionRequest.DataPointDate);

        // Moving a data point into the future is still rejected by the normal value validation.
        var futureSplit = DataCorrectionRules.AddRevision(
            additionRequest, Requester, isReviewer: false, CorrectionOperation.Add, new Split { Date = DateOnly.FromDateTime(Later).AddDays(1), SplitRatio = 2 }, Later);
        Assert.True(futureSplit.HasError<ValidationError>());
    }

    [Fact]
    public void Open_StoresCopiesOfTheOriginalAndProposedDataWithoutTheirIds()
    {
        var stored = StoredPayout();
        var proposed = RequestersFix();
        var request = new DividendPayoutCorrectionRequest { SecurityId = SecurityId };

        DataCorrectionRules.Open(request, Requester, stored, CorrectionOperation.Update, proposed, "Amount is wrong", OpenedAt);
        stored.PayoutAmount = 5;
        proposed.PayoutAmount = 6;

        Assert.NotSame(stored, request.Original);
        Assert.Equal(1.00, request.Original!.PayoutAmount);
        Assert.Equal(0, request.Original.Id);
        Assert.Equal(1.25, request.Revisions[0].ProposedData!.PayoutAmount);
    }

    [Fact]
    public void Open_ForMissingDataPoint_OnlyAllowsAdd()
    {
        var proposedSplit = new Split { Date = PayoutDate, SplitRatio = 2 };

        var updateResult = DataCorrectionRules.Open(
            new SplitCorrectionRequest(), Requester, original: null, CorrectionOperation.Update, proposedSplit, "Missing", OpenedAt);
        var addResult = OpenRequestToAdd(new SplitCorrectionRequest(), proposedSplit);

        AssertFailedWith<ValidationError>(updateResult);
        Assert.True(addResult.IsSuccess);
    }

    [Fact]
    public void Open_ForExistingDataPoint_RejectsAdd()
    {
        var result = DataCorrectionRules.Open(
            new DividendPayoutCorrectionRequest(), Requester, StoredPayout(), CorrectionOperation.Add, RequestersFix(), "Duplicate", OpenedAt);

        AssertFailedWith<ValidationError>(result);
    }

    [Fact]
    public void Open_DeleteWithoutData_SucceedsButDeleteWithDataFails()
    {
        var deleteRequest = new DividendPayoutCorrectionRequest();
        var withoutData = DataCorrectionRules.Open(
            deleteRequest, Requester, StoredPayout(), CorrectionOperation.Delete, proposedData: null, "Not paid", OpenedAt);
        var withData = DataCorrectionRules.Open(
            new DividendPayoutCorrectionRequest(), Requester, StoredPayout(), CorrectionOperation.Delete, RequestersFix(), "Not paid", OpenedAt);

        Assert.True(withoutData.IsSuccess);
        Assert.Null(deleteRequest.Revisions[0].ProposedData);
        AssertFailedWith<ValidationError>(withData);
    }

    [Fact]
    public void Open_UpdateWithUnchangedValues_FailsEvenIfOnlyTheIdDiffers()
    {
        var sameValuesAsStored = new DividendPayout { Id = 1, PayoutDate = PayoutDate, PayoutAmount = 1.00 };
        var request = new DividendPayoutCorrectionRequest();

        var result = DataCorrectionRules.Open(
            request, Requester, StoredPayout(), CorrectionOperation.Update, sameValuesAsStored, "Same", OpenedAt);

        AssertFailedWith<ValidationError>(result);
        Assert.Empty(request.Revisions);
        Assert.Empty(request.Messages);
    }

    [Fact]
    public void Open_DailyPriceUpdateThatOnlyCorrectsTheAverage_KeepsTheStoredAverageInTheOriginal()
    {
        var stored = new DailyPrice { Date = Today, Open = 10, High = 12, Low = 9, Close = 11, Average = 9.2 };
        var fixedAverage = new DailyPrice { Date = Today, Open = 10, High = 12, Low = 9, Close = 11, Average = 10.5 };
        var request = new DailyPriceCorrectionRequest();

        var result = DataCorrectionRules.Open(
            request, Requester, stored, CorrectionOperation.Update, fixedAverage, "Average is wrong", OpenedAt);

        Assert.True(result.IsSuccess);
        Assert.Equal(9.2, request.Original!.Average);
        Assert.Equal(10.5, Assert.Single(request.Revisions).ProposedData!.Average);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Open_WithoutExplanation_Fails(string explanation)
    {
        var result = DataCorrectionRules.Open(
            new DividendPayoutCorrectionRequest(), Requester, StoredPayout(), CorrectionOperation.Update, RequestersFix(), explanation, OpenedAt);

        AssertFailedWith<ValidationError>(result);
    }

    [Fact]
    public void Open_OnRequestThatIsAlreadyOpen_Throws()
    {
        var request = OpenUpdateRequest();

        Assert.Throws<ArgumentException>(() => DataCorrectionRules.Open(
            request, Requester, StoredPayout(), CorrectionOperation.Update, ReviewersFix(), "Again", Later));
    }

    [Fact]
    public void DailyPrice_WithConsistentPrices_IsValid()
    {
        var price = new DailyPrice { Date = Today, Open = 10, High = 12, Low = 9, Close = 11, Average = 10.5 };

        Assert.True(OpenRequestToAdd(new DailyPriceCorrectionRequest(), price).IsSuccess);
    }

    [Theory]
    [InlineData(10, 12, 13, 11, 10.5)] // low above high
    [InlineData(8, 12, 9, 11, 10.5)] // open below low
    [InlineData(10, 12, 9, 12.5, 10.5)] // close above high
    [InlineData(0, 12, 9, 11, 10.5)] // open not positive
    [InlineData(double.NaN, 12, 9, 11, 10.5)]
    [InlineData(10, 12, 9, 11, 0)] // average not positive
    [InlineData(10, 12, 9, 11, 12.5)] // average above high
    public void DailyPrice_WithInconsistentOrNonPositivePrices_IsInvalid(double open, double high, double low, double close, double average)
    {
        var price = new DailyPrice { Date = Today, Open = open, High = high, Low = low, Close = close, Average = average };

        AssertFailedWith<ValidationError>(OpenRequestToAdd(new DailyPriceCorrectionRequest(), price));
    }

    [Fact]
    public void Data_WithDateInTheFuture_IsInvalid()
    {
        var tomorrow = Today.AddDays(1);
        var price = new DailyPrice { Date = tomorrow, Open = 10, High = 12, Low = 9, Close = 11, Average = 10.5 };

        AssertFailedWith<ValidationError>(OpenRequestToAdd(new DailyPriceCorrectionRequest(), price));
        AssertFailedWith<ValidationError>(OpenRequestToAdd(
            new DividendPayoutCorrectionRequest(), new DividendPayout { PayoutDate = tomorrow, PayoutAmount = 1 }));
        AssertFailedWith<ValidationError>(OpenRequestToAdd(new SplitCorrectionRequest(), new Split { Date = tomorrow, SplitRatio = 2 }));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-0.5)]
    public void DividendPayout_WithNonPositiveAmount_IsInvalid(double amount)
    {
        var payout = new DividendPayout { PayoutDate = Today, PayoutAmount = amount };

        AssertFailedWith<ValidationError>(OpenRequestToAdd(new DividendPayoutCorrectionRequest(), payout));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-2)]
    [InlineData(1)]
    public void Split_WithNonPositiveRatioOrRatioOfOne_IsInvalid(double ratio)
    {
        AssertFailedWith<ValidationError>(OpenRequestToAdd(new SplitCorrectionRequest(), new Split { Date = Today, SplitRatio = ratio }));
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(4)]
    public void Split_WithPositiveRatioOtherThanOne_IsValid(double ratio)
    {
        Assert.True(OpenRequestToAdd(new SplitCorrectionRequest(), new Split { Date = Today, SplitRatio = ratio }).IsSuccess);
    }

    [Fact]
    public void AddMessage_ByAnyUser_AppendsTrimmedMessageAndRecordsActivity()
    {
        var request = OpenUpdateRequest();

        var result = DataCorrectionRules.AddMessage(request, OtherUser, "  Looks right to me  ", Later);

        Assert.True(result.IsSuccess);
        Assert.Equal("Looks right to me", result.Value.Text);
        Assert.Equal(2, request.Messages.Count);
        Assert.Equal(Later, request.LastActivityAt);
        Assert.Equal(OtherUser, request.LastActivityByUserId);
    }

    [Fact]
    public void AddMessage_WithOnlyWhitespace_Fails()
    {
        var request = OpenUpdateRequest();

        var result = DataCorrectionRules.AddMessage(request, OtherUser, "   ", Later);

        AssertFailedWith<ValidationError>(result);
        Assert.Single(request.Messages);
        Assert.Equal(OpenedAt, request.LastActivityAt);
    }

    [Fact]
    public void AddRevision_ByUserOtherThanRequesterOrReviewer_IsForbidden()
    {
        var request = OpenUpdateRequest();

        var result = DataCorrectionRules.AddRevision(request, OtherUser, isReviewer: false, CorrectionOperation.Update, ReviewersFix(), Later);

        AssertFailedWith<ForbiddenError>(result);
        Assert.Single(request.Revisions);
    }

    [Fact]
    public void AddRevision_ByRequesterAndReviewer_AppendsNumberedRevisionsAndKeepsHistory()
    {
        var request = OpenUpdateRequest();

        var requesterRevision = DataCorrectionRules.AddRevision(
            request, Requester, isReviewer: false, CorrectionOperation.Update, ReviewersFix(), Later);
        var reviewerRevision = DataCorrectionRules.AddRevision(
            request, Reviewer, isReviewer: true, CorrectionOperation.Delete, proposedData: null, Later.AddMinutes(1));

        Assert.True(requesterRevision.IsSuccess);
        Assert.True(reviewerRevision.IsSuccess);
        Assert.Equal([1, 2, 3], request.Revisions.Select(revision => revision.Number));
        Assert.Equal(1.25, request.Revisions[0].ProposedData!.PayoutAmount);
        Assert.Equal(Reviewer, request.LatestRevision!.AuthorUserId);
        Assert.Equal(CorrectionOperation.Delete, request.LatestRevision.Operation);
        Assert.Equal(Reviewer, request.LastActivityByUserId);
    }

    [Fact]
    public void AddRevision_OnLoadedRequestWithUnorderedRevisions_UsesTheNextHigherNumber()
    {
        var request = new DividendPayoutCorrectionRequest
        {
            RequestedByUserId = Requester,
            Original = StoredPayout(),
            Revisions =
            [
                new CorrectionRevision<DividendPayout> { Number = 2, AuthorUserId = Reviewer, Operation = CorrectionOperation.Update, ProposedData = ReviewersFix() },
                new CorrectionRevision<DividendPayout> { Number = 1, AuthorUserId = Requester, Operation = CorrectionOperation.Update, ProposedData = RequestersFix() },
            ],
        };

        var result = DataCorrectionRules.AddRevision(request, Requester, isReviewer: false, CorrectionOperation.Delete, proposedData: null, Later);

        Assert.True(result.IsSuccess);
        Assert.Equal(3, result.Value.Number);
        Assert.Equal(3, request.LatestRevision!.Number);
    }

    [Fact]
    public void AddRevision_ThatBreaksOperationConsistency_Fails()
    {
        var request = OpenUpdateRequest();

        var result = DataCorrectionRules.AddRevision(request, Reviewer, isReviewer: true, CorrectionOperation.Add, ReviewersFix(), Later);

        AssertFailedWith<ValidationError>(result);
    }

    [Fact]
    public void Withdraw_ByRequester_ClosesRequestWithOptionalMessage()
    {
        var request = OpenUpdateRequest();

        var result = DataCorrectionRules.Withdraw(request, Requester, "My mistake", Later);

        Assert.True(result.IsSuccess);
        Assert.Equal(CorrectionStatus.Withdrawn, request.Status);
        Assert.Equal(Later, request.ClosedAt);
        Assert.Equal(Requester, request.ClosedByUserId);
        Assert.Equal("My mistake", request.Messages[^1].Text);
    }

    [Fact]
    public void Withdraw_WithoutMessage_DoesNotAppendMessage()
    {
        var request = OpenUpdateRequest();

        var result = DataCorrectionRules.Withdraw(request, Requester, message: null, Later);

        Assert.True(result.IsSuccess);
        Assert.Single(request.Messages);
    }

    [Fact]
    public void Withdraw_ByReviewerWhoIsNotTheRequester_IsForbidden()
    {
        var request = OpenUpdateRequest();

        var result = DataCorrectionRules.Withdraw(request, Reviewer, message: null, Later);

        AssertFailedWith<ForbiddenError>(result);
        Assert.Equal(CorrectionStatus.Pending, request.Status);
    }

    [Fact]
    public void SetFixCandidate_ByNonReviewer_IsForbidden()
    {
        var request = OpenUpdateRequest();

        AssertFailedWith<ForbiddenError>(DataCorrectionRules.SetFixCandidate(request, Requester, isReviewer: false, revisionNumber: 1, Later));
        Assert.Null(request.FixCandidateRevisionNumber);
    }

    [Fact]
    public void SetFixCandidate_ForUnknownRevision_Fails()
    {
        var request = OpenUpdateRequest();

        AssertFailedWith<ValidationError>(DataCorrectionRules.SetFixCandidate(request, Reviewer, isReviewer: true, revisionNumber: 2, Later));
    }

    [Fact]
    public void SetFixCandidate_ReplacesPreviousCandidateAndCanBeCleared()
    {
        var request = OpenUpdateRequest();
        DataCorrectionRules.AddRevision(request, Reviewer, isReviewer: true, CorrectionOperation.Update, ReviewersFix(), Later);

        Assert.True(DataCorrectionRules.SetFixCandidate(request, Reviewer, isReviewer: true, revisionNumber: 1, Later).IsSuccess);
        Assert.True(DataCorrectionRules.SetFixCandidate(request, Reviewer, isReviewer: true, revisionNumber: 2, Later).IsSuccess);
        Assert.Equal(2, request.FixCandidateRevisionNumber);

        Assert.True(DataCorrectionRules.ClearFixCandidate(request, Reviewer, isReviewer: true, Later).IsSuccess);
        Assert.Null(request.FixCandidateRevisionNumber);
    }

    [Fact]
    public void Approve_RevisionAuthoredByRequester_IsApproved()
    {
        var request = OpenUpdateRequest();
        DataCorrectionRules.AddRevision(request, Reviewer, isReviewer: true, CorrectionOperation.Update, ReviewersFix(), Later);

        var result = DataCorrectionRules.Approve(request, Reviewer, isReviewer: true, revisionNumber: 1, message: null, Later);

        Assert.True(result.IsSuccess);
        Assert.Equal(CorrectionStatus.Approved, request.Status);
        Assert.Equal(1, request.ApprovedRevisionNumber);
        Assert.Equal(Reviewer, request.ClosedByUserId);
        Assert.Single(request.Messages);
    }

    [Fact]
    public void Approve_RevisionAuthoredBySomeoneElse_IsApprovedWithChanges()
    {
        var request = OpenUpdateRequest();
        DataCorrectionRules.AddRevision(request, Reviewer, isReviewer: true, CorrectionOperation.Update, ReviewersFix(), Later);

        var result = DataCorrectionRules.Approve(request, Reviewer, isReviewer: true, revisionNumber: 2, "Fixed amount", Later);

        Assert.True(result.IsSuccess);
        Assert.Equal(CorrectionStatus.ApprovedWithChanges, request.Status);
        Assert.Equal(2, request.ApprovedRevisionNumber);
        Assert.Equal("Fixed amount", request.Messages[^1].Text);
    }

    [Fact]
    public void Approve_ByNonReviewerOrForUnknownRevision_Fails()
    {
        var request = OpenUpdateRequest();

        AssertFailedWith<ForbiddenError>(DataCorrectionRules.Approve(request, Requester, isReviewer: false, revisionNumber: 1, message: null, Later));
        AssertFailedWith<ValidationError>(DataCorrectionRules.Approve(request, Reviewer, isReviewer: true, revisionNumber: 5, message: null, Later));
        Assert.Equal(CorrectionStatus.Pending, request.Status);
    }

    [Fact]
    public void Reject_RequiresReasonAndAppendsIt()
    {
        var request = OpenUpdateRequest();

        AssertFailedWith<ValidationError>(DataCorrectionRules.Reject(request, Reviewer, isReviewer: true, "  ", Later));
        var result = DataCorrectionRules.Reject(request, Reviewer, isReviewer: true, "Data is correct", Later);

        Assert.True(result.IsSuccess);
        Assert.Equal(CorrectionStatus.Rejected, request.Status);
        Assert.Equal("Data is correct", request.Messages[^1].Text);
    }

    [Fact]
    public void Reject_ByNonReviewer_IsForbidden()
    {
        var request = OpenUpdateRequest();

        AssertFailedWith<ForbiddenError>(DataCorrectionRules.Reject(request, OtherUser, isReviewer: false, "No", Later));
    }

    public static TheoryData<string> ChangesToClosedRequest =>
    [
        "message", "revision", "set fix candidate", "clear fix candidate", "approve", "reject", "withdraw", "upvote", "remove upvote"
    ];

    [Theory]
    [MemberData(nameof(ChangesToClosedRequest))]
    public void ClosedRequest_RejectsEveryChange(string change)
    {
        var request = OpenUpdateRequest();
        Assert.True(DataCorrectionRules.Withdraw(request, Requester, message: null, Later).IsSuccess);

        ResultBase result = change switch
        {
            "message" => DataCorrectionRules.AddMessage(request, OtherUser, "Hello", Later),
            "revision" => DataCorrectionRules.AddRevision(request, Requester, isReviewer: false, CorrectionOperation.Update, ReviewersFix(), Later),
            "set fix candidate" => DataCorrectionRules.SetFixCandidate(request, Reviewer, isReviewer: true, revisionNumber: 1, Later),
            "clear fix candidate" => DataCorrectionRules.ClearFixCandidate(request, Reviewer, isReviewer: true, Later),
            "approve" => DataCorrectionRules.Approve(request, Reviewer, isReviewer: true, revisionNumber: 1, message: null, Later),
            "reject" => DataCorrectionRules.Reject(request, Reviewer, isReviewer: true, "No", Later),
            "withdraw" => DataCorrectionRules.Withdraw(request, Requester, message: null, Later),
            "upvote" => DataCorrectionRules.AddUpvote(request, OtherUser, Later),
            "remove upvote" => DataCorrectionRules.RemoveUpvote(request, OtherUser),
            _ => throw new ArgumentOutOfRangeException(nameof(change), change, "Unknown change.")
        };

        AssertFailedWith<ConflictError>(result);
        Assert.Equal(CorrectionStatus.Withdrawn, request.Status);
    }

    [Fact]
    public void AddUpvote_OnOwnRequest_IsForbidden()
    {
        var request = OpenUpdateRequest();

        AssertFailedWith<ForbiddenError>(DataCorrectionRules.AddUpvote(request, Requester, Later));
        Assert.Empty(request.Upvotes);
    }

    [Fact]
    public void AddUpvote_TwiceBySameUser_CountsOnce_AndCanBeRemoved()
    {
        var request = OpenUpdateRequest();

        Assert.True(DataCorrectionRules.AddUpvote(request, OtherUser, Later).IsSuccess);
        Assert.True(DataCorrectionRules.AddUpvote(request, OtherUser, Later).IsSuccess);
        Assert.True(DataCorrectionRules.AddUpvote(request, Reviewer, Later).IsSuccess);
        Assert.Equal(2, request.Upvotes.Count);
        Assert.True(request.HasUpvoted(OtherUser));

        Assert.True(DataCorrectionRules.RemoveUpvote(request, OtherUser).IsSuccess);
        Assert.False(request.HasUpvoted(OtherUser));
        Assert.Single(request.Upvotes);
    }

    [Fact]
    public void AddingAndRemovingUpvotes_DoesNotCountAsActivity()
    {
        var request = OpenUpdateRequest();

        DataCorrectionRules.AddUpvote(request, OtherUser, Later);
        DataCorrectionRules.RemoveUpvote(request, OtherUser);
        DataCorrectionRules.AddUpvote(request, Reviewer, Later);

        Assert.Equal(OpenedAt, request.LastActivityAt);
        Assert.Equal(Requester, request.LastActivityByUserId);
        Assert.Null(request.LastActivityByOthersAt);
    }

    [Fact]
    public void ActivityByOthers_IsKeptWhenTheRequesterActsAfterwards()
    {
        var request = OpenUpdateRequest();
        Assert.Null(request.LastActivityByOthersAt);

        DataCorrectionRules.AddMessage(request, OtherUser, "Same here", Later);
        DataCorrectionRules.AddMessage(request, Requester, "Thanks", Later.AddMinutes(5));

        Assert.Equal(Later, request.LastActivityByOthersAt);
        Assert.Equal(Requester, request.LastActivityByUserId);
    }

    [Fact]
    public void PermissionQueries_MatchTheRules()
    {
        var request = OpenUpdateRequest();

        Assert.True(DataCorrectionRules.CanPostMessage(request));
        Assert.True(DataCorrectionRules.CanRevise(request, Requester, isReviewer: false));
        Assert.True(DataCorrectionRules.CanRevise(request, Reviewer, isReviewer: true));
        Assert.False(DataCorrectionRules.CanRevise(request, OtherUser, isReviewer: false));
        Assert.True(DataCorrectionRules.CanWithdraw(request, Requester));
        Assert.False(DataCorrectionRules.CanWithdraw(request, Reviewer));
        Assert.True(DataCorrectionRules.CanReview(request, isReviewer: true));
        Assert.False(DataCorrectionRules.CanReview(request, isReviewer: false));
        Assert.True(DataCorrectionRules.CanUpvote(request, OtherUser));
        Assert.False(DataCorrectionRules.CanUpvote(request, Requester));
    }

    private static void AssertFailedWith<TError>(ResultBase result) where TError : IError
    {
        Assert.True(result.IsFailed, "Expected the operation to fail.");
        Assert.True(
            result.HasError<TError>(),
            $"Expected a {typeof(TError).Name}, but got: {string.Join("; ", result.Errors.Select(error => error.Message))}");
    }
}
