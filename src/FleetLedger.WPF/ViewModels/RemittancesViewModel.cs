using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.Input;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Enums;

namespace FleetLedger.WPF.ViewModels;

public class RemittancesViewModel : ViewModelBase
{
    private readonly IDailyRemittanceService _remittanceService;
    private readonly IPaymentAllocationService _allocationService;

    private DateTime _selectedDate = DateTime.Today;
    public DateTime SelectedDate
    {
        get => _selectedDate;
        set
        {
            if (SetProperty(ref _selectedDate, value))
            {
                _ = LoadDailyRemittancesAsync();
            }
        }
    }

    private FleetDailySummaryDto? _dailySummary;
    public FleetDailySummaryDto? DailySummary
    {
        get => _dailySummary;
        set => SetProperty(ref _dailySummary, value);
    }

    private ObservableCollection<RemittanceItemDto> _remittances = [];
    public ObservableCollection<RemittanceItemDto> Remittances
    {
        get => _remittances;
        set => SetProperty(ref _remittances, value);
    }

    private List<RemittanceItemDto> _allRemittancesCache = [];

    private RemittanceItemDto? _selectedRemittance;
    public RemittanceItemDto? SelectedRemittance
    {
        get => _selectedRemittance;
        set => SetProperty(ref _selectedRemittance, value);
    }

    private string _searchTerm = string.Empty;
    public string SearchTerm
    {
        get => _searchTerm;
        set
        {
            if (SetProperty(ref _searchTerm, value))
            {
                ApplyFilter();
            }
        }
    }

    // 0 = All, 1 = Fully Paid, 2 = Underpaid, 3 = Pending, 4 = Overpaid, 5 = Exempted
    private int _selectedFilterIndex = 0;
    public int SelectedFilterIndex
    {
        get => _selectedFilterIndex;
        set
        {
            if (SetProperty(ref _selectedFilterIndex, value))
            {
                ApplyFilter();
            }
        }
    }

    // Modal Visibility & Form State
    private bool _isAllocationModalOpen;
    public bool IsAllocationModalOpen
    {
        get => _isAllocationModalOpen;
        set => SetProperty(ref _isAllocationModalOpen, value);
    }

    private ObservableCollection<UnallocatedPaymentItemDto> _unallocatedPayments = [];
    public ObservableCollection<UnallocatedPaymentItemDto> UnallocatedPayments
    {
        get => _unallocatedPayments;
        set => SetProperty(ref _unallocatedPayments, value);
    }

    private UnallocatedPaymentItemDto? _selectedPayment;
    public UnallocatedPaymentItemDto? SelectedPayment
    {
        get => _selectedPayment;
        set
        {
            if (SetProperty(ref _selectedPayment, value) && value != null)
            {
                if (SelectedRemittance != null)
                {
                    AllocationAmount = Math.Min(value.RemainingAmount, SelectedRemittance.OutstandingDeficit > 0 ? SelectedRemittance.OutstandingDeficit : value.RemainingAmount);
                }
                else
                {
                    AllocationAmount = value.RemainingAmount;
                }
            }
        }
    }

    private decimal _allocationAmount;
    public decimal AllocationAmount
    {
        get => _allocationAmount;
        set => SetProperty(ref _allocationAmount, value);
    }

    private string _allocationNotes = string.Empty;
    public string AllocationNotes
    {
        get => _allocationNotes;
        set => SetProperty(ref _allocationNotes, value);
    }

    // Target Adjustment Modal
    private bool _isAdjustTargetModalOpen;
    public bool IsAdjustTargetModalOpen
    {
        get => _isAdjustTargetModalOpen;
        set => SetProperty(ref _isAdjustTargetModalOpen, value);
    }

    private decimal _targetAdjustmentAmount;
    public decimal TargetAdjustmentAmount
    {
        get => _targetAdjustmentAmount;
        set
        {
            if (SetProperty(ref _targetAdjustmentAmount, value))
            {
                if (SelectedRemittance != null)
                {
                    PreviewEffectiveTarget = Math.Max(0m, SelectedRemittance.EffectiveTarget + value);
                }
            }
        }
    }

