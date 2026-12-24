namespace Qlarissa.Domain.Securities.DataCorrection;

/// <summary>
/// One entry in the message trail of a correction request. Messages are ordered by CreatedAt, the server's UTC time when
/// the message arrived, with the Id as tie-breaker. A user's messages are deleted together with the user's account.
/// </summary>
public sealed class CorrectionMessage
{
    public int Id { get; set; }

    public string AuthorUserId { get; set; } = string.Empty;

    public DateTime CreatedAt { get; set; }

    public string Text { get; set; } = string.Empty;
}
