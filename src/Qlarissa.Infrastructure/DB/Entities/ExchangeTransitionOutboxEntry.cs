using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Qlarissa.Infrastructure.DB.Entities;

/// <summary>
/// Written in the same transaction as the REGULAR to non-REGULAR observation it stems from. The cursor records the highest security id
/// of the exchange that has been processed; the record is deleted once all securities were processed.
/// </summary>
public class ExchangeTransitionOutboxEntry
{
    public long Id { get; set; }

    public int ExchangeId { get; set; }

    public Exchange Exchange { get; set; } = null!;

    public DateTime ObservedAtUtc { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public int LastProcessedSecurityId { get; set; }
}

public class ExchangeTransitionOutboxEntryConfiguration : IEntityTypeConfiguration<ExchangeTransitionOutboxEntry>
{
    public void Configure(EntityTypeBuilder<ExchangeTransitionOutboxEntry> builder)
    {
        builder.ToTable("ExchangeTransitionOutbox");
        // Only the outbox record of a deleted exchange is removed; securities are never cascaded.
        builder.HasOne(e => e.Exchange).WithMany().HasForeignKey(e => e.ExchangeId).OnDelete(DeleteBehavior.Cascade);
    }
}
