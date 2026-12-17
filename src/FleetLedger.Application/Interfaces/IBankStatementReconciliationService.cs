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

    Task<Result<MonthlyReconciliationSummaryDto>> ConfirmMonthlyReconciliationAsync(
        ConfirmMonthlyReconciliationRequestDto request,
        string actorUserId,
        string actorUserName);
}
