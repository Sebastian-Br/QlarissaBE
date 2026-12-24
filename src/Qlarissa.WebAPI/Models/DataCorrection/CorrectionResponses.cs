using System.Text.Json.Serialization;
using Qlarissa.Application.Models;
using Qlarissa.Domain.Securities.DataCorrection;
using Qlarissa.WebAPI.Models.Security.MarketData;

namespace Qlarissa.WebAPI.Models.DataCorrection;

/// <summary>
/// A user who took part in a request, as shown to the current user. User Ids are not exposed. A deleted account is shown
/// with isDeleted true and no display name.
/// </summary>
public sealed class CorrectionParticipant
{
    /// <summary>The display name, or the user name if no display name is set; null for a deleted account.</summary>
    public string? DisplayName { get; set; }

    public bool IsDeleted { get; set; }

    /// <summary>Whether this is the user who made the API call.</summary>
    public bool IsCurrentUser { get; set; }

    public static CorrectionParticipant For(string? userId, string? displayName, string currentUserId) =>
        userId is null
            ? new CorrectionParticipant { IsDeleted = true }
            : new CorrectionParticipant { DisplayName = displayName, IsCurrentUser = userId == currentUserId };
}

/// <summary>A request in the list of DataCorrection/List, as seen by the current user.</summary>
public sealed class CorrectionRequestSummary
{
    public int Id { get; set; }

    [JsonConverter(typeof(CamelCaseEnumConverter<CorrectionDataKind>))]
    public CorrectionDataKind Kind { get; set; }

    /// <summary>The date that identifies the reported data point within the security.</summary>
    public DateOnly DataPointDate { get; set; }

    /// <summary>The operation of the latest revision, which is what the request currently suggests.</summary>
    [JsonConverter(typeof(CamelCaseEnumConverter<CorrectionOperation>))]
    public CorrectionOperation Operation { get; set; }

    [JsonConverter(typeof(CamelCaseEnumConverter<CorrectionStatus>))]
    public CorrectionStatus Status { get; set; }

    public int SecurityId { get; set; }

    public string SecurityName { get; set; } = string.Empty;

    public string SecuritySymbol { get; set; } = string.Empty;

    public required CorrectionParticipant Requester { get; set; }

    public DateTime OpenedAt { get; set; }

    public DateTime LastActivityAt { get; set; }

    public DateTime? ClosedAt { get; set; }

    public int UpvoteCount { get; set; }

    public bool HasUpvoted { get; set; }

    public int MessageCount { get; set; }

    /// <summary>True for the current user's own requests that someone else changed since the user last viewed them.</summary>
    public bool HasUpdates { get; set; }

    public static CorrectionRequestSummary FromApplicationModel(DataCorrectionRequestSummary summary, string currentUserId) => new()
    {
        Id = summary.Id,
        Kind = summary.Kind,
        DataPointDate = summary.DataPointDate,
        Operation = summary.Operation,
        Status = summary.Status,
        SecurityId = summary.SecurityId,
        SecurityName = summary.SecurityName,
        SecuritySymbol = summary.SecuritySymbol,
        Requester = CorrectionParticipant.For(summary.RequestedByUserId, summary.RequesterDisplayName, currentUserId),
        OpenedAt = summary.OpenedAt,
        LastActivityAt = summary.LastActivityAt,
        ClosedAt = summary.ClosedAt,
        UpvoteCount = summary.UpvoteCount,
        HasUpvoted = summary.HasUpvoted,
        MessageCount = summary.MessageCount,
        HasUpdates = summary.HasUpdates,
    };
}

/// <summary>
/// A request with its whole history, as seen by the current user (DataCorrection/Get). The "kind" property selects the
/// shape of "original" and of the revisions' "proposedData".
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = CorrectionKindNames.PropertyName)]
[JsonDerivedType(typeof(DailyPriceCorrectionRequestDetail), CorrectionKindNames.DailyPrice)]
[JsonDerivedType(typeof(DividendPayoutCorrectionRequestDetail), CorrectionKindNames.DividendPayout)]
[JsonDerivedType(typeof(SplitCorrectionRequestDetail), CorrectionKindNames.Split)]
public abstract class CorrectionRequestDetail
{
    public int Id { get; set; }

    public int SecurityId { get; set; }

    public string SecurityName { get; set; } = string.Empty;

    public string SecuritySymbol { get; set; } = string.Empty;

    /// <summary>The date that identifies the reported data point within the security; every proposed data point has it.</summary>
    public DateOnly DataPointDate { get; set; }

    [JsonConverter(typeof(CamelCaseEnumConverter<CorrectionStatus>))]
    public CorrectionStatus Status { get; set; }

    public CorrectionParticipant Requester { get; set; } = new();

    public DateTime OpenedAt { get; set; }

    public DateTime LastActivityAt { get; set; }

    public DateTime? ClosedAt { get; set; }

