using System.Collections.Generic;

namespace FleetLedger.Application.DTOs;

public record FleetLookupItemDto(
    int Id,
    string Category,
    string Code,
    string DisplayName,
    string? Description,
    string? MetadataJson,
    int SortOrder,
    bool IsActive,
    bool IsSystemDefault
);

public record CreateFleetLookupItemDto(
    string Category,
    string DisplayName,
    string? Code,
    string? Description,
    string? MetadataJson,
    int SortOrder = 0
);

public record UpdateFleetLookupItemDto(
    int Id,
    string DisplayName,
    string? Description,
    string? MetadataJson,
    int SortOrder,
    bool IsActive
);

public record FleetLookupsGroupDto(
    List<FleetLookupItemDto> DriverDocumentTypes,
    List<FleetLookupItemDto> VehicleDocumentTypes,
    List<FleetLookupItemDto> ShiftTypes,
    List<FleetLookupItemDto> ExpenseCategories,
    List<FleetLookupItemDto> MaintenanceTypes
);
