using FleetLedger.Application.DTOs;

namespace FleetLedger.Application.Common;

public interface ISessionService
{
    OwnerDto? CurrentOwner { get; }
    bool IsAuthenticated { get; }
    void SetSession(OwnerDto owner);
    void ClearSession();
}
