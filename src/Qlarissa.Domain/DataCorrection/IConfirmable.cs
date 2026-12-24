namespace Qlarissa.Domain.DataCorrection;

/// <summary>
/// Defines confirmation state and audit information for a confirmable item.
/// </summary>
/// <remarks>Provides the confirmation status, confirmation or rejection timestamps, and the identifier of the
/// user who confirmed the item.</remarks>
public interface IConfirmable
{
    public int Id { get; set; }

    public CorrectionOperation Operation { get; set; }

    public CorrectionStatus Status { get; set; }

    public DateTime OpenedAt { get; set; }

    public DateTime? ClosedAt { get; set; }

    // Optional note to explain the reviewer's decision.
    public string? ReviewerNote { get; set; }

    public string? ReviewedByUserId { get; set; }

    public string RequestedByUserId { get; set; }
}
