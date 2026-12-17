using System;
using System.Collections.Generic;

namespace FleetLedger.Application.DTOs;

public record LedgerReverseRequestDto(
    string? EntryType,
    string Reason,
    DateOnly? EffectiveDate = null,
    string? IdempotencyKey = null
);

public record LedgerReversePreviewDto(
    string EntryType,
    int EntryId,
    string Reference,
    decimal Amount,
    DateOnly OriginalDate,
    DateOnly EffectivePostingDate,
    bool OriginalPeriodClosed,
    string PostingDateNote,
    IReadOnlyList<string> Warnings
);

public record LedgerReverseResultDto(
    bool Success,
    string EntryType,
    int OriginalEntryId,
    int? ReversalEntryId,
    string ReversalReference,
    DateOnly OriginalDate,
    DateOnly EffectivePostingDate,
    bool PostedInCurrentOpenPeriod,
    decimal ReversedAmount,
    string Summary,
    IReadOnlyList<string> Warnings
);
