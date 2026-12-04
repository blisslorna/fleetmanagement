using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Web.Security;

namespace FleetLedger.Web.Controllers.Api;

[ApiController]
[Authorize]
[RequirePermission("financial.view", "financial.void_expense", "financial.reverse_allocation")]
[Route("api/[controller]")]
public class RefundsController(FleetLedgerDbContext dbContext) : ControllerBase
{
    private readonly FleetLedgerDbContext _dbContext = dbContext;

    /// <summary>
    /// Retrieves a paginated, searchable list of all supplier refunds.
    /// Directly queries the authoritative FinancialReversalRecords table joined with Expenses.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> GetRefunds(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] string? searchTerm = null,
        [FromQuery] DateTime? fromDate = null,
        [FromQuery] DateTime? toDate = null,
        [FromQuery] bool includeAll = false)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);

        var query = from r in _dbContext.FinancialReversalRecords.AsNoTracking()
                    where includeAll || r.EntityType == ReversalEntityType.SupplierRefund
                    join e in _dbContext.Expenses.AsNoTracking() on r.EntityId equals e.Id into expJoin
                    from exp in expJoin.DefaultIfEmpty()
                    select new
                    {
                        Record = r,
                        ExpenseCategory = (r.EntityType == ReversalEntityType.Expense || r.EntityType == ReversalEntityType.SupplierRefund)
                            ? (exp != null ? exp.Category.ToString() : "Expense")
                            : r.EntityType.ToString(),
                        ExpenseDescription = (r.EntityType == ReversalEntityType.Expense || r.EntityType == ReversalEntityType.SupplierRefund)
                            ? (exp != null ? exp.Description : "Expense #" + r.EntityId)
                            : (r.FinancialImpactSummary != null && r.FinancialImpactSummary != "" ? r.FinancialImpactSummary : r.EntityType.ToString() + " #" + r.EntityId),
                        SupplierName = (r.EntityType == ReversalEntityType.Expense || r.EntityType == ReversalEntityType.SupplierRefund)
                            ? (exp != null ? exp.Supplier : "Expense Reversal")
                            : r.EntityType.ToString()
                    };

        if (fromDate.HasValue)
        {
            var fromUtc = DateTime.SpecifyKind(fromDate.Value.Date, DateTimeKind.Utc);
            query = query.Where(x => x.Record.ReversalDate >= fromUtc || x.Record.EffectiveAccountingDate >= fromUtc);
        }

        if (toDate.HasValue)
        {
            var toUtc = DateTime.SpecifyKind(toDate.Value.Date.AddDays(1).AddTicks(-1), DateTimeKind.Utc);
            query = query.Where(x => x.Record.ReversalDate <= toUtc || x.Record.EffectiveAccountingDate <= toUtc);
        }

        if (!string.IsNullOrWhiteSpace(searchTerm))
        {
            string term = searchTerm.Trim().ToLower();
            query = query.Where(x =>
                x.Record.ReversalReferenceNumber.ToLower().Contains(term) ||
                x.Record.ReasonDescription.ToLower().Contains(term) ||
                (x.Record.RelatedReversalReference != null && x.Record.RelatedReversalReference.ToLower().Contains(term)) ||
                (x.SupplierName != null && x.SupplierName.ToLower().Contains(term)) ||
                x.ExpenseDescription.ToLower().Contains(term) ||
                x.ExpenseCategory.ToLower().Contains(term));
        }

        int totalCount = await query.CountAsync();

        var items = await query
            .OrderByDescending(x => x.Record.ReversalDate)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(x => new SupplierRefundItemDto(
                x.Record.Id,
                x.Record.ReversalReferenceNumber,
                x.Record.EntityId,
                x.ExpenseCategory,
                x.ExpenseDescription,
                x.SupplierName,
                x.Record.OriginalAmount,
                x.Record.ReversedAmount,
                x.Record.RemainingEffectiveAmount,
                x.Record.Currency,
                x.Record.EffectiveAccountingDate,
                x.Record.ReversalDate,
                x.Record.ReasonDescription,
                x.Record.InitiatedBy,
                x.Record.AuthorizedBy,
                x.Record.Status.ToString(),
                x.Record.RelatedReversalReference
            ))
            .ToListAsync();

        int totalPages = (int)Math.Ceiling(totalCount / (double)pageSize);

        return Ok(new PagedRefundsResultDto(items, page, pageSize, totalCount, totalPages));
    }

    /// <summary>
    /// Retrieves summary metrics for the dedicated Refunds dashboard view.
    /// Grounded strictly in authoritative records.
    /// </summary>
    [HttpGet("summary")]
    public async Task<IActionResult> GetSummary(
        [FromQuery] DateTime? fromDate = null,
        [FromQuery] DateTime? toDate = null)
    {
        var query = from r in _dbContext.FinancialReversalRecords.AsNoTracking()
                    where r.Status == FinancialReversalStatus.Completed
                    join e in _dbContext.Expenses.AsNoTracking() on r.EntityId equals e.Id into expJoin
                    from exp in expJoin.DefaultIfEmpty()
                    select new
                    {
                        r.ReversedAmount,
                        r.ReversalDate,
                        Category = (r.EntityType == ReversalEntityType.Expense || r.EntityType == ReversalEntityType.SupplierRefund)
                            ? (exp != null ? exp.Category.ToString() : "Expense")
                            : r.EntityType.ToString()
                    };

        if (fromDate.HasValue)
        {
            var fromUtc = DateTime.SpecifyKind(fromDate.Value.Date, DateTimeKind.Utc);
            query = query.Where(x => x.ReversalDate >= fromUtc);
        }

        if (toDate.HasValue)
        {
            var toUtc = DateTime.SpecifyKind(toDate.Value.Date.AddDays(1).AddTicks(-1), DateTimeKind.Utc);
            query = query.Where(x => x.ReversalDate <= toUtc);
        }

        var data = await query.ToListAsync();

        decimal totalRefunded = data.Sum(x => x.ReversedAmount);
        int totalCount = data.Count;

        string topCategory = data
            .GroupBy(x => x.Category)
            .OrderByDescending(g => g.Sum(x => x.ReversedAmount))
            .Select(g => g.Key)
            .FirstOrDefault() ?? "None";

        return Ok(new RefundSummaryResultDto(totalRefunded, totalCount, topCategory));
    }
}

public record PagedRefundsResultDto(
    IReadOnlyList<SupplierRefundItemDto> Items,
    int Page,
    int PageSize,
    int TotalCount,
    int TotalPages
);

public record RefundSummaryResultDto(
    decimal TotalRefundedAmount,
    int TotalRefundCount,
    string TopRefundedCategory
);

public record SupplierRefundItemDto(
    int Id,
    string ReversalReferenceNumber,
    int ExpenseId,
    string ExpenseCategory,
    string ExpenseDescription,
    string? SupplierName,
    decimal OriginalExpenseAmount,
    decimal RefundAmount,
    decimal RemainingEffectiveAmount,
    string Currency,
    DateTime RefundDate,
    DateTime RecordedAt,
    string ReasonDescription,
    string InitiatedBy,
    string? AuthorizedBy,
    string Status,
    string? SupplierReceiptNumber
);
