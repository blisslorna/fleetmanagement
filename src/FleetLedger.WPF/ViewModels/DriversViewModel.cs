using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Enums;

namespace FleetLedger.WPF.ViewModels;

public class DriversViewModel : ViewModelBase
{
    private readonly IDriverService _driverService;
    private readonly IDriverAssignmentService _assignmentService;

    private ObservableCollection<DriverListDto> _drivers = [];
    public ObservableCollection<DriverListDto> Drivers
    {
        get => _drivers;
        set => SetProperty(ref _drivers, value);
    }

    private DriverListDto? _selectedDriver;
    public DriverListDto? SelectedDriver
    {
        get => _selectedDriver;
        set
        {
            if (SetProperty(ref _selectedDriver, value) && value != null)
            {
                _ = LoadDriverDetailAsync(value.Id);
            }
        }
    }

    private DriverDetailDto? _selectedDriverDetail;
    public DriverDetailDto? SelectedDriverDetail
    {
        get => _selectedDriverDetail;
        set => SetProperty(ref _selectedDriverDetail, value);
    }

    private ObservableCollection<DriverAliasDto> _driverAliases = [];
    public ObservableCollection<DriverAliasDto> DriverAliases
    {
        get => _driverAliases;
        set => SetProperty(ref _driverAliases, value);
    }

    private ObservableCollection<DriverVehicleAssignmentDto> _driverAssignments = [];
    public ObservableCollection<DriverVehicleAssignmentDto> DriverAssignments
    {
        get => _driverAssignments;
        set => SetProperty(ref _driverAssignments, value);
    }

