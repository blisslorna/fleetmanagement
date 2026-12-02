namespace FleetLedger.Domain.Enums;

public enum PrepaymentStatus
{
    Available = 0,
    PartiallyApplied = 1,
    FullyApplied = 2,
    PartiallyRecognized = 3,
    FullyRecognized = 4,
    PartiallyRefunded = 5,
    FullyRefunded = 6,
    Reversed = 7
}

public enum PrepaymentMovementType
{
    PrepaymentReceived = 0,
    AllocatedToFutureRemittance = 1,
    ReleasedFromAllocation = 2,
    RevenueRecognized = 3,
    RevenueRecognitionReversed = 4,
    RefundIssued = 5,
    Reversal = 6,
    BalanceCorrection = 7
}
