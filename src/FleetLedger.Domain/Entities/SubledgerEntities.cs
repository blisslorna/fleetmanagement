using System;
using System.Collections.Generic;
using FleetLedger.Domain.Common;
using FleetLedger.Domain.Enums;

namespace FleetLedger.Domain.Entities;

public class DriverSavingsTransaction : BaseEntity
{
    public int DriverId { get; set; }
    public Driver Driver { get; set; } = null!;

    public DriverSavingsMovementType MovementType { get; set; }
    public decimal Amount { get; set; }
    public DateTime TransactionDate { get; set; }
    public string PaymentMethod { get; set; } = "Cash";
    public string Reference { get; set; } = string.Empty;
    public string? Notes { get; set; }
    public bool IsReversed { get; set; }
    public int? ReversedTransactionId { get; set; }
    public int? JournalEntryId { get; set; }
}

public class DriverLoan : BaseEntity
{
    public string LoanReference { get; set; } = string.Empty;
    public int DriverId { get; set; }
    public Driver Driver { get; set; } = null!;

    public decimal PrincipalAmount { get; set; }
    public decimal InterestRatePercent { get; set; }
    public decimal OutstandingPrincipal { get; set; }
    public DateTime DisbursementDate { get; set; }
    public string PaymentMethod { get; set; } = "Cash";
    public LoanStatus Status { get; set; } = LoanStatus.Active;
    public string? Notes { get; set; }
    public int? JournalEntryId { get; set; }

    public ICollection<DriverLoanRepayment> Repayments { get; set; } = [];
}

public class DriverLoanRepayment : BaseEntity
{
    public int DriverLoanId { get; set; }
    public DriverLoan DriverLoan { get; set; } = null!;

    public DateTime PaymentDate { get; set; }
    public decimal PrincipalPaid { get; set; }
    public decimal InterestPaid { get; set; }
    public string PaymentMethod { get; set; } = "Cash";
    public string Reference { get; set; } = string.Empty;
    public bool IsReversed { get; set; }
    public int? JournalEntryId { get; set; }
}

public class BusinessLoan : BaseEntity
{
    public string LoanReference { get; set; } = string.Empty;
    public string LenderName { get; set; } = string.Empty;
    public int? VehicleId { get; set; }
    public Vehicle? Vehicle { get; set; }

    public decimal PrincipalAmount { get; set; }
    public decimal OutstandingPrincipal { get; set; }
    public decimal InterestRatePercent { get; set; }
    public DateTime StartDate { get; set; }
    public string PaymentMethod { get; set; } = "Bank";
    public LoanStatus Status { get; set; } = LoanStatus.Active;
    public string? Notes { get; set; }
    public int? JournalEntryId { get; set; }

    public ICollection<BusinessLoanRepayment> Repayments { get; set; } = [];
}

public class BusinessLoanRepayment : BaseEntity
{
    public int BusinessLoanId { get; set; }
    public BusinessLoan BusinessLoan { get; set; } = null!;

    public DateTime PaymentDate { get; set; }
    public decimal PrincipalPaid { get; set; }
    public decimal InterestPaid { get; set; }
    public string PaymentMethod { get; set; } = "Bank";
    public string Reference { get; set; } = string.Empty;
    public bool IsReversed { get; set; }
    public int? JournalEntryId { get; set; }
}

public class FixedAsset : BaseEntity
{
    public string AssetCode { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public int? VehicleId { get; set; }
    public Vehicle? Vehicle { get; set; }

    public DateTime AcquisitionDate { get; set; }
    public decimal AcquisitionCost { get; set; }
    public decimal SalvageValue { get; set; }
    public int UsefulLifeMonths { get; set; }
    public decimal AccumulatedDepreciation { get; set; }
    public string PaymentMethod { get; set; } = "Bank";
    public FixedAssetStatus Status { get; set; } = FixedAssetStatus.Active;
    public DateTime? DisposalDate { get; set; }
    public decimal? DisposalProceeds { get; set; }
    public int? AcquisitionJournalEntryId { get; set; }
    public int? DisposalJournalEntryId { get; set; }
}
