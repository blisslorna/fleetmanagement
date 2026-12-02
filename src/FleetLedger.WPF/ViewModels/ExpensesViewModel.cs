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

public class ExpensesViewModel : ViewModelBase
{
    private readonly IExpenseService _expenseService;
    private readonly IVehicleService _vehicleService;

    private ExpenseSummaryDto? _summary;
    public ExpenseSummaryDto? Summary
    {
        get => _summary;
        set => SetProperty(ref _summary, value);
    }

    private ObservableCollection<ExpenseDto> _expenses = [];
    public ObservableCollection<ExpenseDto> Expenses
    {
        get => _expenses;
        set => SetProperty(ref _expenses, value);
    }

    private ObservableCollection<VehicleListDto> _vehicles = [];
    public ObservableCollection<VehicleListDto> Vehicles
    {
        get => _vehicles;
        set => SetProperty(ref _vehicles, value);
    }

    // Filter controls
    // 0 = All, 1 = Vehicle Specific, 2 = Fleet General
    private int _selectedScopeFilterIndex = 0;
    public int SelectedScopeFilterIndex
    {
        get => _selectedScopeFilterIndex;
        set
        {
            if (SetProperty(ref _selectedScopeFilterIndex, value))
            {
                _ = LoadExpensesAsync();
            }
        }
    }

    private VehicleListDto? _selectedVehicleFilter;
    public VehicleListDto? SelectedVehicleFilter
    {
        get => _selectedVehicleFilter;
        set
        {
            if (SetProperty(ref _selectedVehicleFilter, value))
            {
                _ = LoadExpensesAsync();
            }
        }
    }

    private string _selectedCategoryFilter = "All Categories";
    public string SelectedCategoryFilter
    {
        get => _selectedCategoryFilter;
        set
        {
            if (SetProperty(ref _selectedCategoryFilter, value))
            {
                _ = LoadExpensesAsync();
            }
        }
    }

    private DateTime _startDateFilter = DateTime.Today.AddDays(-30);
    public DateTime StartDateFilter
    {
        get => _startDateFilter;
        set
        {
            if (SetProperty(ref _startDateFilter, value))
            {
                _ = LoadExpensesAsync();
            }
        }
    }

    private DateTime _endDateFilter = DateTime.Today;
    public DateTime EndDateFilter
    {
        get => _endDateFilter;
        set
        {
            if (SetProperty(ref _endDateFilter, value))
            {
                _ = LoadExpensesAsync();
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
                _ = LoadExpensesAsync();
            }
        }
    }

    private bool _includeVoided;
    public bool IncludeVoided
    {
        get => _includeVoided;
        set
        {
            if (SetProperty(ref _includeVoided, value))
            {
                _ = LoadExpensesAsync();
            }
        }
    }

    // Record / Edit Modal
    private bool _isRecordModalOpen;
    public bool IsRecordModalOpen
    {
        get => _isRecordModalOpen;
        set => SetProperty(ref _isRecordModalOpen, value);
    }

    private bool _isVehicleScopeSelected = true;
    public bool IsVehicleScopeSelected
    {
        get => _isVehicleScopeSelected;
        set
        {
            if (SetProperty(ref _isVehicleScopeSelected, value))
            {
                OnPropertyChanged(nameof(IsFleetGeneralScopeSelected));
            }
        }
    }

    public bool IsFleetGeneralScopeSelected
    {
        get => !_isVehicleScopeSelected;
        set => IsVehicleScopeSelected = !value;
    }

    private VehicleListDto? _formSelectedVehicle;
    public VehicleListDto? FormSelectedVehicle
    {
        get => _formSelectedVehicle;
        set => SetProperty(ref _formSelectedVehicle, value);
    }

    private ExpenseCategory _formCategory = ExpenseCategory.Fuel;
    public ExpenseCategory FormCategory
    {
        get => _formCategory;
        set => SetProperty(ref _formCategory, value);
    }

    private decimal _formAmount;
    public decimal FormAmount
    {
        get => _formAmount;
        set => SetProperty(ref _formAmount, value);
    }

    private DateTime _formExpenseDate = DateTime.Today;
    public DateTime FormExpenseDate
    {
        get => _formExpenseDate;
        set => SetProperty(ref _formExpenseDate, value);
    }

    private string _formDescription = string.Empty;
    public string FormDescription
    {
        get => _formDescription;
        set => SetProperty(ref _formDescription, value);
    }

    private string _formPaymentMethod = "Cash";
    public string FormPaymentMethod
    {
        get => _formPaymentMethod;
        set => SetProperty(ref _formPaymentMethod, value);
    }

    private string _formSupplier = string.Empty;
    public string FormSupplier
    {
        get => _formSupplier;
        set => SetProperty(ref _formSupplier, value);
    }

