using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Enums;

namespace FleetLedger.WPF.ViewModels;

public class VehiclesViewModel : ViewModelBase
{
    private readonly IVehicleService _vehicleService;
    private readonly IRouteService _routeService;
    private readonly IVehicleDocumentService _documentService;
    private readonly IDriverAssignmentService _assignmentService;

    private ObservableCollection<VehicleListDto> _vehicles = [];
    public ObservableCollection<VehicleListDto> Vehicles
    {
        get => _vehicles;
        set => SetProperty(ref _vehicles, value);
    }

    private VehicleListDto? _selectedVehicle;
    public VehicleListDto? SelectedVehicle
    {
        get => _selectedVehicle;
        set
        {
            if (SetProperty(ref _selectedVehicle, value) && value != null)
            {
                _ = LoadVehicleDetailAsync(value.Id);
            }
        }
    }

    private VehicleDetailDto? _selectedVehicleDetail;
    public VehicleDetailDto? SelectedVehicleDetail
    {
        get => _selectedVehicleDetail;
        set => SetProperty(ref _selectedVehicleDetail, value);
    }

    private ObservableCollection<VehicleDocumentDto> _vehicleDocuments = [];
    public ObservableCollection<VehicleDocumentDto> VehicleDocuments
    {
        get => _vehicleDocuments;
        set => SetProperty(ref _vehicleDocuments, value);
    }

    private ObservableCollection<DriverVehicleAssignmentDto> _vehicleAssignments = [];
    public ObservableCollection<DriverVehicleAssignmentDto> VehicleAssignments
    {
        get => _vehicleAssignments;
        set => SetProperty(ref _vehicleAssignments, value);
    }

