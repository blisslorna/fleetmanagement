using System.Security.Claims;
using System.Threading.Tasks;
using FleetLedger.Application.DTOs;
using FleetLedger.Domain.Common;

namespace FleetLedger.Application.Interfaces;

public interface IActionCenterService
{
    Task<ActionCenterResponseDto> GetActionCenterAsync(ClaimsPrincipal user, bool includeExtendedHorizon = false);
    Task<Result> DismissNotificationAsync(string id, ClaimsPrincipal user);
    Task<int> DismissAllInfoNotificationsAsync(ClaimsPrincipal user);
}
