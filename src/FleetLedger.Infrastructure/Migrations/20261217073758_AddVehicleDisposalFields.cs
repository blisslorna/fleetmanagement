using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FleetLedger.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddVehicleDisposalFields : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "BuyerName",
                table: "vehicles",
                type: "varchar(150)",
                maxLength: 150,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "DisposalReference",
                table: "vehicles",
                type: "varchar(200)",
                maxLength: 200,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<DateTime>(
                name: "DisposedAtUtc",
                table: "vehicles",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DisposedByUserId",
                table: "vehicles",
                type: "varchar(100)",
                maxLength: 100,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<DateOnly>(
                name: "SaleDate",
                table: "vehicles",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "SalePriceKes",
                table: "vehicles",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "BuyerName",
                table: "vehicles");

            migrationBuilder.DropColumn(
                name: "DisposalReference",
                table: "vehicles");

            migrationBuilder.DropColumn(
                name: "DisposedAtUtc",
                table: "vehicles");

            migrationBuilder.DropColumn(
                name: "DisposedByUserId",
                table: "vehicles");

            migrationBuilder.DropColumn(
                name: "SaleDate",
                table: "vehicles");

            migrationBuilder.DropColumn(
                name: "SalePriceKes",
                table: "vehicles");
        }
    }
}
