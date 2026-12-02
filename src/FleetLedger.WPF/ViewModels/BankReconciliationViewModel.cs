using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Enums;

namespace FleetLedger.WPF.ViewModels;

public class BankReconciliationViewModel : ViewModelBase
{
    private readonly IBankReconciliationService _reconciliationService;
    private readonly IDriverService _driverService;
    private readonly IVehicleService _vehicleService;

    // Sub-tab selection: 0 = ReadyToConfirm, 1 = NeedsAttention, 2 = Unmatched, 3 = Ignored, 4 = All
    private int _selectedTabIndex = 0;
    public int SelectedTabIndex
    {
        get => _selectedTabIndex;
        set
        {
            if (SetProperty(ref _selectedTabIndex, value))
            {
                OnTabChanged();
            }
        }
    }

    private ReconciliationSummaryDto? _summary;
    public ReconciliationSummaryDto? Summary
    {
        get => _summary;
        set => SetProperty(ref _summary, value);
    }

    private ObservableCollection<ReconciliationQueueItemDto> _currentItems = [];
    public ObservableCollection<ReconciliationQueueItemDto> CurrentItems
    {
        get => _currentItems;
        set => SetProperty(ref _currentItems, value);
    }

    private ReconciliationQueueItemDto? _selectedItem;
    public ReconciliationQueueItemDto? SelectedItem
    {
        get => _selectedItem;
        set
        {
            if (SetProperty(ref _selectedItem, value) && value != null)
            {
                PopulateResolveModal(value);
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
                _ = RefreshCurrentTabAsync();
            }
        }
    }

    // Reference Lists for Dropdowns
    public ObservableCollection<DriverListDto> AvailableDrivers { get; } = [];
    public ObservableCollection<VehicleListDto> AvailableVehicles { get; } = [];

    // Resolve / Manual Correction Modal Properties
    private bool _isResolveModalOpen;
    public bool IsResolveModalOpen
    {
        get => _isResolveModalOpen;
        set => SetProperty(ref _isResolveModalOpen, value);
    }

    private DriverListDto? _selectedDriver;
    public DriverListDto? SelectedDriver
    {
        get => _selectedDriver;
        set => SetProperty(ref _selectedDriver, value);
    }

    private VehicleListDto? _selectedVehicle;
    public VehicleListDto? SelectedVehicle
    {
        get => _selectedVehicle;
        set => SetProperty(ref _selectedVehicle, value);
    }

    private string _manualOverrideReason = string.Empty;
    public string ManualOverrideReason
    {
        get => _manualOverrideReason;
        set => SetProperty(ref _manualOverrideReason, value);
    }

    private bool _rememberAlias = false;
    public bool RememberAlias
    {
        get => _rememberAlias;
        set => SetProperty(ref _rememberAlias, value);
    }

    private DateTime? _correctedDate;
    public DateTime? CorrectedDate
    {
        get => _correctedDate;
        set => SetProperty(ref _correctedDate, value);
    }

    private decimal? _correctedAmount;
    public decimal? CorrectedAmount
    {
        get => _correctedAmount;
        set => SetProperty(ref _correctedAmount, value);
    }

    // Statement Import Modal Properties
    private bool _isImportModalOpen;
    public bool IsImportModalOpen
    {
        get => _isImportModalOpen;
        set => SetProperty(ref _isImportModalOpen, value);
    }

    public IReadOnlyList<BankFormatProfile> AvailableProfiles { get; } = PredefinedBankProfiles.AllProfiles;

    private BankFormatProfile _selectedProfile = PredefinedBankProfiles.Equity;
    public BankFormatProfile SelectedProfile
    {
        get => _selectedProfile;
        set => SetProperty(ref _selectedProfile, value);
    }

    private string _selectedFilePath = string.Empty;
    public string SelectedFilePath
    {
        get => _selectedFilePath;
        set => SetProperty(ref _selectedFilePath, value);
    }

    private BankImportBatchSummaryDto? _lastImportSummary;
    public BankImportBatchSummaryDto? LastImportSummary
    {
        get => _lastImportSummary;
        set => SetProperty(ref _lastImportSummary, value);
    }

