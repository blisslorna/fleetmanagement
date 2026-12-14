using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Xunit;
using FleetLedger.Application.Common;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Common;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Infrastructure.Services;
using FleetLedger.Web.Controllers.Api;

namespace FleetLedger.Tests;

public class Batch4SignalRAndUiCleanupTests
{
    private sealed class RecordingFleetPushService : IFleetPushService
    {
        public int DashboardCount { get; private set; }
        public int RemittanceCount { get; private set; }
        public int BankReconCount { get; private set; }
        public int MaintenanceCount { get; private set; }
        public int ExpenseCount { get; private set; }
        public List<int> NotificationBadgeCounts { get; } = new();

        public Task PushDashboardUpdateAsync() { DashboardCount++; return Task.CompletedTask; }
        public Task PushRemittanceUpdateAsync() { RemittanceCount++; return Task.CompletedTask; }
        public Task PushBankReconUpdateAsync() { BankReconCount++; return Task.CompletedTask; }
        public Task PushMaintenanceUpdateAsync() { MaintenanceCount++; return Task.CompletedTask; }
        public Task PushExpenseUpdateAsync() { ExpenseCount++; return Task.CompletedTask; }
        public Task PushNotificationBadgeAsync(int unreadCount) { NotificationBadgeCounts.Add(unreadCount); return Task.CompletedTask; }
        public Task PushNotificationItemAsync(string title, string message, string severity) => Task.CompletedTask;
    }

    private sealed class StubMaintenanceService : IMaintenanceService
    {
        public Task<MaintenanceRecordDto> CreateMaintenanceAsync(CreateMaintenanceDto dto) => Task.FromResult(new MaintenanceRecordDto(
            Id: 10, VehicleId: dto.VehicleId, VehicleRegistration: "KDA 100A",
            ServiceDate: dto.ServiceDate, MaintenanceType: dto.MaintenanceType,
            Description: dto.Description, Mileage: dto.Mileage, Cost: dto.Cost,
            Garage: dto.Garage, NextServiceDate: dto.NextServiceDate,
            NextServiceMileage: dto.NextServiceMileage, Status: dto.InitialStatus,
            CompletedDate: null, InvoiceNumber: dto.InvoiceNumber,
            TechnicianNotes: dto.TechnicianNotes, Notes: dto.Notes,
            ExpenseId: null, CreatedAt: DateTime.UtcNow));
        public Task<MaintenanceRecordDto> UpdateMaintenanceAsync(UpdateMaintenanceDto dto) => throw new NotImplementedException();
        public Task<bool> TransitionStatusAsync(int maintenanceId, MaintenanceStatus newStatus, string? reason = null) => Task.FromResult(true);
        public Task<bool> CancelMaintenanceAsync(int maintenanceId, string reason) => Task.FromResult(true);
        public Task<MaintenanceRecordDto?> GetMaintenanceByIdAsync(int id) => Task.FromResult<MaintenanceRecordDto?>(null);
        public Task<IReadOnlyList<MaintenanceRecordDto>> GetMaintenanceRecordsAsync(MaintenanceFilterDto filter) => Task.FromResult<IReadOnlyList<MaintenanceRecordDto>>(Array.Empty<MaintenanceRecordDto>());
        public Task<IReadOnlyList<MaintenanceAlertDto>> GetOverdueMaintenanceAlertsAsync() => Task.FromResult<IReadOnlyList<MaintenanceAlertDto>>(Array.Empty<MaintenanceAlertDto>());
        public Task<IReadOnlyList<UnifiedServiceDowntimeDto>> GetUnifiedFeedAsync(int? vehicleId = null, string? category = null, string? status = null, string? search = null) => Task.FromResult<IReadOnlyList<UnifiedServiceDowntimeDto>>(Array.Empty<UnifiedServiceDowntimeDto>());
        public Task<UnifiedServiceDowntimeDto?> GetUnifiedDowntimeByIdAsync(int downtimeId) => Task.FromResult<UnifiedServiceDowntimeDto?>(null);
        public Task<UnifiedServiceDowntimeDto> CreateDowntimeAsync(CreateDowntimeDto dto) => throw new NotImplementedException();
        public Task<UnifiedServiceDowntimeDto> UpdateDowntimeAsync(UpdateDowntimeDto dto) => throw new NotImplementedException();
        public Task<bool> TransitionDowntimeStatusAsync(int downtimeId, string newStatus, string? reason = null) => Task.FromResult(true);
    }

