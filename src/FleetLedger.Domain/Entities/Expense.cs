using System;
using FleetLedger.Domain.Common;
using FleetLedger.Domain.Enums;

namespace FleetLedger.Domain.Entities;

public class Expense : BaseEntity
{
    public int? VehicleId { get; set; }
    public Vehicle? Vehicle { get; set; }

    public ExpenseScope ExpenseScope { get; set; } = ExpenseScope.Vehicle;
    public DateTime ExpenseDate { get; set; }
    public ExpenseCategory Category { get; set; } = ExpenseCategory.Other;
    public decimal Amount { get; set; }
    public string Description { get; set; } = string.Empty;
    public string PaymentMethod { get; set; } = "Cash";
    public string? Reference { get; set; }
    public string? Supplier { get; set; }
    public string? ReceiptPath { get; set; }
    public string? Notes { get; set; }

    public ExpenseStatus Status { get; set; } = ExpenseStatus.Active;
    public string? VoidReason { get; set; }
    public string? VoidedBy { get; set; }
    public DateTime? VoidedAt { get; set; }

    public int? OdometerReading { get; set; }
    public decimal? FuelLitres { get; set; }
    public decimal? PricePerLitre { get; set; }

    // Bank statement 1-to-Many reference matching (never unique)
    public string? BankReference { get; set; }
    public string? NormalizedBankReference { get; set; }
    public int? BankAccountId { get; set; }
    public int? LinkedBankStatementLineId { get; set; }
}
