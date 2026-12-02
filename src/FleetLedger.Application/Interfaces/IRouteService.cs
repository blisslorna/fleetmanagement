using System.Collections.Generic;
using System.Threading.Tasks;
using FleetLedger.Application.DTOs;
using FleetLedger.Domain.Common;

namespace FleetLedger.Application.Interfaces;

public interface IRouteService
{
    Task<IReadOnlyList<RouteListDto>> GetRoutesAsync(string? searchTerm = null);
    Task<Result<RouteListDto>> CreateRouteAsync(CreateRouteDto dto);
    Task<Result<RouteListDto>> UpdateRouteAsync(UpdateRouteDto dto);
    Task<Result> DeleteRouteAsync(int routeId);
}
