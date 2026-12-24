using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Qlarissa.Domain.Securities.DataCorrection;
using Qlarissa.Infrastructure.DB.Entities.Base;
using DomainCorrections = Qlarissa.Domain.Securities.DataCorrection;

namespace Qlarissa.Infrastructure.DB.Entities.DataCorrections;

/// <summary>
/// A security data correction request as stored in the database. All request kinds share one table
/// (table-per-hierarchy); the RequestType column tells them apart.
/// </summary>
public abstract class SecurityDataCorrectionRequest
{
    public int Id { get; set; }

    public CorrectionDataKind RequestType { get; set; }

    public int SecurityId { get; set; }

    public DateOnly DataPointDate { get; set; }

    public PubliclyTradedSecurityBase Security { get; set; } = null!;

    public string? RequestedByUserId { get; set; }

    public DateTime OpenedAt { get; set; }

    /// <summary>
    /// The activity fields, stored in their own table. Posting a message only updates that row, never this one, so it does
    /// not change <see cref="RowVersion"/> and cannot make a concurrent revision or decision fail.
    /// </summary>
    public CorrectionRequestActivity Activity { get; set; } = null!;

    public CorrectionStatus Status { get; set; }

    public DateTime? ClosedAt { get; set; }

    public string? ClosedByUserId { get; set; }

    public int? ApprovedRevisionNumber { get; set; }

    public int? FixCandidateRevisionNumber { get; set; }

    /// <summary>
    /// Changed by SQL Server on every update of this row. Only the changes that must not be lost update the row: new
    /// revisions, the fix candidate and decisions (approve, reject, withdraw). Saving such a change fails with a concurrency
    /// conflict if someone else saved one since the request was loaded. Messages, upvotes and activity do not update this row.
    /// </summary>
    public byte[] RowVersion { get; set; } = [];

    public List<CorrectionMessage> Messages { get; set; } = [];

    public List<CorrectionRevision> Revisions { get; set; } = [];

    public List<CorrectionUpvote> Upvotes { get; set; } = [];

    public List<CorrectionRequestSeenState> SeenStates { get; set; } = [];

    /// <summary>Creates the database entity for a request that has not been saved yet, including its original data point.</summary>
    public static SecurityDataCorrectionRequest CreateFrom(DomainCorrections.SecurityDataCorrectionRequest request)
    {
        SecurityDataCorrectionRequest entity = request switch
        {
            DomainCorrections.DailyPriceCorrectionRequest dailyPrice => new DailyPriceCorrectionRequest
            {
                Original = dailyPrice.Original is null ? null : DailyPriceSnapshot.FromDomain(dailyPrice.Original),
            },
            DomainCorrections.DividendPayoutCorrectionRequest payout => new DividendPayoutCorrectionRequest
            {
                Original = payout.Original is null ? null : DividendPayoutSnapshot.FromDomain(payout.Original),
            },
            DomainCorrections.SplitCorrectionRequest split => new SplitCorrectionRequest
            {
                Original = split.Original is null ? null : SplitSnapshot.FromDomain(split.Original),
            },
            _ => throw new NotSupportedException($"Correction requests of type {request.GetType().Name} cannot be stored."),
        };
        entity.SecurityId = request.SecurityId;
        entity.DataPointDate = request.DataPointDate;
        entity.RequestedByUserId = request.RequestedByUserId;
        entity.OpenedAt = request.OpenedAt;
        entity.Activity = new CorrectionRequestActivity
        {
            LastActivityAt = request.LastActivityAt,
            LastActivityByUserId = request.LastActivityByUserId,
            LastActivityByOthersAt = request.LastActivityByOthersAt,
        };
        return entity;
    }

