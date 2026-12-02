using System;
using System.Collections.Generic;
using FleetLedger.Domain.Enums;

namespace FleetLedger.Application.DTOs;

public record BankTransactionImportDto(
    string ExternalReference,
    DateTime TransactionDate,
    TimeSpan TransactionTime,
    decimal Amount,
    string DepositorName,
    string? RawMessage,
    string BankName,
    string? AccountNumber,
    BankTransactionType TransactionType = BankTransactionType.Deposit
);

public record BankImportBatchResultDto(
    int BatchId,
    string BatchReference,
    string BankName,
    int TotalRecords,
    int SuccessfulCount,
    int DuplicateCount,
    int FailedCount,
    ImportBatchStatus Status,
    IReadOnlyList<string> DuplicateReferences,
    IReadOnlyList<string> Errors
);
