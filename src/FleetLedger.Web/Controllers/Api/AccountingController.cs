using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Web.Security;

namespace FleetLedger.Web.Controllers.Api;

[ApiController]
[Authorize]
[RequirePermission("accounting.view", "accounting.manage")]
[Route("api/[controller]")]
public class AccountingController(
    IJournalService journalService,
    ISubledgerAccountingService subledgerService,
    FleetLedgerDbContext dbContext) : ControllerBase
{
    private readonly IJournalService _journalService = journalService;
    private readonly ISubledgerAccountingService _subledgerService = subledgerService;
    private readonly FleetLedgerDbContext _dbContext = dbContext;

    [HttpGet("accounts")]
    public async Task<IActionResult> GetAccounts()
        => Ok(await _journalService.GetChartOfAccountsAsync());

    [Authorize(Roles = "Owner,Admin")]
    [RequirePermission("accounting.manage")]
    [HttpPost("accounts")]
    public async Task<IActionResult> CreateAccount([FromBody] CreateChartOfAccountRequestDto request)
    {
        var res = await _journalService.CreateAccountAsync(request, User?.Identity?.Name ?? "Owner");
        return res.IsSuccess ? Ok(res.Value) : BadRequest(new { error = res.ErrorMessage });
    }

    [HttpGet("journals")]
    public async Task<IActionResult> GetJournals(
        [FromQuery] DateTime? fromDate = null,
        [FromQuery] DateTime? toDate = null,
        [FromQuery] AccountingSourceType? sourceType = null,
        [FromQuery] JournalEntryStatus? status = null,
        [FromQuery] int? vehicleId = null)
        => Ok(await _journalService.GetJournalEntriesAsync(fromDate, toDate, sourceType, status, vehicleId));

    [HttpGet("journals/paged")]
    public async Task<IActionResult> GetJournalsPaged(
        [FromQuery] DateTime? fromDate = null,
        [FromQuery] DateTime? toDate = null,
        [FromQuery] AccountingSourceType? sourceType = null,
        [FromQuery] JournalEntryStatus? status = null,
        [FromQuery] int? vehicleId = null,
        [FromQuery] string? accountCode = null,
        [FromQuery] string? reference = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 25)
        => Ok(await _journalService.GetJournalEntriesPagedAsync(fromDate, toDate, sourceType, status, vehicleId, accountCode, reference, page, pageSize));

    [HttpGet("month-end-status")]
    public async Task<IActionResult> GetMonthEndStatus([FromQuery] DateTime? asOfDate = null)
        => Ok(await _journalService.GetMonthEndStatusAsync(asOfDate));

    [Authorize(Roles = "Owner,Admin")]
    [HttpGet("month-end-checklist")]
    public async Task<IActionResult> GetMonthEndChecklist([FromQuery] int? periodId = null)
    {
        var checklist = await _journalService.GetMonthEndChecklistAsync(periodId);
        if (periodId.HasValue && checklist.PeriodId == null)
            return NotFound(new { error = $"Accounting period ID {periodId.Value} not found." });
        return Ok(checklist);
    }

    [HttpGet("export/{reportType}")]
    public async Task<IActionResult> ExportReport(
        string reportType,
        [FromQuery] string format = "csv",
        [FromQuery] DateTime? fromDate = null,
        [FromQuery] DateTime? toDate = null,
        [FromQuery] DateTime? asOfDate = null,
        [FromQuery] string? accountCode = null,
        [FromQuery] int? vehicleId = null)
    {
        var res = await _journalService.ExportReportAsync(reportType, format, fromDate, toDate, asOfDate, accountCode, vehicleId);
        if (!res.IsSuccess) return BadRequest(new { error = res.ErrorMessage });
        return File(res.Value!.Content, res.Value.ContentType, res.Value.FileName);
    }

    [Authorize(Roles = "Owner,Admin")]
    [RequirePermission("accounting.manage")]
    [HttpPost("journals")]
    public async Task<IActionResult> PostJournal([FromBody] PostJournalRequestDto request)
    {
        var res = await _journalService.PostJournalAsync(request, User?.Identity?.Name ?? "Owner");
        return res.IsSuccess ? Ok(res.Value) : BadRequest(new { error = res.ErrorMessage });
    }

    [Authorize(Roles = "Owner,Admin")]
    [RequirePermission("accounting.manage")]
    [HttpPost("journals/{id:int}/reverse")]
    public async Task<IActionResult> ReverseJournal(int id, [FromBody] ReverseJournalBody body)
    {
        var res = await _journalService.ReverseJournalAsync(
            id,
            body.Reason,
            body.IdempotencyKey ?? $"REV_JRN:{id}:{Guid.NewGuid():N}",
            User?.Identity?.Name ?? "Owner");
        return res.IsSuccess ? Ok(res.Value) : BadRequest(new { error = res.ErrorMessage });
    }

    [HttpGet("general-ledger")]
    public async Task<IActionResult> GetGeneralLedger(
        [FromQuery] string accountCode,
        [FromQuery] DateTime? fromDate = null,
        [FromQuery] DateTime? toDate = null,
        [FromQuery] int? vehicleId = null)
    {
        var res = await _journalService.GetGeneralLedgerAsync(accountCode, fromDate, toDate, vehicleId);
        return res.IsSuccess ? Ok(res.Value) : BadRequest(new { error = res.ErrorMessage });
    }

    [HttpGet("trial-balance")]
    public async Task<IActionResult> GetTrialBalance([FromQuery] DateTime? asOfDate = null, [FromQuery] int? vehicleId = null)
        => Ok(await _journalService.GetTrialBalanceAsync(asOfDate, vehicleId));

    [HttpGet("income-statement")]
    public async Task<IActionResult> GetIncomeStatement([FromQuery] DateTime fromDate, [FromQuery] DateTime toDate, [FromQuery] int? vehicleId = null)
        => Ok(await _journalService.GetIncomeStatementAsync(fromDate, toDate, vehicleId));

    [HttpGet("balance-sheet")]
    public async Task<IActionResult> GetBalanceSheet([FromQuery] DateTime? asOfDate = null, [FromQuery] int? vehicleId = null)
        => Ok(await _journalService.GetBalanceSheetAsync(asOfDate, vehicleId));

    [HttpGet("cash-flow")]
    public async Task<IActionResult> GetCashFlow([FromQuery] DateTime fromDate, [FromQuery] DateTime toDate, [FromQuery] int? vehicleId = null)
        => Ok(await _journalService.GetCashFlowStatementAsync(fromDate, toDate, vehicleId));

    [HttpGet("reconciliation")]
    public async Task<IActionResult> GetReconciliation([FromQuery] DateTime? asOfDate = null)
        => Ok(await _journalService.ReconcileSubledgersAsync(asOfDate));

    [HttpGet("periods")]
    public async Task<IActionResult> GetPeriods()
        => Ok(await _journalService.GetAccountingPeriodsAsync());

    [Authorize(Roles = "Owner,Admin")]
    [RequirePermission("accounting.manage")]
    [HttpPost("periods")]
    public async Task<IActionResult> CreatePeriod([FromBody] CreateAccountingPeriodRequestDto request)
    {
        var res = await _journalService.CreateAccountingPeriodAsync(request, User?.Identity?.Name ?? "Owner");
        return res.IsSuccess ? Ok(res.Value) : BadRequest(new { error = res.ErrorMessage });
    }

    [Authorize(Roles = "Owner,Admin")]
    [RequirePermission("accounting.manage")]
    [HttpPost("periods/{id:int}/close")]
    public async Task<IActionResult> ClosePeriod(
        int id,
        [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] CloseAccountingPeriodRequestDto? request = null,
        [FromHeader(Name = "X-Idempotency-Key")] string? idempotencyKey = null)
    {
        if (request?.AllowOverride == true && !(User?.IsInRole("Owner") ?? false))
            return Forbid();

        var res = await _journalService.CloseAccountingPeriodAsync(
            id,
            User?.Identity?.Name ?? "Owner",
            enforceChecklist: true,
            allowOverride: request?.AllowOverride == true,
            overrideReason: request?.OverrideReason);
        return res.IsSuccess ? Ok(res.Value) : BadRequest(new { error = res.ErrorMessage });
    }

    [Authorize(Roles = "Owner,Admin")]
    [RequirePermission("accounting.manage")]
    [HttpPost("periods/{id:int}/reopen")]
    public async Task<IActionResult> ReopenPeriod(int id, [FromBody] ReopenPeriodBody body)
    {
        var res = await _journalService.ReopenAccountingPeriodAsync(id, body.Reason, User?.Identity?.Name ?? "Owner");
        return res.IsSuccess ? Ok(res.Value) : BadRequest(new { error = res.ErrorMessage });
    }

    // Subledgers
    [HttpGet("driver-savings")]
    public async Task<IActionResult> GetDriverSavings([FromQuery] int? driverId = null)
        => Ok(await _subledgerService.GetDriverSavingsAsync(driverId));

    [Authorize(Roles = "Owner,Admin")]
    [RequirePermission("accounting.manage")]
    [HttpPost("driver-savings/contribution")]
    public async Task<IActionResult> RecordSavingsContribution([FromBody] DriverSavingsRequestDto request)
    {
        var res = await _subledgerService.RecordSavingsContributionAsync(request, User?.Identity?.Name ?? "Owner");
        return res.IsSuccess ? Ok(res.Value) : BadRequest(new { error = res.ErrorMessage });
    }

    [Authorize(Roles = "Owner,Admin")]
    [RequirePermission("accounting.manage")]
    [HttpPost("driver-savings/withdrawal")]
    public async Task<IActionResult> RecordSavingsWithdrawal([FromBody] DriverSavingsRequestDto request)
    {
        var res = await _subledgerService.RecordSavingsWithdrawalAsync(request, User?.Identity?.Name ?? "Owner");
        return res.IsSuccess ? Ok(res.Value) : BadRequest(new { error = res.ErrorMessage });
    }

    [HttpGet("funding-balances")]
    public async Task<IActionResult> GetFundingBalances([FromQuery] DateTime? asOfDate = null)
        => Ok(await _subledgerService.GetLiquidAccountBalancesAsync(asOfDate));

    [HttpGet("driver-loans")]
    public async Task<IActionResult> GetDriverLoans([FromQuery] int? driverId = null)
        => Ok(await _subledgerService.GetDriverLoansAsync(driverId));

    [Authorize(Roles = "Owner,Admin")]
    [RequirePermission("accounting.manage")]
    [HttpPost("driver-loans/disburse")]
    public async Task<IActionResult> DisburseDriverLoan(
        [FromBody] DisburseDriverLoanRequestDto request,
        [FromHeader(Name = "X-Idempotency-Key")] string? idempotencyKey = null)
    {
        var req = request with
        {
            ValidateSourceBalance = true,
            IdempotencyKey = request.IdempotencyKey ?? idempotencyKey
        };
        var res = await _subledgerService.DisburseDriverLoanAsync(req, User?.Identity?.Name ?? "Owner");
        return res.IsSuccess
            ? Ok(res.Value)
            : BadRequest(new
            {
                error = res.ErrorMessage,
                insufficientBalance = res.ErrorMessage?.StartsWith("Insufficient balance", StringComparison.OrdinalIgnoreCase) == true
            });
    }

    [Authorize(Roles = "Owner,Admin")]
    [RequirePermission("accounting.manage")]
    [HttpPost("driver-loans/repay")]
    public async Task<IActionResult> RepayDriverLoan([FromBody] DriverLoanRepaymentRequestDto request)
    {
        var res = await _subledgerService.RecordDriverLoanRepaymentAsync(request, User?.Identity?.Name ?? "Owner");
        return res.IsSuccess ? Ok(res.Value) : BadRequest(new { error = res.ErrorMessage });
    }

    [HttpGet("business-loans")]
    public async Task<IActionResult> GetBusinessLoans()
        => Ok(await _subledgerService.GetBusinessLoansAsync());

    [Authorize(Roles = "Owner,Admin")]
    [RequirePermission("accounting.manage")]
    [HttpPost("business-loans")]
    public async Task<IActionResult> CreateBusinessLoan(
        [FromBody] CreateBusinessLoanRequestDto request,
        [FromHeader(Name = "X-Idempotency-Key")] string? idempotencyKey = null)
    {
        var req = request with { IdempotencyKey = request.IdempotencyKey ?? idempotencyKey };
        var res = await _subledgerService.RecordBusinessLoanProceedsAsync(req, User?.Identity?.Name ?? "Owner");
        return res.IsSuccess ? Ok(res.Value) : BadRequest(new { error = res.ErrorMessage });
    }

    [Authorize(Roles = "Owner,Admin")]
    [RequirePermission("accounting.manage")]
    [HttpPost("business-loans/repay")]
    public async Task<IActionResult> RepayBusinessLoan(
        [FromBody] BusinessLoanRepaymentRequestDto request,
        [FromHeader(Name = "X-Idempotency-Key")] string? idempotencyKey = null)
    {
        var req = request with
        {
            ValidateSourceBalance = true,
            IdempotencyKey = request.IdempotencyKey ?? idempotencyKey
        };
        var res = await _subledgerService.RecordBusinessLoanRepaymentAsync(req, User?.Identity?.Name ?? "Owner");
        return res.IsSuccess
            ? Ok(res.Value)
            : BadRequest(new
            {
                error = res.ErrorMessage,
                insufficientBalance = res.ErrorMessage?.StartsWith("Insufficient balance", StringComparison.OrdinalIgnoreCase) == true
            });
    }

    [HttpGet("fixed-assets")]
    public async Task<IActionResult> GetFixedAssets()
        => Ok(await _subledgerService.GetFixedAssetsAsync());

    [Authorize(Roles = "Owner,Admin")]
    [RequirePermission("accounting.manage")]
    [HttpPost("fixed-assets")]
    public async Task<IActionResult> AcquireFixedAsset([FromBody] AcquireFixedAssetRequestDto request)
    {
        var res = await _subledgerService.AcquireFixedAssetAsync(request, User?.Identity?.Name ?? "Owner");
        return res.IsSuccess ? Ok(res.Value) : BadRequest(new { error = res.ErrorMessage });
    }

    [Authorize(Roles = "Owner,Admin")]
    [RequirePermission("accounting.manage")]
    [HttpPost("fixed-assets/depreciate")]
    public async Task<IActionResult> DepreciateFixedAsset([FromBody] RecordDepreciationRequestDto request)
    {
        var res = await _subledgerService.RecordDepreciationAsync(request, User?.Identity?.Name ?? "Owner");
        return res.IsSuccess ? Ok(res.Value) : BadRequest(new { error = res.ErrorMessage });
    }

    [Authorize(Roles = "Owner,Admin")]
    [RequirePermission("accounting.manage")]
    [HttpPost("run-depreciation")]
    public async Task<IActionResult> RunMonthlyDepreciation(
        [FromBody] RunDepreciationRequestDto request,
        [FromHeader(Name = "X-Idempotency-Key")] string? idempotencyKey = null)
    {
        var res = await _subledgerService.RunMonthlyDepreciationAsync(request.PeriodMonth, User?.Identity?.Name ?? "Owner");
        return res.IsSuccess ? Ok(res.Value) : BadRequest(new { error = res.ErrorMessage });
    }

    [HttpGet("vehicle-roi")]
    public async Task<IActionResult> GetVehicleRoi()
        => Ok(await _subledgerService.GetVehicleRoiScorecardAsync());

    [Authorize(Roles = "Owner,Admin")]
    [RequirePermission("admin.audit")]
    [HttpGet("audit-logs")]
    public async Task<IActionResult> GetAccountingAuditLogs(
        [FromQuery] DateTime? dateFrom = null,
        [FromQuery] DateTime? dateTo = null,
        [FromQuery] string? user = null,
        [FromQuery] string? entityType = null,
        [FromQuery] int limit = 200)
    {
        var q = _dbContext.AuditLogs.AsNoTracking().AsQueryable();
        if (dateFrom.HasValue) q = q.Where(a => a.Timestamp >= dateFrom.Value.Date);
        if (dateTo.HasValue) q = q.Where(a => a.Timestamp < dateTo.Value.Date.AddDays(1));
        if (!string.IsNullOrWhiteSpace(user)) q = q.Where(a => a.PerformedBy.Contains(user.Trim()));
        if (!string.IsNullOrWhiteSpace(entityType)) q = q.Where(a => a.Entity == entityType.Trim());

        var rows = await q.OrderByDescending(a => a.Timestamp).Take(Math.Clamp(limit, 1, 1000)).ToListAsync();
        return Ok(rows);
    }

    [Authorize(Roles = "Owner,Admin")]
    [RequirePermission("accounting.manage", "admin.backups")]
    [HttpGet("export-backup")]
    public async Task<IActionResult> ExportFullLedgerBackupZip()
    {
        using var ms = new System.IO.MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Create, true))
        {
            static string Esc(string? s) => $"\"{(s ?? string.Empty).Replace("\"", "\"\"")}\"";
            async Task AddCsvAsync(string fileName, string header, System.Collections.Generic.IEnumerable<string> lines)
            {
                var entry = zip.CreateEntry(fileName);
                await using var sw = new System.IO.StreamWriter(entry.Open(), System.Text.Encoding.UTF8);
                await sw.WriteLineAsync(header);
                foreach (var l in lines) await sw.WriteLineAsync(l);
            }

            var coa = await _dbContext.ChartOfAccounts.AsNoTracking().OrderBy(a => a.Code).ToListAsync();
            await AddCsvAsync("chart_of_accounts.csv", "Id,Code,Name,Category,SubCategory,NormalBalance,IsActive",
                coa.Select(a => $"{a.Id},{Esc(a.Code)},{Esc(a.Name)},{a.Category},{Esc(a.SubCategory)},{a.NormalBalance},{a.IsActive}"));

            var jes = await _dbContext.JournalEntries.AsNoTracking().OrderBy(j => j.Id).ToListAsync();
            await AddCsvAsync("journal_entries.csv", "Id,JournalReference,AccountingDate,Description,SourceType,SourceRecordId,Status,CreatedBy",
                jes.Select(j => $"{j.Id},{Esc(j.JournalReference)},{j.AccountingDate:yyyy-MM-dd},{Esc(j.Description)},{j.SourceType},{Esc(j.SourceRecordId)},{j.Status},{Esc(j.CreatedBy)}"));

            var jls = await _dbContext.JournalEntryLines.AsNoTracking().OrderBy(l => l.Id).ToListAsync();
            await AddCsvAsync("journal_lines.csv", "Id,JournalEntryId,AccountId,DebitAmount,CreditAmount,VehicleId,DriverId,Description",
                jls.Select(l => $"{l.Id},{l.JournalEntryId},{l.AccountId},{l.DebitAmount:F2},{l.CreditAmount:F2},{l.VehicleId},{l.DriverId},{Esc(l.Description)}"));

            var rems = await _dbContext.DailyRemittances.AsNoTracking().OrderBy(r => r.RemittanceDate).ToListAsync();
            await AddCsvAsync("daily_remittances.csv", "Id,VehicleId,DriverId,RemittanceDate,OriginalTarget,ExpectedAmount,CachedAllocatedAmount,Status",
                rems.Select(r => $"{r.Id},{r.VehicleId},{r.DriverId},{r.RemittanceDate:yyyy-MM-dd},{r.OriginalTarget:F2},{r.ExpectedAmount:F2},{r.CachedAllocatedAmount:F2},{r.Status}"));

            var pays = await _dbContext.Payments.AsNoTracking().OrderBy(p => p.Id).ToListAsync();
            await AddCsvAsync("payments.csv", "Id,BankTransactionId,DriverId,VehicleId,Amount,PaymentDate,Status,MatchingMethod",
                pays.Select(p => $"{p.Id},{p.BankTransactionId},{p.DriverId},{p.VehicleId},{p.Amount:F2},{p.PaymentDate:yyyy-MM-dd},{p.Status},{p.MatchingMethod}"));

            var btxs = await _dbContext.BankTransactions.AsNoTracking().OrderBy(t => t.Id).ToListAsync();
            await AddCsvAsync("bank_transactions.csv", "Id,ExternalRef,Date,Amount,TransactionFee,ExternalBalance,Direction,BankName,DepositorName,Status",
                btxs.Select(t => $"{t.Id},{Esc(t.ExternalTransactionReference)},{t.TransactionDate:yyyy-MM-dd},{t.Amount:F2},{t.TransactionFee:F2},{t.ExternalAccountBalance},{t.Direction},{Esc(t.BankName)},{Esc(t.DepositorName)},{t.Status}"));

            var bloans = await _dbContext.BusinessLoans.AsNoTracking().OrderBy(b => b.Id).ToListAsync();
            await AddCsvAsync("business_loans.csv", "Id,LoanReference,LenderName,VehicleId,PrincipalAmount,OutstandingPrincipal,InterestRatePercent,StartDate,Status",
                bloans.Select(b => $"{b.Id},{Esc(b.LoanReference)},{Esc(b.LenderName)},{b.VehicleId},{b.PrincipalAmount:F2},{b.OutstandingPrincipal:F2},{b.InterestRatePercent:F2},{b.StartDate:yyyy-MM-dd},{b.Status}"));

            var dloans = await _dbContext.DriverLoans.AsNoTracking().OrderBy(d => d.Id).ToListAsync();
            await AddCsvAsync("driver_loans.csv", "Id,LoanReference,DriverId,PrincipalAmount,OutstandingPrincipal,InterestRatePercent,DisbursementDate,Status",
                dloans.Select(d => $"{d.Id},{Esc(d.LoanReference)},{d.DriverId},{d.PrincipalAmount:F2},{d.OutstandingPrincipal:F2},{d.InterestRatePercent:F2},{d.DisbursementDate:yyyy-MM-dd},{d.Status}"));

            var dsav = await _dbContext.DriverSavingsTransactions.AsNoTracking().OrderBy(s => s.Id).ToListAsync();
            await AddCsvAsync("driver_savings.csv", "Id,DriverId,TransactionDate,MovementType,Amount,PaymentMethod,Reference",
                dsav.Select(s => $"{s.Id},{s.DriverId},{s.TransactionDate:yyyy-MM-dd},{s.MovementType},{s.Amount:F2},{Esc(s.PaymentMethod)},{Esc(s.Reference)}"));

            var assets = await _dbContext.FixedAssets.AsNoTracking().OrderBy(f => f.Id).ToListAsync();
            await AddCsvAsync("fixed_assets.csv", "Id,AssetCode,Name,VehicleId,AcquisitionDate,AcquisitionCost,SalvageValue,UsefulLifeMonths,AccumulatedDepreciation,Status",
                assets.Select(f => $"{f.Id},{Esc(f.AssetCode)},{Esc(f.Name)},{f.VehicleId},{f.AcquisitionDate:yyyy-MM-dd},{f.AcquisitionCost:F2},{f.SalvageValue:F2},{f.UsefulLifeMonths},{f.AccumulatedDepreciation:F2},{f.Status}"));
        }

        return File(ms.ToArray(), "application/zip", $"fleetledger-backup-{DateTime.UtcNow:yyyyMMdd-HHmmss}.zip");
    }

    [Authorize(Roles = "Owner,Admin")]
    [RequirePermission("accounting.manage")]
    [HttpPost("fixed-assets/dispose")]
    public async Task<IActionResult> DisposeFixedAsset([FromBody] DisposeFixedAssetRequestDto request)
    {
        var res = await _subledgerService.DisposeFixedAssetAsync(request, User?.Identity?.Name ?? "Owner");
        return res.IsSuccess ? Ok(res.Value) : BadRequest(new { error = res.ErrorMessage });
    }

    [Authorize(Roles = "Owner,Admin")]
    [RequirePermission("accounting.manage")]
    [HttpPost("equity")]
    public async Task<IActionResult> RecordEquityMovement([FromBody] OwnerEquityMovementRequestDto request)
    {
        var res = await _subledgerService.RecordOwnerEquityMovementAsync(request, User?.Identity?.Name ?? "Owner");
        return res.IsSuccess ? Ok(res.Value) : BadRequest(new { error = res.ErrorMessage });
    }

    [HttpGet("historical-init/preview")]
    public async Task<IActionResult> GetHistoricalInitPreview()
        => Ok(await _journalService.GetHistoricalInitializationPreviewAsync());

    [Authorize(Roles = "Owner,Admin")]
    [RequirePermission("accounting.manage")]
    [HttpPost("historical-init")]
    public async Task<IActionResult> InitializeHistoricalAccounting([FromBody] HistoricalInitializationRequestDto request)
    {
        var res = await _journalService.InitializeHistoricalAccountingAsync(request, User?.Identity?.Name ?? "Owner");
        return res.IsSuccess ? Ok(res.Value) : BadRequest(new { error = res.ErrorMessage });
    }
}

public record ReverseJournalBody(string Reason, string? IdempotencyKey = null);
public record ReopenPeriodBody(string Reason);
