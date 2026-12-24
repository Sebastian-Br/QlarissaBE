namespace Qlarissa.Domain.Securities.DataCorrection;

/// <summary>
/// One version of the fix suggested by a correction request. Revision 1 is the requester's initial proposal; every later
/// change appends a new revision, so the history shows who suggested which fix. Revisions are not changed afterwards.
/// </summary>
public abstract class CorrectionRevision
{
    public int Id { get; set; }

    /// <summary>Identifies the revision within its request (1, 2, 3, ...).</summary>
    public int Number { get; set; }

    /// <summary>Null if the author's account was deleted.</summary>
    public string? AuthorUserId { get; set; }

    /// <summary>
    /// Whether the requester authored this revision. Stored separately from <see cref="AuthorUserId"/>, so approving the
    /// requester's own proposal is still recognized after the requester's account was deleted.
    /// </summary>
    public bool IsByRequester { get; set; }

    public DateTime CreatedAt { get; set; }

    public CorrectionOperation Operation { get; set; }
}

/// <summary>A revision together with the proposed data point.</summary>
/// <typeparam name="TData">The market data type the request is about.</typeparam>
public sealed class CorrectionRevision<TData> : CorrectionRevision
    where TData : class
{
    /// <summary>
    /// A copy of the proposed data point; null for a Delete operation. An Id on the copy has no meaning; it does not refer
    /// to a stored data point.
    /// </summary>
    public TData? ProposedData { get; set; }
}
