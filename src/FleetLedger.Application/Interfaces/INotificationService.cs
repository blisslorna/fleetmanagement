using System.Collections.Generic;
using System.Threading.Tasks;
using FleetLedger.Application.DTOs;
using FleetLedger.Domain.Entities;

namespace FleetLedger.Application.Interfaces;

public interface INotificationService
{
    Task<IReadOnlyList<NotificationItemDto>> GetNotificationsAsync(bool unreadOnly = false);
    Task<NotificationSummaryDto> GetSummaryAsync();
    Task MarkAsReadAsync(int notificationId);
    Task MarkAllAsReadAsync();
    Task RefreshSystemAlertsAsync();

    /// <summary>
    /// Creates an immediate owner review notification for a specific bank transaction
    /// that could not be automatically reconciled.
    /// </summary>
    Task CreateReviewNotificationAsync(BankTransaction transaction, string reason);
}
