using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Qlarissa.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class RenameInformationLastUpdatedTimeToLastUpdatedTimeUtc : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameColumn(
                name: "InformationLastUpdatedTime",
                table: "SecurityBase",
                newName: "LastUpdatedTimeUtc");

            migrationBuilder.CreateTable(
                name: "ExchangeTransitionOutbox",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ExchangeId = table.Column<int>(type: "int", nullable: false),
                    ObservedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    LastProcessedSecurityId = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExchangeTransitionOutbox", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ExchangeTransitionOutbox_Exchanges_ExchangeId",
                        column: x => x.ExchangeId,
                        principalTable: "Exchanges",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ExchangeTransitionOutbox_ExchangeId",
                table: "ExchangeTransitionOutbox",
                column: "ExchangeId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ExchangeTransitionOutbox");

            migrationBuilder.RenameColumn(
                name: "LastUpdatedTimeUtc",
                table: "SecurityBase",
                newName: "InformationLastUpdatedTime");
        }
    }
}