    // Manual Counter Deposit Modal Properties
    private bool _isManualDepositModalOpen;
    public bool IsManualDepositModalOpen
    {
        get => _isManualDepositModalOpen;
        set => SetProperty(ref _isManualDepositModalOpen, value);
    }

    private DateTime _manualDepositDate = DateTime.Today;
    public DateTime ManualDepositDate
    {
        get => _manualDepositDate;
        set => SetProperty(ref _manualDepositDate, value);
    }

    private decimal _manualDepositAmount = 3000m;
    public decimal ManualDepositAmount
    {
        get => _manualDepositAmount;
        set => SetProperty(ref _manualDepositAmount, value);
    }

    private DriverListDto? _manualDepositDriver;
    public DriverListDto? ManualDepositDriver
    {
        get => _manualDepositDriver;
        set => SetProperty(ref _manualDepositDriver, value);
    }

    private VehicleListDto? _manualDepositVehicle;
    public VehicleListDto? ManualDepositVehicle
    {
        get => _manualDepositVehicle;
        set => SetProperty(ref _manualDepositVehicle, value);
    }

    private string _manualDepositReference = string.Empty;
    public string ManualDepositReference
    {
        get => _manualDepositReference;
        set => SetProperty(ref _manualDepositReference, value);
    }

    private string _manualDepositNotes = string.Empty;
    public string ManualDepositNotes
    {
        get => _manualDepositNotes;
        set => SetProperty(ref _manualDepositNotes, value);
    }

    // Commands
    public IAsyncRelayCommand RefreshCommand { get; }
    public IAsyncRelayCommand BatchConfirmCommand { get; }
    public IAsyncRelayCommand<ReconciliationQueueItemDto> ConfirmSingleCommand { get; }
    public IRelayCommand<ReconciliationQueueItemDto> OpenResolveModalCommand { get; }
    public IRelayCommand CloseResolveModalCommand { get; }
    public IAsyncRelayCommand ApplyManualCorrectionCommand { get; }
    public IAsyncRelayCommand<ReconciliationQueueItemDto> IgnoreCommand { get; }
    public IAsyncRelayCommand<ReconciliationQueueItemDto> RestoreIgnoredCommand { get; }

    public IRelayCommand OpenImportModalCommand { get; }
    public IRelayCommand CloseImportModalCommand { get; }
    public IRelayCommand BrowseFileCommand { get; }
    public IAsyncRelayCommand ExecuteImportCommand { get; }

    public IRelayCommand OpenManualDepositCommand { get; }
    public IRelayCommand CloseManualDepositCommand { get; }
    public IAsyncRelayCommand ExecuteManualDepositCommand { get; }

    public BankReconciliationViewModel(
        IBankReconciliationService reconciliationService,
        IDriverService driverService,
        IVehicleService vehicleService)
    {
        _reconciliationService = reconciliationService;
        _driverService = driverService;
        _vehicleService = vehicleService;

        RefreshCommand = new AsyncRelayCommand(LoadDataAsync);
        BatchConfirmCommand = new AsyncRelayCommand(ExecuteBatchConfirmAsync);
        ConfirmSingleCommand = new AsyncRelayCommand<ReconciliationQueueItemDto>(ExecuteConfirmSingleAsync);
        OpenResolveModalCommand = new RelayCommand<ReconciliationQueueItemDto>(PopulateResolveModal);
        CloseResolveModalCommand = new RelayCommand(() => IsResolveModalOpen = false);
        ApplyManualCorrectionCommand = new AsyncRelayCommand(ExecuteApplyManualCorrectionAsync);
        IgnoreCommand = new AsyncRelayCommand<ReconciliationQueueItemDto>(ExecuteIgnoreAsync);
        RestoreIgnoredCommand = new AsyncRelayCommand<ReconciliationQueueItemDto>(ExecuteRestoreIgnoredAsync);

        OpenImportModalCommand = new RelayCommand(() => { SelectedFilePath = string.Empty; LastImportSummary = null; IsImportModalOpen = true; });
        CloseImportModalCommand = new RelayCommand(() => IsImportModalOpen = false);
        BrowseFileCommand = new RelayCommand(ExecuteBrowseFile);
        ExecuteImportCommand = new AsyncRelayCommand(ExecuteImportStatementAsync);

        OpenManualDepositCommand = new RelayCommand(OpenManualDepositModal);
        CloseManualDepositCommand = new RelayCommand(() => IsManualDepositModalOpen = false);
        ExecuteManualDepositCommand = new AsyncRelayCommand(ExecuteManualDepositAsync);
    }

