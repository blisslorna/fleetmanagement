namespace FleetLedger.Application.Interfaces;

/// <summary>Abstraction for real-time SignalR push notifications.</summary>
public interface IFleetPushService
{
    Task PushDashboardUpdateAsync();
    Task PushRemittanceUpdateAsync();
    Task PushBankReconUpdateAsync();
    Task PushMaintenanceUpdateAsync();
    Task PushExpenseUpdateAsync();
    Task PushNotificationBadgeAsync(int count);
    Task PushNotificationItemAsync(string title, string message, string severity);
}
