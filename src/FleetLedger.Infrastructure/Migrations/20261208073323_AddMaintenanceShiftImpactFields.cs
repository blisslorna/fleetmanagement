using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FleetLedger.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddMaintenanceShiftImpactFields : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "AdjustedExpectedAmount",
                table: "maintenance_records",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ImpactEndDate",
                table: "maintenance_records",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ImpactStartDate",
                table: "maintenance_records",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "LinkedDowntimeId",
                table: "maintenance_records",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ShiftImpactMode",
                table: "maintenance_records",
                type: "varchar(40)",
                maxLength: 40,
                nullable: false,
                defaultValue: "NoShiftImpact")
                .Annotation("MySql:CharSet", "utf8mb4");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AdjustedExpectedAmount",
                table: "maintenance_records");

            migrationBuilder.DropColumn(
                name: "ImpactEndDate",
                table: "maintenance_records");

            migrationBuilder.DropColumn(
                name: "ImpactStartDate",
                table: "maintenance_records");

            migrationBuilder.DropColumn(
                name: "LinkedDowntimeId",
                table: "maintenance_records");

            migrationBuilder.DropColumn(
                name: "ShiftImpactMode",
                table: "maintenance_records");
        }
    }
}
