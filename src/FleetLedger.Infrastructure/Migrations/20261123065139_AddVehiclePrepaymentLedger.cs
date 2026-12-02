using System;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FleetLedger.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddVehiclePrepaymentLedger : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsRevenueRecognized",
                table: "payment_allocations",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "RecognizedAtUtc",
                table: "payment_allocations",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "VehiclePrepaymentId",
                table: "payment_allocations",
                type: "int",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "vehicle_prepayments",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    PrepaymentReference = table.Column<string>(type: "varchar(40)", maxLength: 40, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    VehicleId = table.Column<int>(type: "int", nullable: false),
                    DriverId = table.Column<int>(type: "int", nullable: true),
                    SourcePaymentId = table.Column<int>(type: "int", nullable: true),
                    PaymentMethod = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    OriginalAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    AvailableAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    AppliedAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    RecognizedAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    RefundedAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    ReversedAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    LiabilityBalance = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    Currency = table.Column<string>(type: "varchar(10)", maxLength: 10, nullable: false, defaultValue: "KES")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Status = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    LiabilityAccountCode = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false, defaultValue: "2120")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    RevenueAccountCode = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false, defaultValue: "4010")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Notes = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CreatedBy = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Version = table.Column<int>(type: "int", nullable: false, defaultValue: 1),
                    CreatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_vehicle_prepayments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_vehicle_prepayments_drivers_DriverId",
                        column: x => x.DriverId,
                        principalTable: "drivers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_vehicle_prepayments_payments_SourcePaymentId",
                        column: x => x.SourcePaymentId,
                        principalTable: "payments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_vehicle_prepayments_vehicles_VehicleId",
                        column: x => x.VehicleId,
                        principalTable: "vehicles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "prepayment_movements",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    VehiclePrepaymentId = table.Column<int>(type: "int", nullable: false),
                    MovementSequence = table.Column<int>(type: "int", nullable: false),
                    MovementType = table.Column<string>(type: "varchar(40)", maxLength: 40, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    AvailableAfter = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    AppliedAfter = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    RecognizedAfter = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    RefundedAfter = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    ReversedAfter = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    LiabilityAfter = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    DebitAccountCode = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CreditAccountCode = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    MovementDate = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    EffectiveOperatingDate = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    RelatedPaymentId = table.Column<int>(type: "int", nullable: true),
                    RelatedPaymentAllocationId = table.Column<int>(type: "int", nullable: true),
                    RelatedDailyRemittanceId = table.Column<int>(type: "int", nullable: true),
                    RelatedReversalId = table.Column<int>(type: "int", nullable: true),
                    Reference = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Explanation = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Actor = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    IdempotencyKey = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CreatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_prepayment_movements", x => x.Id);
                    table.ForeignKey(
                        name: "FK_prepayment_movements_daily_remittances_RelatedDailyRemittanc~",
                        column: x => x.RelatedDailyRemittanceId,
                        principalTable: "daily_remittances",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_prepayment_movements_financial_reversal_records_RelatedRever~",
                        column: x => x.RelatedReversalId,
                        principalTable: "financial_reversal_records",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_prepayment_movements_payment_allocations_RelatedPaymentAlloc~",
                        column: x => x.RelatedPaymentAllocationId,
                        principalTable: "payment_allocations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_prepayment_movements_payments_RelatedPaymentId",
                        column: x => x.RelatedPaymentId,
                        principalTable: "payments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_prepayment_movements_vehicle_prepayments_VehiclePrepaymentId",
                        column: x => x.VehiclePrepaymentId,
                        principalTable: "vehicle_prepayments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_payment_allocations_VehiclePrepaymentId",
                table: "payment_allocations",
                column: "VehiclePrepaymentId");

            migrationBuilder.CreateIndex(
                name: "IX_prepayment_movements_EffectiveOperatingDate",
                table: "prepayment_movements",
                column: "EffectiveOperatingDate");

            migrationBuilder.CreateIndex(
                name: "IX_prepayment_movements_IdempotencyKey",
                table: "prepayment_movements",
                column: "IdempotencyKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_prepayment_movements_MovementType",
                table: "prepayment_movements",
                column: "MovementType");

            migrationBuilder.CreateIndex(
                name: "IX_prepayment_movements_RelatedDailyRemittanceId",
                table: "prepayment_movements",
                column: "RelatedDailyRemittanceId");

            migrationBuilder.CreateIndex(
                name: "IX_prepayment_movements_RelatedPaymentAllocationId",
                table: "prepayment_movements",
                column: "RelatedPaymentAllocationId");

            migrationBuilder.CreateIndex(
                name: "IX_prepayment_movements_RelatedPaymentId",
                table: "prepayment_movements",
                column: "RelatedPaymentId");

            migrationBuilder.CreateIndex(
                name: "IX_prepayment_movements_RelatedReversalId",
                table: "prepayment_movements",
                column: "RelatedReversalId");

            migrationBuilder.CreateIndex(
                name: "IX_prepayment_movements_VehiclePrepaymentId_MovementSequence",
                table: "prepayment_movements",
                columns: new[] { "VehiclePrepaymentId", "MovementSequence" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_vehicle_prepayments_DriverId",
                table: "vehicle_prepayments",
                column: "DriverId");

            migrationBuilder.CreateIndex(
                name: "IX_vehicle_prepayments_PrepaymentReference",
                table: "vehicle_prepayments",
                column: "PrepaymentReference",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_vehicle_prepayments_SourcePaymentId",
                table: "vehicle_prepayments",
                column: "SourcePaymentId");

            migrationBuilder.CreateIndex(
                name: "IX_vehicle_prepayments_Status",
                table: "vehicle_prepayments",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_vehicle_prepayments_VehicleId",
                table: "vehicle_prepayments",
                column: "VehicleId");

            migrationBuilder.AddForeignKey(
                name: "FK_payment_allocations_vehicle_prepayments_VehiclePrepaymentId",
                table: "payment_allocations",
                column: "VehiclePrepaymentId",
                principalTable: "vehicle_prepayments",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_payment_allocations_vehicle_prepayments_VehiclePrepaymentId",
                table: "payment_allocations");

            migrationBuilder.DropTable(
                name: "prepayment_movements");

            migrationBuilder.DropTable(
                name: "vehicle_prepayments");

            migrationBuilder.DropIndex(
                name: "IX_payment_allocations_VehiclePrepaymentId",
                table: "payment_allocations");

            migrationBuilder.DropColumn(
                name: "IsRevenueRecognized",
                table: "payment_allocations");

            migrationBuilder.DropColumn(
                name: "RecognizedAtUtc",
                table: "payment_allocations");

            migrationBuilder.DropColumn(
                name: "VehiclePrepaymentId",
                table: "payment_allocations");
        }
    }
}
