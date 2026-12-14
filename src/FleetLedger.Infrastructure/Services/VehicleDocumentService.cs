using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using FleetLedger.Application.Common;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Common;
using FleetLedger.Domain.Entities;
using FleetLedger.Infrastructure.Data;

namespace FleetLedger.Infrastructure.Services;

public class VehicleDocumentService(FleetLedgerDbContext dbContext, IAuditService auditService) : IVehicleDocumentService
{
    private readonly FleetLedgerDbContext _dbContext = dbContext;
    private readonly IAuditService _auditService = auditService;

    public async Task<IReadOnlyList<VehicleDocumentDto>> GetDocumentsForVehicleAsync(int vehicleId)
    {
        var vehicle = await _dbContext.Vehicles.FindAsync(vehicleId);
        var reg = vehicle?.RegistrationNumber ?? $"ID {vehicleId}";

        var docs = await _dbContext.VehicleDocuments
            .Where(d => d.VehicleId == vehicleId)
            .OrderBy(d => d.ExpiryDate)
            .ToListAsync();

        var today = BusinessTime.GetCurrentBusinessDateEat();
        return [.. docs.Select(d => MapToDto(d, reg, today))];
    }

    public async Task<IReadOnlyList<VehicleDocumentDto>> GetExpiringDocumentsAsync(int daysThreshold = 30)
    {
        var today = BusinessTime.GetCurrentBusinessDateEat();
        var thresholdDate = today.AddDays(daysThreshold);

        var docs = await _dbContext.VehicleDocuments
            .Include(d => d.Vehicle)
            .Where(d => d.ExpiryDate <= thresholdDate)
            .OrderBy(d => d.ExpiryDate)
            .ToListAsync();

        return [.. docs.Select(d => MapToDto(d, d.Vehicle.RegistrationNumber, today))];
    }

    public async Task<DocumentExpirySummaryDto> GetExpirySummaryAsync()
    {
        var today = BusinessTime.GetCurrentBusinessDateEat();
        var docs = await _dbContext.VehicleDocuments.ToListAsync();

        int expired = 0, critical = 0, expiringSoon = 0, valid = 0;
        foreach (var d in docs)
        {
            int days = (d.ExpiryDate.Date - today).Days;
            if (days < 0)
                expired++;
            else if (days <= 7)
                critical++;
            else if (days <= 30)
                expiringSoon++;
            else
                valid++;
        }

        return new DocumentExpirySummaryDto(
            TotalDocuments: docs.Count,
            ExpiredCount: expired,
            CriticalCount: critical,
            ExpiringSoonCount: expiringSoon,
            ValidCount: valid
        );
    }

    public async Task<VehicleDocumentDto?> GetDocumentByIdAsync(int documentId)
    {
        var doc = await _dbContext.VehicleDocuments.Include(d => d.Vehicle).FirstOrDefaultAsync(d => d.Id == documentId);
        if (doc == null) return null;
        var today = BusinessTime.GetCurrentBusinessDateEat();
        return MapToDto(doc, doc.Vehicle?.RegistrationNumber ?? $"ID {doc.VehicleId}", today);
    }

    public async Task<Result<VehicleDocumentDto>> AddDocumentAsync(CreateVehicleDocumentDto dto)
    {
        var vehicle = await _dbContext.Vehicles.FindAsync(dto.VehicleId);
        if (vehicle == null)
            return Result<VehicleDocumentDto>.Failure($"Vehicle with ID {dto.VehicleId} not found.");

        if (dto.ExpiryDate.Date <= dto.IssueDate.Date)
            return Result<VehicleDocumentDto>.Failure("Expiry date must be after issue date.");

        var docType = Enum.TryParse<Domain.Enums.DocumentType>(dto.DocumentType, true, out var parsed) ? parsed : Domain.Enums.DocumentType.Other;

        var doc = new VehicleDocument
        {
            VehicleId = dto.VehicleId,
            DocumentName = dto.DocumentType.Trim(),
            DocumentType = docType,
            DocumentNumber = dto.DocumentNumber.Trim(),
            IssueDate = dto.IssueDate.Date,
            ExpiryDate = dto.ExpiryDate.Date,
            FilePath = dto.FilePath,
            Notes = dto.Notes
        };

        _dbContext.VehicleDocuments.Add(doc);
        await _dbContext.SaveChangesAsync();

        await _auditService.LogAsync(
            action: "AddVehicleDocument",
            entity: "VehicleDocument",
            entityId: doc.Id.ToString(),
            oldValue: null,
            newValue: $"{doc.DocumentType} ({doc.DocumentNumber})",
            description: $"Added {doc.DocumentType} for {vehicle.RegistrationNumber}, expires {doc.ExpiryDate:yyyy-MM-dd}");

        return Result<VehicleDocumentDto>.Success(MapToDto(doc, vehicle.RegistrationNumber, DateTime.UtcNow.Date));
    }

