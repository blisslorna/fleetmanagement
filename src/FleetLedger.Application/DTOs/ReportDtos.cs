using System;
using System.Collections.Generic;
using FleetLedger.Domain.Enums;

namespace FleetLedger.Application.DTOs;

public enum ReportQuickRange
{
    Today = 1,
    Yesterday = 2,
    ThisWeek = 3,
    MonthToDate = 4,
    YearToDate = 5,
    Custom = 6
}

public enum ReportType
{
    VehicleProfitLoss = 1,
    FleetProfitLoss = 2,
    DriverCompliance = 3,
    RemittancesLedger = 4,
    ExpensesLedger = 5
}

public record DateRangeFilterDto(
    DateTime StartDate,
    DateTime EndDate,
    ReportQuickRange QuickRange = ReportQuickRange.Custom
);

public record VehicleProfitLossDto(
    int VehicleId,
    string RegistrationNumber,
    string RouteName,
    string CurrentDriverName,
    decimal TotalAllocatedRemittances,
    decimal DirectExpenses,
    decimal NetOperatingResult,
    decimal OperatingMarginPercentage,
    decimal FuelCost,
    decimal MaintenanceCost,
    decimal OtherCost,
    decimal ExpectedRemittances = 0m,
    decimal OutstandingArrears = 0m
);

public record FleetProfitLossSummaryDto(
    DateTime PeriodStart,
    DateTime PeriodEnd,
    decimal TotalAllocatedRemittances,
    decimal VehicleDirectExpenses,
    decimal FleetGeneralExpenses,
    decimal TotalOperatingExpenses,
    decimal FleetNetOperatingResult,
    decimal OperatingMarginPercentage,
    IReadOnlyList<VehicleProfitLossDto> VehicleBreakdowns,
    decimal TotalExpectedRemittances = 0m,
    decimal TotalOutstandingArrears = 0m,
    decimal FleetGeneralFuelCost = 0m,
    decimal FleetGeneralMaintenanceCost = 0m,
    decimal FleetGeneralOtherCost = 0m
);

public record DriverComplianceScorecardDto(
    int DriverId,
    string DriverName,
    string PhoneNumber,
    string AssignedVehicleRegistration,
    int EligibleOperatingDays,
    int DaysMetTarget,
    int DaysUnderpaid,
    int DaysNoRemittance,
    decimal ComplianceRatePercentage,
    decimal CumulativeTarget,
    decimal CumulativeRemitted,
    decimal TotalArrears
)
{
    public DriverReliabilityTier ReliabilityTier =>
        ComplianceRatePercentage >= 90.0m ? DriverReliabilityTier.Reliable :
        ComplianceRatePercentage >= 75.0m ? DriverReliabilityTier.Fair :
        DriverReliabilityTier.HighRisk;
}

public record VehiclePerformanceBreakdownDto(
    int VehicleId,
    string RegistrationNumber,
    decimal CollectionRatePercentage,
    decimal TotalAllocatedRemittances,
    decimal EffectiveTarget,
    decimal OutstandingArrears,
    decimal VehicleDirectExpenses,
    decimal NetOperatingResult
);

public record ExportRequestDto(
    ReportType ReportType,
    DateRangeFilterDto DateRange,
    ReportExportFormat Format,
    int? TargetVehicleId = null,
    int? TargetDriverId = null
);

public sealed record ExportResultDto(
    string FileName,
    string ContentType,
    string FilePath
);
