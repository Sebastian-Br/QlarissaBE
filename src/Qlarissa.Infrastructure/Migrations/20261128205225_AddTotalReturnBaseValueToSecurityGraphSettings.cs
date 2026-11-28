using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Qlarissa.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddTotalReturnBaseValueToSecurityGraphSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<double>(
                name: "TotalReturnBaseValue",
                table: "GraphSettings",
                type: "float",
                nullable: true);

            // The column is nullable because of table-per-hierarchy; existing security settings need the default.
            migrationBuilder.Sql("UPDATE [GraphSettings] SET [TotalReturnBaseValue] = 100 WHERE [Discriminator] = 'SecurityGraphSettings'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "TotalReturnBaseValue",
                table: "GraphSettings");
        }
    }
}
