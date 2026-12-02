using System;
using System.Collections.Generic;
using FleetLedger.Domain.Common;
using FleetLedger.Domain.Enums;

namespace FleetLedger.Domain.Entities;

public class ChartOfAccount : BaseEntity
{
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public AccountCategory Category { get; set; }
    public string SubCategory { get; set; } = string.Empty;
    public NormalBalance NormalBalance { get; set; }
    public bool IsSystemAccount { get; set; }
    public bool IsActive { get; set; } = true;
    public string? Description { get; set; }

    public ICollection<JournalEntryLine> JournalLines { get; set; } = [];
}

public class AccountingPeriod : BaseEntity
{
    public string PeriodCode { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public DateTime StartDate { get; set; }
    public DateTime EndDate { get; set; }
    public AccountingPeriodStatus Status { get; set; } = AccountingPeriodStatus.Open;
    public bool IsAdjustmentPeriod { get; set; }
    public DateTime? ClosedAt { get; set; }
    public string? ClosedBy { get; set; }
    public DateTime? ReopenedAt { get; set; }
    public string? ReopenedBy { get; set; }
    public string? Notes { get; set; }

    public ICollection<JournalEntry> JournalEntries { get; set; } = [];
}

public class JournalEntry : BaseEntity
{
    public string JournalReference { get; set; } = string.Empty;
    public DateTime AccountingDate { get; set; }
    public string Description { get; set; } = string.Empty;
    public AccountingSourceType SourceType { get; set; }
    public string SourceRecordId { get; set; } = string.Empty;
    public string? IdempotencyKey { get; set; }
    public JournalEntryStatus Status { get; set; } = JournalEntryStatus.Draft;

    public int? AccountingPeriodId { get; set; }
    public AccountingPeriod? AccountingPeriod { get; set; }

    public int? ReversedJournalEntryId { get; set; }
    public JournalEntry? ReversedJournalEntry { get; set; }
    public string? ReversalReason { get; set; }

    public string CreatedBy { get; set; } = "System";
    public string? PostedBy { get; set; }
    public DateTime? PostedAt { get; set; }
    public int Version { get; set; } = 1;

    public ICollection<JournalEntryLine> Lines { get; set; } = [];
}

public class JournalEntryLine : BaseEntity
{
    public int JournalEntryId { get; set; }
    public JournalEntry JournalEntry { get; set; } = null!;

    public int LineNumber { get; set; }

    public int AccountId { get; set; }
    public ChartOfAccount Account { get; set; } = null!;

    public decimal DebitAmount { get; set; }
    public decimal CreditAmount { get; set; }
    public string? Description { get; set; }

    public int? VehicleId { get; set; }
    public Vehicle? Vehicle { get; set; }

    public int? DriverId { get; set; }
    public Driver? Driver { get; set; }
}