    private string _formReference = string.Empty;
    public string FormReference
    {
        get => _formReference;
        set => SetProperty(ref _formReference, value);
    }

    private string _formReceiptPath = string.Empty;
    public string FormReceiptPath
    {
        get => _formReceiptPath;
        set => SetProperty(ref _formReceiptPath, value);
    }

    private string _formNotes = string.Empty;
    public string FormNotes
    {
        get => _formNotes;
        set => SetProperty(ref _formNotes, value);
    }

    private int? _formOdometerReading;
    public int? FormOdometerReading
    {
        get => _formOdometerReading;
        set => SetProperty(ref _formOdometerReading, value);
    }

    private decimal? _formFuelLitres;
    public decimal? FormFuelLitres
    {
        get => _formFuelLitres;
        set => SetProperty(ref _formFuelLitres, value);
    }

    private decimal? _formPricePerLitre;
    public decimal? FormPricePerLitre
    {
        get => _formPricePerLitre;
        set => SetProperty(ref _formPricePerLitre, value);
    }

    private bool _formAlsoCreateMaintenanceRecord;
    public bool FormAlsoCreateMaintenanceRecord
    {
        get => _formAlsoCreateMaintenanceRecord;
        set => SetProperty(ref _formAlsoCreateMaintenanceRecord, value);
    }

    private MaintenanceType _formMaintenanceType = MaintenanceType.EngineService;
    public MaintenanceType FormMaintenanceType
    {
        get => _formMaintenanceType;
        set => SetProperty(ref _formMaintenanceType, value);
    }

    private string _formGarage = string.Empty;
    public string FormGarage
    {
        get => _formGarage;
        set => SetProperty(ref _formGarage, value);
    }

    // Void Modal
    private bool _isVoidModalOpen;
    public bool IsVoidModalOpen
    {
        get => _isVoidModalOpen;
        set => SetProperty(ref _isVoidModalOpen, value);
    }

    private ExpenseDto? _selectedExpenseForVoid;
    public ExpenseDto? SelectedExpenseForVoid
    {
        get => _selectedExpenseForVoid;
        set => SetProperty(ref _selectedExpenseForVoid, value);
    }

    private string _voidReason = string.Empty;
    public string VoidReason
    {
        get => _voidReason;
        set => SetProperty(ref _voidReason, value);
    }

    // Commands
    public IAsyncRelayCommand RefreshCommand { get; }
    public IRelayCommand OpenRecordModalCommand { get; }
    public IAsyncRelayCommand SaveExpenseCommand { get; }
    public IRelayCommand CloseRecordModalCommand { get; }
    public IRelayCommand<ExpenseDto> OpenVoidModalCommand { get; }
    public IAsyncRelayCommand ConfirmVoidCommand { get; }
    public IRelayCommand CloseVoidModalCommand { get; }

    public ExpensesViewModel(
        IExpenseService expenseService,
        IVehicleService vehicleService)
    {
        _expenseService = expenseService;
        _vehicleService = vehicleService;

        RefreshCommand = new AsyncRelayCommand(LoadExpensesAsync);
        OpenRecordModalCommand = new RelayCommand(ExecuteOpenRecordModal);
        SaveExpenseCommand = new AsyncRelayCommand(ExecuteSaveExpenseAsync);
        CloseRecordModalCommand = new RelayCommand(() => IsRecordModalOpen = false);

        OpenVoidModalCommand = new RelayCommand<ExpenseDto>(ExecuteOpenVoidModal);
        ConfirmVoidCommand = new AsyncRelayCommand(ExecuteConfirmVoidAsync);
        CloseVoidModalCommand = new RelayCommand(() => IsVoidModalOpen = false);
    }

    public async Task InitializeAsync()
    {
        var vList = await _vehicleService.GetVehiclesAsync();
        Vehicles = [.. vList];
        await LoadExpensesAsync();
    }

