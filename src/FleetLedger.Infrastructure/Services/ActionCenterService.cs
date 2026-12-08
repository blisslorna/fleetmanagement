using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using FleetLedger.Application.Common;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Common;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Data;

namespace FleetLedger.Infrastructure.Services;

public class ActionCenterService(
    FleetLedgerDbContext dbContext,
    IDailyRemittanceService remittanceService) : IActionCenterService
{
    private readonly FleetLedgerDbContext _dbContext = dbContext;
    private readonly IDailyRemittanceService _remittanceService = remittanceService;

    public async Task<ActionCenterResponseDto> GetActionCenterAsync(ClaimsPrincipal user, bool includeExtendedHorizon = false)
    {
        string? role = user?.FindFirst(ClaimTypes.Role)?.Value;
        var todayEat = DateOnly.FromDateTime(BusinessTime.GetCurrentBusinessDateEat());
        var todayDt = todayEat.ToDateTime(TimeOnly.MinValue);

        var items = new List<ActionCenterItemDto>();

        // 1. Holiday Target Decisions (Shifts.Holiday.View or Shifts.Holiday.ApproveDecision)
        if (RolePermissions.CanViewHoliday(role) || RolePermissions.CanApproveHolidayDecision(role))
        {
            bool canApprove = RolePermissions.CanApproveHolidayDecision(role);
            var holidays = await _remittanceService.GetPendingHolidayDecisionsAsync(
                includeDecided: false,
                withinLeadWindowOnly: !includeExtendedHorizon);

            foreach (var h in holidays)
            {
                bool isUrgent = h.HolidayDate <= todayEat;
                string timingLabel = h.DaysUntilHoliday == 0
                    ? "Today"
                    : (h.DaysUntilHoliday == 1
                        ? "Tomorrow"
                        : (h.DaysUntilHoliday > 1
                            ? $"In {h.DaysUntilHoliday} days"
                            : $"Overdue {Math.Abs(h.DaysUntilHoliday)}d"));

                items.Add(new ActionCenterItemDto
                {
                    Id = $"holiday-{h.PublicHolidayId}-{h.HolidayDate:yyyyMMdd}",
                    Category = ActionCenterCategory.HolidayTargets,
                    Urgency = isUrgent ? ActionCenterUrgency.UrgentToday : ActionCenterUrgency.Upcoming,
                    Title = $"{h.HolidayName} · Target Decision",
                    Subtitle = $"{h.HolidayDate:yyyy-MM-dd} · {h.TotalRemittancesCount} vehicle(s) · Standard target KES {h.TotalStandardExpectedTarget:N0}",
                    TimingLabel = timingLabel,
                    ActionType = ActionCenterActionType.OpenModal,
                    ActionLabel = canApprove ? "Decide Targets" : "View Details",
                    ActionTarget = $"HolidayDecisionModal:{h.PublicHolidayId}:{h.HolidayDate:yyyy-MM-dd}",
                    IsPersistent = true,
                    SortOrder = (isUrgent ? 10 : 100) + Math.Max(0, h.DaysUntilHoliday)
                });
            }
        }

        // 2. Accounting & Reconciliations (financial.reconcile, accounting.view, or accounting.manage)
        bool canAccessAccounting = RolePermissions.HasPermission(role, "financial.reconcile")
            || RolePermissions.HasPermission(role, "accounting.view")
            || RolePermissions.HasPermission(role, "accounting.manage");

        if (canAccessAccounting)
        {
            bool canReconcile = RolePermissions.HasPermission(role, "financial.reconcile");
            var pendingRecons = await _dbContext.BankTransactions
                .AsNoTracking()
                .Where(t => t.Status == BankTransactionStatus.Unmatched
                         || t.Status == BankTransactionStatus.NeedsReview
                         || t.Status == BankTransactionStatus.MatchedPendingConfirmation)
                .OrderByDescending(t => t.TransactionDate)
                .Take(15)
                .ToListAsync();

            foreach (var tx in pendingRecons)
            {
                string depositor = !string.IsNullOrWhiteSpace(tx.DepositorName)
                    ? tx.DepositorName
                    : tx.ExternalTransactionReference;
                string channel = string.IsNullOrWhiteSpace(tx.SourceChannel) ? "Inflow" : tx.SourceChannel;
                string bankLabel = string.IsNullOrWhiteSpace(tx.BankName) ? channel : tx.BankName;
                string statusText = tx.Status == BankTransactionStatus.MatchedPendingConfirmation
                    ? "Pending confirmation"
                    : "Awaiting match";
                int ageDays = (todayDt - tx.TransactionDate.Date).Days;

                items.Add(new ActionCenterItemDto
                {
                    Id = $"recon-{tx.Id}",
                    Category = ActionCenterCategory.Accounting,
                    Urgency = tx.TransactionDate.Date <= todayDt ? ActionCenterUrgency.UrgentToday : ActionCenterUrgency.Upcoming,
                    Title = $"Unallocated {channel}: {depositor}",
                    Subtitle = $"KES {tx.Amount:N0} via {bankLabel} · {statusText}",
                    TimingLabel = ageDays <= 0 ? "Today" : $"Age {ageDays}d",
                    ActionType = ActionCenterActionType.NavigateUrl,
                    ActionLabel = canReconcile ? "Allocate" : "Review",
                    ActionTarget = $"/bank-recon?highlight={tx.Id}",
                    IsPersistent = true,
                    SortOrder = 200 + Math.Max(0, 30 - ageDays)
                });
            }

            if (RolePermissions.HasPermission(role, "accounting.view") || RolePermissions.HasPermission(role, "accounting.manage"))
            {
                var openPriorPeriods = await _dbContext.AccountingPeriods
                    .AsNoTracking()
                    .Where(p => p.Status == AccountingPeriodStatus.Open && !p.IsAdjustmentPeriod && p.EndDate.Date < todayDt)
                    .OrderBy(p => p.StartDate)
                    .Take(5)
                    .ToListAsync();

                foreach (var p in openPriorPeriods)
                {
                    int overdueDays = (todayDt - p.EndDate.Date).Days;
                    items.Add(new ActionCenterItemDto
                    {
                        Id = $"close-{p.PeriodCode}",
                        Category = ActionCenterCategory.Accounting,
                        Urgency = ActionCenterUrgency.UrgentToday,
                        Title = $"Month-End Close: {p.Name}",
                        Subtitle = $"Accounting period {p.PeriodCode} ended {p.EndDate:yyyy-MM-dd} and remains Open",
                        TimingLabel = overdueDays > 0 ? $"Overdue {overdueDays}d" : "Due",
                        ActionType = ActionCenterActionType.NavigateUrl,
                        ActionLabel = "Open Checklist",
                        ActionTarget = $"/accounting-periods?periodId={p.Id}",
                        IsPersistent = true,
                        SortOrder = 180
                    });
                }
            }
        }

        // 3. Fleet & Driver Operations (fleet.view, fleet.manage, drivers.view, or drivers.manage)
        bool canAccessFleet = RolePermissions.HasPermission(role, "fleet.view")
            || RolePermissions.HasPermission(role, "fleet.manage")
            || RolePermissions.HasPermission(role, "fleet.shifts");
        bool canAccessDrivers = RolePermissions.HasPermission(role, "drivers.view")
            || RolePermissions.HasPermission(role, "drivers.manage");

        if (canAccessFleet)
        {
            var activeVehicles = await _dbContext.Vehicles
                .AsNoTracking()
                .Where(v => v.Status == VehicleStatus.Active)
                .OrderBy(v => v.RegistrationNumber)
                .ToListAsync();

            if (activeVehicles.Count > 0)
            {
                var vehicleIds = activeVehicles.Select(v => v.Id).ToList();
                var latestMileageByVeh = await _dbContext.VehicleMileageLogs
                    .AsNoTracking()
                    .Where(m => vehicleIds.Contains(m.VehicleId))
                    .GroupBy(m => m.VehicleId)
                    .Select(g => new { VehicleId = g.Key, LatestEnd = g.Max(x => x.WeekEndDate) })
                    .ToDictionaryAsync(x => x.VehicleId, x => x.LatestEnd);

                var cutoffWeekEnd = todayEat.AddDays(-7);
                bool canLogMileage = RolePermissions.HasPermission(role, "fleet.manage")
                    || RolePermissions.HasPermission(role, "fleet.shifts");

                foreach (var v in activeVehicles)
                {
                    bool hasRecentLog = latestMileageByVeh.TryGetValue(v.Id, out var lastEnd) && lastEnd >= cutoffWeekEnd;
                    if (hasRecentLog) continue;

                    bool neverLoggedButNew = !latestMileageByVeh.ContainsKey(v.Id)
                        && DateOnly.FromDateTime(v.CreatedAt.Date) > cutoffWeekEnd;
                    if (neverLoggedButNew) continue;

                    int overdueDays = latestMileageByVeh.ContainsKey(v.Id)
                        ? Math.Max(0, cutoffWeekEnd.DayNumber - lastEnd.DayNumber)
                        : Math.Max(0, cutoffWeekEnd.DayNumber - DateOnly.FromDateTime(v.CreatedAt.Date).DayNumber);

                    items.Add(new ActionCenterItemDto
                    {
                        Id = $"mileage-veh-{v.Id}",
                        Category = ActionCenterCategory.FleetOps,
                        Urgency = ActionCenterUrgency.UrgentToday,
                        Title = $"Missing Weekly Mileage: {v.RegistrationNumber}",
                        Subtitle = latestMileageByVeh.ContainsKey(v.Id)
                            ? $"Last logged week ended {lastEnd:yyyy-MM-dd} · Odometer {v.CurrentOdometerKm:N0} km"
                            : $"No weekly odometer entry logged yet ({v.Make} {v.Model})",
                        TimingLabel = overdueDays > 0 ? $"Overdue {overdueDays}d" : "Due Today",
                        ActionType = canLogMileage ? ActionCenterActionType.OpenModal : ActionCenterActionType.NavigateUrl,
                        ActionLabel = "Log Mileage",
                        ActionTarget = canLogMileage
                            ? $"VehicleMileageModal:{v.Id}:{v.RegistrationNumber}:{v.CurrentOdometerKm}"
                            : $"/vehicles?highlight={v.Id}",
                        IsPersistent = true,
                        SortOrder = 250
                    });
                }
            }
        }

        if (canAccessDrivers)
        {
            var openIncidents = await _dbContext.DriverIncidents
                .AsNoTracking()
                .Include(i => i.Driver)
                .Where(i => !i.IsResolved)
                .OrderByDescending(i => i.Severity)
                .ThenByDescending(i => i.IncidentDate)
                .Take(10)
                .ToListAsync();

            foreach (var inc in openIncidents)
            {
                bool severe = inc.Severity is DriverIncidentSeverity.Severe or DriverIncidentSeverity.Critical;
                int ageDays = Math.Max(0, todayEat.DayNumber - inc.IncidentDate.DayNumber);
                string descPreview = string.IsNullOrWhiteSpace(inc.Description)
                    ? inc.Category.ToString()
                    : (inc.Description.Length > 55 ? inc.Description[..52] + "..." : inc.Description);

                items.Add(new ActionCenterItemDto
                {
                    Id = $"incident-{inc.Id}",
                    Category = ActionCenterCategory.FleetOps,
                    Urgency = severe ? ActionCenterUrgency.UrgentToday : ActionCenterUrgency.Upcoming,
                    Title = $"Driver Incident ({inc.Severity}): {inc.Driver?.FullName ?? $"Driver #{inc.DriverId}"}",
                    Subtitle = $"{inc.IncidentDate:yyyy-MM-dd} · {inc.Category} · {descPreview}",
                    TimingLabel = ageDays == 0 ? "Today" : $"{ageDays}d ago",
                    ActionType = ActionCenterActionType.NavigateUrl,
                    ActionLabel = "Review Driver",
                    ActionTarget = $"/drivers?driverId={inc.DriverId}",
                    IsPersistent = true,
                    SortOrder = severe ? 240 : 300
                });
            }
        }

        // 4. Non-persistent informational notices
        if (RolePermissions.HasPermission(role, "dashboard.view"))
        {
            var infoNotices = await _dbContext.Notifications
                .AsNoTracking()
                .Where(n => !n.IsRead && n.NotificationType != NotificationType.PublicHolidayDecision)
                .OrderByDescending(n => n.CreatedAt)
                .Take(10)
                .ToListAsync();

            foreach (var n in infoNotices)
            {
                items.Add(new ActionCenterItemDto
                {
                    Id = $"notif-{n.Id}",
                    Category = ActionCenterCategory.System,
                    Urgency = ActionCenterUrgency.Info,
                    Title = n.Title,
                    Subtitle = n.Message,
                    TimingLabel = n.DueDate.HasValue ? n.DueDate.Value.ToString("yyyy-MM-dd") : n.CreatedAt.ToString("MMM dd"),
                    ActionType = ActionCenterActionType.NavigateUrl,
                    ActionLabel = "View Alerts",
                    ActionTarget = "/notifications",
                    IsPersistent = false,
                    SortOrder = 500
                });
            }
        }

        var ordered = items
            .OrderBy(i => i.Urgency)
            .ThenBy(i => i.SortOrder)
            .ThenBy(i => i.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            [nameof(ActionCenterCategory.HolidayTargets)] = ordered.Count(i => i.Category == ActionCenterCategory.HolidayTargets),
            [nameof(ActionCenterCategory.Accounting)] = ordered.Count(i => i.Category == ActionCenterCategory.Accounting),
            [nameof(ActionCenterCategory.FleetOps)] = ordered.Count(i => i.Category == ActionCenterCategory.FleetOps),
            [nameof(ActionCenterCategory.System)] = ordered.Count(i => i.Category == ActionCenterCategory.System)
        };

        return new ActionCenterResponseDto
        {
            TotalActionableCount = ordered.Count,
            UrgentTodayCount = ordered.Count(i => i.Urgency == ActionCenterUrgency.UrgentToday),
            CountsByCategory = counts,
            Items = ordered
        };
    }

    public async Task<Result> DismissNotificationAsync(string id, ClaimsPrincipal user)
    {
        if (string.IsNullOrWhiteSpace(id))
            return Result.Failure("Notification identifier is required.");

        if (!id.StartsWith("notif-", StringComparison.OrdinalIgnoreCase)
            || !int.TryParse(id["notif-".Length..], out int notifId))
        {
            return Result.Failure("Persistent operational blockers cannot be dismissed directly until resolved.");
        }

        var notif = await _dbContext.Notifications.FirstOrDefaultAsync(n => n.Id == notifId);
        if (notif == null)
            return Result.Failure("Notification not found.");

        if (notif.NotificationType == NotificationType.PublicHolidayDecision)
            return Result.Failure("Persistent holiday decision alerts cannot be dismissed directly.");

        if (!notif.IsRead)
        {
            notif.IsRead = true;
            notif.UpdatedAt = DateTime.UtcNow;
            await _dbContext.SaveChangesAsync();
        }

        return Result.Success();
    }

    public async Task<int> DismissAllInfoNotificationsAsync(ClaimsPrincipal user)
    {
        var unreadInfo = await _dbContext.Notifications
            .Where(n => !n.IsRead && n.NotificationType != NotificationType.PublicHolidayDecision)
            .ToListAsync();

        if (unreadInfo.Count == 0) return 0;

        foreach (var n in unreadInfo)
        {
            n.IsRead = true;
            n.UpdatedAt = DateTime.UtcNow;
        }
        await _dbContext.SaveChangesAsync();
        return unreadInfo.Count;
    }
}
