using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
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
    IConfiguration configuration,
    IWebHostEnvironment? environment = null,
    IFleetPushService? pushService = null) : ControllerBase
{
    private readonly IBankReconciliationService _reconService = reconService;
    private readonly FleetLedgerDbContext _dbContext = dbContext;
    private readonly IConfiguration _configuration = configuration;
    private readonly IWebHostEnvironment? _environment = environment;
    private readonly IFleetPushService? _pushService = pushService;

    private async Task NotifyBankReconChangedAsync()
    {
        if (_pushService == null) return;
        try
        {
            await _pushService.PushBankReconUpdateAsync();
            await _pushService.PushRemittanceUpdateAsync();
            await _pushService.PushDashboardUpdateAsync();
        }
        catch { /* Best-effort realtime push */ }
    }
    private static readonly JsonSerializerOptions WebhookJsonOptions = new() { PropertyNameCaseInsensitive = true };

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
            await NotifyBankReconChangedAsync();
            return Ok(new { success = true, bankTransactionId = txId });
        }
        catch (System.Exception ex)
        {
            return BadRequest(new { success = false, message = ex.Message });
        }
    }

    [HttpPost("webhook")]
    [AllowAnonymous]
    public async Task<IActionResult> BankWebhook()
    {
        var sw = Stopwatch.StartNew();
        string rawPayload = await ReadRawBodyAsync();
        string? remoteIp = HttpContext?.Connection?.RemoteIpAddress?.ToString();

        if (!IsWebhookAuthorized(rawPayload, out string? authError))
        {
            sw.Stop();
            await LogWebhookAuditAsync("Bank", "/api/bank-recon/webhook", "Payment", null, 401, "Failed", rawPayload, authError, sw.ElapsedMilliseconds, remoteIp);
            return Unauthorized(new { success = false, message = authError });
        }

        IncomingBankPaymentRequest? request;
        try
        {
            request = JsonSerializer.Deserialize<IncomingBankPaymentRequest>(rawPayload, WebhookJsonOptions);
        }
        catch (JsonException jex)
        {
            sw.Stop();
            await LogWebhookAuditAsync("Bank", "/api/bank-recon/webhook", "Payment", null, 400, "Failed", rawPayload, $"Malformed JSON payload: {jex.Message}", sw.ElapsedMilliseconds, remoteIp);
            return BadRequest(new { success = false, message = "Malformed JSON payload." });
        }

        if (request == null)
        {
            sw.Stop();
            await LogWebhookAuditAsync("Bank", "/api/bank-recon/webhook", "Payment", null, 400, "Failed", rawPayload, "Empty webhook payload.", sw.ElapsedMilliseconds, remoteIp);
            return BadRequest(new { success = false, message = "Empty webhook payload." });
        }

        string channel = !string.IsNullOrWhiteSpace(request.SourceChannel)
            ? request.SourceChannel.Trim()
            : (!string.IsNullOrWhiteSpace(request.BankName) ? request.BankName.Trim() : "Bank");

        try
        {
            var result = await _reconService.ProcessIncomingBankPaymentAsync(request);
            sw.Stop();
            string outcome = string.Equals(result.Message, "Transaction reference already processed.", StringComparison.OrdinalIgnoreCase)
                ? "DuplicateIgnored"
                : "Created";
            await LogWebhookAuditAsync(channel, "/api/bank-recon/webhook", "Payment", request.Reference, 200, outcome, rawPayload, null, sw.ElapsedMilliseconds, remoteIp);
            if (outcome == "Created") await NotifyBankReconChangedAsync();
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
    public async Task<IActionResult> WebhookReversal()
    {
        var sw = Stopwatch.StartNew();
        string rawPayload = await ReadRawBodyAsync();
        string? remoteIp = HttpContext?.Connection?.RemoteIpAddress?.ToString();

        if (!IsWebhookAuthorized(rawPayload, out string? authError))
        {
            sw.Stop();
            await LogWebhookAuditAsync("Bank", "/api/bank-recon/webhook/reversal", "Reversal", null, 401, "Failed", rawPayload, authError, sw.ElapsedMilliseconds, remoteIp);
            return Unauthorized(new { success = false, message = authError });
        }

        WebhookReversalRequestDto? request;
        try
        {
            request = JsonSerializer.Deserialize<WebhookReversalRequestDto>(rawPayload, WebhookJsonOptions);
        }
        catch (JsonException jex)
        {
            sw.Stop();
            await LogWebhookAuditAsync("Bank", "/api/bank-recon/webhook/reversal", "Reversal", null, 400, "Failed", rawPayload, $"Malformed JSON payload: {jex.Message}", sw.ElapsedMilliseconds, remoteIp);
            return BadRequest(new { success = false, message = "Malformed JSON payload." });
        }

        if (request == null)
        {
            sw.Stop();
            await LogWebhookAuditAsync("Bank", "/api/bank-recon/webhook/reversal", "Reversal", null, 400, "Failed", rawPayload, "Empty reversal webhook payload.", sw.ElapsedMilliseconds, remoteIp);
            return BadRequest(new { success = false, message = "Empty reversal webhook payload." });
        }

        string channel = string.IsNullOrWhiteSpace(request.SourceChannel) ? "Bank" : request.SourceChannel.Trim();

        try
        {
            var result = await _reconService.ProcessWebhookReversalAsync(request);
            sw.Stop();
            int statusCode = result.Success ? 200 : 404;
            await LogWebhookAuditAsync(channel, "/api/bank-recon/webhook/reversal", "Reversal", request.ExternalTransactionId, statusCode, result.Outcome, rawPayload, result.Success ? null : result.Message, sw.ElapsedMilliseconds, remoteIp);
            if (result.Success) await NotifyBankReconChangedAsync();
            return result.Success ? Ok(result) : NotFound(result);
        }
        catch (System.Exception ex)
        {
            sw.Stop();
            await LogWebhookAuditAsync(channel, "/api/bank-recon/webhook/reversal", "Reversal", request.ExternalTransactionId, 400, "Failed", rawPayload, ex.Message, sw.ElapsedMilliseconds, remoteIp);
            return BadRequest(new { success = false, message = ex.Message });
        }
    }

    private async Task<string> ReadRawBodyAsync()
    {
        if (Request?.Body == null)
            return string.Empty;

        if (Request.Body.CanSeek)
            Request.Body.Position = 0;

        using var reader = new StreamReader(Request.Body, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        return await reader.ReadToEndAsync();
    }

    private bool IsWebhookAuthorized(string rawPayload, out string? error)
    {
        error = null;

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

        var expectedSecret = _configuration["WebhookSettings:SharedSecret"];
        if (string.IsNullOrWhiteSpace(expectedSecret))
        {
            bool allowDevUnsigned = _environment?.IsDevelopment() == true &&
                bool.TryParse(_configuration["WebhookSettings:AllowUnsignedInDevelopment"], out bool flag) && flag;
            if (allowDevUnsigned)
                return true;

            error = "Webhook shared secret is not configured.";
            return false;
        }

        var providedSig = Request?.Headers["X-Webhook-Signature"].FirstOrDefault()
            ?? Request?.Headers["X-Signature"].FirstOrDefault();

        if (string.IsNullOrWhiteSpace(providedSig))
        {
            error = "Missing webhook HMAC signature header.";
            return false;
        }

        string signaturePayload = rawPayload ?? string.Empty;
        var timestampHeader = Request?.Headers["X-Webhook-Timestamp"].FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(timestampHeader))
        {
            if (!long.TryParse(timestampHeader, out long unixSeconds))
            {
                error = "Invalid webhook timestamp header.";
                return false;
            }

            var drift = Math.Abs((DateTimeOffset.UtcNow - DateTimeOffset.FromUnixTimeSeconds(unixSeconds)).TotalSeconds);
            if (drift > 300)
            {
                error = "Webhook timestamp outside allowed skew window.";
                return false;
            }

            signaturePayload = $"{timestampHeader}.{signaturePayload}";
        }

        string cleanSig = providedSig.Trim();
        if (cleanSig.StartsWith("sha256=", StringComparison.OrdinalIgnoreCase))
        {
            cleanSig = cleanSig["sha256=".Length..];
        }

        byte[] keyBytes = Encoding.UTF8.GetBytes(expectedSecret);
        byte[] payloadBytes = Encoding.UTF8.GetBytes(signaturePayload);
        byte[] expectedMac = HMACSHA256.HashData(keyBytes, payloadBytes);

        byte[]? providedMac = null;
        if (cleanSig.Length == 64 && cleanSig.All(Uri.IsHexDigit))
        {
            providedMac = Convert.FromHexString(cleanSig);
        }
        else
        {
            try
            {
                providedMac = Convert.FromBase64String(cleanSig);
            }
            catch (FormatException)
            {
                providedMac = null;
            }
        }

        if (providedMac == null || providedMac.Length != expectedMac.Length ||
            !CryptographicOperations.FixedTimeEquals(providedMac, expectedMac))
        {
            error = "Invalid webhook HMAC-SHA256 signature.";
            return false;
        }

        return true;
    }

    [HttpGet("import-template")]
    public IActionResult DownloadImportTemplate()
    {
        // Blank CSV template with headers + 1 sample row only (never exports live DB data)
        const string templateCsv =
            "Date,Depositor / Description,Reference,Credit (KES),Debit (KES),Balance (KES)\r\n" +
            "2026-12-18,MPESA DEPOSIT SAMPLE DRIVER,TKA982341,18000.00,,18000.00\r\n";
        var bytes = Encoding.UTF8.GetBytes(templateCsv);
        return File(bytes, "text/csv; charset=utf-8", "FleetLedger_BankStatement_Template.csv");
    }

    [HttpPost("import-statement/preview")]
    [RequirePermission("financial.reconcile")]
    [RequestSizeLimit(10_485_760)]
    public async Task<IActionResult> PreviewStatementImport(
        [FromForm] IFormFile? file,
        [FromForm] string? sourceChannel = "Bank",
        [FromForm] string? bankName = null)
    {
        var validationError = ValidateStatementFile(file);
        if (validationError != null) return validationError;

        try
        {
            await using var stream = file!.OpenReadStream();
            var preview = await _reconService.PreviewStatementUploadAsync(
                stream,
                file.FileName,
                string.IsNullOrWhiteSpace(sourceChannel) ? "Bank" : sourceChannel.Trim(),
                string.IsNullOrWhiteSpace(bankName) ? (string.IsNullOrWhiteSpace(sourceChannel) ? "Bank" : sourceChannel.Trim()) : bankName.Trim(),
                HttpContext.RequestAborted);
            return Ok(preview);
        }
        catch (Exception ex)
        {
            return BadRequest(new { success = false, message = ex.Message });
        }
    }

    [HttpPost("import-statement/commit")]
    [RequirePermission("financial.reconcile")]
    [RequestSizeLimit(10_485_760)]
    public async Task<IActionResult> CommitStatementImport(
        [FromForm] IFormFile? file,
        [FromForm] string? sourceChannel = "Bank",
        [FromForm] string? bankName = null)
    {
        var validationError = ValidateStatementFile(file);
        if (validationError != null) return validationError;

        try
        {
            var actor = User?.Identity?.Name ?? "Owner";
            await using var stream = file!.OpenReadStream();
            var result = await _reconService.CommitStatementUploadAsync(
                stream,
                file.FileName,
                string.IsNullOrWhiteSpace(sourceChannel) ? "Bank" : sourceChannel.Trim(),
                string.IsNullOrWhiteSpace(bankName) ? (string.IsNullOrWhiteSpace(sourceChannel) ? "Bank" : sourceChannel.Trim()) : bankName.Trim(),
                actor,
                HttpContext.RequestAborted);
            await NotifyBankReconChangedAsync();
            return Ok(result);
        }
        catch (Exception ex)
        {
            return BadRequest(new { success = false, message = ex.Message });
        }
    }

    private static BadRequestObjectResult? ValidateStatementFile(IFormFile? file)
    {
        if (file == null || file.Length == 0)
            return new BadRequestObjectResult(new { success = false, message = "Please select a non-empty .csv or .xlsx bank statement file." });

        if (file.Length > 10_485_760)
            return new BadRequestObjectResult(new { success = false, message = "Statement file exceeds the 10 MB upload limit." });

        var ext = Path.GetExtension(file.FileName ?? string.Empty).ToLowerInvariant();
        if (ext is not (".csv" or ".xlsx" or ".xlsm"))
            return new BadRequestObjectResult(new { success = false, message = "Only .csv and .xlsx/.xlsm bank statement files are supported." });

        return null;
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