    /// <summary>
    /// Copies the changeable state of the domain request to this entity: the status fields, new messages, new revisions and
    /// the current set of upvotes. Messages and revisions are never changed after they were added, so only new ones
    /// (Id 0) are copied. The activity fields are not copied; the repository advances them separately.
    /// </summary>
    /// <returns>Actions that copy the generated Ids back to the domain objects; run them after saving.</returns>
    public List<Action> ApplyChangesFrom(DomainCorrections.SecurityDataCorrectionRequest request)
    {
        Status = request.Status;
        ClosedAt = request.ClosedAt;
        ClosedByUserId = request.ClosedByUserId;
        ApprovedRevisionNumber = request.ApprovedRevisionNumber;
        FixCandidateRevisionNumber = request.FixCandidateRevisionNumber;

        var idAssignments = new List<Action> { () => request.Id = Id };

        foreach (var message in request.Messages.Where(message => message.Id == 0))
        {
            var messageEntity = CorrectionMessage.FromDomain(message);
            Messages.Add(messageEntity);
            idAssignments.Add(() => message.Id = messageEntity.Id);
        }

        foreach (var revision in GetDomainRevisions(request).Where(revision => revision.Id == 0))
        {
            var revisionEntity = CreateRevisionEntity(revision);
            Revisions.Add(revisionEntity);
            idAssignments.Add(() => revision.Id = revisionEntity.Id);
        }

        var upvotingUserIds = request.Upvotes.Select(upvote => upvote.UserId).ToHashSet();
        Upvotes.RemoveAll(upvote => !upvotingUserIds.Contains(upvote.UserId));
        var storedUpvoterIds = Upvotes.Select(upvote => upvote.UserId).ToHashSet();
        foreach (var upvote in request.Upvotes.Where(upvote => !storedUpvoterIds.Contains(upvote.UserId)))
            Upvotes.Add(new CorrectionUpvote { UserId = upvote.UserId, CreatedAt = upvote.CreatedAt });

        return idAssignments;
    }

    public abstract DomainCorrections.SecurityDataCorrectionRequest ToDomain();

    protected abstract IEnumerable<DomainCorrections.CorrectionRevision> GetDomainRevisions(DomainCorrections.SecurityDataCorrectionRequest request);

    protected abstract CorrectionRevision CreateRevisionEntity(DomainCorrections.CorrectionRevision revision);

    protected TRequest ToDomain<TRequest>(TRequest request) where TRequest : DomainCorrections.SecurityDataCorrectionRequest
    {
        request.Id = Id;
        request.SecurityId = SecurityId;
        request.DataPointDate = DataPointDate;
        request.RequestedByUserId = RequestedByUserId;
        request.OpenedAt = AsUtc(OpenedAt);
        request.LastActivityAt = AsUtc(Activity.LastActivityAt);
        request.LastActivityByUserId = Activity.LastActivityByUserId;
        request.LastActivityByOthersAt = Activity.LastActivityByOthersAt is DateTime lastActivityByOthersAt ? AsUtc(lastActivityByOthersAt) : null;
        request.Status = Status;
        request.ClosedAt = ClosedAt is DateTime closedAt ? AsUtc(closedAt) : null;
        request.ClosedByUserId = ClosedByUserId;
        request.ApprovedRevisionNumber = ApprovedRevisionNumber;
        request.FixCandidateRevisionNumber = FixCandidateRevisionNumber;
        request.Messages = Messages.OrderBy(message => message.CreatedAt).ThenBy(message => message.Id).Select(message => message.ToDomain()).ToList();
        request.Upvotes = Upvotes.Select(upvote => upvote.ToDomain()).ToList();
        return request;
    }

    /// <summary>SQL Server does not store the DateTimeKind; all correction times are UTC.</summary>
    internal static DateTime AsUtc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);
}

public sealed class DailyPriceCorrectionRequest : SecurityDataCorrectionRequest
{
    public DailyPriceSnapshot? Original { get; set; }

