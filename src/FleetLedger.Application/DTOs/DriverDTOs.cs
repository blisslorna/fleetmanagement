using System;
using System.Collections.Generic;
using FleetLedger.Domain.Enums;
namespace FleetLedger.Application.DTOs;

public record DriverAliasDto(
    int Id,
    int DriverId,
    string RecognizedName,
    string NormalizedName,
    bool IsPrimary
);

public record DriverListDto(
    int Id,
    string FullName,
    string NationalId,
    string PhoneNumber,
    string? AlternativePhone,
    DateTime EmploymentStartDate,
    DriverStatus Status,
    int? CurrentVehicleId,
    string? CurrentVehicleReg,
    int AliasesCount,
    string? PhotoUrl = null,
    decimal TotalRemitted = 0m,
    int RemittanceCount = 0,
    DateTime? AssignmentStartDate = null,
    int? CurrentAssignmentId = null,
    DriverType DriverType = DriverType.PSV,
    int TotalExperienceYears = 0,
    string? LicenseClasses = null,
    int? PrimaryRouteId = null,
    string? PrimaryRouteName = null,
    decimal? PerformanceScore = null,
    string? PerformanceTier = null
);

public record DriverDetailDto(
    int Id,
    string FullName,
    string NationalId,
    string PhoneNumber,
    string? AlternativePhone,
    string? Address,
    DateTime EmploymentStartDate,
    DriverStatus Status,
    string? Notes,
    int? CurrentVehicleId,
    string? CurrentVehicleReg,
    IReadOnlyList<DriverAliasDto> Aliases,
    IReadOnlyList<DriverVehicleAssignmentDto> AssignmentHistory,
    string? PhotoUrl = null,
    decimal? AutoDeductLoanAmount = null,
    decimal? AutoDeductSavingsAmount = null,
    DriverType DriverType = DriverType.PSV,
    DateOnly? LicenseIssueDate = null,
    int PriorExperienceYears = 0,
    int TotalExperienceYears = 0,
    string? LicenseClasses = null,
    string? ExperienceNotes = null,
    int? PrimaryRouteId = null,
    string? PrimaryRouteName = null
)
{
    public int AliasesCount => Aliases?.Count ?? 0;
}

public record CreateDriverDto(
    string FullName,
    string NationalId,
    string PhoneNumber,
    string? AlternativePhone,
    string? Address,
    DateTime EmploymentStartDate,
    string? Notes,
    string? PrimaryBankPaymentName,
    string? PhotoUrl = null,
    DriverType DriverType = DriverType.PSV,
    DateOnly? LicenseIssueDate = null,
    int PriorExperienceYears = 0,
    string? LicenseClasses = null,
    string? ExperienceNotes = null,
    int? PrimaryRouteId = null
);

public record UpdateDriverDto(
    int Id,
    string FullName,
    string PhoneNumber,
    string? AlternativePhone,
    string? Address,
    DriverStatus? Status = null,
    string? Notes = null,
    string? PhotoUrl = null,
    decimal? AutoDeductLoanAmount = null,
    decimal? AutoDeductSavingsAmount = null,
    DriverType? DriverType = null,
    DateOnly? LicenseIssueDate = null,
    int? PriorExperienceYears = null,
    string? LicenseClasses = null,
    string? ExperienceNotes = null,
    int? PrimaryRouteId = null
);

public record ChangeDriverStatusDto(
    int DriverId,
    DriverStatus NewStatus,
    DateTime EffectiveDate,
    string? Reason,
    string? ChangedBy = null
);

public record DriverPaymentAttributionDto(
    DateTime Date,
    string DepositorName,
    decimal Amount,
    string ReferenceNumber,
    string VehicleRegistration,
    string MatchType,
    string Status
);

public record DriverArrearsSummaryDto(
    DateTime Date,
    string VehicleRegistration,
    decimal Expected,
    decimal Paid,
    decimal Deficit,
    string Status
);

