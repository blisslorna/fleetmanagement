using System;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using FleetLedger.Application.Common;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Web.Security;

namespace FleetLedger.Web.Controllers.Api;

[ApiController]
[Authorize]
[RequirePermission("dashboard.view")]
[Route("api/[controller]")]
public class DashboardController(IDashboardService dashboardService, FleetLedgerDbContext dbContext) : ControllerBase
{
    private readonly IDashboardService _dashboardService = dashboardService;
    private readonly FleetLedgerDbContext _dbContext = dbContext;

    [HttpGet("owner-overview")]
    public async Task<IActionResult> GetOwnerOverview([FromQuery] string range = "7d")
    {
        var role = User.FindFirstValue(ClaimTypes.Role) ?? string.Empty;
        bool canViewFinancials = RolePermissions.HasPermission(role, "financial.view")
            || RolePermissions.HasPermission(role, "accounting.view")
            || RolePermissions.HasPermission(role, "financial.export_reports");

        var overview = await _dashboardService.GetOwnerOverviewAsync(range, includeFinancials: canViewFinancials);
        return Ok(overview);
    }

    [HttpGet("daily-digest")]
    public async Task<IActionResult> GetDailyDigest([FromQuery] string? date = null)
    {
        var nowEat = DateTime.UtcNow.AddHours(3);
        var dOnly = !string.IsNullOrWhiteSpace(date) && DateOnly.TryParse(date, out var parsed)
            ? parsed
            : DateOnly.FromDateTime(nowEat);

        var digest = await FleetLedger.Web.Services.DailyRemittanceHostedService.BuildDailyDigestAsync(_dbContext, dOnly);
        return Ok(digest);
    }

