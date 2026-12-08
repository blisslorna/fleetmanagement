using System;
using FleetLedger.Domain.Common;
using FleetLedger.Domain.Enums;

namespace FleetLedger.Domain.Entities;

/// <summary>
/// Actionable alert surfaced to Owner/Admin accounts (e.g., pending public holiday target decisions).
/// </summary>
public class OwnerNotification : BaseEntity
{
    public string NotificationType { get; set; } = "PublicHolidayDecision";
    public string Title { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public NotificationSeverity Severity { get; set; } = NotificationSeverity.Warning;

    public int? PublicHolidayId { get; set; }
    public PublicHoliday? PublicHoliday { get; set; }
    public DateOnly? HolidayDate { get; set; }

    public string? ActionUrl { get; set; }
    public string Status { get; set; } = "Pending";
    public bool IsRead { get; set; }
    public string? ResolvedByUserId { get; set; }
    public DateTime? ResolvedAtUtc { get; set; }
    public string DeduplicationKey { get; set; } = string.Empty;
}
