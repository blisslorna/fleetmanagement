using System;
using FleetLedger.Domain.Common;
using FleetLedger.Domain.Enums;

namespace FleetLedger.Domain.Entities;

public class VehicleDocument : BaseEntity
{
    public int VehicleId { get; set; }
    public Vehicle Vehicle { get; set; } = null!;

    public string DocumentName { get; set; } = string.Empty;
    public DocumentType DocumentType { get; set; } = DocumentType.Other;
    public string? DocumentNumber { get; set; }
    public DateTime IssueDate { get; set; }
    public DateTime ExpiryDate { get; set; }
    public string? FilePath { get; set; }
    public string? Notes { get; set; }

    public bool IsExpired => DateTime.UtcNow.Date > ExpiryDate.Date;
    public int DaysUntilExpiry => (ExpiryDate.Date - DateTime.UtcNow.Date).Days;
}
