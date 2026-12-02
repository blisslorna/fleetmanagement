using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations.Schema;
using FleetLedger.Domain.Common;
using FleetLedger.Domain.Enums;

namespace FleetLedger.Domain.Entities;

public class Driver : BaseEntity
{
    public string FullName { get; set; } = string.Empty;
    public string NationalId { get; set; } = string.Empty;
    public string PhoneNumber { get; set; } = string.Empty;
    public string? AlternativePhone { get; set; }
    public string? Address { get; set; }
    public DateTime EmploymentStartDate { get; set; }
    public DriverStatus Status { get; set; } = DriverStatus.Active;
    public DriverType DriverType { get; set; } = DriverType.PSV;
    public DateOnly? LicenseIssueDate { get; set; }
    public int PriorExperienceYears { get; set; }
    public string? LicenseClasses { get; set; }
    public string? ExperienceNotes { get; set; }
    public int? PrimaryRouteId { get; set; }
    public Route? PrimaryRoute { get; set; }
    public string? Notes { get; set; }
    public string? PhotoUrl { get; set; }
    public DayOfWeek? RoutineDayOff { get; set; }
    public decimal? AutoDeductLoanAmount { get; set; }
    public decimal? AutoDeductSavingsAmount { get; set; }

    [NotMapped]
    public int TotalExperienceYears
    {
        get
        {
            int licensedYears = LicenseIssueDate.HasValue
                ? Math.Max(0, (DateOnly.FromDateTime(DateTime.UtcNow.AddHours(3)).DayNumber - LicenseIssueDate.Value.DayNumber) / 365)
                : 0;
            return licensedYears + Math.Max(0, PriorExperienceYears);
        }
    }

    public ICollection<DriverPaymentName> PaymentNames { get; set; } = [];
    public ICollection<DriverVehicleAssignment> Assignments { get; set; } = [];
    public ICollection<DriverRouteAssignment> RouteAssignments { get; set; } = [];
    public ICollection<DriverIncident> Incidents { get; set; } = [];
    public ICollection<Payment> Payments { get; set; } = [];
    public ICollection<DriverComplianceRecord> ComplianceRecords { get; set; } = [];
}
