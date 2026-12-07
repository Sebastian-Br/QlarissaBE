using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Qlarissa.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddExchangesAndMarketStateHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Preflight: legacy data that cannot be mapped losslessly onto Exchanges(ShortName unique, nvarchar(64);
            // Name nvarchar(256)) aborts the migration before any schema change. Source values are never trimmed,
            // truncated, merged or replaced; fix the listed rows and re-run.
            migrationBuilder.Sql(@"
IF EXISTS (SELECT 1 FROM [SecurityBase] WHERE [ExchangeShortName] IS NULL OR [ExchangeName] IS NULL OR LTRIM(RTRIM([ExchangeShortName])) = N'')
    THROW 50010, 'Exchange migration aborted: SecurityBase rows with a NULL/blank ExchangeShortName or NULL ExchangeName exist. Assign a real exchange to every security (SELECT Id, Symbol FROM SecurityBase WHERE ExchangeShortName IS NULL OR LTRIM(RTRIM(ExchangeShortName)) = '''' OR ExchangeName IS NULL).', 1;");

            migrationBuilder.Sql(@"
IF EXISTS (SELECT 1 FROM [SecurityBase] WHERE DATALENGTH([ExchangeShortName]) > 128 OR DATALENGTH([ExchangeName]) > 512)
    THROW 50011, 'Exchange migration aborted: an ExchangeShortName is longer than 64 or an ExchangeName longer than 256 characters. Shorten them manually (SELECT DISTINCT ExchangeShortName, ExchangeName FROM SecurityBase WHERE DATALENGTH(ExchangeShortName) > 128 OR DATALENGTH(ExchangeName) > 512).', 1;");

            migrationBuilder.Sql(@"
IF EXISTS (SELECT 1 FROM [SecurityBase] GROUP BY [ExchangeShortName]
           HAVING COUNT(DISTINCT CONVERT(varbinary(1024), [ExchangeShortName])) > 1)
    THROW 50012, 'Exchange migration aborted: ExchangeShortName values differ only by case/whitespace and would collide under the unique Exchanges.ShortName index. Normalise them manually (SELECT DISTINCT ExchangeShortName FROM SecurityBase ORDER BY ExchangeShortName).', 1;");

            migrationBuilder.Sql(@"
IF EXISTS (SELECT 1 FROM [SecurityBase] GROUP BY [ExchangeShortName]
           HAVING COUNT(DISTINCT CONVERT(varbinary(1024), [ExchangeName])) > 1)
    THROW 50013, 'Exchange migration aborted: one ExchangeShortName has conflicting ExchangeName values. Choose one name per exchange manually (SELECT ExchangeShortName, ExchangeName, COUNT(*) FROM SecurityBase GROUP BY ExchangeShortName, ExchangeName).', 1;");
            migrationBuilder.AddColumn<int>(
                name: "ExchangeId",
                table: "SecurityBase",
                type: "int",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "Exchanges",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Name = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    ShortName = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Exchanges", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ExchangeHistories",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ExchangeId = table.Column<int>(type: "int", nullable: false),
                    State = table.Column<int>(type: "int", nullable: false),
                    ObservedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExchangeHistories", x => x.Id);
                    table.CheckConstraint("CK_ExchangeHistory_State", "[State] BETWEEN 0 AND 5");
                    table.ForeignKey(
                        name: "FK_ExchangeHistories_Exchanges_ExchangeId",
                        column: x => x.ExchangeId,
                        principalTable: "Exchanges",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SecurityBase_ExchangeId",
                table: "SecurityBase",
                column: "ExchangeId");

            migrationBuilder.CreateIndex(
                name: "IX_ExchangeHistories_ExchangeId_ObservedAtUtc_Id",
                table: "ExchangeHistories",
                columns: new[] { "ExchangeId", "ObservedAtUtc", "Id" },
                descending: new[] { false, true, true });

            migrationBuilder.CreateIndex(
                name: "IX_Exchanges_ShortName",
                table: "Exchanges",
                column: "ShortName",
                unique: true);

            // Data-preserving backfill: one Exchanges row per distinct legacy ExchangeShortName with its single
            // ExchangeName (preflight guarantees valid, unique-per-key values), copied exactly.
            migrationBuilder.Sql(@"
INSERT INTO [Exchanges] ([ShortName], [Name])
SELECT MIN([ExchangeShortName]), MIN([ExchangeName])
FROM [SecurityBase]
GROUP BY [ExchangeShortName];");

            migrationBuilder.Sql(@"
UPDATE s SET s.[ExchangeId] = e.[Id]
FROM [SecurityBase] s
INNER JOIN [Exchanges] e ON e.[ShortName] = s.[ExchangeShortName];");

            migrationBuilder.Sql(@"
IF EXISTS (SELECT 1 FROM [SecurityBase] WHERE [ExchangeId] IS NULL)
    THROW 50001, 'Exchange backfill left securities without an exchange; aborting before dropping legacy columns.', 1;");

            migrationBuilder.AlterColumn<int>(
                name: "ExchangeId",
                table: "SecurityBase",
                type: "int",
                nullable: false,
                oldClrType: typeof(int),
                oldType: "int",
                oldNullable: true);
            migrationBuilder.DropColumn(
                name: "ExchangeName",
                table: "SecurityBase");

            migrationBuilder.DropColumn(
                name: "ExchangeShortName",
                table: "SecurityBase");
            migrationBuilder.AddForeignKey(
                name: "FK_SecurityBase_Exchanges_ExchangeId",
                table: "SecurityBase",
                column: "ExchangeId",
                principalTable: "Exchanges",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ExchangeName",
                table: "SecurityBase",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ExchangeShortName",
                table: "SecurityBase",
                type: "nvarchar(max)",
                nullable: true);
            migrationBuilder.Sql(@"
UPDATE s SET s.[ExchangeName] = e.[Name], s.[ExchangeShortName] = e.[ShortName]
FROM [SecurityBase] s INNER JOIN [Exchanges] e ON e.[Id] = s.[ExchangeId];");

            // Market-state history is intentionally discarded on rollback (it has no legacy representation).
            migrationBuilder.DropForeignKey(
                name: "FK_SecurityBase_Exchanges_ExchangeId",
                table: "SecurityBase");
            migrationBuilder.DropTable(
                name: "ExchangeHistories");

            migrationBuilder.DropTable(
                name: "Exchanges");

            migrationBuilder.DropIndex(
                name: "IX_SecurityBase_ExchangeId",
                table: "SecurityBase");

            migrationBuilder.DropColumn(
                name: "ExchangeId",
                table: "SecurityBase");

        }
    }
}
