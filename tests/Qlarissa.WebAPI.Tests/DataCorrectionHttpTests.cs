using System.Net;
using System.Text.Json;
using FluentResults;
using Moq;
using Qlarissa.Application;
using Qlarissa.Application.Models;
using Qlarissa.Domain;
using Qlarissa.Domain.Securities.DataCorrection;
using Qlarissa.Domain.Securities.MarketData;
using static Qlarissa.WebAPI.Tests.ProductionPipelineTestApi;

namespace Qlarissa.WebAPI.Tests;

/// <summary>The DataCorrection endpoints over HTTP, through the production middleware pipeline with a mocked manager.</summary>
public class DataCorrectionHttpTests
{
    private const string UserId = "user-1";
    private const string Base = "/api/DataCorrection/";

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
    }

    public static TheoryData<string, string?> ReviewerOnlyCalls => new()
    {
        { "SetFixCandidate?id=5&revisionNumber=2", null },
        { "ClearFixCandidate?id=5", null },
        { "Approve?id=5", """{"revisionNumber":2,"text":"Fixed"}""" },
        { "Reject?id=5", """{"text":"The data is correct"}""" },
    };

    [Theory]
    [MemberData(nameof(ReviewerOnlyCalls))]
    public async Task ReviewerEndpoints_ForbidRegularUsers_AndPassReviewersThrough(string pathAndQuery, string? body)
    {
        await using var api = await new ProductionPipelineTestApi().StartAsync();
        var manager = api.DataCorrections;
        manager.Setup(m => m.SetFixCandidateAsync(5, UserId, true, 2, It.IsAny<CancellationToken>())).ReturnsAsync(Result.Ok());
        manager.Setup(m => m.ClearFixCandidateAsync(5, UserId, true, It.IsAny<CancellationToken>())).ReturnsAsync(Result.Ok());
        manager.Setup(m => m.ApproveAsync(5, UserId, true, 2, "Fixed", It.IsAny<CancellationToken>())).ReturnsAsync(Result.Ok());
        manager.Setup(m => m.RejectAsync(5, UserId, true, "The data is correct", It.IsAny<CancellationToken>())).ReturnsAsync(Result.Ok());

        using var regularUser = await api.SendAsync(HttpMethod.Post, Base + pathAndQuery, body);
        await AssertProblemAsync(regularUser, HttpStatusCode.Forbidden);
        manager.VerifyNoOtherCalls();

        using var reviewer = await api.SendAsync(HttpMethod.Post, Base + pathAndQuery, body, roles: QlarissaRoles.Reviewer);
        Assert.Equal(HttpStatusCode.OK, reviewer.StatusCode);
        Assert.Single(manager.Invocations);
    }

    [Fact]
    public async Task UpdateSummary_PassesTheReviewerRole_SoOnlyReviewersGetUnseenPendingRequests()
    {
        await using var api = await new ProductionPipelineTestApi().StartAsync();
        var manager = api.DataCorrections;
        manager.Setup(m => m.GetUpdateSummaryAsync(UserId, false, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DataCorrectionUpdateSummary { UpdatedOwnRequestIds = [4] });
        manager.Setup(m => m.GetUpdateSummaryAsync(UserId, true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DataCorrectionUpdateSummary { UpdatedOwnRequestIds = [4], UnseenPendingRequestIds = [6, 7] });

        var regular = await ReadJsonAsync(await api.SendAsync(HttpMethod.Get, Base + "UpdateSummary"));
        Assert.Equal((1, 0), (regular.GetProperty("notificationCount").GetInt32(), regular.GetProperty("unseenPendingRequestCount").GetInt32()));

        var reviewer = await ReadJsonAsync(await api.SendAsync(HttpMethod.Get, Base + "UpdateSummary", roles: QlarissaRoles.Reviewer));
        Assert.Equal((3, 2), (reviewer.GetProperty("notificationCount").GetInt32(), reviewer.GetProperty("unseenPendingRequestCount").GetInt32()));
    }

    [Fact]
    public async Task Create_BindsTheProposedDataOfEachKind()
    {
        await using var api = await new ProductionPipelineTestApi().StartAsync();
        var manager = api.DataCorrections;
        DailyPrice? proposedPrice = null;
        manager.Setup(m => m.CreateAsync(UserId, 3, new DateOnly(2026, 6, 12), CorrectionOperation.Update,
                It.IsAny<DailyPrice?>(), "Average is wrong", It.IsAny<CancellationToken>()))
            .Callback((string _, int _, DateOnly _, CorrectionOperation _, DailyPrice? data, string _, CancellationToken _) => proposedPrice = data)
            .ReturnsAsync(Result.Ok<SecurityDataCorrectionRequest>(new DailyPriceCorrectionRequest { Id = 11 }));
        manager.Setup(m => m.CreateAsync<DividendPayout>(UserId, 3, new DateOnly(2026, 3, 2), CorrectionOperation.Delete,
                null, "Never paid", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Ok<SecurityDataCorrectionRequest>(new DividendPayoutCorrectionRequest { Id = 12 }));
        Split? proposedSplit = null;
        manager.Setup(m => m.CreateAsync(UserId, 3, new DateOnly(2025, 1, 7), CorrectionOperation.Add,
                It.IsAny<Split?>(), "Split is missing", It.IsAny<CancellationToken>()))
            .Callback((string _, int _, DateOnly _, CorrectionOperation _, Split? data, string _, CancellationToken _) => proposedSplit = data)
            .ReturnsAsync(Result.Ok<SecurityDataCorrectionRequest>(new SplitCorrectionRequest { Id = 13 }));

        using var price = await api.SendAsync(HttpMethod.Post, Base + "Create", """
            {"kind":"dailyPrice","securityId":3,"dataPointDate":"2026-06-12","operation":"update","explanation":"Average is wrong",
             "proposedData":{"date":"2026-06-12","open":10,"high":12,"low":9,"close":11,"average":10.5}}
            """);
        Assert.Equal(11, (await ReadJsonAsync(price)).GetProperty("id").GetInt32());
        Assert.Equal((new DateOnly(2026, 6, 12), 10.5), (proposedPrice!.Date, proposedPrice.Average));

        using var payout = await api.SendAsync(HttpMethod.Post, Base + "Create",
            """{"kind":"dividendPayout","securityId":3,"dataPointDate":"2026-03-02","operation":"delete","explanation":"Never paid"}""");
        Assert.Equal(12, (await ReadJsonAsync(payout)).GetProperty("id").GetInt32());

        // A missing split at a date the user chose; the discriminator does not have to come first.
        using var split = await api.SendAsync(HttpMethod.Post, Base + "Create", """
            {"securityId":3,"dataPointDate":"2025-01-07","operation":"add","explanation":"Split is missing",
             "proposedData":{"date":"2025-01-07","splitRatio":4},"kind":"split"}
            """);
        Assert.Equal(13, (await ReadJsonAsync(split)).GetProperty("id").GetInt32());
        Assert.Equal((new DateOnly(2025, 1, 7), 4.0), (proposedSplit!.Date, proposedSplit.SplitRatio));
    }

    [Theory]
    [InlineData("""{"securityId":3,"dataPointDate":"2026-06-12","operation":"delete","explanation":"x"}""", "kind")]
    [InlineData("""{"kind":"dailyPrice","securityId":3,"dataPointDate":"2026-06-12","explanation":"x"}""", "Operation")]
    [InlineData("""{"kind":"dailyPrice","securityId":3,"operation":"delete","explanation":"x"}""", "DataPointDate")]
    [InlineData("""{"kind":"dailyPrice","dataPointDate":"2026-06-12","operation":"delete","explanation":"x"}""", "SecurityId")]
    [InlineData("""{"kind":"index","securityId":3,"dataPointDate":"2026-06-12","operation":"delete","explanation":"x"}""", null)]
    [InlineData("""{"kind":"dailyPrice","securityId":3,"dataPointDate":"2026-06-12","operation":2,"explanation":"x"}""", null)]
    [InlineData("""{"kind":"dailyPrice","securityId":3,"dataPointDate":"2026-06-12","operation":"remove","explanation":"x"}""", null)]
    public async Task Create_InvalidBody_IsValidationProblem_AndNeverReachesManager(string body, string? field)
    {
        await using var api = await new ProductionPipelineTestApi().StartAsync();

        using var response = await api.SendAsync(HttpMethod.Post, Base + "Create", body);

        var errors = (await AssertProblemAsync(response, HttpStatusCode.BadRequest)).GetProperty("errors");
        Assert.NotEmpty(errors.EnumerateObject());
        if (field is not null)
            Assert.True(errors.TryGetProperty(field, out _), $"Expected an error for '{field}' in {errors}");
        api.DataCorrections.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task AddRevision_BindsTheKindAndPassesTheReviewerRole()
    {
        await using var api = await new ProductionPipelineTestApi().StartAsync();
        api.DataCorrections.Setup(m => m.AddRevisionAsync<Split>(4, UserId, true, CorrectionOperation.Delete, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Ok(new CorrectionRevision<Split> { Number = 2 }));
        api.DataCorrections.Setup(m => m.AddRevisionAsync(4, UserId, false, CorrectionOperation.Update, It.IsAny<Split?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Fail(new ForbiddenError("Only the requester or a reviewer can change the suggested data.")));

        using var reviewer = await api.SendAsync(HttpMethod.Post, Base + "AddRevision?id=4",
            """{"kind":"split","operation":"delete"}""", roles: QlarissaRoles.Reviewer);
        Assert.Equal(HttpStatusCode.OK, reviewer.StatusCode);

        using var otherUser = await api.SendAsync(HttpMethod.Post, Base + "AddRevision?id=4",
            """{"kind":"split","operation":"update","proposedData":{"date":"2025-01-07","splitRatio":2}}""");
        var problem = await AssertProblemAsync(otherUser, HttpStatusCode.Forbidden);
        Assert.Equal("Only the requester or a reviewer can change the suggested data.", problem.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task ManagerFailures_MapToNotFoundConflictForbiddenAndBadRequest()
    {
        await using var api = await new ProductionPipelineTestApi().StartAsync();
        var manager = api.DataCorrections;
        manager.Setup(m => m.GetDetailsAsync(9, UserId, false, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Fail(new NotFoundError("Data correction request with ID '9' not found.")));
        manager.SetupSequence(m => m.AddMessageAsync(5, UserId, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Fail(new ConflictError("The request is already closed (Rejected).")))
            .ReturnsAsync(Result.Fail(new ValidationError("The message is 1001 characters long, but it must not be longer than 1000 characters.")));
        manager.Setup(m => m.WithdrawAsync(5, UserId, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Fail(new ForbiddenError("Only the requester can withdraw the request.")));

        await AssertProblemAsync(await api.SendAsync(HttpMethod.Get, Base + "Get?id=9"), HttpStatusCode.NotFound);

        var closed = await AssertProblemAsync(await api.SendAsync(HttpMethod.Post, Base + "AddMessage?id=5", """{"text":"Hi"}"""), HttpStatusCode.Conflict);
        Assert.Equal("The request is already closed (Rejected).", closed.GetProperty("detail").GetString());
        var tooLong = await AssertProblemAsync(await api.SendAsync(HttpMethod.Post, Base + "AddMessage?id=5", """{"text":"Hi"}"""), HttpStatusCode.BadRequest);
        Assert.Contains("1000 characters", tooLong.GetProperty("detail").GetString());

        // The body of Withdraw is optional.
        await AssertProblemAsync(await api.SendAsync(HttpMethod.Post, Base + "Withdraw?id=5"), HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Get_ReturnsTheKindSpecificDetail_WithDeletedUsersPermissionsAndTheMessageLimit()
    {
        var openedAt = new DateTime(2026, 6, 15, 8, 0, 0, DateTimeKind.Utc);
        var request = new DailyPriceCorrectionRequest
        {
            Id = 7,
            SecurityId = 3,
            DataPointDate = new DateOnly(2026, 6, 12),
            RequestedByUserId = null,
            OpenedAt = openedAt,
            LastActivityAt = openedAt.AddHours(2),
            Status = CorrectionStatus.ApprovedWithChanges,
            ClosedAt = openedAt.AddHours(2),
            ClosedByUserId = "reviewer",
            ApprovedRevisionNumber = 2,
            FixCandidateRevisionNumber = 2,
            Original = new DailyPrice { Date = new DateOnly(2026, 6, 12), Open = 10, High = 12, Low = 9, Close = 11, Average = 9.2 },
            Revisions =
            [
                new CorrectionRevision<DailyPrice>
                {
                    Number = 1, AuthorUserId = null, IsByRequester = true, CreatedAt = openedAt, Operation = CorrectionOperation.Update,
                    ProposedData = new DailyPrice { Date = new DateOnly(2026, 6, 12), Open = 10, High = 12, Low = 9, Close = 11, Average = 10.5 },
                },
                new CorrectionRevision<DailyPrice>
                {
                    Number = 2, AuthorUserId = "reviewer", CreatedAt = openedAt.AddHours(1), Operation = CorrectionOperation.Delete,
                    BaseData = new DailyPrice { Date = new DateOnly(2026, 6, 12), Open = 5, High = 6, Low = 4.5, Close = 5.5, Average = 4.6 },
                },
            ],
            Messages = [new CorrectionMessage { Id = 1, AuthorUserId = UserId, CreatedAt = openedAt.AddMinutes(5), Text = "Same here" }],
            Upvotes = [new CorrectionUpvote { UserId = UserId, CreatedAt = openedAt }],
        };
        await using var api = await new ProductionPipelineTestApi().StartAsync();
        api.DataCorrections.Setup(m => m.GetDetailsAsync(7, UserId, false, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Ok(new DataCorrectionRequestDetails
            {
                Request = request,
                SecurityName = "Alpha Inc.",
                SecuritySymbol = "AAA",
                UserDisplayNames = new Dictionary<string, string> { ["reviewer"] = "Rex Reviewer", [UserId] = "Me" },
                HasUpvoted = true,
                Permissions = new DataCorrectionPermissions { CanUpvote = false, CanPostMessage = false },
                RevisionProblems = new Dictionary<int, string> { [2] = "The stored daily price changed." },
                LastStoredDate = new DateOnly(2026, 6, 12),
            }));

        var detail = await ReadJsonAsync(await api.SendAsync(HttpMethod.Get, Base + "Get?id=7"));

        Assert.Equal("dailyPrice", detail.GetProperty("kind").GetString());
        Assert.Equal("approvedWithChanges", detail.GetProperty("status").GetString());
        Assert.Equal("AAA", detail.GetProperty("securitySymbol").GetString());
        Assert.Equal("2026-06-12", detail.GetProperty("dataPointDate").GetString());
        Assert.True(detail.GetProperty("requester").GetProperty("isDeleted").GetBoolean());
        Assert.Equal("Rex Reviewer", detail.GetProperty("closedBy").GetProperty("displayName").GetString());
        Assert.Equal(9.2, detail.GetProperty("original").GetProperty("average").GetDouble());
        Assert.Equal((2, 2), (detail.GetProperty("fixCandidateRevisionNumber").GetInt32(), detail.GetProperty("approvedRevisionNumber").GetInt32()));

        var revisions = detail.GetProperty("revisions");
        Assert.Equal(JsonValueKind.Null, revisions[0].GetProperty("author").GetProperty("displayName").ValueKind);
        Assert.True(revisions[0].GetProperty("author").GetProperty("isDeleted").GetBoolean());
        Assert.True(revisions[0].GetProperty("isByRequester").GetBoolean());
        Assert.Equal("update", revisions[0].GetProperty("operation").GetString());
        Assert.Equal(10.5, revisions[0].GetProperty("proposedData").GetProperty("average").GetDouble());
        Assert.Equal("Rex Reviewer", revisions[1].GetProperty("author").GetProperty("displayName").GetString());
        Assert.Equal("delete", revisions[1].GetProperty("operation").GetString());
        Assert.Equal(JsonValueKind.Null, revisions[1].GetProperty("proposedData").ValueKind);
        // Revision 1 has no own base, so its base is the original; revision 2 was made against a rescaled stored price.
        Assert.Equal((9.2, 4.6), (revisions[0].GetProperty("baseData").GetProperty("average").GetDouble(), revisions[1].GetProperty("baseData").GetProperty("average").GetDouble()));
        Assert.Equal(JsonValueKind.Null, revisions[0].GetProperty("problem").ValueKind);
        Assert.Equal("The stored daily price changed.", revisions[1].GetProperty("problem").GetString());

        var message = Assert.Single(detail.GetProperty("messages").EnumerateArray());
        Assert.True(message.GetProperty("author").GetProperty("isCurrentUser").GetBoolean());
        Assert.Equal("2026-06-15T08:05:00Z", message.GetProperty("createdAt").GetString());

        Assert.Equal((1, true), (detail.GetProperty("upvoteCount").GetInt32(), detail.GetProperty("hasUpvoted").GetBoolean()));
        Assert.False(detail.GetProperty("permissions").GetProperty("canPostMessage").GetBoolean());
        Assert.Equal(1000, detail.GetProperty("maxMessageLength").GetInt32());
        Assert.Equal(JsonValueKind.Null, detail.GetProperty("storedDataPointDates").ValueKind);
        Assert.Equal("2026-06-12", detail.GetProperty("lastStoredDate").GetString());
    }

    [Fact]
    public async Task ListUpdateSummaryAndActivityStamp_UseCamelCaseValues()
    {
        var lastActivityAt = new DateTime(2026, 6, 15, 9, 30, 0, DateTimeKind.Utc);
        await using var api = await new ProductionPipelineTestApi().StartAsync();
        var manager = api.DataCorrections;
        manager.Setup(m => m.GetSummariesAsync(UserId, It.IsAny<CancellationToken>())).ReturnsAsync(
        [
            new DataCorrectionRequestSummary
            {
                Id = 4, Kind = CorrectionDataKind.Split, DataPointDate = new DateOnly(2025, 1, 7), Operation = CorrectionOperation.Add, Status = CorrectionStatus.Pending,
                SecurityId = 3, SecurityName = "Alpha Inc.", SecuritySymbol = "AAA", RequestedByUserId = UserId,
                RequesterDisplayName = "Me", LastActivityAt = lastActivityAt, UpvoteCount = 2, MessageCount = 3, HasUpdates = true,
            },
        ]);
        manager.Setup(m => m.GetUpdateSummaryAsync(UserId, It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DataCorrectionUpdateSummary { UpdatedOwnRequestIds = [4, 8], UnseenPendingRequestIds = [11] });
        manager.Setup(m => m.GetListStampAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DataCorrectionListStamp { RequestCount = 3, LastActivityAt = lastActivityAt });
        manager.Setup(m => m.GetLastActivityAtAsync(4, It.IsAny<CancellationToken>())).ReturnsAsync(Result.Ok(lastActivityAt));

        var summary = Assert.Single((await ReadJsonAsync(await api.SendAsync(HttpMethod.Get, Base + "List"))).EnumerateArray());
        Assert.Equal(("split", "add", "pending"),
            (summary.GetProperty("kind").GetString(), summary.GetProperty("operation").GetString(), summary.GetProperty("status").GetString()));
        Assert.True(summary.GetProperty("requester").GetProperty("isCurrentUser").GetBoolean());
        Assert.True(summary.GetProperty("hasUpdates").GetBoolean());
        Assert.Equal("2025-01-07", summary.GetProperty("dataPointDate").GetString());
        Assert.False(summary.TryGetProperty("requestedByUserId", out _));

        var updates = await ReadJsonAsync(await api.SendAsync(HttpMethod.Get, Base + "UpdateSummary"));
        Assert.Equal(3, updates.GetProperty("notificationCount").GetInt32());
        Assert.Equal(2, updates.GetProperty("updatedOwnRequestCount").GetInt32());
        Assert.Equal([4, 8], updates.GetProperty("updatedOwnRequestIds").EnumerateArray().Select(id => id.GetInt32()));
        Assert.Equal(1, updates.GetProperty("unseenPendingRequestCount").GetInt32());
        Assert.Equal([11], updates.GetProperty("unseenPendingRequestIds").EnumerateArray().Select(id => id.GetInt32()));

        var listStamp = await ReadJsonAsync(await api.SendAsync(HttpMethod.Get, Base + "ListStamp"));
        Assert.Equal(3, listStamp.GetProperty("requestCount").GetInt32());
        Assert.Equal("2026-06-15T09:30:00Z", listStamp.GetProperty("lastActivityAt").GetString());

        var stamp = await ReadJsonAsync(await api.SendAsync(HttpMethod.Get, Base + "ActivityStamp?id=4"));
        Assert.Equal("2026-06-15T09:30:00Z", stamp.GetProperty("lastActivityAt").GetString());

        var settings = await ReadJsonAsync(await api.SendAsync(HttpMethod.Get, Base + "Settings"));
        Assert.Equal(1000, settings.GetProperty("maxMessageLength").GetInt32());
    }

    [Fact]
    public async Task SplitAndPayoutDataPoints_AreIdentifiedByTheirDate_WithoutAnId()
    {
        var split = new SplitCorrectionRequest
        {
            Id = 8, DataPointDate = new DateOnly(2025, 1, 7), Original = new Split { Id = 41, Date = new DateOnly(2025, 1, 7), SplitRatio = 2 },
            Revisions = [new CorrectionRevision<Split> { Number = 1, Operation = CorrectionOperation.Update, ProposedData = new Split { Id = 42, Date = new DateOnly(2025, 1, 7), SplitRatio = 4 } }],
        };
        var payout = new DividendPayoutCorrectionRequest
        {
            Id = 9, DataPointDate = new DateOnly(2026, 3, 2), Original = new DividendPayout { Id = 43, PayoutDate = new DateOnly(2026, 3, 2), PayoutAmount = 1 },
        };
        await using var api = await new ProductionPipelineTestApi().StartAsync();
        api.DataCorrections.Setup(m => m.GetDetailsAsync(8, UserId, false, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Ok(new DataCorrectionRequestDetails
            {
                Request = split, Permissions = new DataCorrectionPermissions(),
                StoredDataPointDates = [new DateOnly(2019, 6, 28), new DateOnly(2025, 1, 7)],
            }));
        api.DataCorrections.Setup(m => m.GetDetailsAsync(9, UserId, false, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Ok(new DataCorrectionRequestDetails { Request = payout, Permissions = new DataCorrectionPermissions() }));

        var splitDetail = await ReadJsonAsync(await api.SendAsync(HttpMethod.Get, Base + "Get?id=8"));
        Assert.Equal("split", splitDetail.GetProperty("kind").GetString());
        Assert.Equal(["date", "splitRatio"], splitDetail.GetProperty("original").EnumerateObject().Select(property => property.Name));
        Assert.Equal(["date", "splitRatio"],
            splitDetail.GetProperty("revisions")[0].GetProperty("proposedData").EnumerateObject().Select(property => property.Name));
        Assert.Equal(["2019-06-28", "2025-01-07"], splitDetail.GetProperty("storedDataPointDates").EnumerateArray().Select(date => date.GetString()));

        var payoutDetail = await ReadJsonAsync(await api.SendAsync(HttpMethod.Get, Base + "Get?id=9"));
        Assert.Equal(["payoutDate", "payoutAmount"], payoutDetail.GetProperty("original").EnumerateObject().Select(property => property.Name));
    }

    [Fact]
    public async Task Endpoints_RequireAnAuthenticatedUser()
    {
        await using var api = await new ProductionPipelineTestApi().StartAsync();

        await AssertProblemAsync(await api.SendAsync(HttpMethod.Get, Base + "List", authenticated: false), HttpStatusCode.Unauthorized);
        await AssertProblemAsync(await api.SendAsync(HttpMethod.Post, Base + "Approve?id=1", """{"revisionNumber":1}""", authenticated: false),
            HttpStatusCode.Unauthorized);
        api.DataCorrections.VerifyNoOtherCalls();
    }
}
