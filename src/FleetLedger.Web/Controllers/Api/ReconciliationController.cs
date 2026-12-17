using System;
using System.IO;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Web.Security;

namespace FleetLedger.Web.Controllers.Api;

[ApiController]
[Authorize]
[Route("api/reconciliation")]
public class ReconciliationController(
    IBankStatementReconciliationService reconService,
    IFleetPushService? pushService = null) : ControllerBase
{
    private readonly IBankStatementReconciliationService _reconService = reconService;
    private readonly IFleetPushService? _pushService = pushService;

    private static readonly string[] AllowedExtensions = [".csv", ".xlsx", ".xlsm"];
    private static readonly JsonSerializerOptions MappingJsonOptions = new() { PropertyNameCaseInsensitive = true };
    private const long MaxFileSizeBytes = 10 * 1024 * 1024; // 10 MB

    private static StatementColumnMappingDto? ParseMappingJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            return JsonSerializer.Deserialize<StatementColumnMappingDto>(json, MappingJsonOptions);
        }
        catch
        {
            return null;
        }
    }

    private BadRequestObjectResult? ValidateUpload(IFormFile? file)
    {
        if (file == null || file.Length == 0)
            return BadRequest(new { success = false, message = "Please select a non-empty CSV or Excel (.xlsx) statement file." });
        if (file.Length > MaxFileSizeBytes)
            return BadRequest(new { success = false, message = "Statement file exceeds the 10 MB size limit." });
        var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
        if (Array.IndexOf(AllowedExtensions, ext) < 0)
            return BadRequest(new { success = false, message = "Unsupported file format. Upload a .csv or .xlsx bank statement." });
        return null;
    }

    [HttpGet("template")]
    [RequirePermission("financial.reconcile", "financial.view")]
    public IActionResult DownloadTemplate([FromQuery] string format = "csv")
    {
        if (!string.IsNullOrWhiteSpace(format) && !string.Equals(format.Trim(), "csv", StringComparison.OrdinalIgnoreCase))
            return BadRequest(new { success = false, message = "Only 'csv' template format is currently supported." });

        var todayEat = FleetLedger.Application.Common.BusinessTime.GetCurrentBusinessDateEat();
        var d1 = todayEat.AddDays(-2).ToString("yyyy-MM-dd");
        var d2 = todayEat.AddDays(-1).ToString("yyyy-MM-dd");
        var d3 = todayEat.ToString("yyyy-MM-dd");

        var csv = new System.Text.StringBuilder();
        csv.AppendLine("TransactionDate,Reference,CounterpartyName,Description,CreditKes,DebitKes,RunningBalanceKes");
        csv.AppendLine($"{d1},MPESA-Q12345,Lorna Njoki,MPESA Paybill Remittance KCB 456B,18000.00,,118000.00");
        csv.AppendLine($"{d2},BNK-CHG-01,Equity Bank,Monthly Account Maintenance Fee,,500.00,117500.00");
        csv.AppendLine($"{d3},MPESA-Q12349,Moses Kiogora,MPESA Deposit Daily Target KAE 245E,18000.00,,135500.00");

        var bytes = System.Text.Encoding.UTF8.GetBytes(csv.ToString());
        return File(bytes, "text/csv; charset=utf-8", "FleetLedger_BankStatement_Template.csv");
    }

    [HttpPost("import/preview")]
    [RequirePermission("financial.reconcile")]
    public async Task<IActionResult> PreviewImport(
        [FromForm] IFormFile? file,
        [FromForm] int? bankAccountId = null,
        [FromForm] string? mappingJson = null)
    {
        var invalid = ValidateUpload(file);
        if (invalid != null) return invalid;

        using var stream = file!.OpenReadStream();
        var mapping = ParseMappingJson(mappingJson);
        var result = await _reconService.PreviewStatementAsync(stream, file.FileName, bankAccountId, mapping);
        if (!result.IsSuccess) return BadRequest(new { success = false, message = result.ErrorMessage });
        return Ok(result.Value);
    }

    [HttpPost("import/commit")]
    [HttpPost("import")]
    [RequirePermission("financial.reconcile")]
    public async Task<IActionResult> CommitImport(
        [FromForm] IFormFile? file,
        [FromForm] int? bankAccountId = null,
        [FromForm] string? mappingJson = null,
        [FromForm] decimal? openingBalanceKes = null,
        [FromForm] decimal? closingBalanceKes = null,
        [FromForm] bool autoMatchHighConfidence = true)
    {
        var invalid = ValidateUpload(file);
        if (invalid != null) return invalid;

        string actorId = User?.FindFirstValue(ClaimTypes.NameIdentifier) ?? User?.Identity?.Name ?? "Owner";
        string actorName = User?.Identity?.Name ?? "Owner";

        using var stream = file!.OpenReadStream();
        var mapping = ParseMappingJson(mappingJson);
        var result = await _reconService.CommitStatementImportAsync(
            stream, file.FileName, bankAccountId, mapping,
            openingBalanceKes, closingBalanceKes, autoMatchHighConfidence,
            actorId, actorName);

        if (!result.IsSuccess) return BadRequest(new { success = false, message = result.ErrorMessage });

        if (_pushService != null)
        {
            await _pushService.PushBankReconUpdateAsync();
            await _pushService.PushRemittanceUpdateAsync();
            await _pushService.PushDashboardUpdateAsync();
        }

        return Ok(result.Value);
    }

    [HttpGet("summary")]
    [RequirePermission("financial.reconcile", "financial.view")]
    public async Task<IActionResult> GetSummary(
        [FromQuery] int? bankAccountId = null,
        [FromQuery] string mode = "daily",
        [FromQuery] DateOnly? date = null,
        [FromQuery] string? month = null,
        [FromQuery] DateOnly? startDate = null,
        [FromQuery] DateOnly? endDate = null,
        [FromQuery] decimal? openingBalanceKes = null,
        [FromQuery] decimal? closingBalanceKes = null)
    {
        var result = await _reconService.GetReconciliationSummaryAsync(
            bankAccountId, mode, date, month, startDate, endDate, openingBalanceKes, closingBalanceKes);
        if (!result.IsSuccess) return BadRequest(new { success = false, message = result.ErrorMessage });
        return Ok(result.Value);
    }

    [HttpPost("lines/{lineId:int}/allocate-fifo")]
    [RequirePermission("financial.reconcile")]
    public async Task<IActionResult> AllocateFifo(int lineId, [FromBody] AllocateStatementLineFifoRequestDto request)
    {
        string actor = User?.Identity?.Name ?? "Owner";
        var result = await _reconService.AllocateLineFifoAsync(lineId, request, actor);
        if (!result.IsSuccess) return BadRequest(new { success = false, message = result.ErrorMessage });

        if (_pushService != null)
        {
            await _pushService.PushBankReconUpdateAsync();
            await _pushService.PushRemittanceUpdateAsync();
            await _pushService.PushDashboardUpdateAsync();
        }

        return Ok(result.Value);
    }

    [HttpPost("lines/{lineId:int}/record-expense")]
    [RequirePermission("financial.reconcile", "financial.expense")]
    public async Task<IActionResult> RecordDebitExpense(int lineId, [FromBody] RecordStatementDebitExpenseRequestDto request)
    {
        string actor = User?.Identity?.Name ?? "Owner";
        var result = await _reconService.RecordDebitAsExpenseAsync(lineId, request, actor);
        if (!result.IsSuccess) return BadRequest(new { success = false, message = result.ErrorMessage });

        if (_pushService != null)
        {
            await _pushService.PushBankReconUpdateAsync();
            await _pushService.PushDashboardUpdateAsync();
        }

        return Ok(result.Value);
    }

    [HttpPost("lines/{lineId:int}/ignore")]
    [RequirePermission("financial.reconcile")]
    public async Task<IActionResult> IgnoreLine(int lineId, [FromBody] IgnoreStatementLineRequestDto request)
    {
        string actor = User?.Identity?.Name ?? "Owner";
        var result = await _reconService.IgnoreLineAsync(lineId, request, actor);
        if (!result.IsSuccess) return BadRequest(new { success = false, message = result.ErrorMessage });
        return Ok(result.Value);
    }

    [HttpPost("lines/{lineId:int}/mark-unallocated")]
    [RequirePermission("financial.reconcile")]
    public async Task<IActionResult> MarkUnallocated(int lineId, [FromBody] IgnoreStatementLineRequestDto? request = null)
    {
        string actor = User?.Identity?.Name ?? "Owner";
        var result = await _reconService.MarkLineUnallocatedAsync(lineId, request?.Reason, actor);
        if (!result.IsSuccess) return BadRequest(new { success = false, message = result.ErrorMessage });
        return Ok(result.Value);
    }

    [HttpPost("monthly/confirm")]
    [Authorize(Roles = "Owner")]
    public async Task<IActionResult> ConfirmMonthly([FromBody] ConfirmMonthlyReconciliationRequestDto request)
    {
        string actorId = User?.FindFirstValue(ClaimTypes.NameIdentifier) ?? User?.Identity?.Name ?? "Owner";
        string actorName = User?.Identity?.Name ?? "Owner";

        var result = await _reconService.ConfirmMonthlyReconciliationAsync(request, actorId, actorName);
        if (!result.IsSuccess) return BadRequest(new { success = false, message = result.ErrorMessage });
        return Ok(result.Value);
    }
}
