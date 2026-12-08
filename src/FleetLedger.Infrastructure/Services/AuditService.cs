using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ClosedXML.Excel;
using FleetLedger.Application.Common;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Data;

namespace FleetLedger.Infrastructure.Services;

public class AuditService(FleetLedgerDbContext dbContext) : IAuditService
{
    private readonly FleetLedgerDbContext _dbContext = dbContext;

    public Task LogAsync(
        string action,
        string entity,
        string? entityId,
        string? oldValue,
        string? newValue,
        string description,
        string performedBy = "Owner")
        => LogAsync(action, entity, entityId, oldValue, newValue, description, performedBy, null);

    public async Task LogAsync(
        string action,
        string entity,
        string? entityId,
        string? oldValue,
        string? newValue,
        string description,
        string performedBy,
        string? metadataJson)
    {
        try
        {
            var log = new AuditLog
            {
                Action = action,
                Entity = entity,
                EntityId = entityId,
                PreviousValue = oldValue,
                NewValue = newValue,
                Description = description,
                MetadataJson = metadataJson,
                PerformedBy = performedBy,
                Timestamp = DateTime.UtcNow
            };

            _dbContext.AuditLogs.Add(log);
            await _dbContext.SaveChangesAsync();
        }
        catch
        {
            // Logging failure should never crash normal business operations
        }
    }

