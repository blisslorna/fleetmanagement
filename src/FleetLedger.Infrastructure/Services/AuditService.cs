using System;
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

    public async Task LogAsync(
        string action,
        string entity,
        string? entityId,
        string? oldValue,
        string? newValue,
        string description,
        string performedBy = "Owner")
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

        int totalCount = await query.CountAsync();

        int pageNumber = filter.PageNumber < 1 ? 1 : filter.PageNumber;
        int pageSize = filter.PageSize < 1 ? 50 : filter.PageSize;

        var items = await query
            .OrderByDescending(a => a.Timestamp)
            .Skip((pageNumber - 1) * pageSize)
            .Take(pageSize)
            .Select(a => new AuditLogEntryDto
            {
                Id = a.Id,
                Timestamp = a.Timestamp,
                Action = a.Action,
                Entity = a.Entity,
                EntityId = a.EntityId,
                PerformedBy = a.PerformedBy,
                Description = a.Description,
                PreviousValue = a.PreviousValue,
                NewValue = a.NewValue,
                Outcome = a.Action.Contains("Denied") ? "Denied"
                        : (a.Action.Contains("Failed") ? "Failed"
                        : (a.Action.Contains("Pending") ? "Pending" : "Success"))
            })
            .ToListAsync();

        return new PagedResult<AuditLogEntryDto>
        {
            Items = items,
            TotalCount = totalCount,
            PageNumber = pageNumber,
            PageSize = pageSize
        };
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
