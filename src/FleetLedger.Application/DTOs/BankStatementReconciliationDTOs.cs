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
    string? RunningBalanceColumn = null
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
    decimal? MatchConfidence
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
    IReadOnlyList<StatementPreviewRowDto> Rows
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
    string? AppliedToSummary = null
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
    bool SaveAsDepositorAlias = false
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
    string? Notes = null
);
