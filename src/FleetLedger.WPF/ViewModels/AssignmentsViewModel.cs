using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Enums;

namespace FleetLedger.WPF.ViewModels;

public class AssignmentsViewModel : ViewModelBase
{
    private readonly IDriverAssignmentService _assignmentService;
    private readonly IVehicleService _vehicleService;
    private readonly IDriverService _driverService;

    private ObservableCollection<DriverVehicleAssignmentDto> _assignments = [];
    public ObservableCollection<DriverVehicleAssignmentDto> Assignments
    {
        get => _assignments;
        set => SetProperty(ref _assignments, value);
    }

    private bool _activeOnlyFilter = false;
    public bool ActiveOnlyFilter
    {
        get => _activeOnlyFilter;
        set
        {
            if (SetProperty(ref _activeOnlyFilter, value))
            {
                _ = LoadAssignmentsAsync();
            }
        }
    }

    private bool _isCreateDialogOpen;
    public bool IsCreateDialogOpen
    {
        get => _isCreateDialogOpen;
        set => SetProperty(ref _isCreateDialogOpen, value);
    }

    private bool _isEndDialogOpen;
    public bool IsEndDialogOpen
    {
        get => _isEndDialogOpen;
        set => SetProperty(ref _isEndDialogOpen, value);
    }

    private DriverVehicleAssignmentDto? _selectedAssignment;
    public DriverVehicleAssignmentDto? SelectedAssignment
    {
        get => _selectedAssignment;
        set => SetProperty(ref _selectedAssignment, value);
    }

    // Available Drivers and Vehicles for assignment creation
    public ObservableCollection<DriverListDto> AvailableDrivers { get; } = [];
    public ObservableCollection<VehicleListDto> AvailableVehicles { get; } = [];

    // Create Assignment Form Fields
    private DriverListDto? _selectedDriverForAssign;
    public DriverListDto? SelectedDriverForAssign
    {
        get => _selectedDriverForAssign;
        set => SetProperty(ref _selectedDriverForAssign, value);
    }

    private VehicleListDto? _selectedVehicleForAssign;
    public VehicleListDto? SelectedVehicleForAssign
    {
        get => _selectedVehicleForAssign;
        set
        {
            if (SetProperty(ref _selectedVehicleForAssign, value) && value != null)
            {
                NewDailyTarget = value.ExpectedDailyRemittance;
                OnPropertyChanged(nameof(NewDailyTarget));
            }
        }
    }

    public DateTime NewStartDate { get; set; } = DateTime.UtcNow.Date;
    public DateTime? NewEndDate { get; set; }
    public decimal NewDailyTarget { get; set; } = 8000m;
    public string? NewNotes { get; set; }

    // End Assignment Form Fields
    public DateTime EndAssignmentDate { get; set; } = DateTime.UtcNow.Date;
    public string? EndAssignmentNotes { get; set; }

    public IAsyncRelayCommand LoadAssignmentsCommand { get; }
    public IRelayCommand OpenCreateDialogCommand { get; }
    public IRelayCommand CloseCreateDialogCommand { get; }
    public IAsyncRelayCommand SaveAssignmentCommand { get; }
    public IRelayCommand<DriverVehicleAssignmentDto> OpenEndDialogCommand { get; }
    public IRelayCommand CloseEndDialogCommand { get; }
    public IAsyncRelayCommand SaveEndAssignmentCommand { get; }

    public AssignmentsViewModel(
        IDriverAssignmentService assignmentService,
        IVehicleService vehicleService,
        IDriverService driverService)
    {
        _assignmentService = assignmentService;
        _vehicleService = vehicleService;
        _driverService = driverService;

        LoadAssignmentsCommand = new AsyncRelayCommand(LoadAssignmentsAsync);
        OpenCreateDialogCommand = new RelayCommand(OpenCreateDialog);
        CloseCreateDialogCommand = new RelayCommand(() => IsCreateDialogOpen = false);
        SaveAssignmentCommand = new AsyncRelayCommand(SaveAssignmentAsync);
        OpenEndDialogCommand = new RelayCommand<DriverVehicleAssignmentDto>(OpenEndDialog);
        CloseEndDialogCommand = new RelayCommand(() => IsEndDialogOpen = false);
        SaveEndAssignmentCommand = new AsyncRelayCommand(SaveEndAssignmentAsync);
    }

