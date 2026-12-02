using System;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FleetLedger.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddDriverTypesIncidentsPerformanceAndMileage : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "CurrentOdometerKm",
                table: "vehicles",
                type: "decimal(18,1)",
                precision: 18,
                scale: 1,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<string>(
                name: "DriverType",
                table: "drivers",
                type: "varchar(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "PSV")
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "ExperienceNotes",
                table: "drivers",
                type: "varchar(500)",
                maxLength: 500,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "LicenseClasses",
                table: "drivers",
                type: "varchar(50)",
                maxLength: 50,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<DateOnly>(
                name: "LicenseIssueDate",
                table: "drivers",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "PrimaryRouteId",
                table: "drivers",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "PriorExperienceYears",
                table: "drivers",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "driver_incidents",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    DriverId = table.Column<int>(type: "int", nullable: false),
                    VehicleId = table.Column<int>(type: "int", nullable: true),
                    IncidentDate = table.Column<DateOnly>(type: "date", nullable: false),
                    Category = table.Column<string>(type: "varchar(40)", maxLength: 40, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Severity = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Description = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ActionTaken = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    DeductionPoints = table.Column<int>(type: "int", nullable: false),
                    FineOrDamageAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    ChargeToDriverRecoverable = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    IsResolved = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    ResolutionNotes = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    JournalEntryId = table.Column<int>(type: "int", nullable: true),
                    CreatedBy = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CreatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_driver_incidents", x => x.Id);
                    table.ForeignKey(
                        name: "FK_driver_incidents_drivers_DriverId",
                        column: x => x.DriverId,
                        principalTable: "drivers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_driver_incidents_vehicles_VehicleId",
                        column: x => x.VehicleId,
                        principalTable: "vehicles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "driver_route_assignments",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    DriverId = table.Column<int>(type: "int", nullable: false),
                    RouteId = table.Column<int>(type: "int", nullable: false),
                    VehicleId = table.Column<int>(type: "int", nullable: true),
                    StartDate = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    EndDate = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    IsActive = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    Notes = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CreatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_driver_route_assignments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_driver_route_assignments_drivers_DriverId",
                        column: x => x.DriverId,
                        principalTable: "drivers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_driver_route_assignments_routes_RouteId",
                        column: x => x.RouteId,
                        principalTable: "routes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_driver_route_assignments_vehicles_VehicleId",
                        column: x => x.VehicleId,
                        principalTable: "vehicles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "vehicle_mileage_logs",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    VehicleId = table.Column<int>(type: "int", nullable: false),
                    WeekStartDate = table.Column<DateOnly>(type: "date", nullable: false),
                    WeekEndDate = table.Column<DateOnly>(type: "date", nullable: false),
                    OpeningOdometerKm = table.Column<decimal>(type: "decimal(18,1)", precision: 18, scale: 1, nullable: false),
                    ClosingOdometerKm = table.Column<decimal>(type: "decimal(18,1)", precision: 18, scale: 1, nullable: false),
                    DistanceCoveredKm = table.Column<decimal>(type: "decimal(18,1)", precision: 18, scale: 1, nullable: false),
                    PrimaryDriverId = table.Column<int>(type: "int", nullable: true),
                    Notes = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    RecordedBy = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CreatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_vehicle_mileage_logs", x => x.Id);
                    table.ForeignKey(
                        name: "FK_vehicle_mileage_logs_drivers_PrimaryDriverId",
                        column: x => x.PrimaryDriverId,
                        principalTable: "drivers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_vehicle_mileage_logs_vehicles_VehicleId",
                        column: x => x.VehicleId,
                        principalTable: "vehicles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_drivers_PrimaryRouteId",
                table: "drivers",
                column: "PrimaryRouteId");

            migrationBuilder.CreateIndex(
                name: "IX_driver_incidents_DriverId_IncidentDate",
                table: "driver_incidents",
                columns: new[] { "DriverId", "IncidentDate" });

            migrationBuilder.CreateIndex(
                name: "IX_driver_incidents_VehicleId",
                table: "driver_incidents",
                column: "VehicleId");

            migrationBuilder.CreateIndex(
                name: "IX_driver_route_assignments_DriverId_IsActive",
                table: "driver_route_assignments",
                columns: new[] { "DriverId", "IsActive" });

            migrationBuilder.CreateIndex(
                name: "IX_driver_route_assignments_RouteId",
                table: "driver_route_assignments",
                column: "RouteId");

            migrationBuilder.CreateIndex(
                name: "IX_driver_route_assignments_VehicleId",
                table: "driver_route_assignments",
                column: "VehicleId");

            migrationBuilder.CreateIndex(
                name: "IX_vehicle_mileage_logs_PrimaryDriverId",
                table: "vehicle_mileage_logs",
                column: "PrimaryDriverId");

            migrationBuilder.CreateIndex(
                name: "IX_vehicle_mileage_logs_VehicleId_WeekStartDate_WeekEndDate",
                table: "vehicle_mileage_logs",
                columns: new[] { "VehicleId", "WeekStartDate", "WeekEndDate" });

            migrationBuilder.AddForeignKey(
                name: "FK_drivers_routes_PrimaryRouteId",
                table: "drivers",
                column: "PrimaryRouteId",
                principalTable: "routes",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_drivers_routes_PrimaryRouteId",
                table: "drivers");

            migrationBuilder.DropTable(
                name: "driver_incidents");

            migrationBuilder.DropTable(
                name: "driver_route_assignments");

            migrationBuilder.DropTable(
                name: "vehicle_mileage_logs");

            migrationBuilder.DropIndex(
                name: "IX_drivers_PrimaryRouteId",
                table: "drivers");

            migrationBuilder.DropColumn(
                name: "CurrentOdometerKm",
                table: "vehicles");

            migrationBuilder.DropColumn(
                name: "DriverType",
                table: "drivers");

            migrationBuilder.DropColumn(
                name: "ExperienceNotes",
                table: "drivers");

            migrationBuilder.DropColumn(
                name: "LicenseClasses",
                table: "drivers");

            migrationBuilder.DropColumn(
                name: "LicenseIssueDate",
                table: "drivers");

            migrationBuilder.DropColumn(
                name: "PrimaryRouteId",
                table: "drivers");

            migrationBuilder.DropColumn(
                name: "PriorExperienceYears",
                table: "drivers");
        }
    }
}
