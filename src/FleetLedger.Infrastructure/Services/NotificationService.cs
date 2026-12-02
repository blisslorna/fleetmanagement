using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Data;

namespace FleetLedger.Infrastructure.Services;

public class NotificationService(FleetLedgerDbContext dbContext, IAppLogger logger) : INotificationService
{
    private readonly FleetLedgerDbContext _dbContext = dbContext;
    private readonly IAppLogger _logger = logger;

    public async Task<IReadOnlyList<NotificationItemDto>> GetNotificationsAsync(bool unreadOnly = false)
    {
        var query = _dbContext.Notifications.AsNoTracking();
        if (unreadOnly)
        {
            query = query.Where(n => !n.IsRead);
        }

        var list = await query
            .OrderByDescending(n => n.CreatedAt)
            .Take(100)
            .ToListAsync();

        return [.. list.Select(MapToDto)];
    }

    public async Task<NotificationSummaryDto> GetSummaryAsync()
    {
        var unread = await _dbContext.Notifications
            .AsNoTracking()
            .Where(n => !n.IsRead)
            .ToListAsync();

        return new NotificationSummaryDto
        {
            TotalUnreadCount = unread.Count,
            CriticalCount = unread.Count(n => n.Severity == NotificationSeverity.Danger),
            WarningCount = unread.Count(n => n.Severity == NotificationSeverity.Warning),
            InfoCount = unread.Count(n => n.Severity == NotificationSeverity.Info || n.Severity == NotificationSeverity.Success)
        };
    }

    public async Task MarkAsReadAsync(int notificationId)
    {
        var notif = await _dbContext.Notifications.FindAsync(notificationId);
        if (notif != null && !notif.IsRead)
        {
            notif.IsRead = true;
            notif.UpdatedAt = DateTime.UtcNow;
            await _dbContext.SaveChangesAsync();
        }
    }

    public async Task MarkAllAsReadAsync()
    {
        var unread = await _dbContext.Notifications.Where(n => !n.IsRead).ToListAsync();
        if (unread.Count > 0)
        {
            foreach (var n in unread)
            {
                n.IsRead = true;
                n.UpdatedAt = DateTime.UtcNow;
            }
            await _dbContext.SaveChangesAsync();
        }
    }