public record DriverComplianceDto(
    int Id,
    string DocumentType,
    string? ReferenceNumber,
    DateTime? ExpiryDate,
    string Status,
    string? Notes,
    string? DocumentUrl
);

public record DriverComprehensiveDetailDto(
    DriverDetailDto Overview,
    IReadOnlyList<DriverVehicleAssignmentDto> VehicleHistory,
    IReadOnlyList<DriverPaymentAttributionDto> Remittances,
    IReadOnlyList<DriverArrearsSummaryDto> Arrears,
    IReadOnlyList<DriverComplianceDto> Compliance,
    IReadOnlyList<AuditLogDto> Activities
);

public record DriverStatementShiftItemDto(
    DateTime Date,
    string VehicleRegistration,
    string ShiftType,
    string Status,
    bool IsPublicHoliday,
    string? PublicHolidayName,
    decimal IndicativeTarget,
    decimal RemittedAmount
);

public record DriverStatementLoanItemDto(
    DateTime Date,
    string Reference,
    string Type,
    decimal Amount,
    decimal BalanceAfter
);

public record DriverStatementSavingsItemDto(
    DateTime Date,
    string Reference,
    string Type,
    decimal Amount,
    decimal BalanceAfter
);

public record DriverStatementDto(
    int DriverId,
    string DriverName,
    string PhoneNumber,
    DateTime FromDate,
    DateTime ToDate,
    int ShiftsWorked,
    int PublicHolidaysCount,
    int DaysOffCount,
    decimal TotalIndicativeTarget,
    decimal TotalRemittancesCollected,
    decimal OutstandingLoanBalance,
    decimal CurrentSavingsBalance,
    IReadOnlyList<DriverStatementShiftItemDto> Shifts,
    IReadOnlyList<DriverStatementLoanItemDto> LoanMovements,
    IReadOnlyList<DriverStatementSavingsItemDto> SavingsMovements
);

public record DriverRouteAssignmentDto(
    int Id,
    int DriverId,
    int RouteId,
    string RouteName,
    int? VehicleId,
    string? VehicleReg,
    DateTime StartDate,
    DateTime? EndDate,
    bool IsActive,
    string? Notes
);

public record AssignDriverRouteDto(
    int RouteId,
    int? VehicleId = null,
    DateTime? StartDate = null,
    string? Notes = null
);

public record DriverIncidentDto(
    int Id,
    int DriverId,
    int? VehicleId,
    string? VehicleReg,
    DateOnly IncidentDate,
    DriverIncidentCategory Category,
    DriverIncidentSeverity Severity,
    string Description,
    DriverIncidentAction ActionTaken,
    int DeductionPoints,
    decimal FineOrDamageAmount,
    bool ChargeToDriverRecoverable,
    bool IsResolved,
    string? ResolutionNotes,
    int? JournalEntryId,
    string CreatedBy,
    DateTime CreatedAt
);

public record CreateDriverIncidentDto(
    int? VehicleId,
    DateOnly IncidentDate,
    DriverIncidentCategory Category,
    DriverIncidentSeverity Severity,
    string Description,
    DriverIncidentAction ActionTaken,
    int DeductionPoints,
    decimal FineOrDamageAmount,
    bool ChargeToDriverRecoverable,
    string? CreatedBy = null
);

public record ResolveDriverIncidentDto(
    string? ResolutionNotes
);

public record DriverPerformanceDto(
    int DriverId,
    string DriverName,
    DriverType DriverType,
    DateTime FromDate,
    DateTime ToDate,
    decimal OverallScore,
    decimal StarRating,
    string RatingTier,
    int Rank,
    int TotalDriversRanked,
    decimal TargetScore,
    decimal AttendanceScore,
    decimal ConductScore,
    decimal VehicleCareScore,
    decimal TargetWeightPct,
    decimal AttendanceWeightPct,
    decimal ConductWeightPct,
    decimal VehicleCareWeightPct,
    decimal ExpectedTarget,
    decimal ActualRemitted,
    int ScheduledShifts,
    int WorkedShifts,
    int TotalIncidents,
    int TotalDeductionPoints
);
