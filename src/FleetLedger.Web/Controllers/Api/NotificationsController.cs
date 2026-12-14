using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using FleetLedger.Application.Common;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Web.Security;

namespace FleetLedger.Web.Controllers.Api;

[ApiController]
[Authorize]
[RequirePermission("dashboard.view", "Shifts.Holiday.View", "Shifts.Holiday.ApproveDecision")]
[Route("api/[controller]")]
public class NotificationsController(
    INotificationService notificationService,
    FleetLedgerDbContext dbContext,
    IActionCenterService? actionCenterService = null,
    IFleetPushService? pushService = null) : ControllerBase
{
    private readonly INotificationService _notificationService = notificationService;
    private readonly FleetLedgerDbContext _dbContext = dbContext;
    private readonly IActionCenterService? _actionCenterService = actionCenterService;
    private readonly IFleetPushService? _pushService = pushService;

    private async Task NotifyBadgeChangedAsync()
    {
        if (_pushService == null) return;
        try
        {
            var summary = await _notificationService.GetSummaryAsync();
            await _pushService.PushNotificationBadgeAsync(summary.TotalUnreadCount);
        }
        catch { /* Best-effort realtime push */ }
    }

    [HttpGet("action-center")]
    public async Task<IActionResult> GetActionCenter([FromQuery] bool includeExtendedHorizon = false)
    {
        if (_actionCenterService == null)
            return Ok(new ActionCenterResponseDto());

        var result = await _actionCenterService.GetActionCenterAsync(User, includeExtendedHorizon);
        return Ok(result);
    }

    [HttpPost("{id}/dismiss")]
    public async Task<IActionResult> DismissNotification(string id)
    {
        if (_actionCenterService == null)
            return BadRequest(new { success = false, message = "Action center service unavailable." });

        var res = await _actionCenterService.DismissNotificationAsync(id, User);
        if (!res.IsSuccess)
            return BadRequest(new { success = false, message = res.ErrorMessage });

        await NotifyBadgeChangedAsync();
        return Ok(new { success = true });
    }

    [HttpPost("dismiss-info")]
    public async Task<IActionResult> DismissAllInfo()
    {
        if (_actionCenterService == null)
            return Ok(new { dismissed = 0 });

        int count = await _actionCenterService.DismissAllInfoNotificationsAsync(User);
        await NotifyBadgeChangedAsync();
        return Ok(new { success = true, dismissed = count });
    }

    [HttpGet]
    public async Task<IActionResult> GetNotifications([FromQuery] bool unreadOnly = false)
    {
        var list = await _notificationService.GetNotificationsAsync(unreadOnly);
        return Ok(list);
    }

    [HttpGet("owner")]
    public async Task<IActionResult> GetOwnerNotifications([FromQuery] bool pendingOnly = true)
    {
        var q = _dbContext.OwnerNotifications.AsNoTracking();
        if (pendingOnly) q = q.Where(n => n.Status == "Pending");
        var list = await q
            .OrderByDescending(n => n.CreatedAt)
            .Take(50)
            .Select(n => new OwnerNotificationDto(
                n.Id,
                n.NotificationType,
                n.Title,
                n.Message,
                n.Severity,
                n.PublicHolidayId,
                n.HolidayDate,
                n.ActionUrl,
                n.Status,
                n.IsRead,
                n.CreatedAt,
                n.ResolvedAtUtc))
            .ToListAsync();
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
        string? role = User.FindFirst(System.Security.Claims.ClaimTypes.Role)?.Value;
        bool canMarkGlobal = string.Equals(role, RolePermissions.Owner, StringComparison.OrdinalIgnoreCase) ||
                             RolePermissions.HasPermission(role, "admin.settings");

        if (canMarkGlobal)
        {
            await _notificationService.MarkAllAsReadAsync();
            await NotifyBadgeChangedAsync();
            return Ok(new { success = true, scope = "global" });
        }

        // Non-privileged roles only dismiss their personal Action Center info notifications without mutating global alerts
        if (_actionCenterService != null)
        {
            await _actionCenterService.DismissAllInfoNotificationsAsync(User);
            await NotifyBadgeChangedAsync();
        }
        return Ok(new { success = true, scope = "personal" });
    }
}
