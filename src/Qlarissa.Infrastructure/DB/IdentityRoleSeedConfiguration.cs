using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Qlarissa.Domain;

namespace Qlarissa.Infrastructure.DB;

/// <summary>
/// Seeds the roles of <see cref="QlarissaRoles"/> into AspNetRoles. The Id and ConcurrencyStamp are fixed values, because
/// seed data must not change between migrations. Users are assigned to roles in AspNetUserRoles (see the README).
/// </summary>
public sealed class IdentityRoleSeedConfiguration : IEntityTypeConfiguration<IdentityRole>
{
    public const string ReviewerRoleId = "7d0f5a3e-3c1b-4f0e-9b4a-2f6c8e1d5a90";

    public void Configure(EntityTypeBuilder<IdentityRole> builder)
    {
        builder.HasData(new IdentityRole
        {
            Id = ReviewerRoleId,
            Name = QlarissaRoles.Reviewer,
            NormalizedName = QlarissaRoles.Reviewer.ToUpperInvariant(),
            ConcurrencyStamp = "b8e2c4f1-6a5d-4e3b-8c7f-1d9a0e2b3c4d",
        });
    }
}
