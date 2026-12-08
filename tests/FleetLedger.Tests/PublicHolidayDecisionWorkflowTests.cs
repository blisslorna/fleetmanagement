using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using FleetLedger.Application.Common;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Application.Services;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Infrastructure.Security;
using FleetLedger.Infrastructure.Services;
using FleetLedger.Web.Controllers.Api;
using FleetLedger.Web.Security;

namespace FleetLedger.Tests;

public class PublicHolidayDecisionWorkflowTests
{
    private class NullLogger : IAppLogger
    {
        public void LogInfo(string message, string service = "System", string operation = "General", string? performedBy = null) { }
        public void LogWarning(string message, string service = "System", string operation = "General", string? performedBy = null) { }
        public void LogError(string message, Exception? exception = null, string service = "System", string operation = "General", string? performedBy = null) { }
        public void LogCritical(string message, Exception? exception = null, string service = "System", string operation = "General", string? performedBy = null) { }
    }

    private static FleetLedgerDbContext CreateDb(string name)
    {
        var options = new DbContextOptionsBuilder<FleetLedgerDbContext>()
            .UseInMemoryDatabase(databaseName: name)
            .Options;
        return new FleetLedgerDbContext(options);
    }

    private static (DailyRemittanceService Remittance, SettingsService Settings, HolidayDecisionProcessor Processor, DashboardService Dashboard, AuditService Audit) CreateServices(FleetLedgerDbContext db)
    {
        var audit = new AuditService(db);
        var logger = new NullLogger();
        var assignSvc = new DriverAssignmentService(db, audit);
        var remSvc = new DailyRemittanceService(db, assignSvc, audit);
        var settingsSvc = new SettingsService(db, new Pbkdf2PasswordHasher(), audit, logger);
        var processor = new HolidayDecisionProcessor(db, remSvc, settingsSvc, logger, audit);
        var dash = new DashboardService(db);
        return (remSvc, settingsSvc, processor, dash, audit);
    }