    public override DomainCorrections.DailyPriceCorrectionRequest ToDomain()
    {
        var request = ToDomain(new DomainCorrections.DailyPriceCorrectionRequest());
        request.Original = Original?.ToDomain();
        request.Revisions = Revisions.OfType<DailyPriceCorrectionRevision>()
            .OrderBy(revision => revision.Number)
            .Select(revision => revision.ToDomain())
            .ToList();
        return request;
    }

    protected override IEnumerable<DomainCorrections.CorrectionRevision> GetDomainRevisions(DomainCorrections.SecurityDataCorrectionRequest request) =>
        ((DomainCorrections.DailyPriceCorrectionRequest)request).Revisions;

    protected override CorrectionRevision CreateRevisionEntity(DomainCorrections.CorrectionRevision revision) =>
        DailyPriceCorrectionRevision.FromDomain((DomainCorrections.CorrectionRevision<Domain.Securities.MarketData.DailyPrice>)revision);
}

public sealed class DividendPayoutCorrectionRequest : SecurityDataCorrectionRequest
{
    public DividendPayoutSnapshot? Original { get; set; }

    public override DomainCorrections.DividendPayoutCorrectionRequest ToDomain()
    {
        var request = ToDomain(new DomainCorrections.DividendPayoutCorrectionRequest());
        request.Original = Original?.ToDomain();
        request.Revisions = Revisions.OfType<DividendPayoutCorrectionRevision>()
            .OrderBy(revision => revision.Number)
            .Select(revision => revision.ToDomain())
            .ToList();
        return request;
    }

    protected override IEnumerable<DomainCorrections.CorrectionRevision> GetDomainRevisions(DomainCorrections.SecurityDataCorrectionRequest request) =>
        ((DomainCorrections.DividendPayoutCorrectionRequest)request).Revisions;

    protected override CorrectionRevision CreateRevisionEntity(DomainCorrections.CorrectionRevision revision) =>
        DividendPayoutCorrectionRevision.FromDomain((DomainCorrections.CorrectionRevision<Domain.Securities.MarketData.DividendPayout>)revision);
}

public sealed class SplitCorrectionRequest : SecurityDataCorrectionRequest
{
    public SplitSnapshot? Original { get; set; }

    public override DomainCorrections.SplitCorrectionRequest ToDomain()
    {
        var request = ToDomain(new DomainCorrections.SplitCorrectionRequest());
        request.Original = Original?.ToDomain();
        request.Revisions = Revisions.OfType<SplitCorrectionRevision>()
            .OrderBy(revision => revision.Number)
            .Select(revision => revision.ToDomain())
            .ToList();
        return request;
    }

    protected override IEnumerable<DomainCorrections.CorrectionRevision> GetDomainRevisions(DomainCorrections.SecurityDataCorrectionRequest request) =>
        ((DomainCorrections.SplitCorrectionRequest)request).Revisions;

    protected override CorrectionRevision CreateRevisionEntity(DomainCorrections.CorrectionRevision revision) =>
        SplitCorrectionRevision.FromDomain((DomainCorrections.CorrectionRevision<Domain.Securities.MarketData.Split>)revision);
}

public sealed class SecurityDataCorrectionRequestConfiguration : IEntityTypeConfiguration<SecurityDataCorrectionRequest>
{
    public const string TableName = "SecurityDataCorrectionRequests";

