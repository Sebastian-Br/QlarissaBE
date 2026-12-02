using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Qlarissa.Infrastructure.DB.Entities.Base;

namespace Qlarissa.Infrastructure.DB.Entities.MarketData;

public sealed class DividendPayout
{
    public int Id { get; set; }

    public DateOnly PayoutDate { get; set; }

    public double PayoutAmount { get; set; }

    public int SecurityId { get; set; }

    public PubliclyTradedSecurityBase Security { get; set; }

    public static DividendPayout FromDomainEntity(Domain.Securities.MarketData.DividendPayout payout, Domain.Securities.Base.PubliclyTradedSecurityBase security)
        => new()
        {
            Id = payout.Id,
            PayoutDate = payout.PayoutDate,
            PayoutAmount = payout.PayoutAmount,
            SecurityId = security.Id
        };

    public static Domain.Securities.MarketData.DividendPayout ToDomainEntity(DividendPayout dbEntity)
        => new()
        {
            Id = dbEntity.Id,
            PayoutDate = dbEntity.PayoutDate,
            PayoutAmount = dbEntity.PayoutAmount,
        };

    public void UpdateFromDbEntity(DividendPayout dp)
    {
        PayoutAmount = dp.PayoutAmount;
        // Other properties are expected to always remain the same
    }
}

public class DividendPayoutConfiguration : IEntityTypeConfiguration<DividendPayout>
{
    public void Configure(EntityTypeBuilder<DividendPayout> builder)
    {
        builder.Property(s => s.Id).ValueGeneratedOnAdd();

        builder.Property(dp => dp.PayoutDate)
            .HasConversion(
                d => d.ToDateTime(TimeOnly.MinValue),
                d => DateOnly.FromDateTime(d));

        builder.HasOne(dp => dp.Security)
            .WithMany(s => s.DividendPayouts)
            .HasForeignKey(dp => dp.SecurityId)
            .OnDelete(DeleteBehavior.Cascade);

        // Ensure that each security can only have one dividend payout per date. Speeds up sorting.
        builder.HasIndex(dp => new { dp.SecurityId, dp.PayoutDate }).IsUnique();
    }
}