using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.Input;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Enums;
using Microsoft.Win32;

namespace FleetLedger.WPF.ViewModels;

public class AuditViewModel : ViewModelBase
{
    private readonly IAuditService _auditService;
    private readonly IAppLogger _logger;

    private ObservableCollection<AuditLogEntryDto> _auditLogs = [];
    public ObservableCollection<AuditLogEntryDto> AuditLogs
    {
        get => _auditLogs;
        set => SetProperty(ref _auditLogs, value);
    }

    private AuditLogEntryDto? _selectedLog;
    public AuditLogEntryDto? SelectedLog
    {
        get => _selectedLog;
        set => SetProperty(ref _selectedLog, value);
    }

    private string _selectedEntity = "All";
    public string SelectedEntity
    {
        get => _selectedEntity;
        set
        {
            if (SetProperty(ref _selectedEntity, value))
            {
                _ = ExecuteSearchAsync();
            }
        }
    }

    private string _selectedAction = "All";
    public string SelectedAction
    {
        get => _selectedAction;
        set
        {
            if (SetProperty(ref _selectedAction, value))
            {
                _ = ExecuteSearchAsync();
            }
        }
    }

    private string _searchTerm = string.Empty;
    public string SearchTerm
    {
        get => _searchTerm;
        set
        {
            if (SetProperty(ref _searchTerm, value))
            {
                _ = ExecuteSearchAsync();
            }
        }
    }

    private int _selectedDateRangeIndex = 0; // 0=All, 1=Today, 2=Last 7 Days, 3=This Month
    public int SelectedDateRangeIndex
    {
        get => _selectedDateRangeIndex;
        set
        {
            if (SetProperty(ref _selectedDateRangeIndex, value))
            {
                ApplyDateRangePreset(value);
                _ = ExecuteSearchAsync();
            }
        }
    }

    private DateTime? _fromDate;
    public DateTime? FromDate
    {
        get => _fromDate;
        set => SetProperty(ref _fromDate, value);
    }

    private DateTime? _toDate;
    public DateTime? ToDate
    {
        get => _toDate;
        set => SetProperty(ref _toDate, value);
    }

    private int _currentPage = 1;
    public int CurrentPage
    {
        get => _currentPage;
        set => SetProperty(ref _currentPage, value);
    }

    private int _totalPages = 1;
    public int TotalPages
    {
        get => _totalPages;
        set => SetProperty(ref _totalPages, value);
    }

    private int _totalCount;
    public int TotalCount
    {
        get => _totalCount;
        set => SetProperty(ref _totalCount, value);
    }

    public bool HasPreviousPage => CurrentPage > 1;
    public bool HasNextPage => CurrentPage < TotalPages;

    // Commands
    public IAsyncRelayCommand LoadLogsCommand { get; }
    public IAsyncRelayCommand NextPageCommand { get; }
    public IAsyncRelayCommand PreviousPageCommand { get; }
    public IAsyncRelayCommand ExportExcelCommand { get; }
    public IAsyncRelayCommand ExportCsvCommand { get; }
    public IRelayCommand ResetFiltersCommand { get; }

    public AuditViewModel(IAuditService auditService, IAppLogger logger)
    {
        _auditService = auditService;
        _logger = logger;

        LoadLogsCommand = new AsyncRelayCommand(ExecuteSearchAsync);
        NextPageCommand = new AsyncRelayCommand(ExecuteNextPageAsync);
        PreviousPageCommand = new AsyncRelayCommand(ExecutePreviousPageAsync);
        ExportExcelCommand = new AsyncRelayCommand(() => ExecuteExportAsync(ReportExportFormat.Excel));
        ExportCsvCommand = new AsyncRelayCommand(() => ExecuteExportAsync(ReportExportFormat.Csv));
        ResetFiltersCommand = new RelayCommand(ExecuteResetFilters);
    }

    public async Task InitializeAsync()
    {
        await ExecuteSearchAsync();
    }

    private async Task ExecuteSearchAsync()
    {
        IsBusy = true;
        try
        {
            var filter = new AuditFilterDto
            {
                FromDate = FromDate,
                ToDate = ToDate,
                EntityType = SelectedEntity,
                Action = SelectedAction,
                SearchTerm = SearchTerm,
                PageNumber = CurrentPage,
                PageSize = 50
            };

            var paged = await _auditService.GetAuditLogsAsync(filter);

            AuditLogs = [.. paged.Items];
            TotalCount = paged.TotalCount;
            TotalPages = Math.Max(1, paged.TotalPages);

            OnPropertyChanged(nameof(HasPreviousPage));
            OnPropertyChanged(nameof(HasNextPage));

            StatusMessage = $"Showing {AuditLogs.Count} of {TotalCount} audit log entries.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed to load audit logs: {ex.Message}";
            _logger.LogError(StatusMessage, ex, "Audit", "Search");
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task ExecuteNextPageAsync()
    {
        if (HasNextPage)
        {
            CurrentPage++;
            await ExecuteSearchAsync();
        }
    }

    private async Task ExecutePreviousPageAsync()
    {
        if (HasPreviousPage)
        {
            CurrentPage--;
            await ExecuteSearchAsync();
        }
    }

    private void ExecuteResetFilters()
    {
        SelectedEntity = "All";
        SelectedAction = "All";
        SearchTerm = string.Empty;
        SelectedDateRangeIndex = 0;
        FromDate = null;
        ToDate = null;
        CurrentPage = 1;
        _ = ExecuteSearchAsync();
    }

    private void ApplyDateRangePreset(int preset)
    {
        var now = DateTime.UtcNow;
        var today = now.Date;

        switch (preset)
        {
            case 1: // Today
                FromDate = today;
                ToDate = today.AddDays(1).AddTicks(-1);
                break;
            case 2: // Last 7 Days
                FromDate = today.AddDays(-7);
                ToDate = today.AddDays(1).AddTicks(-1);
                break;
            case 3: // This Month
                FromDate = new DateTime(today.Year, today.Month, 1);
                ToDate = today.AddDays(1).AddTicks(-1);
                break;
            default: // All
                FromDate = null;
                ToDate = null;
                break;
        }
    }

    private async Task ExecuteExportAsync(ReportExportFormat format)
    {
        var sfd = new SaveFileDialog
        {
            Filter = format == ReportExportFormat.Excel ? "Excel Workbook (*.xlsx)|*.xlsx" : "CSV File (*.csv)|*.csv",
            FileName = $"FleetLedger_AuditTrail_{DateTime.UtcNow:yyyyMMdd_HHmmss}.{(format == ReportExportFormat.Excel ? "xlsx" : "csv")}"
        };

        if (sfd.ShowDialog() == true)
        {
            try
            {
                var filter = new AuditFilterDto
                {
                    FromDate = FromDate,
                    ToDate = ToDate,
                    EntityType = SelectedEntity,
                    Action = SelectedAction,
                    SearchTerm = SearchTerm
                };

                byte[] data = await _auditService.ExportAuditLogsAsync(filter, format);
                await File.WriteAllBytesAsync(sfd.FileName, data);

                MessageBox.Show(
                    $"Audit trail successfully exported to:\n{sfd.FileName}",
                    "Export Successful",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Export error: {ex.Message}", "Export Failed", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }
}
