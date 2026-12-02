namespace FleetLedger.Domain.Entities;

public class DriverComplianceRecord
{
    public int Id { get; set; }
    public int DriverId { get; set; }
    public Driver Driver { get; set; } = null!;
    
    public string DocumentType { get; set; } = string.Empty;
    public string? ReferenceNumber { get; set; }
    public DateTime? ExpiryDate { get; set; }
    public string Status { get; set; } = "Active"; // e.g. Active, Expired, Revoked
    public string? Notes { get; set; }
    public string? DocumentUrl { get; set; }
    
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
}
