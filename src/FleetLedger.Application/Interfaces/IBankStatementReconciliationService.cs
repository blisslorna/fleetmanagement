using System;
using System.IO;
using System.Threading.Tasks;
using FleetLedger.Application.DTOs;
using FleetLedger.Domain.Common;

namespace FleetLedger.Application.Interfaces;

public interface IBankStatementReconciliationService
{
    Task<Result<StatementPreviewResponseDto>> PreviewStatementAsync(
        Stream fileStream,
        string fileName,
        int? bankAccountId,
        StatementColumnMappingDto? mapping = null);

    Task<Result<StatementCommitResultDto>> CommitStatementImportAsync(
        Stream fileStream,
        string fileName,
        int? bankAccountId,
        StatementColumnMappingDto? mapping,
        decimal? openingBalanceOverride,
        decimal? closingBalanceOverride,
        bool autoMatchHighConfidence,
        string actorUserId,
        string actorUserName);

    Task<Result<ReconciliationSummaryResponseDto>> GetReconciliationSummaryAsync(
        int? bankAccountId,
        string mode,
        DateOnly? date,
        string? month,
        DateOnly? startDate,
        DateOnly? endDate,
        decimal? openingBalanceOverride = null,
        decimal? closingBalanceOverride = null);

    Task<Result<BankStatementLineDto>> AllocateLineFifoAsync(
        int lineId,
        AllocateStatementLineFifoRequestDto request,
        string actorUserName);

    Task<Result<BankStatementLineDto>> RecordDebitAsExpenseAsync(
        int lineId,
        RecordStatementDebitExpenseRequestDto request,
        string actorUserName);

    Task<Result<BankStatementLineDto>> IgnoreLineAsync(
        int lineId,
        IgnoreStatementLineRequestDto request,
        string actorUserName);

    Task<Result<BankStatementLineDto>> MarkLineUnallocatedAsync(
        int lineId,
        string? notes,
        string actorUserName);

    Task<Result<BankStatementLineDto>> MarkLineCarryForwardAsync(
        int lineId,
        CarryForwardStatementLineRequestDto request,
        string actorUserName);

    Task<Result<MonthlyReconciliationSummaryDto>> ConfirmMonthlyReconciliationAsync(
        ConfirmMonthlyReconciliationRequestDto request,
        string actorUserId,
        string actorUserName);

    Task<Result<StatementWorkspaceResponseDto>> GetStatementWorkspaceAsync(
        int statementId,
        string ledgerFilter = "all");

    Task<Result<AutoMatchPassResultDto>> RunAutoMatchPassAsync(
        int statementId,
        string actorUserName);

    Task<Result<BankStatementLineDto>> LinkLineToLedgerAsync(
        int lineId,
        LinkStatementLineToLedgerRequestDto request,
        string actorUserName);

    Task<Result<BankStatementLineDto>> UnmatchLineAsync(
        int lineId,
        string? reason,
        string actorUserName);

    Task<Result<BankStatementLineDto>> CreateAdjustmentForLineAsync(
        int lineId,
        CreateStatementAdjustmentRequestDto request,
        string actorUserName);

    Task<Result<IReadOnlyList<ReconciliationHistoryItemDto>>> GetReconciliationHistoryAsync(
        int? bankAccountId = null,
        int? year = null);

    Task<Result<StatementWorkspaceResponseDto>> GetStatementSnapshotAsync(int statementId);

    Task<Result<(string FileName, byte[] Content)>> ExportStatementCsvAsync(int statementId);

    Task<IReadOnlyList<BankReferenceMatchHintDto>> FindStagedDebitHintsByBankReferenceAsync(
        string? bankReference,
        decimal amountKes,
        int? bankAccountId = null);

    Task<Result<BankStatementLineDto>> PostInternalTransferAsync(
        int lineId,
        InternalTransferRequestDto request,
        string actorUserName);

    Task<Result<IReadOnlyList<BankStatementLineDto>>> PairSelfReversingLinesAsync(
        PairSelfReversingRequestDto request,
        string actorUserName);

    Task<Result<BankStatementLineDto>> CreateEntryFromBankLineAsync(
        int lineId,
        CreateFromBankLineRequestDto request,
        string actorUserName);

    Task<Result<BankStatementLineDto>> PostSplitLoanRepaymentAsync(
        int lineId,
        SplitLoanRepaymentFromBankDto request,
        string actorUserName);

    Task<Result<ApplyStatementSurplusResultDto>> ApplySurplusAsync(
        int lineId,
        ApplyStatementSurplusRequestDto request,
        string actorUserName);

    Task<Result<ClearCarryForwardOpenPeriodResultDto>> ClearCarryForwardOpenPeriodAsync(
        int lineId,
        ClearCarryForwardOpenPeriodRequestDto request,
        string actorUserName);
}
