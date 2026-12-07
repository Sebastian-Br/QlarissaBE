using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Qlarissa.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class EnforceUniqueSplitAndDividendPayoutDates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Preflight: rows are never deleted or merged automatically. Resolve duplicates manually, then re-run.
            migrationBuilder.Sql(@"
IF EXISTS (SELECT 1 FROM [Split] GROUP BY [SecurityId], [Date] HAVING COUNT(*) > 1)
    THROW 50020, 'Unique index migration aborted: duplicate Split rows exist for the same SecurityId and Date. Review and remove/merge them manually (SELECT SecurityId, Date, COUNT(*) FROM Split GROUP BY SecurityId, Date HAVING COUNT(*) > 1).', 1;");

            migrationBuilder.Sql(@"
IF EXISTS (SELECT 1 FROM [DividendPayout] GROUP BY [SecurityId], [PayoutDate] HAVING COUNT(*) > 1)
    THROW 50021, 'Unique index migration aborted: duplicate DividendPayout rows exist for the same SecurityId and PayoutDate. Review and remove/merge them manually (SELECT SecurityId, PayoutDate, COUNT(*) FROM DividendPayout GROUP BY SecurityId, PayoutDate HAVING COUNT(*) > 1).', 1;");
            migrationBuilder.DropIndex(
                name: "IX_Split_SecurityId",
                table: "Split");

            migrationBuilder.DropIndex(
                name: "IX_DividendPayout_SecurityId",
                table: "DividendPayout");

            migrationBuilder.CreateIndex(
                name: "IX_Split_SecurityId_Date",
                table: "Split",
                columns: new[] { "SecurityId", "Date" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DividendPayout_SecurityId_PayoutDate",
                table: "DividendPayout",
                columns: new[] { "SecurityId", "PayoutDate" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Split_SecurityId_Date",
                table: "Split");

            migrationBuilder.DropIndex(
                name: "IX_DividendPayout_SecurityId_PayoutDate",
                table: "DividendPayout");

            migrationBuilder.CreateIndex(
                name: "IX_Split_SecurityId",
                table: "Split",
                column: "SecurityId");

            migrationBuilder.CreateIndex(
                name: "IX_DividendPayout_SecurityId",
                table: "DividendPayout",
                column: "SecurityId");
        }
    }
}
