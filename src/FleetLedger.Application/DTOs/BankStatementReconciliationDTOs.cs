using System;
using System.Collections.Generic;
using FleetLedger.Domain.Enums;

namespace FleetLedger.Application.DTOs;

public record StatementColumnMappingDto(
    string? DateColumn = null,
    string? DescriptionColumn = null,
    string? ReferenceColumn = null,
    string? CreditColumn = null,
    string? DebitColumn = null,
    string? AmountColumn = null,
    string? RunningBalanceColumn = null,
    string? ValueDateColumn = null,
    string? TransactionTypeColumn = null
);

public record StatementPreviewRowDto(
    int RowNumber,
    DateOnly TransactionDate,
    DateOnly? ValueDate,
    string? Reference,
    string Description,
    string? CounterpartyName,
    string Direction,
    decimal AmountKes,
    decimal? RunningBalanceKes,
    string FingerprintHash,
    string RowStatus, // New | Duplicate | ClosedPeriod | Invalid
    string? StatusNote,
    int? SuggestedDriverId,
    string? SuggestedDriverName,
    int? SuggestedVehicleId,
    string? SuggestedVehicleReg,
    decimal? MatchConfidence,
    string? TransactionType = null,
    string? HintVehicleReg = null,
    string? HintCategory = null
);

public record StatementPreviewResponseDto(
    string FileName,
    string FileFormat,
    int BankAccountId,
    string BankAccountName,
    IReadOnlyList<string> DetectedHeaders,
    StatementColumnMappingDto AppliedMapping,
    DateOnly? DateRangeStart,
    DateOnly? DateRangeEnd,
    decimal? OpeningBalanceKes,
    decimal? ClosingBalanceKes,
    int TotalRows,
    int NewRowsCount,
    int DuplicateRowsCount,
    int ClosedPeriodRowsCount,
    int InvalidRowsCount,
    int SuggestedMatchesCount,
    IReadOnlyList<StatementPreviewRowDto> Rows,
    IReadOnlyList<string>? BalanceChainWarnings = null
);

public record StatementCommitResultDto(
    int ImportId,
    string FileName,
    string FileFormat,
    int BankAccountId,
    string BankAccountName,
    int TotalRows,
    int ImportedRows,
    int DuplicateRowsSkipped,
    int ClosedPeriodRowsSkipped,
    int AutoMatchedCount,
    int UnmatchedCount,
    decimal? OpeningBalanceKes,
    decimal? ClosingBalanceKes
);

public record StatementLineAllocationChipDto(
    int AllocationId,
    DateOnly PaidOn,
    DateOnly SettledForDate,
    decimal AmountKes,
    string Status,
    string AllocationType = "Remittance"
);

public record LinkedLedgerItemDto(
    string EntityType, // Expense | Maintenance | JournalEntry
    int EntityId,
    DateOnly Date,
    decimal AmountKes,
    string Description,
    string? BankReference
);

public record BankStatementLineDto(
    int Id,
    int ImportId,
    int BankAccountId,
    DateOnly TransactionDate,
    DateOnly? ValueDate,
    string? Reference,
    string Description,
    string? CounterpartyName,
    string Direction,
    decimal AmountKes,
    decimal? RunningBalanceKes,
    string MatchStatus,
    int? MatchedDriverId,
    string? MatchedDriverName,
    int? MatchedVehicleId,
    string? MatchedVehicleReg,
    int? LinkedPaymentId,
    int? LinkedExpenseId,
    string? AppliedSummary,
    IReadOnlyList<StatementLineAllocationChipDto> Allocations,
    DateOnly? PaidOn = null,
    string? AppliedToSummary = null,
    string? TransactionType = null,
    string? NormalizedReference = null,
    int? LinkedMaintenanceRecordId = null,
    int? LinkedJournalEntryId = null,
    string? HintVehicleReg = null,
    string? HintCategory = null,
    string? MatchWarning = null,
    string? ExclusionReason = null,
    bool IsAdjustment = false,
    IReadOnlyList<LinkedLedgerItemDto>? LinkedItems = null,
    decimal RemainingSurplusKes = 0m
);

