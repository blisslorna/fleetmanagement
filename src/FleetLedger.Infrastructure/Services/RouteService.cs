using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Common;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Data;

namespace FleetLedger.Infrastructure.Services;

public class RouteService(FleetLedgerDbContext dbContext, IAuditService auditService) : IRouteService
{
    private readonly FleetLedgerDbContext _dbContext = dbContext;
    private readonly IAuditService _auditService = auditService;

    public async Task<IReadOnlyList<RouteListDto>> GetRoutesAsync(string? searchTerm = null)
    {
        var query = _dbContext.Routes
            .Include(r => r.Vehicles)
            .AsQueryable();

        if (!string.IsNullOrWhiteSpace(searchTerm))
        {
            var term = searchTerm.Trim();
            query = query.Where(r => r.RouteName.Contains(term)
                                  || r.StartingPoint.Contains(term)
                                  || r.Destination.Contains(term)
                                  || (r.Sacco != null && r.Sacco.Contains(term)));
        }

        var routes = await query.OrderBy(r => r.RouteName).ToListAsync();

        return [.. routes.Select(r => new RouteListDto(
            r.Id,
            r.RouteName,
            r.StartingPoint,
            r.Destination,
            r.Description,
            r.Sacco,
            r.StandardDailyTarget,
            r.Vehicles.Count(v => v.Status == VehicleStatus.Active),
            r.Status
        ))];
    }

    public async Task<Result<RouteListDto>> CreateRouteAsync(CreateRouteDto dto)
    {
        var name = dto.RouteName.Trim();
        if (string.IsNullOrWhiteSpace(name))
            return Result<RouteListDto>.Failure("Route name is required.");

        var exists = await _dbContext.Routes.AnyAsync(r => r.RouteName.ToLower() == name.ToLower());
        if (exists)
            return Result<RouteListDto>.Failure($"Route with name '{name}' already exists.");

        var route = new Route
        {
            RouteName = name,
            StartingPoint = dto.StartingPoint.Trim(),
            Destination = dto.Destination.Trim(),
            Description = dto.Description?.Trim(),
            Sacco = dto.Sacco?.Trim(),
            StandardDailyTarget = dto.StandardDailyTarget,
            Status = string.IsNullOrWhiteSpace(dto.Status) ? "Active" : dto.Status.Trim()
        };

        _dbContext.Routes.Add(route);
        await _dbContext.SaveChangesAsync();

        await _auditService.LogAsync(
            action: "CreateRoute",
            entity: "Route",
            entityId: route.Id.ToString(),
            oldValue: null,
            newValue: route.RouteName,
            description: $"Created route {route.RouteName} ({route.StartingPoint} to {route.Destination})");

        return Result<RouteListDto>.Success(new RouteListDto(
            route.Id,
            route.RouteName,
            route.StartingPoint,
            route.Destination,
            route.Description,
            route.Sacco,
            route.StandardDailyTarget,
            0,
            route.Status
        ));
    }

    public async Task<Result<RouteListDto>> UpdateRouteAsync(UpdateRouteDto dto)
    {
        var route = await _dbContext.Routes.Include(r => r.Vehicles).FirstOrDefaultAsync(r => r.Id == dto.Id);
        if (route == null)
            return Result<RouteListDto>.Failure($"Route with ID {dto.Id} not found.");

        route.RouteName = dto.RouteName.Trim();
        route.StartingPoint = dto.StartingPoint.Trim();
        route.Destination = dto.Destination.Trim();
        route.Description = dto.Description?.Trim();
        route.Sacco = dto.Sacco?.Trim();
        route.StandardDailyTarget = dto.StandardDailyTarget;
        route.Status = dto.Status.Trim();

        await _dbContext.SaveChangesAsync();

        await _auditService.LogAsync(
            action: "UpdateRoute",
            entity: "Route",
            entityId: route.Id.ToString(),
            oldValue: null,
            newValue: route.RouteName,
            description: $"Updated route {route.RouteName}");

        return Result<RouteListDto>.Success(new RouteListDto(
            route.Id,
            route.RouteName,
            route.StartingPoint,
            route.Destination,
            route.Description,
            route.Sacco,
            route.StandardDailyTarget,
            route.Vehicles.Count(v => v.Status == VehicleStatus.Active),
            route.Status
        ));
    }

    public async Task<Result> DeleteRouteAsync(int routeId)
    {
        var route = await _dbContext.Routes.Include(r => r.Vehicles).FirstOrDefaultAsync(r => r.Id == routeId);
        if (route == null)
            return Result.Failure("Route not found.");

        if (route.Vehicles.Any(v => v.Status == VehicleStatus.Active))
            return Result.Failure($"Cannot deactivate route '{route.RouteName}' because {route.Vehicles.Count} active matatus are currently assigned to it.");

        route.Status = "Inactive";
        await _dbContext.SaveChangesAsync();

        await _auditService.LogAsync(
            action: "DeactivateRoute",
            entity: "Route",
            entityId: route.Id.ToString(),
            oldValue: "Active",
            newValue: "Inactive",
            description: $"Deactivated route {route.RouteName}");

        return Result.Success();
    }
}