    private decimal _previewEffectiveTarget;
    public decimal PreviewEffectiveTarget
    {
        get => _previewEffectiveTarget;
        set => SetProperty(ref _previewEffectiveTarget, value);
    }

    private string _targetAdjustmentReason = string.Empty;
    public string TargetAdjustmentReason
    {
        get => _targetAdjustmentReason;
        set => SetProperty(ref _targetAdjustmentReason, value);
    }

    // Breakdown Modal
    private bool _isBreakdownModalOpen;
    public bool IsBreakdownModalOpen
    {
        get => _isBreakdownModalOpen;
        set => SetProperty(ref _isBreakdownModalOpen, value);
    }

    private RemittanceDetailDto? _remittanceDetail;
    public RemittanceDetailDto? RemittanceDetail
    {
        get => _remittanceDetail;
        set => SetProperty(ref _remittanceDetail, value);
    }

    // Commands
    public IAsyncRelayCommand RefreshCommand { get; }
    public IRelayCommand PreviousDayCommand { get; }
    public IRelayCommand NextDayCommand { get; }
    public IRelayCommand TodayCommand { get; }
    public IRelayCommand YesterdayCommand { get; }
    public IAsyncRelayCommand AutoAllocateAllCommand { get; }
    public IAsyncRelayCommand<RemittanceItemDto> OpenAllocationDrawerCommand { get; }
    public IAsyncRelayCommand SubmitAllocationCommand { get; }
    public IRelayCommand CloseAllocationDrawerCommand { get; }
    public IRelayCommand<RemittanceItemDto> OpenTargetAdjustmentCommand { get; }
    public IAsyncRelayCommand SubmitTargetAdjustmentCommand { get; }
    public IRelayCommand CloseTargetAdjustmentCommand { get; }
    public IAsyncRelayCommand<RemittanceItemDto> OpenBreakdownCommand { get; }
    public IRelayCommand CloseBreakdownCommand { get; }
    public IAsyncRelayCommand<RemittanceItemDto> ToggleExemptCommand { get; }
    public IAsyncRelayCommand ToggleDayStatusAsyncCommand { get; }
    public IAsyncRelayCommand RebuildCacheCommand { get; }

    public RemittancesViewModel(
        IDailyRemittanceService remittanceService,
        IPaymentAllocationService allocationService)
    {
        _remittanceService = remittanceService;
        _allocationService = allocationService;

        RefreshCommand = new AsyncRelayCommand(LoadDailyRemittancesAsync);
        PreviousDayCommand = new RelayCommand(() => SelectedDate = SelectedDate.AddDays(-1));
        NextDayCommand = new RelayCommand(() => SelectedDate = SelectedDate.AddDays(1));
        TodayCommand = new RelayCommand(() => SelectedDate = DateTime.Today);
        YesterdayCommand = new RelayCommand(() => SelectedDate = DateTime.Today.AddDays(-1));

        AutoAllocateAllCommand = new AsyncRelayCommand(ExecuteAutoAllocateAllAsync);
        OpenAllocationDrawerCommand = new AsyncRelayCommand<RemittanceItemDto>(ExecuteOpenAllocationDrawerAsync);
        SubmitAllocationCommand = new AsyncRelayCommand(ExecuteSubmitAllocationAsync);
        CloseAllocationDrawerCommand = new RelayCommand(() => IsAllocationModalOpen = false);

        OpenTargetAdjustmentCommand = new RelayCommand<RemittanceItemDto>(ExecuteOpenTargetAdjustment);
        SubmitTargetAdjustmentCommand = new AsyncRelayCommand(ExecuteSubmitTargetAdjustmentAsync);
        CloseTargetAdjustmentCommand = new RelayCommand(() => IsAdjustTargetModalOpen = false);

        OpenBreakdownCommand = new AsyncRelayCommand<RemittanceItemDto>(ExecuteOpenBreakdownAsync);
        CloseBreakdownCommand = new RelayCommand(() => IsBreakdownModalOpen = false);

        ToggleExemptCommand = new AsyncRelayCommand<RemittanceItemDto>(ExecuteToggleExemptAsync);
        ToggleDayStatusAsyncCommand = new AsyncRelayCommand(ExecuteToggleDayStatusAsync);
        RebuildCacheCommand = new AsyncRelayCommand(ExecuteRebuildCacheAsync);
    }

