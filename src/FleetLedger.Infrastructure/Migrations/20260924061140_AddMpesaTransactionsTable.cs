using System;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FleetLedger.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddMpesaTransactionsTable : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "mpesa_transactions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    TransId = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    TransactionType = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    TransTime = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    TransAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    BusinessShortCode = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    BillRefNumber = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Msisdn = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    FirstName = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    MiddleName = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    LastName = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    OrgAccountBalance = table.Column<decimal>(type: "decimal(65,30)", nullable: true),
                    ThirdPartyTransId = table.Column<string>(type: "longtext", nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    RawPayload = table.Column<string>(type: "longtext", nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ReceivedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    IsSimulation = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    ProcessingStatus = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ReviewReason = table.Column<string>(type: "longtext", nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ProcessingError = table.Column<string>(type: "longtext", nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    RetryCount = table.Column<int>(type: "int", nullable: false),
                    LastProcessingAttempt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    MatchedDriverId = table.Column<int>(type: "int", nullable: true),
                    MatchedVehicleId = table.Column<int>(type: "int", nullable: true),
                    AssignmentId = table.Column<int>(type: "int", nullable: true),
                    MatchingMethod = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    MatchingConfidence = table.Column<decimal>(type: "decimal(5,2)", precision: 5, scale: 2, nullable: false),
                    BankTransactionId = table.Column<int>(type: "int", nullable: true),
                    PaymentId = table.Column<int>(type: "int", nullable: true),
                    ReviewedBy = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ReviewedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    ManualOverrideReason = table.Column<string>(type: "longtext", nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CreatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_mpesa_transactions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_mpesa_transactions_bank_transactions_BankTransactionId",
                        column: x => x.BankTransactionId,
                        principalTable: "bank_transactions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_mpesa_transactions_driver_vehicle_assignments_AssignmentId",
                        column: x => x.AssignmentId,
                        principalTable: "driver_vehicle_assignments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_mpesa_transactions_drivers_MatchedDriverId",
                        column: x => x.MatchedDriverId,
                        principalTable: "drivers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_mpesa_transactions_payments_PaymentId",
                        column: x => x.PaymentId,
                        principalTable: "payments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_mpesa_transactions_vehicles_MatchedVehicleId",
                        column: x => x.MatchedVehicleId,
                        principalTable: "vehicles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_mpesa_transactions_AssignmentId",
                table: "mpesa_transactions",
                column: "AssignmentId");

            migrationBuilder.CreateIndex(
                name: "IX_mpesa_transactions_BankTransactionId",
                table: "mpesa_transactions",
                column: "BankTransactionId");

            migrationBuilder.CreateIndex(
                name: "IX_mpesa_transactions_MatchedDriverId",
                table: "mpesa_transactions",
                column: "MatchedDriverId");

            migrationBuilder.CreateIndex(
                name: "IX_mpesa_transactions_MatchedVehicleId",
                table: "mpesa_transactions",
                column: "MatchedVehicleId");

            migrationBuilder.CreateIndex(
                name: "IX_mpesa_transactions_Msisdn",
                table: "mpesa_transactions",
                column: "Msisdn");

            migrationBuilder.CreateIndex(
                name: "IX_mpesa_transactions_PaymentId",
                table: "mpesa_transactions",
                column: "PaymentId");

            migrationBuilder.CreateIndex(
                name: "IX_mpesa_transactions_ProcessingStatus",
                table: "mpesa_transactions",
                column: "ProcessingStatus");

            migrationBuilder.CreateIndex(
                name: "IX_mpesa_transactions_TransId",
                table: "mpesa_transactions",
                column: "TransId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_mpesa_transactions_TransTime",
                table: "mpesa_transactions",
                column: "TransTime");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "mpesa_transactions");
        }
    }
}
