using System;
using System.Collections.Generic;
using FleetLedger.Domain.Enums;

namespace FleetLedger.Application.DTOs;

public record ExpenseDto(
    int Id,
    ExpenseScope Scope,
    int? VehicleId,
    string? VehicleRegistration,
    ExpenseCategory Category,
    decimal Amount,
    DateTime ExpenseDate,
    string Description,
    string PaymentMethod,
    string? Supplier,
    string? Reference,
    string? ReceiptPath,
    string? Notes,
    ExpenseStatus Status,
    string? VoidReason,
    string? VoidedBy,
    DateTime? VoidedAt,
    int? OdometerReading,
    decimal? FuelLitres,
    decimal? PricePerLitre,
    int? MaintenanceRecordId,
    DateTime CreatedAt,
    bool IsCreditSettled = false,
    string? AllocationGroupId = null,
    string? BankReference = null,
    int? BankAccountId = null,
    int? LinkedBankStatementLineId = null
);

public record SettleCreditExpenseDto(
    int ExpenseId,
    string PaymentMethod,
    DateTime PaymentDate,
    string? Reference = null,
    string PaidBy = "Owner"
);

public record CreateExpenseDto(
    ExpenseScope Scope,
    int? VehicleId,
    ExpenseCategory Category,
    decimal Amount,
    DateTime ExpenseDate,
    string Description,
    string PaymentMethod = "Cash",
    string? Supplier = null,
    string? Reference = null,
    string? ReceiptPath = null,
    string? Notes = null,
    int? OdometerReading = null,
    decimal? FuelLitres = null,
    decimal? PricePerLitre = null,
    bool AlsoCreateMaintenanceRecord = false,
    MaintenanceType? MaintenanceType = null,
    string? Garage = null,
    string? RenewsDocumentType = null,
    DateOnly? NewExpiryDate = null,
    string? BankReference = null,
    int? BankAccountId = null
);

public record UpdateExpenseDto(
    int Id,
    decimal Amount,
    ExpenseCategory Category,
    string Description,
    string PaymentMethod,
    string? Supplier,
    string? Reference,
    string? Notes,
    int? OdometerReading
);

public record VoidExpenseDto(
    int ExpenseId,
    string Reason,
    string VoidedBy = "Owner",
    FleetLedger.Domain.Enums.ExpenseReversalMode? ReversalMode = null
);

public record ExpenseSummaryDto(
    decimal TotalExpenses,
    decimal VehicleExpenses,
    decimal FleetGeneralExpenses,
    IDictionary<string, decimal> CategoryBreakdown
);

public record ExpenseFilterDto(
    ExpenseScope? Scope = null,
    int? VehicleId = null,
    ExpenseCategory? Category = null,
    DateTime? StartDate = null,
    DateTime? EndDate = null,
    string? SearchTerm = null,
    bool IncludeVoided = false
);

public record VehicleExpenseSplitLineDto(
    int VehicleId,
    decimal? CustomAmount = null
);

public record CreateSplitExpenseDto(
    ExpenseCategory Category,
    decimal TotalAmount,
    DateTime ExpenseDate,
    string Description,
    IReadOnlyList<VehicleExpenseSplitLineDto> Allocations,
    string SplitMode = "Equal", // "Equal" | "Custom"
    string PaymentMethod = "Cash",
    string? Supplier = null,
    string? Reference = null,
    string? ReceiptPath = null,
    string? Notes = null
);

public record SplitExpenseResultDto(
    string AllocationGroupId,
    decimal TotalAmount,
    int VehicleCount,
    IReadOnlyList<ExpenseDto> Expenses
);
