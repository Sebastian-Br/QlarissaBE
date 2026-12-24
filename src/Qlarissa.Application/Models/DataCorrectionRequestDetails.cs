using Qlarissa.Domain.Securities.DataCorrection;

namespace Qlarissa.Application.Models;

/// <summary>A correction request with everything needed to show it to one user.</summary>
public sealed class DataCorrectionRequestDetails
{
    public required SecurityDataCorrectionRequest Request { get; set; }

    public string SecurityName { get; set; } = string.Empty;

    public string SecuritySymbol { get; set; } = string.Empty;

    /// <summary>
    /// The display names (or user names, if no display name is set) of the users who took part in the request, by user Id.
    /// Deleted users have a null Id on the request and are not listed.
    /// </summary>
    public IReadOnlyDictionary<string, string> UserDisplayNames { get; set; } = new Dictionary<string, string>();

    /// <summary>Whether the user the details were created for has upvoted the request.</summary>
    public bool HasUpvoted { get; set; }

    /// <summary>
    /// For a request about a missing data point that the user may revise: the dates that already have a stored data point
    /// of the request's kind, which a revision cannot add. Null otherwise.
    /// </summary>
    public IReadOnlyList<DateOnly>? StoredDataPointDates { get; set; }

    /// <summary>
    /// The security's last stored day; corrections cannot affect later days. Null if the security is not stored (any more).
    /// </summary>
    public DateOnly? LastStoredDate { get; set; }

    /// <summary>
    /// For a pending request: why a revision cannot be applied to the stored data as it is now (for example because the
    /// stored data point changed after the revision was made), by revision number. Revisions without a problem are missing.
    /// </summary>
    public IReadOnlyDictionary<int, string> RevisionProblems { get; set; } = new Dictionary<int, string>();

    /// <summary>What the user the details were created for may do with the request right now.</summary>
    public required DataCorrectionPermissions Permissions { get; set; }
}

/// <summary>What one user may do with a correction request right now. Computed by the server, so clients need no role knowledge.</summary>
public sealed class DataCorrectionPermissions
{
    public bool CanPostMessage { get; set; }

    /// <summary>Whether the user may add a revision (change the suggested data).</summary>
    public bool CanRevise { get; set; }

    public bool CanWithdraw { get; set; }

    /// <summary>Whether the user may flag a fix candidate, approve, or reject the request.</summary>
    public bool CanReview { get; set; }

    public bool CanUpvote { get; set; }
}
