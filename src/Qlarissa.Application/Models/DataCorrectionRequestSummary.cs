using Qlarissa.Domain.Securities.DataCorrection;

namespace Qlarissa.Application.Models;

/// <summary>The overview of a correction request shown in lists, as seen by one user.</summary>
public sealed class DataCorrectionRequestSummary
{
    public int Id { get; set; }

    public CorrectionDataKind Kind { get; set; }

    /// <summary>The date that identifies the reported data point (see <see cref="SecurityDataCorrectionRequest.DataPointDate"/>).</summary>
    public DateOnly DataPointDate { get; set; }

    /// <summary>The operation of the latest revision (what the request currently suggests).</summary>
    public CorrectionOperation Operation { get; set; }

    public CorrectionStatus Status { get; set; }

    public int SecurityId { get; set; }

    public string SecurityName { get; set; } = string.Empty;

    public string SecuritySymbol { get; set; } = string.Empty;

    /// <summary>Null if the requester's account was deleted.</summary>
    public string? RequestedByUserId { get; set; }

    /// <summary>The requester's display name, or their user name if they have not set one; null if the requester's account was deleted.</summary>
    public string? RequesterDisplayName { get; set; }

    public DateTime OpenedAt { get; set; }

    public DateTime LastActivityAt { get; set; }

    public DateTime? ClosedAt { get; set; }

    public int UpvoteCount { get; set; }

    /// <summary>Whether the user the summary was created for has upvoted the request.</summary>
    public bool HasUpvoted { get; set; }

    public int MessageCount { get; set; }

    /// <summary>
    /// True if the user the summary was created for is the requester and someone else changed the request since the
    /// requester last viewed it (see <see cref="Repositories.IDataCorrectionRepository.GetUpdatedRequestIdsAsync"/>).
    /// </summary>
    public bool HasUpdates { get; set; }
}
