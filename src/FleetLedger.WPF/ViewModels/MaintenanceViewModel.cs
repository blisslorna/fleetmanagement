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

public class MaintenanceViewModel : ViewModelBase
{
    private readonly IMaintenanceService _maintenanceService;
    private readonly IVehicleService _vehicleService;

    public ObservableCollection<MaintenanceRecordDto> Records { get; } = [];
    public ObservableCollection<VehicleListDto> Vehicles { get; } = [];
    public ObservableCollection<MaintenanceAlertDto> OverdueAlerts { get; } = [];

    private MaintenanceRecordDto? _selectedRecord;
    public MaintenanceRecordDto? SelectedRecord
    {
        get => _selectedRecord;
        set => SetProperty(ref _selectedRecord, value);
    }

    // Filter properties
    private VehicleListDto? _selectedVehicleFilter;
    public VehicleListDto? SelectedVehicleFilter
    {
        get => _selectedVehicleFilter;
        set
        {
            if (SetProperty(ref _selectedVehicleFilter, value))
                _ = LoadRecordsAsync();
        }
    }

    private int _selectedStatusFilterIndex;
    public int SelectedStatusFilterIndex
    {
        get => _selectedStatusFilterIndex;
        set
        {
            if (SetProperty(ref _selectedStatusFilterIndex, value))
                _ = LoadRecordsAsync();
        }
    }

    // Modal State
    private bool _isLogModalOpen;
    public bool IsLogModalOpen
    {
        get => _isLogModalOpen;
        set => SetProperty(ref _isLogModalOpen, value);
    }

    private VehicleListDto? _selectedModalVehicle;
    public VehicleListDto? SelectedModalVehicle
    {
        get => _selectedModalVehicle;
        set
        {
            if (SetProperty(ref _selectedModalVehicle, value) && value != null)
            {
                ModalMileage = value.CurrentMileage;
            }
        }
    }

    private DateTime _modalServiceDate = DateTime.Today;
    public DateTime ModalServiceDate
    {
        get => _modalServiceDate;
        set => SetProperty(ref _modalServiceDate, value);
    }

    private MaintenanceType _modalMaintenanceType = MaintenanceType.EngineService;
    public MaintenanceType ModalMaintenanceType
    {
        get => _modalMaintenanceType;
        set => SetProperty(ref _modalMaintenanceType, value);
    }

    private string _modalDescription = string.Empty;
    public string ModalDescription
    {
        get => _modalDescription;
        set => SetProperty(ref _modalDescription, value);
    }

    private int _modalMileage;
    public int ModalMileage
    {
        get => _modalMileage;
        set => SetProperty(ref _modalMileage, value);
    }

    private decimal _modalCost = 5000m;
    public decimal ModalCost
    {
        get => _modalCost;
        set => SetProperty(ref _modalCost, value);
    }

    private string? _modalGarage;
    public string? ModalGarage
    {
        get => _modalGarage;
        set => SetProperty(ref _modalGarage, value);
    }

    private DateTime? _modalNextServiceDate = DateTime.Today.AddMonths(1);
    public DateTime? ModalNextServiceDate
    {
        get => _modalNextServiceDate;
        set => SetProperty(ref _modalNextServiceDate, value);
    }

    private int? _modalNextServiceMileage;
    public int? ModalNextServiceMileage
    {
        get => _modalNextServiceMileage;
        set => SetProperty(ref _modalNextServiceMileage, value);
    }

    private string? _modalInvoiceNumber;
    public string? ModalInvoiceNumber
    {
        get => _modalInvoiceNumber;
        set => SetProperty(ref _modalInvoiceNumber, value);
    }

    private string? _modalTechnicianNotes;
    public string? ModalTechnicianNotes
    {
        get => _modalTechnicianNotes;
        set => SetProperty(ref _modalTechnicianNotes, value);
    }

    private bool _modalAlsoRecordExpense = true;
    public bool ModalAlsoRecordExpense
    {
        get => _modalAlsoRecordExpense;
        set => SetProperty(ref _modalAlsoRecordExpense, value);
    }

    private bool _modalIsScheduledOnly;
    public bool ModalIsScheduledOnly
    {
        get => _modalIsScheduledOnly;
        set => SetProperty(ref _modalIsScheduledOnly, value);
    }

    // Commands
    public IAsyncRelayCommand LoadRecordsCommand { get; }
    public IRelayCommand OpenLogModalCommand { get; }
    public IRelayCommand CloseLogModalCommand { get; }
    public IAsyncRelayCommand SaveLogCommand { get; }
    public IAsyncRelayCommand<MaintenanceRecordDto> CompleteServiceCommand { get; }
    public IAsyncRelayCommand<MaintenanceRecordDto> CancelServiceCommand { get; }

