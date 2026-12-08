using System;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Xunit;
using FleetLedger.Application.Common;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Infrastructure.Services;
using FleetLedger.Web.Controllers.Api;

namespace FleetLedger.Tests;

public class ActionCenterServiceTests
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

    private static ClaimsPrincipal BuildPrincipal(string username, string role) =>
        new(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.Name, username),
            new Claim(ClaimTypes.Role, role)
        ], "TestAuth"));

    [Fact]
    public async Task Owner_SeesAllActionableCategories_AndExtendedHorizonIncludesDistantHolidays()
    {
        using var db = CreateDb(nameof(Owner_SeesAllActionableCategories_AndExtendedHorizonIncludesDistantHolidays));
        var audit = new AuditService(db);
        var assignSvc = new DriverAssignmentService(db, audit);
        var remSvc = new DailyRemittanceService(db, assignSvc, audit);
        var actionSvc = new ActionCenterService(db, remSvc);

        var todayEat = DateOnly.FromDateTime(BusinessTime.GetCurrentBusinessDateEat());
        var todayDt = todayEat.ToDateTime(TimeOnly.MinValue);

        // 1. Holidays: one today (lead window) and one 12 days out (extended horizon)
        var holToday = new PublicHoliday { Date = todayEat, Name = "Urgent Holiday", IsRecurringAnnual = false };
        var holFuture = new PublicHoliday { Date = todayEat.AddDays(12), Name = "Distant Holiday", IsRecurringAnnual = false };
        db.PublicHolidays.AddRange(holToday, holFuture);

        // 2. Active vehicle created 15 days ago with no weekly mileage log
        var veh = new Vehicle
        {
            RegistrationNumber = "KDA 111A",
            Make = "Toyota",
            Model = "HiAce",
            ExpectedDailyRemittance = 12000m,
            Status = VehicleStatus.Active,
            CurrentOdometerKm = 45000m,
            CreatedAt = todayDt.AddDays(-15)
        };
        var drv = new Driver
        {
            FullName = "Peter Kamau",
            NationalId = "12345678",
            PhoneNumber = "0711000222",
            Status = DriverStatus.Active
        };
        db.Vehicles.Add(veh);
        db.Drivers.Add(drv);

        // 3. Unallocated Bank/M-Pesa inflow
        db.BankTransactions.Add(new BankTransaction
        {
            ExternalTransactionReference = "MPESA-998811",
            SourceChannel = "M-Pesa Paybill",
            BankName = "M-Pesa",
            DepositorName = "PETER KAMAU",
            Amount = 12000m,
            TransactionDate = todayDt,
            Status = BankTransactionStatus.NeedsReview
        });

        // 4. Prior open accounting period needing Month-End Close
        db.AccountingPeriods.Add(new AccountingPeriod
        {
            PeriodCode = "PRIOR-01",
            Name = "Prior Month",
            StartDate = todayDt.AddDays(-45),
            EndDate = todayDt.AddDays(-15),
            Status = AccountingPeriodStatus.Open
        });

        // 5. Unresolved driver incident + 6. Informational system notice
        await db.SaveChangesAsync();
        db.DriverIncidents.Add(new DriverIncident
        {
            DriverId = drv.Id,
            VehicleId = veh.Id,
            IncidentDate = todayEat,
            Severity = DriverIncidentSeverity.Severe,
            Category = DriverIncidentCategory.LateRemittance,
            Description = "Delayed remittance handoff",
            IsResolved = false
        });
        db.Notifications.Add(new Notification
        {
            Title = "System Backup Completed",
            Message = "Nightly database backup verified.",
            NotificationType = NotificationType.System,
            Severity = NotificationSeverity.Info,
            IsRead = false
        });
        await db.SaveChangesAsync();

        var owner = BuildPrincipal("Owner", RolePermissions.Owner);
        var defaultRes = await actionSvc.GetActionCenterAsync(owner, includeExtendedHorizon: false);

        Assert.Equal(1, defaultRes.CountsByCategory["HolidayTargets"]);
        Assert.Equal(2, defaultRes.CountsByCategory["Accounting"]); // recon + month-end close
        Assert.Equal(2, defaultRes.CountsByCategory["FleetOps"]); // missing mileage + driver incident
        Assert.Equal(1, defaultRes.CountsByCategory["System"]);
        Assert.Equal(6, defaultRes.TotalActionableCount);
        Assert.True(defaultRes.UrgentTodayCount >= 5);

        var holItem = defaultRes.Items.Single(i => i.Category == ActionCenterCategory.HolidayTargets);
        Assert.Equal("Decide Targets", holItem.ActionLabel);
        Assert.Equal(ActionCenterActionType.OpenModal, holItem.ActionType);
        Assert.StartsWith($"HolidayDecisionModal:{holToday.Id}:", holItem.ActionTarget);
        Assert.Equal(ActionCenterUrgency.UrgentToday, holItem.Urgency);
        Assert.True(holItem.IsPersistent);

        // Extended horizon brings in Distant Holiday too
        var extRes = await actionSvc.GetActionCenterAsync(owner, includeExtendedHorizon: true);
        Assert.Equal(2, extRes.CountsByCategory["HolidayTargets"]);
        Assert.Contains(extRes.Items, i => i.Title.Contains("Distant Holiday") && i.Urgency == ActionCenterUrgency.Upcoming);
    }

    [Fact]
    public async Task Dispatcher_OnlySeesPermittedHolidayAndFleetItems_NotAccounting()
    {
        using var db = CreateDb(nameof(Dispatcher_OnlySeesPermittedHolidayAndFleetItems_NotAccounting));
        var audit = new AuditService(db);
        var assignSvc = new DriverAssignmentService(db, audit);
        var remSvc = new DailyRemittanceService(db, assignSvc, audit);
        var actionSvc = new ActionCenterService(db, remSvc);

        var todayEat = DateOnly.FromDateTime(BusinessTime.GetCurrentBusinessDateEat());
        var todayDt = todayEat.ToDateTime(TimeOnly.MinValue);

        db.PublicHolidays.Add(new PublicHoliday { Date = todayEat, Name = "Madaraka Day", IsRecurringAnnual = false });
        db.Vehicles.Add(new Vehicle
        {
            RegistrationNumber = "KDB 222B",
            Make = "Nissan",
            Model = "NV350",
            ExpectedDailyRemittance = 10000m,
            Status = VehicleStatus.Active,
            CreatedAt = todayDt.AddDays(-20)
        });
        db.BankTransactions.Add(new BankTransaction
        {
            ExternalTransactionReference = "TX-555",
            SourceChannel = "Bank",
            BankName = "Equity Bank",
            DepositorName = "UNKNOWN",
            Amount = 10000m,
            TransactionDate = todayDt,
            Status = BankTransactionStatus.Unmatched
        });
        await db.SaveChangesAsync();

        var dispatcher = BuildPrincipal("Dispatcher1", RolePermissions.OperationsOfficer);
        var res = await actionSvc.GetActionCenterAsync(dispatcher, includeExtendedHorizon: false);

        Assert.Equal(1, res.CountsByCategory["HolidayTargets"]);
        Assert.Equal(0, res.CountsByCategory["Accounting"]);
        Assert.Equal(1, res.CountsByCategory["FleetOps"]);

        var holItem = Assert.Single(res.Items.Where(i => i.Category == ActionCenterCategory.HolidayTargets));
        Assert.Equal("View Details", holItem.ActionLabel); // OperationsOfficer does not hold ApproveDecision
    }

    [Fact]
    public async Task DismissNotification_RejectsOperationalBlockers_AndAllowsNonPersistentInfo()
    {
        using var db = CreateDb(nameof(DismissNotification_RejectsOperationalBlockers_AndAllowsNonPersistentInfo));
        var audit = new AuditService(db);
        var assignSvc = new DriverAssignmentService(db, audit);
        var remSvc = new DailyRemittanceService(db, assignSvc, audit);
        var notifSvc = new NotificationService(db, new NullLogger());
        var actionSvc = new ActionCenterService(db, remSvc);

        var todayEat = DateOnly.FromDateTime(BusinessTime.GetCurrentBusinessDateEat());
        var hol = new PublicHoliday { Date = todayEat, Name = "Huduma Day", IsRecurringAnnual = false };
        var infoNotif = new Notification
        {
            Title = "CSV Export Ready",
            Message = "Monthly report exported.",
            NotificationType = NotificationType.System,
            Severity = NotificationSeverity.Info,
            IsRead = false
        };
        db.PublicHolidays.Add(hol);
        db.Notifications.Add(infoNotif);
        await db.SaveChangesAsync();

        var owner = BuildPrincipal("Owner", RolePermissions.Owner);
        var controller = new NotificationsController(notifSvc, db, actionSvc)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { User = owner }
            }
        };

        var beforeRes = Assert.IsType<OkObjectResult>(await controller.GetActionCenter());
        var beforeDto = Assert.IsType<ActionCenterResponseDto>(beforeRes.Value);
        Assert.Equal(2, beforeDto.TotalActionableCount);

        // Attempt to dismiss persistent holiday item -> 400 BadRequest
        var badDismiss = await controller.DismissNotification($"holiday-{hol.Id}-{todayEat:yyyyMMdd}");
        Assert.IsType<BadRequestObjectResult>(badDismiss);

        // Dismiss non-persistent info notification -> 200 OK & removed from inbox
        var okDismiss = await controller.DismissNotification($"notif-{infoNotif.Id}");
        Assert.IsType<OkObjectResult>(okDismiss);

        var afterRes = Assert.IsType<OkObjectResult>(await controller.GetActionCenter());
        var afterDto = Assert.IsType<ActionCenterResponseDto>(afterRes.Value);
        Assert.Equal(1, afterDto.TotalActionableCount);
        Assert.Single(afterDto.Items);
        Assert.Equal(ActionCenterCategory.HolidayTargets, afterDto.Items[0].Category);
    }
}