    private string _searchText = string.Empty;
    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value))
            {
                _ = LoadDriversAsync();
            }
        }
    }

    private DriverStatus? _selectedStatusFilter;
    public DriverStatus? SelectedStatusFilter
    {
        get => _selectedStatusFilter;
        set
        {
            if (SetProperty(ref _selectedStatusFilter, value))
            {
                _ = LoadDriversAsync();
            }
        }
    }

    private bool _isDetailViewOpen;
    public bool IsDetailViewOpen
    {
        get => _isDetailViewOpen;
        set => SetProperty(ref _isDetailViewOpen, value);
    }

    private bool _isCreateDialogOpen;
    public bool IsCreateDialogOpen
    {
        get => _isCreateDialogOpen;
        set => SetProperty(ref _isCreateDialogOpen, value);
    }

    private bool _isAddAliasDialogOpen;
    public bool IsAddAliasDialogOpen
    {
        get => _isAddAliasDialogOpen;
        set => SetProperty(ref _isAddAliasDialogOpen, value);
    }

    // Driver Create Form
    public string NewFullName { get; set; } = string.Empty;
    public string NewNationalId { get; set; } = string.Empty;
    public string NewPhone { get; set; } = string.Empty;
    public string? NewAltPhone { get; set; }
    public string? NewAddress { get; set; }
    public string? NewPrimaryBankName { get; set; }

    // Alias Form
    public string NewAliasName { get; set; } = string.Empty;
    public bool NewAliasIsPrimary { get; set; }

    public IAsyncRelayCommand LoadDriversCommand { get; }
    public IRelayCommand OpenCreateDialogCommand { get; }
    public IRelayCommand CloseCreateDialogCommand { get; }
    public IAsyncRelayCommand SaveDriverCommand { get; }
    public IRelayCommand OpenAddAliasDialogCommand { get; }
    public IRelayCommand CloseAddAliasDialogCommand { get; }
    public IAsyncRelayCommand SaveAliasCommand { get; }
    public IAsyncRelayCommand<int> SetPrimaryAliasCommand { get; }
    public IAsyncRelayCommand<int> RemoveAliasCommand { get; }
    public IAsyncRelayCommand<DriverStatus> ChangeStatusCommand { get; }
    public IRelayCommand BackToListCommand { get; }

    public DriversViewModel(
        IDriverService driverService,
        IDriverAssignmentService assignmentService)
    {
        _driverService = driverService;
        _assignmentService = assignmentService;

        LoadDriversCommand = new AsyncRelayCommand(LoadDriversAsync);
        OpenCreateDialogCommand = new RelayCommand(OpenCreateDialog);
        CloseCreateDialogCommand = new RelayCommand(() => IsCreateDialogOpen = false);
        SaveDriverCommand = new AsyncRelayCommand(SaveDriverAsync);
        OpenAddAliasDialogCommand = new RelayCommand(() => { NewAliasName = string.Empty; NewAliasIsPrimary = false; IsAddAliasDialogOpen = true; OnPropertyChanged(nameof(NewAliasName)); OnPropertyChanged(nameof(NewAliasIsPrimary)); });
        CloseAddAliasDialogCommand = new RelayCommand(() => IsAddAliasDialogOpen = false);
        SaveAliasCommand = new AsyncRelayCommand(SaveAliasAsync);
        SetPrimaryAliasCommand = new AsyncRelayCommand<int>(SetPrimaryAliasAsync);
        RemoveAliasCommand = new AsyncRelayCommand<int>(RemoveAliasAsync);
        ChangeStatusCommand = new AsyncRelayCommand<DriverStatus>(ChangeStatusAsync);
        BackToListCommand = new RelayCommand(() => IsDetailViewOpen = false);
    }

    public async Task InitializeAsync()
    {
        await LoadDriversAsync();
    }

    public async Task LoadDriversAsync()
    {
        IsBusy = true;
        try
        {
            var list = await _driverService.GetDriversAsync(SearchText, SelectedStatusFilter);
            Drivers = [.. list];
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed to load drivers: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task LoadDriverDetailAsync(int driverId)
    {
        IsBusy = true;
        try
        {
            SelectedDriverDetail = await _driverService.GetDriverDetailAsync(driverId);
            var aliases = await _driverService.GetAliasesForDriverAsync(driverId);
            DriverAliases = [.. aliases];

            var assignments = await _assignmentService.GetAssignmentHistoryForDriverAsync(driverId);
            DriverAssignments = [.. assignments];

            IsDetailViewOpen = true;
        }
        catch (Exception ex)
        {
            StatusMessage = $"Error loading driver details: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void OpenCreateDialog()
    {
        NewFullName = string.Empty;
        NewNationalId = string.Empty;
        NewPhone = string.Empty;
        NewAltPhone = null;
        NewAddress = null;
        NewPrimaryBankName = string.Empty;
        IsCreateDialogOpen = true;
        OnPropertyChanged(nameof(NewFullName));
        OnPropertyChanged(nameof(NewNationalId));
        OnPropertyChanged(nameof(NewPhone));
        OnPropertyChanged(nameof(NewAltPhone));
        OnPropertyChanged(nameof(NewAddress));
        OnPropertyChanged(nameof(NewPrimaryBankName));
    }

    private async Task SaveDriverAsync()
    {
        if (string.IsNullOrWhiteSpace(NewFullName) || string.IsNullOrWhiteSpace(NewNationalId) || string.IsNullOrWhiteSpace(NewPhone))
        {
            StatusMessage = "Full Name, National ID, and Phone Number are required.";
            return;
        }

        IsBusy = true;
        try
        {
            var dto = new CreateDriverDto(
                FullName: NewFullName,
                NationalId: NewNationalId,
                PhoneNumber: NewPhone,
                AlternativePhone: NewAltPhone,
                Address: NewAddress,
                EmploymentStartDate: DateTime.UtcNow.Date,
                Notes: null,
                PrimaryBankPaymentName: string.IsNullOrWhiteSpace(NewPrimaryBankName) ? NewFullName : NewPrimaryBankName
            );

            var result = await _driverService.CreateDriverAsync(dto);
            if (result.IsSuccess)
            {
                IsCreateDialogOpen = false;
                StatusMessage = $"Driver '{result.Value!.FullName}' registered successfully!";
                await LoadDriversAsync();
            }
            else
            {
                StatusMessage = result.ErrorMessage ?? "Failed to register driver.";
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

    private async Task SaveAliasAsync()
    {
        if (SelectedDriverDetail == null || string.IsNullOrWhiteSpace(NewAliasName))
        {
            StatusMessage = "Alias name cannot be empty.";
            return;
        }

        IsBusy = true;
        try
        {
            var result = await _driverService.AddAliasAsync(SelectedDriverDetail.Id, NewAliasName, NewAliasIsPrimary);
            if (result.IsSuccess)
            {
                IsAddAliasDialogOpen = false;
                StatusMessage = $"Payment alias '{result.Value!.RecognizedName}' added!";
                await LoadDriverDetailAsync(SelectedDriverDetail.Id);
                await LoadDriversAsync();
            }
            else
            {
                StatusMessage = result.ErrorMessage ?? "Failed to add alias.";
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"Error adding alias: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task SetPrimaryAliasAsync(int aliasId)
    {
        if (SelectedDriverDetail == null) return;

        IsBusy = true;
        try
        {
            var result = await _driverService.SetPrimaryAliasAsync(aliasId);
            if (result.IsSuccess)
            {
                StatusMessage = "Primary alias updated.";
                await LoadDriverDetailAsync(SelectedDriverDetail.Id);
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

    private async Task RemoveAliasAsync(int aliasId)
    {
        if (SelectedDriverDetail == null) return;

        IsBusy = true;
        try
        {
            var result = await _driverService.RemoveAliasAsync(aliasId);
            if (result.IsSuccess)
            {
                StatusMessage = "Alias removed.";
                await LoadDriverDetailAsync(SelectedDriverDetail.Id);
                await LoadDriversAsync();
            }
            else
            {
                StatusMessage = result.ErrorMessage ?? "Failed to remove alias.";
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

    private async Task ChangeStatusAsync(DriverStatus newStatus)
    {
        if (SelectedDriverDetail == null) return;

        IsBusy = true;
        try
        {
            var result = await _driverService.ChangeDriverStatusAsync(SelectedDriverDetail.Id, newStatus);
            if (result.IsSuccess)
            {
                StatusMessage = $"Driver status updated to {newStatus}.";
                await LoadDriverDetailAsync(SelectedDriverDetail.Id);
                await LoadDriversAsync();
            }
            else
            {
                StatusMessage = result.ErrorMessage ?? "Failed to update driver status.";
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
