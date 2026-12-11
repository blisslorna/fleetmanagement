using System;
using System.Collections.Generic;

namespace FleetLedger.Application.DTOs;

public record KpiCardDto(
    string Title,
    string Value,
    string? Subtitle = null,
    string? Icon = null,
    string? BadgeText = null,
    string? BadgeColor = null
);

public record AlertItemDto(
    string Title,
    string Message,
    string Severity, // Info, Warning, Danger
    DateTime? DueDate = null,
    string? TargetModule = null
);

public record RecentActivityDto(
    string Title,
    string Description,
    DateTime Timestamp,
    string? Category = null
);

public record DailyOperatingTrendPointDto(
    DateTime Date,
    decimal DailyAllocatedRemittances,
    decimal DailyActiveExpenses,
    decimal DailyOperatingResult
);

public record DashboardSummaryDto(
    int TotalMatatus,
    int ActiveDrivers,
    decimal TodayExpected,
    decimal TodayReceived,
    decimal TodayOutstanding,
    decimal TodayExpenses,
    decimal TodayNetPosition,
    IReadOnlyList<KpiCardDto> Kpis,
    IReadOnlyList<AlertItemDto> Alerts,
    IReadOnlyList<RecentActivityDto> RecentActivities,
    IReadOnlyList<DailyOperatingTrendPointDto>? OperatingTrends = null,
    IReadOnlyList<VehiclePerformanceBreakdownDto>? VehicleRankings = null,
    DateTime? LastBankImportAt = null,
    DateTime? LastAllocationRunAt = null,
    DateTime? LastDashboardRefreshAt = null,
    decimal PeriodExpected = 0m,
    decimal PeriodReceived = 0m,
    decimal PeriodOutstanding = 0m,
    decimal TotalCumulativeArrears = 0m
);

// === 4-Band Owner Overview DTOs (EAT / UTC+3) ===

public record OwnerOverviewDto(
    string Range,
    DateTime BusinessDateEat,
    DateTime PeriodStartEat,
    DateTime PeriodEndEat,
    bool CanViewFinancials,
    OwnerTodayPulseDto TodayPulse,
    IReadOnlyList<OwnerVehicleShiftRowDto> TodayShiftBoard,
    IReadOnlyList<OwnerCollectionTrendPointDto> CollectionTrend,
    OwnerChannelSplitDto ChannelSplitMtd,
    OwnerExpenseBreakdownDto ExpenseBreakdownMtd,
    IReadOnlyList<OwnerVehicleContributionDto> VehicleContributionRanking,
    OwnerSeparateBalancesDto SeparateBalances,
    IReadOnlyList<OwnerServiceWatchItemDto> ServiceDueWatchlist,
    IReadOnlyList<OwnerComplianceWatchItemDto> ExpiringComplianceWatchlist
);

public record OwnerTodayPulseDto(
    decimal TodayCollectedKes,
    decimal TodayExpectedKes,
    decimal TodayCollectionRatePct,
    int TodayExemptedShiftsCount,
    int TodayPendingHolidayCount,
    int ActiveVehiclesCount,
    int GroundedVehiclesCount,
    int InactiveVehiclesCount,
    decimal TotalOpenRemittanceArrearsKes,
    decimal MtdCollectedKes,
    decimal MtdDirectVehicleExpensesKes,
    decimal MtdGeneralOverheadKes,
    decimal MtdNetOperatingPositionKes,
    decimal UnallocatedInflowsKes,
    int UnallocatedInflowsCount
);

public record OwnerVehicleShiftRowDto(
    int VehicleId,
    int? RemittanceId,
    string RegistrationNumber,
    string AssignedDriverName,
    string ShiftStatus,
    decimal ExpectedAmountKes,
    decimal ActualCollectedKes,
    decimal PrepaymentAppliedKes,
    decimal VarianceKes,
    string RemittanceState,
    string? GroundingNote
);

public record OwnerCollectionTrendPointDto(
    DateTime Date,
    string Label,
    decimal ExpectedKes,
    decimal CollectedKes,
    decimal ExemptedKes
);

public record OwnerChannelSplitDto(
    decimal MpesaKes,
    decimal BankKes,
    decimal CashKes,
    decimal TotalKes
);

public record OwnerExpenseBreakdownDto(
    decimal DirectVehicleCostsKes,
    decimal Gl5020MaintenanceRepairsKes,
    decimal OtherDirectVehicleCostsKes,
    decimal GeneralOverheadKes,
    decimal TotalExpensesKes
);

public record OwnerVehicleContributionDto(
    int VehicleId,
    string RegistrationNumber,
    decimal CollectedKes,
    decimal DirectExpensesKes,
    decimal NetContributionKes,
    int GroundedDays
);

public record OwnerSeparateBalancesDto(
    decimal TomorrowPrepayments2120Kes,
    decimal ActiveDriverLoans1130Kes,
    decimal BusinessLoansOutstandingKes,
    decimal SaccoMonthlyFeesKes
);

public record OwnerServiceWatchItemDto(
    int VehicleId,
    string RegistrationNumber,
    string MaintenanceType,
    DateTime? NextServiceDate,
    int? NextServiceMileage,
    int CurrentMileage,
    string Urgency, // Overdue, DueSoon
    string Detail
);

public record OwnerComplianceWatchItemDto(
    string EntityType, // Vehicle, Driver
    int EntityId,
    string EntityLabel,
    string DocumentName,
    DateTime ExpiryDate,
    int DaysRemaining,
    string Urgency // Expired, Urgent, Warning
);
