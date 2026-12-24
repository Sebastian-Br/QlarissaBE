namespace Qlarissa.Domain.Securities.DataCorrection;

/// <summary>A user's upvote on a correction request. A user can upvote a request at most once.</summary>
public sealed class CorrectionUpvote
{
    public string UserId { get; set; } = string.Empty;

    public DateTime CreatedAt { get; set; }
}
