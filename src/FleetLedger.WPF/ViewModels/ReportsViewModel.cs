using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.Input;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Enums;

namespace FleetLedger.WPF.ViewModels;

public class ReportsViewModel : ViewModelBase
{
    private readonly IReportService _reportService;

    private int _selectedTabIndex;
    public int SelectedTabIndex
    {
        get => _selectedTabIndex;
        set
        {
            if (SetProperty(ref _selectedTabIndex, value))
                _ = LoadReportAsync();
        }
    }

    // Quick range: 0=Today, 1=Yesterday, 2=ThisWeek, 3=MonthToDate, 4=YearToDate, 5=Custom
    private int _selectedQuickRangeIndex = 3; // MTD by default
    public int SelectedQuickRangeIndex
    {
        get => _selectedQuickRangeIndex;
        set
        {
            if (SetProperty(ref _selectedQuickRangeIndex, value))
            {
                ApplyQuickRange(value);
                _ = LoadReportAsync();
            }
        }
    }

    private DateTime _startDate = new(DateTime.Today.Year, DateTime.Today.Month, 1);
    public DateTime StartDate
    {
        get => _startDate;
        set => SetProperty(ref _startDate, value);
    }

    private DateTime _endDate = DateTime.Today;
    public DateTime EndDate
    {
        get => _endDate;
        set => SetProperty(ref _endDate, value);
    }

    // P&L State
    private FleetProfitLossSummaryDto? _fleetSummary;
    public FleetProfitLossSummaryDto? FleetSummary
    {
        get => _fleetSummary;
        set => SetProperty(ref _fleetSummary, value);
    }

    public ObservableCollection<VehicleProfitLossDto> VehicleBreakdowns { get; } = [];

    private VehicleProfitLossDto? _selectedVehicle;
    public VehicleProfitLossDto? SelectedVehicle
    {
        get => _selectedVehicle;
        set => SetProperty(ref _selectedVehicle, value);
    }

    // Driver Scorecards State
    public ObservableCollection<DriverComplianceScorecardDto> DriverScorecards { get; } = [];

    private DriverComplianceScorecardDto? _selectedScorecard;
    public DriverComplianceScorecardDto? SelectedScorecard
    {
        get => _selectedScorecard;
        set => SetProperty(ref _selectedScorecard, value);
    }

    // Commands
    public IAsyncRelayCommand LoadReportCommand { get; }
    public IAsyncRelayCommand ExportExcelCommand { get; }
    public IAsyncRelayCommand ExportCsvCommand { get; }
    public IAsyncRelayCommand PrintReportCommand { get; }

    public ReportsViewModel(IReportService reportService)
    {
        _reportService = reportService;

        LoadReportCommand = new AsyncRelayCommand(LoadReportAsync);
        ExportExcelCommand = new AsyncRelayCommand(() => ExportAsync(ReportExportFormat.Excel));
        ExportCsvCommand = new AsyncRelayCommand(() => ExportAsync(ReportExportFormat.Csv));
        PrintReportCommand = new AsyncRelayCommand(() => ExportAsync(ReportExportFormat.HtmlPrintable));
    }

    public async Task InitializeAsync()
    {
        ApplyQuickRange(SelectedQuickRangeIndex);
        await LoadReportAsync();
    }

    private void ApplyQuickRange(int index)
    {
        var today = DateTime.Today;
        switch (index)
        {
            case 0: // Today
                StartDate = today;
                EndDate = today;
                break;
            case 1: // Yesterday
                StartDate = today.AddDays(-1);
                EndDate = today.AddDays(-1);
                break;
            case 2: // This Week
                StartDate = today.AddDays(-6);
                EndDate = today;
                break;
            case 3: // MTD
                StartDate = new DateTime(today.Year, today.Month, 1);
                EndDate = today;
                break;
            case 4: // YTD
                StartDate = new DateTime(today.Year, 1, 1);
                EndDate = today;
                break;
            case 5: // Custom
                break;
        }
    }

    public async Task LoadReportAsync()
    {
        IsBusy = true;
        try
        {
            if (SelectedTabIndex == 0)
            {
                // Tab 0: Fleet & Vehicle P&L
                var summary = await _reportService.GetFleetProfitLossSummaryAsync(StartDate, EndDate);
                FleetSummary = summary;

                VehicleBreakdowns.Clear();
                foreach (var v in summary.VehicleBreakdowns)
                {
                    VehicleBreakdowns.Add(v);
                }
            }
            else
            {
                // Tab 1: Driver Compliance & Arrears Scorecard
                var scorecards = await _reportService.GetDriverComplianceScorecardsAsync(StartDate, EndDate);
                DriverScorecards.Clear();
                foreach (var s in scorecards)
                {
                    DriverScorecards.Add(s);
                }
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"Error loading reports: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task ExportAsync(ReportExportFormat format)
    {
        IsBusy = true;
        try
        {
            var reportType = SelectedTabIndex == 0 ? ReportType.FleetProfitLoss : ReportType.DriverCompliance;
            var request = new ExportRequestDto(
                ReportType: reportType,
                DateRange: new DateRangeFilterDto(StartDate, EndDate),
                Format: format
            );

            var result = await _reportService.ExportReportAsync(request);

            if (File.Exists(result.FilePath))
            {
                // Open file automatically in associated desktop application (Excel, browser, Notepad)
                Process.Start(new ProcessStartInfo(result.FilePath) { UseShellExecute = true });
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Export error: {ex.Message}", "Export Failure", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            IsBusy = false;
        }
    }
}