    private sealed class StubExpenseService : IExpenseService
    {
        public Task<Result<ExpenseDto>> RecordExpenseAsync(CreateExpenseDto dto) => Task.FromResult(Result<ExpenseDto>.Success(new ExpenseDto(
            Id: 42, Scope: dto.Scope, VehicleId: dto.VehicleId, VehicleRegistration: null,
            Category: dto.Category, Amount: dto.Amount, ExpenseDate: dto.ExpenseDate,
            Description: dto.Description, PaymentMethod: dto.PaymentMethod,
            Supplier: dto.Supplier, Reference: dto.Reference, ReceiptPath: dto.ReceiptPath,
            Notes: dto.Notes, Status: ExpenseStatus.Active, VoidReason: null, VoidedBy: null,
            VoidedAt: null, OdometerReading: null, FuelLitres: null, PricePerLitre: null,
            MaintenanceRecordId: null, CreatedAt: DateTime.UtcNow, IsCreditSettled: true, AllocationGroupId: null)));
        public Task<Result<SplitExpenseResultDto>> RecordSplitExpenseAsync(CreateSplitExpenseDto dto) => throw new NotImplementedException();
        public Task<Result<ExpenseDto>> UpdateExpenseAsync(UpdateExpenseDto dto) => throw new NotImplementedException();
        public Task<Result> VoidExpenseAsync(VoidExpenseDto dto) => Task.FromResult(Result.Success());
        public Task<Result<ExpenseDto>> SettleCreditExpenseAsync(SettleCreditExpenseDto dto) => throw new NotImplementedException();
        public Task<Result<ExpenseDto>> GetExpenseByIdAsync(int id) => throw new NotImplementedException();
        public Task<IReadOnlyList<ExpenseDto>> GetExpensesAsync(ExpenseFilterDto filter) => Task.FromResult<IReadOnlyList<ExpenseDto>>(Array.Empty<ExpenseDto>());
        public Task<ExpenseSummaryDto> GetExpenseSummaryAsync(DateTime startDate, DateTime endDate, int? vehicleId = null) => throw new NotImplementedException();
    }

    private sealed class StubNotificationService : INotificationService
    {
        public Task<IReadOnlyList<NotificationItemDto>> GetNotificationsAsync(bool unreadOnly = false) => Task.FromResult<IReadOnlyList<NotificationItemDto>>(Array.Empty<NotificationItemDto>());
        public Task<NotificationSummaryDto> GetSummaryAsync() => Task.FromResult(new NotificationSummaryDto());
        public Task MarkAsReadAsync(int notificationId) => Task.CompletedTask;
        public Task MarkAllAsReadAsync() => Task.CompletedTask;
        public Task RefreshSystemAlertsAsync() => Task.CompletedTask;
        public Task CreateReviewNotificationAsync(BankTransaction transaction, string reason) => Task.CompletedTask;
    }

    private static FleetLedgerDbContext CreateInMemoryContext(string dbName)
    {
        var options = new DbContextOptionsBuilder<FleetLedgerDbContext>()
            .UseInMemoryDatabase(dbName)
            .Options;
        return new FleetLedgerDbContext(options);
    }

    private static string ResolveWebRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var candidate = Path.Combine(dir.FullName, "src", "FleetLedger.Web");
            if (Directory.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate src/FleetLedger.Web.");
    }

    [Fact]
    public async Task MaintenanceController_Create_PushesMaintenanceAndDashboardUpdates()
    {
        var push = new RecordingFleetPushService();
        var controller = new MaintenanceController(new StubMaintenanceService(), push);

        var result = await controller.Create(new CreateMaintenanceDto(
            VehicleId: 1,
            ServiceDate: BusinessTime.GetCurrentBusinessDateEat(),
            MaintenanceType: MaintenanceType.OilChange,
            Description: "10,000 km service",
            Mileage: 50000,
            Cost: 4500m,
            Garage: "Nairobi Motors"));

        Assert.IsType<OkObjectResult>(result);
        Assert.Equal(1, push.MaintenanceCount);
        Assert.Equal(1, push.DashboardCount);
    }

    [Fact]
    public async Task ExpensesController_RecordExpense_PushesExpenseAndDashboardUpdates()
    {
        var push = new RecordingFleetPushService();
        var controller = new ExpensesController(new StubExpenseService(), null!, push);

        var result = await controller.RecordExpense(new CreateExpenseDto(
            Scope: ExpenseScope.FleetGeneral,
            VehicleId: null,
            Category: ExpenseCategory.RentAndUtilities,
            Amount: 12000m,
            ExpenseDate: BusinessTime.GetCurrentBusinessDateEat(),
            Description: "Monthly depot rent",
            PaymentMethod: "Bank",
            Supplier: "Yard Landlord",
            Reference: "INV-001"));

        Assert.IsType<OkObjectResult>(result);
        Assert.Equal(1, push.ExpenseCount);
        Assert.Equal(1, push.DashboardCount);
    }

