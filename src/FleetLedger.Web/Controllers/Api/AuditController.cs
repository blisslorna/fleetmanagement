using System;
using System.Diagnostics;
using System.Linq;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using FleetLedger.Application.Common;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Web.Security;

namespace FleetLedger.Web.Controllers.Api;

[ApiController]
[Authorize]
[Route("api/[controller]")]
public class AuditController(
    IAuditService auditService,
    FleetLedgerDbContext? dbContext = null,
    IBankReconciliationService? reconService = null) : ControllerBase
{
    private readonly IAuditService _auditService = auditService;
    private readonly FleetLedgerDbContext? _dbContext = dbContext;
    private readonly IBankReconciliationService? _reconService = reconService;
    private static readonly JsonSerializerOptions _caseInsensitiveJsonOptions = new() { PropertyNameCaseInsensitive = true };

    private static DateTime? NormalizeToDate(DateTime? dt)
        => dt.HasValue && dt.Value.TimeOfDay == TimeSpan.Zero
            ? dt.Value.Date.AddDays(1).AddTicks(-1)
            : dt;

    [HttpGet]
    public async Task<IActionResult> GetLogs(
        [FromQuery] string? action = null,
        [FromQuery] string? entity = null,
        [FromQuery] string? user = null,
        [FromQuery] string? outcome = null,
        [FromQuery] string? searchTerm = null,
        [FromQuery] DateTime? fromDate = null,
        [FromQuery] DateTime? toDate = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50,
        [FromQuery] string? category = null,
        [FromQuery] string? severity = null,
        [FromQuery] string? presetGroup = null)
    {
        string? role = User?.FindFirstValue(ClaimTypes.Role);
        if (!string.IsNullOrWhiteSpace(role) && !RolePermissions.CanViewAudit(role))
            return StatusCode(403, new { success = false, message = "You do not have permission to view the audit trail." });

        var filter = new AuditFilterDto
        {
            Action = action,
            EntityType = string.IsNullOrWhiteSpace(entity) ? null : entity.Trim(),
            PerformedBy = string.IsNullOrWhiteSpace(user) ? null : user.Trim(),
            Outcome = outcome,
            SearchTerm = searchTerm,
            FromDate = fromDate?.Date,
            ToDate = NormalizeToDate(toDate),
            Category = string.IsNullOrWhiteSpace(category) ? null : category.Trim(),
            Severity = string.IsNullOrWhiteSpace(severity) ? null : severity.Trim(),
            PresetGroup = string.IsNullOrWhiteSpace(presetGroup) ? null : presetGroup.Trim(),
            PageNumber = Math.Max(1, page),
            PageSize = Math.Clamp(pageSize, 1, 100)
        };

        var result = await _auditService.GetAuditLogsAsync(filter);
        return Ok(new PagedAuditResultDto(
            [.. result.Items.Select(RedactAuditItem)],
            result.PageNumber,
            result.PageSize,
            result.TotalCount,
            (int)Math.Ceiling(result.TotalCount / (double)result.PageSize)
        ));
    }

    /// <summary>
    /// Retrieves record-specific audit history for an individual entity (e.g. Driver, Vehicle, Expense).
    /// Redacts sensitive security fields before returning.
    /// </summary>
    [HttpGet("record")]
    public async Task<IActionResult> GetRecordAuditHistory(
        [FromQuery] string entity,
        [FromQuery] string entityId)
    {
        if (string.IsNullOrWhiteSpace(entity) || string.IsNullOrWhiteSpace(entityId))
            return BadRequest(new { success = false, message = "Both entity and entityId are required." });

        var filter = new AuditFilterDto
        {
            EntityType = entity.Trim(),
            SearchTerm = entityId.Trim(),
            PageNumber = 1,
            PageSize = 100
        };

        var result = await _auditService.GetAuditLogsAsync(filter);
        var matchingItems = result.Items
            .Where(a => string.Equals(a.Entity, entity.Trim(), StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(a.EntityId, entityId.Trim(), StringComparison.OrdinalIgnoreCase))
            .Select(RedactAuditItem)
            .ToList();

        return Ok(matchingItems);
    }

    /// <summary>
    /// Computes grounded audit KPI metrics for the selected time window.
    /// </summary>
    [HttpGet("summary")]
    public async Task<IActionResult> GetAuditSummary(
        [FromQuery] DateTime? fromDate = null,
        [FromQuery] DateTime? toDate = null,
        [FromQuery] string? user = null,
        [FromQuery] string? entity = null)
    {
        var filter = new AuditFilterDto
        {
            FromDate = fromDate?.Date,
            ToDate = NormalizeToDate(toDate),
            PerformedBy = string.IsNullOrWhiteSpace(user) ? null : user.Trim(),
            EntityType = string.IsNullOrWhiteSpace(entity) ? null : entity.Trim(),
            PageNumber = 1,
            PageSize = 5000
        };

        var result = await _auditService.GetAuditLogsAsync(filter);
        var logs = result.Items.ToList();

        int totalCount = result.TotalCount;
        int successfulMutations = logs.Count(l => l.Outcome == "Success");
        int authorizationDenials = logs.Count(l => l.Outcome == "Denied");
        int failedOperations = logs.Count(l => l.Outcome == "Failed");
        int criticalAndWarnings = logs.Count(l => FleetLedger.Infrastructure.Services.AuditService.MatchesPresetGroup(l, "critical_warnings"));
        int financialAndLoans = logs.Count(l => FleetLedger.Infrastructure.Services.AuditService.MatchesPresetGroup(l, "financial_loans"));
        int shiftsHolidaysAndFleet = logs.Count(l => FleetLedger.Infrastructure.Services.AuditService.MatchesPresetGroup(l, "shifts_holidays_fleet"));

        return Ok(new AuditSummaryResultDto(
            totalCount,
            successfulMutations,
            authorizationDenials,
            failedOperations,
            criticalAndWarnings,
            financialAndLoans,
            shiftsHolidaysAndFleet
        ));
    }

    /// <summary>TASK-11: Export full audit trail as a downloadable CSV file. Controlled by permission.</summary>
    [HttpGet("export")]
    public async Task<IActionResult> ExportCsv(
        [FromQuery] string? action = null,
        [FromQuery] string? entity = null,
        [FromQuery] string? user = null,
        [FromQuery] DateTime? fromDate = null,
        [FromQuery] DateTime? toDate = null,
        [FromQuery] string? entityType = null,
        [FromQuery] DateTime? dateFrom = null,
        [FromQuery] DateTime? dateTo = null,
        [FromQuery] string? category = null,
        [FromQuery] string? severity = null,
        [FromQuery] string? presetGroup = null)
    {
        string? role = User.FindFirstValue(ClaimTypes.Role);
        if (!RolePermissions.CanExportAudit(role))
        {
            await _auditService.LogAsync(
                action: "AuthorizationDenied",
                entity: "Audit",
                entityId: "Export",
                oldValue: null,
                newValue: null,
                description: $"User '{User.Identity?.Name}' with role '{role}' was denied permission to export the audit trail.",
                performedBy: User.Identity?.Name ?? "System");

            return StatusCode(403, new { message = "You do not have permission to export the audit trail." });
        }

        string? resolvedEntity = !string.IsNullOrWhiteSpace(entity) ? entity.Trim() : entityType?.Trim();
        string? resolvedUser = string.IsNullOrWhiteSpace(user) ? null : user.Trim();
        DateTime? resolvedFrom = (fromDate ?? dateFrom)?.Date;
        DateTime? resolvedTo = NormalizeToDate(toDate ?? dateTo);

        // Fetch logs with a bounded page size for export
        var filter = new AuditFilterDto
        {
            Action = action,
            EntityType = resolvedEntity,
            PerformedBy = resolvedUser,
            FromDate = resolvedFrom,
            ToDate = resolvedTo,
            Category = string.IsNullOrWhiteSpace(category) ? null : category.Trim(),
            Severity = string.IsNullOrWhiteSpace(severity) ? null : severity.Trim(),
            PresetGroup = string.IsNullOrWhiteSpace(presetGroup) ? null : presetGroup.Trim(),
            PageNumber = 1,
            PageSize = 10_000
        };

        var result = await _auditService.GetAuditLogsAsync(filter);

        var sb = new StringBuilder();
        sb.AppendLine("Category,Severity,SubjectTag,Timestamp,Action,Entity Type,Entity ID,CorrelationId,Performed By,Actor Role,Source,Outcome,Summary,Description,Previous Value,New Value");

        foreach (var log in result.Items)
        {
            var redacted = RedactAuditItem(log);
            sb.AppendLine(string.Join(",",
                $"\"{EscapeCsv(redacted.Category)}\"",
                $"\"{EscapeCsv(redacted.Severity)}\"",
                $"\"{EscapeCsv(redacted.SubjectTag)}\"",
                $"\"{redacted.Timestamp:yyyy-MM-dd HH:mm:ss}\"",
                $"\"{EscapeCsv(redacted.Action)}\"",
                $"\"{EscapeCsv(redacted.Entity)}\"",
                $"\"{EscapeCsv(redacted.EntityId?.ToString() ?? "")}\"",
                $"\"{EscapeCsv(redacted.CorrelationId)}\"",
                $"\"{EscapeCsv(redacted.PerformedBy)}\"",
                $"\"{EscapeCsv(redacted.ActorRole)}\"",
                $"\"{EscapeCsv(redacted.Source)}\"",
                $"\"{EscapeCsv(redacted.Outcome)}\"",
                $"\"{EscapeCsv(redacted.Summary)}\"",
                $"\"{EscapeCsv(redacted.Description)}\"",
                $"\"{EscapeCsv(redacted.PreviousValue)}\"",
                $"\"{EscapeCsv(redacted.NewValue)}\""
            ));
        }

        await _auditService.LogAsync(
            action: "AuditExported",
            entity: "Audit",
            entityId: "CSV",
            oldValue: null,
            newValue: $"{result.Items.Count} records exported",
            description: $"Audit trail exported by user '{User.Identity?.Name}'.",
            performedBy: User.Identity?.Name ?? "System");

        var bytes = Encoding.UTF8.GetBytes(sb.ToString());
        var filename = $"audit-trail-{DateTime.Now:yyyyMMdd-HHmm}.csv";
        return File(bytes, "text/csv", filename);
    }

    private static AuditLogEntryDto RedactAuditItem(AuditLogEntryDto item)
    {
        return new AuditLogEntryDto
        {
            Id = item.Id,
            Timestamp = item.Timestamp,
            Action = item.Action,
            Entity = item.Entity,
            EntityId = item.EntityId,
            PerformedBy = item.PerformedBy,
            ActorRole = item.ActorRole,
            Source = item.Source,
            Category = item.Category,
            Severity = item.Severity,
            SubjectTag = item.SubjectTag,
            Summary = RedactSecrets(item.Summary) ?? string.Empty,
            CorrelationId = item.CorrelationId,
            Description = RedactSecrets(item.Description),
            PreviousValue = RedactSecrets(item.PreviousValue),
            NewValue = RedactSecrets(item.NewValue),
            MetadataJson = RedactSecrets(item.MetadataJson),
            Outcome = item.Outcome
        };
    }

    private static string? RedactSecrets(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return text;
        if (text.Contains("Password", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Salt", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Token", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Secret", StringComparison.OrdinalIgnoreCase))
        {
            return "[REDACTED SECURITY SENSITIVE DATA]";
        }
        return text;
    }

    private static string EscapeCsv(string? value)
        => (value ?? string.Empty).Replace("\"", "\"\"").Replace("\r", " ").Replace("\n", " ");

    [HttpGet("webhooks")]
    [Authorize]
    public async Task<IActionResult> GetWebhookLogs(
        [FromQuery] string? outcome = null,
        [FromQuery] string? channel = null,
        [FromQuery] int limit = 100)
    {
        string? role = User?.FindFirstValue(ClaimTypes.Role);
        if (!string.IsNullOrWhiteSpace(role) && !RolePermissions.CanViewAudit(role))
            return StatusCode(403, new { success = false, message = "You do not have permission to view webhook logs." });

        if (_dbContext == null) return Ok(Array.Empty<object>());
        var query = _dbContext.WebhookAuditLogs.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(outcome))
            query = query.Where(w => w.Outcome == outcome.Trim());
        if (!string.IsNullOrWhiteSpace(channel))
            query = query.Where(w => w.SourceChannel == channel.Trim());

        var items = await query
            .OrderByDescending(w => w.CreatedAt)
            .Take(Math.Clamp(limit, 1, 250))
            .Select(w => new
            {
                w.Id,
                w.CreatedAt,
                w.SourceChannel,
                w.Endpoint,
                w.EventType,
                w.ExternalTransactionId,
                w.HttpStatusCode,
                w.Outcome,
                w.ErrorMessage,
                w.ElapsedMs,
                w.RemoteIp,
                w.RawPayload
            })
            .ToListAsync();

        return Ok(items);
    }

    [HttpPost("webhooks/{id}/replay")]
    [RequirePermission("financial.reconcile")]
    public async Task<IActionResult> ReplayWebhook(int id)
    {
        if (_dbContext == null || _reconService == null)
            return BadRequest(new { success = false, message = "Webhook replay service unavailable." });

        var log = await _dbContext.WebhookAuditLogs.AsNoTracking().FirstOrDefaultAsync(w => w.Id == id);
        if (log == null)
            return NotFound(new { success = false, message = "Webhook log entry not found." });

        if (log.HttpStatusCode == 401 ||
            (!string.IsNullOrWhiteSpace(log.ErrorMessage) &&
             (log.ErrorMessage.Contains("signature", StringComparison.OrdinalIgnoreCase) ||
              log.ErrorMessage.Contains("secret", StringComparison.OrdinalIgnoreCase) ||
              log.ErrorMessage.Contains("allowlisted", StringComparison.OrdinalIgnoreCase))))
        {
            await _auditService.LogAsync(
                "WebhookReplayBlocked",
                "WebhookAuditLog",
                log.Id.ToString(),
                $"HTTP {log.HttpStatusCode} ({log.Outcome})",
                "Blocked",
                $"Blocked replay of unauthenticated/rejected webhook #{log.Id}.",
                User.Identity?.Name ?? "System");
            return BadRequest(new { success = false, message = "Cannot replay a webhook that failed authentication (401)." });
        }

        string actor = User.Identity?.Name ?? "System";
        var sw = Stopwatch.StartNew();
        try
        {
            if (string.Equals(log.EventType, "Reversal", StringComparison.OrdinalIgnoreCase))
            {
                var req = JsonSerializer.Deserialize<WebhookReversalRequestDto>(log.RawPayload, _caseInsensitiveJsonOptions);
                if (req == null) return BadRequest(new { success = false, message = "Invalid reversal payload." });
                var res = await _reconService.ProcessWebhookReversalAsync(req);
                sw.Stop();
                int statusCode = res.Success ? 200 : 404;

                _dbContext.WebhookAuditLogs.Add(new Domain.Entities.WebhookAuditLog
                {
                    CreatedAt = DateTime.UtcNow,
                    SourceChannel = log.SourceChannel,
                    Endpoint = $"{log.Endpoint} [REPLAY:{log.Id}]",
                    EventType = log.EventType,
                    ExternalTransactionId = log.ExternalTransactionId,
                    HttpStatusCode = statusCode,
                    Outcome = res.Outcome,
                    ErrorMessage = res.Success ? null : res.Message,
                    RawPayload = log.RawPayload,
                    ElapsedMs = sw.ElapsedMilliseconds,
                    RemoteIp = HttpContext?.Connection?.RemoteIpAddress?.ToString()
                });
                await _dbContext.SaveChangesAsync();

                await _auditService.LogAsync(
                    "WebhookReplayed",
                    "WebhookAuditLog",
                    log.Id.ToString(),
                    $"{log.Outcome} (HTTP {log.HttpStatusCode})",
                    $"{res.Outcome} (HTTP {statusCode})",
                    $"Replayed reversal webhook #{log.Id} ({log.ExternalTransactionId}).",
                    actor);

                return Ok(new { success = res.Success, outcome = res.Outcome, message = res.Message });
            }
            else
            {
                var req = JsonSerializer.Deserialize<IncomingBankPaymentRequest>(log.RawPayload, _caseInsensitiveJsonOptions);
                if (req == null) return BadRequest(new { success = false, message = "Invalid payment payload." });
                var res = await _reconService.ProcessIncomingBankPaymentAsync(req);
                sw.Stop();
                string replayOutcome = string.Equals(res.Message, "Transaction reference already processed.", StringComparison.OrdinalIgnoreCase)
                    ? "DuplicateIgnored"
                    : "Created";

                _dbContext.WebhookAuditLogs.Add(new Domain.Entities.WebhookAuditLog
                {
                    CreatedAt = DateTime.UtcNow,
                    SourceChannel = log.SourceChannel,
                    Endpoint = $"{log.Endpoint} [REPLAY:{log.Id}]",
                    EventType = log.EventType,
                    ExternalTransactionId = log.ExternalTransactionId,
                    HttpStatusCode = 200,
                    Outcome = replayOutcome,
                    ErrorMessage = null,
                    RawPayload = log.RawPayload,
                    ElapsedMs = sw.ElapsedMilliseconds,
                    RemoteIp = HttpContext?.Connection?.RemoteIpAddress?.ToString()
                });
                await _dbContext.SaveChangesAsync();

                await _auditService.LogAsync(
                    "WebhookReplayed",
                    "WebhookAuditLog",
                    log.Id.ToString(),
                    $"{log.Outcome} (HTTP {log.HttpStatusCode})",
                    $"{replayOutcome} (HTTP 200)",
                    $"Replayed payment webhook #{log.Id} ({log.ExternalTransactionId}).",
                    actor);

                return Ok(new { success = true, outcome = replayOutcome, result = res });
            }
        }
        catch (Exception ex)
        {
            sw.Stop();
            _dbContext.WebhookAuditLogs.Add(new Domain.Entities.WebhookAuditLog
            {
                CreatedAt = DateTime.UtcNow,
                SourceChannel = log.SourceChannel,
                Endpoint = $"{log.Endpoint} [REPLAY:{log.Id}]",
                EventType = log.EventType,
                ExternalTransactionId = log.ExternalTransactionId,
                HttpStatusCode = 400,
                Outcome = "Failed",
                ErrorMessage = ex.Message,
                RawPayload = log.RawPayload,
                ElapsedMs = sw.ElapsedMilliseconds,
                RemoteIp = HttpContext?.Connection?.RemoteIpAddress?.ToString()
            });
            await _dbContext.SaveChangesAsync();

            await _auditService.LogAsync(
                "WebhookReplayed",
                "WebhookAuditLog",
                log.Id.ToString(),
                $"{log.Outcome} (HTTP {log.HttpStatusCode})",
                "Failed (HTTP 400)",
                $"Replay of webhook #{log.Id} failed: {ex.Message}",
                actor);

            return BadRequest(new { success = false, message = ex.Message });
        }
    }
}
