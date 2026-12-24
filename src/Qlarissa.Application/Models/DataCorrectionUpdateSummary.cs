namespace Qlarissa.Application.Models;

/// <summary>What the update badge of one user counts.</summary>
public sealed class DataCorrectionUpdateSummary
{
    /// <summary>The user's own requests that someone else changed since the user last viewed them.</summary>
    public IReadOnlyList<int> UpdatedOwnRequestIds { get; set; } = [];

    /// <summary>For reviewers: pending requests of other users that the reviewer has never viewed. Empty for other users.</summary>
    public IReadOnlyList<int> UnseenPendingRequestIds { get; set; } = [];
}

/// <summary>A cheap fingerprint of the request list; when it changes, the list has news.</summary>
public sealed class DataCorrectionListStamp
{
    public int RequestCount { get; set; }

    /// <summary>The latest activity of any request (UTC); null if there are no requests.</summary>
    public DateTime? LastActivityAt { get; set; }
}
