using System.Collections.Generic;
using System.Threading.Tasks;
using FleetLedger.Application.Common;
using FleetLedger.Application.DTOs;
using FleetLedger.Domain.Common;

namespace FleetLedger.Application.Interfaces;

public interface IFleetLookupService
{
    Task<List<FleetLookupItemDto>> GetLookupsByCategoryAsync(string category, bool activeOnly = true);
    Task<FleetLookupsGroupDto> GetAllLookupsGroupedAsync(bool activeOnly = true);
    Task<Result<FleetLookupItemDto>> CreateLookupItemAsync(CreateFleetLookupItemDto dto, string requestedBy);
    Task<Result<FleetLookupItemDto>> UpdateLookupItemAsync(UpdateFleetLookupItemDto dto, string requestedBy);
    Task<Result<bool>> ToggleLookupStatusAsync(int id, string requestedBy);
    Task<Result<bool>> DeleteLookupItemAsync(int id, string requestedBy);
}
