using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Data;

namespace FleetLedger.Infrastructure.Services;

public class MaintenanceService(
    FleetLedgerDbContext dbContext,
    IAuditService auditService,
    IExpenseService? expenseService = null) : IMaintenanceService
{
    private readonly FleetLedgerDbContext _dbContext = dbContext;
    private readonly IAuditService _auditService = auditService;
    private readonly IExpenseService _expenseService = expenseService
        ?? new ExpenseService(dbContext, auditService, new JournalService(dbContext, auditService));

    public async Task<MaintenanceRecordDto> CreateMaintenanceAsync(CreateMaintenanceDto dto)
    {
        var vehicle = await _dbContext.Vehicles.FindAsync(dto.VehicleId)
            ?? throw new InvalidOperationException($"Vehicle ID {dto.VehicleId} was not found.");

        using var transaction = await _dbContext.Database.BeginTransactionAsync();

        // 1. Odometer advancement invariant with audit log
        if (dto.Mileage > vehicle.CurrentMileage)
        {
            int oldMileage = vehicle.CurrentMileage;
            vehicle.CurrentMileage = dto.Mileage;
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
            CompletedDate = dto.InitialStatus == MaintenanceStatus.Completed ? dto.ServiceDate.Date : null
        };

        // 3. Idempotent linked expense creation via ExpenseService (posts GL journal atomically)
        if (dto.AlsoRecordExpense)
        {
            var expRes = await _expenseService.RecordExpenseAsync(new CreateExpenseDto(
                Scope: ExpenseScope.Vehicle,
                VehicleId: vehicle.Id,
                Category: ExpenseCategory.Maintenance,
                Amount: dto.Cost,
                ExpenseDate: dto.ServiceDate.Date,
                Description: $"Maintenance: {dto.Description.Trim()}",
                PaymentMethod: "Bank Transfer",
                Supplier: dto.Garage?.Trim(),
                Reference: dto.InvoiceNumber?.Trim(),
                ReceiptPath: null,
                Notes: dto.Notes?.Trim(),
                OdometerReading: dto.Mileage));
            if (!expRes.IsSuccess)
                throw new InvalidOperationException(expRes.ErrorMessage ?? "Failed to record linked maintenance expense.");

            record.ExpenseId = expRes.Value!.Id;
        }

        _dbContext.MaintenanceRecords.Add(record);
        await _dbContext.SaveChangesAsync();

        await transaction.CommitAsync();

        await _auditService.LogAsync(
            action: "MaintenanceLogged",
            entity: "MaintenanceRecord",
            entityId: record.Id.ToString(),
            oldValue: null,
            newValue: $"KES {record.Cost:N2} ({record.MaintenanceType})",
            description: $"Logged {record.MaintenanceType} for vehicle {vehicle.RegistrationNumber} at {dto.Mileage:N0} km. Cost: KES {record.Cost:N2}"
        );

        return MapToDto(record, vehicle.RegistrationNumber);
    }

    public async Task<MaintenanceRecordDto> UpdateMaintenanceAsync(UpdateMaintenanceDto dto)
    {
        var record = await _dbContext.MaintenanceRecords
            .Include(m => m.Vehicle)
            .Include(m => m.Expense)
            .FirstOrDefaultAsync(m => m.Id == dto.Id)
            ?? throw new InvalidOperationException($"Maintenance Record ID {dto.Id} was not found.");

        using var transaction = await _dbContext.Database.BeginTransactionAsync();

        // 1. Mileage check: advance if higher, never decrease
        if (dto.Mileage > record.Vehicle.CurrentMileage)
        {
            int oldMileage = record.Vehicle.CurrentMileage;
            record.Vehicle.CurrentMileage = dto.Mileage;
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
        record.UpdatedAt = DateTime.UtcNow;

        if (dto.Status == MaintenanceStatus.Completed && record.CompletedDate == null)
        {
            record.CompletedDate = DateTime.UtcNow.Date;
        }
        record.Status = dto.Status;

        // 3. Linked Expense Synchronization via ExpenseService (preserves GL immutability)
        if (dto.AlsoRecordExpense)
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
                        Description: $"Maintenance: {dto.Description.Trim()}",
                        PaymentMethod: "Bank Transfer",
                        Supplier: dto.Garage?.Trim(),
                        Reference: dto.InvoiceNumber?.Trim(),
                        ReceiptPath: null,
                        Notes: dto.Notes?.Trim(),
                        OdometerReading: dto.Mileage));
                    if (!expRes.IsSuccess)
                        throw new InvalidOperationException(expRes.ErrorMessage ?? "Failed to record updated maintenance expense.");

                    record.ExpenseId = expRes.Value!.Id;
                }
                else
                {
                    record.Expense.Description = $"Maintenance: {dto.Description.Trim()}";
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
                    Description: $"Maintenance: {dto.Description.Trim()}",
                    PaymentMethod: "Bank Transfer",
                    Supplier: dto.Garage?.Trim(),
                    Reference: dto.InvoiceNumber?.Trim(),
                    ReceiptPath: null,
                    Notes: dto.Notes?.Trim(),
                    OdometerReading: dto.Mileage));
                if (!expRes.IsSuccess)
                    throw new InvalidOperationException(expRes.ErrorMessage ?? "Failed to record linked maintenance expense.");

                record.ExpenseId = expRes.Value!.Id;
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
        }

        await _dbContext.SaveChangesAsync();
        await transaction.CommitAsync();

        return MapToDto(record, record.Vehicle.RegistrationNumber);
    }

    public async Task<bool> TransitionStatusAsync(int maintenanceId, MaintenanceStatus newStatus, string? reason = null)
    {
        var record = await _dbContext.MaintenanceRecords
            .Include(m => m.Expense)
            .FirstOrDefaultAsync(m => m.Id == maintenanceId);

        if (record == null) return false;

        // Validate allowed transitions
        // Scheduled -> InProgress, Cancelled
        // InProgress -> Completed, Cancelled
        // Completed, Cancelled -> Terminal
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

        using var transaction = await _dbContext.Database.BeginTransactionAsync();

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

        await _dbContext.SaveChangesAsync();
        await transaction.CommitAsync();

        await _auditService.LogAsync(
            action: "MaintenanceStatusTransition",
            entity: "MaintenanceRecord",
            entityId: record.Id.ToString(),
            oldValue: record.Status.ToString(),
            newValue: newStatus.ToString(),
            description: $"Maintenance #{record.Id} status transitioned to {newStatus}. {reason}".Trim()
        );

        return true;
    }

    public async Task<bool> CancelMaintenanceAsync(int maintenanceId, string reason)
    {
        return await TransitionStatusAsync(maintenanceId, MaintenanceStatus.Cancelled, reason);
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
        var today = DateTime.Today;

        // Query active vehicles with upcoming or overdue services
        var records = await _dbContext.MaintenanceRecords
            .Include(m => m.Vehicle)
            .Where(m => m.Status == MaintenanceStatus.Completed || m.Status == MaintenanceStatus.Scheduled)
            .Where(m => m.NextServiceDate != null || m.NextServiceMileage != null)
            .ToListAsync();

        // Group by Vehicle and MaintenanceType to take the latest scheduled/due benchmark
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
            CreatedAt: m.CreatedAt
        );
}
