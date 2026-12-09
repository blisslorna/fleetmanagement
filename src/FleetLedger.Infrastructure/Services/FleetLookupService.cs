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
using FleetLedger.Infrastructure.Data;

namespace FleetLedger.Infrastructure.Services;

public class FleetLookupService(
    FleetLedgerDbContext dbContext,
    IAuditService auditService) : IFleetLookupService
{
    private readonly FleetLedgerDbContext _dbContext = dbContext;
    private readonly IAuditService _auditService = auditService;

    public async Task<List<FleetLookupItemDto>> GetLookupsByCategoryAsync(string category, bool activeOnly = true)
    {
        if (string.Equals(category, "ExpenseCategory", StringComparison.OrdinalIgnoreCase))
        {
            await EnsureStandardExpenseCategoriesSeededAsync();
        }

        var query = _dbContext.FleetLookupItems.AsNoTracking()
            .Where(l => l.Category == category);

        if (activeOnly)
        {
            query = query.Where(l => l.IsActive);
        }

        return await query
            .OrderBy(l => l.SortOrder)
            .ThenBy(l => l.DisplayName)
            .Select(l => new FleetLookupItemDto(
                l.Id,
                l.Category,
                l.Code,
                l.DisplayName,
                l.Description,
                l.MetadataJson,
                l.SortOrder,
                l.IsActive,
                l.IsSystemDefault
            ))
            .ToListAsync();
    }

    public async Task<FleetLookupsGroupDto> GetAllLookupsGroupedAsync(bool activeOnly = true)
    {
        var driverDocs = await GetLookupsByCategoryAsync("DriverDocumentType", activeOnly);
        var vehicleDocs = await GetLookupsByCategoryAsync("VehicleDocumentType", activeOnly);
        var shifts = await GetLookupsByCategoryAsync("ShiftType", activeOnly);
        var expenses = await GetLookupsByCategoryAsync("ExpenseCategory", activeOnly);
        var maintenance = await GetLookupsByCategoryAsync("MaintenanceType", activeOnly);

        return new FleetLookupsGroupDto(
            driverDocs,
            vehicleDocs,
            shifts,
            expenses,
            maintenance
        );
    }

    public async Task<Result<FleetLookupItemDto>> CreateLookupItemAsync(CreateFleetLookupItemDto dto, string requestedBy)
    {
        if (string.IsNullOrWhiteSpace(dto.Category))
            return Result<FleetLookupItemDto>.Failure("Category is required.");

        if (string.IsNullOrWhiteSpace(dto.DisplayName))
            return Result<FleetLookupItemDto>.Failure("Name is required.");

        string trimmedName = dto.DisplayName.Trim();
        string category = dto.Category.Trim();

        // Generate clean code if not provided
        string code = string.IsNullOrWhiteSpace(dto.Code)
            ? Regex.Replace(trimmedName, @"[^a-zA-Z0-9]", "")
            : Regex.Replace(dto.Code.Trim(), @"[^a-zA-Z0-9_]", "");

        if (string.IsNullOrWhiteSpace(code))
            code = "Custom_" + Guid.NewGuid().ToString("N")[..8];

        // Check if code or name already exists in this category
        bool exists = await _dbContext.FleetLookupItems.AnyAsync(l =>
            l.Category == category && (l.Code == code || l.DisplayName.ToLower() == trimmedName.ToLower()));

        if (exists)
        {
            return Result<FleetLookupItemDto>.Failure($"A lookup item named '{trimmedName}' already exists in this category.");
        }

        var item = new FleetLookupItem
        {
            Category = category,
            Code = code,
            DisplayName = trimmedName,
            Description = dto.Description?.Trim(),
            MetadataJson = dto.MetadataJson?.Trim(),
            SortOrder = dto.SortOrder,
            IsActive = true,
            IsSystemDefault = false,
            CreatedAt = DateTime.UtcNow
        };

        _dbContext.FleetLookupItems.Add(item);
        await _dbContext.SaveChangesAsync();

        await _auditService.LogAsync(
            "CreateFleetLookup",
            "FleetLookupItem",
            item.Id.ToString(),
            null,
            item.DisplayName,
            $"Added new {category} '{item.DisplayName}' ({item.Code}).",
            requestedBy);

        return Result<FleetLookupItemDto>.Success(new FleetLookupItemDto(
            item.Id,
            item.Category,
            item.Code,
            item.DisplayName,
            item.Description,
            item.MetadataJson,
            item.SortOrder,
            item.IsActive,
            item.IsSystemDefault
        ));
    }

    public async Task<Result<FleetLookupItemDto>> UpdateLookupItemAsync(UpdateFleetLookupItemDto dto, string requestedBy)
    {
        var item = await _dbContext.FleetLookupItems.FindAsync(dto.Id);
        if (item == null)
            return Result<FleetLookupItemDto>.Failure("Lookup item not found.");

        if (string.IsNullOrWhiteSpace(dto.DisplayName))
            return Result<FleetLookupItemDto>.Failure("Name cannot be empty.");

        string prevName = item.DisplayName;
        item.DisplayName = dto.DisplayName.Trim();
        item.Description = dto.Description?.Trim();
        item.MetadataJson = dto.MetadataJson?.Trim();
        item.SortOrder = dto.SortOrder;
        item.IsActive = dto.IsActive;
        item.UpdatedAt = DateTime.UtcNow;

        await _dbContext.SaveChangesAsync();

        await _auditService.LogAsync(
            "UpdateFleetLookup",
            "FleetLookupItem",
            item.Id.ToString(),
            prevName,
            item.DisplayName,
            $"Updated {item.Category} '{item.DisplayName}'.",
            requestedBy);

        return Result<FleetLookupItemDto>.Success(new FleetLookupItemDto(
            item.Id,
            item.Category,
            item.Code,
            item.DisplayName,
            item.Description,
            item.MetadataJson,
            item.SortOrder,
            item.IsActive,
            item.IsSystemDefault
        ));
    }

    public async Task<Result<bool>> ToggleLookupStatusAsync(int id, string requestedBy)
    {
        var item = await _dbContext.FleetLookupItems.FindAsync(id);
        if (item == null)
            return Result<bool>.Failure("Lookup item not found.");

        item.IsActive = !item.IsActive;
        item.UpdatedAt = DateTime.UtcNow;
        await _dbContext.SaveChangesAsync();

        string action = item.IsActive ? "Activated" : "Disabled/Archived";
        await _auditService.LogAsync(
            "ToggleFleetLookupStatus",
            "FleetLookupItem",
            item.Id.ToString(),
            (!item.IsActive).ToString(),
            item.IsActive.ToString(),
            $"{action} {item.Category} '{item.DisplayName}'.",
            requestedBy);

        return Result<bool>.Success(item.IsActive);
    }

    public async Task<Result<bool>> DeleteLookupItemAsync(int id, string requestedBy)
    {
        var item = await _dbContext.FleetLookupItems.FindAsync(id);
        if (item == null)
            return Result<bool>.Failure("Lookup item not found.");

        _dbContext.FleetLookupItems.Remove(item);
        await _dbContext.SaveChangesAsync();

        await _auditService.LogAsync(
            "DeleteFleetLookup",
            "FleetLookupItem",
            id.ToString(),
            item.DisplayName,
            null,
            $"Deleted {item.Category} '{item.DisplayName}'.",
            requestedBy);

        return Result<bool>.Success(true);
    }

    private async Task EnsureStandardExpenseCategoriesSeededAsync()
    {
        var existingCodes = await _dbContext.FleetLookupItems
            .AsNoTracking()
            .Where(l => l.Category == "ExpenseCategory")
            .Select(l => l.Code)
            .ToListAsync();
        var codeSet = new HashSet<string>(existingCodes, StringComparer.OrdinalIgnoreCase);

        var now = DateTime.UtcNow;
        var defaults = new List<FleetLookupItem>
        {
            new() { Category = "ExpenseCategory", Code = "SaccoLeviesAndFees", DisplayName = "SACCO Levies & Route Fees", Description = "SACCO monthly/membership levies and route/terminal fees not tied to one vehicle", MetadataJson = "{\"defaultScope\":\"FleetGeneral\",\"isDirectOperating\":false,\"glAccount\":\"5110\"}", SortOrder = 20, IsActive = true, IsSystemDefault = true, CreatedAt = now },
            new() { Category = "ExpenseCategory", Code = "PermitsAndLicenses", DisplayName = "Permits & Business Licenses", Description = "County business permits and general regulatory filings", MetadataJson = "{\"defaultScope\":\"FleetGeneral\",\"isDirectOperating\":false,\"glAccount\":\"5110\"}", SortOrder = 21, IsActive = true, IsSystemDefault = true, CreatedAt = now },
            new() { Category = "ExpenseCategory", Code = "RentAndUtilities", DisplayName = "Rent & Utilities (Office / Yard)", Description = "Office, yard/depot parking rent, electricity, water, Wi-Fi/internet", MetadataJson = "{\"defaultScope\":\"FleetGeneral\",\"isDirectOperating\":false,\"glAccount\":\"5110\"}", SortOrder = 22, IsActive = true, IsSystemDefault = true, CreatedAt = now },
            new() { Category = "ExpenseCategory", Code = "AdminAndDispatchPayroll", DisplayName = "Admin & Dispatch Payroll", Description = "Office, dispatch, and admin salaries/allowances not tied to one vehicle", MetadataJson = "{\"defaultScope\":\"FleetGeneral\",\"isDirectOperating\":false,\"glAccount\":\"5110\"}", SortOrder = 23, IsActive = true, IsSystemDefault = true, CreatedAt = now },
            new() { Category = "ExpenseCategory", Code = "BankAndMobileMoneyFees", DisplayName = "Bank & M-Pesa Paybill Fees", Description = "M-Pesa Paybill charges, bank ledger and transfer fees", MetadataJson = "{\"defaultScope\":\"FleetGeneral\",\"isDirectOperating\":false,\"glAccount\":\"5120\"}", SortOrder = 24, IsActive = true, IsSystemDefault = true, CreatedAt = now },
            new() { Category = "ExpenseCategory", Code = "OfficeAndSharedSupplies", DisplayName = "Office & Shared Supplies", Description = "Stationery, software subscriptions, shared cleaning supplies, uniforms, first-aid kits", MetadataJson = "{\"defaultScope\":\"FleetGeneral\",\"isDirectOperating\":false,\"glAccount\":\"5110\"}", SortOrder = 25, IsActive = true, IsSystemDefault = true, CreatedAt = now },
            new() { Category = "ExpenseCategory", Code = "ProfessionalAndLegal", DisplayName = "Professional, Audit & Legal", Description = "Accounting, audit, legal, and consultancy fees", MetadataJson = "{\"defaultScope\":\"FleetGeneral\",\"isDirectOperating\":false,\"glAccount\":\"5110\"}", SortOrder = 26, IsActive = true, IsSystemDefault = true, CreatedAt = now },
            new() { Category = "ExpenseCategory", Code = "SpareParts", DisplayName = "Spare Parts & Components", Description = "Vehicle spare parts and consumables (GL 5020)", MetadataJson = "{\"defaultScope\":\"Vehicle\",\"isDirectOperating\":true,\"glAccount\":\"5020\"}", SortOrder = 13, IsActive = true, IsSystemDefault = true, CreatedAt = now },
            new() { Category = "ExpenseCategory", Code = "Insurance", DisplayName = "Vehicle Insurance (5030)", Description = "Comprehensive / third-party vehicle insurance policy", MetadataJson = "{\"defaultScope\":\"Vehicle\",\"isDirectOperating\":true,\"glAccount\":\"5030\"}", SortOrder = 14, IsActive = true, IsSystemDefault = true, CreatedAt = now },
            new() { Category = "ExpenseCategory", Code = "Inspection", DisplayName = "NTSA Inspection & Licensing (5030)", Description = "Vehicle NTSA inspection, speed governor, and PSV license renewals", MetadataJson = "{\"defaultScope\":\"Vehicle\",\"isDirectOperating\":true,\"glAccount\":\"5030\"}", SortOrder = 15, IsActive = true, IsSystemDefault = true, CreatedAt = now }
        };

        var missing = defaults.Where(d => !codeSet.Contains(d.Code)).ToList();
        if (missing.Count > 0)
        {
            _dbContext.FleetLookupItems.AddRange(missing);
            await _dbContext.SaveChangesAsync();
        }
    }
}