    public async Task RefreshSystemAlertsAsync()
    {
        try
        {
            var now = DateTime.UtcNow;
            var today = now.Date;

            // Fetch alert warning days setting (default 30)
            int warningDays = 30;
            var setting = await _dbContext.SystemSettings
                .AsNoTracking()
                .FirstOrDefaultAsync(s => s.SettingKey == "DocumentExpiryWarningDays");

            if (setting != null && int.TryParse(setting.SettingValue, out int parsed))
            {
                warningDays = parsed;
            }

            var alertHorizon = today.AddDays(warningDays);

            // 1. Scan Vehicle Documents
            var documents = await _dbContext.VehicleDocuments
                .Include(d => d.Vehicle)
                .AsNoTracking()
                .Where(d => d.ExpiryDate <= alertHorizon)
                .ToListAsync();

            foreach (var doc in documents)
            {
                int daysLeft = (doc.ExpiryDate.Date - today).Days;
                bool isExpired = daysLeft < 0;
                string regNo = doc.Vehicle?.RegistrationNumber ?? "Fleet Vehicle";
                
                string title;
                string msg;
                NotificationSeverity severity;

                if (isExpired)
                {
                    title = $"EXPIRED: {doc.DocumentName} ({regNo})";
                    msg = $"{doc.DocumentName} for {regNo} expired on {doc.ExpiryDate:yyyy-MM-dd} ({Math.Abs(daysLeft)} days ago). Operation without valid documentation incurs police impoundment risks.";
                    severity = NotificationSeverity.Danger;
                }
                else if (daysLeft == 0)
                {
                    title = $"EXPIRES TODAY: {doc.DocumentName} ({regNo})";
                    msg = $"{doc.DocumentName} for {regNo} expires TODAY ({doc.ExpiryDate:yyyy-MM-dd}). Renew immediately to avoid vehicle impoundment.";
                    severity = NotificationSeverity.Danger;
                }
                else if (daysLeft <= 2)
                {
                    title = $"CRITICAL (2 Days): {doc.DocumentName} ({regNo})";
                    msg = $"{doc.DocumentName} for {regNo} expires in {daysLeft} day{(daysLeft == 1 ? "" : "s")} ({doc.ExpiryDate:yyyy-MM-dd}). Immediate renewal required.";
                    severity = NotificationSeverity.Warning;
                }
                else if (daysLeft <= 14)
                {
                    title = $"Expiring Soon: {doc.DocumentName} ({regNo})";
                    msg = $"{doc.DocumentName} for {regNo} expires in {daysLeft} days ({doc.ExpiryDate:yyyy-MM-dd}). Schedule renewal soon.";
                    severity = NotificationSeverity.Warning;
                }
                else
                {
                    title = $"Upcoming Expiry: {doc.DocumentName} ({regNo})";
                    msg = $"{doc.DocumentName} for {regNo} expires in {daysLeft} days ({doc.ExpiryDate:yyyy-MM-dd}).";
                    severity = NotificationSeverity.Info;
                }

                await UpsertNotificationAsync(
                    title,
                    msg,
                    NotificationType.DocumentExpiry,
                    severity,
                    "VehicleDocument",
                    doc.Id,
                    doc.ExpiryDate);
            }

            // 1b. Scan Driver Compliance Documents
            var driverDocuments = await _dbContext.DriverComplianceRecords
                .Include(d => d.Driver)
                .AsNoTracking()
                .Where(d => d.ExpiryDate != null && d.ExpiryDate.Value <= alertHorizon)
                .ToListAsync();

            foreach (var doc in driverDocuments)
            {
                var expDate = doc.ExpiryDate!.Value;
                int daysLeft = (expDate.Date - today).Days;
                bool isExpired = daysLeft < 0;
                string driverName = doc.Driver?.FullName ?? "Fleet Driver";

                string title;
                string msg;
                NotificationSeverity severity;

                if (isExpired)
                {
                    title = $"EXPIRED: {doc.DocumentType} ({driverName})";
                    msg = $"{doc.DocumentType} for driver {driverName} expired on {expDate:yyyy-MM-dd} ({Math.Abs(daysLeft)} days ago). Driving without valid credentials incurs regulatory penalties.";
                    severity = NotificationSeverity.Danger;
                }
                else if (daysLeft == 0)
                {
                    title = $"EXPIRES TODAY: {doc.DocumentType} ({driverName})";
                    msg = $"{doc.DocumentType} for driver {driverName} expires TODAY ({expDate:yyyy-MM-dd}). Renew immediately.";
                    severity = NotificationSeverity.Danger;
                }
                else if (daysLeft <= 2)
                {
                    title = $"CRITICAL (2 Days): {doc.DocumentType} ({driverName})";
                    msg = $"{doc.DocumentType} for driver {driverName} expires in {daysLeft} day{(daysLeft == 1 ? "" : "s")} ({expDate:yyyy-MM-dd}). Immediate renewal required.";
                    severity = NotificationSeverity.Warning;
                }
                else if (daysLeft <= 14)
                {
                    title = $"Expiring Soon: {doc.DocumentType} ({driverName})";
                    msg = $"{doc.DocumentType} for driver {driverName} expires in {daysLeft} days ({expDate:yyyy-MM-dd}). Schedule renewal soon.";
                    severity = NotificationSeverity.Warning;
                }
                else
                {
                    title = $"Upcoming Expiry: {doc.DocumentType} ({driverName})";
                    msg = $"{doc.DocumentType} for driver {driverName} expires in {daysLeft} days ({expDate:yyyy-MM-dd}).";
                    severity = NotificationSeverity.Info;
                }

                await UpsertNotificationAsync(
                    title,
                    msg,
                    NotificationType.DocumentExpiry,
                    severity,
                    "DriverDocument",
                    doc.Id,
                    expDate);
            }

            // 2. Scan Overdue Maintenance
            var overdueVehicles = await _dbContext.Vehicles
                .AsNoTracking()
                .Where(v => v.Status == VehicleStatus.Active || v.Status == VehicleStatus.UnderMaintenance)
                .ToListAsync();

            foreach (var veh in overdueVehicles)
            {
                // Standard service interval: every 10,000 km
                int lastServiceOdo = 0;
                var lastService = await _dbContext.MaintenanceRecords
                    .AsNoTracking()
                    .Where(m => m.VehicleId == veh.Id && m.Status == MaintenanceStatus.Completed)
                    .OrderByDescending(m => m.Mileage)
                    .FirstOrDefaultAsync();

                if (lastService != null)
                {
                    lastServiceOdo = lastService.Mileage;
                }

                int kmSinceLast = veh.CurrentMileage - lastServiceOdo;
                if (kmSinceLast >= 10000)
                {
                    string title = $"Maintenance Overdue: {veh.RegistrationNumber}";
                    string msg = $"{veh.RegistrationNumber} ({veh.Make} {veh.Model}) has traveled {kmSinceLast:N0} km since its last service (Current Odometer: {veh.CurrentMileage:N0} km). Service recommended.";

                    await UpsertNotificationAsync(
                        title,
                        msg,
                        NotificationType.MaintenanceDue,
                        NotificationSeverity.Warning,
                        "Vehicle",
                        veh.Id,
                        null);
                }
            }

            // 3. Scan Unreconciled Transactions flagged NeedsReview
            var reviewTransactions = await _dbContext.BankTransactions
                .AsNoTracking()
                .Where(bt => bt.Status == BankTransactionStatus.NeedsReview)
                .Take(20)
                .ToListAsync();

            foreach (var tx in reviewTransactions)
            {
                string title = $"Reconciliation Review: {tx.DepositorName} (KES {tx.Amount:N2})";
                string msg = $"Bank credit on {tx.TransactionDate:yyyy-MM-dd} requires owner confirmation ({tx.ReviewReason}).";

                await UpsertNotificationAsync(
                    title,
                    msg,
                    NotificationType.UnmatchedTransaction,
                    NotificationSeverity.Warning,
                    "BankTransaction",
                    tx.Id,
                    null);
            }

            // 4. Scan Severely Underpaid Remittances (> 3 days past)
            var severeUnderpaid = await _dbContext.DailyRemittances
                .Include(r => r.Vehicle)
                .AsNoTracking()
                .Where(r => r.RemittanceDate < today.AddDays(-2) &&
                            (r.Status == DailyRemittanceStatus.Underpaid || r.Status == DailyRemittanceStatus.Pending) &&
                            r.Status != DailyRemittanceStatus.Exempted)
                .Take(20)
                .ToListAsync();

            foreach (var rem in severeUnderpaid)
            {
                decimal shortfall = rem.ExpectedAmount - rem.CachedAllocatedAmount;
                if (shortfall > 0)
                {
                    string regNo = rem.Vehicle?.RegistrationNumber ?? "Vehicle";
                    string title = $"Unsettled Arrears: {regNo} ({rem.RemittanceDate:yyyy-MM-dd})";
                    string msg = $"{regNo} has an unsettled deficit of KES {shortfall:N2} from {rem.RemittanceDate:yyyy-MM-dd}.";

                    await UpsertNotificationAsync(
                        title,
                        msg,
                        NotificationType.OutstandingRemittance,
                        NotificationSeverity.Danger,
                        "DailyRemittance",
                        rem.Id,
                        rem.RemittanceDate);
                }
            }

            await _dbContext.SaveChangesAsync();
            _logger.LogInfo("System alerts refreshed successfully.", "Notification", "RefreshAlerts");
        }
        catch (Exception ex)
        {
            _logger.LogError($"Alert refresh failed: {ex.Message}", ex, "Notification", "RefreshAlerts");
        }
    }

