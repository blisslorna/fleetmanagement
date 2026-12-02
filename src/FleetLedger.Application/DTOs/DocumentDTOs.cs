using System;

namespace FleetLedger.Application.DTOs;

public record VehicleDocumentDto(
    int Id,
    int VehicleId,
    string RegistrationNumber,
    string DocumentType,
    string DocumentNumber,
    DateTime IssueDate,
    DateTime ExpiryDate,
    int DaysRemaining,
    string Status, // "Expired", "Critical", "ExpiringSoon", "Valid"
    decimal? Cost,
    string? Notes,
    string? FilePath = null
);

public record CreateVehicleDocumentDto(
    int VehicleId,
    string DocumentType,
    string DocumentNumber,
    DateTime IssueDate,
    DateTime ExpiryDate,
    decimal? Cost,
    string? Notes,
    string? FilePath = null
);

public record UpdateVehicleDocumentDto(
    int Id,
    string DocumentType,
    string DocumentNumber,
    DateTime IssueDate,
    DateTime ExpiryDate,
    decimal? Cost,
    string? Notes,
    string? FilePath = null
);

public record DocumentExpirySummaryDto(
    int TotalDocuments,
    int ExpiredCount,
    int CriticalCount,      // <= 7 days
    int ExpiringSoonCount,  // <= 30 days
    int ValidCount
);
