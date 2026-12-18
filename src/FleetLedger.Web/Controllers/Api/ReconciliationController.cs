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

    private IActionResult MapError(string? errorMessage)
    {
        if (!string.IsNullOrWhiteSpace(errorMessage) && errorMessage.StartsWith("CONFLICT:", StringComparison.OrdinalIgnoreCase))
            return Conflict(new { success = false, message = errorMessage["CONFLICT:".Length..].Trim() });
        return BadRequest(new { success = false, message = errorMessage ?? "Request failed." });
    }

    private async Task NotifyReconciliationChangedAsync()
    {
        if (_pushService == null) return;
        await _pushService.PushBankReconUpdateAsync();
        await _pushService.PushRemittanceUpdateAsync();
        await _pushService.PushDashboardUpdateAsync();
    }

    [HttpGet("template")]
    [RequirePermission("financial.reconcile", "financial.view")]
    public IActionResult DownloadTemplate([FromQuery] string format = "csv")
    {
        if (!string.IsNullOrWhiteSpace(format) && !string.Equals(format.Trim(), "csv", StringComparison.OrdinalIgnoreCase))
            return BadRequest(new { success = false, message = "Only 'csv' template format is currently supported." });

        var todayEat = FleetLedger.Application.Common.BusinessTime.GetCurrentBusinessDateEat();
        var d1 = todayEat.AddDays(-2).ToString("dd/MM/yyyy");
        var d2 = todayEat.AddDays(-1).ToString("dd/MM/yyyy");
        var d3 = todayEat.ToString("dd/MM/yyyy");

        var csv = new System.Text.StringBuilder();
        csv.AppendLine("Posting Date,Value Date,Bank Reference,Transaction Type,Transaction Details,Debit Amount,Credit Amount,Running Balance");
        csv.AppendLine($"{d1},{d1},FT26001SAMPLE,Mobile Payments,MPESA DEPOSIT JOHN DOE KDX 905Y,,18000.00,118000.00");
        csv.AppendLine($"{d2},{d2},FT26002SAMPLE,Mobile Payments,FUEL AND TYRE REPAIR KDX 905Y,4500.00,,113500.00");
        csv.AppendLine($"{d2},{d2},FT26002SAMPLE,Mobile Payments Charges,Mobile Payments Charges,50.00,,113450.00");
        csv.AppendLine($"{d2},{d2},FT26002SAMPLE,KE Excise Duty,KE Excise Duty,10.00,,113440.00");
        csv.AppendLine($"{d3},{d3},FT26003SAMPLE,Online Access Fee,Online Access Fee,150.00,,113290.00");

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
        if (!result.IsSuccess) return MapError(result.ErrorMessage);
        await NotifyReconciliationChangedAsync();
        return Ok(result.Value);
    }

    [HttpPost("lines/{lineId:int}/record-expense")]
    [RequirePermission("financial.reconcile", "financial.expense")]
    public async Task<IActionResult> RecordDebitExpense(int lineId, [FromBody] RecordStatementDebitExpenseRequestDto request)
    {
        string actor = User?.Identity?.Name ?? "Owner";
        var result = await _reconService.RecordDebitAsExpenseAsync(lineId, request, actor);
        if (!result.IsSuccess) return MapError(result.ErrorMessage);
        await NotifyReconciliationChangedAsync();
        return Ok(result.Value);
    }

    [HttpPost("lines/{lineId:int}/ignore")]
    [RequirePermission("financial.reconcile")]
    public async Task<IActionResult> IgnoreLine(int lineId, [FromBody] IgnoreStatementLineRequestDto request)
    {
        string actor = User?.Identity?.Name ?? "Owner";
        var result = await _reconService.IgnoreLineAsync(lineId, request, actor);
        if (!result.IsSuccess) return MapError(result.ErrorMessage);
        await NotifyReconciliationChangedAsync();
        return Ok(result.Value);
    }

    [HttpPost("lines/{lineId:int}/mark-unallocated")]
    [RequirePermission("financial.reconcile")]
    public async Task<IActionResult> MarkUnallocated(int lineId, [FromBody] IgnoreStatementLineRequestDto? request = null)
    {
        string actor = User?.Identity?.Name ?? "Owner";
        var result = await _reconService.MarkLineUnallocatedAsync(lineId, request?.Reason, actor);
        if (!result.IsSuccess) return MapError(result.ErrorMessage);
        return Ok(result.Value);
    }

    [HttpPost("lines/{lineId:int}/carry-forward")]
    [RequirePermission("financial.reconcile")]
    public async Task<IActionResult> CarryForwardLine(int lineId, [FromBody] CarryForwardStatementLineRequestDto request)
    {
        string actor = User?.Identity?.Name ?? "Owner";
        var result = await _reconService.MarkLineCarryForwardAsync(lineId, request, actor);
        if (!result.IsSuccess) return MapError(result.ErrorMessage);
        await NotifyReconciliationChangedAsync();
        return Ok(result.Value);
    }

    [HttpPost("lines/{lineId:int}/internal-transfer")]
    [RequirePermission("financial.reconcile")]
    public async Task<IActionResult> PostInternalTransfer(int lineId, [FromBody] InternalTransferRequestDto request)
    {
        string actor = User?.Identity?.Name ?? "Owner";
        var result = await _reconService.PostInternalTransferAsync(lineId, request, actor);
        if (!result.IsSuccess) return MapError(result.ErrorMessage);
        await NotifyReconciliationChangedAsync();
        return Ok(result.Value);
    }

    [HttpPost("lines/pair-self-reversing")]
    [RequirePermission("financial.reconcile")]
    public async Task<IActionResult> PairSelfReversing([FromBody] PairSelfReversingRequestDto request)
    {
        string actor = User?.Identity?.Name ?? "Owner";
        var result = await _reconService.PairSelfReversingLinesAsync(request, actor);
        if (!result.IsSuccess) return MapError(result.ErrorMessage);
        await NotifyReconciliationChangedAsync();
        return Ok(result.Value);
    }

    [HttpPost("lines/{lineId:int}/create-entry")]
    [RequirePermission("financial.reconcile", "financial.expense")]
    public async Task<IActionResult> CreateFromBankLine(int lineId, [FromBody] CreateFromBankLineRequestDto request)
    {
        string actor = User?.Identity?.Name ?? "Owner";
        var result = await _reconService.CreateEntryFromBankLineAsync(lineId, request, actor);
        if (!result.IsSuccess) return MapError(result.ErrorMessage);
        await NotifyReconciliationChangedAsync();
        return Ok(result.Value);
    }

    [HttpPost("lines/{lineId:int}/split-loan-repayment")]
    [RequirePermission("financial.reconcile")]
    public async Task<IActionResult> SplitLoanRepayment(int lineId, [FromBody] SplitLoanRepaymentFromBankDto request)
    {
        string actor = User?.Identity?.Name ?? "Owner";
        var result = await _reconService.PostSplitLoanRepaymentAsync(lineId, request, actor);
        if (!result.IsSuccess) return MapError(result.ErrorMessage);
        await NotifyReconciliationChangedAsync();
        return Ok(result.Value);
    }

    [HttpPost("lines/{lineId:int}/apply-surplus")]
    [RequirePermission("financial.reconcile")]
    public async Task<IActionResult> ApplySurplus(int lineId, [FromBody] ApplyStatementSurplusRequestDto request)
    {
        string actor = User?.Identity?.Name ?? "Owner";
        var result = await _reconService.ApplySurplusAsync(lineId, request, actor);
        if (!result.IsSuccess) return MapError(result.ErrorMessage);
        await NotifyReconciliationChangedAsync();
        return Ok(result.Value);
    }

    [HttpPost("lines/{lineId:int}/clear-carry-forward")]
    [Authorize(Roles = "Owner")]
    public async Task<IActionResult> ClearCarryForwardOpenPeriod(int lineId, [FromBody] ClearCarryForwardOpenPeriodRequestDto request)
    {
        string actor = User?.Identity?.Name ?? "Owner";
        var result = await _reconService.ClearCarryForwardOpenPeriodAsync(lineId, request, actor);
        if (!result.IsSuccess) return MapError(result.ErrorMessage);
        await NotifyReconciliationChangedAsync();
        return Ok(result.Value);
    }

    [HttpGet("workspace/{statementId:int}")]
    [RequirePermission("financial.reconcile", "financial.view")]
    public async Task<IActionResult> GetWorkspace(int statementId, [FromQuery] string ledgerFilter = "all")
    {
        var result = await _reconService.GetStatementWorkspaceAsync(statementId, ledgerFilter);
        if (!result.IsSuccess) return MapError(result.ErrorMessage);
        return Ok(result.Value);
    }

    [HttpPost("{statementId:int}/auto-match")]
    [RequirePermission("financial.reconcile")]
    public async Task<IActionResult> RunAutoMatch(int statementId)
    {
        string actor = User?.Identity?.Name ?? "Owner";
        var result = await _reconService.RunAutoMatchPassAsync(statementId, actor);
        if (!result.IsSuccess) return MapError(result.ErrorMessage);
        await NotifyReconciliationChangedAsync();
        return Ok(result.Value);
    }

    [HttpPost("lines/{lineId:int}/link-ledger")]
    [RequirePermission("financial.reconcile")]
    public async Task<IActionResult> LinkLedger(int lineId, [FromBody] LinkStatementLineToLedgerRequestDto request)
    {
        string actor = User?.Identity?.Name ?? "Owner";
        var result = await _reconService.LinkLineToLedgerAsync(lineId, request, actor);
        if (!result.IsSuccess) return MapError(result.ErrorMessage);
        await NotifyReconciliationChangedAsync();
        return Ok(result.Value);
    }

    [HttpPost("lines/{lineId:int}/unmatch")]
    [RequirePermission("financial.reconcile")]
    public async Task<IActionResult> UnmatchLine(int lineId, [FromBody] IgnoreStatementLineRequestDto? request = null)
    {
        string actor = User?.Identity?.Name ?? "Owner";
        var result = await _reconService.UnmatchLineAsync(lineId, request?.Reason, actor);
        if (!result.IsSuccess) return MapError(result.ErrorMessage);
        await NotifyReconciliationChangedAsync();
        return Ok(result.Value);
    }

    [HttpPost("lines/{lineId:int}/adjustment")]
    [RequirePermission("financial.reconcile", "financial.expense")]
    public async Task<IActionResult> CreateAdjustment(int lineId, [FromBody] CreateStatementAdjustmentRequestDto request)
    {
        string actor = User?.Identity?.Name ?? "Owner";
        var result = await _reconService.CreateAdjustmentForLineAsync(lineId, request, actor);
        if (!result.IsSuccess) return MapError(result.ErrorMessage);
        await NotifyReconciliationChangedAsync();
        return Ok(result.Value);
    }

    [HttpGet("history")]
    [RequirePermission("financial.reconcile", "financial.view")]
    public async Task<IActionResult> GetHistory([FromQuery] int? bankAccountId = null, [FromQuery] int? year = null)
    {
        var result = await _reconService.GetReconciliationHistoryAsync(bankAccountId, year);
        if (!result.IsSuccess) return MapError(result.ErrorMessage);
        return Ok(result.Value);
    }

    [HttpGet("{statementId:int}/snapshot")]
    [RequirePermission("financial.reconcile", "financial.view")]
    public async Task<IActionResult> GetSnapshot(int statementId)
    {
        var result = await _reconService.GetStatementSnapshotAsync(statementId);
        if (!result.IsSuccess) return MapError(result.ErrorMessage);
        return Ok(result.Value);
    }

    [HttpGet("{statementId:int}/export")]
    [RequirePermission("financial.reconcile", "financial.view")]
    public async Task<IActionResult> ExportStatement(int statementId, [FromQuery] string format = "csv")
    {
        if (!string.IsNullOrWhiteSpace(format) && !string.Equals(format.Trim(), "csv", StringComparison.OrdinalIgnoreCase))
            return BadRequest(new { success = false, message = "Only 'csv' export format is currently supported." });

        var result = await _reconService.ExportStatementCsvAsync(statementId);
        if (!result.IsSuccess) return MapError(result.ErrorMessage);
        return File(result.Value.Content, "text/csv; charset=utf-8", result.Value.FileName);
    }

    [HttpGet("check-bank-ref")]
    [RequirePermission("financial.reconcile", "financial.expense", "financial.maintenance")]
    public async Task<IActionResult> CheckBankReference([FromQuery] string? bankReference, [FromQuery] decimal amountKes = 0m, [FromQuery] int? bankAccountId = null)
    {
        var hints = await _reconService.FindStagedDebitHintsByBankReferenceAsync(bankReference, amountKes, bankAccountId);
        return Ok(hints);
    }

    [HttpPost("monthly/confirm")]
    [Authorize(Roles = "Owner")]
    public async Task<IActionResult> ConfirmMonthly([FromBody] ConfirmMonthlyReconciliationRequestDto request)
    {
        string actorId = User?.FindFirstValue(ClaimTypes.NameIdentifier) ?? User?.Identity?.Name ?? "Owner";
        string actorName = User?.Identity?.Name ?? "Owner";

        var result = await _reconService.ConfirmMonthlyReconciliationAsync(request, actorId, actorName);
        if (!result.IsSuccess) return MapError(result.ErrorMessage);
        await NotifyReconciliationChangedAsync();
        return Ok(result.Value);
    }
}
