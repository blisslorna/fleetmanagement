using System;
using System.Collections.Generic;
using FleetLedger.Domain.Common;

namespace FleetLedger.Domain.Entities;

public enum StatementLineDirection
{
    Credit = 1,
    Debit = 2
}

public enum StatementLineMatchStatus
{
    Unmatched = 0,
    AutoMatched = 1,
    ManuallyAllocated = 2,
    Ignored = 3,
    Reversed = 4,
    PendingMatch = 5,
    UnallocatedInflow = 6
}

public class BankStatementImport : BaseEntity
{
    public int BankAccountId { get; set; }
    public string BankAccountName { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string FileFormat { get; set; } = "CSV"; // CSV or XLSX
    public DateOnly? DateRangeStart { get; set; }
    public DateOnly? DateRangeEnd { get; set; }
    public decimal? OpeningBalanceKes { get; set; }
    public decimal? ClosingBalanceKes { get; set; }
    public int TotalRows { get; set; }
    public int ImportedRows { get; set; }
    public int DuplicateRowsSkipped { get; set; }
    public int ClosedPeriodRowsSkipped { get; set; }
    public string UploadedByUserId { get; set; } = string.Empty;
    public DateTime UploadedAtUtc { get; set; } = DateTime.UtcNow;

    public ICollection<BankStatementLine> Lines { get; set; } = [];
}

public class BankStatementLine : BaseEntity
{
    public int ImportId { get; set; }
    public BankStatementImport Import { get; set; } = null!;

    public int BankAccountId { get; set; }
    public DateOnly TransactionDate { get; set; }
    public DateOnly? ValueDate { get; set; }
    public string? Reference { get; set; }
    public string Description { get; set; } = string.Empty;
    public string? CounterpartyName { get; set; }
    public StatementLineDirection Direction { get; set; } = StatementLineDirection.Credit;
    public decimal AmountKes { get; set; }
    public decimal? RunningBalanceKes { get; set; }

    /// <summary>
    /// Deterministic SHA-256 hex digest of BankAccountId + TransactionDate + Direction + AmountKes + NormalizedReference + RunningBalanceKes (or row sequence).
    /// Unique per BankAccountId to prevent duplicate lines across overlapping statement uploads.
    /// </summary>
    public string FingerprintHash { get; set; } = string.Empty;

    public StatementLineMatchStatus MatchStatus { get; set; } = StatementLineMatchStatus.Unmatched;
    public int? MatchedDriverId { get; set; }
    public Driver? MatchedDriver { get; set; }
    public int? MatchedVehicleId { get; set; }
    public Vehicle? MatchedVehicle { get; set; }
    public int? LinkedPaymentId { get; set; }
    public Payment? LinkedPayment { get; set; }
    public int? LinkedExpenseId { get; set; }
    public Expense? LinkedExpense { get; set; }
    public decimal? MatchConfidence { get; set; }
    public string? AppliedSummary { get; set; }
    public string? Notes { get; set; }
}

public class MonthlyBankReconciliation : BaseEntity
{
    public int BankAccountId { get; set; }
    public string BankAccountName { get; set; } = string.Empty;
    public int Year { get; set; }
    public int Month { get; set; }
    public decimal StatementOpeningBalanceKes { get; set; }
    public decimal TotalMatchedCreditsKes { get; set; }
    public decimal TotalMatchedDebitsKes { get; set; }
    public decimal ExpectedClosingBalanceKes { get; set; }
    public decimal StatementClosingBalanceKes { get; set; }
    public decimal DifferenceKes { get; set; }
    public bool IsReconciled { get; set; }
    public string? ConfirmedByUserId { get; set; }
    public string? ConfirmedByUserName { get; set; }
    public DateTime? ConfirmedAtUtc { get; set; }
    public string? Notes { get; set; }
}
