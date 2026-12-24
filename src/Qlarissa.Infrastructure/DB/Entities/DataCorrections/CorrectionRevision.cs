using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Qlarissa.Domain.Securities.DataCorrection;
using DomainCorrections = Qlarissa.Domain.Securities.DataCorrection;
using DomainMarketData = Qlarissa.Domain.Securities.MarketData;

namespace Qlarissa.Infrastructure.DB.Entities.DataCorrections;

/// <summary>
/// One revision of a correction request's suggested fix. All revision kinds share one table (table-per-hierarchy);
/// the RevisionType column tells them apart.
/// </summary>
public abstract class CorrectionRevision
{
    public int Id { get; set; }

    public CorrectionDataKind RevisionType { get; set; }

    public int RequestId { get; set; }

    public SecurityDataCorrectionRequest Request { get; set; } = null!;

    public int Number { get; set; }

    /// <summary>Null if the author's account was deleted.</summary>
    public string? AuthorUserId { get; set; }

    public bool IsByRequester { get; set; }

    public DateTime CreatedAt { get; set; }

    public CorrectionOperation Operation { get; set; }

    protected TRevision ToDomain<TRevision>(TRevision revision) where TRevision : DomainCorrections.CorrectionRevision
    {
        revision.Id = Id;
        revision.Number = Number;
        revision.AuthorUserId = AuthorUserId;
        revision.IsByRequester = IsByRequester;
        revision.CreatedAt = SecurityDataCorrectionRequest.AsUtc(CreatedAt);
        revision.Operation = Operation;
        return revision;
    }

    protected static TRevision FromDomain<TRevision>(DomainCorrections.CorrectionRevision revision, TRevision entity) where TRevision : CorrectionRevision
    {
        entity.Number = revision.Number;
        entity.AuthorUserId = revision.AuthorUserId;
        entity.IsByRequester = revision.IsByRequester;
        entity.CreatedAt = revision.CreatedAt;
        entity.Operation = revision.Operation;
        return entity;
    }
}

public sealed class DailyPriceCorrectionRevision : CorrectionRevision
{
    public DailyPriceSnapshot? ProposedData { get; set; }

    /// <summary>The stored data point the revision was made against; null for additions and for revisions stored before it was recorded.</summary>
    public DailyPriceSnapshot? BaseData { get; set; }

    public static DailyPriceCorrectionRevision FromDomain(DomainCorrections.CorrectionRevision<DomainMarketData.DailyPrice> revision) =>
        FromDomain(revision, new DailyPriceCorrectionRevision
        {
            ProposedData = revision.ProposedData is null ? null : DailyPriceSnapshot.FromDomain(revision.ProposedData),
            BaseData = revision.BaseData is null ? null : DailyPriceSnapshot.FromDomain(revision.BaseData),
        });

    public DomainCorrections.CorrectionRevision<DomainMarketData.DailyPrice> ToDomain() =>
        ToDomain(new DomainCorrections.CorrectionRevision<DomainMarketData.DailyPrice> { ProposedData = ProposedData?.ToDomain(), BaseData = BaseData?.ToDomain() });
}

public sealed class DividendPayoutCorrectionRevision : CorrectionRevision
{
    public DividendPayoutSnapshot? ProposedData { get; set; }

    /// <summary>The stored data point the revision was made against; null for additions and for revisions stored before it was recorded.</summary>
    public DividendPayoutSnapshot? BaseData { get; set; }

    public static DividendPayoutCorrectionRevision FromDomain(DomainCorrections.CorrectionRevision<DomainMarketData.DividendPayout> revision) =>
        FromDomain(revision, new DividendPayoutCorrectionRevision
        {
            ProposedData = revision.ProposedData is null ? null : DividendPayoutSnapshot.FromDomain(revision.ProposedData),
            BaseData = revision.BaseData is null ? null : DividendPayoutSnapshot.FromDomain(revision.BaseData),
        });

    public DomainCorrections.CorrectionRevision<DomainMarketData.DividendPayout> ToDomain() =>
        ToDomain(new DomainCorrections.CorrectionRevision<DomainMarketData.DividendPayout> { ProposedData = ProposedData?.ToDomain(), BaseData = BaseData?.ToDomain() });
}