    /// <summary>Who approved, rejected or withdrew the request; null while it is pending.</summary>
    public CorrectionParticipant? ClosedBy { get; set; }

    /// <summary>The number of the revision a reviewer flagged as the most likely fix; null if none is flagged.</summary>
    public int? FixCandidateRevisionNumber { get; set; }

    /// <summary>The number of the approved revision; null unless the request was approved.</summary>
    public int? ApprovedRevisionNumber { get; set; }

    public int UpvoteCount { get; set; }

    public bool HasUpvoted { get; set; }

    /// <summary>The message trail, oldest first (ordered by the server's arrival time).</summary>
    public List<CorrectionMessageModel> Messages { get; set; } = [];

    /// <summary>What the current user may do with the request right now.</summary>
    public DataCorrectionPermissions Permissions { get; set; } = new();

    /// <summary>The longest message (after trimming) the server accepts, for a character counter.</summary>
    public int MaxMessageLength { get; set; }

    /// <summary>
    /// For a request about a missing data point that the current user may revise: the dates that already have a stored data
    /// point of this kind, which a revision cannot add. Null otherwise.
    /// </summary>
    public IReadOnlyList<DateOnly>? StoredDataPointDates { get; set; }

    /// <summary>
    /// For a pending request: the security's last stored day. Corrections cannot affect later days (neither the reported nor a
    /// proposed date); the automatic updates fill them. Null for closed requests.
    /// </summary>
    public DateOnly? LastStoredDate { get; set; }

    public static CorrectionRequestDetail FromApplicationModel(DataCorrectionRequestDetails details, string currentUserId, int maxMessageLength)
    {
        CorrectionParticipant ParticipantOf(string? userId) =>
            CorrectionParticipant.For(userId, userId is null ? null : details.UserDisplayNames.GetValueOrDefault(userId), currentUserId);

        var request = details.Request;
        CorrectionRequestDetail detail = request switch
        {
            DailyPriceCorrectionRequest dailyPriceRequest => new DailyPriceCorrectionRequestDetail().WithData(dailyPriceRequest, ParticipantOf, details.RevisionProblems),
            DividendPayoutCorrectionRequest payoutRequest => new DividendPayoutCorrectionRequestDetail().WithData(payoutRequest, ParticipantOf, details.RevisionProblems),
            SplitCorrectionRequest splitRequest => new SplitCorrectionRequestDetail().WithData(splitRequest, ParticipantOf, details.RevisionProblems),
            _ => throw new NotSupportedException($"Unsupported correction request type: {request.GetType().Name}"),
        };

        detail.Id = request.Id;
        detail.SecurityId = request.SecurityId;
        detail.SecurityName = details.SecurityName;
        detail.SecuritySymbol = details.SecuritySymbol;
        detail.DataPointDate = request.DataPointDate;
        detail.Status = request.Status;
        detail.Requester = ParticipantOf(request.RequestedByUserId);
        detail.OpenedAt = request.OpenedAt;
        detail.LastActivityAt = request.LastActivityAt;
        detail.ClosedAt = request.ClosedAt;
        detail.ClosedBy = request.IsPending ? null : ParticipantOf(request.ClosedByUserId);
        detail.FixCandidateRevisionNumber = request.FixCandidateRevisionNumber;
        detail.ApprovedRevisionNumber = request.ApprovedRevisionNumber;
        detail.UpvoteCount = request.Upvotes.Count;
        detail.HasUpvoted = details.HasUpvoted;
        detail.Messages = request.Messages
            .OrderBy(message => message.CreatedAt)
            .ThenBy(message => message.Id)
            .Select(message => new CorrectionMessageModel
            {
                Id = message.Id,
                Author = ParticipantOf(message.AuthorUserId),
                CreatedAt = message.CreatedAt,
                Text = message.Text,
            })
            .ToList();
        detail.Permissions = details.Permissions;
        detail.MaxMessageLength = maxMessageLength;
        detail.StoredDataPointDates = details.StoredDataPointDates;
        detail.LastStoredDate = details.LastStoredDate;
        return detail;
    }
}

public abstract class CorrectionRequestDetail<TModel, TData> : CorrectionRequestDetail
    where TModel : class, IMarketDataModel<TModel, TData>
    where TData : class
{
    /// <summary>
    /// A copy of the stored data point the requester reported, taken when the request was opened; null for a missing
    /// data point.
    /// </summary>
    public TModel? Original { get; set; }

    /// <summary>The suggested fixes, oldest first. Revision 1 is the requester's initial proposal.</summary>
    public List<CorrectionRevisionModel<TModel>> Revisions { get; set; } = [];

    internal CorrectionRequestDetail<TModel, TData> WithData(
        SecurityDataCorrectionRequest<TData> request,
        Func<string?, CorrectionParticipant> participantOf,
        IReadOnlyDictionary<int, string> revisionProblems)
    {
        Original = request.Original is null ? null : TModel.FromDomain(request.Original);
        Revisions = request.Revisions
            .OrderBy(revision => revision.Number)
            .Select(revision => new CorrectionRevisionModel<TModel>
            {
                Number = revision.Number,
                Author = participantOf(revision.AuthorUserId),
                IsByRequester = revision.IsByRequester,
                CreatedAt = revision.CreatedAt,
                Operation = revision.Operation,
                ProposedData = revision.ProposedData is null ? null : TModel.FromDomain(revision.ProposedData),
                BaseData = request.BaseOf(revision) is TData baseData ? TModel.FromDomain(baseData) : null,
                Problem = revisionProblems.GetValueOrDefault(revision.Number),
            })
            .ToList();
        return this;
    }
}

