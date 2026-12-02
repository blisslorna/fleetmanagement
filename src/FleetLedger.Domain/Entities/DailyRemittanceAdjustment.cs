using System;
using FleetLedger.Domain.Common;

namespace FleetLedger.Domain.Entities;

public class DailyRemittanceAdjustment : BaseEntity
{
    public int DailyRemittanceId { get; set; }
    public DailyRemittance DailyRemittance { get; set; } = null!;

    public decimal AmountAdjustment { get; set; }
    public string Reason { get; set; } = string.Empty;
    public string AdjustedBy { get; set; } = "Owner";
    public DateTime AdjustedAt { get; set; } = DateTime.UtcNow;
}
