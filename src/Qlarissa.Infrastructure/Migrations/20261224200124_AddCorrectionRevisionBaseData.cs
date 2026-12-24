using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Qlarissa.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261224200124_AddCorrectionRevisionBaseData : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<double>(
            name: "BasePayout_PayoutAmount",
            table: "SecurityDataCorrectionRevisions",
            type: "float",
            nullable: true);

        migrationBuilder.AddColumn<DateOnly>(
            name: "BasePayout_PayoutDate",
            table: "SecurityDataCorrectionRevisions",
            type: "date",
            nullable: true);

        migrationBuilder.AddColumn<double>(
            name: "BasePrice_Average",
            table: "SecurityDataCorrectionRevisions",
            type: "float",
            nullable: true);

        migrationBuilder.AddColumn<double>(
            name: "BasePrice_Close",
            table: "SecurityDataCorrectionRevisions",
            type: "float",
            nullable: true);

        migrationBuilder.AddColumn<DateOnly>(
            name: "BasePrice_Date",
            table: "SecurityDataCorrectionRevisions",
            type: "date",
            nullable: true);

        migrationBuilder.AddColumn<double>(
            name: "BasePrice_High",
            table: "SecurityDataCorrectionRevisions",
            type: "float",
            nullable: true);

        migrationBuilder.AddColumn<double>(
            name: "BasePrice_Low",
            table: "SecurityDataCorrectionRevisions",
            type: "float",
            nullable: true);

        migrationBuilder.AddColumn<double>(
            name: "BasePrice_Open",
            table: "SecurityDataCorrectionRevisions",
            type: "float",
            nullable: true);

        migrationBuilder.AddColumn<DateOnly>(
            name: "BaseSplit_Date",
            table: "SecurityDataCorrectionRevisions",
            type: "date",
            nullable: true);

        migrationBuilder.AddColumn<double>(
            name: "BaseSplit_SplitRatio",
            table: "SecurityDataCorrectionRevisions",
            type: "float",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "BasePayout_PayoutAmount",
            table: "SecurityDataCorrectionRevisions");

        migrationBuilder.DropColumn(
            name: "BasePayout_PayoutDate",
            table: "SecurityDataCorrectionRevisions");

        migrationBuilder.DropColumn(
            name: "BasePrice_Average",
            table: "SecurityDataCorrectionRevisions");

        migrationBuilder.DropColumn(
            name: "BasePrice_Close",
            table: "SecurityDataCorrectionRevisions");

        migrationBuilder.DropColumn(
            name: "BasePrice_Date",
            table: "SecurityDataCorrectionRevisions");

        migrationBuilder.DropColumn(
            name: "BasePrice_High",
            table: "SecurityDataCorrectionRevisions");

        migrationBuilder.DropColumn(
            name: "BasePrice_Low",
            table: "SecurityDataCorrectionRevisions");

        migrationBuilder.DropColumn(
            name: "BasePrice_Open",
            table: "SecurityDataCorrectionRevisions");

        migrationBuilder.DropColumn(
            name: "BaseSplit_Date",
            table: "SecurityDataCorrectionRevisions");

        migrationBuilder.DropColumn(
            name: "BaseSplit_SplitRatio",
            table: "SecurityDataCorrectionRevisions");
    }
}
