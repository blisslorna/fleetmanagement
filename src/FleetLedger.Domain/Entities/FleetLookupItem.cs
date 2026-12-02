using FleetLedger.Domain.Common;

namespace FleetLedger.Domain.Entities;

public class FleetLookupItem : BaseEntity
{
    public string Category { get; set; } = string.Empty; // "DriverDocumentType", "VehicleDocumentType", "ShiftType", "ExpenseCategory", "MaintenanceType"
    public string Code { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string? MetadataJson { get; set; } // e.g. { "requiresExpiry": true, "leadDays": 30, "isMandatory": true }
    public int SortOrder { get; set; } = 0;
    public bool IsActive { get; set; } = true;
    public bool IsSystemDefault { get; set; } = false;
}
