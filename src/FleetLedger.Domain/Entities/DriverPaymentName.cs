using FleetLedger.Domain.Common;

namespace FleetLedger.Domain.Entities;

public class DriverPaymentName : BaseEntity
{
    public int DriverId { get; set; }
    public Driver Driver { get; set; } = null!;

    public string RecognizedName { get; set; } = string.Empty;
    public string NormalizedName { get; set; } = string.Empty;
    public bool IsPrimary { get; set; }
}