    public async Task<PagedResult<AuditLogEntryDto>> GetAuditLogsAsync(AuditFilterDto filter)
    {
        var query = _dbContext.AuditLogs.AsNoTracking().AsQueryable();

        if (filter.FromDate.HasValue)
        {
            query = query.Where(a => a.Timestamp >= filter.FromDate.Value);
        }

        if (filter.ToDate.HasValue)
        {
            query = query.Where(a => a.Timestamp <= filter.ToDate.Value);
        }

        if (!string.IsNullOrWhiteSpace(filter.EntityType) && filter.EntityType != "All")
        {
            query = query.Where(a => a.Entity == filter.EntityType);
        }

        if (!string.IsNullOrWhiteSpace(filter.Action) && filter.Action != "All")
        {
            query = query.Where(a => a.Action == filter.Action);
        }

        if (!string.IsNullOrWhiteSpace(filter.PerformedBy))
        {
            query = query.Where(a => a.PerformedBy == filter.PerformedBy);
        }

        if (!string.IsNullOrWhiteSpace(filter.SearchTerm))
        {
            string search = filter.SearchTerm.Trim();
            query = query.Where(a =>
                (a.Description != null && a.Description.Contains(search)) ||
                (a.EntityId != null && a.EntityId.Contains(search)) ||
                a.Action.Contains(search));
        }

        if (!string.IsNullOrWhiteSpace(filter.Outcome) && filter.Outcome != "All")
        {
            if (filter.Outcome.Equals("Denied", StringComparison.OrdinalIgnoreCase))
                query = query.Where(a => a.Action.Contains("Denied"));
            else if (filter.Outcome.Equals("Failed", StringComparison.OrdinalIgnoreCase))
                query = query.Where(a => a.Action.Contains("Failed"));
            else if (filter.Outcome.Equals("Pending", StringComparison.OrdinalIgnoreCase))
                query = query.Where(a => a.Action.Contains("Pending"));
            else if (filter.Outcome.Equals("Success", StringComparison.OrdinalIgnoreCase))
                query = query.Where(a => !a.Action.Contains("Denied") && !a.Action.Contains("Failed") && !a.Action.Contains("Pending"));
        }

        int pageNumber = filter.PageNumber < 1 ? 1 : filter.PageNumber;
        int pageSize = filter.PageSize < 1 ? 50 : filter.PageSize;

        var actorRoles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var owners = await _dbContext.Owners
            .AsNoTracking()
            .Select(o => new { o.Username, o.Role })
            .ToListAsync();
        foreach (var o in owners)
        {
            if (!string.IsNullOrWhiteSpace(o.Username))
                actorRoles[o.Username] = o.Role;
        }

        bool needsClassificationFilter =
            (!string.IsNullOrWhiteSpace(filter.Category) && filter.Category != "All")
            || (!string.IsNullOrWhiteSpace(filter.Severity) && filter.Severity != "All")
            || (!string.IsNullOrWhiteSpace(filter.PresetGroup) && filter.PresetGroup != "All");

        var rawList = needsClassificationFilter
            ? await query.OrderByDescending(a => a.Timestamp).ToListAsync()
            : await query.OrderByDescending(a => a.Timestamp).Skip((pageNumber - 1) * pageSize).Take(pageSize).ToListAsync();

        var mapped = rawList.Select(a =>
        {
            var (category, severity) = ClassifyAudit(a.Action, a.Entity, a.Description);
            bool isSystemWorker = string.Equals(a.PerformedBy, "System", StringComparison.OrdinalIgnoreCase)
                || string.Equals(a.PerformedBy, "System Worker", StringComparison.OrdinalIgnoreCase)
                || string.Equals(a.PerformedBy, "SystemFallback", StringComparison.OrdinalIgnoreCase);
            string actorRole = isSystemWorker
                ? "System"
                : (actorRoles.TryGetValue(a.PerformedBy ?? string.Empty, out var r) ? r : "Owner");
            string source = isSystemWorker
                ? "Background / System"
                : (a.Entity.Contains("Webhook", StringComparison.OrdinalIgnoreCase) ? "Webhook Gateway" : "Web UI / API");
            string subjectTag = ExtractSubjectTag(a.Entity, a.Action, a.Description);
            string summary = BuildPlainEnglishSummary(a.Action, a.Entity, a.EntityId, a.Description, a.PreviousValue, a.NewValue);
            string correlationId = ExtractCorrelationId(a.Id, a.EntityId, a.Description);

            return new AuditLogEntryDto
            {
                Id = a.Id,
                Timestamp = a.Timestamp,
                Action = a.Action,
                Entity = a.Entity,
                EntityId = a.EntityId,
                PerformedBy = a.PerformedBy ?? string.Empty,
                ActorRole = actorRole,
                Source = source,
                Category = category,
                Severity = severity,
                SubjectTag = subjectTag,
                Summary = summary,
                CorrelationId = correlationId,
                Description = a.Description,
                PreviousValue = a.PreviousValue,
                NewValue = a.NewValue,
                MetadataJson = a.MetadataJson,
                Outcome = a.Action.Contains("Denied", StringComparison.OrdinalIgnoreCase) ? "Denied"
                        : (a.Action.Contains("Failed", StringComparison.OrdinalIgnoreCase) ? "Failed"
                        : (a.Action.Contains("Pending", StringComparison.OrdinalIgnoreCase) ? "Pending" : "Success"))
            };
        });

        List<AuditLogEntryDto> finalItems;
        int finalTotalCount;
        if (needsClassificationFilter)
        {
            if (!string.IsNullOrWhiteSpace(filter.Category) && filter.Category != "All")
                mapped = mapped.Where(x => string.Equals(x.Category, filter.Category.Trim(), StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrWhiteSpace(filter.Severity) && filter.Severity != "All")
                mapped = mapped.Where(x => string.Equals(x.Severity, filter.Severity.Trim(), StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrWhiteSpace(filter.PresetGroup) && filter.PresetGroup != "All")
                mapped = mapped.Where(x => MatchesPresetGroup(x, filter.PresetGroup.Trim()));

            var filteredList = mapped.ToList();
            finalTotalCount = filteredList.Count;
            finalItems = [.. filteredList.Skip((pageNumber - 1) * pageSize).Take(pageSize)];
        }
        else
        {
            finalTotalCount = await query.CountAsync();
            finalItems = [.. mapped];
        }

        return new PagedResult<AuditLogEntryDto>
        {
            Items = finalItems,
            TotalCount = finalTotalCount,
            PageNumber = pageNumber,
            PageSize = pageSize
        };
    }

    public static (string Category, string Severity) ClassifyAudit(string action, string entity, string? description = null)
    {
        string act = action ?? string.Empty;
        string ent = entity ?? string.Empty;
        string desc = description ?? string.Empty;

        string category;
        if (ent.Equals("Owner", StringComparison.OrdinalIgnoreCase) ||
            ent.Equals("RolePermissions", StringComparison.OrdinalIgnoreCase) ||
            ent.Equals("Audit", StringComparison.OrdinalIgnoreCase) ||
            act.Contains("Login", StringComparison.OrdinalIgnoreCase) ||
            act.Contains("Password", StringComparison.OrdinalIgnoreCase) ||
            act.Contains("Role", StringComparison.OrdinalIgnoreCase) ||
            act.Contains("User", StringComparison.OrdinalIgnoreCase) ||
            act.Contains("AuthorizationDenied", StringComparison.OrdinalIgnoreCase))
        {
            category = "Auth & Access";
        }
        else if (ent.Equals("JournalEntry", StringComparison.OrdinalIgnoreCase) ||
                 ent.Equals("AccountingPeriod", StringComparison.OrdinalIgnoreCase) ||
                 ent.Equals("FixedAsset", StringComparison.OrdinalIgnoreCase) ||
                 ent.Equals("Expense", StringComparison.OrdinalIgnoreCase) ||
                 ent.Equals("BusinessLoan", StringComparison.OrdinalIgnoreCase) ||
                 ent.Equals("DriverSavings", StringComparison.OrdinalIgnoreCase) ||
                 ent.Equals("FinancialReversal", StringComparison.OrdinalIgnoreCase) ||
                 ent.Equals("SupplierRefund", StringComparison.OrdinalIgnoreCase) ||
                 ent.Equals("ChartOfAccount", StringComparison.OrdinalIgnoreCase))
        {
            category = "Financial & Ledger";
        }
        else if (ent.Equals("PublicHoliday", StringComparison.OrdinalIgnoreCase) ||
                 ent.Equals("PublicHolidayPolicy", StringComparison.OrdinalIgnoreCase) ||
                 act.Equals("HolidayDecisionApproved", StringComparison.OrdinalIgnoreCase) ||
                 act.Equals("HolidayDecisionOverridden", StringComparison.OrdinalIgnoreCase) ||
                 act.Equals("HolidayFallbackExecuted", StringComparison.OrdinalIgnoreCase) ||
                 act.Equals("HolidayShiftOutcomeUpdated", StringComparison.OrdinalIgnoreCase) ||
                 act.Equals("HolidayPolicySettingsChanged", StringComparison.OrdinalIgnoreCase) ||
                 act.Contains("Holiday", StringComparison.OrdinalIgnoreCase))
        {
            category = "Holiday & Target Policy";
        }
        else if (ent.Equals("DailyRemittance", StringComparison.OrdinalIgnoreCase) ||
                 ent.Equals("Payment", StringComparison.OrdinalIgnoreCase) ||
                 ent.Equals("PaymentAllocation", StringComparison.OrdinalIgnoreCase) ||
                 ent.Equals("VehiclePrepayment", StringComparison.OrdinalIgnoreCase) ||
                 ent.Equals("DriverLoan", StringComparison.OrdinalIgnoreCase) ||
                 ent.Equals("BankTransaction", StringComparison.OrdinalIgnoreCase))
        {
            category = "Remittances & Loans";
        }
        else if (ent.Equals("Shift", StringComparison.OrdinalIgnoreCase) ||
                 ent.Equals("DriverAssignment", StringComparison.OrdinalIgnoreCase) ||
                 ent.Equals("VehicleOccurrence", StringComparison.OrdinalIgnoreCase) ||
                 act.Contains("DayClosed", StringComparison.OrdinalIgnoreCase))
        {
            category = "Shifts & Holidays";
        }
        else if (ent.Equals("Vehicle", StringComparison.OrdinalIgnoreCase) ||
                 ent.Equals("Driver", StringComparison.OrdinalIgnoreCase) ||
                 ent.Equals("Route", StringComparison.OrdinalIgnoreCase) ||
                 ent.Equals("Maintenance", StringComparison.OrdinalIgnoreCase) ||
                 ent.Contains("Document", StringComparison.OrdinalIgnoreCase))
        {
            category = "Fleet & Compliance";
        }
        else if (ent.Equals("Backup", StringComparison.OrdinalIgnoreCase))
        {
            category = "Backup & Recovery";
        }
        else
        {
            category = "System & Backups";
        }

        string severity;
        if (act.Contains("Denied", StringComparison.OrdinalIgnoreCase) ||
            act.Contains("Restore", StringComparison.OrdinalIgnoreCase) ||
            act.Contains("Override", StringComparison.OrdinalIgnoreCase) ||
            act.Equals("UserDeleted", StringComparison.OrdinalIgnoreCase) ||
            act.Contains("RolePermissions", StringComparison.OrdinalIgnoreCase) ||
            act.Contains("ReversalApproved", StringComparison.OrdinalIgnoreCase) ||
            desc.Contains("CRITICAL", StringComparison.OrdinalIgnoreCase))
        {
            severity = "Critical";
        }
        else if (act.Contains("Failed", StringComparison.OrdinalIgnoreCase) ||
                 act.Contains("Reversed", StringComparison.OrdinalIgnoreCase) ||
                 act.Contains("Void", StringComparison.OrdinalIgnoreCase) ||
                 act.Contains("PasswordReset", StringComparison.OrdinalIgnoreCase) ||
                 act.Contains("RoleUpdated", StringComparison.OrdinalIgnoreCase) ||
                 act.Contains("Reopen", StringComparison.OrdinalIgnoreCase) ||
                 act.Contains("Cleared", StringComparison.OrdinalIgnoreCase) ||
                 act.Contains("Fallback", StringComparison.OrdinalIgnoreCase))
        {
            severity = "Warning";
        }
        else if (act.Contains("Created", StringComparison.OrdinalIgnoreCase) ||
                 act.Contains("Closed", StringComparison.OrdinalIgnoreCase) ||
                 act.Contains("Backup", StringComparison.OrdinalIgnoreCase) ||
                 act.Contains("Exported", StringComparison.OrdinalIgnoreCase) ||
                 act.Contains("UPDATE_SETTINGS", StringComparison.OrdinalIgnoreCase) ||
                 act.Contains("Disbursed", StringComparison.OrdinalIgnoreCase) ||
                 act.Contains("Holiday", StringComparison.OrdinalIgnoreCase))
        {
            severity = "Notice";
        }
        else
        {
            severity = "Info";
        }

        return (category, severity);
    }

    public static string ExtractSubjectTag(string entity, string action, string? description)
    {
        string ent = entity ?? string.Empty;
        string act = action ?? string.Empty;
        string desc = description ?? string.Empty;

        if (ent.Equals("Vehicle", StringComparison.OrdinalIgnoreCase) ||
            ent.Equals("VehicleOccurrence", StringComparison.OrdinalIgnoreCase) ||
            ent.Equals("Maintenance", StringComparison.OrdinalIgnoreCase) ||
            ent.Equals("VehiclePrepayment", StringComparison.OrdinalIgnoreCase) ||
            ent.Equals("VehicleDocument", StringComparison.OrdinalIgnoreCase) ||
            ent.Equals("Route", StringComparison.OrdinalIgnoreCase))
            return "Vehicle";

        if (ent.Equals("Driver", StringComparison.OrdinalIgnoreCase) ||
            ent.Equals("DriverLoan", StringComparison.OrdinalIgnoreCase) ||
            ent.Equals("DriverSavings", StringComparison.OrdinalIgnoreCase) ||
            ent.Equals("DriverAssignment", StringComparison.OrdinalIgnoreCase) ||
            ent.Equals("Shift", StringComparison.OrdinalIgnoreCase) ||
            ent.Equals("DriverDocument", StringComparison.OrdinalIgnoreCase) ||
            ent.Equals("DailyRemittance", StringComparison.OrdinalIgnoreCase))
            return "Driver";

        if (ent.Equals("AccountingPeriod", StringComparison.OrdinalIgnoreCase) ||
            ent.Equals("PublicHoliday", StringComparison.OrdinalIgnoreCase) ||
            ent.Equals("PublicHolidayPolicy", StringComparison.OrdinalIgnoreCase) ||
            act.Contains("Period", StringComparison.OrdinalIgnoreCase) ||
            act.Contains("Holiday", StringComparison.OrdinalIgnoreCase))
            return "Period";

        if (ent.Equals("JournalEntry", StringComparison.OrdinalIgnoreCase) ||
            ent.Equals("ChartOfAccount", StringComparison.OrdinalIgnoreCase) ||
            ent.Equals("Expense", StringComparison.OrdinalIgnoreCase) ||
            ent.Equals("BankTransaction", StringComparison.OrdinalIgnoreCase) ||
            ent.Equals("Payment", StringComparison.OrdinalIgnoreCase) ||
            ent.Equals("PaymentAllocation", StringComparison.OrdinalIgnoreCase) ||
            ent.Equals("BusinessLoan", StringComparison.OrdinalIgnoreCase) ||
            ent.Equals("FixedAsset", StringComparison.OrdinalIgnoreCase) ||
            ent.Equals("FinancialReversal", StringComparison.OrdinalIgnoreCase) ||
            ent.Equals("SupplierRefund", StringComparison.OrdinalIgnoreCase) ||
            desc.Contains("1130") || desc.Contains("2210") || desc.Contains("2120") ||
            desc.Contains("4010") || desc.Contains("5120"))
            return "Account";

        return "System";
    }

    public static string BuildPlainEnglishSummary(
        string action,
        string entity,
        string? entityId,
        string? description,
        string? previousValue,
        string? newValue)
    {
        if (!string.IsNullOrWhiteSpace(description))
        {
            string clean = System.Text.RegularExpressions.Regex.Replace(description.Trim(), @"\s+", " ");
            return clean.Length > 120 ? clean[..117] + "..." : clean;
        }

        string verb = action ?? "Updated";
        string target = string.IsNullOrWhiteSpace(entityId) ? entity : $"{entity} #{entityId}";
        if (!string.IsNullOrWhiteSpace(previousValue) || !string.IsNullOrWhiteSpace(newValue))
            return $"{verb} {target} ({previousValue ?? "—"} → {newValue ?? "—"})";

        return $"{verb} on {target}";
    }

    public static string ExtractCorrelationId(int id, string? entityId, string? description)
    {
        if (!string.IsNullOrWhiteSpace(description))
        {
            var m = System.Text.RegularExpressions.Regex.Match(
                description,
                @"\b(?:JE|REF|TX|DLN|BLN|PMT|REV|IDEMP)[-_:#]?[A-Z0-9-]{3,24}\b",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (m.Success) return m.Value.ToUpperInvariant();
        }
        return !string.IsNullOrWhiteSpace(entityId) ? $"REF-{entityId}" : $"EVT-{id}";
    }

    public static bool MatchesPresetGroup(AuditLogEntryDto entry, string presetGroup)
    {
        string key = presetGroup.Trim().ToLowerInvariant();
        if (key is "critical_warnings" or "critical" or "warnings")
        {
            return string.Equals(entry.Severity, "Critical", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(entry.Severity, "Warning", StringComparison.OrdinalIgnoreCase);
        }

        if (key is "financial_loans" or "financial")
        {
            string combined = $"{entry.Entity} {entry.Description} {entry.PreviousValue} {entry.NewValue}";
            return string.Equals(entry.Category, "Financial & Ledger", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(entry.Category, "Remittances & Loans", StringComparison.OrdinalIgnoreCase) ||
                   combined.Contains("1130") || combined.Contains("2210") ||
                   combined.Contains("2120") || combined.Contains("4010") ||
                   combined.Contains("5120");
        }

        if (key is "shifts_holidays_fleet" or "operations")
        {
            return string.Equals(entry.Entity, "DailyRemittance", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(entry.Entity, "PublicHoliday", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(entry.Entity, "PublicHolidayPolicy", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(entry.Entity, "VehicleOccurrence", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(entry.Category, "Holiday & Target Policy", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(entry.Category, "Shifts & Holidays", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(entry.Category, "Fleet & Compliance", StringComparison.OrdinalIgnoreCase);
        }

        return true;
    }

    public async Task<byte[]> ExportAuditLogsAsync(AuditFilterDto filter, ReportExportFormat format)
    {
        // Fetch full matching set without pagination for export (up to 5,000 records)
        var exportFilter = new AuditFilterDto
        {
            FromDate = filter.FromDate,
            ToDate = filter.ToDate,
            EntityType = filter.EntityType,
            Action = filter.Action,
            PerformedBy = filter.PerformedBy,
            SearchTerm = filter.SearchTerm,
            Outcome = filter.Outcome,
            Category = filter.Category,
            Severity = filter.Severity,
            PresetGroup = filter.PresetGroup,
            PageNumber = 1,
            PageSize = 5000
        };

        var pagedResult = await GetAuditLogsAsync(exportFilter);
        var logs = pagedResult.Items;

        if (format == ReportExportFormat.Excel)
        {
            using var workbook = new XLWorkbook();
            var ws = workbook.Worksheets.Add("Audit Trail");

            ws.Cell(1, 1).Value = "Timestamp (UTC)";
            ws.Cell(1, 2).Value = "Action";
            ws.Cell(1, 3).Value = "Entity";
            ws.Cell(1, 4).Value = "Entity ID";
            ws.Cell(1, 5).Value = "Performed By";
            ws.Cell(1, 6).Value = "Description";
            ws.Cell(1, 7).Value = "Previous Value";
            ws.Cell(1, 8).Value = "New Value";

            var headerRange = ws.Range(1, 1, 1, 8);
            headerRange.Style.Font.Bold = true;
            headerRange.Style.Fill.BackgroundColor = XLColor.FromHtml("#1E293B");
            headerRange.Style.Font.FontColor = XLColor.White;

            int row = 2;
            foreach (var log in logs)
            {
                ws.Cell(row, 1).Value = log.Timestamp.ToString("yyyy-MM-dd HH:mm:ss");
                ws.Cell(row, 2).Value = log.Action;
                ws.Cell(row, 3).Value = log.Entity;
                ws.Cell(row, 4).Value = log.EntityId ?? "";
                ws.Cell(row, 5).Value = log.PerformedBy;
                ws.Cell(row, 6).Value = log.Description ?? "";
                ws.Cell(row, 7).Value = log.PreviousValue ?? "";
                ws.Cell(row, 8).Value = log.NewValue ?? "";
                row++;
            }

            ws.Columns().AdjustToContents();

            using var ms = new MemoryStream();
            workbook.SaveAs(ms);
            return ms.ToArray();
        }
        else
        {
            // CSV Export RFC 4180
            var sb = new StringBuilder();
            sb.AppendLine("Timestamp,Action,Entity,EntityId,PerformedBy,Description,PreviousValue,NewValue");

            foreach (var log in logs)
            {
                sb.AppendLine(string.Join(",",
                    EscapeCsv(log.Timestamp.ToString("yyyy-MM-dd HH:mm:ss")),
                    EscapeCsv(log.Action),
                    EscapeCsv(log.Entity),
                    EscapeCsv(log.EntityId ?? ""),
                    EscapeCsv(log.PerformedBy),
                    EscapeCsv(log.Description ?? ""),
                    EscapeCsv(log.PreviousValue ?? ""),
                    EscapeCsv(log.NewValue ?? "")));
            }

            return Encoding.UTF8.GetBytes(sb.ToString());
        }
    }

    private static string EscapeCsv(string field)
    {
        if (string.IsNullOrEmpty(field)) return "\"\"";
        if (field.Contains(',') || field.Contains('"') || field.Contains('\n') || field.Contains('\r'))
        {
            return $"\"{field.Replace("\"", "\"\"")}\"";
        }
        return field;
    }
}