    private async Task UpsertNotificationAsync(
        string title,
        string message,
        NotificationType type,
        NotificationSeverity severity,
        string entityType,
        int entityId,
        DateTime? dueDate)
    {
        // Check if an existing notification exists with this title/entity to avoid duplication
        var existing = await _dbContext.Notifications
            .FirstOrDefaultAsync(n => n.RelatedEntity == entityType &&
                                      n.RelatedEntityId == entityId &&
                                      n.NotificationType == type);

        if (existing == null)
        {
            _dbContext.Notifications.Add(new Notification
            {
                Title = title,
                Message = message,
                NotificationType = type,
                Severity = severity,
                RelatedEntity = entityType,
                RelatedEntityId = entityId,
                DueDate = dueDate,
                IsRead = false,
                CreatedAt = DateTime.UtcNow
            });
        }
        else
        {
            // If already read but title or severity escalated to Danger, re-alert
            if (existing.Severity != severity && severity == NotificationSeverity.Danger)
            {
                existing.Severity = severity;
                existing.Title = title;
                existing.Message = message;
                existing.IsRead = false;
                existing.UpdatedAt = DateTime.UtcNow;
            }
        }
    }

    public async Task CreateReviewNotificationAsync(BankTransaction transaction, string reason)
    {
        try
        {
            string title = $"Payment Requires Review: {transaction.DepositorName} (KES {transaction.Amount:N2})";
            string msg = $"Bank credit of KES {transaction.Amount:N2} received on {transaction.TransactionDate:dd MMM yyyy} from '{transaction.OriginalDepositorName ?? transaction.DepositorName}' could not be automatically reconciled.\n\nReason: {reason}";

            await UpsertNotificationAsync(
                title: title,
                message: msg,
                type: NotificationType.UnmatchedTransaction,
                severity: NotificationSeverity.Warning,
                entityType: "BankTransaction",
                entityId: transaction.Id,
                dueDate: null);

            await _dbContext.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError($"Failed to create review notification for transaction {transaction.Id}: {ex.Message}", ex, "Notification", "CreateReviewNotification");
        }
    }

    private static NotificationItemDto MapToDto(Notification entity)
    {
        return new NotificationItemDto
        {
            Id = entity.Id,
            Title = entity.Title,
            Message = entity.Message,
            NotificationType = entity.NotificationType,
            Severity = entity.Severity,
            RelatedEntity = entity.RelatedEntity,
            RelatedEntityId = entity.RelatedEntityId,
            IsRead = entity.IsRead,
            DueDate = entity.DueDate,
            CreatedAt = entity.CreatedAt,
            DeduplicationKey = $"{entity.NotificationType}:{entity.RelatedEntity}:{entity.RelatedEntityId}"
        };
    }
}