    public MaintenanceViewModel(IMaintenanceService maintenanceService, IVehicleService vehicleService)
    {
        _maintenanceService = maintenanceService;
        _vehicleService = vehicleService;

        LoadRecordsCommand = new AsyncRelayCommand(LoadRecordsAsync);
        OpenLogModalCommand = new RelayCommand(OpenLogModal);
        CloseLogModalCommand = new RelayCommand(() => IsLogModalOpen = false);
        SaveLogCommand = new AsyncRelayCommand(SaveLogAsync);
        CompleteServiceCommand = new AsyncRelayCommand<MaintenanceRecordDto>(CompleteServiceAsync);
        CancelServiceCommand = new AsyncRelayCommand<MaintenanceRecordDto>(CancelServiceAsync);
    }

    public async Task InitializeAsync()
    {
        await LoadVehiclesAsync();
        await LoadRecordsAsync();
    }

    private async Task LoadVehiclesAsync()
    {
        try
        {
            var vehicles = await _vehicleService.GetVehiclesAsync();
            Vehicles.Clear();
            foreach (var v in vehicles.OrderBy(v => v.RegistrationNumber))
            {
                Vehicles.Add(v);
            }
            if (SelectedModalVehicle == null && Vehicles.Count > 0)
            {
                SelectedModalVehicle = Vehicles[0];
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"Error loading vehicles: {ex.Message}";
        }
    }

    public async Task LoadRecordsAsync()
    {
        IsBusy = true;
        try
        {
            MaintenanceStatus? status = SelectedStatusFilterIndex switch
            {
                1 => MaintenanceStatus.Scheduled,
                2 => MaintenanceStatus.InProgress,
                3 => MaintenanceStatus.Completed,
                4 => MaintenanceStatus.Cancelled,
                _ => null
            };

            var filter = new MaintenanceFilterDto(
                VehicleId: SelectedVehicleFilter?.Id,
                Status: status
            );

            var records = await _maintenanceService.GetMaintenanceRecordsAsync(filter);
            Records.Clear();
            foreach (var r in records)
            {
                Records.Add(r);
            }

            var alerts = await _maintenanceService.GetOverdueMaintenanceAlertsAsync();
            OverdueAlerts.Clear();
            foreach (var a in alerts)
            {
                OverdueAlerts.Add(a);
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"Error loading maintenance records: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void OpenLogModal()
    {
        ModalServiceDate = DateTime.Today;
        ModalMaintenanceType = MaintenanceType.EngineService;
        ModalDescription = string.Empty;
        ModalCost = 5000m;
        ModalGarage = "Apex Auto Services";
        ModalInvoiceNumber = null;
        ModalTechnicianNotes = null;
        ModalAlsoRecordExpense = true; // Checked by default
        ModalIsScheduledOnly = false;

        if (SelectedModalVehicle != null)
        {
            ModalMileage = SelectedModalVehicle.CurrentMileage;
            ModalNextServiceMileage = SelectedModalVehicle.CurrentMileage + 5000;
        }

        IsLogModalOpen = true;
    }

    private async Task SaveLogAsync()
    {
        if (SelectedModalVehicle == null)
        {
            MessageBox.Show("Please select a target vehicle.", "Validation Error", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (string.IsNullOrWhiteSpace(ModalDescription))
        {
            MessageBox.Show("Please provide a service description.", "Validation Error", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        IsBusy = true;
        try
        {
            var initialStatus = ModalIsScheduledOnly ? MaintenanceStatus.Scheduled : MaintenanceStatus.Completed;

            var dto = new CreateMaintenanceDto(
                VehicleId: SelectedModalVehicle.Id,
                ServiceDate: ModalServiceDate,
                MaintenanceType: ModalMaintenanceType,
                Description: ModalDescription.Trim(),
                Mileage: ModalMileage,
                Cost: ModalCost,
                Garage: ModalGarage,
                NextServiceDate: ModalNextServiceDate,
                NextServiceMileage: ModalNextServiceMileage,
                InvoiceNumber: ModalInvoiceNumber,
                TechnicianNotes: ModalTechnicianNotes,
                InitialStatus: initialStatus,
                AlsoRecordExpense: ModalAlsoRecordExpense && !ModalIsScheduledOnly
            );

            await _maintenanceService.CreateMaintenanceAsync(dto);
            IsLogModalOpen = false;
            await LoadRecordsAsync();
            await LoadVehiclesAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Failed to save maintenance log: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task CompleteServiceAsync(MaintenanceRecordDto? record)
    {
        if (record == null) return;

        try
        {
            await _maintenanceService.TransitionStatusAsync(record.Id, MaintenanceStatus.Completed);
            await LoadRecordsAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Status transition error: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async Task CancelServiceAsync(MaintenanceRecordDto? record)
    {
        if (record == null) return;

        var result = MessageBox.Show(
            $"Are you sure you want to cancel the service for {record.VehicleRegistration} ({record.Description})? Any linked operational expense will be voided.",
            "Confirm Cancellation",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (result != MessageBoxResult.Yes) return;

        try
        {
            await _maintenanceService.CancelMaintenanceAsync(record.Id, "Service cancelled by owner");
            await LoadRecordsAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Failed to cancel service: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
