using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;

namespace FleetLedger.WPF.ViewModels;

public class DocumentsViewModel : ViewModelBase
{
    private readonly IVehicleDocumentService _documentService;
    private readonly IVehicleService _vehicleService;

    private DocumentExpirySummaryDto? _expirySummary;
    public DocumentExpirySummaryDto? ExpirySummary
    {
        get => _expirySummary;
        set => SetProperty(ref _expirySummary, value);
    }

    private ObservableCollection<VehicleDocumentDto> _documents = [];
    public ObservableCollection<VehicleDocumentDto> Documents
    {
        get => _documents;
        set => SetProperty(ref _documents, value);
    }

    private ObservableCollection<VehicleListDto> _vehicles = [];
    public ObservableCollection<VehicleListDto> Vehicles
    {
        get => _vehicles;
        set => SetProperty(ref _vehicles, value);
    }

    private bool _isAddDialogOpen;
    public bool IsAddDialogOpen
    {
        get => _isAddDialogOpen;
        set => SetProperty(ref _isAddDialogOpen, value);
    }

    // Add Document Form
    public int? SelectedVehicleId { get; set; }
    public string NewDocType { get; set; } = "Insurance";
    public string NewDocNumber { get; set; } = string.Empty;
    public DateTime NewIssueDate { get; set; } = DateTime.UtcNow.Date.AddMonths(-11);
    public DateTime NewExpiryDate { get; set; } = DateTime.UtcNow.Date.AddDays(30);
    public string? NewNotes { get; set; }

    public IAsyncRelayCommand LoadDataCommand { get; }
    public IRelayCommand OpenAddDialogCommand { get; }
    public IRelayCommand CloseAddDialogCommand { get; }
    public IAsyncRelayCommand SaveDocumentCommand { get; }
    public IAsyncRelayCommand<int> DeleteDocumentCommand { get; }

    public DocumentsViewModel(
        IVehicleDocumentService documentService,
        IVehicleService vehicleService)
    {
        _documentService = documentService;
        _vehicleService = vehicleService;

        LoadDataCommand = new AsyncRelayCommand(LoadDataAsync);
        OpenAddDialogCommand = new RelayCommand(OpenAddDialog);
        CloseAddDialogCommand = new RelayCommand(() => IsAddDialogOpen = false);
        SaveDocumentCommand = new AsyncRelayCommand(SaveDocumentAsync);
        DeleteDocumentCommand = new AsyncRelayCommand<int>(DeleteDocumentAsync);
    }

    public async Task InitializeAsync()
    {
        await LoadDataAsync();
    }

    public async Task LoadDataAsync()
    {
        IsBusy = true;
        try
        {
            ExpirySummary = await _documentService.GetExpirySummaryAsync();

            var vehicles = await _vehicleService.GetVehiclesAsync();
            Vehicles = [.. vehicles];

            // Fetch documents for all vehicles
            var allDocs = new ObservableCollection<VehicleDocumentDto>();
            foreach (var v in vehicles)
            {
                var docs = await _documentService.GetDocumentsForVehicleAsync(v.Id);
                foreach (var d in docs)
                    allDocs.Add(d);
            }
            Documents = [.. allDocs.OrderBy(d => d.DaysRemaining)];
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed to load documents: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void OpenAddDialog()
    {
        SelectedVehicleId = Vehicles.FirstOrDefault()?.Id;
        NewDocType = "Insurance";
        NewDocNumber = string.Empty;
        NewIssueDate = DateTime.UtcNow.Date.AddMonths(-11);
        NewExpiryDate = DateTime.UtcNow.Date.AddDays(30);
        NewNotes = string.Empty;

        OnPropertyChanged(nameof(SelectedVehicleId));
        OnPropertyChanged(nameof(NewDocType));
        OnPropertyChanged(nameof(NewDocNumber));
        OnPropertyChanged(nameof(NewIssueDate));
        OnPropertyChanged(nameof(NewExpiryDate));
        OnPropertyChanged(nameof(NewNotes));

        IsAddDialogOpen = true;
    }

    private async Task SaveDocumentAsync()
    {
        if (!SelectedVehicleId.HasValue || string.IsNullOrWhiteSpace(NewDocNumber))
        {
            StatusMessage = "Vehicle and Document Number are required.";
            return;
        }

        IsBusy = true;
        try
        {
            var dto = new CreateVehicleDocumentDto(
                VehicleId: SelectedVehicleId.Value,
                DocumentType: NewDocType,
                DocumentNumber: NewDocNumber,
                IssueDate: NewIssueDate,
                ExpiryDate: NewExpiryDate,
                Cost: null,
                Notes: NewNotes
            );

            var result = await _documentService.AddDocumentAsync(dto);
            if (result.IsSuccess)
            {
                IsAddDialogOpen = false;
                StatusMessage = $"Document '{result.Value!.DocumentType}' added successfully!";
                await LoadDataAsync();
            }
            else
            {
                StatusMessage = result.ErrorMessage ?? "Failed to add document.";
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

    private async Task DeleteDocumentAsync(int documentId)
    {
        IsBusy = true;
        try
        {
            var result = await _documentService.DeleteDocumentAsync(documentId);
            if (result.IsSuccess)
            {
                StatusMessage = "Document removed.";
                await LoadDataAsync();
            }
            else
            {
                StatusMessage = result.ErrorMessage ?? "Failed to delete document.";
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
