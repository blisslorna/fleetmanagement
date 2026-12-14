using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace FleetLedger.Web.Hubs;

[Authorize]
public class FleetHub : Hub
{
    public override async Task OnConnectedAsync()
    {
        await Groups.AddToGroupAsync(Context.ConnectionId, "AllUsers");
        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, "AllUsers");
        await base.OnDisconnectedAsync(exception);
    }

    /// <summary>Called by clients to subscribe to a specific data group for targeted push.</summary>
    public async Task Subscribe(string groupName)
    {
        var allowed = new[] { "Dashboard", "Remittances", "BankRecon", "Maintenance", "Expenses", "Notifications" };
        if (allowed.Contains(groupName))
            await Groups.AddToGroupAsync(Context.ConnectionId, groupName);
    }
}