    [Fact]
    public async Task RecurringAnnualHoliday_ResolvesIndependentlyPerCalendarYear_AndHoldsPendingArrears()
    {
        using var db = CreateDb(nameof(RecurringAnnualHoliday_ResolvesIndependentlyPerCalendarYear_AndHoldsPendingArrears));
        var (remSvc, _, _, dashSvc, _) = CreateServices(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDA 100A", ExpectedDailyRemittance = 10000m, Status = VehicleStatus.Active };
        var driver = new Driver { FullName = "Samuel Otieno", NationalId = "22001100", PhoneNumber = "0711223344", Status = DriverStatus.Active };
        db.Vehicles.Add(vehicle);
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        var holiday = new PublicHoliday { Date = new DateOnly(2025, 12, 25), Name = "Christmas Day", IsRecurringAnnual = true };
        db.PublicHolidays.Add(holiday);
        db.DriverVehicleAssignments.Add(new DriverVehicleAssignment
        {
            DriverId = driver.Id,
            VehicleId = vehicle.Id,
            StartDate = new DateTime(2025, 1, 1),
            IsActive = true,
            Status = AssignmentStatus.Active,
            ShiftType = ShiftType.FullDay
        });
        await db.SaveChangesAsync();

        var xmas2025 = new DateOnly(2025, 12, 25);
        var xmas2026 = new DateOnly(2026, 12, 25);

        await remSvc.GetOrCreateDailyRemittancesForDateAsync(xmas2025.ToDateTime(TimeOnly.MinValue));
        await remSvc.GetOrCreateDailyRemittancesForDateAsync(xmas2026.ToDateTime(TimeOnly.MinValue));

        var rem2025 = await db.DailyRemittances.Include(r => r.DriverShifts).FirstAsync(r => r.RemittanceDate == xmas2025.ToDateTime(TimeOnly.MinValue));
        var rem2026 = await db.DailyRemittances.Include(r => r.DriverShifts).FirstAsync(r => r.RemittanceDate == xmas2026.ToDateTime(TimeOnly.MinValue));

        Assert.Equal(DailyRemittanceStatus.PendingHolidayDecision, rem2025.Status);
        Assert.True(rem2025.IsHolidayDecisionPending);
        Assert.Equal(10000m, rem2025.OriginalTarget);
        Assert.Equal(0m, rem2025.GetEffectiveTarget());
        Assert.Equal(0m, rem2025.GetAuthoritativeBalance());
        Assert.Single(rem2025.DriverShifts);
        Assert.Equal(HolidayWorkOutcome.Pending, rem2025.DriverShifts.First().HolidayWorkOutcome);

        // Decide 2025 as Enforced; 2026 must remain independent and Pending!
        var res2025 = await remSvc.ApplyHolidayDecisionAsync(
            holiday.Id,
            xmas2025,
            new HolidayDecisionRequestDto(HolidayDecisionStatus.Enforced, 100m, xmas2025, "Peak holiday travel"),
            "OwnerUser");
        Assert.True(res2025.IsSuccess);

        var dec2025 = await db.PublicHolidayOccurrenceDecisions.FirstAsync(d => d.PublicHolidayId == holiday.Id && d.HolidayDate == xmas2025);
        var dec2026 = await db.PublicHolidayOccurrenceDecisions.FirstAsync(d => d.PublicHolidayId == holiday.Id && d.HolidayDate == xmas2026);

        Assert.Equal(HolidayDecisionStatus.Enforced, dec2025.DecisionStatus);
        Assert.Equal("OwnerUser", dec2025.DecidedByUserId);
        Assert.Equal(HolidayDecisionStatus.Pending, dec2026.DecisionStatus);

        rem2025 = await db.DailyRemittances.FirstAsync(r => r.Id == rem2025.Id);
        rem2026 = await db.DailyRemittances.FirstAsync(r => r.Id == rem2026.Id);
        Assert.False(rem2025.IsHolidayDecisionPending);
        Assert.Equal(10000m, rem2025.GetEffectiveTarget());
        Assert.True(rem2026.IsHolidayDecisionPending);
        Assert.Equal(0m, rem2026.GetAuthoritativeBalance());

        // Dashboard arrears include decided 2025 (10,000) and exclude pending 2026 (0)
        var dash = await dashSvc.GetDashboardSummaryAsync(xmas2025.ToDateTime(TimeOnly.MinValue), xmas2026.ToDateTime(TimeOnly.MinValue));
        Assert.Equal(10000m, dash.TotalCumulativeArrears);
    }

    [Fact]
    public async Task AllFourDecisionModes_AndVoluntaryCollectionOnExemptShift_WorkWithoutCorruptingBalances()
    {
        using var db = CreateDb(nameof(AllFourDecisionModes_AndVoluntaryCollectionOnExemptShift_WorkWithoutCorruptingBalances));
        var (remSvc, _, _, _, _) = CreateServices(db);

        var veh = new Vehicle { RegistrationNumber = "KDB 202B", ExpectedDailyRemittance = 10000m, Status = VehicleStatus.Active };
        var drv1 = new Driver { FullName = "Alice Wanjiku", NationalId = "33001100", PhoneNumber = "0722000111", Status = DriverStatus.Active };
        var drv2 = new Driver { FullName = "Brian Kiprop", NationalId = "33002200", PhoneNumber = "0722000222", Status = DriverStatus.Active };
        db.Vehicles.Add(veh);
        db.Drivers.AddRange(drv1, drv2);
        await db.SaveChangesAsync();

        var holDate = new DateOnly(2026, 6, 1);
        var holDt = holDate.ToDateTime(TimeOnly.MinValue);
        var holiday = new PublicHoliday { Date = holDate, Name = "Madaraka Day", IsRecurringAnnual = false };
        db.PublicHolidays.Add(holiday);
        db.DriverVehicleAssignments.AddRange(
            new DriverVehicleAssignment { DriverId = drv1.Id, VehicleId = veh.Id, StartDate = holDt.AddDays(-10), IsActive = true, Status = AssignmentStatus.Active, ShiftType = ShiftType.Morning },
            new DriverVehicleAssignment { DriverId = drv2.Id, VehicleId = veh.Id, StartDate = holDt.AddDays(-10), IsActive = true, Status = AssignmentStatus.Active, ShiftType = ShiftType.Afternoon, IsCoDriver = true }
        );
        await db.SaveChangesAsync();

        // 1. Reduced (40%)
        var redRes = await remSvc.ApplyHolidayDecisionAsync(holiday.Id, holDate,
            new HolidayDecisionRequestDto(HolidayDecisionStatus.Reduced, 40m, holDate, "Reduced holiday rate"), "Owner");
        Assert.True(redRes.IsSuccess);
        var rem = await db.DailyRemittances.Include(r => r.DriverShifts).FirstAsync(r => r.VehicleId == veh.Id && r.RemittanceDate == holDt);
        Assert.Equal(4000m, rem.ExpectedAmount);
        Assert.All(rem.DriverShifts, s => Assert.Equal(HolidayWorkOutcome.PartialShift, s.HolidayWorkOutcome));
        Assert.Equal(4000m, rem.DriverShifts.Sum(s => s.IndicativeTarget));

        // 2. PerDriver Override (drv1 Working 6000, drv2 Exempt Off 0)
        var s1 = rem.DriverShifts.First(s => s.DriverId == drv1.Id);
        var s2 = rem.DriverShifts.First(s => s.DriverId == drv2.Id);
        var perRes = await remSvc.ApplyHolidayDecisionAsync(holiday.Id, holDate,
            new HolidayDecisionRequestDto(
                HolidayDecisionStatus.PerDriver,
                null,
                holDate,
                "Morning shift only",
                [
                    new(drv1.Id, s1.Id, true, 6000m, HolidayWorkOutcome.Worked),
                    new(drv2.Id, s2.Id, false, 0m, HolidayWorkOutcome.HolidayOff)
                ],
                OverrideReason: "Switching from reduced fleet target to morning shift only"), "Owner");
        Assert.True(perRes.IsSuccess);
        rem = await db.DailyRemittances.Include(r => r.DriverShifts).FirstAsync(r => r.Id == rem.Id);
        Assert.Equal(6000m, rem.ExpectedAmount);
        Assert.Equal(HolidayWorkOutcome.Worked, rem.DriverShifts.First(s => s.DriverId == drv1.Id).HolidayWorkOutcome);
        Assert.Equal(HolidayWorkOutcome.HolidayOff, rem.DriverShifts.First(s => s.DriverId == drv2.Id).HolidayWorkOutcome);

        // 3. Enforced Override (100%)
        var enfRes = await remSvc.ApplyHolidayDecisionAsync(holiday.Id, holDate,
            new HolidayDecisionRequestDto(
                HolidayDecisionStatus.Enforced,
                100m,
                holDate,
                "Full ops",
                OverrideReason: "Passenger demand normal across full fleet"), "Owner");
        Assert.True(enfRes.IsSuccess);
        rem = await db.DailyRemittances.Include(r => r.DriverShifts).FirstAsync(r => r.Id == rem.Id);
        Assert.Equal(10000m, rem.ExpectedAmount);

        // 4. Exempted Override (0%) + Voluntary Collection
        var exRes = await remSvc.ApplyHolidayDecisionAsync(holiday.Id, holDate,
            new HolidayDecisionRequestDto(
                HolidayDecisionStatus.Exempted,
                0m,
                holDate,
                "All off",
                OverrideReason: "Severe rain disrupted public transport"), "Owner");
        Assert.True(exRes.IsSuccess);
        rem = await db.DailyRemittances.Include(r => r.DriverShifts).FirstAsync(r => r.Id == rem.Id);
        Assert.Equal(DailyRemittanceStatus.Exempted, rem.Status);
        Assert.Equal(0m, rem.ExpectedAmount);
        Assert.All(rem.DriverShifts, s => Assert.Equal(HolidayWorkOutcome.HolidayOff, s.HolidayWorkOutcome));

        var volRes = await remSvc.RecordVoluntaryHolidayCollectionAsync(rem.Id, 2500m, "Voluntary holiday cash", "Owner");
        Assert.True(volRes.IsSuccess);
        rem = await db.DailyRemittances.FirstAsync(r => r.Id == rem.Id);
        Assert.Equal(DailyRemittanceStatus.Exempted, rem.Status);
        Assert.Equal(0m, rem.ExpectedAmount);
        Assert.Equal(2500m, rem.ActualRemittedAmount);
        Assert.Equal(0m, rem.GetAuthoritativeBalance());
        Assert.Equal(0m, rem.GetAuthoritativeSurplus());

        var auditActions = await db.AuditLogs.AsNoTracking().Select(a => a.Action).ToListAsync();
        Assert.Equal(1, auditActions.Count(a => a == "HolidayDecisionApproved"));
        Assert.Equal(3, auditActions.Count(a => a == "HolidayDecisionOverridden"));
        Assert.Contains("VoluntaryHolidayCollectionRecorded", auditActions);
    }

    [Fact]
    public async Task BackgroundProcessor_CreatesLeadNotification_AndExecutesAutoExemptFallbackAfterCutoff()
    {
        using var db = CreateDb(nameof(BackgroundProcessor_CreatesLeadNotification_AndExecutesAutoExemptFallbackAfterCutoff));
        var (_, settingsSvc, processor, _, auditSvc) = CreateServices(db);

        var veh = new Vehicle { RegistrationNumber = "KDC 303C", ExpectedDailyRemittance = 8000m, Status = VehicleStatus.Active };
        db.Vehicles.Add(veh);
        var tomorrowEat = new DateOnly(2026, 10, 20);
        var holiday = new PublicHoliday { Date = tomorrowEat, Name = "Mashujaa Day", IsRecurringAnnual = false };
        db.PublicHolidays.Add(holiday);
        await db.SaveChangesAsync();
        veh.CreatedAt = new DateTime(2026, 1, 1);
        await db.SaveChangesAsync();

        // Day before at 15:00 EAT (12:00 UTC) -> within default HolidayLeadNotificationDays = 1
        var beforeCutoffUtc = new DateTime(2026, 10, 19, 12, 0, 0, DateTimeKind.Utc);
        var step1 = await processor.ProcessAsync(beforeCutoffUtc);
        Assert.Equal(1, step1.NotificationsCreated);
        Assert.Equal(0, step1.FallbacksApplied);

        var notif = await db.OwnerNotifications.FirstAsync(n => n.PublicHolidayId == holiday.Id);
        Assert.Equal("Pending", notif.Status);
        Assert.False(notif.IsRead);

        // On holiday at 19:00 EAT (16:00 UTC) -> still before 20:00 EAT cutoff
        var holidayBeforeCutoffUtc = new DateTime(2026, 10, 20, 16, 0, 0, DateTimeKind.Utc);
        var step2 = await processor.ProcessAsync(holidayBeforeCutoffUtc);
        Assert.Equal(0, step2.FallbacksApplied);

        // On holiday at 20:30 EAT (17:30 UTC) -> past cutoff, AutoExempt executes!
        var holidayAfterCutoffUtc = new DateTime(2026, 10, 20, 17, 30, 0, DateTimeKind.Utc);
        var step3 = await processor.ProcessAsync(holidayAfterCutoffUtc);
        Assert.Equal(1, step3.FallbacksApplied);

        var decision = await db.PublicHolidayOccurrenceDecisions.FirstAsync(d => d.PublicHolidayId == holiday.Id && d.HolidayDate == tomorrowEat);
        Assert.Equal(HolidayDecisionStatus.Exempted, decision.DecisionStatus);
        Assert.True(decision.FallbackApplied);
        Assert.Equal("System Worker", decision.DecidedByUserId);

        notif = await db.OwnerNotifications.FirstAsync(n => n.Id == notif.Id);
        Assert.Equal("Resolved", notif.Status);
        Assert.True(notif.IsRead);

        var rem = await db.DailyRemittances.FirstAsync(r => r.VehicleId == veh.Id && r.RemittanceDate == tomorrowEat.ToDateTime(TimeOnly.MinValue));
        Assert.Equal(DailyRemittanceStatus.Exempted, rem.Status);
        Assert.False(rem.IsHolidayDecisionPending);

        var fallbackAudit = await db.AuditLogs.AsNoTracking().FirstOrDefaultAsync(a => a.Action == "HolidayFallbackExecuted");
        Assert.NotNull(fallbackAudit);
        Assert.Equal("PublicHoliday", fallbackAudit!.Entity);
        Assert.Equal("System Worker", fallbackAudit.PerformedBy);

        var pagedAudit = await auditSvc.GetAuditLogsAsync(new AuditFilterDto { Action = "HolidayFallbackExecuted" });
        Assert.Single(pagedAudit.Items);
        Assert.Equal("Holiday & Target Policy", pagedAudit.Items[0].Category);
    }

    [Fact]
    public async Task HoldPendingFallbackMode_KeepsDecisionPendingPastCutoff_AndLogsFallbackOnce()
    {
        using var db = CreateDb(nameof(HoldPendingFallbackMode_KeepsDecisionPendingPastCutoff_AndLogsFallbackOnce));
        var (_, settingsSvc, processor, _, _) = CreateServices(db);

        var settings = await settingsSvc.GetAllSettingsAsync();
        settings.HolidayUnansweredFallbackMode = HolidayUnansweredFallbackMode.HoldPending;
        settings.HolidayFallbackCutoffHour = 18;
        await settingsSvc.SaveSettingsAsync(settings, "Owner");

        var holDate = new DateOnly(2026, 12, 12);
        var hol = new PublicHoliday { Date = holDate, Name = "Jamhuri Day", IsRecurringAnnual = false };
        db.PublicHolidays.Add(hol);
        db.Vehicles.Add(new Vehicle { RegistrationNumber = "KDD 404D", ExpectedDailyRemittance = 7500m, Status = VehicleStatus.Active });
        await db.SaveChangesAsync();

        var afterCutoffUtc = new DateTime(2026, 12, 12, 19, 0, 0, DateTimeKind.Utc); // 22:00 EAT
        var res = await processor.ProcessAsync(afterCutoffUtc);
        Assert.Equal(1, res.NotificationsCreated);
        Assert.Equal(1, res.FallbacksApplied);

        var dec = await db.PublicHolidayOccurrenceDecisions.FirstAsync(d => d.PublicHolidayId == hol.Id);
        Assert.Equal(HolidayDecisionStatus.Pending, dec.DecisionStatus);
        Assert.True(dec.FallbackApplied);

        var fallbackAudit = await db.AuditLogs.AsNoTracking().FirstOrDefaultAsync(a => a.Action == "HolidayFallbackExecuted");
        Assert.NotNull(fallbackAudit);
        Assert.Equal("System Worker", fallbackAudit!.PerformedBy);
        Assert.Contains("HoldPending", fallbackAudit.MetadataJson);
    }

    [Fact]
    public async Task GranularRolePermissions_EnforceDispatcherAttendanceVsDecision_AndOverrideVsApprove()
    {
        Assert.True(RolePermissions.HasPermission(RolePermissions.Owner, "Shifts.Holiday.View"));
        Assert.True(RolePermissions.HasPermission(RolePermissions.Owner, "Shifts.Holiday.MarkAttendance"));
        Assert.True(RolePermissions.HasPermission(RolePermissions.Owner, "Shifts.Holiday.ApproveDecision"));
        Assert.True(RolePermissions.HasPermission(RolePermissions.Owner, "Shifts.Holiday.OverrideDecision"));
        Assert.True(RolePermissions.HasPermission(RolePermissions.Owner, "Settings.HolidayPolicy.Edit"));

        Assert.True(RolePermissions.HasPermission(RolePermissions.FleetManager, "Shifts.Holiday.View"));
        Assert.True(RolePermissions.HasPermission(RolePermissions.FleetManager, "Shifts.Holiday.MarkAttendance"));
        Assert.False(RolePermissions.HasPermission(RolePermissions.FleetManager, "Shifts.Holiday.ApproveDecision"));

        Assert.True(RolePermissions.HasPermission(RolePermissions.OperationsOfficer, "Shifts.Holiday.View"));
        Assert.True(RolePermissions.HasPermission(RolePermissions.OperationsOfficer, "Shifts.Holiday.MarkAttendance"));
        Assert.False(RolePermissions.HasPermission(RolePermissions.OperationsOfficer, "Shifts.Holiday.ApproveDecision"));
        Assert.False(RolePermissions.HasPermission(RolePermissions.OperationsOfficer, "Shifts.Holiday.OverrideDecision"));
        Assert.False(RolePermissions.HasPermission(RolePermissions.OperationsOfficer, "Settings.HolidayPolicy.Edit"));

        Assert.True(RolePermissions.HasPermission(RolePermissions.Auditor, "Shifts.Holiday.View"));
        Assert.False(RolePermissions.HasPermission(RolePermissions.Auditor, "Shifts.Holiday.MarkAttendance"));
        Assert.False(RolePermissions.HasPermission(RolePermissions.Auditor, "Shifts.Holiday.ApproveDecision"));

        using var db = CreateDb(nameof(GranularRolePermissions_EnforceDispatcherAttendanceVsDecision_AndOverrideVsApprove));
        var (remSvc, settingsSvc, _, _, auditSvc) = CreateServices(db);

        var holDate = new DateOnly(2026, 6, 1);
        var holDt = holDate.ToDateTime(TimeOnly.MinValue);
        var holiday = new PublicHoliday { Date = holDate, Name = "Madaraka Day", IsRecurringAnnual = false };
        var veh = new Vehicle { RegistrationNumber = "KDE 505E", ExpectedDailyRemittance = 9000m, Status = VehicleStatus.Active, CreatedAt = holDt.AddDays(-20) };
        var drv = new Driver { FullName = "Samuel Mutua", NationalId = "55555555", PhoneNumber = "0733000111", Status = DriverStatus.Active };
        db.PublicHolidays.Add(holiday);
        db.Vehicles.Add(veh);
        db.Drivers.Add(drv);
        await db.SaveChangesAsync();

        db.DriverVehicleAssignments.Add(new DriverVehicleAssignment
        {
            DriverId = drv.Id,
            VehicleId = veh.Id,
            StartDate = holDt.AddDays(-5),
            IsActive = true,
            Status = AssignmentStatus.Active,
            ShiftType = ShiftType.FullDay
        });
        await db.SaveChangesAsync();

        await remSvc.GetOrCreateDailyRemittancesForDateAsync(holDt, respectVehicleInceptionDate: true);
        var shift = await db.DailyRemittanceDriverShifts.FirstAsync();

        // Check RequirePermission attribute blocks OperationsOfficer on ApproveDecision / OverrideDecision
        var approveFilter = new RequirePermissionAttribute("Shifts.Holiday.ApproveDecision", "Shifts.Holiday.OverrideDecision");
        var deniedCtx = CreateAuthFilterContext(auditSvc, "Dispatcher1", RolePermissions.OperationsOfficer, "POST", "/api/shifts/holidays/1/decision");
        await approveFilter.OnAuthorizationAsync(deniedCtx);
        var deniedObj = Assert.IsType<ObjectResult>(deniedCtx.Result);
        Assert.Equal(403, deniedObj.StatusCode);

        // OperationsOfficer IS allowed for Shifts.Holiday.MarkAttendance
        var markFilter = new RequirePermissionAttribute("Shifts.Holiday.MarkAttendance");
        var allowedCtx = CreateAuthFilterContext(auditSvc, "Dispatcher1", RolePermissions.OperationsOfficer, "POST", $"/api/shifts/{shift.Id}/holiday-outcome");
        await markFilter.OnAuthorizationAsync(allowedCtx);
        Assert.Null(allowedCtx.Result);

        var opsController = BuildShiftsController(db, remSvc, auditSvc, "Dispatcher1", RolePermissions.OperationsOfficer);
        var markResult = await opsController.MarkHolidayShiftOutcome(shift.Id, new UpdateHolidayShiftOutcomeDto(HolidayWorkOutcome.Worked, "Confirmed operating"));
        var okMark = Assert.IsType<OkObjectResult>(markResult);
        var markedItem = Assert.IsType<PendingHolidayShiftItemDto>(okMark.Value);
        Assert.Equal(HolidayWorkOutcome.Worked, markedItem.WorkOutcome);

        // ExpectedAmount remains 0 (PendingHolidayDecision), untouched by MarkAttendance
        var remAfterMark = await db.DailyRemittances.FirstAsync(r => r.VehicleId == veh.Id);
        Assert.Equal(0m, remAfterMark.ExpectedAmount);

        // OperationsOfficer directly calling SubmitHolidayDecision -> 403 Forbidden
        var opsDecResult = await opsController.SubmitHolidayDecision(holiday.Id, new HolidayDecisionRequestDto(HolidayDecisionStatus.Enforced, 100m, holDate));
        var forbidObj = Assert.IsType<ObjectResult>(opsDecResult);
        Assert.Equal(403, forbidObj.StatusCode);

        // SettingsController blocks OperationsOfficer modifying holiday policy
        var opsSettingsCtrl = BuildSettingsController(settingsSvc, "Dispatcher1", RolePermissions.OperationsOfficer);
        var sDto = await settingsSvc.GetAllSettingsAsync();
        sDto.HolidayFallbackCutoffHour = 19;
        var setRes = await opsSettingsCtrl.SaveSettings(sDto);
        var setForbid = Assert.IsType<ObjectResult>(setRes);
        Assert.Equal(403, setForbid.StatusCode);
    }

    [Fact]
    public async Task OverridingFallbackDecision_RequiresOverrideReasonMin10Chars_AndOverridePermission()
    {
        using var db = CreateDb(nameof(OverridingFallbackDecision_RequiresOverrideReasonMin10Chars_AndOverridePermission));
        var (remSvc, _, processor, _, auditSvc) = CreateServices(db);

        var holDate = new DateOnly(2026, 5, 1);
        var holDt = holDate.ToDateTime(TimeOnly.MinValue);
        var holiday = new PublicHoliday { Date = holDate, Name = "Labour Day", IsRecurringAnnual = false };
        var veh = new Vehicle { RegistrationNumber = "KDF 606F", ExpectedDailyRemittance = 10000m, Status = VehicleStatus.Active, CreatedAt = holDt.AddDays(-20) };
        var drv = new Driver { FullName = "Grace Wanjiku", NationalId = "66666666", PhoneNumber = "0744000111", Status = DriverStatus.Active };
        db.PublicHolidays.Add(holiday);
        db.Vehicles.Add(veh);
        db.Drivers.Add(drv);
        await db.SaveChangesAsync();
        db.DriverVehicleAssignments.Add(new DriverVehicleAssignment
        {
            DriverId = drv.Id,
            VehicleId = veh.Id,
            StartDate = holDt.AddDays(-10),
            IsActive = true,
            Status = AssignmentStatus.Active,
            ShiftType = ShiftType.FullDay
        });
        await db.SaveChangesAsync();

        // Execute fallback AutoExempt
        var procRes = await processor.ProcessAsync(new DateTime(2026, 5, 1, 18, 0, 0, DateTimeKind.Utc)); // 21:00 EAT
        Assert.Equal(1, procRes.FallbacksApplied);

        // Attempt override WITHOUT reason -> fails
        var shortFail = await remSvc.ApplyHolidayDecisionAsync(
            holiday.Id,
            holDate,
            new HolidayDecisionRequestDto(HolidayDecisionStatus.Enforced, 100m, holDate, OverrideReason: "too short"),
            "Owner");
        Assert.False(shortFail.IsSuccess);
        Assert.Contains("10 characters", shortFail.ErrorMessage);

        // Attempt override via controller with short reason -> 400 BadRequest
        var ownerController = BuildShiftsController(db, remSvc, auditSvc, "Owner", RolePermissions.Owner);
        var badRes = await ownerController.SubmitHolidayDecision(
            holiday.Id,
            new HolidayDecisionRequestDto(HolidayDecisionStatus.Enforced, 100m, holDate, OverrideReason: "short"));
        Assert.IsType<BadRequestObjectResult>(badRes);

        // Custom FleetManager matrix: grant ApproveDecision only, keep OverrideDecision revoked -> controller must reject with 403
        var prevMatrix = RolePermissions.GetGrantsDictionary();
        RolePermissions.ApplyCustomMatrix(new Dictionary<string, Dictionary<string, bool>>
        {
            ["Shifts.Holiday.ApproveDecision"] = new Dictionary<string, bool> { [RolePermissions.FleetManager] = true }
        });
        try
        {
            var fmController = BuildShiftsController(db, remSvc, auditSvc, "FleetMgr", RolePermissions.FleetManager);
            var fmForbid = await fmController.SubmitHolidayDecision(
                holiday.Id,
                new HolidayDecisionRequestDto(HolidayDecisionStatus.Enforced, 100m, holDate, OverrideReason: "Fleet actually operated full day shifts"));
            var forbidObj = Assert.IsType<ObjectResult>(fmForbid);
            Assert.Equal(403, forbidObj.StatusCode);
        }
        finally
        {
            RolePermissions.ApplyCustomMatrix(prevMatrix);
        }

        // Valid Owner override succeeds with AuditLog JSON metadata
        var okRes = await ownerController.SubmitHolidayDecision(
            holiday.Id,
            new HolidayDecisionRequestDto(HolidayDecisionStatus.Enforced, 100m, holDate, OverrideReason: "CBD route operated full normal hours on Labour Day"));
        Assert.IsType<OkObjectResult>(okRes);

        var overrideAudit = await db.AuditLogs.AsNoTracking().FirstOrDefaultAsync(a => a.Action == "HolidayDecisionOverridden");
        Assert.NotNull(overrideAudit);
        Assert.NotNull(overrideAudit!.MetadataJson);
        using var jsonDoc = JsonDocument.Parse(overrideAudit.MetadataJson!);
        Assert.Equal("Exempted", jsonDoc.RootElement.GetProperty("DecisionStatusBefore").GetString());
        Assert.Equal("Enforced", jsonDoc.RootElement.GetProperty("DecisionStatusAfter").GetString());
        Assert.Equal(0m, jsonDoc.RootElement.GetProperty("TotalExpectedTargetBefore").GetDecimal());
        Assert.Equal(10000m, jsonDoc.RootElement.GetProperty("TotalExpectedTargetAfter").GetDecimal());
        Assert.Equal("CBD route operated full normal hours on Labour Day", jsonDoc.RootElement.GetProperty("OverrideReason").GetString());
    }

    [Fact]
    public async Task ClosedAccountingPeriod_BlocksHolidayDecisionAndShiftOutcome_Returning409()
    {
        using var db = CreateDb(nameof(ClosedAccountingPeriod_BlocksHolidayDecisionAndShiftOutcome_Returning409));
        var (remSvc, _, _, _, auditSvc) = CreateServices(db);

        var holDate = new DateOnly(2026, 12, 12);
        var holDt = holDate.ToDateTime(TimeOnly.MinValue);
        var holiday = new PublicHoliday { Date = holDate, Name = "Jamhuri Day", IsRecurringAnnual = false };
        var veh = new Vehicle { RegistrationNumber = "KDG 707G", ExpectedDailyRemittance = 8000m, Status = VehicleStatus.Active, CreatedAt = holDt.AddDays(-20) };
        var drv = new Driver { FullName = "David Ochieng", NationalId = "77777777", PhoneNumber = "0755000111", Status = DriverStatus.Active };
        db.PublicHolidays.Add(holiday);
        db.Vehicles.Add(veh);
        db.Drivers.Add(drv);
        db.AccountingPeriods.Add(new AccountingPeriod
        {
            PeriodCode = "2026-12",
            Name = "December 2026",
            StartDate = new DateTime(2026, 12, 1),
            EndDate = new DateTime(2026, 12, 31),
            Status = AccountingPeriodStatus.Closed,
            ClosedAt = DateTime.UtcNow,
            ClosedBy = "Owner"
        });
        await db.SaveChangesAsync();

        db.DriverVehicleAssignments.Add(new DriverVehicleAssignment
        {
            DriverId = drv.Id,
            VehicleId = veh.Id,
            StartDate = holDt.AddDays(-10),
            IsActive = true,
            Status = AssignmentStatus.Active,
            ShiftType = ShiftType.FullDay
        });
        await db.SaveChangesAsync();

        await remSvc.GetOrCreateDailyRemittancesForDateAsync(holDt, respectVehicleInceptionDate: true);
        var shift = await db.DailyRemittanceDriverShifts.FirstAsync();

        var decFail = await remSvc.ApplyHolidayDecisionAsync(holiday.Id, holDate,
            new HolidayDecisionRequestDto(HolidayDecisionStatus.Enforced, 100m, holDate), "Owner");
        Assert.False(decFail.IsSuccess);
        Assert.Equal("Cannot modify holiday targets or shift outcomes for a closed accounting period (Dec 2026).", decFail.ErrorMessage);

        var outcomeFail = await remSvc.UpdateHolidayShiftOutcomeAsync(shift.Id,
            new UpdateHolidayShiftOutcomeDto(HolidayWorkOutcome.Worked), "Owner");
        Assert.False(outcomeFail.IsSuccess);
        Assert.Equal("Cannot modify holiday targets or shift outcomes for a closed accounting period (Dec 2026).", outcomeFail.ErrorMessage);

        var ownerCtrl = BuildShiftsController(db, remSvc, auditSvc, "Owner", RolePermissions.Owner);
        var apiDecRes = await ownerCtrl.SubmitHolidayDecision(holiday.Id,
            new HolidayDecisionRequestDto(HolidayDecisionStatus.Enforced, 100m, holDate));
        Assert.IsType<ConflictObjectResult>(apiDecRes);

        var apiOutcomeRes = await ownerCtrl.MarkHolidayShiftOutcome(shift.Id,
            new UpdateHolidayShiftOutcomeDto(HolidayWorkOutcome.Worked));
        Assert.IsType<ConflictObjectResult>(apiOutcomeRes);
    }

    [Fact]
    public async Task AllFiveHolidayAuditEvents_ClassifyUnderHolidayAndTargetPolicy_WithStructuredJson()
    {
        using var db = CreateDb(nameof(AllFiveHolidayAuditEvents_ClassifyUnderHolidayAndTargetPolicy_WithStructuredJson));
        var (remSvc, settingsSvc, processor, _, auditSvc) = CreateServices(db);

        var hol1Date = new DateOnly(2026, 10, 10);
        var hol1Dt = hol1Date.ToDateTime(TimeOnly.MinValue);
        var hol1 = new PublicHoliday { Date = hol1Date, Name = "Huduma Day", IsRecurringAnnual = false };
        var hol2Date = new DateOnly(2026, 10, 20);
        var hol2 = new PublicHoliday { Date = hol2Date, Name = "Mashujaa Day", IsRecurringAnnual = false };
        var veh = new Vehicle { RegistrationNumber = "KDH 808H", ExpectedDailyRemittance = 12000m, Status = VehicleStatus.Active, CreatedAt = hol1Dt.AddDays(-20) };
        var drv = new Driver { FullName = "Esther Nyambura", NationalId = "88888888", PhoneNumber = "0766000111", Status = DriverStatus.Active };

        db.PublicHolidays.AddRange(hol1, hol2);
        db.Vehicles.Add(veh);
        db.Drivers.Add(drv);
        await db.SaveChangesAsync();

        db.DriverVehicleAssignments.Add(new DriverVehicleAssignment
        {
            DriverId = drv.Id,
            VehicleId = veh.Id,
            StartDate = hol1Dt.AddDays(-5),
            IsActive = true,
            Status = AssignmentStatus.Active,
            ShiftType = ShiftType.FullDay
        });
        await db.SaveChangesAsync();

        // 1. HolidayPolicySettingsChanged
        var curSettings = await settingsSvc.GetAllSettingsAsync();
        curSettings.HolidayLeadNotificationDays = 3;
        curSettings.HolidayFallbackCutoffHour = 19;
        await settingsSvc.SaveSettingsAsync(curSettings, "Owner", "10.0.0.5");

        // 2. HolidayDecisionApproved
        await remSvc.ApplyHolidayDecisionAsync(hol1.Id, hol1Date,
            new HolidayDecisionRequestDto(HolidayDecisionStatus.Reduced, 50m, hol1Date, "Half rate", ClientIpAddress: "10.0.0.5"), "Owner");

        // 3. HolidayDecisionOverridden
        await remSvc.ApplyHolidayDecisionAsync(hol1.Id, hol1Date,
            new HolidayDecisionRequestDto(HolidayDecisionStatus.Enforced, 100m, hol1Date, OverrideReason: "Route operated full capacity through evening", ClientIpAddress: "10.0.0.5"), "Owner");

        // 4. HolidayShiftOutcomeUpdated
        var shift = await db.DailyRemittanceDriverShifts.FirstAsync();
        await remSvc.UpdateHolidayShiftOutcomeAsync(shift.Id,
            new UpdateHolidayShiftOutcomeDto(HolidayWorkOutcome.PartialShift, "Morning run only", "10.0.0.6"), "Dispatcher1");

        // 5. HolidayFallbackExecuted
        await processor.ProcessAsync(new DateTime(2026, 10, 20, 18, 0, 0, DateTimeKind.Utc)); // 21:00 EAT > 19:00 cutoff

        var auditPage = await auditSvc.GetAuditLogsAsync(new AuditFilterDto
        {
            Category = "Holiday & Target Policy",
            PageSize = 50
        });

        var actions = auditPage.Items.Select(i => i.Action).ToHashSet();
        Assert.Contains("HolidayPolicySettingsChanged", actions);
        Assert.Contains("HolidayDecisionApproved", actions);
        Assert.Contains("HolidayDecisionOverridden", actions);
        Assert.Contains("HolidayShiftOutcomeUpdated", actions);
        Assert.Contains("HolidayFallbackExecuted", actions);

        Assert.All(auditPage.Items, item =>
        {
            Assert.Equal("Holiday & Target Policy", item.Category);
            Assert.False(string.IsNullOrWhiteSpace(item.MetadataJson));
        });
    }

    [Fact]
    public async Task GetPendingHolidayDecisions_RespectsWithinLeadWindowFilter_AndReturnsRelativeTiming()
    {
        using var db = CreateDb(nameof(GetPendingHolidayDecisions_RespectsWithinLeadWindowFilter_AndReturnsRelativeTiming));
        var (remSvc, settingsSvc, _, _, auditSvc) = CreateServices(db);

        var settings = await settingsSvc.GetAllSettingsAsync();
        settings.HolidayLeadNotificationDays = 1;
        await settingsSvc.SaveSettingsAsync(settings, "Owner");

        var todayEat = DateOnly.FromDateTime(BusinessTime.GetCurrentBusinessDateEat());
        var todayHol = new PublicHoliday { Date = todayEat, Name = "Urgent Holiday", IsRecurringAnnual = false };
        var futureHol = new PublicHoliday { Date = todayEat.AddDays(10), Name = "Future Holiday", IsRecurringAnnual = false };
        db.PublicHolidays.AddRange(todayHol, futureHol);
        await db.SaveChangesAsync();

        var ownerCtrl = BuildShiftsController(db, remSvc, auditSvc, "Owner", RolePermissions.Owner);

        // Default withinLeadWindowOnly = true -> returns only today's/lead-window pending holiday
        var leadRes = Assert.IsType<OkObjectResult>(await ownerCtrl.GetPendingHolidayDecisions());
        var leadItems = Assert.IsAssignableFrom<IReadOnlyList<PendingHolidayDecisionSummaryDto>>(leadRes.Value);
        Assert.Single(leadItems);
        Assert.Equal("Urgent Holiday", leadItems[0].HolidayName);
        Assert.Equal(0, leadItems[0].DaysUntilHoliday);
        Assert.True(leadItems[0].IsWithinLeadWindow);

        // withinLeadWindowOnly = false -> returns both urgent and distant scheduled holidays
        var allRes = Assert.IsType<OkObjectResult>(await ownerCtrl.GetPendingHolidayDecisions(includeDecided: false, withinLeadWindowOnly: false));
        var allItems = Assert.IsAssignableFrom<IReadOnlyList<PendingHolidayDecisionSummaryDto>>(allRes.Value);
        Assert.Equal(2, allItems.Count);
        Assert.Contains(allItems, i => i.HolidayName == "Future Holiday" && i.DaysUntilHoliday == 10 && !i.IsWithinLeadWindow);
    }

    private static ShiftsController BuildShiftsController(FleetLedgerDbContext db, DailyRemittanceService remSvc, AuditService auditSvc, string userName, string role)
    {
        var httpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(ClaimTypes.Name, userName),
                new Claim(ClaimTypes.Role, role)
            ], "TestAuth"))
        };
        httpContext.Connection.RemoteIpAddress = IPAddress.Parse("127.0.0.1");

        return new ShiftsController(db, remSvc, auditSvc)
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext }
        };
    }

    private static SettingsController BuildSettingsController(SettingsService settingsSvc, string userName, string role)
    {
        var httpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(ClaimTypes.Name, userName),
                new Claim(ClaimTypes.Role, role)
            ], "TestAuth"))
        };
        httpContext.Connection.RemoteIpAddress = IPAddress.Parse("127.0.0.1");

        return new SettingsController(settingsSvc)
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext }
        };
    }

    private static AuthorizationFilterContext CreateAuthFilterContext(IAuditService auditService, string userName, string role, string method, string path)
    {
        var services = new ServiceCollection()
            .AddSingleton(auditService)
            .BuildServiceProvider();

        var httpContext = new DefaultHttpContext
        {
            RequestServices = services,
            User = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(ClaimTypes.Name, userName),
                new Claim(ClaimTypes.Role, role)
            ], "TestAuth"))
        };
        httpContext.Request.Method = method;
        httpContext.Request.Path = path;

        var actionContext = new ActionContext(httpContext, new RouteData(), new ActionDescriptor());
        return new AuthorizationFilterContext(actionContext, new List<IFilterMetadata>());
    }
}
