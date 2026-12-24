using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Qlarissa.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261224143526_SeedReviewerRole : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.InsertData(
            table: "AspNetRoles",
            columns: new[] { "Id", "ConcurrencyStamp", "Name", "NormalizedName" },
            values: new object[] { "7d0f5a3e-3c1b-4f0e-9b4a-2f6c8e1d5a90", "b8e2c4f1-6a5d-4e3b-8c7f-1d9a0e2b3c4d", "Reviewer", "REVIEWER" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DeleteData(
            table: "AspNetRoles",
            keyColumn: "Id",
            keyValue: "7d0f5a3e-3c1b-4f0e-9b4a-2f6c8e1d5a90");
    }
}
