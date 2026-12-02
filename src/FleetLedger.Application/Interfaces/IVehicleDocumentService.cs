using System.Collections.Generic;
using System.Threading.Tasks;
using FleetLedger.Application.DTOs;
using FleetLedger.Domain.Common;

namespace FleetLedger.Application.Interfaces;

public interface IVehicleDocumentService
{
    Task<IReadOnlyList<VehicleDocumentDto>> GetDocumentsForVehicleAsync(int vehicleId);
    Task<IReadOnlyList<VehicleDocumentDto>> GetExpiringDocumentsAsync(int daysThreshold = 30);
    Task<DocumentExpirySummaryDto> GetExpirySummaryAsync();
    Task<VehicleDocumentDto?> GetDocumentByIdAsync(int documentId);
    Task<Result<VehicleDocumentDto>> AddDocumentAsync(CreateVehicleDocumentDto dto);
    Task<Result<VehicleDocumentDto>> UpdateDocumentAsync(UpdateVehicleDocumentDto dto);
    Task<Result<VehicleDocumentDto>> UpdateDocumentFileAsync(int documentId, string filePath);
    Task<Result> DeleteDocumentAsync(int documentId);
}
