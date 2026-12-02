using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.Input;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Enums;

namespace FleetLedger.WPF.ViewModels;

public class NotificationsViewModel : ViewModelBase
{
    private readonly INotificationService _notificationService;
    private readonly IAppLogger _logger;
    private readonly Action<string>? _navigationCallback;

    private ObservableCollection<NotificationItemDto> _allNotifications = [];
    private ObservableCollection<NotificationItemDto> _filteredNotifications = [];
    public ObservableCollection<NotificationItemDto> FilteredNotifications
    {
        get => _filteredNotifications;
        set => SetProperty(ref _filteredNotifications, value);
    }

    private NotificationItemDto? _selectedNotification;
    public NotificationItemDto? SelectedNotification
    {
        get => _selectedNotification;
        set => SetProperty(ref _selectedNotification, value);
    }

    private NotificationSummaryDto _summary = new();
    public NotificationSummaryDto Summary
    {
        get => _summary;
        set => SetProperty(ref _summary, value);
    }

    private string _selectedFilter = "All";
    public string SelectedFilter
    {
        get => _selectedFilter;
        set
        {
            if (SetProperty(ref _selectedFilter, value))
            {
                ApplyFilter();
            }
        }
    }

    // Commands
    public IAsyncRelayCommand LoadNotificationsCommand { get; }
    public IAsyncRelayCommand<NotificationItemDto> MarkAsReadCommand { get; }
    public IAsyncRelayCommand MarkAllAsReadCommand { get; }
    public IAsyncRelayCommand RefreshAlertsCommand { get; }
    public IRelayCommand<NotificationItemDto> NavigateToRelatedCommand { get; }

    public NotificationsViewModel(
        INotificationService notificationService,
        IAppLogger logger,
        Action<string>? navigationCallback = null)
    {
        _notificationService = notificationService;
        _logger = logger;
        _navigationCallback = navigationCallback;

        LoadNotificationsCommand = new AsyncRelayCommand(ExecuteLoadNotificationsAsync);
        MarkAsReadCommand = new AsyncRelayCommand<NotificationItemDto>(ExecuteMarkAsReadAsync);
        MarkAllAsReadCommand = new AsyncRelayCommand(ExecuteMarkAllAsReadAsync);
        RefreshAlertsCommand = new AsyncRelayCommand(ExecuteRefreshAlertsAsync);
        NavigateToRelatedCommand = new RelayCommand<NotificationItemDto>(ExecuteNavigateToRelated);
    }

    public async Task InitializeAsync()
    {
        await ExecuteLoadNotificationsAsync();
    }

    private async Task ExecuteLoadNotificationsAsync()
    {
        IsBusy = true;
        try
        {
            var list = await _notificationService.GetNotificationsAsync(unreadOnly: false);
            _allNotifications = [.. list];
            Summary = await _notificationService.GetSummaryAsync();
            ApplyFilter();
            StatusMessage = $"Alerts updated: {Summary.TotalUnreadCount} unread.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed to load notifications: {ex.Message}";
            _logger.LogError(StatusMessage, ex, "Notification", "Load");
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task ExecuteRefreshAlertsAsync()
    {
        IsBusy = true;
        try
        {
            await _notificationService.RefreshSystemAlertsAsync();
            await ExecuteLoadNotificationsAsync();
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task ExecuteMarkAsReadAsync(NotificationItemDto? item)
    {
        if (item == null || item.IsRead) return;

        try
        {
            await _notificationService.MarkAsReadAsync(item.Id);
            item.IsRead = true;
            Summary = await _notificationService.GetSummaryAsync();
            ApplyFilter();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Error: {ex.Message}";
        }
    }

    private async Task ExecuteMarkAllAsReadAsync()
    {
        try
        {
            await _notificationService.MarkAllAsReadAsync();
            foreach (var n in _allNotifications)
            {
                n.IsRead = true;
            }
            Summary = await _notificationService.GetSummaryAsync();
            ApplyFilter();
            StatusMessage = "All alerts marked as read.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Error: {ex.Message}";
        }
    }

    private void ExecuteNavigateToRelated(NotificationItemDto? item)
    {
        if (item == null || _navigationCallback == null) return;

        string destination = item.NotificationType switch
        {
            NotificationType.DocumentExpiry => "Documents",
            NotificationType.MaintenanceDue => "Maintenance",
            NotificationType.OutstandingRemittance => "Remittances",
            NotificationType.UnmatchedTransaction => "Bank",
            _ => "Dashboard"
        };

        _navigationCallback(destination);
    }

    private void ApplyFilter()
    {
        var query = _allNotifications.AsEnumerable();

        query = SelectedFilter switch
        {
            "Unread" => query.Where(n => !n.IsRead),
            "Critical" => query.Where(n => n.Severity == NotificationSeverity.Danger),
            "Documents" => query.Where(n => n.NotificationType == NotificationType.DocumentExpiry),
            "Maintenance" => query.Where(n => n.NotificationType == NotificationType.MaintenanceDue),
            "Remittances" => query.Where(n => n.NotificationType == NotificationType.OutstandingRemittance),
            "Banking" => query.Where(n => n.NotificationType == NotificationType.UnmatchedTransaction),
            _ => query
        };

        FilteredNotifications = [.. query];
    }
}