    public async Task LoadExpensesAsync()
    {
        IsBusy = true;
        StatusMessage = "Loading expenses...";
        try
        {
            ExpenseScope? scopeFilter = SelectedScopeFilterIndex switch
            {
                1 => ExpenseScope.Vehicle,
                2 => ExpenseScope.FleetGeneral,
                _ => null
            };

            ExpenseCategory? categoryFilter = null;
            if (SelectedCategoryFilter != "All Categories" && Enum.TryParse<ExpenseCategory>(SelectedCategoryFilter, out var cat))
            {
                categoryFilter = cat;
            }

            var filter = new ExpenseFilterDto(
                Scope: scopeFilter,
                VehicleId: SelectedVehicleFilter?.Id,
                Category: categoryFilter,
                StartDate: StartDateFilter,
                EndDate: EndDateFilter,
                SearchTerm: SearchTerm,
                IncludeVoided: IncludeVoided
            );

            var list = await _expenseService.GetExpensesAsync(filter);
            Expenses = [.. list];

            Summary = await _expenseService.GetExpenseSummaryAsync(StartDateFilter, EndDateFilter, SelectedVehicleFilter?.Id);
            StatusMessage = $"Loaded {list.Count} expenses.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Error loading expenses: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void ExecuteOpenRecordModal()
    {
        IsVehicleScopeSelected = true;
        FormSelectedVehicle = Vehicles.FirstOrDefault();
        FormCategory = ExpenseCategory.Fuel;
        FormAmount = 0m;
        FormExpenseDate = DateTime.Today;
        FormDescription = string.Empty;
        FormPaymentMethod = "Cash";
        FormSupplier = string.Empty;
        FormReference = string.Empty;
        FormReceiptPath = string.Empty;
        FormNotes = string.Empty;
        FormOdometerReading = null;
        FormFuelLitres = null;
        FormPricePerLitre = null;
        FormAlsoCreateMaintenanceRecord = false;
        FormMaintenanceType = MaintenanceType.EngineService;
        FormGarage = string.Empty;

        IsRecordModalOpen = true;
    }

    private async Task ExecuteSaveExpenseAsync()
    {
        if (FormAmount <= 0m)
        {
            MessageBox.Show("Expense amount must be greater than zero.", "Validation Error", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (string.IsNullOrWhiteSpace(FormDescription))
        {
            MessageBox.Show("Description is required.", "Validation Error", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (IsVehicleScopeSelected && FormSelectedVehicle == null)
        {
            MessageBox.Show("A vehicle must be selected for vehicle-scoped expenses.", "Validation Error", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        IsBusy = true;
        try
        {
            var dto = new CreateExpenseDto(
                Scope: IsVehicleScopeSelected ? ExpenseScope.Vehicle : ExpenseScope.FleetGeneral,
                VehicleId: IsVehicleScopeSelected ? FormSelectedVehicle?.Id : null,
                Category: FormCategory,
                Amount: FormAmount,
                ExpenseDate: FormExpenseDate,
                Description: FormDescription.Trim(),
                PaymentMethod: FormPaymentMethod,
                Supplier: string.IsNullOrWhiteSpace(FormSupplier) ? null : FormSupplier.Trim(),
                Reference: string.IsNullOrWhiteSpace(FormReference) ? null : FormReference.Trim(),
                ReceiptPath: string.IsNullOrWhiteSpace(FormReceiptPath) ? null : FormReceiptPath.Trim(),
                Notes: string.IsNullOrWhiteSpace(FormNotes) ? null : FormNotes.Trim(),
                OdometerReading: FormOdometerReading,
                FuelLitres: FormFuelLitres,
                PricePerLitre: FormPricePerLitre,
                AlsoCreateMaintenanceRecord: FormAlsoCreateMaintenanceRecord,
                MaintenanceType: FormAlsoCreateMaintenanceRecord ? FormMaintenanceType : null,
                Garage: FormAlsoCreateMaintenanceRecord && !string.IsNullOrWhiteSpace(FormGarage) ? FormGarage.Trim() : null
            );

            var res = await _expenseService.RecordExpenseAsync(dto);
            if (res.IsSuccess)
            {
                IsRecordModalOpen = false;
                await LoadExpensesAsync();
                MessageBox.Show("Expense recorded successfully!", "Success", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
            {
                MessageBox.Show($"Failed to record expense:\n{res.ErrorMessage}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void ExecuteOpenVoidModal(ExpenseDto? expense)
    {
        if (expense == null) return;
        if (expense.Status == ExpenseStatus.Voided)
        {
            MessageBox.Show("This expense is already voided.", "Notice", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        SelectedExpenseForVoid = expense;
        VoidReason = "Incorrect amount or duplicate entry";
        IsVoidModalOpen = true;
    }

    private async Task ExecuteConfirmVoidAsync()
    {
        if (SelectedExpenseForVoid == null) return;

        if (string.IsNullOrWhiteSpace(VoidReason))
        {
            MessageBox.Show("A reason is mandatory to void a financial expense.", "Missing Reason", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        IsBusy = true;
        try
        {
            var res = await _expenseService.VoidExpenseAsync(new VoidExpenseDto(SelectedExpenseForVoid.Id, VoidReason.Trim(), "Owner"));
            if (res.IsSuccess)
            {
                IsVoidModalOpen = false;
                await LoadExpensesAsync();
                MessageBox.Show("Expense has been marked as Voided and removed from financial totals.", "Expense Voided", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
            {
                MessageBox.Show($"Failed to void expense:\n{res.ErrorMessage}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        finally
        {
            IsBusy = false;
        }
    }
}