public record BankAccountOptionDto(int Id, string Code, string Name);

public record MonthlyReconciliationSummaryDto(
    int BankAccountId,
    string BankAccountName,
    int Year,
    int Month,
    decimal StatementOpeningBalanceKes,
    decimal TotalMatchedCreditsKes,
    decimal TotalMatchedDebitsKes,
    decimal ExpectedClosingBalanceKes,
    decimal StatementClosingBalanceKes,
    decimal DifferenceKes,
    bool IsBalanced,
    int UnmatchedCreditsCount,
    decimal UnmatchedCreditsKes,
    int UnmatchedDebitsCount,
    decimal UnmatchedDebitsKes,
    decimal UnallocatedInflowsKes,
    decimal TotalBankChargesKes,
    bool IsConfirmedReconciled,
    string? ConfirmedByUserName,
    DateTime? ConfirmedAtUtc,
    bool CanConfirm,
    IReadOnlyList<string> Blockers
);

public record ReconciliationSummaryResponseDto(
    string Mode,
    int BankAccountId,
    string BankAccountName,
    DateOnly RangeStart,
    DateOnly RangeEnd,
    IReadOnlyList<BankStatementLineDto> Lines,
    int UnmatchedCount,
    decimal UnallocatedInflowsKes,
    MonthlyReconciliationSummaryDto? MonthlySummary,
    IReadOnlyList<BankAccountOptionDto> BankAccounts
);

public record AllocateStatementLineFifoRequestDto(
    int DriverId,
    int VehicleId,
    string? Notes = null,
    bool SaveAsDepositorAlias = false,
    decimal? SplitDriverLoanAmountKes = null,
    int? DriverLoanId = null,
    decimal? SplitPrepaymentAmountKes = null
);

public record RecordStatementDebitExpenseRequestDto(
    string Scope, // Vehicle | General
    int? VehicleId,
    ExpenseCategory Category,
    string? Description = null,
    string? Notes = null
);

public record IgnoreStatementLineRequestDto(string Reason);

public record ConfirmMonthlyReconciliationRequestDto(
    int BankAccountId,
    int Year,
    int Month,
    decimal? OpeningBalanceKes = null,
    decimal? ClosingBalanceKes = null,
    string? Notes = null,
    int? StatementId = null,
    decimal? DepositsInTransitKes = null,
    decimal? OutstandingWithdrawalsKes = null
);

public record StatementLedgerCandidateDto(
    string CandidateType, // Expense | Maintenance | Payment | JournalEntry
    int EntityId,
    int? JournalEntryId,
    string JournalReference,
    DateOnly Date,
    decimal NetAmountKes,
    string Description,
    string? BankReference,
    string? NormalizedReference,
    bool IsPriorUncleared,
    string? ConflictHint = null
);

public record SelfReversingPairSuggestionDto(
    int DebitLineId,
    int CreditLineId,
    string Reference,
    decimal AmountKes,
    DateOnly Date,
    string Description
);

public record StatementWorkspaceResponseDto(
    int StatementId,
    int BankAccountId,
    string BankAccountName,
    string Currency,
    string Period,
    int Year,
    int Month,
    string FileName,
    string Status, // InProgress | Finalized
    bool IsReadOnly,
    DateTime UploadedAtUtc,
    DateTime? LastSavedAtUtc,
    DateTime? FinalizedAtUtc,
    string? FinalizedByUserName,
    decimal StatementOpeningKes,
    decimal StatementEndingKes,
    decimal BookBalanceKes,
    decimal OutstandingDepositsKes,
    decimal OutstandingChecksKes,
    decimal DifferenceKes,
    decimal ProgressPct,
    int TotalLinesCount,
    int ResolvedLinesCount,
    int PendingLinesCount,
    bool CanFinalize,
    IReadOnlyList<string> Blockers,
    IReadOnlyList<BankStatementLineDto> BankLines,
    IReadOnlyList<StatementLedgerCandidateDto> LedgerCandidates,
    IReadOnlyList<BankAccountOptionDto> BankAccounts,
    IReadOnlyList<string>? BalanceChainWarnings = null,
    IReadOnlyList<SelfReversingPairSuggestionDto>? SelfReversingPairs = null
);

