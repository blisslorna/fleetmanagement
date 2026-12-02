using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Data;

namespace FleetLedger.Infrastructure.BankIntegration;

public class CsvBankTransactionSource(FleetLedgerDbContext dbContext, IAuditService auditService) : IBankTransactionSource
{
    private readonly FleetLedgerDbContext _dbContext = dbContext;
    private readonly IAuditService _auditService = auditService;

    public string SourceName => "CSV Statement Import";
    private static readonly string[] Errors = ["CSV file contains no data rows."];

    public async Task<BankImportBatchResultDto> ImportTransactionsAsync(
        Stream stream,
        string fileName,
        string bankName,
        string importedBy = "Owner")
    {
        using var reader = new StreamReader(stream);
        var lines = new List<string>();
        while (!reader.EndOfStream)
        {
            var line = await reader.ReadLineAsync();
            if (!string.IsNullOrWhiteSpace(line))
                lines.Add(line);
        }

        if (lines.Count <= 1)
        {
            return new BankImportBatchResultDto(
                0, "BATCH-EMPTY", bankName, 0, 0, 0, 0,
                ImportBatchStatus.Failed,
                [],
                Errors);
        }

        string batchRef = $"BATCH-{DateTime.UtcNow:yyyyMMddHHmmss}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";
        var batch = new BankImportBatch
        {
            BatchReference = batchRef,
            SourceType = ImportSourceType.Csv,
            BankName = bankName,
            FileName = fileName,
            ImportDate = DateTime.UtcNow,
            ImportedBy = importedBy,
            Status = ImportBatchStatus.Processing
        };

        _dbContext.BankImportBatches.Add(batch);
        await _dbContext.SaveChangesAsync();

        var headerTokens = lines[0].Split(',').Select(h => h.Trim().ToLowerInvariant()).ToArray();
        // Map header indices
        int dateIdx = Array.FindIndex(headerTokens, h => h.Contains("date"));
        int timeIdx = Array.FindIndex(headerTokens, h => h.Contains("time"));
        int refIdx = Array.FindIndex(headerTokens, h => h.Contains("ref") || h.Contains("code") || h.Contains("receipt") || h.Contains("trans id"));
        int amountIdx = Array.FindIndex(headerTokens, h => h.Contains("amount") || h.Contains("paid") || h.Contains("credit"));
        int depositorIdx = Array.FindIndex(headerTokens, h => h.Contains("depositor") || h.Contains("payer") || h.Contains("name") || h.Contains("sender") || h.Contains("details"));

        // Fallbacks if not found by name
        if (dateIdx < 0) dateIdx = 0;
        if (refIdx < 0) refIdx = 1;
        if (depositorIdx < 0) depositorIdx = 2;
        if (amountIdx < 0) amountIdx = 3;

        int totalRecords = lines.Count - 1;
        int successfulCount = 0;
        int duplicateCount = 0;
        int failedCount = 0;
        var duplicateRefs = new List<string>();
        var errors = new List<string>();

        // Preload existing external references to detect duplicates accurately
        var existingRefs = new HashSet<string>(
            await _dbContext.BankTransactions.Select(bt => bt.ExternalTransactionReference).ToListAsync(),
            StringComparer.OrdinalIgnoreCase);

        var transactionsToAdd = new List<BankTransaction>();

        for (int i = 1; i < lines.Count; i++)
        {
            var row = lines[i].Split(',');
            if (row.Length <= Math.Max(refIdx, Math.Max(amountIdx, depositorIdx)))
            {
                failedCount++;
                errors.Add($"Line {i + 1}: Incomplete column count.");
                continue;
            }

            string extRef = row[refIdx].Trim().Trim('"');
            if (string.IsNullOrWhiteSpace(extRef))
            {
                failedCount++;
                errors.Add($"Line {i + 1}: Missing transaction reference.");
                continue;
            }

            // DUPLICATE DETECTION INVARIANT:
            // Pristine handling: Do NOT insert duplicate transactions.
            // Catch existing reference and record in batch summary.
            if (existingRefs.Contains(extRef) || transactionsToAdd.Any(t => t.ExternalTransactionReference.Equals(extRef, StringComparison.OrdinalIgnoreCase)))
            {
                duplicateCount++;
                duplicateRefs.Add(extRef);
                continue;
            }

            if (!decimal.TryParse(row[amountIdx].Trim().Trim('"').Replace(",", ""), NumberStyles.Any, CultureInfo.InvariantCulture, out decimal amount) || amount <= 0)
            {
                failedCount++;
                errors.Add($"Line {i + 1} (Ref: {extRef}): Invalid amount '{row[amountIdx]}'.");
                continue;
            }

            DateTime txDate = DateTime.UtcNow.Date;
            if (dateIdx >= 0 && DateTime.TryParse(row[dateIdx].Trim().Trim('"'), CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedDate))
            {
                txDate = parsedDate.Date;
            }

            TimeSpan txTime = DateTime.UtcNow.TimeOfDay;
            if (timeIdx >= 0 && timeIdx < row.Length && TimeSpan.TryParse(row[timeIdx].Trim().Trim('"'), out var parsedTime))
            {
                txTime = parsedTime;
            }

            string depositor = row[depositorIdx].Trim().Trim('"');

            var tx = new BankTransaction
            {
                BatchId = batch.Id,
                ExternalTransactionReference = extRef,
                TransactionDate = txDate,
                TransactionTime = txTime,
                Amount = amount,
                Currency = "KES",
                DepositorName = depositor,
                BankName = bankName,
                RawMessage = lines[i],
                Status = BankTransactionStatus.Unmatched
            };

            transactionsToAdd.Add(tx);
            existingRefs.Add(extRef);
            successfulCount++;
        }

        if (transactionsToAdd.Count > 0)
        {
            _dbContext.BankTransactions.AddRange(transactionsToAdd);
        }

        batch.TotalRecords = totalRecords;
        batch.SuccessfulCount = successfulCount;
        batch.DuplicateCount = duplicateCount;
        batch.FailedCount = failedCount;
        batch.Status = failedCount == 0 ? ImportBatchStatus.Completed : ImportBatchStatus.PartialFailed;
        batch.ErrorSummary = errors.Count > 0 ? string.Join("\n", errors.Take(20)) : null;

        await _dbContext.SaveChangesAsync();

        await _auditService.LogAsync(
            action: "BankStatementImported",
            entity: "BankImportBatch",
            entityId: batch.Id.ToString(),
            oldValue: null,
            newValue: $"Imported: {successfulCount}, Duplicates: {duplicateCount}, Failed: {failedCount}",
            description: $"Imported bank file '{fileName}' for {bankName}. Batch: {batchRef}");

        return new BankImportBatchResultDto(
            batch.Id,
            batchRef,
            bankName,
            totalRecords,
            successfulCount,
            duplicateCount,
            failedCount,
            batch.Status,
            duplicateRefs,
            errors
        );
    }
}