    private string _searchText = string.Empty;
    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value))
            {
                _ = ExecuteSearchAsync();
            }
        }
    }

    private VehicleStatus? _selectedStatusFilter;
    public VehicleStatus? SelectedStatusFilter
    {
        get => _selectedStatusFilter;
        set
        {
            if (SetProperty(ref _selectedStatusFilter, value))
            {
                _ = LoadVehiclesAsync();
            }
        }
    }

    private bool _isDetailViewOpen;
    public bool IsDetailViewOpen
    {
        get => _isDetailViewOpen;
        set => SetProperty(ref _isDetailViewOpen, value);
    }

    private bool _isRegisterDialogOpen;
    public bool IsRegisterDialogOpen
    {
        get => _isRegisterDialogOpen;
        set => SetProperty(ref _isRegisterDialogOpen, value);
    }

    // Form fields for registration
    public string NewRegNumber { get; set; } = string.Empty;
    public string NewMake { get; set; } = "Toyota";
    public string NewModel { get; set; } = "HiAce";
    public int NewYear { get; set; } = DateTime.UtcNow.Year;
    public string? NewSacco { get; set; }
    public string NewVehicleType { get; set; } = "14-Seater";
    public int NewCapacity { get; set; } = 14;
    public decimal NewDailyRemittance { get; set; } = 8000m;
    public decimal NewWeeklyRemittance { get; set; } = 48000m;
    public int? NewRouteId { get; set; }
    public ObservableCollection<RouteListDto> AvailableRoutes { get; } = [];

    public IAsyncRelayCommand LoadVehiclesCommand { get; }
    public IAsyncRelayCommand SaveVehicleCommand { get; }
    public IRelayCommand OpenRegisterDialogCommand { get; }
    public IRelayCommand CloseRegisterDialogCommand { get; }
    public IRelayCommand BackToListCommand { get; }
    public IAsyncRelayCommand<VehicleStatus> ChangeStatusCommand { get; }
    public IAsyncRelayCommand SoftDeleteCommand { get; }

    public VehiclesViewModel(
        IVehicleService vehicleService,
        IRouteService routeService,
        IVehicleDocumentService documentService,
        IDriverAssignmentService assignmentService)
    {
        _vehicleService = vehicleService;
        _routeService = routeService;
        _documentService = documentService;
        _assignmentService = assignmentService;

        LoadVehiclesCommand = new AsyncRelayCommand(LoadVehiclesAsync);
        SaveVehicleCommand = new AsyncRelayCommand(SaveVehicleAsync);
        OpenRegisterDialogCommand = new RelayCommand(OpenRegisterDialog);
        CloseRegisterDialogCommand = new RelayCommand(() => IsRegisterDialogOpen = false);
        BackToListCommand = new RelayCommand(() => IsDetailViewOpen = false);
        ChangeStatusCommand = new AsyncRelayCommand<VehicleStatus>(ChangeStatusAsync);
        SoftDeleteCommand = new AsyncRelayCommand(SoftDeleteAsync);
    }

    public async Task InitializeAsync()
    {
        await LoadRoutesAsync();
        await LoadVehiclesAsync();
    }

    public async Task LoadVehiclesAsync()
    {
        IsBusy = true;
        try
        {
            var list = await _vehicleService.GetVehiclesAsync(SearchText, SelectedStatusFilter);
            Vehicles = [.. list];
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed to load fleet: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task ExecuteSearchAsync()
    {
        var list = await _vehicleService.GetVehiclesAsync(SearchText, SelectedStatusFilter);
        Vehicles = [.. list];
    }

    private async Task LoadRoutesAsync()
    {
        var routes = await _routeService.GetRoutesAsync();
        AvailableRoutes.Clear();
        foreach (var r in routes)
            AvailableRoutes.Add(r);
    }

    public async Task LoadVehicleDetailAsync(int vehicleId)
    {
        IsBusy = true;
        try
        {
            SelectedVehicleDetail = await _vehicleService.GetVehicleDetailAsync(vehicleId);
            var docs = await _documentService.GetDocumentsForVehicleAsync(vehicleId);
            VehicleDocuments = [.. docs];

            var assignments = await _assignmentService.GetAssignmentHistoryForVehicleAsync(vehicleId);
            VehicleAssignments = [.. assignments];

            IsDetailViewOpen = true;
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed to load vehicle details: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void OpenRegisterDialog()
    {
        NewRegNumber = string.Empty;
        NewMake = "Toyota";
        NewModel = "HiAce";
        NewYear = DateTime.UtcNow.Year;
        NewCapacity = 14;
        NewDailyRemittance = 8000m;
        NewWeeklyRemittance = 48000m;
        IsRegisterDialogOpen = true;
        OnPropertyChanged(nameof(NewRegNumber));
        OnPropertyChanged(nameof(NewMake));
        OnPropertyChanged(nameof(NewModel));
        OnPropertyChanged(nameof(NewYear));
        OnPropertyChanged(nameof(NewCapacity));
        OnPropertyChanged(nameof(NewDailyRemittance));
        OnPropertyChanged(nameof(NewWeeklyRemittance));
    }

    private async Task SaveVehicleAsync()
    {
        if (string.IsNullOrWhiteSpace(NewRegNumber))
        {
            StatusMessage = "Registration number is required.";
            return;
        }

        IsBusy = true;
        try
        {
            var dto = new CreateVehicleDto(
                RegistrationNumber: NewRegNumber,
                Make: NewMake,
                Model: NewModel,
                Year: NewYear,
                ChassisNumber: null,
                EngineNumber: null,
                RouteId: NewRouteId,
                Sacco: NewSacco,
                VehicleType: NewVehicleType,
                Capacity: NewCapacity,
                CurrentMileage: 0,
                ExpectedDailyRemittance: NewDailyRemittance,
                ExpectedWeeklyRemittance: NewWeeklyRemittance > 0 ? NewWeeklyRemittance : NewDailyRemittance * 6,
                PurchaseDate: DateTime.UtcNow.Date,
                PurchasePrice: null,
                Notes: null
            );

            var result = await _vehicleService.CreateVehicleAsync(dto);
            if (result.IsSuccess)
            {
                IsRegisterDialogOpen = false;
                StatusMessage = $"Registered matatu {result.Value!.RegistrationNumber} successfully!";
                await LoadVehiclesAsync();
            }
            else
            {
                StatusMessage = result.ErrorMessage ?? "Failed to register vehicle.";
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"Error registering vehicle: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task ChangeStatusAsync(VehicleStatus newStatus)
    {
        if (SelectedVehicleDetail == null) return;

        IsBusy = true;
        try
        {
            var result = await _vehicleService.ChangeVehicleStatusAsync(new VehicleStatusChangeDto(
                SelectedVehicleDetail.Id,
                newStatus,
                DateTime.UtcNow.Date,
                $"Status updated by owner via FleetLedger."
            ));

            if (result.IsSuccess)
            {
                StatusMessage = $"Vehicle status changed to {newStatus}.";
                await LoadVehicleDetailAsync(SelectedVehicleDetail.Id);
                await LoadVehiclesAsync();
            }
            else
            {
                StatusMessage = result.ErrorMessage ?? "Failed to change status.";
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"Error changing status: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task SoftDeleteAsync()
    {
        if (SelectedVehicleDetail == null) return;

        IsBusy = true;
        try
        {
            var result = await _vehicleService.SoftDeleteVehicleAsync(SelectedVehicleDetail.Id);
            if (result.IsSuccess)
            {
                StatusMessage = $"Vehicle {SelectedVehicleDetail.RegistrationNumber} deactivated.";
                IsDetailViewOpen = false;
                await LoadVehiclesAsync();
            }
            else
            {
                StatusMessage = result.ErrorMessage ?? "Failed to deactivate vehicle.";
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"Error: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }
}
