
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Qlarissa.Infrastructure.DB.Entities;

public class Exchange
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string ShortName { get; set; } = string.Empty;

    public static Exchange FromDomainEntity(Domain.Securities.Exchange domainEntity)
    {
        ArgumentNullException.ThrowIfNull(domainEntity);

        return new Exchange
        {
            Id = domainEntity.Id,
            Name = domainEntity.Name,
            ShortName = domainEntity.ShortName,
        };
    }

    public Domain.Securities.Exchange ToDomainEntity()
    {
        return new Domain.Securities.Exchange
        {
            Id = Id,
            Name = Name,
            ShortName = ShortName
        };
    }
}

public class ExchangeConfiguration : IEntityTypeConfiguration<Exchange>
{
    public void Configure(EntityTypeBuilder<Exchange> builder)
    {
        builder.Property(s => s.Id).ValueGeneratedOnAdd();
        builder.Property(s => s.Name).HasMaxLength(256);
        builder.Property(s => s.ShortName).HasMaxLength(64);
        // ShortName is the identity used by market-state updates.
        builder.HasIndex(s => s.ShortName).IsUnique();
    }
}