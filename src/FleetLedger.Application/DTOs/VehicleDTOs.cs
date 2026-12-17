using System;
using FleetLedger.Domain.Enums;

namespace FleetLedger.Application.DTOs;

public record DailyVehicleFinancialSummaryDto(
    DateTime Date,
    int VehicleId,
    string RegistrationNumber,
    int? DriverId,
    string? DriverName,
    decimal EffectiveTarget,
    decimal RecognizedPayments,
    decimal Outstanding,
    decimal Surplus,
    int PaymentCount
);

public record VehicleDocumentComplianceSummaryDto(
    int TotalDocuments,
    int ExpiredCount,
    int ExpiringSoonCount,
    int ValidCount,
    string Status
);

public record VehicleListDto(
    int Id,
    string RegistrationNumber,
    string Make,
    string Model,
    int Year,
    string? CurrentDriverName,
    int? CurrentDriverId,
    string? RouteName,
    string? Sacco,
    string VehicleType,
    int Capacity,
    int CurrentMileage,
    decimal ExpectedDailyRemittance,
    decimal EffectiveDailyTarget,
    decimal TodayRecognizedPayments,
    decimal TodayOutstanding,
    decimal TodaySurplus,
    VehicleStatus Status,
    VehicleDocumentComplianceSummaryDto? DocumentCompliance = null,
    DateOnly? SaleDate = null
);

public record VehicleDetailDto(
    int Id,
    string RegistrationNumber,
    string Make,
    string Model,
    int Year,
    string? ChassisNumber,
    string? EngineNumber,
    int? RouteId,
    string? RouteName,
    string? Sacco,
    string VehicleType,
    int Capacity,
    int CurrentMileage,
    decimal ExpectedDailyRemittance,
    decimal ExpectedWeeklyRemittance,
    VehicleStatus Status,
    DateTime? PurchaseDate,
    decimal? PurchasePrice,
    string? Notes,
    string? CurrentDriverName,
    int? CurrentDriverId,
    DailyVehicleFinancialSummaryDto TodayFinancials,
    decimal MonthToDateIncome,
    decimal MonthToDateExpenses,
    decimal MonthToDateNetProfit,
    DateOnly? SaleDate = null,
    decimal? SalePriceKes = null,
    string? BuyerName = null,
    string? DisposalReference = null,
    DateTime? DisposedAtUtc = null,
    string? DisposedByUserId = null
);

public record CreateVehicleDto(
    string RegistrationNumber,
    string Make,
    string Model,
    int Year,
    string? ChassisNumber,
    string? EngineNumber,
    int? RouteId,
    string? Sacco,
    string VehicleType,
    int Capacity,
    int CurrentMileage,
    decimal ExpectedDailyRemittance,
    decimal ExpectedWeeklyRemittance,
    DateTime? PurchaseDate,
    decimal? PurchasePrice,
    string? Notes,
    int? InitialDriverId = null,
    decimal? InitialDriverDailyTarget = null
);

public record UpdateVehicleDto(
    int Id,
    string Make,
    string Model,
    int Year,
    string? ChassisNumber = null,
    string? EngineNumber = null,
    int? RouteId = null,
    string? Sacco = null,
    string? VehicleType = null,
    int Capacity = 14,
    int CurrentMileage = 0,
    decimal ExpectedDailyRemittance = 0m,
    decimal ExpectedWeeklyRemittance = 0m,
    DateTime? PurchaseDate = null,
    decimal? PurchasePrice = null,
    string? Notes = null
);

public record VehicleStatusChangeDto(
    int VehicleId,
    VehicleStatus NewStatus,
    DateTime EffectiveDate,
    string? Reason,
    string? ChangedBy = null,
    bool UnassignDriver = false,
    int? LinkedDowntimeId = null,
    bool AllowOwnerOverride = false,
    bool IsOwnerCaller = false
);

public record VehicleRemittanceSummaryDto(
    int Id,
    DateTime RemittanceDate,
    int? DriverId,
    string? DriverName,
    decimal ExpectedTarget,
    decimal AllocatedAmount,
    decimal Shortfall,
    string Status,
    int PaymentCount,
    IReadOnlyList<VehiclePaymentItemDto>? AllocatedPayments = null
);

