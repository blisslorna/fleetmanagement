using System;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;

namespace FleetLedger.WPF.ViewModels;

public class DashboardViewModel : ViewModelBase
{
    private readonly IDashboardService _dashboardService;

    private int _totalMatatus;
    public int TotalMatatus
    {
        get => _totalMatatus;
        set => SetProperty(ref _totalMatatus, value);
    }

    private int _activeDrivers;
    public int ActiveDrivers
    {
        get => _activeDrivers;
        set => SetProperty(ref _activeDrivers, value);
    }

    private decimal _todayExpected;
    public decimal TodayExpected
    {
        get => _todayExpected;
        set => SetProperty(ref _todayExpected, value);
    }

    private decimal _todayReceived;
    public decimal TodayReceived
    {
        get => _todayReceived;
        set => SetProperty(ref _todayReceived, value);
    }

    private decimal _todayOutstanding;
    public decimal TodayOutstanding
    {
        get => _todayOutstanding;
        set => SetProperty(ref _todayOutstanding, value);
    }

    private decimal _todayExpenses;
    public decimal TodayExpenses
    {
        get => _todayExpenses;
        set => SetProperty(ref _todayExpenses, value);
    }

    private decimal _todayNetPosition;
    public decimal TodayNetPosition
    {
        get => _todayNetPosition;
        set => SetProperty(ref _todayNetPosition, value);
    }

    // Data Freshness Timestamps
    private DateTime? _lastBankImportAt;
    public DateTime? LastBankImportAt
    {
        get => _lastBankImportAt;
        set => SetProperty(ref _lastBankImportAt, value);
    }

    private DateTime? _lastAllocationRunAt;
    public DateTime? LastAllocationRunAt
    {
        get => _lastAllocationRunAt;
        set => SetProperty(ref _lastAllocationRunAt, value);
    }

    private DateTime _lastDashboardRefreshAt = DateTime.UtcNow;
    public DateTime LastDashboardRefreshAt
    {
        get => _lastDashboardRefreshAt;
        set => SetProperty(ref _lastDashboardRefreshAt, value);
    }

    public ObservableCollection<KpiCardDto> Kpis { get; } = [];
    public ObservableCollection<AlertItemDto> Alerts { get; } = [];
    public ObservableCollection<RecentActivityDto> RecentActivities { get; } = [];
    public ObservableCollection<DailyOperatingTrendPointDto> OperatingTrends { get; } = [];
    public ObservableCollection<VehiclePerformanceBreakdownDto> VehicleRankings { get; } = [];

    public IAsyncRelayCommand LoadDashboardCommand { get; }

    public DashboardViewModel(IDashboardService dashboardService)
    {
        _dashboardService = dashboardService;
        LoadDashboardCommand = new AsyncRelayCommand(ExecuteLoadDashboardAsync);
    }

    public async Task ExecuteLoadDashboardAsync()
    {
        IsBusy = true;
        try
        {
            var summary = await _dashboardService.GetDashboardSummaryAsync();

            TotalMatatus = summary.TotalMatatus;
            ActiveDrivers = summary.ActiveDrivers;
            TodayExpected = summary.TodayExpected;
            TodayReceived = summary.TodayReceived;
            TodayOutstanding = summary.TodayOutstanding;
            TodayExpenses = summary.TodayExpenses;
            TodayNetPosition = summary.TodayNetPosition;

            LastBankImportAt = summary.LastBankImportAt;
            LastAllocationRunAt = summary.LastAllocationRunAt;
            LastDashboardRefreshAt = summary.LastDashboardRefreshAt ?? DateTime.UtcNow;

            Kpis.Clear();
            foreach (var kpi in summary.Kpis)
                Kpis.Add(kpi);

            Alerts.Clear();
            foreach (var alert in summary.Alerts)
                Alerts.Add(alert);

            RecentActivities.Clear();
            foreach (var act in summary.RecentActivities)
                RecentActivities.Add(act);

            OperatingTrends.Clear();
            if (summary.OperatingTrends != null)
            {
                foreach (var trend in summary.OperatingTrends)
                    OperatingTrends.Add(trend);
            }

            VehicleRankings.Clear();
            if (summary.VehicleRankings != null)
            {
                foreach (var rank in summary.VehicleRankings)
                    VehicleRankings.Add(rank);
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"Error loading dashboard: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }
}
