using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Qlarissa.Infrastructure.DB.Entities.Base;

namespace Qlarissa.Infrastructure.DB.Entities.MarketData;

public sealed class Split
{
    public int Id { get; set; }

    public DateOnly Date { get; set; }

    public double SplitRatio { get; set; }

    public int SecurityId { get; set; }

    public PubliclyTradedSecurityBase Security { get; set; }

    public static Split FromDomain(Domain.Securities.MarketData.Split domainEntity, int securityId)
    {
        return new Split
        {
            Id = domainEntity.Id,
            Date = domainEntity.Date,
            SplitRatio = domainEntity.SplitRatio,
            SecurityId = securityId
        };
    }

    public Domain.Securities.MarketData.Split ToDomain()
    {
        return new Domain.Securities.MarketData.Split
        {
            Id = Id,
            Date = Date,
            SplitRatio = SplitRatio
        };
    }
}

public class SplitConfiguration : IEntityTypeConfiguration<Split>
{
    public void Configure(EntityTypeBuilder<Split> builder)
    {
        builder.Property(s => s.Id).ValueGeneratedOnAdd();

        builder.Property(s => s.Date)
            .HasConversion(
                d => d.ToDateTime(TimeOnly.MinValue),
                d => DateOnly.FromDateTime(d));

        builder.HasOne(dp => dp.Security)
            .WithMany(security => security.Splits)
            .HasForeignKey(dp => dp.SecurityId)
            .OnDelete(DeleteBehavior.Cascade);

        // For including splits and sorting them
        builder.HasIndex(s => new { s.SecurityId, s.Date }).IsUnique();
    }
}