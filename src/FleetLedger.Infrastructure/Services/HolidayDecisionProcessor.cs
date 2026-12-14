using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Data;

namespace FleetLedger.Infrastructure.Services;

public class HolidayDecisionProcessor(
    FleetLedgerDbContext dbContext,
    DailyRemittanceService remittanceService,
    ISettingsService settingsService,
    IAppLogger logger,
    IAuditService? auditService = null)
{
    private readonly FleetLedgerDbContext _dbContext = dbContext;
    private readonly DailyRemittanceService _remittanceService = remittanceService;
    private readonly ISettingsService _settingsService = settingsService;
    private readonly IAuditService _auditService = auditService ?? new AuditService(dbContext);
    private readonly IAppLogger _logger = logger;

    public async Task<(int NotificationsCreated, int FallbacksApplied)> ProcessAsync(
        DateTime? nowUtcOverride = null,
        CancellationToken stoppingToken = default)
    {
        var nowUtc = nowUtcOverride ?? DateTime.UtcNow;
        var nowEat = nowUtc.Kind == DateTimeKind.Utc ? nowUtc.AddHours(3) : nowUtc;
        var todayOnly = DateOnly.FromDateTime(nowEat);

        var settings = await _settingsService.GetAllSettingsAsync();
        int leadDays = Math.Clamp(settings.HolidayLeadNotificationDays, 0, 30);
        int cutoffHour = Math.Clamp(settings.HolidayFallbackCutoffHour, 0, 23);

        var holidays = await _dbContext.PublicHolidays
            .AsNoTracking()
            .ToListAsync(stoppingToken);

        int notifCreated = 0;
        int fallbacksApplied = 0;

        // 1. Scan [todayOnly .. todayOnly + leadDays] and create Pending decisions + OwnerNotifications
        for (int offset = 0; offset <= leadDays; offset++)
        {
            if (stoppingToken.IsCancellationRequested) break;
            var checkDate = todayOnly.AddDays(offset);
            var matched = holidays
                .Where(h => h.Date == checkDate || (h.IsRecurringAnnual && h.Date.Month == checkDate.Month && h.Date.Day == checkDate.Day))
                .ToList();

            foreach (var hol in matched)
            {
                var decision = await _remittanceService.EnsureHolidayOccurrenceDecisionAsync(hol.Id, checkDate);
                if (decision.DecisionStatus != HolidayDecisionStatus.Pending)
                    continue;

                bool created = await EnsureOwnerNotificationAsync(hol, checkDate, todayOnly, cutoffHour, settings.HolidayUnansweredFallbackMode, stoppingToken);
                if (created) notifCreated++;
            }
        }

        // 2. Execute unanswered fallback for any Pending holiday decisions past cutoff
        if (settings.HolidayUnansweredFallbackMode == HolidayUnansweredFallbackMode.AutoExempt)
        {
            var pendingDecisions = await _dbContext.PublicHolidayOccurrenceDecisions
                .Include(d => d.PublicHoliday)
                .Where(d => d.DecisionStatus == HolidayDecisionStatus.Pending)
                .ToListAsync(stoppingToken);

            foreach (var dec in pendingDecisions)
            {
                if (stoppingToken.IsCancellationRequested) break;
                bool pastCutoff = dec.HolidayDate < todayOnly || (dec.HolidayDate == todayOnly && nowEat.Hour >= cutoffHour);
                if (!pastCutoff) continue;

                // Skip decisions whose holiday date lies inside a closed accounting period to avoid infinite 15-min retry loops
                var decDt = dec.HolidayDate.ToDateTime(TimeOnly.MinValue);
                bool inClosedPeriod = await _dbContext.AccountingPeriods
                    .AsNoTracking()
                    .AnyAsync(p => p.Status == AccountingPeriodStatus.Closed
                                && decDt >= p.StartDate.Date
                                && decDt <= p.EndDate.Date, stoppingToken);
                if (inClosedPeriod)
                    continue;

                var applyRes = await _remittanceService.ApplyHolidayDecisionInternalAsync(
                    dec.PublicHolidayId,
                    dec.HolidayDate,
                    new HolidayDecisionRequestDto(
                        DecisionStatus: HolidayDecisionStatus.Exempted,
                        TargetPercentage: 0m,
                        HolidayDate: dec.HolidayDate,
                        Notes: $"Auto-exempted after {cutoffHour:00}:00 EAT cutoff ({settings.HolidayUnansweredFallbackMode})."),
                    userId: "System Worker",
                    fallbackApplied: true);

                if (applyRes.IsSuccess)
                    fallbacksApplied++;
            }
        }
        else
        {
            // HoldPending: execute HoldPending fallback at/after cutoff hour once & keep OwnerNotification active
            var pendingDecisions = await _dbContext.PublicHolidayOccurrenceDecisions
                .Include(d => d.PublicHoliday)
                .Where(d => d.DecisionStatus == HolidayDecisionStatus.Pending && d.HolidayDate <= todayOnly.AddDays(leadDays))
                .ToListAsync(stoppingToken);

            foreach (var dec in pendingDecisions)
            {
                if (dec.PublicHoliday == null) continue;
                bool created = await EnsureOwnerNotificationAsync(dec.PublicHoliday, dec.HolidayDate, todayOnly, cutoffHour, settings.HolidayUnansweredFallbackMode, stoppingToken);
                if (created) notifCreated++;

                bool pastCutoff = dec.HolidayDate < todayOnly || (dec.HolidayDate == todayOnly && nowEat.Hour >= cutoffHour);
                var decDt = dec.HolidayDate.ToDateTime(TimeOnly.MinValue);
                bool inClosedPeriod = await _dbContext.AccountingPeriods
                    .AsNoTracking()
                    .AnyAsync(p => p.Status == AccountingPeriodStatus.Closed
                                && decDt >= p.StartDate.Date
                                && decDt <= p.EndDate.Date, stoppingToken);
                if (inClosedPeriod) continue;

                if (pastCutoff && !dec.FallbackApplied)
                {
                    dec.FallbackApplied = true;
                    dec.Notes ??= $"HoldPending fallback executed after {cutoffHour:00}:00 EAT cutoff.";
                    dec.UpdatedAt = DateTime.UtcNow;
                    await _dbContext.SaveChangesAsync(stoppingToken);

                    var dayRemittances = await _dbContext.DailyRemittances
                        .AsNoTracking()
                        .Where(r => r.RemittanceDate == dec.HolidayDate.ToDateTime(TimeOnly.MinValue))
                        .ToListAsync(stoppingToken);
                    decimal heldTargetTotal = dayRemittances.Sum(r => r.ExpectedAmount);

                    string metaJson = JsonSerializer.Serialize(new
                    {
                        PublicHolidayId = dec.PublicHolidayId,
                        HolidayName = dec.PublicHoliday.Name,
                        HolidayDate = dec.HolidayDate.ToString("yyyy-MM-dd"),
                        dec.PublicHoliday.IsRecurringAnnual,
                        DecisionStatusBefore = HolidayDecisionStatus.Pending.ToString(),
                        DecisionStatusAfter = HolidayDecisionStatus.Pending.ToString(),
                        FallbackMode = HolidayUnansweredFallbackMode.HoldPending.ToString(),
                        AffectedVehiclesCount = dayRemittances.Count,
                        TotalExpectedTargetBefore = heldTargetTotal,
                        TotalExpectedTargetAfter = heldTargetTotal,
                        FallbackApplied = true
                    });

                    await _auditService.LogAsync(
                        action: "HolidayFallbackExecuted",
                        entity: "PublicHoliday",
                        entityId: dec.PublicHolidayId.ToString(),
                        oldValue: "Pending",
                        newValue: $"Pending (HoldPending Fallback @ {cutoffHour:00}:00 EAT)",
                        description: $"Fallback HoldPending executed after {cutoffHour:00}:00 EAT cutoff for '{dec.PublicHoliday.Name}' ({dec.HolidayDate:yyyy-MM-dd}); targets remain held Pending across {dayRemittances.Count} vehicle(s).",
                        performedBy: "System Worker",
                        metadataJson: metaJson);

                    fallbacksApplied++;
                }
            }
        }

        return (notifCreated, fallbacksApplied);
    }

    private async Task<bool> EnsureOwnerNotificationAsync(
        PublicHoliday hol,
        DateOnly occDate,
        DateOnly todayOnly,
        int cutoffHour,
        HolidayUnansweredFallbackMode fallbackMode,
        CancellationToken stoppingToken)
    {
        string dedupKey = DailyRemittanceService.BuildHolidayNotificationDedupKey(hol.Id, occDate);
        bool exists = await _dbContext.OwnerNotifications
            .AnyAsync(n => n.DeduplicationKey == dedupKey, stoppingToken);
        if (exists) return false;

        int daysAway = occDate.DayNumber - todayOnly.DayNumber;
        string timing = daysAway == 0 ? "TODAY" : (daysAway == 1 ? "TOMORROW" : $"on {occDate:yyyy-MM-dd}");
        string fallbackHint = fallbackMode == HolidayUnansweredFallbackMode.AutoExempt
            ? $"If unanswered by {cutoffHour:00}:00 EAT, vehicles will auto-exempt to KES 0."
            : "Arrears remain on hold until you submit a target decision.";

        var ownerNotif = new OwnerNotification
        {
            NotificationType = "PublicHolidayDecision",
            Title = $"Public Holiday Target Decision: {hol.Name} ({occDate:yyyy-MM-dd})",
            Message = $"{hol.Name} falls {timing} ({occDate:yyyy-MM-dd}). Decide whether fleet targets are Exempted (0%), Enforced (100%), Reduced (%), or Per-Driver. {fallbackHint}",
            Severity = daysAway <= 0 ? NotificationSeverity.Danger : NotificationSeverity.Warning,
            PublicHolidayId = hol.Id,
            HolidayDate = occDate,
            ActionUrl = "/shifts",
            Status = "Pending",
            IsRead = false,
            DeduplicationKey = dedupKey
        };

        _dbContext.OwnerNotifications.Add(ownerNotif);

        // Also mirror into general Notifications center for unified badge visibility
        string generalKey = $"SYS_{dedupKey}";
        var existingGeneral = await _dbContext.Notifications
            .AnyAsync(n => n.RelatedEntity == "PublicHolidayDecision" && n.RelatedEntityId == hol.Id && n.DueDate == occDate.ToDateTime(TimeOnly.MinValue), stoppingToken);
        if (!existingGeneral)
        {
            _dbContext.Notifications.Add(new Notification
            {
                Title = ownerNotif.Title,
                Message = ownerNotif.Message,
                NotificationType = NotificationType.PublicHolidayDecision,
                Severity = ownerNotif.Severity,
                RelatedEntity = "PublicHolidayDecision",
                RelatedEntityId = hol.Id,
                DueDate = occDate.ToDateTime(TimeOnly.MinValue),
                IsRead = false
            });
        }

        try
        {
            await _dbContext.SaveChangesAsync(stoppingToken);
            _logger.LogInfo($"Created OwnerNotification for holiday '{hol.Name}' ({occDate:yyyy-MM-dd}).", "HolidayDecision", "Notify");
            return true;
        }
        catch (DbUpdateException)
        {
            _dbContext.Entry(ownerNotif).State = EntityState.Detached;
            return false;
        }
    }
}
