using System;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Xunit;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Infrastructure.Services;

namespace FleetLedger.Tests;

public class NotificationServiceTests
{
    private static FleetLedgerDbContext CreateInMemoryDbContext(string dbName)
    {
        var options = new DbContextOptionsBuilder<FleetLedgerDbContext>()
            .UseInMemoryDatabase(databaseName: dbName)
            .Options;
        return new FleetLedgerDbContext(options);
    }

    private class NullLogger : IAppLogger
    {
        public void LogInfo(string message, string service = "System", string operation = "General", string? performedBy = null) { }
        public void LogWarning(string message, string service = "System", string operation = "General", string? performedBy = null) { }
        public void LogError(string message, Exception? exception = null, string service = "System", string operation = "General", string? performedBy = null) { }
        public void LogCritical(string message, Exception? exception = null, string service = "System", string operation = "General", string? performedBy = null) { }
    }

    [Fact]
    public async Task RefreshSystemAlerts_GeneratesDocumentExpiryAndMaintenanceAlerts_WithDeduplication()
    {
        // Arrange
        using var context = CreateInMemoryDbContext("NotifAlertsTestDb");
        var logger = new NullLogger();
        var notifService = new NotificationService(context, logger);

        var vehicle = new Vehicle
        {
            Id = 1,
            RegistrationNumber = "KBZ789C",
            Make = "Toyota",
            Model = "HiAce",
            Year = 2021,
            Capacity = 14,
            CurrentMileage = 25000,
            Status = VehicleStatus.Active,
            CreatedAt = DateTime.UtcNow
        };
        context.Vehicles.Add(vehicle);

        // Document 1: Expired
        context.VehicleDocuments.Add(new VehicleDocument
        {
            Id = 1,
            VehicleId = 1,
            DocumentType = DocumentType.SpeedGovernor,
            DocumentName = "Speed Governor Cert",
            ExpiryDate = DateTime.UtcNow.Date.AddDays(-5),
            CreatedAt = DateTime.UtcNow
        });

        // Document 2: Expiring in 10 days
        context.VehicleDocuments.Add(new VehicleDocument
        {
            Id = 2,
            VehicleId = 1,
            DocumentType = DocumentType.Insurance,
            DocumentName = "Insurance Cover",
            ExpiryDate = DateTime.UtcNow.Date.AddDays(10),
            CreatedAt = DateTime.UtcNow
        });

        // Maintenance record at 10,000 km (current is 25,000, so diff = 15,000 km > 10,000 km threshold)
        context.MaintenanceRecords.Add(new MaintenanceRecord
        {
            Id = 1,
            VehicleId = 1,
            ServiceDate = DateTime.UtcNow.AddMonths(-3),
            MaintenanceType = MaintenanceType.OilChange,
            Mileage = 10000,
            Cost = 5000m,
            Status = MaintenanceStatus.Completed,
            CreatedAt = DateTime.UtcNow
        });

        await context.SaveChangesAsync();

        // Act 1: Initial refresh
        await notifService.RefreshSystemAlertsAsync();

        // Assert 1
        var notifications = await notifService.GetNotificationsAsync();
        Assert.Equal(3, notifications.Count);

        var expiredDocNotif = Assert.Single(notifications, n => n.Title.StartsWith("EXPIRED:"));
        Assert.Equal(NotificationSeverity.Danger, expiredDocNotif.Severity);

        var expiringDocNotif = Assert.Single(notifications, n => n.Title.StartsWith("Expiring Soon:"));
        Assert.Equal(NotificationSeverity.Warning, expiringDocNotif.Severity);

        var maintNotif = Assert.Single(notifications, n => n.NotificationType == NotificationType.MaintenanceDue);
        Assert.Equal(NotificationSeverity.Warning, maintNotif.Severity);

        // Act 2: Refresh again (verifying deduplication: no duplicate rows should be inserted)
        await notifService.RefreshSystemAlertsAsync();

        var notificationsAfterSecondRun = await notifService.GetNotificationsAsync();
        Assert.Equal(3, notificationsAfterSecondRun.Count);
    }

    [Fact]
    public async Task ReadAndSummary_CalculatesAndUpdatesAccurately()
    {
        // Arrange
        using var context = CreateInMemoryDbContext("NotifReadSummaryDb");
        var logger = new NullLogger();
        var notifService = new NotificationService(context, logger);

        context.Notifications.Add(new Notification
        {
            Id = 101,
            Title = "Alert 1",
            Message = "Msg 1",
            Severity = NotificationSeverity.Danger,
            NotificationType = NotificationType.DocumentExpiry,
            IsRead = false,
            CreatedAt = DateTime.UtcNow
        });

        context.Notifications.Add(new Notification
        {
            Id = 102,
            Title = "Alert 2",
            Message = "Msg 2",
            Severity = NotificationSeverity.Warning,
            NotificationType = NotificationType.MaintenanceDue,
            IsRead = false,
            CreatedAt = DateTime.UtcNow
        });

        context.Notifications.Add(new Notification
        {
            Id = 103,
            Title = "Alert 3",
            Message = "Msg 3",
            Severity = NotificationSeverity.Info,
            NotificationType = NotificationType.System,
            IsRead = false,
            CreatedAt = DateTime.UtcNow
        });

        await context.SaveChangesAsync();

        // Act 1: Check summary
        var summary = await notifService.GetSummaryAsync();
        Assert.Equal(3, summary.TotalUnreadCount);
        Assert.Equal(1, summary.CriticalCount);
        Assert.Equal(1, summary.WarningCount);
        Assert.Equal(1, summary.InfoCount);

        // Act 2: Mark one as read
        await notifService.MarkAsReadAsync(101);
        var summaryAfterOneRead = await notifService.GetSummaryAsync();
        Assert.Equal(2, summaryAfterOneRead.TotalUnreadCount);
        Assert.Equal(0, summaryAfterOneRead.CriticalCount);

        // Act 3: Mark all as read
        await notifService.MarkAllAsReadAsync();
        var summaryAfterAllRead = await notifService.GetSummaryAsync();
        Assert.Equal(0, summaryAfterAllRead.TotalUnreadCount);
    }
}
