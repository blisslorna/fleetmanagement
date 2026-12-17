using System;
using System.Threading.Tasks;
using FleetLedger.Application.DTOs;
using FleetLedger.Domain.Common;

namespace FleetLedger.Application.Interfaces;

public interface ILedgerReversalService
{
    Task<Result<LedgerReversePreviewDto>> PreviewLedgerReversalAsync(
        int entryId,
        string? entryType,
        DateOnly? effectiveDate = null);

    Task<Result<LedgerReverseResultDto>> ReverseLedgerEntryAsync(
        int entryId,
        LedgerReverseRequestDto request,
        string actorUserName);
}