public sealed class SplitCorrectionRevision : CorrectionRevision
{
    public SplitSnapshot? ProposedData { get; set; }

    /// <summary>The stored data point the revision was made against; null for additions and for revisions stored before it was recorded.</summary>
    public SplitSnapshot? BaseData { get; set; }

    public static SplitCorrectionRevision FromDomain(DomainCorrections.CorrectionRevision<DomainMarketData.Split> revision) =>
        FromDomain(revision, new SplitCorrectionRevision
        {
            ProposedData = revision.ProposedData is null ? null : SplitSnapshot.FromDomain(revision.ProposedData),
            BaseData = revision.BaseData is null ? null : SplitSnapshot.FromDomain(revision.BaseData),
        });

    public DomainCorrections.CorrectionRevision<DomainMarketData.Split> ToDomain() =>
        ToDomain(new DomainCorrections.CorrectionRevision<DomainMarketData.Split> { ProposedData = ProposedData?.ToDomain(), BaseData = BaseData?.ToDomain() });
}

public sealed class CorrectionRevisionConfiguration : IEntityTypeConfiguration<CorrectionRevision>
{
    public void Configure(EntityTypeBuilder<CorrectionRevision> builder)
    {
        builder.ToTable("SecurityDataCorrectionRevisions");
        builder.Property(revision => revision.Id).ValueGeneratedOnAdd();

        builder.Property(revision => revision.RevisionType).HasConversion<string>().HasMaxLength(32);
        builder.HasDiscriminator(revision => revision.RevisionType)
            .HasValue<DailyPriceCorrectionRevision>(CorrectionDataKind.DailyPrice)
            .HasValue<DividendPayoutCorrectionRevision>(CorrectionDataKind.DividendPayout)
            .HasValue<SplitCorrectionRevision>(CorrectionDataKind.Split);

        builder.Property(revision => revision.Operation).HasConversion<string>().HasMaxLength(16);

        builder.HasOne(revision => revision.Request)
            .WithMany(request => request.Revisions)
            .HasForeignKey(revision => revision.RequestId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Domain.QlarissaUser>().WithMany().HasForeignKey(revision => revision.AuthorUserId).OnDelete(DeleteBehavior.NoAction);

        builder.HasIndex(revision => new { revision.RequestId, revision.Number }).IsUnique();
    }
}

public sealed class DailyPriceCorrectionRevisionConfiguration : IEntityTypeConfiguration<DailyPriceCorrectionRevision>
{
    public void Configure(EntityTypeBuilder<DailyPriceCorrectionRevision> builder)
    {
        builder.OwnsOne(revision => revision.ProposedData, proposed => SnapshotColumns.MapDailyPrice(proposed, "ProposedPrice"));
        builder.OwnsOne(revision => revision.BaseData, baseData => SnapshotColumns.MapDailyPrice(baseData, "BasePrice"));
    }
}

public sealed class DividendPayoutCorrectionRevisionConfiguration : IEntityTypeConfiguration<DividendPayoutCorrectionRevision>
{
    public void Configure(EntityTypeBuilder<DividendPayoutCorrectionRevision> builder)
    {
        builder.OwnsOne(revision => revision.ProposedData, proposed => SnapshotColumns.MapDividendPayout(proposed, "ProposedPayout"));
        builder.OwnsOne(revision => revision.BaseData, baseData => SnapshotColumns.MapDividendPayout(baseData, "BasePayout"));
    }
}

public sealed class SplitCorrectionRevisionConfiguration : IEntityTypeConfiguration<SplitCorrectionRevision>
{
    public void Configure(EntityTypeBuilder<SplitCorrectionRevision> builder)
    {
        builder.OwnsOne(revision => revision.ProposedData, proposed => SnapshotColumns.MapSplit(proposed, "ProposedSplit"));
        builder.OwnsOne(revision => revision.BaseData, baseData => SnapshotColumns.MapSplit(baseData, "BaseSplit"));
    }
}
