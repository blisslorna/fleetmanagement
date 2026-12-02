using System;
using FleetLedger.Domain.Common;
using FleetLedger.Domain.Enums;

namespace FleetLedger.Domain.Entities;

public class PaymentAllocation : BaseEntity
{
    public int PaymentId { get; set; }
    public Payment Payment { get; set; } = null!;

    public int DailyRemittanceId { get; set; }
    public DailyRemittance DailyRemittance { get; set; } = null!;

    public int? VehiclePrepaymentId { get; set; }
    public VehiclePrepayment? VehiclePrepayment { get; set; }

    public decimal AllocatedAmount { get; set; }
    public DateTime AllocationDate { get; set; } = DateTime.UtcNow;
    public bool IsRevenueRecognized { get; set; }
    public DateTime? RecognizedAtUtc { get; set; }
    public string? Notes { get; set; }

    public PaymentAllocationStatus Status { get; set; } = PaymentAllocationStatus.Active;
    public DateTime? ReversedAt { get; set; }
    public string? ReversedBy { get; set; }
    public string? ReversalReason { get; set; }
}