    public async Task InitializeAsync()
    {
        await LoadDriversAndVehiclesAsync();
        await LoadDataAsync();
    }

    private async Task LoadDriversAndVehiclesAsync()
    {
        try
        {
            var drivers = await _driverService.GetDriversAsync();
            AvailableDrivers.Clear();
            foreach (var d in drivers) AvailableDrivers.Add(d);

            var vehicles = await _vehicleService.GetVehiclesAsync();
            AvailableVehicles.Clear();
            foreach (var v in vehicles) AvailableVehicles.Add(v);
        }
        catch
        {
            // Silently handled in design mode / test
        }
    }

    public async Task LoadDataAsync()
    {
        IsBusy = true;
        try
        {
            Summary = await _reconciliationService.GetSummaryAsync();
            await RefreshCurrentTabAsync();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Error loading reconciliation queue: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void OnTabChanged()
    {
        _ = RefreshCurrentTabAsync();
    }

    private async Task RefreshCurrentTabAsync()
    {
        IsBusy = true;
        try
        {
            BankTransactionStatus? filterStatus = _selectedTabIndex switch
            {
                0 => BankTransactionStatus.MatchedPendingConfirmation,
                1 => BankTransactionStatus.NeedsReview,
                2 => BankTransactionStatus.Unmatched,
                3 => BankTransactionStatus.Ignored,
                _ => null // 4 = All transactions
            };

            var items = await _reconciliationService.GetQueueItemsAsync(filterStatus, SearchTerm);
            CurrentItems.Clear();
            foreach (var item in items)
            {
                CurrentItems.Add(item);
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed to load items: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task ExecuteBatchConfirmAsync()
    {
        var idsToConfirm = CurrentItems
            .Where(i => i.Status == BankTransactionStatus.MatchedPendingConfirmation)
            .Select(i => i.Id)
            .ToList();

        if (idsToConfirm.Count == 0)
        {
            StatusMessage = "No matched transactions pending confirmation.";
            return;
        }

        IsBusy = true;
        try
        {
            int confirmed = await _reconciliationService.BatchConfirmMatchedAsync(idsToConfirm);
            StatusMessage = $"Successfully confirmed {confirmed} transaction(s) into authoritative fleet revenue.";
            await LoadDataAsync();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Batch confirmation failed: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task ExecuteConfirmSingleAsync(ReconciliationQueueItemDto? item)
    {
        if (item == null) return;
        IsBusy = true;
        try
        {
            var payment = await _reconciliationService.ConfirmTransactionAsync(item.Id);
            StatusMessage = $"Transaction #{item.Id} confirmed (Payment #{payment.Id}, KES {payment.Amount:N2}).";
            await LoadDataAsync();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Confirmation failed: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void PopulateResolveModal(ReconciliationQueueItemDto? item)
    {
        if (item == null) return;
        SelectedItem = item;

        SelectedDriver = AvailableDrivers.FirstOrDefault(d => d.Id == item.MatchedDriverId);
        SelectedVehicle = AvailableVehicles.FirstOrDefault(v => v.Id == item.MatchedVehicleId);
        ManualOverrideReason = item.ManualCorrectionReason ?? "Owner manual reconciliation";
        RememberAlias = false;
        CorrectedDate = item.TransactionDate;
        CorrectedAmount = item.Amount;

        IsResolveModalOpen = true;
    }

    private async Task ExecuteApplyManualCorrectionAsync()
    {
        if (SelectedItem == null || SelectedDriver == null || SelectedVehicle == null)
        {
            StatusMessage = "Please select both a driver and a vehicle to assign.";
            return;
        }

        IsBusy = true;
        try
        {
            await _reconciliationService.ApplyManualCorrectionAsync(new ManualCorrectionDto(
                BankTransactionId: SelectedItem.Id,
                DriverId: SelectedDriver.Id,
                VehicleId: SelectedVehicle.Id,
                Reason: string.IsNullOrWhiteSpace(ManualOverrideReason) ? "Manual owner match" : ManualOverrideReason,
                OverriddenBy: "Owner",
                SaveAsRecognizedAlias: RememberAlias,
                CorrectedDate: CorrectedDate,
                CorrectedAmount: CorrectedAmount
            ));

            IsResolveModalOpen = false;
            StatusMessage = $"Transaction #{SelectedItem.Id} assigned to {SelectedDriver.FullName} ({SelectedVehicle.RegistrationNumber}). Ready to confirm.";
            await LoadDataAsync();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed to apply override: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task ExecuteIgnoreAsync(ReconciliationQueueItemDto? item)
    {
        if (item == null) return;
        IsBusy = true;
        try
        {
            await _reconciliationService.IgnoreTransactionAsync(item.Id, "Excluded by owner from fleet reconciliation.");
            StatusMessage = $"Transaction #{item.Id} moved to Ignored.";
            await LoadDataAsync();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed to ignore transaction: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task ExecuteRestoreIgnoredAsync(ReconciliationQueueItemDto? item)
    {
        if (item == null) return;
        IsBusy = true;
        try
        {
            await _reconciliationService.RestoreIgnoredTransactionAsync(item.Id);
            StatusMessage = $"Transaction #{item.Id} restored to active reconciliation queue.";
            await LoadDataAsync();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed to restore transaction: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void ExecuteBrowseFile()
    {
        var dlg = new OpenFileDialog
        {
            Filter = "CSV Files (*.csv)|*.csv|Text Files (*.txt)|*.txt|All Files (*.*)|*.*",
            Title = "Select Bank Statement File to Ingest"
        };

        if (dlg.ShowDialog() == true)
        {
            SelectedFilePath = dlg.FileName;
        }
    }

    private async Task ExecuteImportStatementAsync()
    {
        if (string.IsNullOrWhiteSpace(SelectedFilePath) || !File.Exists(SelectedFilePath))
        {
            StatusMessage = "Please select a valid statement file.";
            return;
        }

        IsBusy = true;
        try
        {
            var fileName = Path.GetFileName(SelectedFilePath);
            using var fileStream = File.OpenRead(SelectedFilePath);

            var summary = await _reconciliationService.ImportStatementAsync(
                stream: fileStream,
                fileName: fileName,
                bankProfileKey: SelectedProfile.ProfileKey,
                importedBy: "Owner"
            );

            LastImportSummary = summary;
            StatusMessage = $"Import completed: {summary.NewImported} new imported, {summary.DuplicatesSkipped} duplicates skipped, {summary.MatchedPendingCount} ready to confirm.";
            await LoadDataAsync();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Import failed: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void OpenManualDepositModal()
    {
        ManualDepositDate = DateTime.Today;
        ManualDepositAmount = 3000m;
        ManualDepositDriver = AvailableDrivers.FirstOrDefault();
        ManualDepositVehicle = AvailableVehicles.FirstOrDefault();
        ManualDepositReference = $"RCPT-{DateTime.Now:yyyyMMdd}-{new Random().Next(100, 999)}";
        ManualDepositNotes = "Direct cash/counter payment at office";
        IsManualDepositModalOpen = true;
    }

    private async Task ExecuteManualDepositAsync()
    {
        if (ManualDepositDriver == null || ManualDepositVehicle == null || ManualDepositAmount <= 0m)
        {
            StatusMessage = "Please select driver, vehicle, and a positive amount.";
            return;
        }

        IsBusy = true;
        try
        {
            var payment = await _reconciliationService.RecordManualDepositAsync(new ManualDepositDto(
                Date: ManualDepositDate,
                Amount: ManualDepositAmount,
                DriverId: ManualDepositDriver.Id,
                VehicleId: ManualDepositVehicle.Id,
                SourceType: PaymentSourceType.CounterDeposit,
                Reference: ManualDepositReference,
                Notes: ManualDepositNotes,
                RecordedBy: "Owner"
            ));

            IsManualDepositModalOpen = false;
            StatusMessage = $"Recorded Counter Deposit #{payment.Id} of KES {payment.Amount:N2} for {ManualDepositVehicle.RegistrationNumber}.";
            await LoadDataAsync();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed to record deposit: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }
}
