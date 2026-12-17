using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using FleetLedger.Application.Common;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Common;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Data;

namespace FleetLedger.Infrastructure.Services;

public partial class DriverService(
    FleetLedgerDbContext dbContext,
    IAuditService auditService,
    IJournalService? journalService = null) : IDriverService
{
    private readonly FleetLedgerDbContext _dbContext = dbContext;
    private readonly IAuditService _auditService = auditService;
    private readonly IJournalService _journalService = journalService ?? new JournalService(dbContext, auditService);

    public async Task<IReadOnlyList<DriverListDto>> GetDriversAsync(string? searchTerm = null, DriverStatus? status = null)
    {
        var query = _dbContext.Drivers
            .Include(d => d.PaymentNames)
            .Include(d => d.Assignments)
                .ThenInclude(a => a.Vehicle)
                    .ThenInclude(v => v.Route)
            .Include(d => d.PrimaryRoute)
            .Include(d => d.Incidents)
            .Include(d => d.Payments)
            .AsQueryable();

        if (!string.IsNullOrWhiteSpace(searchTerm))
        {
            var term = searchTerm.Trim();
            query = query.Where(d => d.FullName.Contains(term)
                                  || d.NationalId.Contains(term)
                                  || d.PhoneNumber.Contains(term)
                                  || d.PaymentNames.Any(p => p.NormalizedName.Contains(term)));
        }

        if (status.HasValue)
        {
            query = query.Where(d => d.Status == status.Value);
        }

        var drivers = await query.OrderBy(d => d.FullName).ToListAsync();
        var today = DateTime.UtcNow.AddHours(3).Date;
        var windowStart = today.AddDays(-29);
        var windowStartOnly = DateOnly.FromDateTime(windowStart);

        var driverIds = drivers.Select(d => d.Id).ToList();
        var recentShifts = await _dbContext.DailyRemittanceDriverShifts
            .AsNoTracking()
            .Include(s => s.DailyRemittance)
            .Where(s => driverIds.Contains(s.DriverId)
                     && s.DailyRemittance.RemittanceDate >= windowStart
                     && s.DailyRemittance.RemittanceDate <= today)
            .ToListAsync();

        var recentMileageDrivers = await _dbContext.VehicleMileageLogs
            .AsNoTracking()
            .Where(m => m.PrimaryDriverId.HasValue && driverIds.Contains(m.PrimaryDriverId.Value) && m.WeekEndDate >= windowStartOnly)
            .Select(m => m.PrimaryDriverId!.Value)
            .Distinct()
            .ToListAsync();

        return [.. drivers.Select(d =>
        {
            var activeAssignment = d.Assignments
                .FirstOrDefault(a => a.Status == AssignmentStatus.Active && (!a.EndDate.HasValue || a.EndDate.Value.Date >= today));

            var shifts = recentShifts.Where(s => s.DriverId == d.Id).ToList();
            var workingShifts = shifts.Where(s => (s.ScheduleStatus == ScheduleStatus.Scheduled || s.ScheduleStatus == ScheduleStatus.Completed) && s.DailyRemittance.Status != DailyRemittanceStatus.Exempted).ToList();
            int scheduledCount = workingShifts.Count;
            int workedCount = workingShifts.Count(s => s.DailyRemittance.RemittanceDate <= today);
            decimal expectedTarget = workingShifts.Sum(s => s.IndicativeTarget);
            decimal actualRemitted = d.Payments.Where(p => p.Status == PaymentStatus.Confirmed && p.PaymentDate >= windowStart && p.PaymentDate <= today).Sum(p => p.Amount);
            var recentIncidents = d.Incidents.Where(i => i.IncidentDate >= windowStartOnly).ToList();
            bool hasMileage = recentMileageDrivers.Contains(d.Id);

            decimal? perfScore = null;
            string perfTier = "Not Rated";
            if (scheduledCount > 0 || actualRemitted > 0m || recentIncidents.Count > 0 || hasMileage)
            {
                int deductionPts = recentIncidents.Sum(i => i.DeductionPoints);
                int neglectCount = recentIncidents.Count(i => i.Category == DriverIncidentCategory.VehicleNeglect);
                decimal targetScore = expectedTarget > 0m ? Math.Min(100m, Math.Round((actualRemitted / expectedTarget) * 100m, 1)) : 100m;
                decimal attendanceScore = scheduledCount > 0 ? Math.Min(100m, Math.Round((workedCount / (decimal)scheduledCount) * 100m, 1)) : 100m;
                decimal conductScore = Math.Max(0m, 100m - deductionPts);
                decimal careScore = Math.Min(100m, Math.Max(0m, 100m - (neglectCount * 25m) + (hasMileage ? 5m : 0m)));
                decimal wTarget = expectedTarget > 0m ? 40m : 0m;
                decimal wAttendance = expectedTarget > 0m ? 25m : 50m;
                decimal wConduct = expectedTarget > 0m ? 20m : 35m;
                decimal overall = Math.Round((targetScore * wTarget + attendanceScore * wAttendance + conductScore * wConduct + careScore * 15m) / 100m, 1);
                perfScore = overall;
                perfTier = overall >= 85m ? "Top Performer" : (overall >= 70m ? "Good" : (overall >= 55m ? "Average" : "Needs Review"));
            }

            return new DriverListDto(
                d.Id,
                d.FullName,
                d.NationalId,
                d.PhoneNumber,
                d.AlternativePhone,
                d.EmploymentStartDate,
                d.Status,
                activeAssignment?.VehicleId,
                activeAssignment?.Vehicle?.RegistrationNumber,
                d.PaymentNames.Count,
                d.PhotoUrl,
                d.Payments.Where(p => p.Status == PaymentStatus.Confirmed).Sum(p => p.Amount),
                d.Payments.Count(p => p.Status == PaymentStatus.Confirmed),
                activeAssignment?.StartDate,
                activeAssignment?.Id,
                d.DriverType,
                d.TotalExperienceYears,
                d.LicenseClasses,
                activeAssignment?.Vehicle?.RouteId,
                activeAssignment?.Vehicle?.Route?.RouteName,
                perfScore,
                perfTier
            );
        })];
    }

    public async Task<DriverDetailDto?> GetDriverDetailAsync(int driverId)
    {
        var d = await _dbContext.Drivers
            .Include(x => x.PaymentNames)
            .Include(x => x.PrimaryRoute)
            .Include(x => x.Assignments)
                .ThenInclude(a => a.Vehicle)
                    .ThenInclude(v => v.Route)
            .FirstOrDefaultAsync(x => x.Id == driverId);

        if (d == null) return null;

        var today = DateTime.UtcNow.Date;
        var activeAssignment = d.Assignments
            .FirstOrDefault(a => a.Status == AssignmentStatus.Active && (!a.EndDate.HasValue || a.EndDate.Value.Date >= today));

        var aliases = d.PaymentNames
            .OrderByDescending(p => p.IsPrimary)
            .ThenBy(p => p.RecognizedName)
            .Select(p => new DriverAliasDto(p.Id, p.DriverId, p.RecognizedName, p.NormalizedName, p.IsPrimary))
            .ToList();

        var assignments = d.Assignments
            .OrderByDescending(a => a.StartDate)
            .Select(a => new DriverVehicleAssignmentDto(
                a.Id,
                a.DriverId,
                d.FullName,
                a.VehicleId,
                a.Vehicle.RegistrationNumber,
                a.StartDate,
                a.EndDate,
                a.DailyTarget,
                a.Status,
                a.IsActive,
                a.Notes,
                a.CreatedBy,
                a.CreatedAt,
                a.UpdatedAt,
                a.IsCoDriver
            ))
            .ToList();

        return new DriverDetailDto(
            d.Id,
            d.FullName,
            d.NationalId,
            d.PhoneNumber,
            d.AlternativePhone,
            d.Address,
            d.EmploymentStartDate,
            d.Status,
            d.Notes,
            activeAssignment?.VehicleId,
            activeAssignment?.Vehicle?.RegistrationNumber,
            aliases,
            assignments,
            d.PhotoUrl,
            d.AutoDeductLoanAmount,
            d.AutoDeductSavingsAmount,
            d.DriverType,
            d.LicenseIssueDate,
            d.PriorExperienceYears,
            d.TotalExperienceYears,
            d.LicenseClasses,
            d.ExperienceNotes,
            activeAssignment?.Vehicle?.RouteId,
            activeAssignment?.Vehicle?.Route?.RouteName
        );
    }

    public async Task<Result<DriverDetailDto>> CreateDriverAsync(CreateDriverDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.FullName))
            return Result<DriverDetailDto>.Failure("Full Name is required.");

        var natId = dto.NationalId?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(natId))
            return Result<DriverDetailDto>.Failure("National ID is required.");

        if (string.IsNullOrWhiteSpace(dto.PhoneNumber))
            return Result<DriverDetailDto>.Failure("Phone Number is required.");

        if (string.IsNullOrWhiteSpace(dto.PrimaryBankPaymentName))
            return Result<DriverDetailDto>.Failure("Primary Bank Depositor Name is required.");

        var exists = await _dbContext.Drivers.AnyAsync(d => d.NationalId == natId);
        if (exists)
            return Result<DriverDetailDto>.Failure($"Driver with National ID '{natId}' already exists.");

        var driver = new Driver
        {
            FullName = dto.FullName.Trim(),
            NationalId = natId,
            PhoneNumber = dto.PhoneNumber.Trim(),
            AlternativePhone = dto.AlternativePhone?.Trim(),
            Address = dto.Address?.Trim(),
            EmploymentStartDate = dto.EmploymentStartDate.Date != DateTime.MinValue ? dto.EmploymentStartDate.Date : DateTime.UtcNow.Date,
            Status = DriverStatus.Active,
            DriverType = dto.DriverType,
            LicenseIssueDate = dto.LicenseIssueDate,
            PriorExperienceYears = Math.Max(0, dto.PriorExperienceYears),
            LicenseClasses = dto.LicenseClasses?.Trim(),
            ExperienceNotes = dto.ExperienceNotes?.Trim(),
            PrimaryRouteId = dto.PrimaryRouteId,
            Notes = dto.Notes,
            PhotoUrl = dto.PhotoUrl
        };

        _dbContext.Drivers.Add(driver);
        await _dbContext.SaveChangesAsync();

        // Primary Alias registration
        var paymentName = !string.IsNullOrWhiteSpace(dto.PrimaryBankPaymentName)
            ? dto.PrimaryBankPaymentName
            : dto.FullName;

        var normalized = NormalizeAlias(paymentName);
        var aliasConflict = await _dbContext.DriverPaymentNames
            .Include(a => a.Driver)
            .FirstOrDefaultAsync(a => a.NormalizedName == normalized);

        if (aliasConflict == null)
        {
            var primaryAlias = new DriverPaymentName
            {
                DriverId = driver.Id,
                RecognizedName = paymentName.Trim().ToUpperInvariant(),
                NormalizedName = normalized,
                IsPrimary = true
            };
            _dbContext.DriverPaymentNames.Add(primaryAlias);
            await _dbContext.SaveChangesAsync();
        }

        await _auditService.LogAsync(
            action: "CreateDriver",
            entity: "Driver",
            entityId: driver.Id.ToString(),
            oldValue: null,
            newValue: $"{driver.FullName} (ID: {driver.NationalId})",
            description: $"Added driver {driver.FullName}");

        var detail = await GetDriverDetailAsync(driver.Id);
        return Result<DriverDetailDto>.Success(detail!);
    }

    public async Task<Result<DriverDetailDto>> UpdateDriverAsync(UpdateDriverDto dto)
    {
        var driver = await _dbContext.Drivers.FindAsync(dto.Id);
        if (driver == null)
            return Result<DriverDetailDto>.Failure($"Driver with ID {dto.Id} not found.");

        driver.FullName = dto.FullName.Trim();
        driver.PhoneNumber = dto.PhoneNumber.Trim();
        driver.AlternativePhone = dto.AlternativePhone?.Trim();
        driver.Address = dto.Address?.Trim();
        if (dto.Status.HasValue)
        {
            driver.Status = dto.Status.Value;
        }
        if (dto.Notes != null)
        {
            driver.Notes = dto.Notes;
        }
        if (dto.PhotoUrl != null)
        {
            driver.PhotoUrl = dto.PhotoUrl;
        }
        driver.AutoDeductLoanAmount = dto.AutoDeductLoanAmount;
        driver.AutoDeductSavingsAmount = dto.AutoDeductSavingsAmount;
        if (dto.DriverType.HasValue) driver.DriverType = dto.DriverType.Value;
        if (dto.LicenseIssueDate.HasValue) driver.LicenseIssueDate = dto.LicenseIssueDate;
        if (dto.PriorExperienceYears.HasValue) driver.PriorExperienceYears = Math.Max(0, dto.PriorExperienceYears.Value);
        if (dto.LicenseClasses != null) driver.LicenseClasses = dto.LicenseClasses.Trim();
        if (dto.ExperienceNotes != null) driver.ExperienceNotes = dto.ExperienceNotes.Trim();
        if (dto.PrimaryRouteId.HasValue) driver.PrimaryRouteId = dto.PrimaryRouteId;

        await _dbContext.SaveChangesAsync();

        await _auditService.LogAsync(
            action: "UpdateDriver",
            entity: "Driver",
            entityId: driver.Id.ToString(),
            oldValue: null,
            newValue: $"{driver.FullName} updated",
            description: $"Updated profile for driver {driver.FullName}");

        var detail = await GetDriverDetailAsync(driver.Id);
        return Result<DriverDetailDto>.Success(detail!);
    }

    public async Task<Result<DriverAliasDto>> AddAliasAsync(int driverId, string recognizedName, bool isPrimary = false)
    {
        if (string.IsNullOrWhiteSpace(recognizedName))
            return Result<DriverAliasDto>.Failure("Alias / recognized bank payment name cannot be empty.");

        var driver = await _dbContext.Drivers.FindAsync(driverId);
        if (driver == null)
            return Result<DriverAliasDto>.Failure($"Driver with ID {driverId} not found.");

        var normalized = NormalizeAlias(recognizedName);

        // Enforce Database-Level Unique Alias Rule across drivers
        var existingAlias = await _dbContext.DriverPaymentNames
            .Include(a => a.Driver)
            .FirstOrDefaultAsync(a => a.NormalizedName == normalized);

        if (existingAlias != null)
        {
            if (existingAlias.DriverId == driverId)
            {
                return Result<DriverAliasDto>.Failure($"Alias '{recognizedName}' is already registered for this driver.");
            }
            return Result<DriverAliasDto>.Failure(
                $"Alias '{recognizedName}' (normalized: '{normalized}') is already assigned to driver '{existingAlias.Driver.FullName}' (ID: {existingAlias.DriverId}). Duplicate normalized aliases across different drivers are strictly prohibited.");
        }

        // If setting as primary, demote any current primary alias for this driver
        if (isPrimary)
        {
            var currentPrimaries = await _dbContext.DriverPaymentNames
                .Where(a => a.DriverId == driverId && a.IsPrimary)
                .ToListAsync();

            foreach (var cp in currentPrimaries)
            {
                cp.IsPrimary = false;
            }
        }
        else
        {
            // If this is the driver's very first alias, make it primary automatically
            var hasAny = await _dbContext.DriverPaymentNames.AnyAsync(a => a.DriverId == driverId);
            if (!hasAny)
                isPrimary = true;
        }

        var newAlias = new DriverPaymentName
        {
            DriverId = driverId,
            RecognizedName = recognizedName.Trim().ToUpperInvariant(),
            NormalizedName = normalized,
            IsPrimary = isPrimary
        };

        _dbContext.DriverPaymentNames.Add(newAlias);
        await _dbContext.SaveChangesAsync();

        await ReEvaluatePendingBankTransactionsForAliasAsync(driver, newAlias);

        await _auditService.LogAsync(
            action: "AddDriverAlias",
            entity: "DriverPaymentName",
            entityId: newAlias.Id.ToString(),
            oldValue: null,
            newValue: $"{newAlias.RecognizedName} for {driver.FullName}",
            description: $"Registered payment alias '{newAlias.RecognizedName}' (Normalized: '{normalized}') for driver {driver.FullName}");

        return Result<DriverAliasDto>.Success(new DriverAliasDto(
            newAlias.Id,
            newAlias.DriverId,
            newAlias.RecognizedName,
            newAlias.NormalizedName,
            newAlias.IsPrimary
        ));
    }

    public async Task<Result<DriverAliasDto>> UpdateAliasAsync(int aliasId, int driverId, string recognizedName, bool isPrimary = false)
    {
        if (string.IsNullOrWhiteSpace(recognizedName))
            return Result<DriverAliasDto>.Failure("Alias / recognized bank payment name cannot be empty.");

        var alias = await _dbContext.DriverPaymentNames
            .Include(a => a.Driver)
            .FirstOrDefaultAsync(a => a.Id == aliasId);

        if (alias == null)
            return Result<DriverAliasDto>.Failure("Alias not found.");

        var targetDriver = await _dbContext.Drivers.FindAsync(driverId);
        if (targetDriver == null)
            return Result<DriverAliasDto>.Failure($"Driver with ID {driverId} not found.");

        var normalized = NormalizeAlias(recognizedName);

        // Enforce uniqueness across all other aliases
        var existingAlias = await _dbContext.DriverPaymentNames
            .Include(a => a.Driver)
            .FirstOrDefaultAsync(a => a.NormalizedName == normalized && a.Id != aliasId);

        if (existingAlias != null)
        {
            if (existingAlias.DriverId == driverId)
            {
                return Result<DriverAliasDto>.Failure($"Alias '{recognizedName}' is already registered for this driver.");
            }
            return Result<DriverAliasDto>.Failure(
                $"Alias '{recognizedName}' (normalized: '{normalized}') is already assigned to driver '{existingAlias.Driver.FullName}' (ID: {existingAlias.DriverId}). Duplicate normalized aliases across different drivers are strictly prohibited.");
        }

        var oldDriverId = alias.DriverId;
        var oldDriverName = alias.Driver?.FullName ?? oldDriverId.ToString();
        var oldName = alias.RecognizedName;
        var wasPrimary = alias.IsPrimary;

        // If driver changed and alias was primary for old driver, promote next alias on old driver
        if (oldDriverId != driverId && wasPrimary)
        {
            var nextAliasForOldDriver = await _dbContext.DriverPaymentNames
                .Where(a => a.DriverId == oldDriverId && a.Id != aliasId)
                .FirstOrDefaultAsync();

            if (nextAliasForOldDriver != null)
            {
                nextAliasForOldDriver.IsPrimary = true;
            }
        }

        // If setting as primary, demote any current primary alias for the target driver
        if (isPrimary)
        {
            var currentPrimaries = await _dbContext.DriverPaymentNames
                .Where(a => a.DriverId == driverId && a.IsPrimary && a.Id != aliasId)
                .ToListAsync();

            foreach (var cp in currentPrimaries)
            {
                cp.IsPrimary = false;
            }
        }
        else
        {
            // If this is the driver's only alias, keep it as primary
            var otherAliasesExist = await _dbContext.DriverPaymentNames
                .AnyAsync(a => a.DriverId == driverId && a.Id != aliasId);
            if (!otherAliasesExist)
            {
                isPrimary = true;
            }
        }

        alias.DriverId = driverId;
        alias.RecognizedName = recognizedName.Trim().ToUpperInvariant();
        alias.NormalizedName = normalized;
        alias.IsPrimary = isPrimary;

        await _dbContext.SaveChangesAsync();

        await ReEvaluatePendingBankTransactionsForAliasAsync(targetDriver, alias);

        await _auditService.LogAsync(
            action: "UpdateDriverAlias",
            entity: "DriverPaymentName",
            entityId: alias.Id.ToString(),
            oldValue: $"{oldName} (Driver: {oldDriverName})",
            newValue: $"{alias.RecognizedName} (Driver: {targetDriver.FullName}, Primary: {alias.IsPrimary})",
            description: $"Updated payment alias to '{alias.RecognizedName}' (Normalized: '{normalized}') for driver {targetDriver.FullName}");

        return Result<DriverAliasDto>.Success(new DriverAliasDto(
            alias.Id,
            alias.DriverId,
            alias.RecognizedName,
            alias.NormalizedName,
            alias.IsPrimary
        ));
    }

    public async Task<Result> RemoveAliasAsync(int aliasId)
    {
        var alias = await _dbContext.DriverPaymentNames
            .Include(a => a.Driver)
            .FirstOrDefaultAsync(a => a.Id == aliasId);

        if (alias == null)
            return Result.Failure("Alias not found.");

        var driverId = alias.DriverId;
        var wasPrimary = alias.IsPrimary;

        _dbContext.DriverPaymentNames.Remove(alias);
        await _dbContext.SaveChangesAsync();

        // If the removed alias was primary, promote the next available alias if one exists
        if (wasPrimary)
        {
            var nextAlias = await _dbContext.DriverPaymentNames
                .Where(a => a.DriverId == driverId)
                .FirstOrDefaultAsync();

            if (nextAlias != null)
            {
                nextAlias.IsPrimary = true;
                await _dbContext.SaveChangesAsync();
            }
        }

        await _auditService.LogAsync(
            action: "RemoveDriverAlias",
            entity: "DriverPaymentName",
            entityId: aliasId.ToString(),
            oldValue: alias.RecognizedName,
            newValue: null,
            description: $"Removed alias '{alias.RecognizedName}' for driver ID {driverId}");

        return Result.Success();
    }

    public async Task<Result> SetPrimaryAliasAsync(int aliasId)
    {
        var alias = await _dbContext.DriverPaymentNames.FindAsync(aliasId);
        if (alias == null)
            return Result.Failure("Alias not found.");

        var currentPrimaries = await _dbContext.DriverPaymentNames
            .Where(a => a.DriverId == alias.DriverId && a.IsPrimary && a.Id != aliasId)
            .ToListAsync();

        foreach (var cp in currentPrimaries)
        {
            cp.IsPrimary = false;
        }

        alias.IsPrimary = true;
        await _dbContext.SaveChangesAsync();

        return Result.Success();
    }

    public async Task<IReadOnlyList<DriverAliasDto>> GetAliasesForDriverAsync(int driverId)
    {
        return await _dbContext.DriverPaymentNames
            .Where(a => a.DriverId == driverId)
            .OrderByDescending(a => a.IsPrimary)
            .ThenBy(a => a.RecognizedName)
            .Select(a => new DriverAliasDto(a.Id, a.DriverId, a.RecognizedName, a.NormalizedName, a.IsPrimary))
            .ToListAsync();
    }

    public async Task<Result> ChangeDriverStatusAsync(int driverId, DriverStatus newStatus)
    {
        return await ChangeDriverStatusAsync(new ChangeDriverStatusDto(
            driverId,
            newStatus,
            DateTime.UtcNow.Date,
            "Status changed by owner."
        ));
    }

    public async Task<Result> ChangeDriverStatusAsync(ChangeDriverStatusDto dto)
    {
        var isRelational = _dbContext.Database.IsRelational();
        using var transaction = isRelational ? await _dbContext.Database.BeginTransactionAsync() : null;

        try
        {
            var driver = await _dbContext.Drivers.FindAsync(dto.DriverId);
            if (driver == null)
                return Result.Failure($"Driver with ID {dto.DriverId} not found.");

            var oldStatus = driver.Status;
            driver.Status = dto.NewStatus;
            var effDate = dto.EffectiveDate != DateTime.MinValue ? dto.EffectiveDate.Date : DateTime.UtcNow.Date;

            // If driver left, inactive, or suspended, end active vehicle assignments on prior day
            if (dto.NewStatus == DriverStatus.Inactive || dto.NewStatus == DriverStatus.Left || dto.NewStatus == DriverStatus.Suspended)
            {
                var activeAssignments = await _dbContext.DriverVehicleAssignments
                    .Include(a => a.Vehicle)
                    .Where(a => a.DriverId == dto.DriverId
                             && a.Status == AssignmentStatus.Active
                             && (!a.EndDate.HasValue || a.EndDate.Value.Date >= effDate))
                    .ToListAsync();

                foreach (var a in activeAssignments)
                {
                    var priorDay = effDate.AddDays(-1);
                    a.EndDate = priorDay >= a.StartDate.Date ? priorDay : a.StartDate.Date;
                    a.Status = AssignmentStatus.Ended;
                    a.UpdatedAt = DateTime.UtcNow;
                    a.UpdatedBy = dto.ChangedBy ?? "Fleet Owner";
                    a.Notes = string.IsNullOrWhiteSpace(a.Notes)
                        ? $"Ended automatically due to driver status change to {dto.NewStatus} (Effective: {effDate:yyyy-MM-dd})."
                        : $"{a.Notes}; Ended automatically due to driver status change to {dto.NewStatus} (Effective: {effDate:yyyy-MM-dd}).";

                    await _auditService.LogAsync(
                        action: "DriverAssignmentStatusEnded",
                        entity: "DriverVehicleAssignment",
                        entityId: a.Id.ToString(),
                        oldValue: "Status: Active",
                        newValue: $"Status: Ended (End Date: {a.EndDate:yyyy-MM-dd})",
                        description: $"Ended vehicle assignment on {a.Vehicle.RegistrationNumber} because driver status transitioned to {dto.NewStatus}.");
                }
            }

            await _dbContext.SaveChangesAsync();

            await _auditService.LogAsync(
                action: "ChangeDriverStatus",
                entity: "Driver",
                entityId: driver.Id.ToString(),
                oldValue: oldStatus.ToString(),
                newValue: dto.NewStatus.ToString(),
                description: $"Driver status changed from {oldStatus} to {dto.NewStatus} effective {effDate:yyyy-MM-dd}. User: {dto.ChangedBy ?? "Fleet Owner"}. Reason: {dto.Reason ?? "Not specified"}");

            if (transaction != null) await transaction.CommitAsync();
            return Result.Success();
        }
        catch (Exception ex)
        {
            if (transaction != null) await transaction.RollbackAsync();
            return Result.Failure($"Failed to change driver status: {ex.Message}");
        }
    }

    public async Task<DriverComprehensiveDetailDto?> GetDriverComprehensiveDetailAsync(int driverId)
    {
        var overview = await GetDriverDetailAsync(driverId);
        if (overview == null) return null;

        // Vehicle history
        var vehicleHistory = await _dbContext.DriverVehicleAssignments
            .Include(a => a.Vehicle)
            .Include(a => a.Driver)
            .Where(a => a.DriverId == driverId)
            .OrderByDescending(a => a.StartDate)
            .Select(a => new DriverVehicleAssignmentDto(
                a.Id,
                a.DriverId,
                overview.FullName,
                a.VehicleId,
                a.Vehicle.RegistrationNumber,
                a.StartDate,
                a.EndDate,
                a.DailyTarget,
                a.Status,
                a.IsActive,
                a.Notes,
                a.CreatedBy,
                a.CreatedAt,
                a.UpdatedAt,
                a.IsCoDriver,
                a.ShiftType
            ))
            .ToListAsync();

        // Payment Attribution (Remittances with matched alias/name, amount, ref, vehicle, status)
        var payments = await _dbContext.Payments
            .Include(p => p.Vehicle)
            .Include(p => p.BankTransaction)
            .Where(p => p.DriverId == driverId)
            .OrderByDescending(p => p.PaymentDate)
            .Take(100)
            .ToListAsync();

        var remittances = payments.Select(p => new DriverPaymentAttributionDto(
            p.PaymentDate,
            p.BankTransaction != null ? (p.BankTransaction.DepositorName ?? p.BankTransaction.OriginalDepositorName ?? overview.FullName) : overview.FullName,
            p.Amount,
            p.BankTransaction != null ? p.BankTransaction.ExternalTransactionReference : ("PAY-" + p.Id),
            p.Vehicle != null ? p.Vehicle.RegistrationNumber : "Unassigned",
            p.MatchingMethod.ToString(),
            p.Status.ToString()
        )).ToList();

        // Rule: Vehicles have daily remittance targets and deficits.
        // Vehicle deficits are never converted into personal driver debts or duplicated across drivers.
        var arrears = new List<DriverArrearsSummaryDto>();

        // Compliance records
        var complianceRecords = await _dbContext.DriverComplianceRecords
            .Where(c => c.DriverId == driverId)
            .OrderByDescending(c => c.CreatedAt)
            .ToListAsync();

        var compliance = complianceRecords.Select(c => new DriverComplianceDto(
            c.Id,
            c.DocumentType,
            c.ReferenceNumber,
            c.ExpiryDate,
            c.Status,
            c.Notes,
            c.DocumentUrl
        )).ToList();

        // Activity / Audit Trail
        var driverIdStr = driverId.ToString();
        var activities = await _dbContext.AuditLogs
            .Where(l => (l.Entity == "Driver" && l.EntityId == driverIdStr) ||
                        (l.Entity == "DriverVehicleAssignment" && l.Description != null && l.Description.Contains(overview.FullName)))
            .OrderByDescending(l => l.Timestamp)
            .Take(50)
            .Select(l => new AuditLogDto(
                l.Id,
                l.Timestamp,
                l.Action,
                l.Entity,
                l.EntityId,
                l.PerformedBy,
                l.Description,
                l.PreviousValue,
                l.NewValue
            ))
            .ToListAsync();

        return new DriverComprehensiveDetailDto(
            overview,
            vehicleHistory,
            remittances,
            arrears,
            compliance,
            activities
        );
    }

    public async Task<Result> DeleteDriverAsync(int driverId)
    {
        var driver = await _dbContext.Drivers.FindAsync(driverId);
        if (driver == null) return Result.Failure("Driver not found.");

        // Historical Data Preservation: Guard against hard deletion of drivers with operational or financial history
        var hasHistory = await _dbContext.DriverVehicleAssignments.AnyAsync(a => a.DriverId == driverId)
                      || await _dbContext.Payments.AnyAsync(p => p.DriverId == driverId)
                      || await _dbContext.DailyRemittances.AnyAsync(r => r.DriverId == driverId)
                      || await _dbContext.DriverPaymentNames.AnyAsync(a => a.DriverId == driverId);

        if (hasHistory)
        {
            return Result.Failure(
                $"Driver '{driver.FullName}' cannot be hard-deleted because operational or financial records exist. Please set driver status to Inactive instead to preserve history.");
        }

        _dbContext.Drivers.Remove(driver);
        await _dbContext.SaveChangesAsync();

        await _auditService.LogAsync(
            action: "DriverHardDeleted",
            entity: "Driver",
            entityId: driverId.ToString(),
            oldValue: driver.FullName,
            newValue: null,
            description: $"Driver '{driver.FullName}' was permanently deleted as they had no operational history.");

        return Result.Success();
    }

    public async Task<DriverStatementDto?> GetDriverStatementAsync(int driverId, DateTime fromDate, DateTime toDate)
    {
        var driver = await _dbContext.Drivers.AsNoTracking().FirstOrDefaultAsync(d => d.Id == driverId);
        if (driver == null) return null;

        var start = fromDate.Date;
        var end = toDate.Date;
        var holidays = await _dbContext.PublicHolidays.AsNoTracking().ToListAsync();

        var shifts = await _dbContext.DailyRemittanceDriverShifts
            .AsNoTracking()
            .Include(s => s.DailyRemittance)
                .ThenInclude(r => r.Vehicle)
            .Where(s => s.DriverId == driverId
                     && s.DailyRemittance.RemittanceDate >= start
                     && s.DailyRemittance.RemittanceDate <= end)
            .OrderByDescending(s => s.DailyRemittance.RemittanceDate)
            .ToListAsync();

        var driverPayments = await _dbContext.Payments
            .AsNoTracking()
            .Where(p => p.DriverId == driverId && p.Status != PaymentStatus.Reversed && p.PaymentDate >= start && p.PaymentDate <= end)
            .ToListAsync();

        var remittanceIds = shifts.Select(s => s.DailyRemittanceId).Distinct().ToList();
        var shiftCountsByRemittance = await _dbContext.DailyRemittanceDriverShifts
            .AsNoTracking()
            .Where(s => remittanceIds.Contains(s.DailyRemittanceId) && !s.IsDayOff && s.ScheduleStatus != ScheduleStatus.Cancelled)
            .GroupBy(s => s.DailyRemittanceId)
            .Select(g => new { RemittanceId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.RemittanceId, x => x.Count);

        var holidayDecisions = await _dbContext.PublicHolidayOccurrenceDecisions
            .AsNoTracking()
            .Where(d => d.HolidayDate >= DateOnly.FromDateTime(start) && d.HolidayDate <= DateOnly.FromDateTime(end))
            .ToDictionaryAsync(d => d.HolidayDate);

        int worked = 0, holCount = 0, offCount = 0;
        decimal totalTarget = 0m;
        var shiftItems = new List<DriverStatementShiftItemDto>();

        foreach (var s in shifts)
        {
            var dt = s.DailyRemittance.RemittanceDate.Date;
            var dOnly = DateOnly.FromDateTime(dt);
            var hol = holidays.FirstOrDefault(h => h.Date == dOnly || (h.IsRecurringAnnual && h.Date.Month == dOnly.Month && h.Date.Day == dOnly.Day));
            bool isHol = hol != null;

            if (isHol) holCount++;
            if (s.IsDayOff) offCount++;
            else if (s.ScheduleStatus != ScheduleStatus.Cancelled) worked++;

            decimal indTarget;
            if (isHol)
            {
                if (holidayDecisions.TryGetValue(dOnly, out var hDec))
                {
                    indTarget = hDec.DecisionStatus is HolidayDecisionStatus.Exempted or HolidayDecisionStatus.Pending
                        ? 0m
                        : (s.IndicativeTarget > 0m ? s.IndicativeTarget : s.DailyRemittance.ExpectedAmount);
                }
                else
                {
                    indTarget = s.DailyRemittance.Status is DailyRemittanceStatus.Exempted or DailyRemittanceStatus.PendingHolidayDecision
                        ? 0m
                        : s.IndicativeTarget;
                }
            }
            else
            {
                indTarget = s.IndicativeTarget;
            }
            totalTarget += indTarget;

            // Attribute collections to this specific driver rather than double-crediting the whole vehicle's CachedAllocatedAmount
            int activeShiftCount = shiftCountsByRemittance.TryGetValue(s.DailyRemittanceId, out int cnt) ? cnt : 1;
            decimal driverDayPayments = driverPayments
                .Where(p => p.PaymentDate.Date == dt && p.VehicleId == s.DailyRemittance.VehicleId)
                .Sum(p => p.Amount);
            decimal attributedRemitted = activeShiftCount > 1
                ? driverDayPayments
                : (driverDayPayments > 0m ? driverDayPayments : s.DailyRemittance.CachedAllocatedAmount);

            shiftItems.Add(new DriverStatementShiftItemDto(
                Date: dt,
                VehicleRegistration: s.DailyRemittance.Vehicle?.RegistrationNumber ?? "Unassigned",
                ShiftType: s.ShiftType.ToString(),
                Status: isHol ? "PublicHoliday" : (s.IsDayOff ? (s.DayOffType ?? "DayOff") : s.ScheduleStatus.ToString()),
                IsPublicHoliday: isHol,
                PublicHolidayName: hol?.Name,
                IndicativeTarget: indTarget,
                RemittedAmount: attributedRemitted
            ));
        }

        decimal totalRemitted = driverPayments.Sum(p => p.Amount);

        var loans = await _dbContext.DriverLoans
            .AsNoTracking()
            .Include(l => l.Repayments)
            .Where(l => l.DriverId == driverId)
            .ToListAsync();
        decimal outstandingLoan = loans.Where(l => l.Status == LoanStatus.Active).Sum(l => l.OutstandingPrincipal);

        var loanMovements = new List<DriverStatementLoanItemDto>();
        foreach (var l in loans)
        {
            if (l.DisbursementDate.Date >= start && l.DisbursementDate.Date <= end)
                loanMovements.Add(new DriverStatementLoanItemDto(l.DisbursementDate.Date, l.LoanReference, "Disbursement", l.PrincipalAmount, l.OutstandingPrincipal));
            foreach (var rep in l.Repayments.Where(r => r.PaymentDate.Date >= start && r.PaymentDate.Date <= end))
                loanMovements.Add(new DriverStatementLoanItemDto(rep.PaymentDate.Date, rep.Reference ?? l.LoanReference, "Repayment", -(rep.PrincipalPaid + rep.InterestPaid), l.OutstandingPrincipal));
        }
        loanMovements = [.. loanMovements.OrderByDescending(x => x.Date)];

        var allSavings = await _dbContext.DriverSavingsTransactions
            .AsNoTracking()
            .Where(s => s.DriverId == driverId)
            .OrderBy(s => s.TransactionDate)
            .ThenBy(s => s.Id)
            .ToListAsync();

        decimal runningSav = 0m;
        var savingsMovements = new List<DriverStatementSavingsItemDto>();
        foreach (var sv in allSavings)
        {
            runningSav += sv.MovementType == DriverSavingsMovementType.Contribution ? sv.Amount : -sv.Amount;
            if (sv.TransactionDate.Date >= start && sv.TransactionDate.Date <= end)
            {
                savingsMovements.Add(new DriverStatementSavingsItemDto(
                    sv.TransactionDate.Date,
                    string.IsNullOrWhiteSpace(sv.Reference) ? $"SAV-{sv.Id}" : sv.Reference,
                    sv.MovementType.ToString(),
                    sv.MovementType == DriverSavingsMovementType.Contribution ? sv.Amount : -sv.Amount,
                    runningSav));
            }
        }
        savingsMovements = [.. savingsMovements.OrderByDescending(x => x.Date)];

        return new DriverStatementDto(
            DriverId: driver.Id,
            DriverName: driver.FullName,
            PhoneNumber: driver.PhoneNumber,
            FromDate: start,
            ToDate: end,
            ShiftsWorked: worked,
            PublicHolidaysCount: holCount,
            DaysOffCount: offCount,
            TotalIndicativeTarget: totalTarget,
            TotalRemittancesCollected: totalRemitted,
            OutstandingLoanBalance: outstandingLoan,
            CurrentSavingsBalance: runningSav,
            Shifts: shiftItems,
            LoanMovements: loanMovements,
            SavingsMovements: savingsMovements
        );
    }

    public static string NormalizeAlias(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return string.Empty;

        // Uppercase, replace punctuation/special symbols with space, collapse multiple spaces
        var cleaned = MyRegex().Replace(name.Trim().ToUpperInvariant(), " ");
        return SpaceRegex().Replace(cleaned, " ").Trim();
    }

    private async Task ReEvaluatePendingBankTransactionsForAliasAsync(Driver driver, DriverPaymentName alias)
    {
        if (string.IsNullOrWhiteSpace(alias.NormalizedName)) return;

        var pendingTxs = await _dbContext.BankTransactions
            .Where(t => !t.PaymentId.HasValue &&
                        (t.Status == BankTransactionStatus.Unmatched || t.Status == BankTransactionStatus.NeedsReview))
            .ToListAsync();

        if (pendingTxs.Count == 0) return;

        var aliasTokens = alias.NormalizedName.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var activeAssignments = await _dbContext.DriverVehicleAssignments
            .Include(a => a.Vehicle)
            .AsNoTracking()
            .Where(a => a.DriverId == driver.Id)
            .ToListAsync();

        bool changed = false;
        foreach (var tx in pendingTxs)
        {
            string rawDep = !string.IsNullOrWhiteSpace(tx.DepositorName) ? tx.DepositorName : (tx.OriginalDepositorName ?? string.Empty);
            string txNorm = NormalizeAlias(rawDep);
            if (string.IsNullOrWhiteSpace(txNorm)) continue;

            bool matches = txNorm == alias.NormalizedName;
            if (!matches && aliasTokens.Length > 0)
            {
                var txTokens = txNorm.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                matches = txTokens.Length > 0 && (aliasTokens.All(t => txTokens.Contains(t)) || txTokens.All(t => aliasTokens.Contains(t)));
            }
            if (!matches) continue;

            var txDate = tx.TransactionDate.Date;
            var assignment = activeAssignments.FirstOrDefault(a =>
                a.StartDate.Date <= txDate && (!a.EndDate.HasValue || a.EndDate.Value.Date >= txDate));

            if (assignment != null)
            {
                tx.AutomatedResolutionStatus = PaymentResolutionStatus.Matched;
                tx.FinalResolutionStatus = PaymentResolutionStatus.Matched;
                tx.Status = BankTransactionStatus.MatchedPendingConfirmation;
                tx.ReviewReason = ReconciliationReviewReason.None;
                tx.ReviewReasonExplanation = $"Matched driver '{driver.FullName}' ({assignment.Vehicle?.RegistrationNumber}) via registered alias '{alias.RecognizedName}'. Confirm deposit purpose to credit ledger.";
            }
            else
            {
                tx.AutomatedResolutionStatus = PaymentResolutionStatus.DriverMatchedVehicleUnresolved;
                tx.Status = BankTransactionStatus.NeedsReview;
                tx.ReviewReason = ReconciliationReviewReason.DriverFoundVehicleUnresolved;
                tx.ReviewReasonExplanation = $"Driver '{driver.FullName}' recognized via alias '{alias.RecognizedName}', but no active vehicle assignment existed on {txDate:yyyy-MM-dd}.";
            }
            changed = true;
        }

        if (changed)
        {
            await _dbContext.SaveChangesAsync();
        }
    }

    public async Task<IReadOnlyList<DriverRouteAssignmentDto>> GetDriverRoutesAsync(int driverId)
    {
        var explicitRows = await _dbContext.DriverRouteAssignments
            .AsNoTracking()
            .Include(r => r.Route)
            .Include(r => r.Vehicle)
            .Where(r => r.DriverId == driverId)
            .OrderByDescending(r => r.IsActive)
            .ThenByDescending(r => r.StartDate)
            .Select(r => new DriverRouteAssignmentDto(
                r.Id,
                r.DriverId,
                r.RouteId,
                r.Route.RouteName,
                r.VehicleId,
                r.Vehicle != null ? r.Vehicle.RegistrationNumber : null,
                r.StartDate,
                r.EndDate,
                r.IsActive,
                r.Notes))
            .ToListAsync();

        // Also derive route entries from the driver's vehicle assignments (for historical assignments
        // created before automatic route-sync was added, since routes live on the Vehicle side).
        var vehicleAssignments = await _dbContext.DriverVehicleAssignments
            .AsNoTracking()
            .Include(a => a.Vehicle)
                .ThenInclude(v => v.Route)
            .Where(a => a.DriverId == driverId && a.Vehicle.RouteId != null && a.Vehicle.Route != null)
            .OrderByDescending(a => a.Status == AssignmentStatus.Active)
            .ThenByDescending(a => a.StartDate)
            .ToListAsync();

        var merged = new List<DriverRouteAssignmentDto>(explicitRows);
        foreach (var va in vehicleAssignments)
        {
            bool isActive = va.Status == AssignmentStatus.Active;
            bool alreadyTracked = explicitRows.Any(e =>
                e.VehicleId == va.VehicleId
                && e.RouteId == va.Vehicle.RouteId!.Value
                && e.IsActive == isActive);
            if (alreadyTracked) continue;

            merged.Add(new DriverRouteAssignmentDto(
                -va.Id,
                driverId,
                va.Vehicle.RouteId!.Value,
                va.Vehicle.Route!.RouteName,
                va.VehicleId,
                va.Vehicle.RegistrationNumber,
                va.StartDate,
                va.EndDate,
                isActive,
                $"Synced from vehicle {va.Vehicle.RegistrationNumber}"));
        }

        return [.. merged
            .OrderByDescending(r => r.IsActive)
            .ThenByDescending(r => r.StartDate)];
    }

    public async Task<Result<DriverRouteAssignmentDto>> AssignDriverRouteAsync(int driverId, AssignDriverRouteDto dto, string actor = "Owner")
    {
        var driver = await _dbContext.Drivers.FirstOrDefaultAsync(d => d.Id == driverId);
        if (driver == null) return Result<DriverRouteAssignmentDto>.Failure("Driver not found.");

        var route = await _dbContext.Routes.AsNoTracking().FirstOrDefaultAsync(r => r.Id == dto.RouteId);
        if (route == null) return Result<DriverRouteAssignmentDto>.Failure("Route not found.");

        var startDate = (dto.StartDate ?? DateTime.UtcNow.AddHours(3)).Date;
        var activePrev = await _dbContext.DriverRouteAssignments
            .Where(r => r.DriverId == driverId && r.IsActive)
            .ToListAsync();
        foreach (var prev in activePrev)
        {
            prev.IsActive = false;
            prev.EndDate = startDate;
        }

        var assignment = new DriverRouteAssignment
        {
            DriverId = driverId,
            RouteId = dto.RouteId,
            VehicleId = dto.VehicleId,
            StartDate = startDate,
            IsActive = true,
            Notes = dto.Notes?.Trim()
        };
        _dbContext.DriverRouteAssignments.Add(assignment);
        driver.PrimaryRouteId = dto.RouteId;
        await _dbContext.SaveChangesAsync();

        await _auditService.LogAsync("AssignDriverRoute", "Driver", driverId.ToString(), null, route.RouteName, $"Assigned route '{route.RouteName}' to driver {driver.FullName}", actor);

        string? vehReg = dto.VehicleId.HasValue
            ? await _dbContext.Vehicles.AsNoTracking().Where(v => v.Id == dto.VehicleId.Value).Select(v => v.RegistrationNumber).FirstOrDefaultAsync()
            : null;

        return Result<DriverRouteAssignmentDto>.Success(new DriverRouteAssignmentDto(
            assignment.Id, driverId, route.Id, route.RouteName, dto.VehicleId, vehReg, startDate, null, true, assignment.Notes));
    }

    public async Task<IReadOnlyList<DriverIncidentDto>> GetDriverIncidentsAsync(int driverId)
    {
        return await _dbContext.DriverIncidents
            .AsNoTracking()
            .Include(i => i.Vehicle)
            .Where(i => i.DriverId == driverId)
            .OrderByDescending(i => i.IncidentDate)
            .ThenByDescending(i => i.Id)
            .Select(i => new DriverIncidentDto(
                i.Id,
                i.DriverId,
                i.VehicleId,
                i.Vehicle != null ? i.Vehicle.RegistrationNumber : null,
                i.IncidentDate,
                i.Category,
                i.Severity,
                i.Description,
                i.ActionTaken,
                i.DeductionPoints,
                i.FineOrDamageAmount,
                i.ChargeToDriverRecoverable,
                i.IsResolved,
                i.ResolutionNotes,
                i.JournalEntryId,
                i.CreatedBy,
                i.CreatedAt))
            .ToListAsync();
    }

    public async Task<Result<DriverIncidentDto>> CreateDriverIncidentAsync(int driverId, CreateDriverIncidentDto dto)
    {
        var driver = await _dbContext.Drivers.FirstOrDefaultAsync(d => d.Id == driverId);
        if (driver == null) return Result<DriverIncidentDto>.Failure("Driver not found.");
        if (string.IsNullOrWhiteSpace(dto.Description)) return Result<DriverIncidentDto>.Failure("Incident description is required.");

        var incident = new DriverIncident
        {
            DriverId = driverId,
            VehicleId = dto.VehicleId,
            IncidentDate = dto.IncidentDate,
            Category = dto.Category,
            Severity = dto.Severity,
            Description = dto.Description.Trim(),
            ActionTaken = dto.ActionTaken,
            DeductionPoints = Math.Max(0, dto.DeductionPoints),
            FineOrDamageAmount = Math.Max(0m, dto.FineOrDamageAmount),
            ChargeToDriverRecoverable = dto.ChargeToDriverRecoverable,
            IsResolved = dto.ActionTaken == DriverIncidentAction.Cleared,
            CreatedBy = string.IsNullOrWhiteSpace(dto.CreatedBy) ? "Owner" : dto.CreatedBy.Trim()
        };
        _dbContext.DriverIncidents.Add(incident);
        await _dbContext.SaveChangesAsync();

        if (incident.ChargeToDriverRecoverable && incident.FineOrDamageAmount > 0m)
        {
            var incDate = incident.IncidentDate.ToDateTime(TimeOnly.MinValue);
            var loan = new DriverLoan
            {
                LoanReference = $"INC-{incident.Id}",
                DriverId = driverId,
                PrincipalAmount = incident.FineOrDamageAmount,
                InterestRatePercent = 0m,
                OutstandingPrincipal = incident.FineOrDamageAmount,
                DisbursementDate = incDate,
                PaymentMethod = "Clearing",
                Status = LoanStatus.Active,
                Notes = $"Recoverable incident #{incident.Id}: {incident.Category}"
            };
            _dbContext.DriverLoans.Add(loan);
            await _dbContext.SaveChangesAsync();

            var jRes = await _journalService.PostJournalAsync(new PostJournalRequestDto(
                AccountingDate: incDate,
                Description: $"Recoverable driver incident #{incident.Id} ({driver.FullName})",
                SourceType: AccountingSourceType.DriverLoan,
                SourceRecordId: loan.Id.ToString(),
                Lines:
                [
                    new(AccountingCodes.DriverLoansReceivable, incident.FineOrDamageAmount, 0m, $"Incident recovery charge ({loan.LoanReference})", incident.VehicleId, driverId),
                    new(AccountingCodes.OtherOperatingIncome, 0m, incident.FineOrDamageAmount, $"Driver incident recovery income ({loan.LoanReference})", incident.VehicleId, driverId)
                ],
                IdempotencyKey: $"INC_RECOV:{incident.Id}"), incident.CreatedBy);

            if (!jRes.IsSuccess)
                return Result<DriverIncidentDto>.Failure(jRes.ErrorMessage ?? "Failed to post recoverable incident journal.");

            incident.JournalEntryId = jRes.Value!.Id;
            loan.JournalEntryId = jRes.Value.Id;
            await _dbContext.SaveChangesAsync();
        }

        await _auditService.LogAsync("LogDriverIncident", "DriverIncident", incident.Id.ToString(), null, $"{incident.Category} ({incident.Severity})", $"Logged incident for {driver.FullName}", incident.CreatedBy);

        string? vehReg = incident.VehicleId.HasValue
            ? await _dbContext.Vehicles.AsNoTracking().Where(v => v.Id == incident.VehicleId.Value).Select(v => v.RegistrationNumber).FirstOrDefaultAsync()
            : null;

        return Result<DriverIncidentDto>.Success(new DriverIncidentDto(
            incident.Id, incident.DriverId, incident.VehicleId, vehReg, incident.IncidentDate, incident.Category,
            incident.Severity, incident.Description, incident.ActionTaken, incident.DeductionPoints,
            incident.FineOrDamageAmount, incident.ChargeToDriverRecoverable, incident.IsResolved,
            incident.ResolutionNotes, incident.JournalEntryId, incident.CreatedBy, incident.CreatedAt));
    }

    public async Task<Result<DriverIncidentDto>> ResolveDriverIncidentAsync(int driverId, int incidentId, ResolveDriverIncidentDto dto)
    {
        var incident = await _dbContext.DriverIncidents
            .Include(i => i.Vehicle)
            .FirstOrDefaultAsync(i => i.Id == incidentId && i.DriverId == driverId);
        if (incident == null) return Result<DriverIncidentDto>.Failure("Incident not found.");

        incident.IsResolved = true;
        incident.ResolutionNotes = dto.ResolutionNotes?.Trim();
        await _dbContext.SaveChangesAsync();

        return Result<DriverIncidentDto>.Success(new DriverIncidentDto(
            incident.Id, incident.DriverId, incident.VehicleId, incident.Vehicle?.RegistrationNumber,
            incident.IncidentDate, incident.Category, incident.Severity, incident.Description,
            incident.ActionTaken, incident.DeductionPoints, incident.FineOrDamageAmount,
            incident.ChargeToDriverRecoverable, incident.IsResolved, incident.ResolutionNotes,
            incident.JournalEntryId, incident.CreatedBy, incident.CreatedAt));
    }

    public async Task<DriverPerformanceDto?> GetDriverPerformanceAsync(int driverId, DateTime? fromDate = null, DateTime? toDate = null)
    {
        var end = (toDate ?? DateTime.UtcNow.AddHours(3)).Date;
        var start = (fromDate ?? end.AddDays(-29)).Date;
        var startOnly = DateOnly.FromDateTime(start);
        var endOnly = DateOnly.FromDateTime(end);

        var driver = await _dbContext.Drivers.AsNoTracking().FirstOrDefaultAsync(d => d.Id == driverId);
        if (driver == null) return null;

        var activeDrivers = await _dbContext.Drivers.AsNoTracking().Where(d => d.Status == DriverStatus.Active).ToListAsync();
        var allShifts = await _dbContext.DailyRemittanceDriverShifts
            .AsNoTracking()
            .Include(s => s.DailyRemittance)
            .Where(s => s.DailyRemittance.RemittanceDate >= start && s.DailyRemittance.RemittanceDate <= end)
            .ToListAsync();
        var allPayments = await _dbContext.Payments
            .AsNoTracking()
            .Where(p => p.Status == PaymentStatus.Confirmed && p.PaymentDate >= start && p.PaymentDate <= end)
            .ToListAsync();
        var allIncidents = await _dbContext.DriverIncidents
            .AsNoTracking()
            .Where(i => i.IncidentDate >= startOnly && i.IncidentDate <= endOnly)
            .ToListAsync();
        var allMileage = await _dbContext.VehicleMileageLogs
            .AsNoTracking()
            .Where(m => m.WeekEndDate >= startOnly && m.WeekStartDate <= endOnly)
            .ToListAsync();

        DriverPerformanceDto ComputeFor(Driver drv, int rank, int total)
        {
            var shifts = allShifts.Where(s => s.DriverId == drv.Id).ToList();
            var workingShifts = shifts.Where(s => (s.ScheduleStatus == ScheduleStatus.Scheduled || s.ScheduleStatus == ScheduleStatus.Completed) && s.DailyRemittance.Status != DailyRemittanceStatus.Exempted).ToList();
            int scheduledCount = workingShifts.Count;
            int workedCount = workingShifts.Count(s => s.DailyRemittance.RemittanceDate <= DateTime.UtcNow.AddHours(3).Date);
            decimal expectedTarget = workingShifts.Sum(s => s.IndicativeTarget);
            decimal actualRemitted = allPayments.Where(p => p.DriverId == drv.Id).Sum(p => p.Amount);

            var incidents = allIncidents.Where(i => i.DriverId == drv.Id).ToList();
            int totalPoints = incidents.Sum(i => i.DeductionPoints);
            int neglectCount = incidents.Count(i => i.Category == DriverIncidentCategory.VehicleNeglect);
            bool hasMileageLogs = allMileage.Any(m => m.PrimaryDriverId == drv.Id);

            bool hasActivity = scheduledCount > 0 || actualRemitted > 0m || incidents.Count > 0 || hasMileageLogs;
            if (!hasActivity)
            {
                return new DriverPerformanceDto(
                    drv.Id, drv.FullName, drv.DriverType, start, end,
                    0m, 0m, "Not Rated", 0, total,
                    0m, 0m, 0m, 0m,
                    expectedTarget > 0m ? 40m : 0m, expectedTarget > 0m ? 25m : 50m, expectedTarget > 0m ? 20m : 35m, 15m,
                    expectedTarget, actualRemitted, scheduledCount, workedCount,
                    incidents.Count, totalPoints);
            }

            decimal targetScore = expectedTarget > 0m ? Math.Min(100m, Math.Round((actualRemitted / expectedTarget) * 100m, 1)) : 100m;
            decimal attendanceScore = scheduledCount > 0 ? Math.Min(100m, Math.Round((workedCount / (decimal)scheduledCount) * 100m, 1)) : 100m;
            decimal conductScore = Math.Max(0m, 100m - totalPoints);
            decimal vehicleCareScore = Math.Min(100m, Math.Max(0m, 100m - (neglectCount * 25m) + (hasMileageLogs ? 5m : 0m)));

            decimal wTarget = expectedTarget > 0m ? 40m : 0m;
            decimal wAttendance = expectedTarget > 0m ? 25m : 50m;
            decimal wConduct = expectedTarget > 0m ? 20m : 35m;
            decimal wCare = 15m;

            decimal overall = Math.Round(
                (targetScore * wTarget + attendanceScore * wAttendance + conductScore * wConduct + vehicleCareScore * wCare) / 100m, 1);
            decimal stars = Math.Round(1.0m + (overall / 100m) * 4.0m, 1);
            string tier = overall >= 85m ? "Top Performer" : (overall >= 70m ? "Good" : (overall >= 55m ? "Average" : "Needs Review"));

            return new DriverPerformanceDto(
                drv.Id, drv.FullName, drv.DriverType, start, end,
                overall, stars, tier, rank, total,
                targetScore, attendanceScore, conductScore, vehicleCareScore,
                wTarget, wAttendance, wConduct, wCare,
                expectedTarget, actualRemitted, scheduledCount, workedCount,
                incidents.Count, totalPoints);
        }

        var ranked = activeDrivers
            .Select(d => ComputeFor(d, 0, activeDrivers.Count))
            .Where(x => x.RatingTier != "Not Rated")
            .OrderByDescending(x => x.OverallScore)
            .ToList();
        int idx = ranked.FindIndex(x => x.DriverId == driverId);
        int myRank = idx >= 0 ? idx + 1 : 0;
        return ComputeFor(driver, myRank, ranked.Count);
    }

    [GeneratedRegex(@"[^A-Z0-9\s]")]
    private static partial Regex MyRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex SpaceRegex();
}
