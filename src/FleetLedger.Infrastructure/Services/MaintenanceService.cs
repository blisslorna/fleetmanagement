using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using FleetLedger.Application.Common;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Data;

namespace FleetLedger.Infrastructure.Services;

public class MaintenanceService(
    FleetLedgerDbContext dbContext,
    IAuditService auditService,
    IExpenseService? expenseService = null,
    IDailyRemittanceService? remittanceService = null) : IMaintenanceService
{
    private readonly FleetLedgerDbContext _dbContext = dbContext;
    private readonly IAuditService _auditService = auditService;
    private readonly IExpenseService _expenseService = expenseService
        ?? new ExpenseService(dbContext, auditService, new JournalService(dbContext, auditService));
    private readonly IDailyRemittanceService _remittanceService = remittanceService
        ?? new DailyRemittanceService(dbContext, new DriverAssignmentService(dbContext, auditService), auditService);

    public async Task<MaintenanceRecordDto> CreateMaintenanceAsync(CreateMaintenanceDto dto)
    {
        var vehicle = await _dbContext.Vehicles.FindAsync(dto.VehicleId)
            ?? throw new InvalidOperationException($"Vehicle ID {dto.VehicleId} was not found.");

        var (impactStart, impactEnd, adjustedExpected) = ValidateAndResolveImpactWindow(
            dto.ShiftImpactMode,
            dto.ServiceDate,
            dto.ImpactStartDate,
            dto.ImpactEndDate,
            dto.AdjustedExpectedAmount);

        await EnsureDatesNotInClosedPeriodAsync(BuildAffectedDates(dto.ServiceDate, impactStart, impactEnd, null, null));

        bool isRelational = _dbContext.Database.IsRelational();
        bool manageTx = isRelational && _dbContext.Database.CurrentTransaction == null;
        using var transaction = manageTx ? await _dbContext.Database.BeginTransactionAsync() : null;

        try
        {
            // 1. Odometer advancement invariant with audit log
            if (dto.Mileage > vehicle.CurrentMileage)
            {
                int oldMileage = vehicle.CurrentMileage;
                vehicle.CurrentMileage = dto.Mileage;
                vehicle.CurrentOdometerKm = Math.Max(vehicle.CurrentOdometerKm, dto.Mileage);
                vehicle.UpdatedAt = DateTime.UtcNow;

                await _auditService.LogAsync(
                    action: "MileageUpdated",
                    entity: "Vehicle",
                    entityId: vehicle.Id.ToString(),
                    oldValue: oldMileage.ToString(),
                    newValue: dto.Mileage.ToString(),
                    description: $"Vehicle odometer advanced from {oldMileage:N0} km to {dto.Mileage:N0} km via Maintenance Record ({dto.Description})"
                );
            }

            // 2. Create Maintenance Record
            var record = new MaintenanceRecord
            {
                VehicleId = dto.VehicleId,
                ServiceDate = dto.ServiceDate.Date,
                MaintenanceType = dto.MaintenanceType,
                Description = dto.Description.Trim(),
                Mileage = dto.Mileage,
                Cost = dto.Cost,
                Garage = dto.Garage?.Trim(),
                NextServiceDate = dto.NextServiceDate?.Date,
                NextServiceMileage = dto.NextServiceMileage,
                InvoiceNumber = dto.InvoiceNumber?.Trim(),
                TechnicianNotes = dto.TechnicianNotes?.Trim(),
                Notes = dto.Notes?.Trim(),
                Status = dto.InitialStatus,
                CompletedDate = dto.InitialStatus == MaintenanceStatus.Completed ? dto.ServiceDate.Date : null,
                ShiftImpactMode = dto.ShiftImpactMode,
                ImpactStartDate = impactStart,
                ImpactEndDate = impactEnd,
                AdjustedExpectedAmount = adjustedExpected,
                BankReference = dto.BankReference?.Trim(),
                NormalizedBankReference = BankStatementReconciliationService.NormalizeBankReference(dto.BankReference),
                BankAccountId = dto.BankAccountId
            };

            // 3. Idempotent linked expense creation via ExpenseService (posts GL 5020 journal atomically)
            if (dto.AlsoRecordExpense && dto.Cost > 0m)
            {
                var expRes = await _expenseService.RecordExpenseAsync(new CreateExpenseDto(
                    Scope: ExpenseScope.Vehicle,
                    VehicleId: vehicle.Id,
                    Category: ExpenseCategory.Maintenance,
                    Amount: dto.Cost,
                    ExpenseDate: dto.ServiceDate.Date,
                    Description: $"Maintenance ({dto.MaintenanceType}): {dto.Description.Trim()}",
                    PaymentMethod: "Bank Transfer",
                    Supplier: dto.Garage?.Trim(),
                    Reference: dto.InvoiceNumber?.Trim(),
                    ReceiptPath: null,
                    Notes: dto.Notes?.Trim(),
                    OdometerReading: dto.Mileage,
                    BankReference: dto.BankReference,
                    BankAccountId: dto.BankAccountId));
                if (!expRes.IsSuccess)
                    throw new InvalidOperationException(expRes.ErrorMessage ?? "Failed to record linked maintenance expense.");

                record.ExpenseId = expRes.Value!.Id;
            }

            _dbContext.MaintenanceRecords.Add(record);
            await _dbContext.SaveChangesAsync();

            // 4. Unified Downtime, Vehicle Status & Shift/Remittance Sync
            await SyncMaintenanceShiftImpactAsync(record, vehicle, prevStart: null, prevEnd: null, actor: "Owner");
            await _dbContext.SaveChangesAsync();

            if (transaction != null)
                await transaction.CommitAsync();

            string metadataJson = JsonSerializer.Serialize(new
            {
                MaintenanceId = record.Id,
                VehicleId = vehicle.Id,
                vehicle.RegistrationNumber,
                MaintenanceType = record.MaintenanceType.ToString(),
                Cost = record.Cost,
                ExpenseId = record.ExpenseId,
                GlAccount = record.ExpenseId.HasValue ? "5020" : null,
                ShiftImpactModeBefore = ShiftImpactMode.NoShiftImpact.ToString(),
                ShiftImpactModeAfter = record.ShiftImpactMode.ToString(),
                ImpactStartDate = record.ImpactStartDate?.ToString("yyyy-MM-dd"),
                ImpactEndDate = record.ImpactEndDate?.ToString("yyyy-MM-dd"),
                AdjustedExpectedAmount = record.AdjustedExpectedAmount,
                LinkedDowntimeId = record.LinkedDowntimeId,
                Status = record.Status.ToString()
            });

            await _auditService.LogAsync(
                action: "MaintenanceLogged",
                entity: "MaintenanceRecord",
                entityId: record.Id.ToString(),
                oldValue: null,
                newValue: $"KES {record.Cost:N2} ({record.MaintenanceType}) | Impact={record.ShiftImpactMode}",
                description: $"Logged {record.MaintenanceType} for {vehicle.RegistrationNumber} at {dto.Mileage:N0} km. Cost: KES {record.Cost:N2} (GL 5020 Exp#{record.ExpenseId?.ToString() ?? "None"}). Shift impact: {record.ShiftImpactMode}.",
                performedBy: "Owner",
                metadataJson: metadataJson);

            return MapToDto(record, vehicle.RegistrationNumber);
        }
        catch
        {
            if (transaction != null)
                await transaction.RollbackAsync();
            throw;
        }
    }

    public async Task<MaintenanceRecordDto> UpdateMaintenanceAsync(UpdateMaintenanceDto dto)
    {
        var record = await _dbContext.MaintenanceRecords
            .Include(m => m.Vehicle)
            .Include(m => m.Expense)
            .FirstOrDefaultAsync(m => m.Id == dto.Id)
            ?? throw new InvalidOperationException($"Maintenance Record ID {dto.Id} was not found.");

        var (impactStart, impactEnd, adjustedExpected) = ValidateAndResolveImpactWindow(
            dto.ShiftImpactMode,
            dto.ServiceDate,
            dto.ImpactStartDate,
            dto.ImpactEndDate,
            dto.AdjustedExpectedAmount);

        var affectedDates = BuildAffectedDates(dto.ServiceDate, impactStart, impactEnd, record.ImpactStartDate, record.ImpactEndDate);
        affectedDates.Add(record.ServiceDate.Date);
        await EnsureDatesNotInClosedPeriodAsync(affectedDates);

        bool isRelational = _dbContext.Database.IsRelational();
        bool manageTx = isRelational && _dbContext.Database.CurrentTransaction == null;
        using var transaction = manageTx ? await _dbContext.Database.BeginTransactionAsync() : null;

        try
        {
            var prevStatus = record.Status;
            var prevMode = record.ShiftImpactMode;
            var prevCost = record.Cost;
            var prevStart = record.ImpactStartDate;
            var prevEnd = record.ImpactEndDate;
            int? prevExpenseId = record.ExpenseId;

            // 1. Mileage check: advance if higher, never decrease
            if (dto.Mileage > record.Vehicle.CurrentMileage)
            {
                int oldMileage = record.Vehicle.CurrentMileage;
                record.Vehicle.CurrentMileage = dto.Mileage;
                record.Vehicle.CurrentOdometerKm = Math.Max(record.Vehicle.CurrentOdometerKm, dto.Mileage);
                record.Vehicle.UpdatedAt = DateTime.UtcNow;

                await _auditService.LogAsync(
                    action: "MileageUpdated",
                    entity: "Vehicle",
                    entityId: record.Vehicle.Id.ToString(),
                    oldValue: oldMileage.ToString(),
                    newValue: dto.Mileage.ToString(),
                    description: $"Vehicle odometer advanced from {oldMileage:N0} km to {dto.Mileage:N0} km via Maintenance Record #{record.Id} update"
                );
            }

            // 2. Update editable fields
            record.ServiceDate = dto.ServiceDate.Date;
            record.MaintenanceType = dto.MaintenanceType;
            record.Description = dto.Description.Trim();
            record.Mileage = dto.Mileage;
            record.Cost = dto.Cost;
            record.Garage = dto.Garage?.Trim();
            record.NextServiceDate = dto.NextServiceDate?.Date;
            record.NextServiceMileage = dto.NextServiceMileage;
            record.InvoiceNumber = dto.InvoiceNumber?.Trim();
            record.TechnicianNotes = dto.TechnicianNotes?.Trim();
            record.Notes = dto.Notes?.Trim();
            record.ShiftImpactMode = dto.ShiftImpactMode;
            record.ImpactStartDate = impactStart;
            record.ImpactEndDate = impactEnd;
            record.AdjustedExpectedAmount = adjustedExpected;
            record.UpdatedAt = DateTime.UtcNow;

            // Enforce valid state machine transitions (protect terminal Completed/Cancelled states)
            if (dto.Status != prevStatus &&
                (prevStatus == MaintenanceStatus.Completed || prevStatus == MaintenanceStatus.Cancelled))
            {
                throw new InvalidOperationException($"Cannot transition maintenance record #{record.Id} from terminal status '{prevStatus}' to '{dto.Status}'.");
            }

            if (dto.Status == MaintenanceStatus.Completed && record.CompletedDate == null)
            {
                record.CompletedDate = BusinessTime.GetCurrentBusinessDateEat();
            }
            record.Status = dto.Status;

            // 3. Linked Expense Synchronization via ExpenseService (preserves GL immutability)
            string expenseSyncState = "Unchanged";
            if (dto.Status == MaintenanceStatus.Cancelled)
            {
                if (record.ExpenseId.HasValue && record.Expense != null && record.Expense.Status == ExpenseStatus.Active)
                {
                    var voidRes = await _expenseService.VoidExpenseAsync(new VoidExpenseDto(
                        record.Expense.Id,
                        "Maintenance cancelled",
                        "Owner",
                        ExpenseReversalMode.ErroneousRecordCorrection));
                    if (!voidRes.IsSuccess)
                        throw new InvalidOperationException(voidRes.ErrorMessage ?? "Failed to void cancelled maintenance expense.");
                    expenseSyncState = "Voided";
                }
            }
            else if (dto.AlsoRecordExpense && dto.Cost > 0m)
            {
                if (record.ExpenseId.HasValue && record.Expense != null && record.Expense.Status == ExpenseStatus.Active)
                {
                    if (record.Expense.Amount != dto.Cost || record.Expense.ExpenseDate.Date != dto.ServiceDate.Date)
                    {
                        var voidRes = await _expenseService.VoidExpenseAsync(new VoidExpenseDto(
                            record.Expense.Id,
                            $"Maintenance updated (KES {record.Expense.Amount:N2} -> KES {dto.Cost:N2})",
                            "Owner",
                            ExpenseReversalMode.ErroneousRecordCorrection));
                        if (!voidRes.IsSuccess)
                            throw new InvalidOperationException(voidRes.ErrorMessage ?? "Failed to reverse prior maintenance expense.");

                        var expRes = await _expenseService.RecordExpenseAsync(new CreateExpenseDto(
                            Scope: ExpenseScope.Vehicle,
                            VehicleId: record.VehicleId,
                            Category: ExpenseCategory.Maintenance,
                            Amount: dto.Cost,
                            ExpenseDate: dto.ServiceDate.Date,
                            Description: $"Maintenance ({dto.MaintenanceType}): {dto.Description.Trim()}",
                            PaymentMethod: "Bank Transfer",
                            Supplier: dto.Garage?.Trim(),
                            Reference: dto.InvoiceNumber?.Trim(),
                            ReceiptPath: null,
                            Notes: dto.Notes?.Trim(),
                            OdometerReading: dto.Mileage));
                        if (!expRes.IsSuccess)
                            throw new InvalidOperationException(expRes.ErrorMessage ?? "Failed to record updated maintenance expense.");

                        record.ExpenseId = expRes.Value!.Id;
                        expenseSyncState = "VoidedAndReposted";
                    }
                    else
                    {
                        record.Expense.Description = $"Maintenance ({dto.MaintenanceType}): {dto.Description.Trim()}";
                        record.Expense.Supplier = dto.Garage?.Trim();
                        record.Expense.Reference = dto.InvoiceNumber?.Trim();
                        record.Expense.OdometerReading = dto.Mileage;
                        record.Expense.UpdatedAt = DateTime.UtcNow;
                    }
                }
                else
                {
                    var expRes = await _expenseService.RecordExpenseAsync(new CreateExpenseDto(
                        Scope: ExpenseScope.Vehicle,
                        VehicleId: record.VehicleId,
                        Category: ExpenseCategory.Maintenance,
                        Amount: dto.Cost,
                        ExpenseDate: dto.ServiceDate.Date,
                        Description: $"Maintenance ({dto.MaintenanceType}): {dto.Description.Trim()}",
                        PaymentMethod: "Bank Transfer",
                        Supplier: dto.Garage?.Trim(),
                        Reference: dto.InvoiceNumber?.Trim(),
                        ReceiptPath: null,
                        Notes: dto.Notes?.Trim(),
                        OdometerReading: dto.Mileage));
                    if (!expRes.IsSuccess)
                        throw new InvalidOperationException(expRes.ErrorMessage ?? "Failed to record linked maintenance expense.");

                    record.ExpenseId = expRes.Value!.Id;
                    expenseSyncState = "Created";
                }
            }
            else if (record.ExpenseId.HasValue && record.Expense != null && record.Expense.Status == ExpenseStatus.Active)
            {
                var voidRes = await _expenseService.VoidExpenseAsync(new VoidExpenseDto(
                    record.Expense.Id,
                    "Maintenance expense synchronization disabled",
                    "Owner",
                    ExpenseReversalMode.ErroneousRecordCorrection));
                if (!voidRes.IsSuccess)
                    throw new InvalidOperationException(voidRes.ErrorMessage ?? "Failed to void linked maintenance expense.");
                expenseSyncState = "Voided";
            }

            // 4. Unified Shift Impact & Downtime Sync
            await SyncMaintenanceShiftImpactAsync(record, record.Vehicle, prevStart, prevEnd, "Owner", "Maintenance updated");

            await _dbContext.SaveChangesAsync();
            if (transaction != null)
                await transaction.CommitAsync();

            string metadataJson = JsonSerializer.Serialize(new
            {
                MaintenanceId = record.Id,
                VehicleId = record.VehicleId,
                record.Vehicle.RegistrationNumber,
                MaintenanceType = record.MaintenanceType.ToString(),
                CostBefore = prevCost,
                CostAfter = record.Cost,
                ExpenseIdBefore = prevExpenseId,
                ExpenseIdAfter = record.ExpenseId,
                ExpenseSync = expenseSyncState,
                StatusBefore = prevStatus.ToString(),
                StatusAfter = record.Status.ToString(),
                ShiftImpactModeBefore = prevMode.ToString(),
                ShiftImpactModeAfter = record.ShiftImpactMode.ToString(),
                ImpactStartDate = record.ImpactStartDate?.ToString("yyyy-MM-dd"),
                ImpactEndDate = record.ImpactEndDate?.ToString("yyyy-MM-dd"),
                AdjustedExpectedAmount = record.AdjustedExpectedAmount
            });

            await _auditService.LogAsync(
                action: "MaintenanceUpdated",
                entity: "MaintenanceRecord",
                entityId: record.Id.ToString(),
                oldValue: $"KES {prevCost:N2} | {prevMode} | {prevStatus}",
                newValue: $"KES {record.Cost:N2} | {record.ShiftImpactMode} | {record.Status}",
                description: $"Updated Maintenance #{record.Id} ({record.Vehicle.RegistrationNumber}, {record.MaintenanceType}): KES {prevCost:N2} -> KES {record.Cost:N2}, Impact {prevMode} -> {record.ShiftImpactMode}, Expense={expenseSyncState}.",
                performedBy: "Owner",
                metadataJson: metadataJson);

            return MapToDto(record, record.Vehicle.RegistrationNumber);
        }
        catch
        {
            if (transaction != null)
                await transaction.RollbackAsync();
            throw;
        }
    }

    public async Task<bool> TransitionStatusAsync(int maintenanceId, MaintenanceStatus newStatus, string? reason = null)
    {
        var record = await _dbContext.MaintenanceRecords
            .Include(m => m.Vehicle)
            .Include(m => m.Expense)
            .FirstOrDefaultAsync(m => m.Id == maintenanceId);

        if (record == null) return false;

        bool isValidTransition = (record.Status, newStatus) switch
        {
            (MaintenanceStatus.Scheduled, MaintenanceStatus.InProgress) => true,
            (MaintenanceStatus.Scheduled, MaintenanceStatus.Cancelled) => true,
            (MaintenanceStatus.Scheduled, MaintenanceStatus.Completed) => true,
            (MaintenanceStatus.InProgress, MaintenanceStatus.Completed) => true,
            (MaintenanceStatus.InProgress, MaintenanceStatus.Cancelled) => true,
            _ => false
        };

        if (!isValidTransition)
        {
            throw new InvalidOperationException($"Invalid status transition from {record.Status} to {newStatus}.");
        }

        await EnsureDatesNotInClosedPeriodAsync(BuildAffectedDates(
            record.ServiceDate,
            record.ImpactStartDate,
            record.ImpactEndDate,
            null,
            null));

        bool isRelational = _dbContext.Database.IsRelational();
        bool manageTx = isRelational && _dbContext.Database.CurrentTransaction == null;
        using var transaction = manageTx ? await _dbContext.Database.BeginTransactionAsync() : null;

        try
        {
            var oldStatus = record.Status;
            record.Status = newStatus;
            record.UpdatedAt = DateTime.UtcNow;

            if (newStatus == MaintenanceStatus.Completed && record.CompletedDate == null)
            {
                record.CompletedDate = DateTime.UtcNow.Date;
            }

            if (newStatus == MaintenanceStatus.Cancelled && record.ExpenseId.HasValue && record.Expense != null && record.Expense.Status == ExpenseStatus.Active)
            {
                var voidRes = await _expenseService.VoidExpenseAsync(new VoidExpenseDto(
                    record.Expense.Id,
                    reason ?? "Maintenance cancelled",
                    "Owner",
                    ExpenseReversalMode.ErroneousRecordCorrection));
                if (!voidRes.IsSuccess)
                    throw new InvalidOperationException(voidRes.ErrorMessage ?? "Failed to void cancelled maintenance expense.");
            }

            await SyncMaintenanceShiftImpactAsync(
                record,
                record.Vehicle,
                prevStart: record.ImpactStartDate,
                prevEnd: record.ImpactEndDate,
                actor: "Owner",
                reason: reason);

            await _dbContext.SaveChangesAsync();
            if (transaction != null)
                await transaction.CommitAsync();

            string metaJson = JsonSerializer.Serialize(new
            {
                MaintenanceId = record.Id,
                VehicleId = record.VehicleId,
                record.Vehicle.RegistrationNumber,
                StatusBefore = oldStatus.ToString(),
                StatusAfter = newStatus.ToString(),
                ShiftImpactMode = record.ShiftImpactMode.ToString(),
                Cost = record.Cost,
                ExpenseVoided = newStatus == MaintenanceStatus.Cancelled && record.ExpenseId.HasValue,
                Reason = reason
            });

            await _auditService.LogAsync(
                action: "MaintenanceStatusTransition",
                entity: "MaintenanceRecord",
                entityId: record.Id.ToString(),
                oldValue: oldStatus.ToString(),
                newValue: newStatus.ToString(),
                description: $"Maintenance #{record.Id} ({record.Vehicle.RegistrationNumber}) status transitioned {oldStatus} -> {newStatus}. {reason}".Trim(),
                performedBy: "Owner",
                metadataJson: metaJson);

            return true;
        }
        catch
        {
            if (transaction != null)
                await transaction.RollbackAsync();
            throw;
        }
    }

    public async Task<bool> CancelMaintenanceAsync(int maintenanceId, string reason)
    {
        return await TransitionStatusAsync(maintenanceId, MaintenanceStatus.Cancelled, reason);
    }

    public async Task<IReadOnlyList<UnifiedServiceDowntimeDto>> GetUnifiedFeedAsync(
        int? vehicleId = null,
        string? category = null,
        string? status = null,
        string? search = null)
    {
        var maintQuery = _dbContext.MaintenanceRecords
            .AsNoTracking()
            .Include(m => m.Vehicle)
            .AsQueryable();

        var dtQuery = _dbContext.VehicleDowntimes
            .AsNoTracking()
            .Include(d => d.Vehicle)
            .Where(d => d.MaintenanceRecordId == null);

        if (vehicleId.HasValue)
        {
            maintQuery = maintQuery.Where(m => m.VehicleId == vehicleId.Value);
            dtQuery = dtQuery.Where(d => d.VehicleId == vehicleId.Value);
        }

        var maintList = await maintQuery.ToListAsync();
        var dtList = await dtQuery.ToListAsync();

        var partialDowntimes = dtList.Where(d => d.IsPartialDay).ToList();
        var partialTargetMap = new Dictionary<(int VehicleId, DateTime Date), decimal>();
        if (partialDowntimes.Count > 0)
        {
            var vehIds = partialDowntimes.Select(d => d.VehicleId).Distinct().ToList();
            var dates = partialDowntimes.Select(d => d.StartDate.Date).Distinct().ToList();
            var rems = await _dbContext.DailyRemittances
                .AsNoTracking()
                .Where(r => vehIds.Contains(r.VehicleId) && dates.Contains(r.RemittanceDate))
                .Select(r => new { r.VehicleId, r.RemittanceDate, r.ExpectedAmount })
                .ToListAsync();
            foreach (var r in rems)
            {
                partialTargetMap[(r.VehicleId, r.RemittanceDate.Date)] = r.ExpectedAmount;
            }
        }

        var unified = new List<UnifiedServiceDowntimeDto>(maintList.Count + dtList.Count);
        foreach (var m in maintList)
        {
            unified.Add(MapMaintenanceToUnified(m));
        }

        foreach (var d in dtList)
        {
            decimal? adjAmt = null;
            if (d.IsPartialDay)
            {
                if (partialTargetMap.TryGetValue((d.VehicleId, d.StartDate.Date), out var remExp))
                {
                    adjAmt = remExp;
                }
                else if (d.Vehicle != null)
                {
                    decimal std = Math.Max(0m, d.Vehicle.ExpectedDailyRemittance);
                    adjAmt = decimal.Round(std * Math.Max(0m, 1m - (d.ReductionPercentage / 100m)), 2);
                }
            }
            unified.Add(MapDowntimeToUnified(d, adjAmt));
        }

        IEnumerable<UnifiedServiceDowntimeDto> filtered = unified;

        if (!string.IsNullOrWhiteSpace(category))
        {
            string catNorm = category.Trim().ToLowerInvariant();
            filtered = catNorm switch
            {
                "all" => filtered,
                "maintenance" or "maint" or "repairs" => filtered.Where(x => x.RecordType == "Maintenance"),
                "downtime" or "off-road" or "offroad" => filtered.Where(x => x.RecordType == "Downtime" || x.LinkedDowntimeId.HasValue),
                "active-groundings" or "activegroundings" or "grounded" => filtered.Where(x => x.IsActiveGrounding),
                _ => filtered.Where(x =>
                    x.CategoryLabel.Contains(category.Trim(), StringComparison.OrdinalIgnoreCase) ||
                    x.RawCategory.Contains(category.Trim(), StringComparison.OrdinalIgnoreCase))
            };
        }

        if (!string.IsNullOrWhiteSpace(status))
        {
            string stNorm = status.Trim();
            filtered = filtered.Where(x => x.Status.Equals(stNorm, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            string s = search.Trim();
            filtered = filtered.Where(x =>
                x.VehicleRegistration.Contains(s, StringComparison.OrdinalIgnoreCase) ||
                x.CategoryLabel.Contains(s, StringComparison.OrdinalIgnoreCase) ||
                x.Description.Contains(s, StringComparison.OrdinalIgnoreCase) ||
                (x.Garage != null && x.Garage.Contains(s, StringComparison.OrdinalIgnoreCase)) ||
                x.ShiftImpactSummary.Contains(s, StringComparison.OrdinalIgnoreCase) ||
                x.Status.Contains(s, StringComparison.OrdinalIgnoreCase));
        }

        return [.. filtered
            .OrderByDescending(x => x.Date)
            .ThenByDescending(x => x.Id)];
    }

    public async Task<UnifiedServiceDowntimeDto?> GetUnifiedDowntimeByIdAsync(int downtimeId)
    {
        var dt = await _dbContext.VehicleDowntimes
            .AsNoTracking()
            .Include(d => d.Vehicle)
            .FirstOrDefaultAsync(d => d.Id == downtimeId);

        if (dt == null) return null;

        if (dt.MaintenanceRecordId.HasValue)
        {
            var maint = await _dbContext.MaintenanceRecords
                .AsNoTracking()
                .Include(m => m.Vehicle)
                .FirstOrDefaultAsync(m => m.Id == dt.MaintenanceRecordId.Value);
            if (maint != null) return MapMaintenanceToUnified(maint);
        }

        decimal? adjAmt = null;
        if (dt.IsPartialDay)
        {
            var rem = await _dbContext.DailyRemittances
                .AsNoTracking()
                .FirstOrDefaultAsync(r => r.VehicleId == dt.VehicleId && r.RemittanceDate == dt.StartDate.Date);
            adjAmt = rem?.ExpectedAmount
                ?? decimal.Round(Math.Max(0m, dt.Vehicle.ExpectedDailyRemittance) * Math.Max(0m, 1m - (dt.ReductionPercentage / 100m)), 2);
        }

        return MapDowntimeToUnified(dt, adjAmt);
    }

    public async Task<UnifiedServiceDowntimeDto> CreateDowntimeAsync(CreateDowntimeDto dto)
    {
        var vehicle = await _dbContext.Vehicles.FindAsync(dto.VehicleId)
            ?? throw new InvalidOperationException($"Vehicle ID {dto.VehicleId} was not found.");

        string downtimeType = string.IsNullOrWhiteSpace(dto.DowntimeType) ? "Breakdown" : dto.DowntimeType.Trim();
        string reason = string.IsNullOrWhiteSpace(dto.Reason) ? downtimeType : dto.Reason.Trim();

        if (dto.ShiftImpactMode == ShiftImpactMode.NoShiftImpact)
            throw new InvalidOperationException("Vehicle downtime requires FullShiftExempt or PartialShiftReducedTarget impact mode.");

        var (impactStart, impactEnd, adjustedExpected) = ValidateAndResolveImpactWindow(
            dto.ShiftImpactMode,
            dto.StartDate,
            dto.StartDate,
            dto.EndDate,
            dto.AdjustedExpectedAmount);

        var startDt = impactStart!.Value;
        var endDt = impactEnd!.Value;

        if (dto.AlsoLogMaintenanceCost)
        {
            var createdMaint = await CreateMaintenanceAsync(new CreateMaintenanceDto(
                VehicleId: dto.VehicleId,
                ServiceDate: startDt,
                MaintenanceType: dto.MaintenanceType ?? MaintenanceType.Other,
                Description: $"[{downtimeType}] {reason}",
                Mileage: dto.Mileage ?? vehicle.CurrentMileage,
                Cost: dto.Cost ?? 0m,
                Garage: string.IsNullOrWhiteSpace(dto.Garage) ? downtimeType : dto.Garage.Trim(),
                InvoiceNumber: dto.InvoiceNumber,
                Notes: dto.Notes,
                InitialStatus: MaintenanceStatus.InProgress,
                AlsoRecordExpense: dto.AlsoRecordExpense,
                ShiftImpactMode: dto.ShiftImpactMode,
                ImpactStartDate: startDt,
                ImpactEndDate: endDt,
                AdjustedExpectedAmount: adjustedExpected));

            if (createdMaint.LinkedDowntimeId.HasValue)
            {
                var linkedDt = await _dbContext.VehicleDowntimes.FindAsync(createdMaint.LinkedDowntimeId.Value);
                if (linkedDt != null)
                {
                    linkedDt.DowntimeType = downtimeType;
                    await _dbContext.SaveChangesAsync();
                }
            }

            var todayEat = BusinessTime.GetCurrentBusinessDateEat();
            if (dto.ShiftImpactMode == ShiftImpactMode.FullShiftExempt &&
                ResolveDowntimeVehicleStatus(downtimeType) == VehicleStatus.Suspended)
            {
                var trackedVeh = await _dbContext.Vehicles.FindAsync(dto.VehicleId);
                if (trackedVeh != null && startDt <= todayEat && endDt >= todayEat)
                {
                    trackedVeh.Status = VehicleStatus.Suspended;
                    trackedVeh.UpdatedAt = DateTime.UtcNow;
                    await _dbContext.SaveChangesAsync();
                }
            }

            var savedMaint = await _dbContext.MaintenanceRecords
                .AsNoTracking()
                .Include(m => m.Vehicle)
                .FirstAsync(m => m.Id == createdMaint.Id);
            return MapMaintenanceToUnified(savedMaint);
        }

        await EnsureDatesNotInClosedPeriodAsync(BuildAffectedDates(startDt, startDt, endDt, null, null));

        bool isRelational = _dbContext.Database.IsRelational();
        bool manageTx = isRelational && _dbContext.Database.CurrentTransaction == null;
        using var transaction = manageTx ? await _dbContext.Database.BeginTransactionAsync() : null;

        try
        {
            bool isPartial = dto.ShiftImpactMode == ShiftImpactMode.PartialShiftReducedTarget;
            decimal baseStd = string.Equals(vehicle.VehicleType, "Personal / Non-Revenue", StringComparison.OrdinalIgnoreCase)
                ? 0m
                : Math.Max(0m, vehicle.ExpectedDailyRemittance);
            decimal reductionPct = isPartial
                ? (baseStd > 0m ? Math.Clamp(Math.Round((1m - (Math.Max(0m, adjustedExpected ?? 0m) / baseStd)) * 100m, 2), 0m, 100m) : 50m)
                : 100m;

            var dtEntity = new VehicleDowntime
            {
                VehicleId = vehicle.Id,
                StartDate = startDt,
                EndDate = endDt,
                DowntimeType = downtimeType,
                Reason = reason,
                ExemptRemittance = !isPartial,
                IsPartialDay = isPartial,
                ReductionPercentage = reductionPct,
                MaintenanceRecordId = null,
                Status = "Active",
                Notes = dto.Notes?.Trim()
            };

            _dbContext.VehicleDowntimes.Add(dtEntity);
            await _dbContext.SaveChangesAsync();

            await SyncStandaloneDowntimeShiftImpactAsync(
                dtEntity,
                vehicle,
                dto.ShiftImpactMode,
                adjustedExpected,
                prevStart: null,
                prevEnd: null,
                actor: "Owner");

            await _dbContext.SaveChangesAsync();

            if (transaction != null)
                await transaction.CommitAsync();

            await _auditService.LogAsync(
                action: "VehicleDowntimeLogged",
                entity: "VehicleDowntime",
                entityId: dtEntity.Id.ToString(),
                oldValue: null,
                newValue: JsonSerializer.Serialize(new
                {
                    dtEntity.VehicleId,
                    Vehicle = vehicle.RegistrationNumber,
                    dtEntity.DowntimeType,
                    StartDate = startDt.ToString("yyyy-MM-dd"),
                    EndDate = endDt.ToString("yyyy-MM-dd"),
                    ShiftImpactMode = dto.ShiftImpactMode.ToString(),
                    AdjustedExpectedAmount = adjustedExpected,
                    dtEntity.Status
                }),
                description: $"Logged {dtEntity.DowntimeType} downtime (#{dtEntity.Id}) for {vehicle.RegistrationNumber} ({startDt:yyyy-MM-dd} to {endDt:yyyy-MM-dd}): {dtEntity.Reason}.");

            dtEntity.Vehicle = vehicle;
            return MapDowntimeToUnified(dtEntity, adjustedExpected);
        }
        catch
        {
            if (transaction != null)
                await transaction.RollbackAsync();
            throw;
        }
    }

    public async Task<UnifiedServiceDowntimeDto> UpdateDowntimeAsync(UpdateDowntimeDto dto)
    {
        var dtEntity = await _dbContext.VehicleDowntimes
            .Include(d => d.Vehicle)
            .FirstOrDefaultAsync(d => d.Id == dto.Id)
            ?? throw new InvalidOperationException($"Vehicle downtime ID {dto.Id} was not found.");

        if (dtEntity.MaintenanceRecordId.HasValue)
        {
            throw new InvalidOperationException($"Downtime #{dto.Id} is linked to Maintenance #{dtEntity.MaintenanceRecordId.Value}. Please edit it via the Maintenance record.");
        }

        if (dto.ShiftImpactMode == ShiftImpactMode.NoShiftImpact)
            throw new InvalidOperationException("Vehicle downtime requires FullShiftExempt or PartialShiftReducedTarget impact mode.");

        string downtimeType = string.IsNullOrWhiteSpace(dto.DowntimeType) ? dtEntity.DowntimeType : dto.DowntimeType.Trim();
        string reason = string.IsNullOrWhiteSpace(dto.Reason) ? dtEntity.Reason : dto.Reason.Trim();

        var (impactStart, impactEnd, adjustedExpected) = ValidateAndResolveImpactWindow(
            dto.ShiftImpactMode,
            dto.StartDate,
            dto.StartDate,
            dto.EndDate,
            dto.AdjustedExpectedAmount);

        var startDt = impactStart!.Value;
        var endDt = impactEnd!.Value;

        await EnsureDatesNotInClosedPeriodAsync(BuildAffectedDates(startDt, startDt, endDt, dtEntity.StartDate, dtEntity.EndDate));

        bool isRelational = _dbContext.Database.IsRelational();
        bool manageTx = isRelational && _dbContext.Database.CurrentTransaction == null;
        using var transaction = manageTx ? await _dbContext.Database.BeginTransactionAsync() : null;

        try
        {
            var prevStart = dtEntity.StartDate;
            var prevEnd = dtEntity.EndDate ?? dtEntity.StartDate;
            var prevStatus = dtEntity.Status;
            bool wasImpound = dtEntity.DowntimeType.Contains("Impound", StringComparison.OrdinalIgnoreCase);

            // If attaching repair cost / MaintenanceRecord now, convert cleanly in place without creating duplicates
            if (dto.AlsoLogMaintenanceCost)
            {
                await RestoreImpactRemittancesAsync($"Downtime #{dtEntity.Id}", dtEntity.Vehicle, prevStart, prevEnd);

                int mileage = dto.Mileage ?? dtEntity.Vehicle.CurrentMileage;
                if (mileage > dtEntity.Vehicle.CurrentMileage)
                {
                    dtEntity.Vehicle.CurrentMileage = mileage;
                    dtEntity.Vehicle.CurrentOdometerKm = Math.Max(dtEntity.Vehicle.CurrentOdometerKm, mileage);
                    dtEntity.Vehicle.UpdatedAt = DateTime.UtcNow;
                }

                MaintenanceStatus targetMaintStatus = string.Equals(dto.Status, "Resolved", StringComparison.OrdinalIgnoreCase)
                    ? MaintenanceStatus.Completed
                    : (string.Equals(dto.Status, "Cancelled", StringComparison.OrdinalIgnoreCase)
                        ? MaintenanceStatus.Cancelled
                        : MaintenanceStatus.InProgress);

                var maintRecord = new MaintenanceRecord
                {
                    VehicleId = dtEntity.VehicleId,
                    ServiceDate = startDt,
                    MaintenanceType = dto.MaintenanceType ?? MaintenanceType.Other,
                    Description = $"[{downtimeType}] {reason}",
                    Mileage = mileage,
                    Cost = dto.Cost ?? 0m,
                    Garage = string.IsNullOrWhiteSpace(dto.Garage) ? downtimeType : dto.Garage.Trim(),
                    InvoiceNumber = dto.InvoiceNumber?.Trim(),
                    Notes = dto.Notes?.Trim() ?? dtEntity.Notes,
                    Status = targetMaintStatus,
                    CompletedDate = targetMaintStatus == MaintenanceStatus.Completed ? DateTime.UtcNow.Date : null,
                    ShiftImpactMode = dto.ShiftImpactMode,
                    ImpactStartDate = startDt,
                    ImpactEndDate = endDt,
                    AdjustedExpectedAmount = adjustedExpected,
                    LinkedDowntimeId = dtEntity.Id,
                    BankReference = dto.BankReference?.Trim(),
                    NormalizedBankReference = BankStatementReconciliationService.NormalizeBankReference(dto.BankReference),
                    BankAccountId = dto.BankAccountId
                };

                _dbContext.MaintenanceRecords.Add(maintRecord);
                await _dbContext.SaveChangesAsync();

                dtEntity.MaintenanceRecordId = maintRecord.Id;
                dtEntity.DowntimeType = downtimeType;
                dtEntity.Reason = reason;
                dtEntity.StartDate = startDt;
                dtEntity.EndDate = endDt;
                dtEntity.UpdatedAt = DateTime.UtcNow;

                if (dto.AlsoRecordExpense && maintRecord.Cost > 0m && maintRecord.Status != MaintenanceStatus.Cancelled)
                {
                    var expResult = await _expenseService.RecordExpenseAsync(new CreateExpenseDto(
                        Scope: ExpenseScope.Vehicle,
                        VehicleId: maintRecord.VehicleId,
                        Category: ExpenseCategory.Maintenance,
                        Amount: maintRecord.Cost,
                        ExpenseDate: maintRecord.ServiceDate,
                        Description: $"{maintRecord.MaintenanceType}: {maintRecord.Description}",
                        PaymentMethod: "Cash",
                        Supplier: maintRecord.Garage,
                        Reference: maintRecord.InvoiceNumber ?? $"MAINT-{maintRecord.ServiceDate:yyyyMMdd}",
                        Notes: maintRecord.Notes,
                        OdometerReading: maintRecord.Mileage,
                        BankReference: maintRecord.BankReference,
                        BankAccountId: maintRecord.BankAccountId
                    ));

                    if (!expResult.IsSuccess || expResult.Value == null)
                        throw new InvalidOperationException($"Failed to post linked repair expense: {expResult.ErrorMessage}");

                    maintRecord.ExpenseId = expResult.Value.Id;
                }

                await SyncMaintenanceShiftImpactAsync(maintRecord, dtEntity.Vehicle, prevStart: null, prevEnd: null, actor: "Owner", reason: "Downtime upgraded with maintenance cost");
                dtEntity.DowntimeType = downtimeType;
                await _dbContext.SaveChangesAsync();

                if (transaction != null)
                    await transaction.CommitAsync();

                await _auditService.LogAsync(
                    action: "VehicleDowntimeLinkedToMaintenance",
                    entity: "VehicleDowntime",
                    entityId: dtEntity.Id.ToString(),
                    oldValue: $"Downtime #{dtEntity.Id}",
                    newValue: $"Maintenance #{maintRecord.Id} (KES {maintRecord.Cost:N2})",
                    description: $"Attached repair cost & GL 5020 maintenance #{maintRecord.Id} cleanly to downtime #{dtEntity.Id} for {dtEntity.Vehicle.RegistrationNumber}.");

                maintRecord.Vehicle = dtEntity.Vehicle;
                return MapMaintenanceToUnified(maintRecord);
            }

            string normalizedStatus = NormalizeDowntimeStatus(dto.Status);
            bool isPartial = dto.ShiftImpactMode == ShiftImpactMode.PartialShiftReducedTarget;
            decimal baseStd = string.Equals(dtEntity.Vehicle.VehicleType, "Personal / Non-Revenue", StringComparison.OrdinalIgnoreCase)
                ? 0m
                : Math.Max(0m, dtEntity.Vehicle.ExpectedDailyRemittance);

            dtEntity.DowntimeType = downtimeType;
            dtEntity.Reason = reason;
            dtEntity.StartDate = startDt;
            dtEntity.EndDate = endDt;
            dtEntity.ExemptRemittance = !isPartial;
            dtEntity.IsPartialDay = isPartial;
            dtEntity.ReductionPercentage = isPartial
                ? (baseStd > 0m ? Math.Clamp(Math.Round((1m - (Math.Max(0m, adjustedExpected ?? 0m) / baseStd)) * 100m, 2), 0m, 100m) : 50m)
                : 100m;
            dtEntity.Notes = dto.Notes?.Trim();
            dtEntity.Status = normalizedStatus;
            dtEntity.UpdatedAt = DateTime.UtcNow;

            if (normalizedStatus is "Resolved" or "Cancelled")
            {
                dtEntity.ResolvedAt ??= DateTime.UtcNow;
                dtEntity.ResolvedBy ??= "Owner";
                dtEntity.ResolutionNotes ??= normalizedStatus == "Cancelled" ? "Downtime cancelled" : "Downtime resolved";
            }
            else
            {
                dtEntity.ResolvedAt = null;
                dtEntity.ResolvedBy = null;
                dtEntity.ResolutionNotes = null;
            }

            await SyncStandaloneDowntimeShiftImpactAsync(
                dtEntity,
                dtEntity.Vehicle,
                dto.ShiftImpactMode,
                adjustedExpected,
                prevStart: prevStart,
                prevEnd: prevEnd,
                actor: "Owner",
                allowSuspendedRestore: wasImpound);

            await _dbContext.SaveChangesAsync();

            if (transaction != null)
                await transaction.CommitAsync();

            await _auditService.LogAsync(
                action: "VehicleDowntimeUpdated",
                entity: "VehicleDowntime",
                entityId: dtEntity.Id.ToString(),
                oldValue: $"{prevStatus} ({prevStart:yyyy-MM-dd}..{prevEnd:yyyy-MM-dd})",
                newValue: JsonSerializer.Serialize(new
                {
                    dtEntity.DowntimeType,
                    StartDate = startDt.ToString("yyyy-MM-dd"),
                    EndDate = endDt.ToString("yyyy-MM-dd"),
                    ShiftImpactMode = dto.ShiftImpactMode.ToString(),
                    AdjustedExpectedAmount = adjustedExpected,
                    dtEntity.Status
                }),
                description: $"Updated {dtEntity.DowntimeType} downtime #{dtEntity.Id} for {dtEntity.Vehicle.RegistrationNumber}.");

            return MapDowntimeToUnified(dtEntity, adjustedExpected);
        }
        catch
        {
            if (transaction != null)
                await transaction.RollbackAsync();
            throw;
        }
    }

    public async Task<bool> TransitionDowntimeStatusAsync(int downtimeId, string newStatus, string? reason = null)
    {
        var dtEntity = await _dbContext.VehicleDowntimes
            .Include(d => d.Vehicle)
            .FirstOrDefaultAsync(d => d.Id == downtimeId);
        if (dtEntity == null) return false;

        if (dtEntity.MaintenanceRecordId.HasValue)
        {
            var mappedMaintStatus = NormalizeDowntimeStatus(newStatus) switch
            {
                "Resolved" => MaintenanceStatus.Completed,
                "Cancelled" => MaintenanceStatus.Cancelled,
                _ => MaintenanceStatus.InProgress
            };
            return await TransitionStatusAsync(dtEntity.MaintenanceRecordId.Value, mappedMaintStatus, reason);
        }

        string targetStatus = NormalizeDowntimeStatus(newStatus);
        var prevStatus = dtEntity.Status;
        if (string.Equals(prevStatus, targetStatus, StringComparison.OrdinalIgnoreCase))
            return true;

        if ((string.Equals(prevStatus, "Resolved", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(prevStatus, "Cancelled", StringComparison.OrdinalIgnoreCase)) &&
            string.Equals(targetStatus, "Active", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Cannot reopen terminal downtime record #{dtEntity.Id} from '{prevStatus}' to '{targetStatus}'.");
        }

        var startDt = dtEntity.StartDate.Date;
        var endDt = (dtEntity.EndDate ?? dtEntity.StartDate).Date;
        await EnsureDatesNotInClosedPeriodAsync(BuildAffectedDates(startDt, startDt, endDt, null, null));

        bool isRelational = _dbContext.Database.IsRelational();
        bool manageTx = isRelational && _dbContext.Database.CurrentTransaction == null;
        using var transaction = manageTx ? await _dbContext.Database.BeginTransactionAsync() : null;

        try
        {
            bool wasImpound = dtEntity.DowntimeType.Contains("Impound", StringComparison.OrdinalIgnoreCase);
            dtEntity.Status = targetStatus;
            dtEntity.UpdatedAt = DateTime.UtcNow;

            if (targetStatus is "Resolved" or "Cancelled")
            {
                dtEntity.ResolvedAt = DateTime.UtcNow;
                dtEntity.ResolvedBy = "Owner";
                dtEntity.ResolutionNotes = string.IsNullOrWhiteSpace(reason)
                    ? (targetStatus == "Cancelled" ? "Downtime cancelled" : "Vehicle returned to active service")
                    : reason.Trim();
            }
            else
            {
                dtEntity.ResolvedAt = null;
                dtEntity.ResolvedBy = null;
                dtEntity.ResolutionNotes = null;
            }

            if (targetStatus == "Cancelled")
            {
                await RestoreImpactRemittancesAsync($"Downtime #{dtEntity.Id}", dtEntity.Vehicle, startDt, endDt);
                await RestoreVehicleStatusIfClearAsync(dtEntity.Vehicle, excludeMaintenanceId: null, excludeDowntimeId: dtEntity.Id, allowSuspendedRestore: wasImpound);
            }
            else if (targetStatus == "Resolved")
            {
                // Preserve historical exemption/partial targets while restoring vehicle to Active if clear
                await RestoreVehicleStatusIfClearAsync(dtEntity.Vehicle, excludeMaintenanceId: null, excludeDowntimeId: dtEntity.Id, allowSuspendedRestore: wasImpound);
            }
            else
            {
                var mode = dtEntity.IsPartialDay ? ShiftImpactMode.PartialShiftReducedTarget : ShiftImpactMode.FullShiftExempt;
                decimal? adjAmt = dtEntity.IsPartialDay
                    ? decimal.Round(Math.Max(0m, dtEntity.Vehicle.ExpectedDailyRemittance) * Math.Max(0m, 1m - (dtEntity.ReductionPercentage / 100m)), 2)
                    : 0m;
                await SyncStandaloneDowntimeShiftImpactAsync(dtEntity, dtEntity.Vehicle, mode, adjAmt, null, null, "Owner", reason);
            }

            await _dbContext.SaveChangesAsync();

            if (transaction != null)
                await transaction.CommitAsync();

            await _auditService.LogAsync(
                action: "VehicleDowntimeTransition",
                entity: "VehicleDowntime",
                entityId: dtEntity.Id.ToString(),
                oldValue: prevStatus,
                newValue: targetStatus,
                description: $"Downtime #{dtEntity.Id} ({dtEntity.Vehicle.RegistrationNumber}) transitioned from {prevStatus} to {targetStatus}. Reason: {dtEntity.ResolutionNotes ?? reason ?? "N/A"}");

            return true;
        }
        catch
        {
            if (transaction != null)
                await transaction.RollbackAsync();
            throw;
        }
    }

    public async Task<MaintenanceRecordDto?> GetMaintenanceByIdAsync(int id)
    {
        var record = await _dbContext.MaintenanceRecords
            .Include(m => m.Vehicle)
            .FirstOrDefaultAsync(m => m.Id == id);

        return record == null ? null : MapToDto(record, record.Vehicle.RegistrationNumber);
    }

    public async Task<IReadOnlyList<MaintenanceRecordDto>> GetMaintenanceRecordsAsync(MaintenanceFilterDto filter)
    {
        var query = _dbContext.MaintenanceRecords
            .Include(m => m.Vehicle)
            .AsQueryable();

        if (filter.VehicleId.HasValue)
            query = query.Where(m => m.VehicleId == filter.VehicleId.Value);

        if (filter.Status.HasValue)
            query = query.Where(m => m.Status == filter.Status.Value);

        if (filter.Type.HasValue)
            query = query.Where(m => m.MaintenanceType == filter.Type.Value);

        if (filter.StartDate.HasValue)
            query = query.Where(m => m.ServiceDate >= filter.StartDate.Value.Date);

        if (filter.EndDate.HasValue)
            query = query.Where(m => m.ServiceDate <= filter.EndDate.Value.Date);

        var list = await query
            .OrderByDescending(m => m.ServiceDate)
            .ThenByDescending(m => m.Id)
            .ToListAsync();

        return [.. list.Select(m => MapToDto(m, m.Vehicle.RegistrationNumber))];
    }

    public async Task<IReadOnlyList<MaintenanceAlertDto>> GetOverdueMaintenanceAlertsAsync()
    {
        var today = BusinessTime.GetCurrentBusinessDateEat();

        var records = await _dbContext.MaintenanceRecords
            .Include(m => m.Vehicle)
            .Where(m => m.Vehicle.Status != VehicleStatus.Sold && m.Vehicle.Status != VehicleStatus.Decommissioned)
            .Where(m => m.Status == MaintenanceStatus.Completed || m.Status == MaintenanceStatus.Scheduled || m.Status == MaintenanceStatus.InProgress)
            .Where(m => m.NextServiceDate != null || m.NextServiceMileage != null)
            .ToListAsync();

        var alerts = new List<MaintenanceAlertDto>();

        foreach (var m in records)
        {
            int currentMileage = m.Vehicle.CurrentMileage;
            int? daysRemaining = m.NextServiceDate.HasValue
                ? (int)(m.NextServiceDate.Value.Date - today).TotalDays
                : null;

            int? overdueMileage = m.NextServiceMileage.HasValue && currentMileage > m.NextServiceMileage.Value
                ? currentMileage - m.NextServiceMileage.Value
                : null;

            bool isOverdue = (daysRemaining.HasValue && daysRemaining.Value <= 0) ||
                             (m.NextServiceMileage.HasValue && currentMileage >= m.NextServiceMileage.Value);

            bool isApproaching = (daysRemaining.HasValue && daysRemaining.Value <= 7) ||
                                 (m.NextServiceMileage.HasValue && (m.NextServiceMileage.Value - currentMileage) <= 500);

            if (isOverdue || isApproaching)
            {
                alerts.Add(new MaintenanceAlertDto(
                    VehicleId: m.VehicleId,
                    RegistrationNumber: m.Vehicle.RegistrationNumber,
                    MaintenanceType: m.MaintenanceType,
                    NextServiceDate: m.NextServiceDate,
                    NextServiceMileage: m.NextServiceMileage,
                    CurrentMileage: currentMileage,
                    DaysRemaining: daysRemaining,
                    OverdueMileage: overdueMileage,
                    IsOverdue: isOverdue
                ));
            }
        }

        return [.. alerts
            .OrderByDescending(a => a.IsOverdue)
            .ThenBy(a => a.DaysRemaining ?? int.MaxValue)];
    }

    private async Task SyncMaintenanceShiftImpactAsync(
        MaintenanceRecord record,
        Vehicle vehicle,
        DateTime? prevStart,
        DateTime? prevEnd,
        string actor,
        string? reason = null)
    {
        var linkedDowntimes = await _dbContext.VehicleDowntimes
            .Where(d => d.MaintenanceRecordId == record.Id || (record.LinkedDowntimeId.HasValue && d.Id == record.LinkedDowntimeId.Value))
            .ToListAsync();

        if (record.Status == MaintenanceStatus.Cancelled || record.ShiftImpactMode == ShiftImpactMode.NoShiftImpact)
        {
            foreach (var dtRow in linkedDowntimes)
            {
                dtRow.Status = record.Status == MaintenanceStatus.Cancelled ? "Cancelled" : "Resolved";
                dtRow.ResolvedAt = DateTime.UtcNow;
                dtRow.ResolvedBy = actor;
                dtRow.ResolutionNotes = reason ?? (record.Status == MaintenanceStatus.Cancelled ? "Maintenance cancelled" : "Shift impact set to NoShiftImpact");
                dtRow.UpdatedAt = DateTime.UtcNow;
            }
            record.LinkedDowntimeId = null;

            bool wasImpound = linkedDowntimes.Any(d => d.DowntimeType.Contains("Impound", StringComparison.OrdinalIgnoreCase));
            await RestoreImpactRemittancesAsync($"Maintenance #{record.Id}", vehicle, prevStart ?? record.ImpactStartDate, prevEnd ?? record.ImpactEndDate);
            await RestoreVehicleStatusIfClearAsync(vehicle, excludeMaintenanceId: record.Id, allowSuspendedRestore: wasImpound);
            return;
        }

        if (record.Status == MaintenanceStatus.Completed && prevStart.HasValue && record.ImpactStartDate == prevStart && record.ImpactEndDate == prevEnd && linkedDowntimes.Count > 0)
        {
            bool wasImpound = linkedDowntimes.Any(d => d.DowntimeType.Contains("Impound", StringComparison.OrdinalIgnoreCase));
            // Completion resolves active downtime & restores vehicle to Active if clear, preserving historical shift exemptions/targets
            foreach (var dtRow in linkedDowntimes)
            {
                if (dtRow.Status == "Active")
                {
                    dtRow.Status = "Resolved";
                    dtRow.ResolvedAt = DateTime.UtcNow;
                    dtRow.ResolvedBy = actor;
                    dtRow.ResolutionNotes = reason ?? "Maintenance completed";
                    dtRow.UpdatedAt = DateTime.UtcNow;
                }
            }
            await RestoreVehicleStatusIfClearAsync(vehicle, excludeMaintenanceId: record.Id, allowSuspendedRestore: wasImpound);
            return;
        }

        var startDt = (record.ImpactStartDate ?? record.ServiceDate).Date;
        var endDt = (record.ImpactEndDate ?? startDt).Date;

        // If previously covered dates outside the new range, restore those orphaned dates cleanly
        if (prevStart.HasValue && prevEnd.HasValue && (prevStart.Value.Date != startDt || prevEnd.Value.Date != endDt))
        {
            var datesToRestore = new List<DateTime>();
            for (var d = prevStart.Value.Date; d <= prevEnd.Value.Date; d = d.AddDays(1))
            {
                if (d < startDt || d > endDt) datesToRestore.Add(d);
            }
            if (datesToRestore.Count > 0)
            {
                await RestoreImpactRemittancesForDatesAsync($"Maintenance #{record.Id}", vehicle, datesToRestore);
            }
        }

        // Upsert linked VehicleDowntime
        var primaryDowntime = linkedDowntimes.FirstOrDefault();
        bool isPartial = record.ShiftImpactMode == ShiftImpactMode.PartialShiftReducedTarget;
        decimal baseStd = string.Equals(vehicle.VehicleType, "Personal / Non-Revenue", StringComparison.OrdinalIgnoreCase)
            ? 0m
            : Math.Max(0m, vehicle.ExpectedDailyRemittance);
        decimal reductionPct = isPartial
            ? (baseStd > 0m ? Math.Clamp(Math.Round((1m - (Math.Max(0m, record.AdjustedExpectedAmount ?? 0m) / baseStd)) * 100m, 2), 0m, 100m) : 50m)
            : 100m;

        string targetDowntimeStatus = record.Status == MaintenanceStatus.Completed ? "Resolved" : "Active";
        if (primaryDowntime == null)
        {
            primaryDowntime = new VehicleDowntime
            {
                VehicleId = vehicle.Id,
                StartDate = startDt,
                EndDate = endDt,
                DowntimeType = $"Maintenance: {record.MaintenanceType}",
                Reason = record.Description,
                ExemptRemittance = !isPartial,
                IsPartialDay = isPartial,
                ReductionPercentage = reductionPct,
                MaintenanceRecordId = record.Id,
                Status = targetDowntimeStatus,
                ResolvedAt = targetDowntimeStatus == "Resolved" ? DateTime.UtcNow : null,
                ResolvedBy = targetDowntimeStatus == "Resolved" ? actor : null,
                Notes = record.Notes
            };
            _dbContext.VehicleDowntimes.Add(primaryDowntime);
            await _dbContext.SaveChangesAsync();
        }
        else
        {
            primaryDowntime.StartDate = startDt;
            primaryDowntime.EndDate = endDt;
            primaryDowntime.DowntimeType = $"Maintenance: {record.MaintenanceType}";
            primaryDowntime.Reason = record.Description;
            primaryDowntime.ExemptRemittance = !isPartial;
            primaryDowntime.IsPartialDay = isPartial;
            primaryDowntime.ReductionPercentage = reductionPct;
            primaryDowntime.Status = targetDowntimeStatus;
            primaryDowntime.ResolvedAt = targetDowntimeStatus == "Resolved" ? (primaryDowntime.ResolvedAt ?? DateTime.UtcNow) : null;
            primaryDowntime.ResolvedBy = targetDowntimeStatus == "Resolved" ? (primaryDowntime.ResolvedBy ?? actor) : null;
            primaryDowntime.UpdatedAt = DateTime.UtcNow;
        }
        record.LinkedDowntimeId = primaryDowntime.Id;

        // Vehicle Status sync: InProgress grounds immediately; Scheduled grounds only when active TODAY in EAT (never prematurely ground for future dates)
        var todayEat = BusinessTime.GetCurrentBusinessDateEat();
        bool isActiveToday = startDt <= todayEat && endDt >= todayEat;
        bool shouldGround = record.ShiftImpactMode == ShiftImpactMode.FullShiftExempt &&
            (record.Status == MaintenanceStatus.InProgress ||
             (record.Status == MaintenanceStatus.Scheduled && isActiveToday));
        if (shouldGround)
        {
            if (vehicle.Status == VehicleStatus.Active)
            {
                vehicle.Status = VehicleStatus.UnderMaintenance;
                vehicle.UpdatedAt = DateTime.UtcNow;
                await _dbContext.SaveChangesAsync();
            }
        }
        else
        {
            bool wasImpound = linkedDowntimes.Any(d => d.DowntimeType.Contains("Impound", StringComparison.OrdinalIgnoreCase));
            await RestoreVehicleStatusIfClearAsync(vehicle, excludeMaintenanceId: record.Id, allowSuspendedRestore: wasImpound);
        }

        // Remittance & Shift updates for each date in [startDt .. endDt]
        string markerKey = $"Maintenance #{record.Id}";
        string occMarker = $"{markerKey}: {record.MaintenanceType} - {record.Description}";
        await ApplyShiftAndRemittanceImpactWindowAsync(
            vehicle,
            startDt,
            endDt,
            record.ShiftImpactMode,
            record.AdjustedExpectedAmount,
            markerKey,
            occMarker,
            $"{record.MaintenanceType}: {record.Description}",
            $"{markerKey} ({record.MaintenanceType})",
            actor);
    }

    private async Task SyncStandaloneDowntimeShiftImpactAsync(
        VehicleDowntime dtEntity,
        Vehicle vehicle,
        ShiftImpactMode mode,
        decimal? adjustedExpectedAmount,
        DateTime? prevStart,
        DateTime? prevEnd,
        string actor,
        string? reason = null,
        bool allowSuspendedRestore = false)
    {
        var startDt = dtEntity.StartDate.Date;
        var endDt = (dtEntity.EndDate ?? startDt).Date;
        string markerKey = $"Downtime #{dtEntity.Id}";

        if (dtEntity.Status == "Cancelled")
        {
            await RestoreImpactRemittancesAsync(markerKey, vehicle, prevStart ?? startDt, prevEnd ?? endDt);
            await RestoreVehicleStatusIfClearAsync(vehicle, excludeMaintenanceId: null, excludeDowntimeId: dtEntity.Id, allowSuspendedRestore: allowSuspendedRestore);
            return;
        }

        if (dtEntity.Status == "Resolved")
        {
            await RestoreVehicleStatusIfClearAsync(vehicle, excludeMaintenanceId: null, excludeDowntimeId: dtEntity.Id, allowSuspendedRestore: allowSuspendedRestore);
            return;
        }

        if (prevStart.HasValue && prevEnd.HasValue && (prevStart.Value.Date != startDt || prevEnd.Value.Date != endDt))
        {
            var datesToRestore = new List<DateTime>();
            for (var d = prevStart.Value.Date; d <= prevEnd.Value.Date; d = d.AddDays(1))
            {
                if (d < startDt || d > endDt) datesToRestore.Add(d);
            }
            if (datesToRestore.Count > 0)
            {
                await RestoreImpactRemittancesForDatesAsync(markerKey, vehicle, datesToRestore);
            }
        }

        var today = DateTime.UtcNow.Date;
        if (mode == ShiftImpactMode.FullShiftExempt && startDt <= today && endDt >= today)
        {
            var targetVehicleStatus = ResolveDowntimeVehicleStatus(dtEntity.DowntimeType);
            if (vehicle.Status == VehicleStatus.Active || (allowSuspendedRestore && vehicle.Status == VehicleStatus.Suspended))
            {
                vehicle.Status = targetVehicleStatus;
                vehicle.UpdatedAt = DateTime.UtcNow;
                await _dbContext.SaveChangesAsync();
            }
        }
        else
        {
            await RestoreVehicleStatusIfClearAsync(vehicle, excludeMaintenanceId: null, excludeDowntimeId: dtEntity.Id, allowSuspendedRestore: allowSuspendedRestore);
        }

        string occMarker = $"{markerKey}: {dtEntity.DowntimeType} - {dtEntity.Reason}";
        await ApplyShiftAndRemittanceImpactWindowAsync(
            vehicle,
            startDt,
            endDt,
            mode,
            adjustedExpectedAmount,
            markerKey,
            occMarker,
            $"{dtEntity.DowntimeType}: {dtEntity.Reason}",
            $"{markerKey} ({dtEntity.DowntimeType})",
            actor);
    }

    private async Task ApplyShiftAndRemittanceImpactWindowAsync(
        Vehicle vehicle,
        DateTime startDt,
        DateTime endDt,
        ShiftImpactMode mode,
        decimal? adjustedExpectedAmount,
        string markerKey,
        string occMarker,
        string summaryReason,
        string prepayAuditContext,
        string actor)
    {
        decimal baseStd = string.Equals(vehicle.VehicleType, "Personal / Non-Revenue", StringComparison.OrdinalIgnoreCase)
            ? 0m
            : Math.Max(0m, vehicle.ExpectedDailyRemittance);

        var exemptedIds = new List<int>();
        for (var dt = startDt; dt <= endDt; dt = dt.AddDays(1))
        {
            await _remittanceService.GetOrCreateDailyRemittancesForDateAsync(dt, respectVehicleInceptionDate: true);

            var rem = await _dbContext.DailyRemittances
                .Include(r => r.Adjustments)
                .Include(r => r.DriverShifts)
                .FirstOrDefaultAsync(r => r.VehicleId == vehicle.Id && r.RemittanceDate == dt);
            if (rem == null) continue;

            if (rem.OriginalTarget <= 0m && baseStd > 0m)
                rem.OriginalTarget = baseStd;

            string prefix = $"{markerKey}:";
            var staleAdjs = rem.Adjustments
                .Where(a => a.Reason != null && a.Reason.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .ToList();
            foreach (var adj in staleAdjs)
            {
                rem.Adjustments.Remove(adj);
                _dbContext.DailyRemittanceAdjustments.Remove(adj);
            }

            if (mode == ShiftImpactMode.FullShiftExempt)
            {
                rem.ExpectedAmount = 0m;
                rem.Status = DailyRemittanceStatus.Exempted;
                rem.IsHolidayDecisionPending = false;
                rem.Notes = $"Exempted: {occMarker}";
                rem.UpdatedAt = DateTime.UtcNow;
                exemptedIds.Add(rem.Id);

                foreach (var sh in rem.DriverShifts)
                {
                    sh.ScheduleStatus = ScheduleStatus.VehicleOffRoad;
                    sh.IndicativeTarget = 0m;
                    sh.OccurrenceReason = occMarker;
                    sh.Notes = $"Vehicle Off-Road ({markerKey})";
                    sh.UpdatedAt = DateTime.UtcNow;
                }
            }
            else if (mode == ShiftImpactMode.PartialShiftReducedTarget)
            {
                decimal customTarget = Math.Max(0m, adjustedExpectedAmount ?? 0m);
                if (rem.Adjustments.Count > 0 && rem.OriginalTarget > 0m)
                {
                    decimal existingAdjSum = rem.Adjustments.Sum(a => a.AmountAdjustment);
                    decimal delta = customTarget - (rem.OriginalTarget + existingAdjSum);
                    if (delta != 0m)
                    {
                        var adj = new DailyRemittanceAdjustment
                        {
                            DailyRemittanceId = rem.Id,
                            AmountAdjustment = delta,
                            Reason = $"{markerKey}: Partial shift adjustment",
                            AdjustedBy = actor,
                            AdjustedAt = DateTime.UtcNow
                        };
                        rem.Adjustments.Add(adj);
                        _dbContext.DailyRemittanceAdjustments.Add(adj);
                    }
                }

                rem.ExpectedAmount = customTarget;
                rem.IsHolidayDecisionPending = false;
                if (customTarget == 0m)
                {
                    rem.Status = DailyRemittanceStatus.Exempted;
                    rem.Notes = $"Exempted (KES 0 Partial {markerKey}): {summaryReason}";
                    exemptedIds.Add(rem.Id);
                }
                else
                {
                    rem.Status = DailyRemittanceStatus.Pending;
                    rem.RecalculateStatus();
                    rem.Notes = $"Partial Shift ({markerKey}): Target adjusted to KES {customTarget:N0}";
                }
                rem.UpdatedAt = DateTime.UtcNow;

                var workingShifts = rem.DriverShifts.Where(s => !s.IsDayOff).ToList();
                if (workingShifts.Count > 0)
                {
                    decimal perShift = Math.Round(customTarget / workingShifts.Count, 2, MidpointRounding.AwayFromZero);
                    decimal assigned = 0m;
                    for (int i = 0; i < workingShifts.Count; i++)
                    {
                        var sh = workingShifts[i];
                        decimal portion = i == workingShifts.Count - 1 ? Math.Max(0m, customTarget - assigned) : perShift;
                        assigned += portion;
                        sh.ScheduleStatus = ScheduleStatus.PartialShift;
                        sh.ShiftType = ShiftType.HalfDay;
                        sh.IndicativeTarget = portion;
                        sh.OccurrenceReason = occMarker;
                        sh.Notes = $"Partial shift due to {markerKey}";
                        sh.UpdatedAt = DateTime.UtcNow;
                    }
                }
                foreach (var offSh in rem.DriverShifts.Where(s => s.IsDayOff))
                {
                    offSh.IndicativeTarget = 0m;
                    offSh.OccurrenceReason = occMarker;
                    offSh.UpdatedAt = DateTime.UtcNow;
                }
            }
        }

        await _dbContext.SaveChangesAsync();

        if (exemptedIds.Count > 0)
        {
            var prepSvc = new VehiclePrepaymentService(_dbContext, _auditService);
            foreach (var remId in exemptedIds)
            {
                await prepSvc.HandleRemittanceExemptionAsync(remId, prepayAuditContext, actor);
            }
        }
    }

    private Task RestoreImpactRemittancesAsync(string markerKey, Vehicle vehicle, DateTime? start, DateTime? end)
    {
        if (!start.HasValue || !end.HasValue) return Task.CompletedTask;
        var dates = new List<DateTime>();
        for (var d = start.Value.Date; d <= end.Value.Date; d = d.AddDays(1)) dates.Add(d);
        return RestoreImpactRemittancesForDatesAsync(markerKey, vehicle, dates);
    }

    private async Task RestoreImpactRemittancesForDatesAsync(string markerKey, Vehicle vehicle, List<DateTime> dates)
    {
        if (dates.Count == 0) return;
        string markerPrefix = $"{markerKey}:";
        bool isNonRev = string.Equals(vehicle.VehicleType, "Personal / Non-Revenue", StringComparison.OrdinalIgnoreCase);
        var today = DateTime.UtcNow.Date;

        var remittances = await _dbContext.DailyRemittances
            .Include(r => r.Adjustments)
            .Include(r => r.DriverShifts)
            .Where(r => r.VehicleId == vehicle.Id && dates.Contains(r.RemittanceDate))
            .ToListAsync();

        foreach (var rem in remittances)
        {
            var staleAdjs = rem.Adjustments
                .Where(a => a.Reason != null && a.Reason.StartsWith(markerPrefix, StringComparison.OrdinalIgnoreCase))
                .ToList();
            bool hasMaintAdj = staleAdjs.Count > 0;
            foreach (var adj in staleAdjs)
            {
                rem.Adjustments.Remove(adj);
                _dbContext.DailyRemittanceAdjustments.Remove(adj);
            }

            bool impactedByThisMarker = hasMaintAdj
                || (rem.Notes != null && rem.Notes.Contains(markerKey, StringComparison.OrdinalIgnoreCase))
                || rem.DriverShifts.Any(s => s.OccurrenceReason != null && s.OccurrenceReason.Contains(markerKey, StringComparison.OrdinalIgnoreCase));

            if (!impactedByThisMarker) continue;

            decimal baseStd = rem.OriginalTarget > 0m
                ? rem.OriginalTarget
                : (isNonRev ? 0m : Math.Max(0m, vehicle.ExpectedDailyRemittance));

            foreach (var sh in rem.DriverShifts)
            {
                if (sh.OccurrenceReason != null && sh.OccurrenceReason.Contains(markerKey, StringComparison.OrdinalIgnoreCase))
                {
                    sh.OccurrenceReason = null;
                    sh.ScheduleStatus = sh.IsDayOff ? ScheduleStatus.DayOff : ScheduleStatus.Scheduled;
                    sh.ShiftType = sh.IsDayOff ? ShiftType.DayOff : ShiftType.FullDay;
                    sh.Notes = $"Restored from cancelled/cleared {markerKey}";
                    sh.UpdatedAt = DateTime.UtcNow;
                }
            }

            bool allDayOff = rem.DriverShifts.Count > 0 && rem.DriverShifts.All(s => s.IsDayOff);
            decimal restoredTarget = allDayOff ? 0m : Math.Max(0m, baseStd + rem.Adjustments.Sum(a => a.AmountAdjustment));
            rem.OriginalTarget = baseStd;
            rem.ExpectedAmount = restoredTarget;
            if (restoredTarget == 0m)
            {
                rem.Status = DailyRemittanceStatus.Exempted;
            }
            else
            {
                rem.Status = rem.RemittanceDate.Date >= today ? DailyRemittanceStatus.Pending : DailyRemittanceStatus.Underpaid;
                rem.RecalculateStatus();
            }
            rem.Notes = $"Restored after {markerKey} exemption cleared";
            rem.UpdatedAt = DateTime.UtcNow;

            var activeShifts = rem.DriverShifts.Where(s => !s.IsDayOff && s.ScheduleStatus == ScheduleStatus.Scheduled).ToList();
            if (activeShifts.Count > 0)
            {
                decimal perShift = Math.Round(restoredTarget / activeShifts.Count, 2, MidpointRounding.AwayFromZero);
                decimal assigned = 0m;
                for (int i = 0; i < activeShifts.Count; i++)
                {
                    decimal portion = i == activeShifts.Count - 1 ? Math.Max(0m, restoredTarget - assigned) : perShift;
                    assigned += portion;
                    activeShifts[i].IndicativeTarget = portion;
                }
            }
        }
    }

    private async Task RestoreVehicleStatusIfClearAsync(
        Vehicle vehicle,
        int? excludeMaintenanceId = null,
        int? excludeDowntimeId = null,
        bool allowSuspendedRestore = false)
    {
        if (vehicle.Status != VehicleStatus.UnderMaintenance && !(allowSuspendedRestore && vehicle.Status == VehicleStatus.Suspended))
            return;

        var today = BusinessTime.GetCurrentBusinessDateEat();
        bool otherActiveMaint = await _dbContext.MaintenanceRecords
            .AsNoTracking()
            .AnyAsync(m => (!excludeMaintenanceId.HasValue || m.Id != excludeMaintenanceId.Value)
                        && m.VehicleId == vehicle.Id
                        && m.ShiftImpactMode == ShiftImpactMode.FullShiftExempt
                        && (m.Status == MaintenanceStatus.InProgress
                            || (m.Status == MaintenanceStatus.Scheduled
                                && (m.ImpactStartDate ?? m.ServiceDate).Date <= today
                                && (m.ImpactEndDate ?? m.ImpactStartDate ?? m.ServiceDate).Date >= today)));

        bool otherActiveDowntime = await _dbContext.VehicleDowntimes
            .AsNoTracking()
            .AnyAsync(d => d.VehicleId == vehicle.Id
                        && (!excludeDowntimeId.HasValue || d.Id != excludeDowntimeId.Value)
                        && d.Status == "Active"
                        && d.ExemptRemittance
                        && (!excludeMaintenanceId.HasValue || d.MaintenanceRecordId == null || d.MaintenanceRecordId != excludeMaintenanceId.Value)
                        && d.StartDate <= today
                        && (d.EndDate == null || d.EndDate >= today));

        if (!otherActiveMaint && !otherActiveDowntime)
        {
            vehicle.Status = VehicleStatus.Active;
            vehicle.UpdatedAt = DateTime.UtcNow;
        }
    }

    private static VehicleStatus ResolveDowntimeVehicleStatus(string? downtimeType)
    {
        if (!string.IsNullOrWhiteSpace(downtimeType) && downtimeType.Contains("Impound", StringComparison.OrdinalIgnoreCase))
            return VehicleStatus.Suspended;
        return VehicleStatus.UnderMaintenance;
    }

    private static string NormalizeDowntimeStatus(string? status)
    {
        if (string.IsNullOrWhiteSpace(status)) return "Active";
        return status.Trim().ToLowerInvariant() switch
        {
            "resolved" or "completed" => "Resolved",
            "cancelled" or "canceled" => "Cancelled",
            _ => "Active"
        };
    }

    private static string FormatShiftImpactSummary(ShiftImpactMode mode, decimal? adjustedExpectedAmount) => mode switch
    {
        ShiftImpactMode.FullShiftExempt => "Full Shift Exempt (KES 0)",
        ShiftImpactMode.PartialShiftReducedTarget => $"Partial Shift (KES {(adjustedExpectedAmount ?? 0m):N0})",
        _ => "No Shift Impact"
    };

    private static string FormatCategoryLabel(MaintenanceType type) => type switch
    {
        MaintenanceType.EngineService => "Engine Service",
        MaintenanceType.OilChange => "Oil Change",
        MaintenanceType.BrakeService => "Brake Service",
        MaintenanceType.BodyWork => "Body Work",
        _ => type.ToString()
    };

    private static UnifiedServiceDowntimeDto MapMaintenanceToUnified(MaintenanceRecord m)
    {
        bool isActiveGrounding = m.ShiftImpactMode != ShiftImpactMode.NoShiftImpact
            && (m.Status == MaintenanceStatus.Scheduled || m.Status == MaintenanceStatus.InProgress);

        return new UnifiedServiceDowntimeDto(
            Id: m.Id,
            RecordType: "Maintenance",
            LinkedMaintenanceId: m.Id,
            LinkedDowntimeId: m.LinkedDowntimeId,
            VehicleId: m.VehicleId,
            VehicleRegistration: m.Vehicle?.RegistrationNumber ?? "Vehicle",
            Date: m.ServiceDate,
            EndDate: m.ImpactEndDate,
            CategoryLabel: FormatCategoryLabel(m.MaintenanceType),
            RawCategory: m.MaintenanceType.ToString(),
            Description: m.Description,
            Garage: m.Garage,
            Mileage: m.Mileage,
            ShiftImpactMode: m.ShiftImpactMode,
            ShiftImpactSummary: FormatShiftImpactSummary(m.ShiftImpactMode, m.AdjustedExpectedAmount),
            AdjustedExpectedAmount: m.AdjustedExpectedAmount,
            CostAmount: m.Cost,
            ExpensePosted: m.ExpenseId.HasValue,
            ExpenseId: m.ExpenseId,
            Status: m.Status.ToString(),
            IsActiveGrounding: isActiveGrounding,
            Notes: m.Notes,
            InvoiceNumber: m.InvoiceNumber,
            NextServiceDate: m.NextServiceDate,
            NextServiceMileage: m.NextServiceMileage);
    }

    private static UnifiedServiceDowntimeDto MapDowntimeToUnified(VehicleDowntime d, decimal? adjustedExpectedAmount)
    {
        var mode = d.IsPartialDay ? ShiftImpactMode.PartialShiftReducedTarget : ShiftImpactMode.FullShiftExempt;
        bool isActiveGrounding = string.Equals(d.Status, "Active", StringComparison.OrdinalIgnoreCase);

        return new UnifiedServiceDowntimeDto(
            Id: d.Id,
            RecordType: "Downtime",
            LinkedMaintenanceId: d.MaintenanceRecordId,
            LinkedDowntimeId: d.Id,
            VehicleId: d.VehicleId,
            VehicleRegistration: d.Vehicle?.RegistrationNumber ?? "Vehicle",
            Date: d.StartDate,
            EndDate: d.EndDate,
            CategoryLabel: d.DowntimeType,
            RawCategory: d.DowntimeType,
            Description: d.Reason,
            Garage: null,
            Mileage: null,
            ShiftImpactMode: mode,
            ShiftImpactSummary: FormatShiftImpactSummary(mode, adjustedExpectedAmount),
            AdjustedExpectedAmount: adjustedExpectedAmount,
            CostAmount: null,
            ExpensePosted: false,
            ExpenseId: null,
            Status: d.Status,
            IsActiveGrounding: isActiveGrounding,
            Notes: d.Notes);
    }

    private static (DateTime? Start, DateTime? End, decimal? AdjustedAmount) ValidateAndResolveImpactWindow(
        ShiftImpactMode mode,
        DateTime serviceDate,
        DateTime? start,
        DateTime? end,
        decimal? adjustedAmount)
    {
        if (mode == ShiftImpactMode.NoShiftImpact)
            return (null, null, null);

        var resolvedStart = (start ?? serviceDate).Date;
        var resolvedEnd = (end ?? resolvedStart).Date;
        if (resolvedEnd < resolvedStart)
            throw new InvalidOperationException("Shift impact end date cannot be earlier than start date.");

        if (mode == ShiftImpactMode.PartialShiftReducedTarget)
        {
            if (!adjustedAmount.HasValue || adjustedAmount.Value < 0m)
                throw new InvalidOperationException("Adjusted daily expected amount (KES) is required for PartialShiftReducedTarget.");
            return (resolvedStart, resolvedEnd, decimal.Round(adjustedAmount.Value, 2));
        }

        return (resolvedStart, resolvedEnd, 0m);
    }

    private static List<DateTime> BuildAffectedDates(
        DateTime serviceDate,
        DateTime? impactStart,
        DateTime? impactEnd,
        DateTime? prevStart,
        DateTime? prevEnd)
    {
        var set = new HashSet<DateTime> { serviceDate.Date };
        void AddRange(DateTime? s, DateTime? e)
        {
            if (!s.HasValue) return;
            var end = (e ?? s).Value.Date;
            for (var d = s.Value.Date; d <= end; d = d.AddDays(1)) set.Add(d);
        }
        AddRange(impactStart, impactEnd);
        AddRange(prevStart, prevEnd);
        return [.. set];
    }

    private async Task EnsureDatesNotInClosedPeriodAsync(IReadOnlyCollection<DateTime> dates)
    {
        if (dates.Count == 0) return;
        var closedPeriods = await _dbContext.AccountingPeriods
            .AsNoTracking()
            .Where(p => p.Status == AccountingPeriodStatus.Closed)
            .Select(p => new { p.StartDate, p.EndDate })
            .ToListAsync();

        if (closedPeriods.Count == 0) return;

        foreach (var d in dates)
        {
            var dt = d.Date;
            var matched = closedPeriods.FirstOrDefault(p => dt >= p.StartDate.Date && dt <= p.EndDate.Date);
            if (matched != null)
            {
                throw new InvalidOperationException($"Cannot modify maintenance or shift targets for a closed accounting period ({dt:MMM yyyy}).");
            }
        }
    }

    private static MaintenanceRecordDto MapToDto(MaintenanceRecord m, string vehicleRegistration) =>
        new(
            Id: m.Id,
            VehicleId: m.VehicleId,
            VehicleRegistration: vehicleRegistration,
            ServiceDate: m.ServiceDate,
            MaintenanceType: m.MaintenanceType,
            Description: m.Description,
            Mileage: m.Mileage,
            Cost: m.Cost,
            Garage: m.Garage,
            NextServiceDate: m.NextServiceDate,
            NextServiceMileage: m.NextServiceMileage,
            Status: m.Status,
            CompletedDate: m.CompletedDate,
            InvoiceNumber: m.InvoiceNumber,
            TechnicianNotes: m.TechnicianNotes,
            Notes: m.Notes,
            ExpenseId: m.ExpenseId,
            CreatedAt: m.CreatedAt,
            ShiftImpactMode: m.ShiftImpactMode,
            ImpactStartDate: m.ImpactStartDate,
            ImpactEndDate: m.ImpactEndDate,
            AdjustedExpectedAmount: m.AdjustedExpectedAmount,
            LinkedDowntimeId: m.LinkedDowntimeId
        );
}
