using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using FleetLedger.Application.Common;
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

    public async Task<OwnerOverviewDto> GetOwnerOverviewAsync(string range = "7d", bool includeFinancials = true)
    {
        var todayEat = BusinessTime.GetCurrentBusinessDateEat().Date;
        var mtdStart = new DateTime(todayEat.Year, todayEat.Month, 1);

        var normalizedRange = (range ?? "7d").Trim().ToLowerInvariant();
        DateTime periodStart = normalizedRange switch
        {
            "30d" => todayEat.AddDays(-29),
            "mtd" => mtdStart,
            _ => todayEat.AddDays(-6)
        };
        if (normalizedRange != "30d" && normalizedRange != "mtd")
        {
            normalizedRange = "7d";
        }

        // Load relevant system settings with safe defaults
        var settingsRows = await _dbContext.SystemSettings.AsNoTracking().ToListAsync();
        int maintenanceBufferKm = TryParseIntSetting(settingsRows, "MaintenanceOverdueMileageBuffer", 500);
        int docExpiryAlertDays = TryParseIntSetting(settingsRows, "DocumentExpiryWarningDays", 30);
        decimal saccoMonthlyFeePerVehicle = TryParseDecimalSetting(settingsRows, "SaccoMonthlyFee", 2500m);

        // Fetch vehicles and active assignments
        var allVehicles = await _dbContext.Vehicles
            .AsNoTracking()
            .Where(v => v.Status != VehicleStatus.Sold && v.Status != VehicleStatus.Decommissioned)
            .OrderBy(v => v.RegistrationNumber)
            .ToListAsync();

        var activeAssignments = await _dbContext.DriverVehicleAssignments
            .AsNoTracking()
            .Include(a => a.Driver)
            .Where(a => a.Status == AssignmentStatus.Active && a.StartDate <= todayEat && (a.EndDate == null || a.EndDate >= todayEat))
            .ToListAsync();

        var activeDowntimesToday = await _dbContext.VehicleDowntimes
            .AsNoTracking()
            .Where(d => d.Status == "Active"
                     && d.StartDate <= todayEat
                     && (d.EndDate == null || d.EndDate >= todayEat))
            .ToListAsync();

        var periodDowntimes = await _dbContext.VehicleDowntimes
            .AsNoTracking()
            .Where(d => d.Status != "Cancelled"
                     && d.StartDate <= todayEat
                     && (d.EndDate == null || d.EndDate >= periodStart))
            .ToListAsync();

        // Fetch today's remittances (EAT)
        var todayRemittances = await _dbContext.DailyRemittances
            .AsNoTracking()
            .Include(dr => dr.Driver)
            .Include(dr => dr.Allocations)
            .Include(dr => dr.Adjustments)
            .Include(dr => dr.DriverShifts)
            .Where(dr => dr.RemittanceDate == todayEat)
            .ToListAsync();

        var todayRemByVehicle = todayRemittances
            .GroupBy(r => r.VehicleId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.Id).First());

        // Fleet readiness counts (Band 1)
        int activeVehiclesCount = 0;
        int groundedVehiclesCount = 0;
        int inactiveVehiclesCount = 0;

        // Build Band 2 — Today's Vehicle & Shift Board
        var shiftBoard = new List<OwnerVehicleShiftRowDto>();
        int todayExemptedShiftsCount = 0;
        int todayPendingHolidayCount = 0;
        decimal todayExpectedKes = 0m;
        decimal todayCollectedKes = 0m;

        foreach (var v in allVehicles)
        {
            todayRemByVehicle.TryGetValue(v.Id, out var rem);
            var vehDowntime = activeDowntimesToday.FirstOrDefault(d => d.VehicleId == v.Id);
            bool hasFullDayDowntime = vehDowntime != null && !vehDowntime.IsPartialDay;

            bool isInactive = v.Status == VehicleStatus.Inactive;
            bool isGrounded = !isInactive && (v.Status == VehicleStatus.UnderMaintenance || v.Status == VehicleStatus.Suspended || hasFullDayDowntime);

            if (isInactive) inactiveVehiclesCount++;
            else if (isGrounded) groundedVehiclesCount++;
            else activeVehiclesCount++;

            var assign = activeAssignments
                .Where(a => a.VehicleId == v.Id)
                .OrderBy(a => a.IsCoDriver)
                .FirstOrDefault();

            string driverName = rem?.Driver?.FullName
                ?? assign?.Driver?.FullName
                ?? "Unassigned";

            bool isPendingHoliday = rem != null && (rem.Status == DailyRemittanceStatus.PendingHolidayDecision || rem.IsHolidayDecisionPending);
            var shifts = rem?.DriverShifts?.ToList() ?? [];
            bool hasHolidayOff = shifts.Any(s => s.ScheduleStatus == ScheduleStatus.DayOff || (s.IsDayOff && (s.OccurrenceReason ?? "").Contains("Holiday", StringComparison.OrdinalIgnoreCase)));
            bool hasOffRoadShift = shifts.Any(s => s.ScheduleStatus == ScheduleStatus.VehicleOffRoad || (s.ScheduleStatus == ScheduleStatus.Cancelled && !string.IsNullOrEmpty(s.OccurrenceReason)));
            bool hasPartialShift = shifts.Any(s => s.ScheduleStatus == ScheduleStatus.PartialShift) || (vehDowntime?.IsPartialDay == true);
            bool hasWorkedShift = shifts.Any(s => s.ScheduleStatus == ScheduleStatus.Completed);
            bool isExempted = !isPendingHoliday && (
                (rem != null && rem.Status == DailyRemittanceStatus.Exempted) ||
                isGrounded ||
                isInactive ||
                (shifts.Count > 0 && shifts.All(s => s.IsDayOff || s.ScheduleStatus == ScheduleStatus.DayOff || s.ScheduleStatus == ScheduleStatus.VehicleOffRoad || s.ScheduleStatus == ScheduleStatus.Cancelled))
            );

            if (isPendingHoliday) todayPendingHolidayCount++;
            if (isExempted) todayExemptedShiftsCount++;

            string shiftStatus = hasOffRoadShift || isGrounded
                ? "VehicleOffRoad"
                : hasHolidayOff
                    ? "HolidayOff"
                    : hasPartialShift
                        ? "PartialShift"
                        : hasWorkedShift
                            ? "Worked"
                            : "Active";

            decimal expectedKes = (isExempted || isPendingHoliday)
                ? 0m
                : (rem != null ? rem.GetEffectiveTarget() : Math.Max(0m, v.ExpectedDailyRemittance));

            decimal prepaymentAppliedKes = rem?.Allocations?
                .Where(a => a.Status == PaymentAllocationStatus.Active && a.VehiclePrepaymentId != null)
                .Sum(a => a.AllocatedAmount) ?? 0m;

            decimal collectedKes = rem?.GetAuthoritativeAllocatedAmount() ?? 0m;

            todayExpectedKes += expectedKes;
            todayCollectedKes += collectedKes;

            decimal varianceKes = expectedKes == 0m ? collectedKes : (collectedKes - expectedKes);

            string remittanceState = isPendingHoliday
                ? "PendingHoliday"
                : isExempted
                    ? "Exempted"
                    : (expectedKes > 0m && collectedKes >= expectedKes && prepaymentAppliedKes > 0m)
                        ? "Prepaid"
                        : (expectedKes > 0m && collectedKes >= expectedKes)
                            ? "Settled"
                            : (collectedKes > 0m && collectedKes < expectedKes)
                                ? "Shortfall"
                                : "Pending";

            string? groundingNote = vehDowntime?.Reason
                ?? shifts.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s.OccurrenceReason))?.OccurrenceReason
                ?? (v.Status == VehicleStatus.UnderMaintenance ? "Under Maintenance"
                    : v.Status == VehicleStatus.Suspended ? "Suspended / Impounded"
                    : isInactive ? "Vehicle Inactive"
                    : null);

            shiftBoard.Add(new OwnerVehicleShiftRowDto(
                VehicleId: v.Id,
                RemittanceId: rem?.Id,
                RegistrationNumber: v.RegistrationNumber,
                AssignedDriverName: driverName,
                ShiftStatus: shiftStatus,
                ExpectedAmountKes: expectedKes,
                ActualCollectedKes: collectedKes,
                PrepaymentAppliedKes: prepaymentAppliedKes,
                VarianceKes: varianceKes,
                RemittanceState: remittanceState,
                GroundingNote: groundingNote
            ));
        }

        decimal todayCollectionRatePct = todayExpectedKes > 0m
            ? Math.Round((todayCollectedKes / todayExpectedKes) * 100m, 1)
            : (todayCollectedKes > 0m ? 100m : 0m);

        // Open Remittance Arrears (strictly DailyRemittances <= todayEat; never includes 1130 driver loans)
        var openArrearsRemittances = await _dbContext.DailyRemittances
            .AsNoTracking()
            .Include(dr => dr.Allocations)
            .Include(dr => dr.Adjustments)
            .Where(dr => dr.RemittanceDate <= todayEat
                      && dr.Status != DailyRemittanceStatus.Exempted
                      && dr.Status != DailyRemittanceStatus.PendingHolidayDecision
                      && !dr.IsHolidayDecisionPending
                      && dr.Status != DailyRemittanceStatus.FullyPaid
                      && dr.Status != DailyRemittanceStatus.Overpaid)
            .ToListAsync();

        decimal totalOpenArrearsKes = openArrearsRemittances.Sum(r => r.GetAuthoritativeBalance());

        // Unallocated bank/M-Pesa inflows
        var unallocatedTxns = await _dbContext.BankTransactions
            .AsNoTracking()
            .Where(t => t.Status == BankTransactionStatus.NeedsReview || t.Status == BankTransactionStatus.MatchedPendingConfirmation)
            .Select(t => t.Amount)
            .ToListAsync();
        decimal unallocatedInflowsKes = includeFinancials ? unallocatedTxns.Sum() : 0m;
        int unallocatedInflowsCount = unallocatedTxns.Count;

        // MTD & Range remittances for Band 1 & Band 3
        var minRemDate = periodStart < mtdStart ? periodStart : mtdStart;
        var spanRemittances = await _dbContext.DailyRemittances
            .AsNoTracking()
            .Include(dr => dr.Vehicle)
            .Include(dr => dr.Allocations)
            .Include(dr => dr.Adjustments)
            .Include(dr => dr.DriverShifts)
            .Where(dr => dr.RemittanceDate >= minRemDate && dr.RemittanceDate <= todayEat)
            .ToListAsync();

        decimal mtdCollectedKes = includeFinancials
            ? spanRemittances.Where(r => r.RemittanceDate >= mtdStart).Sum(r => r.GetAuthoritativeAllocatedAmount())
            : 0m;

        // Active expenses across min(periodStart, mtdStart)..todayEat
        var spanExpenses = includeFinancials
            ? await _dbContext.Expenses
                .AsNoTracking()
                .Where(e => e.Status == ExpenseStatus.Active && e.ExpenseDate >= minRemDate && e.ExpenseDate <= todayEat)
                .ToListAsync()
            : [];

        decimal mtdDirectVehicleExpensesKes = spanExpenses
            .Where(e => e.ExpenseDate >= mtdStart && e.ExpenseScope == ExpenseScope.Vehicle)
            .Sum(e => e.Amount);
        decimal mtdGeneralOverheadKes = spanExpenses
            .Where(e => e.ExpenseDate >= mtdStart && e.ExpenseScope == ExpenseScope.FleetGeneral)
            .Sum(e => e.Amount);
        decimal mtdNetOperatingPositionKes = includeFinancials
            ? (mtdCollectedKes - mtdDirectVehicleExpensesKes - mtdGeneralOverheadKes)
            : 0m;

        var todayPulse = new OwnerTodayPulseDto(
            TodayCollectedKes: todayCollectedKes,
            TodayExpectedKes: todayExpectedKes,
            TodayCollectionRatePct: todayCollectionRatePct,
            TodayExemptedShiftsCount: todayExemptedShiftsCount,
            TodayPendingHolidayCount: todayPendingHolidayCount,
            ActiveVehiclesCount: activeVehiclesCount,
            GroundedVehiclesCount: groundedVehiclesCount,
            InactiveVehiclesCount: inactiveVehiclesCount,
            TotalOpenRemittanceArrearsKes: totalOpenArrearsKes,
            MtdCollectedKes: mtdCollectedKes,
            MtdDirectVehicleExpensesKes: mtdDirectVehicleExpensesKes,
            MtdGeneralOverheadKes: mtdGeneralOverheadKes,
            MtdNetOperatingPositionKes: mtdNetOperatingPositionKes,
            UnallocatedInflowsKes: unallocatedInflowsKes,
            UnallocatedInflowsCount: unallocatedInflowsCount
        );

        // Band 3a — Collection Trend (EAT daily series across periodStart..todayEat)
        var trendDays = (todayEat - periodStart).Days + 1;
        var rangeRemittances = spanRemittances.Where(r => r.RemittanceDate >= periodStart).ToList();
        var collectionTrend = Enumerable.Range(0, Math.Max(1, trendDays))
            .Select(offset => periodStart.AddDays(offset))
            .Select(day =>
            {
                var dayRems = rangeRemittances.Where(r => r.RemittanceDate.Date == day).ToList();
                decimal exp = dayRems
                    .Where(r => r.Status != DailyRemittanceStatus.Exempted && r.Status != DailyRemittanceStatus.PendingHolidayDecision && !r.IsHolidayDecisionPending)
                    .Sum(r => r.GetEffectiveTarget());
                decimal col = dayRems.Sum(r => r.GetAuthoritativeAllocatedAmount());
                decimal exm = dayRems
                    .Where(r => r.Status == DailyRemittanceStatus.Exempted)
                    .Sum(r => Math.Max(0m, r.Vehicle?.ExpectedDailyRemittance ?? 0m));
                return new OwnerCollectionTrendPointDto(day, day.ToString("MMM dd"), exp, col, exm);
            })
            .ToList();

        // Band 3b — Channel Split (M-Pesa / Bank / Cash) for selected period
        decimal mpesaKes = 0m, bankKes = 0m, cashKes = 0m;
        if (includeFinancials)
        {
            var periodPayments = await _dbContext.Payments
                .AsNoTracking()
                .Include(p => p.BankTransaction)
                .Where(p => p.Status == PaymentStatus.Confirmed && p.PaymentDate >= periodStart && p.PaymentDate <= todayEat.AddDays(1).AddTicks(-1))
                .ToListAsync();

            foreach (var p in periodPayments)
            {
                string channelHint = $"{p.BankTransaction?.SourceChannel} {p.BankTransaction?.BankName} {p.Notes}";
                if (channelHint.Contains("mpesa", StringComparison.OrdinalIgnoreCase) || channelHint.Contains("m-pesa", StringComparison.OrdinalIgnoreCase) || channelHint.Contains("paybill", StringComparison.OrdinalIgnoreCase))
                {
                    mpesaKes += p.Amount;
                }
                else if (p.BankTransactionId.HasValue || channelHint.Contains("bank", StringComparison.OrdinalIgnoreCase) || channelHint.Contains("equity", StringComparison.OrdinalIgnoreCase) || channelHint.Contains("kcb", StringComparison.OrdinalIgnoreCase))
                {
                    bankKes += p.Amount;
                }
                else
                {
                    cashKes += p.Amount;
                }
            }
        }
        var channelSplit = new OwnerChannelSplitDto(mpesaKes, bankKes, cashKes, mpesaKes + bankKes + cashKes);

        // Band 3c — Expense Breakdown (Direct Vehicle GL 5020 + Other Direct vs. General Overhead)
        var rangeExpenses = spanExpenses.Where(e => e.ExpenseDate >= periodStart).ToList();
        var directVehicleRangeExpenses = rangeExpenses.Where(e => e.ExpenseScope == ExpenseScope.Vehicle).ToList();
        decimal directVehicleCostsKes = directVehicleRangeExpenses.Sum(e => e.Amount);
        decimal gl5020Kes = directVehicleRangeExpenses
            .Where(e => e.Category == ExpenseCategory.Maintenance
                     || e.Category == ExpenseCategory.Repairs
                     || e.Category == ExpenseCategory.Tyres
                     || e.Category == ExpenseCategory.SpareParts)
            .Sum(e => e.Amount);
        decimal otherDirectKes = directVehicleCostsKes - gl5020Kes;
        decimal generalOverheadKes = rangeExpenses.Where(e => e.ExpenseScope == ExpenseScope.FleetGeneral).Sum(e => e.Amount);
        var expenseBreakdown = new OwnerExpenseBreakdownDto(
            DirectVehicleCostsKes: directVehicleCostsKes,
            Gl5020MaintenanceRepairsKes: gl5020Kes,
            OtherDirectVehicleCostsKes: otherDirectKes,
            GeneralOverheadKes: generalOverheadKes,
            TotalExpensesKes: directVehicleCostsKes + generalOverheadKes
        );

        // Band 3d — Per-Vehicle Net Contribution Ranking (Scope == Vehicle direct expenses only)
        var vehicleContributionRanking = new List<OwnerVehicleContributionDto>();
        if (includeFinancials)
        {
            foreach (var v in allVehicles)
            {
                decimal vCollected = rangeRemittances.Where(r => r.VehicleId == v.Id).Sum(r => r.GetAuthoritativeAllocatedAmount());
                decimal vDirectExp = directVehicleRangeExpenses.Where(e => e.VehicleId == v.Id).Sum(e => e.Amount);

                var groundedDateSet = new HashSet<DateTime>();
                foreach (var r in rangeRemittances.Where(r => r.VehicleId == v.Id))
                {
                    if (r.Status == DailyRemittanceStatus.Exempted || r.DriverShifts.Any(s => s.ScheduleStatus == ScheduleStatus.VehicleOffRoad))
                    {
                        groundedDateSet.Add(r.RemittanceDate.Date);
                    }
                }
                foreach (var dt in periodDowntimes.Where(d => d.VehicleId == v.Id && !d.IsPartialDay))
                {
                    var dStart = dt.StartDate.Date < periodStart ? periodStart : dt.StartDate.Date;
                    var dEnd = (dt.EndDate?.Date ?? todayEat) > todayEat ? todayEat : (dt.EndDate?.Date ?? todayEat);
                    for (var cur = dStart; cur <= dEnd; cur = cur.AddDays(1))
                    {
                        groundedDateSet.Add(cur);
                    }
                }

                vehicleContributionRanking.Add(new OwnerVehicleContributionDto(
                    VehicleId: v.Id,
                    RegistrationNumber: v.RegistrationNumber,
                    CollectedKes: vCollected,
                    DirectExpensesKes: vDirectExp,
                    NetContributionKes: vCollected - vDirectExp,
                    GroundedDays: groundedDateSet.Count
                ));
            }
            vehicleContributionRanking = vehicleContributionRanking
                .OrderByDescending(x => x.NetContributionKes)
                .ThenBy(x => x.RegistrationNumber)
                .ToList();
        }

        // Band 4a — Separate Balances (strictly separated from remittance arrears)
        decimal prepayments2120Kes = 0m;
        decimal driverLoans1130Kes = 0m;
        decimal businessLoansKes = 0m;
        decimal saccoMonthlyFeesKes = 0m;
        if (includeFinancials)
        {
            prepayments2120Kes = await _dbContext.VehiclePrepayments
                .AsNoTracking()
                .Where(p => p.LiabilityBalance > 0m)
                .SumAsync(p => p.LiabilityBalance);

            driverLoans1130Kes = await _dbContext.DriverLoans
                .AsNoTracking()
                .Where(l => l.Status == LoanStatus.Active && l.OutstandingPrincipal > 0m)
                .SumAsync(l => l.OutstandingPrincipal);

            businessLoansKes = await _dbContext.BusinessLoans
                .AsNoTracking()
                .Where(l => l.Status == LoanStatus.Active && l.OutstandingPrincipal > 0m)
                .SumAsync(l => l.OutstandingPrincipal);

            decimal postedMtdSacco = spanExpenses
                .Where(e => e.ExpenseDate >= mtdStart && e.Category == ExpenseCategory.SaccoLeviesAndFees)
                .Sum(e => e.Amount);
            saccoMonthlyFeesKes = postedMtdSacco > 0m
                ? postedMtdSacco
                : saccoMonthlyFeePerVehicle * (activeVehiclesCount + groundedVehiclesCount);
        }

        var separateBalances = new OwnerSeparateBalancesDto(
            TomorrowPrepayments2120Kes: prepayments2120Kes,
            ActiveDriverLoans1130Kes: driverLoans1130Kes,
            BusinessLoansOutstandingKes: businessLoansKes,
            SaccoMonthlyFeesKes: saccoMonthlyFeesKes
        );

        // Band 4b — Service Due Watchlist
        var maintenanceRecords = await _dbContext.MaintenanceRecords
            .AsNoTracking()
            .Include(m => m.Vehicle)
            .Where(m => m.Status != MaintenanceStatus.Cancelled
                     && (m.Status == MaintenanceStatus.Scheduled || m.NextServiceDate != null || m.NextServiceMileage != null))
            .OrderByDescending(m => m.ServiceDate)
            .ToListAsync();

        var serviceWatchlist = new List<OwnerServiceWatchItemDto>();
        foreach (var grp in maintenanceRecords.GroupBy(m => m.VehicleId))
        {
            var latest = grp.First();
            if (latest.Vehicle == null || latest.Vehicle.Status == VehicleStatus.Sold || latest.Vehicle.Status == VehicleStatus.Decommissioned)
                continue;

            int currentKm = latest.Vehicle.CurrentMileage;
            bool dateOverdue = latest.NextServiceDate.HasValue && latest.NextServiceDate.Value.Date < todayEat;
            bool dateDueSoon = latest.NextServiceDate.HasValue && latest.NextServiceDate.Value.Date <= todayEat.AddDays(14);
            bool kmOverdue = latest.NextServiceMileage.HasValue && currentKm >= latest.NextServiceMileage.Value;
            bool kmDueSoon = latest.NextServiceMileage.HasValue && currentKm >= (latest.NextServiceMileage.Value - maintenanceBufferKm);

            if (!dateDueSoon && !kmDueSoon && latest.Status != MaintenanceStatus.Scheduled)
                continue;

            string urgency = (dateOverdue || kmOverdue) ? "Overdue" : "DueSoon";
            var parts = new List<string>();
            if (latest.NextServiceDate.HasValue)
            {
                int days = (latest.NextServiceDate.Value.Date - todayEat).Days;
                parts.Add(days < 0 ? $"{Math.Abs(days)}d overdue" : $"in {days}d ({latest.NextServiceDate.Value:MMM dd})");
            }
            if (latest.NextServiceMileage.HasValue)
            {
                int remKm = latest.NextServiceMileage.Value - currentKm;
                parts.Add(remKm <= 0 ? $"{Math.Abs(remKm):N0} km overdue" : $"{remKm:N0} km left");
            }
            if (parts.Count == 0) parts.Add($"Scheduled {latest.ServiceDate:MMM dd}");

            serviceWatchlist.Add(new OwnerServiceWatchItemDto(
                VehicleId: latest.VehicleId,
                RegistrationNumber: latest.Vehicle.RegistrationNumber,
                MaintenanceType: latest.MaintenanceType.ToString(),
                NextServiceDate: latest.NextServiceDate,
                NextServiceMileage: latest.NextServiceMileage,
                CurrentMileage: currentKm,
                Urgency: urgency,
                Detail: string.Join(" · ", parts)
            ));
        }
        serviceWatchlist = serviceWatchlist
            .OrderBy(w => w.Urgency == "Overdue" ? 0 : 1)
            .ThenBy(w => w.NextServiceDate ?? DateTime.MaxValue)
            .Take(8)
            .ToList();

        // Band 4c — Expiring Compliance Watchlist (within DocumentExpiryWarningDays)
        var expiryHorizon = todayEat.AddDays(Math.Max(1, docExpiryAlertDays));
        var complianceWatchlist = new List<OwnerComplianceWatchItemDto>();

        var vehDocs = await _dbContext.VehicleDocuments
            .AsNoTracking()
            .Include(d => d.Vehicle)
            .Where(d => d.ExpiryDate <= expiryHorizon)
            .OrderBy(d => d.ExpiryDate)
            .Take(10)
            .ToListAsync();

        foreach (var d in vehDocs)
        {
            int daysRem = (d.ExpiryDate.Date - todayEat).Days;
            string urgency = daysRem < 0 ? "Expired" : (daysRem <= 7 ? "Urgent" : "Warning");
            complianceWatchlist.Add(new OwnerComplianceWatchItemDto(
                EntityType: "Vehicle",
                EntityId: d.VehicleId,
                EntityLabel: d.Vehicle?.RegistrationNumber ?? "Vehicle",
                DocumentName: string.IsNullOrWhiteSpace(d.DocumentName) ? d.DocumentType.ToString() : d.DocumentName,
                ExpiryDate: d.ExpiryDate,
                DaysRemaining: daysRem,
                Urgency: urgency
            ));
        }

        var drvDocs = await _dbContext.DriverComplianceRecords
            .AsNoTracking()
            .Include(d => d.Driver)
            .Where(d => d.ExpiryDate != null && d.ExpiryDate.Value <= expiryHorizon)
            .OrderBy(d => d.ExpiryDate)
            .Take(10)
            .ToListAsync();

        foreach (var d in drvDocs)
        {
            var expDate = d.ExpiryDate!.Value;
            int daysRem = (expDate.Date - todayEat).Days;
            string urgency = daysRem < 0 ? "Expired" : (daysRem <= 7 ? "Urgent" : "Warning");
            complianceWatchlist.Add(new OwnerComplianceWatchItemDto(
                EntityType: "Driver",
                EntityId: d.DriverId,
                EntityLabel: d.Driver?.FullName ?? "Driver",
                DocumentName: d.DocumentType.ToString(),
                ExpiryDate: expDate,
                DaysRemaining: daysRem,
                Urgency: urgency
            ));
        }

        complianceWatchlist = complianceWatchlist
            .OrderBy(c => c.DaysRemaining)
            .Take(8)
            .ToList();

        return new OwnerOverviewDto(
            Range: normalizedRange,
            BusinessDateEat: todayEat,
            PeriodStartEat: periodStart,
            PeriodEndEat: todayEat,
            CanViewFinancials: includeFinancials,
            TodayPulse: todayPulse,
            TodayShiftBoard: shiftBoard,
            CollectionTrend: collectionTrend,
            ChannelSplitMtd: channelSplit,
            ExpenseBreakdownMtd: expenseBreakdown,
            VehicleContributionRanking: vehicleContributionRanking,
            SeparateBalances: separateBalances,
            ServiceDueWatchlist: serviceWatchlist,
            ExpiringComplianceWatchlist: complianceWatchlist
        );
    }

    private static int TryParseIntSetting(IEnumerable<Domain.Entities.SystemSetting> settings, string key, int fallback)
    {
        var raw = settings.FirstOrDefault(s => string.Equals(s.SettingKey, key, StringComparison.OrdinalIgnoreCase))?.SettingValue;
        return int.TryParse(raw, out var val) ? val : fallback;
    }

    private static decimal TryParseDecimalSetting(IEnumerable<Domain.Entities.SystemSetting> settings, string key, decimal fallback)
    {
        var raw = settings.FirstOrDefault(s => string.Equals(s.SettingKey, key, StringComparison.OrdinalIgnoreCase))?.SettingValue;
        return decimal.TryParse(raw, out var val) ? val : fallback;
    }
}
