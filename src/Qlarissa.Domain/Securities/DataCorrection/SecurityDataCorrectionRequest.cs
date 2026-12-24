namespace Qlarissa.Domain.Securities.DataCorrection;

/// <summary>
/// A user's report that stored market data of a security is incorrect, missing, or should not exist. The request carries
/// its discussion (messages), the history of suggested fixes (revisions), upvotes, and the reviewer's decision.
/// </summary>
/// <remarks>
/// This type only holds data. The rules for opening and changing a request (who may do what, and when) are enforced by
/// the Application layer, which is the only place that should change a request.
/// User Id properties are null when that user account was deleted; the request and its revisions are kept, but the
/// deleted user's messages, upvotes and view records are removed.
/// </remarks>
public abstract class SecurityDataCorrectionRequest
{
    public int Id { get; set; }

    public int SecurityId { get; set; }

    /// <summary>
    /// The date that identifies the disputed data point within the security: daily prices, dividend payouts and splits are
    /// identified by their date. For a reported missing data point, it is the date of the initial proposal. Set when the
    /// request is opened and never changed; proposals may have another date, for example to correct the date of a split.
    /// </summary>
    public DateOnly DataPointDate { get; set; }

    /// <summary>Null if the requester's account was deleted.</summary>
    public string? RequestedByUserId { get; set; }

    public DateTime OpenedAt { get; set; }

    /// <summary>When the request last changed (new message, revision, fix candidate, or decision). Upvotes do not count as activity.</summary>
    public DateTime LastActivityAt { get; set; }

    /// <summary>Who made the last change; null if that user's account was deleted.</summary>
    public string? LastActivityByUserId { get; set; }

    /// <summary>
    /// When someone other than the requester last changed the request (upvotes excluded); null if only the requester has.
    /// Compared with the requester's last view, this tells whether the request has updates for the requester. Unlike
    /// <see cref="LastActivityAt"/>, it is not overwritten when the requester acts afterwards.
    /// </summary>
    public DateTime? LastActivityByOthersAt { get; set; }

    public CorrectionStatus Status { get; set; } = CorrectionStatus.Pending;

    public DateTime? ClosedAt { get; set; }

    public string? ClosedByUserId { get; set; }

    /// <summary>The number of the revision a reviewer approved; null unless the request was approved.</summary>
    public int? ApprovedRevisionNumber { get; set; }

    /// <summary>The number of the revision a reviewer flagged as the most likely fix; null if no revision is flagged.</summary>
    public int? FixCandidateRevisionNumber { get; set; }

    /// <summary>The message trail, oldest first. The requester's explanation is the first message.</summary>
    public List<CorrectionMessage> Messages { get; set; } = [];

    public List<CorrectionUpvote> Upvotes { get; set; } = [];

    public abstract CorrectionDataKind Kind { get; }

    public bool IsPending => Status == CorrectionStatus.Pending;

    public bool HasUpvoted(string userId) => Upvotes.Any(upvote => upvote.UserId == userId);

    /// <summary>Finds a revision by its number within this request; null if there is no such revision.</summary>
    public abstract CorrectionRevision? FindRevision(int revisionNumber);

    /// <summary>The revisions without their kind-specific proposed data, for code that handles every kind of request alike.</summary>
    public abstract IReadOnlyList<CorrectionRevision> RevisionsOfAnyKind { get; }
}

/// <summary>
/// The part of a correction request that depends on the kind of market data: the original data point and the revisions
/// with their proposed data.
/// </summary>
/// <typeparam name="TData">The market data type the request is about (for example <see cref="MarketData.DailyPrice"/>).</typeparam>
public abstract class SecurityDataCorrectionRequest<TData> : SecurityDataCorrectionRequest
    where TData : class
{
    /// <summary>
    /// A copy of the stored data point that the requester considers incorrect, taken when the request was opened, so later
    /// changes to the market data do not alter it. Null when the requester reports a data point that is missing.
    /// An Id on the copy has no meaning; it does not refer to the stored data point.
    /// </summary>
    public TData? Original { get; set; }

    /// <summary>The history of suggested fixes. Revision 1 is the requester's initial proposal.</summary>
    public List<CorrectionRevision<TData>> Revisions { get; set; } = [];

    /// <summary>The revision with the highest number; null only before the request has been opened.</summary>
    public CorrectionRevision<TData>? LatestRevision => Revisions.MaxBy(revision => revision.Number);

    public override CorrectionRevision<TData>? FindRevision(int revisionNumber) =>
        Revisions.FirstOrDefault(revision => revision.Number == revisionNumber);

    /// <summary>The stored data point the revision was made against; the original for revisions without recorded base data.</summary>
    public TData? BaseOf(CorrectionRevision<TData> revision) => revision.BaseData ?? Original;

    public override IReadOnlyList<CorrectionRevision> RevisionsOfAnyKind => Revisions;
}
