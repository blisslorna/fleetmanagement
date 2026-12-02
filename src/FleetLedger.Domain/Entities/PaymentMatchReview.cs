using FleetLedger.Domain.Common;
using FleetLedger.Domain.Enums;

namespace FleetLedger.Domain.Entities;

public class PaymentMatchReview : BaseEntity
{
    public int BankTransactionId { get; set; }
    public BankTransaction BankTransaction { get; set; } = null!;

    public int? PaymentId { get; set; }
    public Payment? Payment { get; set; }

    public ReviewType ReviewType { get; set; } = ReviewType.AutoMatched;
    public int? CandidateDriverId { get; set; }
    public Driver? CandidateDriver { get; set; }

    public int? AssignedDriverId { get; set; }
    public Driver? AssignedDriver { get; set; }

    public int? AssignedVehicleId { get; set; }
    public Vehicle? AssignedVehicle { get; set; }

    public decimal ConfidenceScore { get; set; } = 100m;
    public string ReviewedBy { get; set; } = "Owner";
    public string? ReasonOrNotes { get; set; }
}
