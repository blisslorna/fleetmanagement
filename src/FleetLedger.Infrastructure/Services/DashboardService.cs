using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Data;

namespace FleetLedger.Infrastructure.Services;

public class DashboardService(FleetLedgerDbContext dbContext) : IDashboardService
{
    private readonly FleetLedgerDbContext _dbContext = dbContext;

    public async Task<DashboardSummaryDto> GetDashboardSummaryAsync(DateTime? startDate = null, DateTime? endDate = null)
    {
        var today = DateTime.UtcNow.Date;

        // Fetch today's remittances first and sync vehicle operational status with today's active downtime
        var todayRemittances = await _dbContext.DailyRemittances
            .Include(dr => dr.Vehicle)
            .Include(dr => dr.Allocations)
            .Include(dr => dr.Adjustments)
            .Include(dr => dr.DriverShifts)
            .Where(dr => dr.RemittanceDate == today)
            .ToListAsync();

        bool healedToday = false;
        foreach (var r in todayRemittances)
        {
            bool allShiftsGrounded = r.DriverShifts.Count > 0 && r.DriverShifts.All(s => (s.ScheduleStatus == ScheduleStatus.Cancelled || s.ScheduleStatus == ScheduleStatus.VehicleOffRoad) && !string.IsNullOrEmpty(s.OccurrenceReason));
            bool allShiftsGroundedOrOff = r.DriverShifts.Count > 0 && r.DriverShifts.All(s => s.IsDayOff || ((s.ScheduleStatus == ScheduleStatus.Cancelled || s.ScheduleStatus == ScheduleStatus.VehicleOffRoad) && !string.IsNullOrEmpty(s.OccurrenceReason)));
            if (allShiftsGroundedOrOff && (r.Status != DailyRemittanceStatus.Exempted || r.ExpectedAmount != 0m))
            {
                r.Status = DailyRemittanceStatus.Exempted;
                r.ExpectedAmount = 0m;
                healedToday = true;
            }

            if (allShiftsGrounded && r.Vehicle != null && r.Vehicle.Status == VehicleStatus.Active)
            {
                string occReason = r.DriverShifts.FirstOrDefault()?.OccurrenceReason ?? "";
                r.Vehicle.Status = occReason.Contains("Impound", StringComparison.OrdinalIgnoreCase)
                    ? VehicleStatus.Suspended
                    : VehicleStatus.UnderMaintenance;
                healedToday = true;
            }
        }
        if (healedToday)
        {
            await _dbContext.SaveChangesAsync();
        }

        int totalMatatus = await _dbContext.Vehicles.CountAsync(v => v.Status != VehicleStatus.Sold && v.Status != VehicleStatus.Decommissioned);
        int activeDrivers = await _dbContext.Drivers.CountAsync(d => d.Status == DriverStatus.Active);

        decimal todayExpected = todayRemittances.Where(r => r.Status != DailyRemittanceStatus.Exempted && r.Status != DailyRemittanceStatus.PendingHolidayDecision && !r.IsHolidayDecisionPending).Sum(r => r.GetEffectiveTarget());
        decimal todayReceived = todayRemittances.Sum(r => r.GetAuthoritativeAllocatedAmount());
        decimal todayOutstanding = todayRemittances.Sum(r => r.GetAuthoritativeBalance());

        // Invariant: Active expenses only
        decimal todayExpenses = await _dbContext.Expenses
            .Where(e => e.Status == ExpenseStatus.Active && e.ExpenseDate == today)
            .SumAsync(e => e.Amount);

        decimal netPosition = todayReceived - todayExpenses;

        // Cumulative / Period Remittances calculation (exclude future dates unless endDate explicitly requested)
        var periodQuery = _dbContext.DailyRemittances
            .Include(dr => dr.Allocations)
            .Include(dr => dr.Adjustments)
            .AsQueryable();

        if (startDate.HasValue)
        {
            var s = startDate.Value.Date;
            periodQuery = periodQuery.Where(dr => dr.RemittanceDate >= s);
        }
        if (endDate.HasValue)
        {
            var e = endDate.Value.Date;
            periodQuery = periodQuery.Where(dr => dr.RemittanceDate <= e);
        }
        else
        {
            periodQuery = periodQuery.Where(dr => dr.RemittanceDate <= today);
        }

        var periodRemittances = await periodQuery.ToListAsync();

        decimal periodExpected = periodRemittances.Where(r => r.Status != DailyRemittanceStatus.Exempted && r.Status != DailyRemittanceStatus.PendingHolidayDecision && !r.IsHolidayDecisionPending).Sum(r => r.GetEffectiveTarget());
        decimal periodReceived = periodRemittances.Sum(r => r.GetAuthoritativeAllocatedAmount());
        decimal periodOutstanding = periodRemittances.Sum(r => r.GetAuthoritativeBalance());

        // Total Cumulative Arrears across all active unexempted, underpaid remittances up to today (excluding pending holiday decisions)
        var allUnpaidRemittances = await _dbContext.DailyRemittances
            .Include(dr => dr.Allocations)
            .Include(dr => dr.Adjustments)
            .Where(dr => dr.RemittanceDate <= today
                      && dr.Status != DailyRemittanceStatus.Exempted
                      && dr.Status != DailyRemittanceStatus.PendingHolidayDecision
                      && !dr.IsHolidayDecisionPending
                      && dr.Status != DailyRemittanceStatus.FullyPaid
                      && dr.Status != DailyRemittanceStatus.Overpaid)
            .ToListAsync();

        decimal totalCumulativeArrears = allUnpaidRemittances.Sum(r => r.GetAuthoritativeBalance());

        // Build KPI cards
        var kpis = new List<KpiCardDto>
        {
            new("TOTAL MATATUS", totalMatatus.ToString(), "Active Fleet", "Car", null, null),
            new("ACTIVE DRIVERS", activeDrivers.ToString(), "Assigned Operators", "AccountMultiple", null, null),
            new("TODAY'S EXPECTED", $"KES {todayExpected:N2}", "Standard Remittance Target", "CashFast", null, null),
            new("TODAY'S RECEIVED", $"KES {todayReceived:N2}", $"{(todayExpected > 0 ? (todayReceived / todayExpected) * 100 : 0):F1}% collected", "BankTransferIn", "Received", "#00B074"),
            new("OUTSTANDING", $"KES {todayOutstanding:N2}", "Pending Deficit", "AlertCircleOutline", todayOutstanding > 0 ? "Action Required" : "Balanced", todayOutstanding > 0 ? "#EF4444" : "#10B981"),
            new("TODAY'S EXPENSES", $"KES {todayExpenses:N2}", "Fuel & Maintenance", "CreditCardOutline", null, null),
            new("NET POSITION", $"KES {netPosition:N2}", "Today's Net Fleet Revenue", "Finance", netPosition >= 0 ? "Positive" : "Deficit", netPosition >= 0 ? "#00B074" : "#EF4444")
        };

        // Build alerts
        var alerts = new List<AlertItemDto>();

        // 1. Expiring documents (within 30 days)
        var thirtyDaysOut = today.AddDays(30);
        var expiringDocs = await _dbContext.VehicleDocuments
            .Include(d => d.Vehicle)
            .Where(d => d.ExpiryDate <= thirtyDaysOut)
            .OrderBy(d => d.ExpiryDate)
            .Take(5)
            .ToListAsync();

        foreach (var doc in expiringDocs)
        {
            int daysLeft = (doc.ExpiryDate.Date - today).Days;
            string severity = daysLeft <= 7 ? "Danger" : "Warning";
            string title = daysLeft < 0 ? $"EXPIRED: {doc.DocumentName}" : $"EXPIRING IN {daysLeft} DAYS: {doc.DocumentName}";
            alerts.Add(new AlertItemDto(
                Title: title,
                Message: $"{doc.Vehicle.RegistrationNumber} - {doc.DocumentName} (Due: {doc.ExpiryDate:yyyy-MM-dd})",
                Severity: severity,
                DueDate: doc.ExpiryDate,
                TargetModule: "Documents"
            ));
        }

        var expiringDriverDocs = await _dbContext.DriverComplianceRecords
            .Include(d => d.Driver)
            .Where(d => d.ExpiryDate != null && d.ExpiryDate.Value <= thirtyDaysOut)
            .OrderBy(d => d.ExpiryDate)
            .Take(5)
            .ToListAsync();

        foreach (var doc in expiringDriverDocs)
        {
            var expDate = doc.ExpiryDate!.Value;
            int daysLeft = (expDate.Date - today).Days;
            string severity = daysLeft <= 7 ? "Danger" : "Warning";
            string title = daysLeft < 0 ? $"EXPIRED: {doc.DocumentType}" : $"EXPIRING IN {daysLeft} DAYS: {doc.DocumentType}";
            string drvName = doc.Driver?.FullName ?? "Fleet Driver";
            alerts.Add(new AlertItemDto(
                Title: title,
                Message: $"{drvName} - {doc.DocumentType} (Due: {expDate:yyyy-MM-dd})",
                Severity: severity,
                DueDate: expDate,
                TargetModule: "Drivers"
            ));
        }

        // 2. Overdue or upcoming vehicle maintenance
        var pendingMaintenance = await _dbContext.MaintenanceRecords
            .Include(m => m.Vehicle)
            .Where(m => m.Status == MaintenanceStatus.Scheduled || (m.Status == MaintenanceStatus.Completed && (m.NextServiceDate != null || m.NextServiceMileage != null)))
            .ToListAsync();

        foreach (var m in pendingMaintenance)
        {
            int currentMil = m.Vehicle.CurrentMileage;
            bool isOverdue = (m.NextServiceDate.HasValue && m.NextServiceDate.Value.Date < today) ||
                             (m.NextServiceMileage.HasValue && currentMil >= m.NextServiceMileage.Value);

            if (isOverdue)
            {
                alerts.Add(new AlertItemDto(
                    Title: $"OVERDUE SERVICE: {m.Vehicle.RegistrationNumber}",
                    Message: $"{m.MaintenanceType} is overdue for {m.Vehicle.RegistrationNumber} (Mileage: {currentMil:N0} km)",
                    Severity: "Danger",
                    DueDate: m.NextServiceDate,
                    TargetModule: "Maintenance"
                ));
            }
        }

        // 3. Unmatched bank transactions
        int unmatchedCount = await _dbContext.BankTransactions
            .CountAsync(t => t.Status == BankTransactionStatus.Unmatched || t.Status == BankTransactionStatus.NeedsReview);

        if (unmatchedCount > 0)
        {
            alerts.Add(new AlertItemDto(
                Title: "Bank Transactions Requiring Attention",
                Message: $"{unmatchedCount} bank deposits are unmatched or pending review.",
                Severity: "Warning",
                TargetModule: "BankTransactions"
            ));
        }

        // 4. Operating Trends (Last 7 days)
        var sevenDaysAgo = today.AddDays(-6);
        var recentAllocations = await _dbContext.PaymentAllocations
            .Include(a => a.DailyRemittance)
            .Where(a => a.Status == PaymentAllocationStatus.Active)
            .Where(a => a.DailyRemittance.RemittanceDate >= sevenDaysAgo && a.DailyRemittance.RemittanceDate <= today)
            .ToListAsync();

        var recentExpenses = await _dbContext.Expenses
            .Where(e => e.Status == ExpenseStatus.Active)
            .Where(e => e.ExpenseDate >= sevenDaysAgo && e.ExpenseDate <= today)
            .ToListAsync();

        var operatingTrends = new List<DailyOperatingTrendPointDto>();
        for (int i = 0; i < 7; i++)
        {
            var day = sevenDaysAgo.AddDays(i);
            decimal dayRemittances = recentAllocations
                .Where(a => a.DailyRemittance.RemittanceDate == day)
                .Sum(a => a.AllocatedAmount);

            decimal dayExpenses = recentExpenses
                .Where(e => e.ExpenseDate == day)
                .Sum(e => e.Amount);

            decimal dayNet = dayRemittances - dayExpenses;

            operatingTrends.Add(new DailyOperatingTrendPointDto(
                Date: day,
                DailyAllocatedRemittances: dayRemittances,
                DailyActiveExpenses: dayExpenses,
                DailyOperatingResult: dayNet
            ));
        }

        // 5. Distinct Vehicle Rankings (Last 7 days)
        var activeVehicles = await _dbContext.Vehicles.Where(v => v.Status == VehicleStatus.Active).ToListAsync();
        var vehicleRankings = new List<VehiclePerformanceBreakdownDto>();

        var weekRemittances = await _dbContext.DailyRemittances
            .Include(dr => dr.Allocations)
            .Where(dr => dr.RemittanceDate >= sevenDaysAgo && dr.RemittanceDate <= today)
            .ToListAsync();

        foreach (var v in activeVehicles)
        {
            var vRemittances = weekRemittances.Where(r => r.VehicleId == v.Id).ToList();
            decimal vTarget = vRemittances.Sum(r => r.ExpectedAmount);
            decimal vAllocated = vRemittances.Sum(r => r.GetAuthoritativeAllocatedAmount());
            decimal vArrears = vRemittances.Sum(r => Math.Max(0m, r.ExpectedAmount - r.GetAuthoritativeAllocatedAmount()));
            decimal vExpenses = recentExpenses.Where(e => e.ExpenseScope == ExpenseScope.Vehicle && e.VehicleId == v.Id).Sum(e => e.Amount);
            decimal vNet = vAllocated - vExpenses;
            decimal collectionRate = vTarget > 0m ? Math.Round((vAllocated / vTarget) * 100m, 1) : 0.0m;

            vehicleRankings.Add(new VehiclePerformanceBreakdownDto(
                VehicleId: v.Id,
                RegistrationNumber: v.RegistrationNumber,
                CollectionRatePercentage: collectionRate,
                TotalAllocatedRemittances: vAllocated,
                EffectiveTarget: vTarget,
                OutstandingArrears: vArrears,
                VehicleDirectExpenses: vExpenses,
                NetOperatingResult: vNet
            ));
        }

        // Sort by Net Operating Result descending
        vehicleRankings = [.. vehicleRankings.OrderByDescending(r => r.NetOperatingResult)];

        // 6. Data Freshness Timestamps
        var lastImportBatch = await _dbContext.BankImportBatches
            .OrderByDescending(b => b.CreatedAt)
            .FirstOrDefaultAsync();

        var lastAllocation = await _dbContext.PaymentAllocations
            .OrderByDescending(a => a.CreatedAt)
            .FirstOrDefaultAsync();

        // 7. Recent activity
        var recentLogs = await _dbContext.AuditLogs
            .OrderByDescending(l => l.Timestamp)
            .Take(8)
            .ToListAsync();

        var recentActivities = recentLogs.Select(l => new RecentActivityDto(
            Title: l.Action,
            Description: l.Description ?? $"{l.Entity}: {l.NewValue}",
            Timestamp: l.Timestamp,
            Category: l.Entity
        )).ToList();

        return new DashboardSummaryDto(
            TotalMatatus: totalMatatus,
            ActiveDrivers: activeDrivers,
            TodayExpected: todayExpected,
            TodayReceived: todayReceived,
            TodayOutstanding: todayOutstanding,
            TodayExpenses: todayExpenses,
            TodayNetPosition: netPosition,
            Kpis: kpis,
            Alerts: alerts,
            RecentActivities: recentActivities,
            OperatingTrends: operatingTrends,
            VehicleRankings: vehicleRankings,
            LastBankImportAt: lastImportBatch?.CreatedAt,
            LastAllocationRunAt: lastAllocation?.CreatedAt,
            LastDashboardRefreshAt: DateTime.UtcNow,
            PeriodExpected: periodExpected,
            PeriodReceived: periodReceived,
            PeriodOutstanding: periodOutstanding,
            TotalCumulativeArrears: totalCumulativeArrears
        );
    }
}