    public async Task InitializeAsync()
    {
        await LoadDailyRemittancesAsync();
    }

    public async Task LoadDailyRemittancesAsync()
    {
        IsBusy = true;
        StatusMessage = "Loading daily remittances...";
        try
        {
            var list = await _remittanceService.GetOrCreateDailyRemittancesForDateAsync(SelectedDate, respectVehicleInceptionDate: true);
            _allRemittancesCache = [.. list];
            DailySummary = await _remittanceService.GetFleetDailySummaryAsync(SelectedDate, respectVehicleInceptionDate: true);

            ApplyFilter();
            StatusMessage = $"Loaded {list.Count} remittances for {SelectedDate:yyyy-MM-dd}.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Error loading remittances: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void ApplyFilter()
    {
        var filtered = _allRemittancesCache.AsEnumerable();

        if (!string.IsNullOrWhiteSpace(SearchTerm))
        {
            var term = SearchTerm.Trim().ToLower();
            filtered = filtered.Where(r =>
                r.VehicleRegistration.Contains(term, StringComparison.CurrentCultureIgnoreCase) ||
                (r.DriverName != null && r.DriverName.Contains(term, StringComparison.CurrentCultureIgnoreCase)) ||
                (r.RouteName != null && r.RouteName.Contains(term, StringComparison.CurrentCultureIgnoreCase)));
        }

        filtered = SelectedFilterIndex switch
        {
            1 => filtered.Where(r => r.Status == DailyRemittanceStatus.FullyPaid),
            2 => filtered.Where(r => r.Status == DailyRemittanceStatus.Underpaid),
            3 => filtered.Where(r => r.Status == DailyRemittanceStatus.Pending),
            4 => filtered.Where(r => r.Status == DailyRemittanceStatus.Overpaid),
            5 => filtered.Where(r => r.Status == DailyRemittanceStatus.Exempted),
            _ => filtered
        };

        Remittances = [.. filtered];
    }

    private async Task ExecuteAutoAllocateAllAsync()
    {
        IsBusy = true;
        StatusMessage = "Running automated payment allocation across all pending payments...";
        try
        {
            var result = await _allocationService.AutoAllocateAllUnallocatedPaymentsAsync();
            await LoadDailyRemittancesAsync();
            MessageBox.Show(
                $"Auto-Allocation Complete!\n\nPayments Processed: {result.TotalPaymentsProcessed}\nAllocations Created: {result.TotalAllocationsCreated}\nTotal Allocated: KES {result.TotalAmountAllocated:N2}\nAffected Vehicles: {result.AffectedVehiclesCount}",
                "Auto-Allocation Finished",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            StatusMessage = $"Auto-allocation failed: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task ExecuteOpenAllocationDrawerAsync(RemittanceItemDto? item)
    {
        if (item == null) return;
        SelectedRemittance = item;

        IsBusy = true;
        try
        {
            var unallocated = await _allocationService.GetUnallocatedPaymentsForVehicleAsync(item.VehicleId);
            UnallocatedPayments = [.. unallocated];
            SelectedPayment = unallocated.Count > 0 ? unallocated[0] : null;
            AllocationNotes = $"Manual allocation to {item.VehicleRegistration} on {item.RemittanceDate:yyyy-MM-dd}";
            IsAllocationModalOpen = true;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task ExecuteSubmitAllocationAsync()
    {
        if (SelectedRemittance == null || SelectedPayment == null)
        {
            MessageBox.Show("Please select a valid payment to allocate.", "Missing Information", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (AllocationAmount <= 0m)
        {
            MessageBox.Show("Allocation amount must be greater than zero.", "Invalid Amount", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        IsBusy = true;
        try
        {
            var result = await _allocationService.AllocatePaymentAsync(
                SelectedPayment.PaymentId,
                SelectedRemittance.Id,
                AllocationAmount,
                AllocationNotes);

            if (result.IsSuccess)
            {
                IsAllocationModalOpen = false;
                await LoadDailyRemittancesAsync();
                MessageBox.Show($"Successfully allocated KES {AllocationAmount:N2} to {SelectedRemittance.VehicleRegistration}!", "Allocation Saved", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
            {
                MessageBox.Show($"Allocation failed:\n{result.ErrorMessage}", "Allocation Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void ExecuteOpenTargetAdjustment(RemittanceItemDto? item)
    {
        if (item == null) return;
        SelectedRemittance = item;
        TargetAdjustmentAmount = 0m;
        PreviewEffectiveTarget = item.EffectiveTarget;
        TargetAdjustmentReason = "Operating conditions adjustment";
        IsAdjustTargetModalOpen = true;
    }

    private async Task ExecuteSubmitTargetAdjustmentAsync()
    {
        if (SelectedRemittance == null) return;

        if (string.IsNullOrWhiteSpace(TargetAdjustmentReason))
        {
            MessageBox.Show("An adjustment reason is mandatory.", "Missing Reason", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (PreviewEffectiveTarget < 0m)
        {
            MessageBox.Show("Effective target cannot be negative.", "Invalid Target", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        IsBusy = true;
        try
        {
            var dto = new UpdateRemittanceTargetDto(
                SelectedRemittance.Id,
                TargetAdjustmentAmount,
                TargetAdjustmentReason.Trim(),
                "Owner");

            var res = await _remittanceService.AdjustDailyTargetAsync(dto);
            if (res.IsSuccess)
            {
                IsAdjustTargetModalOpen = false;
                await LoadDailyRemittancesAsync();
                MessageBox.Show($"Target adjusted for {SelectedRemittance.VehicleRegistration}. Effective Target is now KES {res.Value!.EffectiveTarget:N2}.", "Target Updated", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
            {
                MessageBox.Show($"Failed to adjust target:\n{res.ErrorMessage}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task ExecuteOpenBreakdownAsync(RemittanceItemDto? item)
    {
        if (item == null) return;
        SelectedRemittance = item;

        IsBusy = true;
        try
        {
            var detailRes = await _remittanceService.GetRemittanceDetailAsync(item.Id);
            if (detailRes.IsSuccess)
            {
                RemittanceDetail = detailRes.Value;
                IsBreakdownModalOpen = true;
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task ExecuteToggleExemptAsync(RemittanceItemDto? item)
    {
        if (item == null) return;

        var confirm = MessageBox.Show(
            $"Are you sure you want to exempt {item.VehicleRegistration} for {item.RemittanceDate:yyyy-MM-dd}?\n\nTarget will be set to 0 and marked Exempted.",
            "Confirm Exemption",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes) return;

        IsBusy = true;
        try
        {
            await _remittanceService.SetRemittanceExemptStatusAsync(new ExemptRemittanceDto(item.Id, "Off-duty / Scheduled rest day"));
            await LoadDailyRemittancesAsync();
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task ExecuteToggleDayStatusAsync()
    {
        if (DailySummary == null) return;

        bool isCurrentlyOpen = DailySummary.DayStatus == DailyRemittanceDayStatus.Open;
        string actionText = isCurrentlyOpen ? "Close Operating Day" : "Reopen Operating Day";

        var confirm = MessageBox.Show(
            isCurrentlyOpen
                ? $"Close operating day for {SelectedDate:yyyy-MM-dd}?\n\nPending vehicles with zero remittances will transition to Underpaid."
                : $"Reopen operating day for {SelectedDate:yyyy-MM-dd}?",
            $"Confirm {actionText}",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes) return;

        IsBusy = true;
        try
        {
            if (isCurrentlyOpen)
            {
                await _remittanceService.CloseOperatingDayAsync(SelectedDate);
            }
            else
            {
                await _remittanceService.ReopenOperatingDayAsync(SelectedDate);
            }
            await LoadDailyRemittancesAsync();
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task ExecuteRebuildCacheAsync()
    {
        IsBusy = true;
        StatusMessage = "Rebuilding CachedAllocatedAmount from active payment_allocations table...";
        try
        {
            var res = await _remittanceService.RebuildAllocationsCacheAsync();
            await LoadDailyRemittancesAsync();
            MessageBox.Show($"Cache Rebuilt Successfully!\n\nUpdated {res.Value} remittances to match raw database allocations.", "Cache Rebuilt", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            StatusMessage = $"Cache rebuild failed: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }
}
