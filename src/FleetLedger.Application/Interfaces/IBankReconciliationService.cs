using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FleetLedger.Application.DTOs;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;

namespace FleetLedger.Application.Interfaces;

public interface IBankReconciliationService
{
    Task<BankImportBatchSummaryDto> ImportStatementAsync(
        Stream stream,
        string fileName,
        string bankProfileKey,
        string importedBy,
        CancellationToken cancellationToken = default);

    Task<IncomingPaymentResultDto> ProcessIncomingBankPaymentAsync(
        IncomingBankPaymentRequest request,
        CancellationToken cancellationToken = default);

    Task<WebhookReversalResultDto> ProcessWebhookReversalAsync(
        WebhookReversalRequestDto request,
        CancellationToken cancellationToken = default);



    Task<IReadOnlyList<ReconciliationQueueItemDto>> GetQueueItemsAsync(
        BankTransactionStatus? status = null,
        string? searchTerm = null,
        DateTime? startDate = null,
        DateTime? endDate = null,
        CancellationToken cancellationToken = default);

    Task<ReconciliationSummaryDto> GetSummaryAsync(CancellationToken cancellationToken = default);

    Task<Payment> ConfirmTransactionAsync(int bankTransactionId, CancellationToken cancellationToken = default);

    Task<int> BatchConfirmMatchedAsync(IEnumerable<int> bankTransactionIds, CancellationToken cancellationToken = default);

    Task ApplyManualCorrectionAsync(ManualCorrectionDto dto, CancellationToken cancellationToken = default);

    Task<RouteBankDepositResultDto> RouteDepositAsync(RouteBankDepositDto dto, CancellationToken cancellationToken = default);

    Task IgnoreTransactionAsync(int bankTransactionId, string reason, CancellationToken cancellationToken = default);

    Task RestoreIgnoredTransactionAsync(int bankTransactionId, CancellationToken cancellationToken = default);

    Task<Payment> RecordManualDepositAsync(ManualDepositDto dto, CancellationToken cancellationToken = default);

    Task<int> RecordManualReceiptAsync(ManualCashMpesaReceiptDto dto, CancellationToken cancellationToken = default);

    Task RecordReversalAsync(int originalTxId, decimal amount, string reason, CancellationToken cancellationToken = default);

    string ComputeFingerprint(string bankName, System.DateTime date, System.TimeSpan time, decimal amount, string normalizedDepositor, string? accountNumber);

    Task<StatementUploadPreviewDto> PreviewStatementUploadAsync(
        Stream stream,
        string fileName,
        string sourceChannel,
        string bankName,
        CancellationToken cancellationToken = default);

    Task<StatementUploadCommitResultDto> CommitStatementUploadAsync(
        Stream stream,
        string fileName,
        string sourceChannel,
        string bankName,
        string importedBy,
        CancellationToken cancellationToken = default);
}
