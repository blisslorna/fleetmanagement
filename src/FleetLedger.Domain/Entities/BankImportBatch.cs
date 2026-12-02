using System;
using System.Collections.Generic;
using FleetLedger.Domain.Common;
using FleetLedger.Domain.Enums;

namespace FleetLedger.Domain.Entities;

public class BankImportBatch : BaseEntity
{
    public string BatchReference { get; set; } = string.Empty;
    public ImportSourceType SourceType { get; set; } = ImportSourceType.Csv;
    public string BankName { get; set; } = string.Empty;
    public DateTime ImportDate { get; set; } = DateTime.UtcNow;
    public string? FileName { get; set; }
    public int TotalRecords { get; set; }
    public int SuccessfulCount { get; set; }
    public int DuplicateCount { get; set; }
    public int FailedCount { get; set; }
    public string ImportedBy { get; set; } = "Owner";
    public ImportBatchStatus Status { get; set; } = ImportBatchStatus.Completed;
    public string? ErrorSummary { get; set; }

    public ICollection<BankTransaction> Transactions { get; set; } = [];
}
