using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Web.Security;

namespace FleetLedger.Web.Controllers.Api;

[ApiController]
[Authorize]
[RequirePermission("financial.view", "financial.reconcile")]
[Route("api/bank-recon")]
public class BankReconController(
    IBankReconciliationService reconService,
    FleetLedgerDbContext dbContext,
    IConfiguration configuration) : ControllerBase
{
    private readonly IBankReconciliationService _reconService = reconService;
    private readonly FleetLedgerDbContext _dbContext = dbContext;
    private readonly IConfiguration _configuration = configuration;

    [HttpGet("transactions")]
    public async Task<IActionResult> GetTransactions(
        [FromQuery] BankTransactionStatus? status = null,
        [FromQuery] string? searchTerm = null,
        [FromQuery] System.DateTime? startDate = null,
        [FromQuery] System.DateTime? endDate = null)
    {
        var items = await _reconService.GetQueueItemsAsync(status, searchTerm, startDate, endDate);
        return Ok(items);
    }

    [HttpGet("export")]
    public async Task<IActionResult> ExportTransactions(
        [FromQuery] BankTransactionStatus? status = null,
        [FromQuery] string? searchTerm = null,
        [FromQuery] System.DateTime? startDate = null,
        [FromQuery] System.DateTime? endDate = null)
    {
        var items = await _reconService.GetQueueItemsAsync(status, searchTerm, startDate, endDate);
        var csv = new System.Text.StringBuilder();
        csv.AppendLine("Transaction Date,Time,Amount (KES),Depositor Name,Bank,Driver,Vehicle,Status,Matching Method,Allocation Status,Review Reason,External Reference");
        foreach (var t in items)
        {
            var depositor = !string.IsNullOrWhiteSpace(t.NormalizedDepositorName) ? t.NormalizedDepositorName : (!string.IsNullOrWhiteSpace(t.OriginalDepositorName) ? t.OriginalDepositorName : "-");
            csv.AppendLine($"\"{t.TransactionDate:yyyy-MM-dd}\",\"{t.TransactionTime}\",{t.Amount},\"{depositor}\",\"{t.BankName}\",\"{t.MatchedDriverName ?? "-"}\",\"{t.MatchedVehicleRegistration ?? "-"}\",\"{t.Status}\",\"{t.MatchingMethod ?? "-"}\",\"{t.AllocationStatus ?? "-"}\",\"{t.ReviewReason}\",\"{t.ExternalTransactionReference ?? "-"}\"");
        }
        var bytes = System.Text.Encoding.UTF8.GetBytes(csv.ToString());
        return File(bytes, "text/csv", $"FleetLedger_BankStatements_{System.DateTime.UtcNow:yyyyMMdd_HHmmss}.csv");
    }

    [HttpGet("summary")]
    public async Task<IActionResult> GetSummary()
    {
        var summary = await _reconService.GetSummaryAsync();
        return Ok(summary);
    }

    [HttpPost("confirm/{id}")]
    [RequirePermission("financial.reconcile")]
    public async Task<IActionResult> Confirm(int id)
    {
        try
        {
            var payment = await _reconService.ConfirmTransactionAsync(id);
            return Ok(new { success = true, paymentId = payment.Id });
        }
        catch (System.Exception ex)
        {
            return BadRequest(new { success = false, message = ex.Message });
        }
    }

    [HttpPost("manual-correction")]
    [RequirePermission("financial.reconcile")]
    public async Task<IActionResult> ApplyCorrection([FromBody] ManualCorrectionDto dto)
    {
        try
        {
            await _reconService.ApplyManualCorrectionAsync(dto);
            return Ok(new { success = true });
        }
        catch (System.Exception ex)
        {
            return BadRequest(new { success = false, message = ex.Message });
        }
    }

    [Authorize(Roles = "Owner,Admin")]
    [RequirePermission("financial.reconcile")]
    [HttpPost("route-deposit")]
    public async Task<IActionResult> RouteDeposit([FromBody] RouteBankDepositDto dto)
    {
        try
        {
            var actor = User?.Identity?.Name ?? dto.OverriddenBy;
            var result = await _reconService.RouteDepositAsync(dto with { OverriddenBy = actor });
            return Ok(result);
        }
        catch (System.Exception ex)
        {
            return BadRequest(new { success = false, message = ex.Message });
        }
    }

    [HttpPost("api-payment")]
    [RequirePermission("financial.reconcile")]
    public async Task<IActionResult> ProcessApiPayment([FromBody] IncomingBankPaymentRequest request)
    {
        try
        {
            var result = await _reconService.ProcessIncomingBankPaymentAsync(request);
            return Ok(result);
        }
        catch (System.Exception ex)
        {
            return BadRequest(new { success = false, message = ex.Message });
        }
    }

    [HttpPost("manual-receipt")]
    [RequirePermission("financial.reconcile", "financial.remittance")]
    public async Task<IActionResult> RecordManualReceipt([FromBody] ManualCashMpesaReceiptDto dto)
    {
        try
        {
            var txId = await _reconService.RecordManualReceiptAsync(dto);
            return Ok(new { success = true, bankTransactionId = txId });
        }
        catch (System.Exception ex)
        {
            return BadRequest(new { success = false, message = ex.Message });
        }
    }

    [HttpPost("webhook")]
    [AllowAnonymous]
    public async Task<IActionResult> BankWebhook([FromBody] IncomingBankPaymentRequest request)
    {
        var sw = Stopwatch.StartNew();
        string rawPayload = JsonSerializer.Serialize(request);
        string channel = !string.IsNullOrWhiteSpace(request.SourceChannel)
            ? request.SourceChannel.Trim()
            : (!string.IsNullOrWhiteSpace(request.BankName) ? request.BankName.Trim() : "Bank");
        string? remoteIp = HttpContext?.Connection?.RemoteIpAddress?.ToString();

        if (!IsWebhookAuthorized(out string? authError))
        {
            sw.Stop();
            await LogWebhookAuditAsync(channel, "/api/bank-recon/webhook", "Payment", request.Reference, 401, "Failed", rawPayload, authError, sw.ElapsedMilliseconds, remoteIp);
            return Unauthorized(new { success = false, message = authError });
        }

        try
        {
            var result = await _reconService.ProcessIncomingBankPaymentAsync(request);
            sw.Stop();
            string outcome = string.Equals(result.Message, "Transaction reference already processed.", StringComparison.OrdinalIgnoreCase)
                ? "DuplicateIgnored"
                : "Created";
            await LogWebhookAuditAsync(channel, "/api/bank-recon/webhook", "Payment", request.Reference, 200, outcome, rawPayload, null, sw.ElapsedMilliseconds, remoteIp);
            return Ok(result);
        }
        catch (System.Exception ex)
        {
            sw.Stop();
            await LogWebhookAuditAsync(channel, "/api/bank-recon/webhook", "Payment", request.Reference, 400, "Failed", rawPayload, ex.Message, sw.ElapsedMilliseconds, remoteIp);
            return BadRequest(new { success = false, message = ex.Message });
        }
    }

    [HttpPost("webhook/reversal")]
    [AllowAnonymous]
    public async Task<IActionResult> WebhookReversal([FromBody] WebhookReversalRequestDto request)
    {
        var sw = Stopwatch.StartNew();
        string rawPayload = request.RawPayload ?? JsonSerializer.Serialize(request);
        string channel = string.IsNullOrWhiteSpace(request.SourceChannel) ? "Bank" : request.SourceChannel.Trim();
        string? remoteIp = HttpContext?.Connection?.RemoteIpAddress?.ToString();

        if (!IsWebhookAuthorized(out string? authError))
        {
            sw.Stop();
            await LogWebhookAuditAsync(channel, "/api/bank-recon/webhook/reversal", "Reversal", request.ExternalTransactionId, 401, "Failed", rawPayload, authError, sw.ElapsedMilliseconds, remoteIp);
            return Unauthorized(new { success = false, message = authError });
        }

        try
        {
            var result = await _reconService.ProcessWebhookReversalAsync(request);
            sw.Stop();
            int statusCode = result.Success ? 200 : 404;
            await LogWebhookAuditAsync(channel, "/api/bank-recon/webhook/reversal", "Reversal", request.ExternalTransactionId, statusCode, result.Outcome, rawPayload, result.Success ? null : result.Message, sw.ElapsedMilliseconds, remoteIp);
            return result.Success ? Ok(result) : NotFound(result);
        }
        catch (System.Exception ex)
        {
            sw.Stop();
            await LogWebhookAuditAsync(channel, "/api/bank-recon/webhook/reversal", "Reversal", request.ExternalTransactionId, 400, "Failed", rawPayload, ex.Message, sw.ElapsedMilliseconds, remoteIp);
            return BadRequest(new { success = false, message = ex.Message });
        }
    }

    private bool IsWebhookAuthorized(out string? error)
    {
        error = null;
        var expectedSecret = _configuration["WebhookSettings:SharedSecret"];
        if (!string.IsNullOrWhiteSpace(expectedSecret))
        {
            var provided = Request?.Headers["X-Webhook-Secret"].FirstOrDefault()
                ?? Request?.Headers["X-Signature"].FirstOrDefault();
            if (!string.Equals(provided, expectedSecret, StringComparison.Ordinal))
            {
                error = "Invalid or missing webhook secret.";
                return false;
            }
        }

        var allowedIps = _configuration["WebhookSettings:AllowedIps"];
        if (!string.IsNullOrWhiteSpace(allowedIps))
        {
            var remoteIp = HttpContext?.Connection?.RemoteIpAddress?.ToString() ?? string.Empty;
            var list = allowedIps.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (!list.Contains(remoteIp, StringComparer.OrdinalIgnoreCase))
            {
                error = $"Webhook IP '{remoteIp}' is not allowlisted.";
                return false;
            }
        }

        return true;
    }

    private async Task LogWebhookAuditAsync(
        string channel,
        string endpoint,
        string eventType,
        string? externalId,
        int statusCode,
        string outcome,
        string rawPayload,
        string? error,
        long elapsedMs,
        string? remoteIp)
    {
        try
        {
            _dbContext.WebhookAuditLogs.Add(new WebhookAuditLog
            {
                SourceChannel = channel,
                Endpoint = endpoint,
                EventType = eventType,
                ExternalTransactionId = externalId,
                HttpStatusCode = statusCode,
                Outcome = outcome,
                RawPayload = rawPayload,
                ErrorMessage = error,
                ElapsedMs = elapsedMs,
                RemoteIp = remoteIp
            });
            await _dbContext.SaveChangesAsync();
        }
        catch
        {
            // Never let audit logging break webhook response
        }
    }
}
