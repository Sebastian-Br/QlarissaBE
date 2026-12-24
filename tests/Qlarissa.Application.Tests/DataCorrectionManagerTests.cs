using FluentResults;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Qlarissa.Application.Repositories;
using Qlarissa.Application.Settings;
using Qlarissa.Domain.Securities;
using Qlarissa.Domain.Securities.DataCorrection;
using Qlarissa.Domain.Securities.MarketData;

namespace Qlarissa.Application.Tests;

public class DataCorrectionManagerTests
{
    private const int SecurityId = 7;
    private const int RequestId = 3;
    private const string Requester = "requester";
    private const string OtherUser = "other";
    private const string Reviewer = "reviewer";

    private static readonly DateTimeOffset Now = new(2026, 6, 15, 8, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly PayoutDate = new(2026, 5, 1);
    private static readonly DateOnly LastStoredDay = new(2026, 6, 12);

    private readonly Mock<IDataCorrectionRepository> _repository = new();
    private readonly Mock<ISecurityRepository> _securityRepository = new();
    private readonly Mock<IUserRepository> _userRepository = new();
    private readonly Updates.SecurityUpdateLock _updateLock = new();
    private readonly Stock _stock = new()
    {
        Id = SecurityId,
        Name = "Example Inc.",
        Symbol = "EXA",
        PriceHistoryLastDataPointDate = LastStoredDay,
        DividendPayouts = [new DividendPayout { Id = 99, PayoutDate = PayoutDate, PayoutAmount = 1.00 }],
    };

    public DataCorrectionManagerTests()
    {
        _securityRepository.Setup(repository => repository.GetSecurityFromCacheAsync(SecurityId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(_stock);
        _securityRepository.Setup(repository => repository.GetSecurityBasicAsync(SecurityId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(_stock);
        _repository.Setup(repository => repository.SaveAsync(It.IsAny<SecurityDataCorrectionRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Ok());
        _repository.Setup(repository => repository.AddMessageAsync(
                It.IsAny<SecurityDataCorrectionRequest>(), It.IsAny<CorrectionMessage>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Ok());
        _userRepository.Setup(repository => repository.GetDisplayNamesAsync(It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<string, string> { [Requester] = "Requester Name" });
    }

    private DataCorrectionManager CreateManager(int maxMessageLength = 20) => new(
        _repository.Object,
        _securityRepository.Object,
        _userRepository.Object,
        new DataCorrectionOptions { MaxMessageLength = maxMessageLength },
        _updateLock,
        new FakeTimeProvider(Now));

    private static DividendPayout ProposedPayout() => new() { PayoutDate = PayoutDate, PayoutAmount = 1.25 };

    private DividendPayoutCorrectionRequest StoredPendingRequest()
    {
        var request = new DividendPayoutCorrectionRequest { Id = RequestId, SecurityId = SecurityId };
        var openResult = DataCorrection.DataCorrectionRules.Open(
            request, Requester, _stock.DividendPayouts[0], CorrectionOperation.Update, ProposedPayout(), "Wrong amount", Now.UtcDateTime.AddDays(-1));
        Assert.True(openResult.IsSuccess);
        _repository.Setup(repository => repository.GetAsync(RequestId, It.IsAny<CancellationToken>())).ReturnsAsync(request);
        return request;
    }

    [Fact]
    public async Task Create_CopiesTheStoredDataPointAndSavesTheRequest()
    {
        var result = await CreateManager().CreateAsync(
            Requester, SecurityId, PayoutDate, CorrectionOperation.Update, ProposedPayout(), "Wrong amount", CancellationToken.None);

        Assert.True(result.IsSuccess);
        var request = Assert.IsType<DividendPayoutCorrectionRequest>(result.Value);
        Assert.Equal(SecurityId, request.SecurityId);
        Assert.Equal(1.00, request.Original!.PayoutAmount);
        Assert.NotSame(_stock.DividendPayouts[0], request.Original);
        Assert.Equal(Now.UtcDateTime, request.OpenedAt);
        Assert.Equal("Wrong amount", Assert.Single(request.Messages).Text);
        _repository.Verify(repository => repository.SaveAsync(request, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Create_WithoutStoredDataPoint_HasNoOriginal()
    {
        var missingDate = PayoutDate.AddDays(10);
        var proposed = new DividendPayout { PayoutDate = missingDate, PayoutAmount = 0.5 };

        var result = await CreateManager().CreateAsync(
            Requester, SecurityId, missingDate, CorrectionOperation.Add, proposed, "Missing payout", CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Null(((DividendPayoutCorrectionRequest)result.Value).Original);
    }

    [Fact]
    public async Task Create_AddForDateWithStoredDataPoint_SuggestsAnUpdateInstead()
    {
        var result = await CreateManager(maxMessageLength: 100).CreateAsync(
            Requester, SecurityId, PayoutDate, CorrectionOperation.Add, ProposedPayout(), "Missing payout", CancellationToken.None);

        var error = Assert.IsType<ValidationError>(Assert.Single(result.Errors));
        Assert.Equal("A dividend payout is already stored for 2026-05-01. Report it as a correction (update) instead.", error.Message);
        _repository.Verify(repository => repository.SaveAsync(It.IsAny<SecurityDataCorrectionRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Create_AddMissingDailyPrice_HasNoOriginal()
    {
        var missingDate = new DateOnly(2026, 6, 12);
        var proposed = new DailyPrice { Date = missingDate, Open = 10, High = 12, Low = 9, Close = 11, Average = 10.5 };

        var result = await CreateManager().CreateAsync(
            Requester, SecurityId, missingDate, CorrectionOperation.Add, proposed, "Missing price", CancellationToken.None);

        Assert.True(result.IsSuccess);
        var request = Assert.IsType<DailyPriceCorrectionRequest>(result.Value);
        Assert.Null(request.Original);
        Assert.Equal(missingDate, request.DataPointDate);
    }

    [Fact]
    public async Task Create_ForEtfDistribution_FindsTheStoredDistribution()
    {
        var etf = new ETF
        {
            Id = SecurityId, Name = "Example ETF", Symbol = "EXE", PriceHistoryLastDataPointDate = LastStoredDay,
            DistributionEvents = [new DividendPayout { Id = 5, PayoutDate = PayoutDate, PayoutAmount = 0.80 }],
        };
        _securityRepository.Setup(repository => repository.GetSecurityFromCacheAsync(SecurityId, It.IsAny<CancellationToken>())).ReturnsAsync(etf);

        var update = await CreateManager().CreateAsync(
            Requester, SecurityId, PayoutDate, CorrectionOperation.Update, ProposedPayout(), "Wrong amount", CancellationToken.None);
        var addOnStoredDate = await CreateManager(maxMessageLength: 100).CreateAsync(
            Requester, SecurityId, PayoutDate, CorrectionOperation.Add, ProposedPayout(), "Missing payout", CancellationToken.None);

        Assert.True(update.IsSuccess);
        Assert.Equal(0.80, ((DividendPayoutCorrectionRequest)update.Value).Original!.PayoutAmount);
        Assert.Equal("A dividend payout is already stored for 2026-05-01. Report it as a correction (update) instead.",
            Assert.Single(addOnStoredDate.Errors).Message);
    }

    private DividendPayoutCorrectionRequest StoredPendingAddRequest()
    {
        var missingDate = PayoutDate.AddDays(10);
        var request = new DividendPayoutCorrectionRequest { Id = RequestId, SecurityId = SecurityId };
        var openResult = DataCorrection.DataCorrectionRules.Open(
            request, Requester, null, CorrectionOperation.Add, new DividendPayout { PayoutDate = missingDate, PayoutAmount = 0.5 },
            "Missing payout", Now.UtcDateTime.AddDays(-1));
        Assert.True(openResult.IsSuccess);
        _repository.Setup(repository => repository.GetAsync(RequestId, It.IsAny<CancellationToken>())).ReturnsAsync(request);
        return request;
    }

    [Fact]
    public async Task AddRevision_OfAdditionOntoAStoredDate_SuggestsAnUpdateAndIsNotSaved()
    {
        StoredPendingAddRequest();

        var result = await CreateManager().AddRevisionAsync(
            RequestId, Requester, false, CorrectionOperation.Add, new DividendPayout { PayoutDate = PayoutDate, PayoutAmount = 0.6 }, CancellationToken.None);

        Assert.Equal("A dividend payout is already stored for 2026-05-01. Report it as a correction (update) instead.", Assert.Single(result.Errors).Message);
        _repository.Verify(repository => repository.SaveAsync(It.IsAny<SecurityDataCorrectionRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AddRevision_OfAdditionOntoAFreeDate_IsSaved()
    {
        var request = StoredPendingAddRequest();

        var result = await CreateManager().AddRevisionAsync(
            RequestId, Requester, false, CorrectionOperation.Add, new DividendPayout { PayoutDate = PayoutDate.AddDays(20), PayoutAmount = 0.6 },
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        _repository.Verify(repository => repository.SaveAsync(request, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GetDetails_OfAddition_ListsTheStoredDatesForUsersWhoMayRevise()
    {
        StoredPendingAddRequest();

        var requester = await CreateManager().GetDetailsAsync(RequestId, Requester, isReviewer: false, CancellationToken.None);
        var otherUser = await CreateManager().GetDetailsAsync(RequestId, OtherUser, isReviewer: false, CancellationToken.None);

        Assert.Equal([PayoutDate], requester.Value.StoredDataPointDates);
        Assert.Null(otherUser.Value.StoredDataPointDates);
    }

    [Fact]
    public async Task GetDetails_OfCorrection_HasNoStoredDates()
    {
        StoredPendingRequest();

        var details = await CreateManager().GetDetailsAsync(RequestId, Requester, isReviewer: false, CancellationToken.None);

        Assert.Null(details.Value.StoredDataPointDates);
    }

    [Fact]
    public async Task GetUpdateSummary_CountsUnseenPendingRequestsOnlyForReviewers()
    {
        _repository.Setup(repository => repository.GetUpdatedRequestIdsAsync(Reviewer, It.IsAny<CancellationToken>())).ReturnsAsync([2]);
        _repository.Setup(repository => repository.GetUnseenPendingRequestIdsAsync(Reviewer, It.IsAny<CancellationToken>())).ReturnsAsync([5, 6]);

        var asReviewer = await CreateManager().GetUpdateSummaryAsync(Reviewer, isReviewer: true, CancellationToken.None);
        var asRegularUser = await CreateManager().GetUpdateSummaryAsync(Reviewer, isReviewer: false, CancellationToken.None);

        Assert.Equal([2], asReviewer.UpdatedOwnRequestIds);
        Assert.Equal([5, 6], asReviewer.UnseenPendingRequestIds);
        Assert.Equal([2], asRegularUser.UpdatedOwnRequestIds);
        Assert.Empty(asRegularUser.UnseenPendingRequestIds);
        _repository.Verify(repository => repository.GetUnseenPendingRequestIdsAsync(Reviewer, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Create_AddWithDifferentProposedDate_IsValidationError()
    {
        var result = await CreateManager().CreateAsync(
            Requester, SecurityId, PayoutDate.AddDays(10), CorrectionOperation.Add, ProposedPayout(), "Missing payout", CancellationToken.None);

        Assert.True(result.HasError<ValidationError>());
        _repository.Verify(repository => repository.SaveAsync(It.IsAny<SecurityDataCorrectionRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Create_ForUnknownSecurity_IsNotFound()
    {
        var result = await CreateManager().CreateAsync(
            Requester, 404, PayoutDate, CorrectionOperation.Update, ProposedPayout(), "Wrong amount", CancellationToken.None);

        Assert.True(result.HasError<NotFoundError>());
    }

    [Fact]
    public async Task Create_PayoutOfSecurityWithoutPayouts_IsValidationError()
    {
        _securityRepository.Setup(repository => repository.GetSecurityFromCacheAsync(SecurityId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CryptoCurrency { Id = SecurityId });

        var result = await CreateManager().CreateAsync(
            Requester, SecurityId, PayoutDate, CorrectionOperation.Update, ProposedPayout(), "Wrong amount", CancellationToken.None);

        Assert.True(result.HasError<ValidationError>());
    }

    [Fact]
    public async Task Create_WithTooLongExplanation_IsValidationError()
    {
        var result = await CreateManager(maxMessageLength: 5).CreateAsync(
            Requester, SecurityId, PayoutDate, CorrectionOperation.Update, ProposedPayout(), "Too long", CancellationToken.None);

        Assert.True(result.HasError<ValidationError>());
    }

    [Fact]
    public async Task AddMessage_UsesTheConflictFreeRepositoryOperation()
    {
        var request = StoredPendingRequest();

        var result = await CreateManager().AddMessageAsync(RequestId, OtherUser, "I agree", CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(Now.UtcDateTime, result.Value.CreatedAt);
        _repository.Verify(repository => repository.AddMessageAsync(request, result.Value, It.IsAny<CancellationToken>()), Times.Once);
        _repository.Verify(repository => repository.SaveAsync(It.IsAny<SecurityDataCorrectionRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AddMessage_LengthIsCountedAfterTrimming()
    {
        StoredPendingRequest();
        var manager = CreateManager(maxMessageLength: 5);

        var exactlyMaxLength = await manager.AddMessageAsync(RequestId, OtherUser, "  12345  ", CancellationToken.None);
        var tooLong = await manager.AddMessageAsync(RequestId, OtherUser, "123456", CancellationToken.None);

        Assert.True(exactlyMaxLength.IsSuccess);
        Assert.True(tooLong.HasError<ValidationError>());
    }

    [Fact]
    public async Task AddMessage_ToUnknownRequest_IsNotFound()
    {
        var result = await CreateManager().AddMessageAsync(404, OtherUser, "Hello", CancellationToken.None);

        Assert.True(result.HasError<NotFoundError>());
    }

    [Fact]
    public async Task AddMessage_PassesOnRepositoryConflict()
    {
        StoredPendingRequest();
        _repository.Setup(repository => repository.AddMessageAsync(
                It.IsAny<SecurityDataCorrectionRequest>(), It.IsAny<CorrectionMessage>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Fail(new ConflictError("closed")));

        var result = await CreateManager().AddMessageAsync(RequestId, OtherUser, "Hello", CancellationToken.None);

        Assert.True(result.HasError<ConflictError>());
    }

    [Fact]
    public async Task AddRevision_OfAnotherDataKind_IsValidationError()
    {
        StoredPendingRequest();

        var result = await CreateManager().AddRevisionAsync(
            RequestId, Requester, isReviewer: false, CorrectionOperation.Update, new Split { Date = PayoutDate }, CancellationToken.None);

        Assert.True(result.HasError<ValidationError>());
    }

    [Fact]
    public async Task AddRevision_ByReviewer_IsSaved()
    {
        var request = StoredPendingRequest();
        var reviewersFix = new DividendPayout { PayoutDate = PayoutDate, PayoutAmount = 1.30 };

        var result = await CreateManager().AddRevisionAsync(
            RequestId, Reviewer, isReviewer: true, CorrectionOperation.Update, reviewersFix, CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(2, result.Value.Number);
        _repository.Verify(repository => repository.SaveAsync(request, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task AddRevision_ByOtherUser_IsForbiddenAndNotSaved()
    {
        StoredPendingRequest();

        var result = await CreateManager().AddRevisionAsync(
            RequestId, OtherUser, isReviewer: false, CorrectionOperation.Update, ProposedPayout(), CancellationToken.None);

        Assert.True(result.HasError<ForbiddenError>());
        _repository.Verify(repository => repository.SaveAsync(It.IsAny<SecurityDataCorrectionRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Approve_PassesOnConcurrencyConflict()
    {
        StoredPendingRequest();
        _repository.Setup(repository => repository.SaveApprovalAsync(
                It.IsAny<SecurityDataCorrectionRequest>(), It.IsAny<Func<DataCorrection.StoredMarketData, Result>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Fail(new ConflictError("changed")));

        var result = await CreateManager().ApproveAsync(RequestId, Reviewer, isReviewer: true, 1, message: null, CancellationToken.None);

        Assert.True(result.HasError<ConflictError>());
        _repository.Verify(repository => repository.SaveAsync(It.IsAny<SecurityDataCorrectionRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Approve_AppliesTheRevisionInsideTheApprovalSave_WhileHoldingTheSecurityUpdateLock()
    {
        var request = StoredPendingRequest();
        var stored = new DataCorrection.StoredMarketData(new Stock
        {
            Id = SecurityId,
            PriceHistoryLastDataPointDate = LastStoredDay,
            DividendPayouts = [new DividendPayout { Id = 99, PayoutDate = PayoutDate, PayoutAmount = 1.00 }],
        });
        var lockWasHeld = false;
        Result? applyResult = null;
        _repository.Setup(repository => repository.SaveApprovalAsync(
                request, It.IsAny<Func<DataCorrection.StoredMarketData, Result>>(), It.IsAny<CancellationToken>()))
            .Returns(async (SecurityDataCorrectionRequest _, Func<DataCorrection.StoredMarketData, Result> applyCorrection, CancellationToken _) =>
            {
                using var probeTimeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
                try
                {
                    (await _updateLock.AcquireAsync(SecurityId, probeTimeout.Token)).Dispose();
                }
                catch (OperationCanceledException)
                {
                    lockWasHeld = true;
                }
                applyResult = applyCorrection(stored);
                return Result.Ok();
            });

        var result = await CreateManager().ApproveAsync(RequestId, Reviewer, isReviewer: true, 1, message: null, CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.True(lockWasHeld);
        Assert.True(applyResult!.IsSuccess);
        Assert.Equal(1.25, Assert.Single(stored.Payouts!).PayoutAmount);
        Assert.Equal(CorrectionStatus.Approved, request.Status);
        using var released = await _updateLock.AcquireAsync(SecurityId, CancellationToken.None);
    }

    [Fact]
    public async Task Create_WithDateAfterTheLastStoredDay_IsValidationError()
    {
        var futurePayout = new DividendPayout { PayoutDate = LastStoredDay.AddDays(1), PayoutAmount = 1 };

        var result = await CreateManager().CreateAsync(
            Requester, SecurityId, futurePayout.PayoutDate, CorrectionOperation.Add, futurePayout, "Missing", CancellationToken.None);

        Assert.True(result.HasError<ValidationError>());
        Assert.Contains("last stored day", result.Errors[0].Message);
        _repository.Verify(repository => repository.SaveAsync(It.IsAny<SecurityDataCorrectionRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AddRevision_MovingTheDateAfterTheLastStoredDay_IsValidationError()
    {
        StoredPendingRequest();
        var moved = new DividendPayout { PayoutDate = LastStoredDay.AddDays(3), PayoutAmount = 1.25 };

        var result = await CreateManager().AddRevisionAsync(
            RequestId, Reviewer, isReviewer: true, CorrectionOperation.Update, moved, CancellationToken.None);

        Assert.True(result.HasError<ValidationError>());
        Assert.Contains("last stored day", result.Errors[0].Message);
    }

    [Fact]
    public async Task AddRevision_RecordsTheCurrentStoredDataPointAsItsBase()
    {
        var request = StoredPendingRequest();
        _stock.DividendPayouts[0].PayoutAmount = 0.5; // e.g. a split rescaled the stored payout after the request was opened
        _repository.Setup(repository => repository.SaveAsync(request, It.IsAny<CancellationToken>())).ReturnsAsync(Result.Ok());

        var result = await CreateManager().AddRevisionAsync(
            RequestId, Reviewer, isReviewer: true, CorrectionOperation.Update, new DividendPayout { PayoutDate = PayoutDate, PayoutAmount = 0.6 }, CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(0.5, result.Value.BaseData!.PayoutAmount);
        Assert.NotSame(_stock.DividendPayouts[0], result.Value.BaseData);
    }

    [Fact]
    public async Task GetDetails_ReportsRevisionsThatNoLongerMatchTheStoredData()
    {
        StoredPendingRequest();
        _stock.DividendPayouts[0].PayoutAmount = 0.5;

        var result = await CreateManager().GetDetailsAsync(RequestId, Reviewer, isReviewer: true, CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Contains("changed after revision 1", result.Value.RevisionProblems[1]);
        Assert.Equal(LastStoredDay, result.Value.LastStoredDate);
    }

    [Fact]
    public async Task Reject_WithTooLongReason_IsValidationErrorAndLeavesRequestPending()
    {
        var request = StoredPendingRequest();

        var result = await CreateManager(maxMessageLength: 5).RejectAsync(RequestId, Reviewer, isReviewer: true, "Not a valid reason", CancellationToken.None);

        Assert.True(result.HasError<ValidationError>());
        Assert.Equal(CorrectionStatus.Pending, request.Status);
    }

    [Fact]
    public async Task Withdraw_ByRequester_ClosesTheRequestAtServerTime()
    {
        var request = StoredPendingRequest();

        var result = await CreateManager().WithdrawAsync(RequestId, Requester, message: null, CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(CorrectionStatus.Withdrawn, request.Status);
        Assert.Equal(Now.UtcDateTime, request.ClosedAt);
    }

    [Fact]
    public async Task GetDetails_ComputesPermissionsForTheUser()
    {
        StoredPendingRequest();
        var manager = CreateManager();

        var requesterView = await manager.GetDetailsAsync(RequestId, Requester, isReviewer: false, CancellationToken.None);
        var reviewerView = await manager.GetDetailsAsync(RequestId, Reviewer, isReviewer: true, CancellationToken.None);
        var otherUserView = await manager.GetDetailsAsync(RequestId, OtherUser, isReviewer: false, CancellationToken.None);

        Assert.Equal("Example Inc.", requesterView.Value.SecurityName);
        Assert.Equal("Requester Name", requesterView.Value.UserDisplayNames[Requester]);
        Assert.True(requesterView.Value.Permissions.CanRevise);
        Assert.True(requesterView.Value.Permissions.CanWithdraw);
        Assert.False(requesterView.Value.Permissions.CanReview);
        Assert.False(requesterView.Value.Permissions.CanUpvote);
        Assert.True(reviewerView.Value.Permissions.CanReview);
        Assert.False(reviewerView.Value.Permissions.CanWithdraw);
        Assert.True(otherUserView.Value.Permissions.CanPostMessage);
        Assert.True(otherUserView.Value.Permissions.CanUpvote);
        Assert.False(otherUserView.Value.Permissions.CanRevise);
    }

    [Fact]
    public async Task MarkSeen_OfUnknownRequest_IsNotFound()
    {
        var result = await CreateManager().MarkSeenAsync(404, Requester, CancellationToken.None);

        Assert.True(result.HasError<NotFoundError>());
        _repository.Verify(repository => repository.MarkSeenAsync(
            It.IsAny<int>(), It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task MarkSeen_RecordsServerTime()
    {
        _repository.Setup(repository => repository.GetLastActivityAtAsync(RequestId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Now.UtcDateTime.AddHours(-1));

        var result = await CreateManager().MarkSeenAsync(RequestId, Requester, CancellationToken.None);

        Assert.True(result.IsSuccess);
        _repository.Verify(repository => repository.MarkSeenAsync(RequestId, Requester, Now.UtcDateTime, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(4000, true)]
    [InlineData(4001, false)]
    public void Options_MaxMessageLengthMustBeBetween1And4000(int maxMessageLength, bool expectedValid)
    {
        Assert.Equal(expectedValid, new DataCorrectionOptions { MaxMessageLength = maxMessageLength }.IsValid);
    }
}
