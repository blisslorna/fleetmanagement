using System.Collections.Generic;
using System.Threading.Tasks;
using FleetLedger.Application.DTOs;
using FleetLedger.Domain.Common;

namespace FleetLedger.Application.Interfaces;

public interface IPaymentResolutionService
{
    Task<PaymentResolutionResultDto> ResolvePaymentAsync(PaymentResolutionRequestDto request);
    Task<Result<PaymentResolutionResultDto>> ApplyManualOverrideAsync(ManualOverrideResolutionDto overrideDto);
    Task<IReadOnlyList<ResolutionCandidateDriverDto>> FindCandidateDriversAsync(string depositorName);
}
