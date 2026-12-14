using Microsoft.AspNetCore.SignalR;
using FleetLedger.Application.Interfaces;
using FleetLedger.Web.Hubs;

namespace FleetLedger.Web.Services;

/// <summary>
/// Broadcasts real-time updates to connected browser clients via SignalR.
/// Inject via IFleetPushService to trigger pushes from any service or controller.
/// </summary>
public class SignalRFleetPushService : IFleetPushService
{
    private readonly IHubContext<FleetHub> _hub;

    public SignalRFleetPushService(IHubContext<FleetHub> hub) => _hub = hub;

    public Task PushDashboardUpdateAsync()
        => _hub.Clients.Group("Dashboard").SendAsync("dashboardUpdated");

    public Task PushRemittanceUpdateAsync()
        => _hub.Clients.Group("Remittances").SendAsync("remittancesUpdated");

    public Task PushBankReconUpdateAsync()
        => _hub.Clients.Group("BankRecon").SendAsync("bankReconUpdated");

    public Task PushMaintenanceUpdateAsync()
        => _hub.Clients.Group("Maintenance").SendAsync("maintenanceUpdated");

    public Task PushExpenseUpdateAsync()
        => _hub.Clients.Group("Expenses").SendAsync("expensesUpdated");

    public Task PushNotificationBadgeAsync(int count)
        => _hub.Clients.Group("AllUsers").SendAsync("notificationBadge", count);

    public Task PushNotificationItemAsync(string title, string message, string severity)
        => _hub.Clients.Group("AllUsers").SendAsync("notificationItem", new { title, message, severity });
}