    public void Configure(EntityTypeBuilder<SecurityDataCorrectionRequest> builder)
    {
        builder.ToTable(TableName);
        builder.Property(request => request.Id).ValueGeneratedOnAdd();

        builder.Property(request => request.RequestType).HasConversion<string>().HasMaxLength(32);
        builder.HasDiscriminator(request => request.RequestType)
            .HasValue<DailyPriceCorrectionRequest>(CorrectionDataKind.DailyPrice)
            .HasValue<DividendPayoutCorrectionRequest>(CorrectionDataKind.DividendPayout)
            .HasValue<SplitCorrectionRequest>(CorrectionDataKind.Split);

        builder.Property(request => request.Status).HasConversion<string>().HasMaxLength(32);
        builder.Property(request => request.RowVersion).IsRowVersion();

        builder.HasOne(request => request.Security)
            .WithMany()
            .HasForeignKey(request => request.SecurityId)
            .OnDelete(DeleteBehavior.Cascade);

        // User references are nullable, so a user's account can be deleted while their requests are kept. SQL Server does
        // not allow several cascading paths from AspNetUsers to one table, so the references are cleared by
        // DataCorrectionRepository.DeleteUserDataAsync instead of ON DELETE SET NULL.
        builder.HasOne<Domain.QlarissaUser>().WithMany().HasForeignKey(request => request.RequestedByUserId).OnDelete(DeleteBehavior.NoAction);
        builder.HasOne<Domain.QlarissaUser>().WithMany().HasForeignKey(request => request.ClosedByUserId).OnDelete(DeleteBehavior.NoAction);

        builder.HasIndex(request => request.Status);
    }
}

public sealed class DailyPriceCorrectionRequestConfiguration : IEntityTypeConfiguration<DailyPriceCorrectionRequest>
{
    public void Configure(EntityTypeBuilder<DailyPriceCorrectionRequest> builder) =>
        builder.OwnsOne(request => request.Original, original => SnapshotColumns.MapDailyPrice(original, "OriginalPrice"));
}

public sealed class DividendPayoutCorrectionRequestConfiguration : IEntityTypeConfiguration<DividendPayoutCorrectionRequest>
{
    public void Configure(EntityTypeBuilder<DividendPayoutCorrectionRequest> builder) =>
        builder.OwnsOne(request => request.Original, original => SnapshotColumns.MapDividendPayout(original, "OriginalPayout"));
}

public sealed class SplitCorrectionRequestConfiguration : IEntityTypeConfiguration<SplitCorrectionRequest>
{
    public void Configure(EntityTypeBuilder<SplitCorrectionRequest> builder) =>
        builder.OwnsOne(request => request.Original, original => SnapshotColumns.MapSplit(original, "OriginalSplit"));
}

/// <summary>
/// Maps the snapshot types to columns. Every request and revision kind shares one table, so each kind gets its own column
/// prefix (for example OriginalPrice_Date and OriginalSplit_Date) instead of sharing columns between kinds.
/// </summary>
internal static class SnapshotColumns
{
    public static void MapDailyPrice<TOwner>(OwnedNavigationBuilder<TOwner, DailyPriceSnapshot> snapshot, string prefix)
        where TOwner : class
    {
        snapshot.Property(price => price.Date).HasColumnName($"{prefix}_Date");
        snapshot.Property(price => price.Open).HasColumnName($"{prefix}_Open");
        snapshot.Property(price => price.High).HasColumnName($"{prefix}_High");
        snapshot.Property(price => price.Low).HasColumnName($"{prefix}_Low");
        snapshot.Property(price => price.Close).HasColumnName($"{prefix}_Close");
        snapshot.Property(price => price.Average).HasColumnName($"{prefix}_Average");
    }

    public static void MapDividendPayout<TOwner>(OwnedNavigationBuilder<TOwner, DividendPayoutSnapshot> snapshot, string prefix)
        where TOwner : class
    {
        snapshot.Property(payout => payout.PayoutDate).HasColumnName($"{prefix}_PayoutDate");
        snapshot.Property(payout => payout.PayoutAmount).HasColumnName($"{prefix}_PayoutAmount");
    }

    public static void MapSplit<TOwner>(OwnedNavigationBuilder<TOwner, SplitSnapshot> snapshot, string prefix)
        where TOwner : class
    {
        snapshot.Property(split => split.Date).HasColumnName($"{prefix}_Date");
        snapshot.Property(split => split.SplitRatio).HasColumnName($"{prefix}_SplitRatio");
    }
}