public record AutoMatchPassResultDto(
    int StatementId,
    int SingleMatchedCount,
    int SplitMatchedCount,
    int ConflictsFlaggedCount,
    int RemainingPendingCount,
    IReadOnlyList<string> Messages
);

public record LinkStatementLineToLedgerRequestDto(
    IReadOnlyList<int>? ExpenseIds = null,
    IReadOnlyList<int>? MaintenanceRecordIds = null,
    int? JournalEntryId = null,
    string? Notes = null,
    int? BusinessLoanId = null,
    int? DriverLoanId = null,
    bool AllowPartialSettlement = false
);

public record CarryForwardStatementLineRequestDto(string Note);

public record InternalTransferRequestDto(
    string CounterpartyAccountCode, // 1010 | 1020 | 1030
    string? Notes = null
);

public record PairSelfReversingRequestDto(
    int DebitLineId,
    int CreditLineId,
    string? Reason = null
);

public record CreateFromBankLineRequestDto(
    string EntryType, // VehicleExpense | GeneralOverhead | DriverLoanPayout | DriverSavingsPayout
    int? VehicleId = null,
    int? DriverId = null,
    ExpenseCategory? Category = null,
    string? Description = null,
    string? Notes = null
);

public record SplitLoanRepaymentFromBankDto(
    int BusinessLoanId,
    decimal PrincipalKes,
    decimal InterestKes,
    decimal FeeKes = 0m,
    string? Notes = null
);

public record ApplyStatementSurplusRequestDto(
    string Destination, // Prepayment2120 | DriverLoan1130 | DriverSavings2130
    decimal AmountKes,
    int? DriverLoanId = null,
    string? Notes = null
);

public record ApplyStatementSurplusResultDto(
    int LineId,
    string Destination,
    decimal AmountAppliedKes,
    int? LinkedPaymentId,
    int? CreatedRecordId,
    string Summary
);

public record ClearCarryForwardOpenPeriodRequestDto(
    int DriverId,
    int VehicleId,
    string? Notes = null
);

public record ClearCarryForwardOpenPeriodResultDto(
    int ClosedLineId,
    DateOnly ClearingDateEat,
    int ClearingJournalEntryId,
    int CreatedPaymentId,
    decimal ClearedAmountKes,
    string Summary
);

public record CreateStatementAdjustmentRequestDto(
    string AdjustmentType, // BankCharges | ExciseDuty | OnlineAccessFee | BankInterest | VehicleExpense | GeneralOverhead
    string Scope = "General",
    int? VehicleId = null,
    ExpenseCategory? Category = null,
    string? Description = null,
    string? Notes = null
);

public record ReconciliationHistoryItemDto(
    int StatementId,
    int BankAccountId,
    string BankAccountName,
    int Year,
    int Month,
    string Period,
    string FileName,
    string Status,
    bool IsReconciled,
    decimal StatementOpeningKes,
    decimal StatementEndingKes,
    decimal BookBalanceKes,
    decimal DifferenceKes,
    int TotalLinesCount,
    int MatchedCount,
    int AdjustedCount,
    int ExcludedCount,
    string? FinalizedByUserName,
    DateTime? FinalizedAtUtc,
    DateTime UploadedAtUtc
);

public record BankReferenceMatchHintDto(
    int StatementLineId,
    DateOnly TransactionDate,
    decimal AmountKes,
    string Reference,
    string Description,
    bool AmountMatches,
    string HintMessage
);
