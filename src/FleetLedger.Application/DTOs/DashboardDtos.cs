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

// === Unified Single-Table Owner Overview DTOs (EAT / UTC+3) ===

public record OwnerOverviewDto(
    DateTime BusinessDateEat,
    DateTime MtdStartEat,
    bool CanViewFinancials,
    OwnerSummaryStripDto SummaryStrip,
    IReadOnlyList<OwnerUnifiedFleetRowDto> FleetRows,
    OwnerMtdTotalsDto MtdTotals
);

public record OwnerSummaryStripDto(
    decimal TodayCollectedKes,
    decimal TodayExpectedKes,
    decimal TodayCollectionRatePct,
    int ActiveVehiclesCount,
    int TotalVehiclesCount,
    int GroundedVehiclesCount,
    int InactiveVehiclesCount,
    int GroundedExemptedCount,
    int ActiveDriversCount,
    int TotalDriversCount,
    int AssignedActiveDriversCount,
    int UnassignedActiveDriversCount,
    int UnassignedActiveVehiclesCount,
    decimal TotalOpenRemittanceArrearsKes,
    decimal MtdNetProfitKes,
    decimal ActiveDriverLoans1130Kes,
    decimal TomorrowPrepayments2120Kes,
    decimal BusinessLoansOutstandingKes,
    decimal SaccoMonthlyFeesKes,
    decimal UnallocatedInflowsKes,
    int UnallocatedInflowsCount
);

public record OwnerUnifiedFleetRowDto(
    int VehicleId,
    int? RemittanceId,
    string RegistrationNumber,
    string AssignedDriverName,
    string? DriverStatus,
    string? DriverType,
    string ShiftStatus,
    decimal TodayTargetKes,
    decimal TodayCollectedKes,
    decimal PrepaymentApplied2120Kes,
    string RemittanceStatus,
    string? StatusNote,
    decimal MtdCollectedKes,
    decimal MtdDirectExpensesKes,
    decimal MtdNetContributionKes,
    decimal OpenArrearsKes,
    decimal DriverLoan1130Kes,
    int GroundedDays
);

public record OwnerMtdTotalsDto(
    decimal MtdTargetKes,
    decimal MtdCollectedKes,
    decimal MtdDirectExpensesKes,
    decimal MtdNetContributionKes,
    decimal GeneralOverheadMtdKes,
    decimal FleetNetProfitMtdKes,
    OwnerChannelSplitDto ChannelSplitMtd
);

public record OwnerChannelSplitDto(
    decimal MpesaKes,
    decimal BankKes,
    decimal CashKes
);