    public async Task InitializeAsync()
    {
        await LoadAssignmentsAsync();
    }

    public async Task LoadAssignmentsAsync()
    {
        IsBusy = true;
        try
        {
            var list = await _assignmentService.GetAllAssignmentsAsync(activeOnly: ActiveOnlyFilter ? true : null);
            Assignments = [.. list];
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed to load assignments: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async void OpenCreateDialog()
    {
        IsBusy = true;
        try
        {
            var drivers = await _driverService.GetDriversAsync(status: DriverStatus.Active);
            AvailableDrivers.Clear();
            foreach (var d in drivers)
                AvailableDrivers.Add(d);

            // Fetch vehicles and strictly filter out Sold vehicles
            var vehicles = await _vehicleService.GetVehiclesAsync();
            AvailableVehicles.Clear();
            foreach (var v in vehicles.Where(v => v.Status != VehicleStatus.Sold && v.Status != VehicleStatus.Inactive))
                AvailableVehicles.Add(v);

            SelectedDriverForAssign = AvailableDrivers.FirstOrDefault();
            SelectedVehicleForAssign = AvailableVehicles.FirstOrDefault();
            NewStartDate = DateTime.UtcNow.Date;
            NewEndDate = null;
            NewDailyTarget = SelectedVehicleForAssign?.ExpectedDailyRemittance ?? 8000m;
            NewNotes = string.Empty;

            OnPropertyChanged(nameof(NewStartDate));
            OnPropertyChanged(nameof(NewEndDate));
            OnPropertyChanged(nameof(NewDailyTarget));
            OnPropertyChanged(nameof(NewNotes));

            IsCreateDialogOpen = true;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task SaveAssignmentAsync()
    {
        if (SelectedDriverForAssign == null || SelectedVehicleForAssign == null)
        {
            StatusMessage = "Please select both a driver and a vehicle.";
            return;
        }

        IsBusy = true;
        try
        {
            var dto = new CreateAssignmentDto(
                DriverId: SelectedDriverForAssign.Id,
                VehicleId: SelectedVehicleForAssign.Id,
                StartDate: NewStartDate,
                EndDate: NewEndDate,
                DailyTarget: NewDailyTarget > 0 ? NewDailyTarget : SelectedVehicleForAssign.ExpectedDailyRemittance,
                Notes: NewNotes
            );

            var result = await _assignmentService.CreateAssignmentAsync(dto);
            if (result.IsSuccess)
            {
                IsCreateDialogOpen = false;
                StatusMessage = $"Assigned '{SelectedDriverForAssign.FullName}' to '{SelectedVehicleForAssign.RegistrationNumber}' successfully!";
                await LoadAssignmentsAsync();
            }
            else
            {
                StatusMessage = result.ErrorMessage ?? "Failed to assign driver.";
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

    private void OpenEndDialog(DriverVehicleAssignmentDto? assignment)
    {
        if (assignment == null) return;
        SelectedAssignment = assignment;
        EndAssignmentDate = DateTime.UtcNow.Date;
        EndAssignmentNotes = string.Empty;
        OnPropertyChanged(nameof(EndAssignmentDate));
        OnPropertyChanged(nameof(EndAssignmentNotes));
        IsEndDialogOpen = true;
    }

    private async Task SaveEndAssignmentAsync()
    {
        if (SelectedAssignment == null) return;

        IsBusy = true;
        try
        {
            var result = await _assignmentService.EndAssignmentAsync(SelectedAssignment.Id, EndAssignmentDate, EndAssignmentNotes);
            if (result.IsSuccess)
            {
                IsEndDialogOpen = false;
                StatusMessage = $"Assignment for '{SelectedAssignment.DriverName}' concluded.";
                await LoadAssignmentsAsync();
            }
            else
            {
                StatusMessage = result.ErrorMessage ?? "Failed to conclude assignment.";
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
