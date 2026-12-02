namespace FleetLedger.Application.DTOs;

public record RouteListDto(
    int Id,
    string RouteName,
    string StartingPoint,
    string Destination,
    string? Description,
    string? Sacco,
    decimal StandardDailyTarget,
    int ActiveVehiclesCount,
    string Status
);

public record CreateRouteDto(
    string RouteName,
    string StartingPoint,
    string Destination,
    string? Description,
    string? Sacco,
    decimal StandardDailyTarget,
    string Status = "Active"
);

public record UpdateRouteDto(
    int Id,
    string RouteName,
    string StartingPoint,
    string Destination,
    string? Description,
    string? Sacco,
    decimal StandardDailyTarget,
    string Status
);
