using FleetLedger.Application.Common;
using FleetLedger.Application.DTOs;

namespace FleetLedger.Infrastructure.Services;

public class SessionService : ISessionService
{
    public OwnerDto? CurrentOwner { get; private set; }
    public bool IsAuthenticated => CurrentOwner != null;

    public void SetSession(OwnerDto owner)
    {
        CurrentOwner = owner;
    }

    public void ClearSession()
    {
        CurrentOwner = null;
    }
}
