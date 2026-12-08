using System;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FleetLedger.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddPublicHolidayDecisionWorkflow : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "ActualRemittedAmount",
                table: "daily_remittances",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<bool>(
                name: "IsHolidayDecisionPending",
                table: "daily_remittances",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "HolidayWorkOutcome",
                table: "daily_remittance_driver_shifts",
                type: "varchar(30)",
                maxLength: 30,
                nullable: false,
                defaultValue: "NotApplicable")
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "owner_notifications",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    NotificationType = table.Column<string>(type: "varchar(60)", maxLength: 60, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Title = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Message = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Severity = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    PublicHolidayId = table.Column<int>(type: "int", nullable: true),
                    HolidayDate = table.Column<DateOnly>(type: "date", nullable: true),
                    ActionUrl = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Status = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    IsRead = table.Column<bool>(type: "tinyint(1)", nullable: false, defaultValue: false),
                    ResolvedByUserId = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ResolvedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    DeduplicationKey = table.Column<string>(type: "varchar(120)", maxLength: 120, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CreatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_owner_notifications", x => x.Id);
                    table.ForeignKey(
                        name: "FK_owner_notifications_public_holidays_PublicHolidayId",
                        column: x => x.PublicHolidayId,
                        principalTable: "public_holidays",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "public_holiday_occurrence_decisions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    PublicHolidayId = table.Column<int>(type: "int", nullable: false),
                    HolidayDate = table.Column<DateOnly>(type: "date", nullable: false),
                    DecisionStatus = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    TargetPercentage = table.Column<decimal>(type: "decimal(5,2)", precision: 5, scale: 2, nullable: true),
                    FallbackApplied = table.Column<bool>(type: "tinyint(1)", nullable: false, defaultValue: false),
                    Notes = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    DecidedByUserId = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    DecidedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_public_holiday_occurrence_decisions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_public_holiday_occurrence_decisions_public_holidays_PublicHo~",
                        column: x => x.PublicHolidayId,
                        principalTable: "public_holidays",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_owner_notifications_DeduplicationKey",
                table: "owner_notifications",
                column: "DeduplicationKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_owner_notifications_PublicHolidayId",
                table: "owner_notifications",
                column: "PublicHolidayId");

            migrationBuilder.CreateIndex(
                name: "IX_owner_notifications_Status_HolidayDate",
                table: "owner_notifications",
                columns: new[] { "Status", "HolidayDate" });

            migrationBuilder.CreateIndex(
                name: "IX_public_holiday_occurrence_decisions_PublicHolidayId_HolidayD~",
                table: "public_holiday_occurrence_decisions",
                columns: new[] { "PublicHolidayId", "HolidayDate" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "owner_notifications");

            migrationBuilder.DropTable(
                name: "public_holiday_occurrence_decisions");

            migrationBuilder.DropColumn(
                name: "ActualRemittedAmount",
                table: "daily_remittances");

            migrationBuilder.DropColumn(
                name: "IsHolidayDecisionPending",
                table: "daily_remittances");

            migrationBuilder.DropColumn(
                name: "HolidayWorkOutcome",
                table: "daily_remittance_driver_shifts");
        }
    }
}
