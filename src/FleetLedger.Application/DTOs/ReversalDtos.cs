using System;
using System.Collections.Generic;
using FleetLedger.Domain.Enums;

namespace FleetLedger.Application.DTOs;

public record ExecuteReversalRequestDto(
    ReversalEntityType EntityType,
    int EntityId,
    ReversalActionType ActionType,
    decimal? Amount,
    ReversalReasonCategory ReasonCategory,
    string ReasonDescription,
    string IdempotencyKey,
    string InitiatedBy = "Owner",
    string? AuthorizedBy = null,
    DateTime? EffectiveDate = null
);

public record ReversalPreviewRequestDto(
    ReversalEntityType EntityType,
    int EntityId,
    decimal? Amount = null
);

public record ReversalPreviewResponseDto(
    bool CanExecute,
    ReversalEntityType EntityType,
    int EntityId,
    decimal OriginalAmount,
    decimal ProposedReversalAmount,
    decimal RemainingEffectiveAmount,
    IReadOnlyList<string> AffectedVehicleRegistrations,
    IReadOnlyList<DateTime> AffectedRemittanceDates,
    string ImpactSummary,
    IReadOnlyList<string> ValidationErrors
);

public record ReversalResultDto(
    int ReversalRecordId,
    string ReversalReferenceNumber,
    ReversalEntityType EntityType,
    int EntityId,
    ReversalActionType ActionType,
    decimal OriginalAmount,
    decimal ReversedAmount,
    decimal RemainingEffectiveAmount,
    ReversalReasonCategory ReasonCategory,
    string ReasonDescription,
    string IdempotencyKey,
    DateTime ReversalDate,
    string? FinancialImpactSummary
);

public record SupplierRefundRequestDto(
    int ExpenseId,
    decimal RefundAmount,
    ReversalReasonCategory ReasonCategory,
    string ReasonDescription,
    string IdempotencyKey,
    DateTime? RefundDate = null,
    string InitiatedBy = "Owner",
    string? ReferenceNumber = null
);

public record OperationalCancellationRequestDto(
    string RecordType,
    int RecordId,
    string Reason,
    string PerformedBy = "Owner"
);

public record OperationalCancellationResultDto(
    bool Success,
    string RecordType,
    int RecordId,
    string Message
);
