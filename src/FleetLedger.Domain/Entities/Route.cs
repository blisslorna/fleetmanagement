using System.Collections.Generic;
using FleetLedger.Domain.Common;

namespace FleetLedger.Domain.Entities;

public class Route : BaseEntity
{
    public string RouteName { get; set; } = string.Empty;
    public string StartingPoint { get; set; } = string.Empty;
    public string Destination { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string? Sacco { get; set; }
    public decimal StandardDailyTarget { get; set; }
    public string Status { get; set; } = "Active";

    public ICollection<Vehicle> Vehicles { get; set; } = [];
}
