using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using DomainCorrections = Qlarissa.Domain.Securities.DataCorrection;

namespace Qlarissa.Infrastructure.DB.Entities.DataCorrections;

public sealed class CorrectionMessage
{
    /// <summary>Matches the largest allowed DataCorrection:MaxMessageLength, so every configured limit can be stored.</summary>
    public const int MaxTextLength = 4000;

    public int Id { get; set; }

    public int RequestId { get; set; }

    public string AuthorUserId { get; set; } = string.Empty;

    public DateTime CreatedAt { get; set; }

    public string Text { get; set; } = string.Empty;

    public static CorrectionMessage FromDomain(DomainCorrections.CorrectionMessage message) => new()
    {
        AuthorUserId = message.AuthorUserId,
        CreatedAt = message.CreatedAt,
        Text = message.Text,
    };

    public DomainCorrections.CorrectionMessage ToDomain() => new()
    {
        Id = Id,
        AuthorUserId = AuthorUserId,
        CreatedAt = SecurityDataCorrectionRequest.AsUtc(CreatedAt),
        Text = Text,
    };
}

/// <summary>A user's upvote. The key (RequestId, UserId) makes sure a user can upvote a request only once.</summary>
public sealed class CorrectionUpvote
{
    public int RequestId { get; set; }

    public string UserId { get; set; } = string.Empty;

    public DateTime CreatedAt { get; set; }

    public DomainCorrections.CorrectionUpvote ToDomain() => new()
    {
        UserId = UserId,
        CreatedAt = SecurityDataCorrectionRequest.AsUtc(CreatedAt),
    };
}

/// <summary>
/// The activity fields of a request, one row per request. They live outside the request row so that posting a message,
/// which advances them, does not update the request row: its RowVersion only protects revisions, the fix candidate and
/// decisions, and a message posted at the same time never makes those fail.
/// </summary>
public sealed class CorrectionRequestActivity
{
    public int RequestId { get; set; }

    public DateTime LastActivityAt { get; set; }

    public string? LastActivityByUserId { get; set; }

    public DateTime? LastActivityByOthersAt { get; set; }
}

/// <summary>When a user last viewed a request. Used to tell requesters which of their requests have news.</summary>
public sealed class CorrectionRequestSeenState
{
    public int RequestId { get; set; }

    public string UserId { get; set; } = string.Empty;

    public DateTime LastSeenAt { get; set; }
}

public sealed class CorrectionMessageConfiguration : IEntityTypeConfiguration<CorrectionMessage>
{
    public void Configure(EntityTypeBuilder<CorrectionMessage> builder)
    {
        builder.ToTable("SecurityDataCorrectionMessages");
        builder.Property(message => message.Id).ValueGeneratedOnAdd();
        builder.Property(message => message.Text).HasMaxLength(CorrectionMessage.MaxTextLength).IsRequired();

        builder.HasOne<SecurityDataCorrectionRequest>()
            .WithMany(request => request.Messages)
            .HasForeignKey(message => message.RequestId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Domain.QlarissaUser>().WithMany().HasForeignKey(message => message.AuthorUserId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class CorrectionUpvoteConfiguration : IEntityTypeConfiguration<CorrectionUpvote>
{
    public void Configure(EntityTypeBuilder<CorrectionUpvote> builder)
    {
        builder.ToTable("SecurityDataCorrectionUpvotes");
        builder.HasKey(upvote => new { upvote.RequestId, upvote.UserId });

        builder.HasOne<SecurityDataCorrectionRequest>()
            .WithMany(request => request.Upvotes)
            .HasForeignKey(upvote => upvote.RequestId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Domain.QlarissaUser>().WithMany().HasForeignKey(upvote => upvote.UserId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class CorrectionRequestActivityConfiguration : IEntityTypeConfiguration<CorrectionRequestActivity>
{
    public const string TableName = "SecurityDataCorrectionActivities";

    public void Configure(EntityTypeBuilder<CorrectionRequestActivity> builder)
    {
        builder.ToTable(TableName);
        builder.HasKey(activity => activity.RequestId);

        builder.HasOne<SecurityDataCorrectionRequest>()
            .WithOne(request => request.Activity)
            .HasForeignKey<CorrectionRequestActivity>(activity => activity.RequestId)
            .OnDelete(DeleteBehavior.Cascade);
        // Cleared by DataCorrectionRepository.DeleteUserDataAsync (see SecurityDataCorrectionRequestConfiguration).
        builder.HasOne<Domain.QlarissaUser>().WithMany().HasForeignKey(activity => activity.LastActivityByUserId).OnDelete(DeleteBehavior.NoAction);

        builder.HasIndex(activity => activity.LastActivityAt);
    }
}

public sealed class CorrectionRequestSeenStateConfiguration : IEntityTypeConfiguration<CorrectionRequestSeenState>
{
    public void Configure(EntityTypeBuilder<CorrectionRequestSeenState> builder)
    {
        builder.ToTable("SecurityDataCorrectionSeenStates");
        builder.HasKey(seenState => new { seenState.RequestId, seenState.UserId });

        builder.HasOne<SecurityDataCorrectionRequest>()
            .WithMany(request => request.SeenStates)
            .HasForeignKey(seenState => seenState.RequestId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Domain.QlarissaUser>().WithMany().HasForeignKey(seenState => seenState.UserId).OnDelete(DeleteBehavior.Restrict);
    }
}