    [HttpGet("stats")]
    public async Task<IActionResult> GetStats([FromQuery] string? period = "all", [FromQuery] DateTime? startDate = null, [FromQuery] DateTime? endDate = null)
    {
        var today = DateTime.UtcNow.Date;
        DateTime? filterStart = null;
        DateTime? filterEnd = null;
        string resolvedPeriod = (period ?? "all").ToLowerInvariant();

        switch (resolvedPeriod)
        {
            case "today":
                filterStart = today;
                filterEnd = today;
                break;
            case "week":
                filterStart = today.AddDays(-6);
                filterEnd = today;
                break;
            case "month":
                filterStart = new DateTime(today.Year, today.Month, 1);
                filterEnd = today;
                break;
            case "custom":
                filterStart = startDate;
                filterEnd = endDate;
                break;
            case "all":
            default:
                resolvedPeriod = "all";
                filterStart = null;
                filterEnd = null;
                break;
        }

        var summary = await _dashboardService.GetDashboardSummaryAsync(filterStart, filterEnd);

        int activeVehiclesCount = await _dbContext.Vehicles.CountAsync(v => v.Status == VehicleStatus.Active);
        int totalVehiclesCount = summary.TotalMatatus;
        int pendingReconciliationsCount = await _dbContext.BankTransactions
            .CountAsync(t => t.Status == BankTransactionStatus.NeedsReview || t.Status == BankTransactionStatus.MatchedPendingConfirmation);

        var recentRemittances = await _dbContext.DailyRemittances
            .Include(r => r.Vehicle)
            .Include(r => r.Driver)
            .Where(r => r.RemittanceDate <= today)
            .OrderByDescending(r => r.RemittanceDate)
            .Take(5)
            .Select(r => new
            {
                id = r.Id,
                remittanceDate = r.RemittanceDate,
                vehicleRegistration = r.Vehicle.RegistrationNumber,
                driverName = r.Driver != null ? r.Driver.FullName : "Unassigned",
                expectedAmount = r.ExpectedAmount,
                allocatedAmount = r.CachedAllocatedAmount,
                status = r.Status.ToString()
            })
            .ToListAsync();

        DateTime trendStart;
        if (resolvedPeriod == "today" || resolvedPeriod == "week")
        {
            trendStart = today.AddDays(-6);
        }
        else if (resolvedPeriod == "month")
        {
            trendStart = new DateTime(today.Year, today.Month, 1);
        }
        else
        {
            var earliest = await _dbContext.DailyRemittances.MinAsync(r => (DateTime?)r.RemittanceDate);
            trendStart = earliest ?? today.AddDays(-6);
        }

        if (trendStart > today) trendStart = today.AddDays(-6);
        if ((today - trendStart).Days < 6) trendStart = today.AddDays(-6);

        var rawTrend = await _dbContext.DailyRemittances
            .Where(r => r.RemittanceDate >= trendStart && r.RemittanceDate <= today)
            .GroupBy(r => r.RemittanceDate.Date)
            .Select(g => new { Date = g.Key, Total = g.Sum(r => r.CachedAllocatedAmount) })
            .ToListAsync();

        int totalDays = Math.Min(31, Math.Max(7, (today - trendStart).Days + 1));
        var weeklyTrend = Enumerable.Range(0, totalDays)
            .Select(offset => trendStart.AddDays(offset))
            .Where(day => day <= today)
            .Select(day => new
            {
                date = day.ToString("ddd MM/dd"),
                amount = rawTrend.FirstOrDefault(w => w.Date == day)?.Total ?? 0m
            })
            .ToList();

        var vehicleStatusCounts = await _dbContext.Vehicles
            .GroupBy(v => v.Status)
            .Select(g => new { status = g.Key.ToString(), count = g.Count() })
            .ToListAsync();

        var alertHorizon = today.AddDays(7);
        var rawDocs = await _dbContext.VehicleDocuments
            .Include(d => d.Vehicle)
            .Where(d => d.ExpiryDate <= alertHorizon)
            .OrderBy(d => d.ExpiryDate)
            .ToListAsync();

        var rawDriverDocs = await _dbContext.DriverComplianceRecords
            .Include(d => d.Driver)
            .Where(d => d.ExpiryDate != null && d.ExpiryDate.Value <= alertHorizon)
            .OrderBy(d => d.ExpiryDate)
            .ToListAsync();

        var vehicleDocAlerts = rawDocs.Select(d =>
        {
            int daysRemaining = (d.ExpiryDate.Date - today).Days;
            return new
            {
                id = d.Id,
                entityType = "Vehicle",
                vehicleId = (int?)d.VehicleId,
                driverId = (int?)null,
                vehicleRegistration = d.Vehicle != null ? d.Vehicle.RegistrationNumber : "Fleet Vehicle",
                driverName = (string?)null,
                documentName = d.DocumentName,
                documentType = d.DocumentType.ToString(),
                documentNumber = d.DocumentNumber ?? "",
                expiryDate = d.ExpiryDate,
                daysRemaining,
                status = daysRemaining < 0 ? "Expired" :
                         daysRemaining == 0 ? "Today" :
                         daysRemaining <= 2 ? "TwoDays" : "OneWeek"
            };
        });

        var driverDocAlerts = rawDriverDocs.Select(d =>
        {
            var expDate = d.ExpiryDate!.Value;
            int daysRemaining = (expDate.Date - today).Days;
            var drvName = d.Driver != null ? d.Driver.FullName : "Fleet Driver";
            return new
            {
                id = d.Id,
                entityType = "Driver",
                vehicleId = (int?)null,
                driverId = (int?)d.DriverId,
                vehicleRegistration = drvName,
                driverName = (string?)drvName,
                documentName = d.DocumentType,
                documentType = d.DocumentType,
                documentNumber = d.ReferenceNumber ?? "",
                expiryDate = expDate,
                daysRemaining,
                status = daysRemaining < 0 ? "Expired" :
                         daysRemaining == 0 ? "Today" :
                         daysRemaining <= 2 ? "TwoDays" : "OneWeek"
            };
        });

        var documentExpiryAlerts = vehicleDocAlerts
            .Concat(driverDocAlerts)
            .OrderBy(a => a.expiryDate)
            .ToList();

        var bankInflowQuery = _dbContext.BankTransactions
            .Where(t => t.Amount > 0 && t.Status != BankTransactionStatus.Ignored && t.Status != BankTransactionStatus.Reversed);

        if (filterStart.HasValue) bankInflowQuery = bankInflowQuery.Where(t => t.TransactionDate >= filterStart.Value);
        if (filterEnd.HasValue)
        {
            var endExclusive = filterEnd.Value.AddDays(1);
            bankInflowQuery = bankInflowQuery.Where(t => t.TransactionDate < endExclusive);
        }

        decimal periodBankInflow = await bankInflowQuery.SumAsync(t => (decimal?)t.Amount) ?? 0m;

        decimal unmatchedDepositsAmount = await _dbContext.BankTransactions
            .Where(t => (t.Status == BankTransactionStatus.NeedsReview || t.Status == BankTransactionStatus.MatchedPendingConfirmation || t.Status == BankTransactionStatus.Unmatched) && t.Status != BankTransactionStatus.Ignored && t.Status != BankTransactionStatus.Reversed)
            .SumAsync(t => (decimal?)t.Amount) ?? 0m;

        decimal displayExpected = (resolvedPeriod == "today") ? summary.TodayExpected : summary.PeriodExpected;
        decimal displayCollected = (resolvedPeriod == "today") ? summary.TodayReceived : summary.PeriodReceived;
        decimal displayArrears = (resolvedPeriod == "today") ? summary.TodayOutstanding : summary.TotalCumulativeArrears;

        return Ok(new
        {
            period = resolvedPeriod,
            activeVehiclesCount,
            totalVehiclesCount,
            activeDriversCount = summary.ActiveDrivers,
            collectedAmount = displayCollected,
            expectedAmount = displayExpected,
            totalActiveArrears = displayArrears,
            cumulativeLifetimeArrears = summary.TotalCumulativeArrears,
            todayExpectedAmount = summary.TodayExpected,
            todayCollectedAmount = summary.TodayReceived,
            todayBankInflow = periodBankInflow,
            periodBankInflow,
            pendingReconciliationsCount,
            unmatchedDepositsAmount,
            recentRemittances,
            weeklyTrend,
            vehicleStatusCounts,
            documentExpiryAlerts
        });
    }
}
