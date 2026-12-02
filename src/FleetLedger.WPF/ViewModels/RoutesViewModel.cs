using System;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;

namespace FleetLedger.WPF.ViewModels;

public class RoutesViewModel : ViewModelBase
{
    private readonly IRouteService _routeService;

    private ObservableCollection<RouteListDto> _routes = [];
    public ObservableCollection<RouteListDto> Routes
    {
        get => _routes;
        set => SetProperty(ref _routes, value);
    }

    private string _searchText = string.Empty;
    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value))
            {
                _ = LoadRoutesAsync();
            }
        }
    }

    private bool _isCreateDialogOpen;
    public bool IsCreateDialogOpen
    {
        get => _isCreateDialogOpen;
        set => SetProperty(ref _isCreateDialogOpen, value);
    }

    // Route Form Fields
    public string NewRouteName { get; set; } = string.Empty;
    public string NewStartingPoint { get; set; } = string.Empty;
    public string NewDestination { get; set; } = string.Empty;
    public string? NewDescription { get; set; }
    public string? NewSacco { get; set; }
    public decimal NewStandardDailyTarget { get; set; } = 8000m;

    public IAsyncRelayCommand LoadRoutesCommand { get; }
    public IRelayCommand OpenCreateDialogCommand { get; }
    public IRelayCommand CloseCreateDialogCommand { get; }
    public IAsyncRelayCommand SaveRouteCommand { get; }
    public IAsyncRelayCommand<int> DeactivateRouteCommand { get; }

    public RoutesViewModel(IRouteService routeService)
    {
        _routeService = routeService;

        LoadRoutesCommand = new AsyncRelayCommand(LoadRoutesAsync);
        OpenCreateDialogCommand = new RelayCommand(OpenCreateDialog);
        CloseCreateDialogCommand = new RelayCommand(() => IsCreateDialogOpen = false);
        SaveRouteCommand = new AsyncRelayCommand(SaveRouteAsync);
        DeactivateRouteCommand = new AsyncRelayCommand<int>(DeactivateRouteAsync);
    }

    public async Task InitializeAsync()
    {
        await LoadRoutesAsync();
    }

    public async Task LoadRoutesAsync()
    {
        IsBusy = true;
        try
        {
            var list = await _routeService.GetRoutesAsync(SearchText);
            Routes = [.. list];
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed to load routes: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void OpenCreateDialog()
    {
        NewRouteName = string.Empty;
        NewStartingPoint = string.Empty;
        NewDestination = string.Empty;
        NewDescription = string.Empty;
        NewSacco = string.Empty;
        NewStandardDailyTarget = 8000m;

        OnPropertyChanged(nameof(NewRouteName));
        OnPropertyChanged(nameof(NewStartingPoint));
        OnPropertyChanged(nameof(NewDestination));
        OnPropertyChanged(nameof(NewDescription));
        OnPropertyChanged(nameof(NewSacco));
        OnPropertyChanged(nameof(NewStandardDailyTarget));

        IsCreateDialogOpen = true;
    }

    private async Task SaveRouteAsync()
    {
        if (string.IsNullOrWhiteSpace(NewRouteName) || string.IsNullOrWhiteSpace(NewStartingPoint) || string.IsNullOrWhiteSpace(NewDestination))
        {
            StatusMessage = "Route Name, Starting Point, and Destination are required.";
            return;
        }

        IsBusy = true;
        try
        {
            var dto = new CreateRouteDto(
                RouteName: NewRouteName,
                StartingPoint: NewStartingPoint,
                Destination: NewDestination,
                Description: NewDescription,
                Sacco: NewSacco,
                StandardDailyTarget: NewStandardDailyTarget
            );

            var result = await _routeService.CreateRouteAsync(dto);
            if (result.IsSuccess)
            {
                IsCreateDialogOpen = false;
                StatusMessage = $"Route '{result.Value!.RouteName}' added successfully!";
                await LoadRoutesAsync();
            }
            else
            {
                StatusMessage = result.ErrorMessage ?? "Failed to add route.";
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

    private async Task DeactivateRouteAsync(int routeId)
    {
        IsBusy = true;
        try
        {
            var result = await _routeService.DeleteRouteAsync(routeId);
            if (result.IsSuccess)
            {
                StatusMessage = "Route deactivated.";
                await LoadRoutesAsync();
            }
            else
            {
                StatusMessage = result.ErrorMessage ?? "Failed to deactivate route.";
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
