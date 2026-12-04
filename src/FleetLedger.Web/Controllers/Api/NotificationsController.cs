using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using FleetLedger.Application.Interfaces;
using FleetLedger.Web.Security;

namespace FleetLedger.Web.Controllers.Api;

[ApiController]
[Authorize]
[RequirePermission("dashboard.view")]
[Route("api/[controller]")]
public class NotificationsController(INotificationService notificationService) : ControllerBase
{
    private readonly INotificationService _notificationService = notificationService;

    [HttpGet]
    public async Task<IActionResult> GetNotifications([FromQuery] bool unreadOnly = false)
    {
        var list = await _notificationService.GetNotificationsAsync(unreadOnly);
        return Ok(list);
    }

    [HttpGet("count")]
    public async Task<IActionResult> GetCount()
    {
        var summary = await _notificationService.GetSummaryAsync();
        return Ok(new { unreadCount = summary.TotalUnreadCount });
    }

    [HttpPost("mark-all-read")]
    public async Task<IActionResult> MarkAllRead()
    {
        await _notificationService.MarkAllAsReadAsync();
        return Ok(new { success = true });
    }
}
