using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Qlarissa.Infrastructure.DB.Entities;

public class ExchangeHistory
{
    public long Id { get; set; }

    public int ExchangeId { get; set; }

    public Exchange Exchange { get; set; } = null!;

    public Domain.Securities.MarketState State { get; set; }

    public DateTime ObservedAtUtc { get; set; }
}

public class ExchangeHistoryConfiguration : IEntityTypeConfiguration<ExchangeHistory>
{
    public void Configure(EntityTypeBuilder<ExchangeHistory> builder)
    {
        builder.Property(h => h.State).HasConversion<int>();
        builder.HasOne(h => h.Exchange).WithMany().HasForeignKey(h => h.ExchangeId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(h => new { h.ExchangeId, h.ObservedAtUtc, h.Id })
            .IsDescending(false, true, true);
        builder.ToTable(t => t.HasCheckConstraint("CK_ExchangeHistory_State", "[State] BETWEEN 0 AND 5"));
    }
}