    public async Task<Result<VehicleDocumentDto>> UpdateDocumentAsync(UpdateVehicleDocumentDto dto)
    {
        var doc = await _dbContext.VehicleDocuments.Include(d => d.Vehicle).FirstOrDefaultAsync(d => d.Id == dto.Id);
        if (doc == null)
            return Result<VehicleDocumentDto>.Failure("Document not found.");

        if (dto.ExpiryDate.Date <= dto.IssueDate.Date)
            return Result<VehicleDocumentDto>.Failure("Expiry date must be after issue date.");

        doc.DocumentName = dto.DocumentType.Trim();
        doc.DocumentType = Enum.TryParse<Domain.Enums.DocumentType>(dto.DocumentType, true, out var parsed) ? parsed : Domain.Enums.DocumentType.Other;
        doc.DocumentNumber = dto.DocumentNumber.Trim();
        doc.IssueDate = dto.IssueDate.Date;
        doc.ExpiryDate = dto.ExpiryDate.Date;
        if (!string.IsNullOrWhiteSpace(dto.FilePath))
        {
            doc.FilePath = dto.FilePath;
        }
        doc.Notes = dto.Notes;

        await _dbContext.SaveChangesAsync();

        await _auditService.LogAsync(
            action: "UpdateVehicleDocument",
            entity: "VehicleDocument",
            entityId: doc.Id.ToString(),
            oldValue: null,
            newValue: $"{doc.DocumentType} ({doc.DocumentNumber})",
            description: $"Updated {doc.DocumentType} for {doc.Vehicle.RegistrationNumber}");

        return Result<VehicleDocumentDto>.Success(MapToDto(doc, doc.Vehicle.RegistrationNumber, DateTime.UtcNow.Date));
    }

    public async Task<Result<VehicleDocumentDto>> UpdateDocumentFileAsync(int documentId, string filePath)
    {
        var doc = await _dbContext.VehicleDocuments.Include(d => d.Vehicle).FirstOrDefaultAsync(d => d.Id == documentId);
        if (doc == null)
            return Result<VehicleDocumentDto>.Failure("Document not found.");

        doc.FilePath = filePath;
        await _dbContext.SaveChangesAsync();

        await _auditService.LogAsync(
            action: "UploadVehicleDocumentFile",
            entity: "VehicleDocument",
            entityId: doc.Id.ToString(),
            oldValue: null,
            newValue: filePath,
            description: $"Uploaded file attachment for {doc.DocumentType} ({doc.Vehicle?.RegistrationNumber})");

        return Result<VehicleDocumentDto>.Success(MapToDto(doc, doc.Vehicle?.RegistrationNumber ?? $"ID {doc.VehicleId}", DateTime.UtcNow.Date));
    }

    public async Task<Result> DeleteDocumentAsync(int documentId)
    {
        var doc = await _dbContext.VehicleDocuments.Include(d => d.Vehicle).FirstOrDefaultAsync(d => d.Id == documentId);
        if (doc == null)
            return Result.Failure("Document not found.");

        _dbContext.VehicleDocuments.Remove(doc);
        await _dbContext.SaveChangesAsync();

        await _auditService.LogAsync(
            action: "DeleteVehicleDocument",
            entity: "VehicleDocument",
            entityId: documentId.ToString(),
            oldValue: $"{doc.DocumentType} ({doc.DocumentNumber})",
            newValue: null,
            description: $"Deleted {doc.DocumentType} from {doc.Vehicle?.RegistrationNumber}");

        return Result.Success();
    }

    private static VehicleDocumentDto MapToDto(VehicleDocument d, string reg, DateTime today)
    {
        int days = (d.ExpiryDate.Date - today).Days;
        string status = days switch
        {
            < 0 => "Expired",
            <= 7 => "Critical",
            <= 30 => "ExpiringSoon",
            _ => "Valid"
        };

        var resolvedDocType = (d.DocumentType == Domain.Enums.DocumentType.Other && !string.IsNullOrWhiteSpace(d.DocumentName))
            ? d.DocumentName
            : d.DocumentType.ToString();

        return new VehicleDocumentDto(
            d.Id,
            d.VehicleId,
            reg,
            resolvedDocType,
            d.DocumentNumber ?? string.Empty,
            d.IssueDate,
            d.ExpiryDate,
            days,
            status,
            null,
            d.Notes,
            d.FilePath
        );
    }
}