public sealed class DailyPriceCorrectionRequestDetail : CorrectionRequestDetail<DailyPrice, Domain.Securities.MarketData.DailyPrice>;

public sealed class DividendPayoutCorrectionRequestDetail : CorrectionRequestDetail<CorrectionDividendPayout, Domain.Securities.MarketData.DividendPayout>;

public sealed class SplitCorrectionRequestDetail : CorrectionRequestDetail<CorrectionSplit, Domain.Securities.MarketData.Split>;

/// <summary>One version of the suggested fix.</summary>
public sealed class CorrectionRevisionModel<TModel> where TModel : class
{
    /// <summary>Identifies the revision within its request (1, 2, 3, ...).</summary>
    public int Number { get; set; }

    public CorrectionParticipant Author { get; set; } = new();

    /// <summary>Whether the requester authored the revision; stays true after the requester's account was deleted.</summary>
    public bool IsByRequester { get; set; }

    public DateTime CreatedAt { get; set; }

    [JsonConverter(typeof(CamelCaseEnumConverter<CorrectionOperation>))]
    public CorrectionOperation Operation { get; set; }

    /// <summary>The proposed data point; null for a deletion.</summary>
    public TModel? ProposedData { get; set; }

    /// <summary>
    /// The stored data point the revision was made against (the original for revision 1); null for a missing data point.
    /// Compare the proposal with this, not with the original: the stored data may have changed in between (for example
    /// after a split rescaled it).
    /// </summary>
    public TModel? BaseData { get; set; }

    /// <summary>
    /// For a pending request: why this revision cannot be applied to the stored data as it is now (approving it would
    /// fail); null if it can be applied.
    /// </summary>
    public string? Problem { get; set; }
}

public sealed class CorrectionMessageModel
{
    public int Id { get; set; }

    public CorrectionParticipant Author { get; set; } = new();

    public DateTime CreatedAt { get; set; }

    public string Text { get; set; } = string.Empty;
}

/// <summary>What the update badge counts for the current user (DataCorrection/UpdateSummary).</summary>
public sealed class CorrectionUpdateSummary
{
    /// <summary>The number of badge dots: updated own requests plus unseen pending requests (the two never overlap).</summary>
    public int NotificationCount { get; set; }

    /// <summary>The user's own requests that someone else changed since the user last viewed them.</summary>
    public int UpdatedOwnRequestCount { get; set; }

    public IReadOnlyList<int> UpdatedOwnRequestIds { get; set; } = [];

    /// <summary>For reviewers: pending requests of other users the reviewer has never viewed; always 0 for other users.</summary>
    public int UnseenPendingRequestCount { get; set; }

    public IReadOnlyList<int> UnseenPendingRequestIds { get; set; } = [];

    public static CorrectionUpdateSummary FromApplicationModel(DataCorrectionUpdateSummary summary) => new()
    {
        NotificationCount = summary.UpdatedOwnRequestIds.Count + summary.UnseenPendingRequestIds.Count,
        UpdatedOwnRequestCount = summary.UpdatedOwnRequestIds.Count,
        UpdatedOwnRequestIds = summary.UpdatedOwnRequestIds,
        UnseenPendingRequestCount = summary.UnseenPendingRequestIds.Count,
        UnseenPendingRequestIds = summary.UnseenPendingRequestIds,
    };
}

/// <summary>A cheap fingerprint of the request list (DataCorrection/ListStamp); offer a refresh when it differs.</summary>
public sealed class CorrectionListStamp
{
    public int RequestCount { get; set; }

    /// <summary>The latest activity of any request; null if there are no requests.</summary>
    public DateTime? LastActivityAt { get; set; }
}

/// <summary>When a request last changed (DataCorrection/ActivityStamp); reload the details only when it differs.</summary>
public sealed class CorrectionActivityStamp
{
    public DateTime LastActivityAt { get; set; }
}

/// <summary>Limits the client needs before a request exists, e.g. for the message counter when opening one (DataCorrection/Settings).</summary>
public sealed class CorrectionSettings
{
    /// <summary>The longest message (after trimming) the server accepts.</summary>
    public int MaxMessageLength { get; set; }
}

/// <summary>The response of DataCorrection/Create.</summary>
public sealed class CreatedCorrectionRequest
{
    public int Id { get; set; }
}
