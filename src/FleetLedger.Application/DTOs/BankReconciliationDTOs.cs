using System;
using System.Collections.Generic;
using FleetLedger.Domain.Enums;

namespace FleetLedger.Application.DTOs;

public record RawParsedRowDto(
    string ExternalReference,
    DateTime Date,
    TimeSpan Time,
    decimal Amount,
    TransactionDirection Direction,
    BankTransactionType TransactionType,
    string DepositorName,
    string? RawNarration,
    string? AccountNumber,
    ParseConfidence Confidence,
    string? ParseWarning,
    int RowNumber
);

public record ParsedStatementResultDto(
    string BankName,
    string FileName,
    IReadOnlyList<RawParsedRowDto> ValidRows,
    IReadOnlyList<RawParsedRowDto> PartialRows,
    IReadOnlyList<string> ParseErrors
);

public record BankImportBatchSummaryDto(
    int BatchId,
    string BatchReference,
    string BankName,
    string FileName,
    DateTime ImportDate,
    int TotalRows,
    int NewImported,
    int DuplicatesSkipped,
    int DebitChargesSkipped,
    int MatchedPendingCount,
    int NeedsReviewCount,
    int UnmatchedCount,
    int AutoReconciledCount = 0
);

public record ReconciliationQueueItemDto(
    int Id,
    string ExternalTransactionReference,
    string TransactionFingerprint,
    DateTime TransactionDate,
    TimeSpan TransactionTime,
    decimal Amount,
    TransactionDirection Direction,
    BankTransactionType TransactionType,
    PaymentSourceType SourceType,
    string BankName,
    string? OriginalDepositorName,
    string? NormalizedDepositorName,
    string? RawNarration,
    BankTransactionStatus Status,
    PaymentResolutionStatus? AutomatedResolutionStatus,
    PaymentResolutionStatus? FinalResolutionStatus,
    ReconciliationReviewReason ReviewReason,
    string? ReviewReasonExplanation,
    int? MatchedDriverId,
    string? MatchedDriverName,
    int? MatchedVehicleId,
    string? MatchedVehicleRegistration,
    IReadOnlyList<ResolutionCandidateDriverDto> Candidates,
    int? PaymentId,
    bool IsReversal,
    int? RelatedTransactionId,
    string? ReversalReason,
    string? ManualCorrectionReason,
    string? OverriddenBy,
    DateTime? OverriddenAt,
    string? MatchingMethod = null,
    string? AllocationStatus = null,
    string? SourceBucket = null,
    int? StatementId = null,
    int? StatementLineId = null
);

public record ReconciliationSummaryDto(
    int MatchedPendingCount,
    int NeedsReviewCount,
    int UnmatchedCount,
    int IgnoredCount,
    int ConfirmedTodayCount,
    decimal TotalPendingAmount,
    int AutoReconciledCount = 0,
    int AllocationFailedCount = 0,
    int TotalImportedCount = 0,
    int PossibleDuplicatesCount = 0,
    int FailedCount = 0,
    int AllocatedCount = 0,
    decimal? LatestExternalMpesaBalance = null,
    decimal GlMpesaBalance = 0m,
    decimal MpesaBalanceVariance = 0m,
    decimal? LatestExternalBankBalance = null,
    decimal GlBankBalance = 0m,
    decimal BankBalanceVariance = 0m
);

public record ManualCorrectionDto(
    int BankTransactionId,
    int DriverId,
    int VehicleId,
    string Reason,
    string OverriddenBy,
    bool SaveAsRecognizedAlias = false,
    DateTime? CorrectedDate = null,
    decimal? CorrectedAmount = null
);

public record ManualDepositDto(
    DateTime Date,
    decimal Amount,
    int DriverId,
    int VehicleId,
    PaymentSourceType SourceType,
    string? Reference,
    string? Notes,
    string RecordedBy
);

public record IncomingBankPaymentRequest(
    string Reference,
    decimal Amount,
    string DepositorName,
    DateTime? Date = null,
    string? BankName = "Equity Bank",
    string? AccountNumber = null,
    string? RawNarration = null,
    bool IsDebit = false,
    string? BillRefNumber = null,
    string? PhoneNumber = null,
    decimal TransactionFee = 0m,
    decimal? ExternalAccountBalance = null,
    string? SourceChannel = null,
    string? TransTime = null
);

public record WebhookReversalRequestDto(
    string SourceChannel,
    string ExternalTransactionId,
    string? Reason = null,
    string? RawPayload = null
);

public record WebhookReversalResultDto(
    bool Success,
    string Outcome,
    int? BankTransactionId,
    int? ReversalJournalId,
    string Message
);

public record IncomingPaymentResultDto(
    bool AutoMatched,
    int BankTransactionId,
    int? PaymentId,
    string DepositorName,
    decimal Amount,
    string? DriverName,
    string? VehicleRegistration,
    string Status,
    string Message
);

public record SplitAllocationItemDto(
    BankDepositPurpose Purpose,
    decimal Amount,
    int? DriverId = null,
    int? VehicleId = null,
    int? DriverLoanId = null,
    decimal? PrincipalPaid = null,
    decimal? InterestPaid = null
);

public record RouteBankDepositDto(
    int BankTransactionId,
    BankDepositPurpose Purpose,
    int? DriverId = null,
    int? VehicleId = null,
    int? DriverLoanId = null,
    decimal? PrincipalPaid = null,
    decimal? InterestPaid = null,
    string Reason = "",
    string OverriddenBy = "Owner",
    bool SaveAsRecognizedAlias = false,
    int? BusinessLoanId = null,
    int? ExpenseId = null,
    IReadOnlyList<SplitAllocationItemDto>? SplitAllocations = null
);

public record RouteBankDepositResultDto(
    int BankTransactionId,
    BankDepositPurpose Purpose,
    string Summary,
    int? PaymentId = null,
    int? JournalEntryId = null,
    IReadOnlyList<SettledArrearItemDto>? SettledArrears = null,
    bool HasSurplus = false,
    decimal SurplusAmount = 0m,
    DateTime? NextOperatingDate = null
);

public record ManualCashMpesaReceiptDto(
    string PaymentMethod,
    decimal Amount,
    DateTime Date,
    string PayerName,
    string? Reference = null,
    string? Notes = null
);

public record StatementUploadRowPreviewDto(
    int RowNumber,
    string? TransactionDate,
    string DepositorName,
    string Reference,
    decimal Amount,
    string Direction,
    string Status,
    string StatusReason
);

public record StatementUploadPreviewDto(
    string FileName,
    string SourceChannel,
    string BankName,
    int TotalRows,
    int ReadyCount,
    int DuplicateCount,
    int SkippedDebitCount,
    int ClosedPeriodCount,
    int InvalidCount,
    decimal ReadyTotalAmount,
    IReadOnlyList<StatementUploadRowPreviewDto> Rows
);

public record StatementUploadCommitResultDto(
    int BatchId,
    string BatchReference,
    string FileName,
    int TotalRows,
    int ImportedCount,
    int DuplicateCount,
    int SkippedDebitCount,
    int ClosedPeriodCount,
    int InvalidCount,
    decimal ImportedTotalAmount,
    string? DateRangeStart,
    string? DateRangeEnd
);