public record VehicleExpenseSummaryDto(
    int Id,
    DateTime ExpenseDate,
    string Category,
    decimal Amount,
    string Description,
    string? Supplier,
    string? ReceiptNumber,
    decimal? FuelLitres,
    decimal? PricePerLitre,
    string? RecordedBy
);

public record VehicleMaintenanceSummaryDto(
    int Id,
    DateTime ServiceDate,
    string MaintenanceType,
    int Mileage,
    decimal Cost,
    string Garage,
    DateTime? NextServiceDate,
    string? Notes,
    string Status,
    string? ShiftImpactMode = null,
    decimal? AdjustedExpectedAmount = null
);

public record VehiclePaymentItemDto(
    int Id,
    DateTime Date,
    string DepositorName,
    decimal Amount,
    string ReferenceNumber,
    string? DriverName,
    string MatchType,
    string Status
);

public record VehicleComprehensiveDetailDto(
    VehicleDetailDto Overview,
    IReadOnlyList<DriverVehicleAssignmentDto> CurrentAssignments,
    IReadOnlyList<DriverVehicleAssignmentDto> HistoricalAssignments,
    IReadOnlyList<VehicleRemittanceSummaryDto> Remittances,
    IReadOnlyList<VehicleExpenseSummaryDto> Expenses,
    IReadOnlyList<VehicleMaintenanceSummaryDto> Maintenance,
    IReadOnlyList<VehicleDocumentDto> Documents,
    IReadOnlyList<AuditLogDto> Activities,
    IReadOnlyList<VehiclePaymentItemDto>? Payments = null
);

public record VehicleDisposalImpactDto(
    int VehicleId,
    string RegistrationNumber,
    VehicleStatus CurrentStatus,
    DateOnly ProposedSaleDateEat,
    int? ActiveDriverId,
    string? ActiveDriverName,
    decimal OpenRemittanceArrearsKes,
    int OpenArrearsCount,
    decimal ActiveDriverLoan1130Kes,
    decimal HeldPrepayments2120Kes,
    int FutureScheduledMaintenanceCount,
    int FutureScheduledDowntimeCount,
    int FutureDailyTargetsCount,
    IReadOnlyList<VehicleTransferTargetDto> EligibleTransferVehicles
);

public record VehicleTransferTargetDto(int Id, string RegistrationNumber, string? DriverName);

public record DisposeVehicleRequestDto(
    DateOnly SaleDate,
    decimal? SalePriceKes = null,
    string? BuyerName = null,
    string? DisposalReference = null,
    string? Notes = null,
    Prepayment2120HandlingMode Prepayment2120Handling = Prepayment2120HandlingMode.None,
    int? TargetVehicleId = null,
    string RefundMethod = "Cash",
    VehicleStatus TargetStatus = VehicleStatus.Sold
);

public record DisposeVehicleResultDto(
    int VehicleId,
    string RegistrationNumber,
    DateOnly SaleDate,
    decimal? SalePriceKes,
    string? BuyerName,
    int UnassignedAssignmentsCount,
    decimal OpenArrearsCarriedForwardKes,
    decimal ActiveDriverLoan1130PreservedKes,
    decimal Prepayment2120HandledKes,
    string Prepayment2120Action,
    int CancelledMaintenanceCount,
    int CancelledDowntimeCount,
    int VoidedFutureRemittancesCount
);

public record ReverseVehicleDisposalRequestDto(
    DateOnly EffectiveDate,
    string Reason
);

public record ReverseVehicleDisposalResultDto(
    int VehicleId,
    string RegistrationNumber,
    string PreviousStatus,
    string NewStatus,
    DateOnly EffectiveDate,
    bool DriverUnassigned,
    int ResumedRemittanceTargetsCount,
    IReadOnlyList<string> Warnings
);

public record ReverseVehicleDowntimeRequestDto(
    string Reason
);

public record ReverseVehicleDowntimeResultDto(
    int DowntimeId,
    int VehicleId,
    string RegistrationNumber,
    string DowntimeStatus,
    string VehicleStatus,
    int RestoredShiftsCount,
    int RestoredRemittancesCount,
    int SkippedClosedOrSettledCount,
    IReadOnlyList<string> Warnings
);

