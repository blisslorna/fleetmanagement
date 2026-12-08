using System;

namespace FleetLedger.Application.DTOs;

public class AuditFilterDto
{
    public DateTime? FromDate { get; set; }
    public DateTime? ToDate { get; set; }
    public string? EntityType { get; set; }
    public string? Action { get; set; }
    public string? PerformedBy { get; set; }
    public string? SearchTerm { get; set; }
    public string? Outcome { get; set; }
    public string? Category { get; set; }
    public string? Severity { get; set; }
    public string? PresetGroup { get; set; }
    public int PageNumber { get; set; } = 1;
    public int PageSize { get; set; } = 50;
}

public class AuditLogEntryDto
{
    public int Id { get; set; }
    public DateTime Timestamp { get; set; }
    public string FormattedTimestamp => Timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
    public string Action { get; set; } = string.Empty;
    public string Entity { get; set; } = string.Empty;
    public string? EntityId { get; set; }
    public string PerformedBy { get; set; } = "Owner";
    public string ActorRole { get; set; } = "-";
    public string Source { get; set; } = "Web / API";
    public string Category { get; set; } = "System & Backups";
    public string Severity { get; set; } = "Info";
    public string SubjectTag { get; set; } = "System";
    public string Summary { get; set; } = string.Empty;
    public string? CorrelationId { get; set; }
    public string? Description { get; set; }
    public string? PreviousValue { get; set; }
    public string? NewValue { get; set; }
    public string? MetadataJson { get; set; }
    public string Outcome { get; set; } = "Success";
    public bool HasDiff => !string.IsNullOrWhiteSpace(PreviousValue) || !string.IsNullOrWhiteSpace(NewValue);
}

public record AuditLogDto(
    int Id,
    DateTime Timestamp,
    string Action,
    string Entity,
    string? EntityId,
    string PerformedBy,
    string? Description,
    string? PreviousValue,
    string? NewValue);

public record PagedAuditResultDto(
    IEnumerable<AuditLogEntryDto> Items,
    int Page,
    int PageSize,
    int TotalCount,
    int TotalPages);

public record AuditSummaryResultDto(
    int TotalEvents,
    int SuccessfulMutations,
    int AuthorizationDenials,
    int FailedOperations,
    int CriticalAndWarnings = 0,
    int FinancialAndLoans = 0,
    int ShiftsHolidaysAndFleet = 0);
