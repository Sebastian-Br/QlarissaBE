using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Qlarissa.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261224160813_AddSecurityDataCorrectionRequests : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "SecurityDataCorrectionRequests",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                RequestType = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                SecurityId = table.Column<int>(type: "int", nullable: false),
                DataPointDate = table.Column<DateOnly>(type: "date", nullable: false),
                RequestedByUserId = table.Column<string>(type: "nvarchar(450)", nullable: true),
                OpenedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                Status = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                ClosedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                ClosedByUserId = table.Column<string>(type: "nvarchar(450)", nullable: true),
                ApprovedRevisionNumber = table.Column<int>(type: "int", nullable: true),
                FixCandidateRevisionNumber = table.Column<int>(type: "int", nullable: true),
                RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                OriginalPrice_Date = table.Column<DateOnly>(type: "date", nullable: true),
                OriginalPrice_Open = table.Column<double>(type: "float", nullable: true),
                OriginalPrice_High = table.Column<double>(type: "float", nullable: true),
                OriginalPrice_Low = table.Column<double>(type: "float", nullable: true),
                OriginalPrice_Close = table.Column<double>(type: "float", nullable: true),
                OriginalPrice_Average = table.Column<double>(type: "float", nullable: true),
                OriginalPayout_PayoutDate = table.Column<DateOnly>(type: "date", nullable: true),
                OriginalPayout_PayoutAmount = table.Column<double>(type: "float", nullable: true),
                OriginalSplit_Date = table.Column<DateOnly>(type: "date", nullable: true),
                OriginalSplit_SplitRatio = table.Column<double>(type: "float", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_SecurityDataCorrectionRequests", x => x.Id);
                table.ForeignKey(
                    name: "FK_SecurityDataCorrectionRequests_AspNetUsers_ClosedByUserId",
                    column: x => x.ClosedByUserId,
                    principalTable: "AspNetUsers",
                    principalColumn: "Id");
                table.ForeignKey(
                    name: "FK_SecurityDataCorrectionRequests_AspNetUsers_RequestedByUserId",
                    column: x => x.RequestedByUserId,
                    principalTable: "AspNetUsers",
                    principalColumn: "Id");
                table.ForeignKey(
                    name: "FK_SecurityDataCorrectionRequests_SecurityBase_SecurityId",
                    column: x => x.SecurityId,
                    principalTable: "SecurityBase",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "SecurityDataCorrectionActivities",
            columns: table => new
            {
                RequestId = table.Column<int>(type: "int", nullable: false),
                LastActivityAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                LastActivityByUserId = table.Column<string>(type: "nvarchar(450)", nullable: true),
                LastActivityByOthersAt = table.Column<DateTime>(type: "datetime2", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_SecurityDataCorrectionActivities", x => x.RequestId);
                table.ForeignKey(
                    name: "FK_SecurityDataCorrectionActivities_AspNetUsers_LastActivityByUserId",
                    column: x => x.LastActivityByUserId,
                    principalTable: "AspNetUsers",
                    principalColumn: "Id");
                table.ForeignKey(
                    name: "FK_SecurityDataCorrectionActivities_SecurityDataCorrectionRequests_RequestId",
                    column: x => x.RequestId,
                    principalTable: "SecurityDataCorrectionRequests",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "SecurityDataCorrectionMessages",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                RequestId = table.Column<int>(type: "int", nullable: false),
                AuthorUserId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                Text = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_SecurityDataCorrectionMessages", x => x.Id);
                table.ForeignKey(
                    name: "FK_SecurityDataCorrectionMessages_AspNetUsers_AuthorUserId",
                    column: x => x.AuthorUserId,
                    principalTable: "AspNetUsers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_SecurityDataCorrectionMessages_SecurityDataCorrectionRequests_RequestId",
                    column: x => x.RequestId,
                    principalTable: "SecurityDataCorrectionRequests",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "SecurityDataCorrectionRevisions",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                RevisionType = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                RequestId = table.Column<int>(type: "int", nullable: false),
                Number = table.Column<int>(type: "int", nullable: false),
                AuthorUserId = table.Column<string>(type: "nvarchar(450)", nullable: true),
                IsByRequester = table.Column<bool>(type: "bit", nullable: false),
                CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                Operation = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                ProposedPrice_Date = table.Column<DateOnly>(type: "date", nullable: true),
                ProposedPrice_Open = table.Column<double>(type: "float", nullable: true),
                ProposedPrice_High = table.Column<double>(type: "float", nullable: true),
                ProposedPrice_Low = table.Column<double>(type: "float", nullable: true),
                ProposedPrice_Close = table.Column<double>(type: "float", nullable: true),
                ProposedPrice_Average = table.Column<double>(type: "float", nullable: true),
                ProposedPayout_PayoutDate = table.Column<DateOnly>(type: "date", nullable: true),
                ProposedPayout_PayoutAmount = table.Column<double>(type: "float", nullable: true),
                ProposedSplit_Date = table.Column<DateOnly>(type: "date", nullable: true),
                ProposedSplit_SplitRatio = table.Column<double>(type: "float", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_SecurityDataCorrectionRevisions", x => x.Id);
                table.ForeignKey(
                    name: "FK_SecurityDataCorrectionRevisions_AspNetUsers_AuthorUserId",
                    column: x => x.AuthorUserId,
                    principalTable: "AspNetUsers",
                    principalColumn: "Id");
                table.ForeignKey(
                    name: "FK_SecurityDataCorrectionRevisions_SecurityDataCorrectionRequests_RequestId",
                    column: x => x.RequestId,
                    principalTable: "SecurityDataCorrectionRequests",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "SecurityDataCorrectionSeenStates",
            columns: table => new
            {
                RequestId = table.Column<int>(type: "int", nullable: false),
                UserId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                LastSeenAt = table.Column<DateTime>(type: "datetime2", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_SecurityDataCorrectionSeenStates", x => new { x.RequestId, x.UserId });
                table.ForeignKey(
                    name: "FK_SecurityDataCorrectionSeenStates_AspNetUsers_UserId",
                    column: x => x.UserId,
                    principalTable: "AspNetUsers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_SecurityDataCorrectionSeenStates_SecurityDataCorrectionRequests_RequestId",
                    column: x => x.RequestId,
                    principalTable: "SecurityDataCorrectionRequests",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "SecurityDataCorrectionUpvotes",
            columns: table => new
            {
                RequestId = table.Column<int>(type: "int", nullable: false),
                UserId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_SecurityDataCorrectionUpvotes", x => new { x.RequestId, x.UserId });
                table.ForeignKey(
                    name: "FK_SecurityDataCorrectionUpvotes_AspNetUsers_UserId",
                    column: x => x.UserId,
                    principalTable: "AspNetUsers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_SecurityDataCorrectionUpvotes_SecurityDataCorrectionRequests_RequestId",
                    column: x => x.RequestId,
                    principalTable: "SecurityDataCorrectionRequests",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_SecurityDataCorrectionActivities_LastActivityAt",
            table: "SecurityDataCorrectionActivities",
            column: "LastActivityAt");

        migrationBuilder.CreateIndex(
            name: "IX_SecurityDataCorrectionActivities_LastActivityByUserId",
            table: "SecurityDataCorrectionActivities",
            column: "LastActivityByUserId");

        migrationBuilder.CreateIndex(
            name: "IX_SecurityDataCorrectionMessages_AuthorUserId",
            table: "SecurityDataCorrectionMessages",
            column: "AuthorUserId");

        migrationBuilder.CreateIndex(
            name: "IX_SecurityDataCorrectionMessages_RequestId",
            table: "SecurityDataCorrectionMessages",
            column: "RequestId");

        migrationBuilder.CreateIndex(
            name: "IX_SecurityDataCorrectionRequests_ClosedByUserId",
            table: "SecurityDataCorrectionRequests",
            column: "ClosedByUserId");

        migrationBuilder.CreateIndex(
            name: "IX_SecurityDataCorrectionRequests_RequestedByUserId",
            table: "SecurityDataCorrectionRequests",
            column: "RequestedByUserId");

        migrationBuilder.CreateIndex(
            name: "IX_SecurityDataCorrectionRequests_SecurityId",
            table: "SecurityDataCorrectionRequests",
            column: "SecurityId");

        migrationBuilder.CreateIndex(
            name: "IX_SecurityDataCorrectionRequests_Status",
            table: "SecurityDataCorrectionRequests",
            column: "Status");

        migrationBuilder.CreateIndex(
            name: "IX_SecurityDataCorrectionRevisions_AuthorUserId",
            table: "SecurityDataCorrectionRevisions",
            column: "AuthorUserId");

        migrationBuilder.CreateIndex(
            name: "IX_SecurityDataCorrectionRevisions_RequestId_Number",
            table: "SecurityDataCorrectionRevisions",
            columns: new[] { "RequestId", "Number" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_SecurityDataCorrectionSeenStates_UserId",
            table: "SecurityDataCorrectionSeenStates",
            column: "UserId");

        migrationBuilder.CreateIndex(
            name: "IX_SecurityDataCorrectionUpvotes_UserId",
            table: "SecurityDataCorrectionUpvotes",
            column: "UserId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "SecurityDataCorrectionActivities");

        migrationBuilder.DropTable(
            name: "SecurityDataCorrectionMessages");

        migrationBuilder.DropTable(
            name: "SecurityDataCorrectionRevisions");

        migrationBuilder.DropTable(
            name: "SecurityDataCorrectionSeenStates");

        migrationBuilder.DropTable(
            name: "SecurityDataCorrectionUpvotes");

        migrationBuilder.DropTable(
            name: "SecurityDataCorrectionRequests");
    }
}
