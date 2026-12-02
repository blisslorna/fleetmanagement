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