    [Fact]
    public async Task NotificationsController_MarkAllRead_PushesNotificationBadgeUpdate()
    {
        using var db = CreateInMemoryContext(nameof(NotificationsController_MarkAllRead_PushesNotificationBadgeUpdate));
        var push = new RecordingFleetPushService();
        var httpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext
        {
            User = new System.Security.Claims.ClaimsPrincipal(
                new System.Security.Claims.ClaimsIdentity(
                    new[] { new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Role, "Owner") },
                    "Test"))
        };
        var controller = new NotificationsController(new StubNotificationService(), db, null, push)
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext }
        };

        var result = await controller.MarkAllRead();

        Assert.IsType<OkObjectResult>(result);
        Assert.Single(push.NotificationBadgeCounts);
        Assert.Equal(0, push.NotificationBadgeCounts[0]);
    }

    [Fact]
    public async Task DashboardService_GetDashboardSummaryAsync_IsStrictlyReadOnly_DoesNotMutateRemittance()
    {
        var dbName = nameof(DashboardService_GetDashboardSummaryAsync_IsStrictlyReadOnly_DoesNotMutateRemittance);
        var todayEat = BusinessTime.GetCurrentBusinessDateEat();

        using (var seed = CreateInMemoryContext(dbName))
        {
            var vehicle = new Vehicle
            {
                Id = 1,
                RegistrationNumber = "KDA 101B",
                Make = "Toyota",
                Model = "HiAce",
                Year = 2020,
                Status = VehicleStatus.Active
            };
            seed.Vehicles.Add(vehicle);
            // Intentionally set ExpectedAmount = 0 on a Pending row without Exemption —
            // a read-only GET summary must NEVER mutate this row in the database.
            seed.DailyRemittances.Add(new DailyRemittance
            {
                Id = 1,
                VehicleId = 1,
                RemittanceDate = todayEat,
                ExpectedAmount = 0m,
                Status = DailyRemittanceStatus.Pending
            });
            await seed.SaveChangesAsync();
        }

        using (var readDb = CreateInMemoryContext(dbName))
        {
            var svc = new DashboardService(readDb);
            var summary = await svc.GetDashboardSummaryAsync();
            Assert.NotNull(summary);
            Assert.False(readDb.ChangeTracker.HasChanges());
        }

        using (var verifyDb = CreateInMemoryContext(dbName))
        {
            var persisted = await verifyDb.DailyRemittances.SingleAsync(r => r.Id == 1);
            Assert.Equal(0m, persisted.ExpectedAmount);
        }
    }

    [Fact]
    public void FrontendCleanup_DeadChartJsRemoved_ModulesAndSplitPartialsExist()
    {
        string webRoot = ResolveWebRoot();
        string indexHtml = File.ReadAllText(Path.Combine(webRoot, "Views", "Home", "Index.cshtml"));
        string modalsHtml = File.ReadAllText(Path.Combine(webRoot, "Views", "Home", "Partials", "_ModalsPartial.cshtml"));
        string viewsOrchestrator = File.ReadAllText(Path.Combine(webRoot, "Views", "Home", "Partials", "_ViewsPartial.cshtml"));

        // Dead Chart.js CDN and script removed
        Assert.DoesNotContain("chart.umd.min.js", indexHtml, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("/js/charts.js", indexHtml, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(Path.Combine(webRoot, "wwwroot", "js", "charts.js")));
        Assert.False(File.Exists(Path.Combine(webRoot, "Views", "Home", "Partials", "_MobileNavPartial.cshtml")));

        // Extracted JS modules registered in Index.cshtml and present on disk
        Assert.Contains("/js/modules/admin.js", indexHtml, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("/js/modules/accounting.js", indexHtml, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(Path.Combine(webRoot, "wwwroot", "js", "modules", "admin.js")));
        Assert.True(File.Exists(Path.Combine(webRoot, "wwwroot", "js", "modules", "accounting.js")));

        // Unreachable restore-backup-modal and superseded view-notifications removed
        Assert.DoesNotContain("id=\"restore-backup-modal\"", modalsHtml, StringComparison.OrdinalIgnoreCase);

        // Split view partials exist and are referenced by _ViewsPartial.cshtml
        string[] expectedPartials =
        [
            "_DashboardAndFleetViews.cshtml",
            "_FinancialAndOpsViews.cshtml",
            "_AdminAndConfigViews.cshtml",
            "_AccountingViews.cshtml"
        ];
        foreach (string partial in expectedPartials)
        {
            string fullPath = Path.Combine(webRoot, "Views", "Home", "Partials", "Views", partial);
            Assert.True(File.Exists(fullPath), $"Missing split view partial: {partial}");
            string partialName = Path.GetFileNameWithoutExtension(partial);
            Assert.Contains($"Partials/Views/{partialName}", viewsOrchestrator, StringComparison.Ordinal);
            Assert.DoesNotContain("id=\"view-notifications\"", File.ReadAllText(fullPath), StringComparison.OrdinalIgnoreCase);
        }
    }
}
