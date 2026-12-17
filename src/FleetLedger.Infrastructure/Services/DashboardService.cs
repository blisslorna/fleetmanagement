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
        var today = BusinessTime.GetCurrentBusinessDateEat();

        // Strictly read-only (.AsNoTracking): never mutate DailyRemittance or Vehicle rows during a GET read
        var todayRemittances = await _dbContext.DailyRemittances
            .AsNoTracking()
            .Include(dr => dr.Vehicle)
            .Include(dr => dr.Allocations)
            .Include(dr => dr.Adjustments)
            .Include(dr => dr.DriverShifts)
            .Where(dr => dr.RemittanceDate == today)
            .ToListAsync();

        int totalMatatus = await _dbContext.Vehicles.AsNoTracking().CountAsync(v => v.Status != VehicleStatus.Sold && v.Status != VehicleStatus.Decommissioned);
        int activeDrivers = await _dbContext.Drivers.AsNoTracking().CountAsync(d => d.Status == DriverStatus.Active);

        decimal todayExpected = todayRemittances
            .Where(r => r.Status != DailyRemittanceStatus.Exempted
                     && r.Status != DailyRemittanceStatus.PendingHolidayDecision
                     && !r.IsHolidayDecisionPending
                     && !(r.DriverShifts.Count > 0 && r.DriverShifts.All(s => s.IsDayOff || ((s.ScheduleStatus == ScheduleStatus.Cancelled || s.ScheduleStatus == ScheduleStatus.VehicleOffRoad) && !string.IsNullOrEmpty(s.OccurrenceReason)))))
            .Sum(r => r.GetEffectiveTarget());
        decimal todayReceived = todayRemittances.Sum(r => r.GetAuthoritativeAllocatedAmount());
        decimal todayOutstanding = todayRemittances.Sum(r => r.GetAuthoritativeBalance());

        // Invariant: Active expenses only
        decimal todayExpenses = await _dbContext.Expenses
            .AsNoTracking()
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

    public async Task<OwnerOverviewDto> GetOwnerOverviewAsync(string range = "mtd", bool includeFinancials = true)
    {
        var todayEat = BusinessTime.GetCurrentBusinessDateEat().Date;
        var mtdStart = new DateTime(todayEat.Year, todayEat.Month, 1);

        var saccoSetting = await _dbContext.SystemSettings
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.SettingKey == "SaccoMonthlyFee");
        decimal saccoMonthlyFeePerVehicle = decimal.TryParse(saccoSetting?.SettingValue, out var parsedSacco) ? parsedSacco : 2500m;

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

        var mtdDowntimes = await _dbContext.VehicleDowntimes
            .AsNoTracking()
            .Where(d => d.Status != "Cancelled"
                     && d.StartDate <= todayEat
                     && (d.EndDate == null || d.EndDate >= mtdStart))
            .ToListAsync();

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

        // Cumulative Open Remittance Arrears (strictly DailyRemittances <= todayEat; never includes 1130 driver loans)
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

        var arrearsByVehicle = openArrearsRemittances
            .GroupBy(r => r.VehicleId)
            .ToDictionary(g => g.Key, g => g.Sum(r => r.GetAuthoritativeBalance()));
        decimal totalOpenArrearsKes = arrearsByVehicle.Values.Sum();

        // MTD remittances, expenses, driver loans, and channel split
        var mtdRemittances = includeFinancials
            ? await _dbContext.DailyRemittances
                .AsNoTracking()
                .Include(dr => dr.Allocations)
                .Include(dr => dr.Adjustments)
                .Include(dr => dr.DriverShifts)
                .Where(dr => dr.RemittanceDate >= mtdStart && dr.RemittanceDate <= todayEat)
                .ToListAsync()
            : [];

        var mtdExpenses = includeFinancials
            ? await _dbContext.Expenses
                .AsNoTracking()
                .Where(e => e.Status == ExpenseStatus.Active && e.ExpenseDate >= mtdStart && e.ExpenseDate <= todayEat)
                .ToListAsync()
            : [];

        var activeDriverLoans = includeFinancials
            ? await _dbContext.DriverLoans
                .AsNoTracking()
                .Where(l => l.Status == LoanStatus.Active && l.OutstandingPrincipal > 0m)
                .ToListAsync()
            : [];

        var loanByDriver = activeDriverLoans
            .GroupBy(l => l.DriverId)
            .ToDictionary(g => g.Key, g => g.Sum(l => l.OutstandingPrincipal));
        decimal activeDriverLoans1130Kes = activeDriverLoans.Sum(l => l.OutstandingPrincipal);

        decimal generalOverheadMtdKes = mtdExpenses
            .Where(e => e.ExpenseScope == ExpenseScope.FleetGeneral)
            .Sum(e => e.Amount);
        var directVehicleExpenses = mtdExpenses
            .Where(e => e.ExpenseScope == ExpenseScope.Vehicle)
            .ToList();

        var allDrivers = await _dbContext.Drivers
            .AsNoTracking()
            .Where(d => d.Status != DriverStatus.Left)
            .ToListAsync();
        int totalDriversCount = allDrivers.Count;
        var activeDriverIds = allDrivers
            .Where(d => d.Status == DriverStatus.Active)
            .Select(d => d.Id)
            .ToHashSet();
        int activeDriversCount = activeDriverIds.Count;
        var driverById = allDrivers.ToDictionary(d => d.Id);

        // Build unified FleetRows (one row per vehicle)
        int activeVehiclesCount = 0;
        int groundedVehiclesCount = 0;
        int inactiveVehiclesCount = 0;
        int groundedExemptedCount = 0;
        int unassignedActiveVehiclesCount = 0;
        var assignedActiveDriverIdsToday = new HashSet<int>();
        decimal todayExpectedKes = 0m;
        decimal todayCollectedKes = 0m;
        decimal mtdTargetTotalKes = 0m;
        decimal mtdCollectedTotalKes = 0m;
        decimal mtdDirectExpensesTotalKes = 0m;
        var fleetRows = new List<OwnerUnifiedFleetRowDto>();

        foreach (var v in allVehicles)
        {
            todayRemByVehicle.TryGetValue(v.Id, out var rem);
            var vehDowntime = activeDowntimesToday.FirstOrDefault(d => d.VehicleId == v.Id);
            bool hasFullDayDowntime = vehDowntime != null && !vehDowntime.IsPartialDay;

            bool isInactive = v.Status == VehicleStatus.Inactive;
            bool isGrounded = !isInactive && (v.Status == VehicleStatus.UnderMaintenance || v.Status == VehicleStatus.Impounded || v.Status == VehicleStatus.Suspended || hasFullDayDowntime);

            var assign = activeAssignments
                .Where(a => a.VehicleId == v.Id)
                .OrderBy(a => a.IsCoDriver)
                .FirstOrDefault();

            int? driverId = rem?.DriverId ?? assign?.DriverId;
            Domain.Entities.Driver? resolvedDriver = rem?.Driver ?? assign?.Driver;
            if (resolvedDriver == null && driverId.HasValue)
            {
                driverById.TryGetValue(driverId.Value, out resolvedDriver);
            }

            string driverName = resolvedDriver?.FullName ?? "Unassigned";
            string? driverStatusStr = resolvedDriver?.Status.ToString();
            string? driverTypeStr = resolvedDriver?.DriverType.ToString();

            bool hasAssignedActiveDriver = resolvedDriver != null && activeDriverIds.Contains(resolvedDriver.Id);
            if (hasAssignedActiveDriver)
            {
                assignedActiveDriverIdsToday.Add(resolvedDriver!.Id);
            }
            foreach (var a in activeAssignments.Where(x => x.VehicleId == v.Id && activeDriverIds.Contains(x.DriverId)))
            {
                assignedActiveDriverIdsToday.Add(a.DriverId);
            }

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

            if (isInactive) inactiveVehiclesCount++;
            else if (isGrounded) groundedVehiclesCount++;
            else activeVehiclesCount++;

            if (isGrounded || isExempted) groundedExemptedCount++;

            if (!isInactive && !isGrounded && !hasAssignedActiveDriver)
            {
                unassignedActiveVehiclesCount++;
            }

            string shiftStatus = hasOffRoadShift || isGrounded
                ? "VehicleOffRoad"
                : hasHolidayOff
                    ? "HolidayOff"
                    : hasPartialShift
                        ? "PartialShift"
                        : hasWorkedShift
                            ? "Worked"
                            : "Active";

            decimal todayTargetKes = (isExempted || isPendingHoliday)
                ? 0m
                : (rem != null ? rem.GetEffectiveTarget() : Math.Max(0m, v.ExpectedDailyRemittance));

            decimal prepaymentAppliedKes = rem?.Allocations?
                .Where(a => a.Status == PaymentAllocationStatus.Active && a.VehiclePrepaymentId != null)
                .Sum(a => a.AllocatedAmount) ?? 0m;

            decimal collectedKes = rem?.GetAuthoritativeAllocatedAmount() ?? 0m;

            todayExpectedKes += todayTargetKes;
            todayCollectedKes += collectedKes;

            string remittanceStatus = isPendingHoliday
                ? "PendingHoliday"
                : isExempted
                    ? "Exempted"
                    : (todayTargetKes > 0m && collectedKes >= todayTargetKes && prepaymentAppliedKes > 0m)
                        ? "Prepaid"
                        : (todayTargetKes > 0m && collectedKes >= todayTargetKes)
                            ? "Settled"
                            : (collectedKes > 0m && collectedKes < todayTargetKes)
                                ? "Shortfall"
                                : "Pending";

            string? statusNote = isPendingHoliday
                ? "Holiday Decision Pending"
                : vehDowntime?.Reason
                  ?? shifts.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s.OccurrenceReason))?.OccurrenceReason
                  ?? (v.Status == VehicleStatus.UnderMaintenance ? "Grounded · Under Maintenance"
                      : v.Status == VehicleStatus.Impounded ? "Grounded · Impounded"
                      : v.Status == VehicleStatus.Suspended ? "Grounded · Suspended"
                      : isInactive ? "Vehicle Inactive"
                      : null);

            arrearsByVehicle.TryGetValue(v.Id, out decimal openArrears);

            decimal vMtdTarget = 0m, vMtdCollected = 0m, vMtdDirectExp = 0m, vDriverLoan = 0m;
            int groundedDays = 0;

            if (includeFinancials)
            {
                var vRems = mtdRemittances.Where(r => r.VehicleId == v.Id).ToList();
                vMtdTarget = vRems
                    .Where(r => r.Status != DailyRemittanceStatus.Exempted && r.Status != DailyRemittanceStatus.PendingHolidayDecision && !r.IsHolidayDecisionPending)
                    .Sum(r => r.GetEffectiveTarget());
                vMtdCollected = vRems.Sum(r => r.GetAuthoritativeAllocatedAmount());
                vMtdDirectExp = directVehicleExpenses.Where(e => e.VehicleId == v.Id).Sum(e => e.Amount);

                var groundedDaysSet = new HashSet<DateTime>();
                foreach (var r in vRems)
                {
                    if (r.Status == DailyRemittanceStatus.Exempted || r.DriverShifts.Any(s => s.ScheduleStatus == ScheduleStatus.VehicleOffRoad))
                        groundedDaysSet.Add(r.RemittanceDate.Date);
                }
                foreach (var dt in mtdDowntimes.Where(d => d.VehicleId == v.Id && !d.IsPartialDay))
                {
                    var dStart = dt.StartDate.Date < mtdStart ? mtdStart : dt.StartDate.Date;
                    var dEnd = (dt.EndDate?.Date ?? todayEat) > todayEat ? todayEat : (dt.EndDate?.Date ?? todayEat);
                    for (var cur = dStart; cur <= dEnd; cur = cur.AddDays(1))
                        groundedDaysSet.Add(cur);
                }
                groundedDays = groundedDaysSet.Count;

                if (driverId.HasValue && loanByDriver.TryGetValue(driverId.Value, out decimal drvLoanBal))
                {
                    vDriverLoan = drvLoanBal;
                }

                mtdTargetTotalKes += vMtdTarget;
                mtdCollectedTotalKes += vMtdCollected;
                mtdDirectExpensesTotalKes += vMtdDirectExp;
            }

            fleetRows.Add(new OwnerUnifiedFleetRowDto(
                VehicleId: v.Id,
                RemittanceId: rem?.Id,
                RegistrationNumber: v.RegistrationNumber,
                AssignedDriverName: driverName,
                DriverStatus: driverStatusStr,
                DriverType: driverTypeStr,
                ShiftStatus: shiftStatus,
                TodayTargetKes: todayTargetKes,
                TodayCollectedKes: collectedKes,
                PrepaymentApplied2120Kes: prepaymentAppliedKes,
                RemittanceStatus: remittanceStatus,
                StatusNote: statusNote,
                MtdCollectedKes: vMtdCollected,
                MtdDirectExpensesKes: vMtdDirectExp,
                MtdNetContributionKes: vMtdCollected - vMtdDirectExp,
                OpenArrearsKes: openArrears,
                DriverLoan1130Kes: vDriverLoan,
                GroundedDays: groundedDays
            ));
        }

        // Preserve MTD collections & direct vehicle expenses for vehicles sold/decommissioned mid-month so MTD P&L stays accurate
        if (includeFinancials)
        {
            var activeFleetIds = allVehicles.Select(v => v.Id).ToHashSet();
            var disposedMtdRemittances = mtdRemittances.Where(r => !activeFleetIds.Contains(r.VehicleId));
            foreach (var r in disposedMtdRemittances)
            {
                if (r.Status != DailyRemittanceStatus.Exempted && !r.IsHolidayDecisionPending && r.Status != DailyRemittanceStatus.PendingHolidayDecision)
                    mtdTargetTotalKes += r.GetEffectiveTarget();
                mtdCollectedTotalKes += r.ActualRemittedAmount > 0m ? r.ActualRemittedAmount : r.GetAuthoritativeAllocatedAmount();
            }
            mtdDirectExpensesTotalKes += directVehicleExpenses
                .Where(e => e.VehicleId.HasValue && !activeFleetIds.Contains(e.VehicleId.Value))
                .Sum(e => e.Amount);
        }

        int assignedActiveDriversCount = assignedActiveDriverIdsToday.Count;
        int unassignedActiveDriversCount = Math.Max(0, activeDriversCount - assignedActiveDriversCount);

        decimal todayCollectionRatePct = todayExpectedKes > 0m
            ? Math.Round((todayCollectedKes / todayExpectedKes) * 100m, 1)
            : (todayCollectedKes > 0m ? 100m : 0m);

        decimal prepayments2120Kes = 0m;
        decimal businessLoansKes = 0m;
        decimal saccoMonthlyFeesKes = 0m;
        decimal unallocatedInflowsKes = 0m;
        int unallocatedInflowsCount = 0;
        decimal mpesaKes = 0m, bankKes = 0m, cashKes = 0m;

        if (includeFinancials)
        {
            prepayments2120Kes = await _dbContext.VehiclePrepayments
                .AsNoTracking()
                .Where(p => p.LiabilityBalance > 0m)
                .SumAsync(p => p.LiabilityBalance);

            businessLoansKes = await _dbContext.BusinessLoans
                .AsNoTracking()
                .Where(l => l.Status == LoanStatus.Active && l.OutstandingPrincipal > 0m)
                .SumAsync(l => l.OutstandingPrincipal);

            decimal postedMtdSacco = mtdExpenses
                .Where(e => e.Category == ExpenseCategory.SaccoLeviesAndFees)
                .Sum(e => e.Amount);
            saccoMonthlyFeesKes = postedMtdSacco > 0m
                ? postedMtdSacco
                : saccoMonthlyFeePerVehicle * (activeVehiclesCount + groundedExemptedCount);

            var unallocatedTxns = await _dbContext.BankTransactions
                .AsNoTracking()
                .Where(t => t.Status == BankTransactionStatus.NeedsReview || t.Status == BankTransactionStatus.MatchedPendingConfirmation)
                .Select(t => t.Amount)
                .ToListAsync();
            unallocatedInflowsKes = unallocatedTxns.Sum();
            unallocatedInflowsCount = unallocatedTxns.Count;

            var mtdPayments = await _dbContext.Payments
                .AsNoTracking()
                .Include(p => p.BankTransaction)
                .Where(p => p.Status == PaymentStatus.Confirmed && p.PaymentDate >= mtdStart && p.PaymentDate <= todayEat.AddDays(1).AddTicks(-1))
                .ToListAsync();

            foreach (var p in mtdPayments)
            {
                string hint = $"{p.BankTransaction?.SourceChannel} {p.BankTransaction?.BankName} {p.Notes}";
                if (hint.Contains("mpesa", StringComparison.OrdinalIgnoreCase) || hint.Contains("m-pesa", StringComparison.OrdinalIgnoreCase) || hint.Contains("paybill", StringComparison.OrdinalIgnoreCase))
                    mpesaKes += p.Amount;
                else if (p.BankTransactionId.HasValue || hint.Contains("bank", StringComparison.OrdinalIgnoreCase) || hint.Contains("equity", StringComparison.OrdinalIgnoreCase) || hint.Contains("kcb", StringComparison.OrdinalIgnoreCase))
                    bankKes += p.Amount;
                else
                    cashKes += p.Amount;
            }
        }

        decimal mtdNetContributionTotalKes = mtdCollectedTotalKes - mtdDirectExpensesTotalKes;
        decimal fleetNetProfitMtdKes = includeFinancials ? (mtdNetContributionTotalKes - generalOverheadMtdKes) : 0m;

        var summaryStrip = new OwnerSummaryStripDto(
            TodayCollectedKes: todayCollectedKes,
            TodayExpectedKes: todayExpectedKes,
            TodayCollectionRatePct: todayCollectionRatePct,
            ActiveVehiclesCount: activeVehiclesCount,
            TotalVehiclesCount: allVehicles.Count,
            GroundedVehiclesCount: groundedVehiclesCount,
            InactiveVehiclesCount: inactiveVehiclesCount,
            GroundedExemptedCount: groundedExemptedCount,
            ActiveDriversCount: activeDriversCount,
            TotalDriversCount: totalDriversCount,
            AssignedActiveDriversCount: assignedActiveDriversCount,
            UnassignedActiveDriversCount: unassignedActiveDriversCount,
            UnassignedActiveVehiclesCount: unassignedActiveVehiclesCount,
            TotalOpenRemittanceArrearsKes: totalOpenArrearsKes,
            MtdNetProfitKes: fleetNetProfitMtdKes,
            ActiveDriverLoans1130Kes: activeDriverLoans1130Kes,
            TomorrowPrepayments2120Kes: prepayments2120Kes,
            BusinessLoansOutstandingKes: businessLoansKes,
            SaccoMonthlyFeesKes: saccoMonthlyFeesKes,
            UnallocatedInflowsKes: unallocatedInflowsKes,
            UnallocatedInflowsCount: unallocatedInflowsCount
        );

        var mtdTotals = new OwnerMtdTotalsDto(
            MtdTargetKes: mtdTargetTotalKes,
            MtdCollectedKes: mtdCollectedTotalKes,
            MtdDirectExpensesKes: mtdDirectExpensesTotalKes,
            MtdNetContributionKes: mtdNetContributionTotalKes,
            GeneralOverheadMtdKes: generalOverheadMtdKes,
            FleetNetProfitMtdKes: fleetNetProfitMtdKes,
            ChannelSplitMtd: new OwnerChannelSplitDto(mpesaKes, bankKes, cashKes)
        );

        return new OwnerOverviewDto(
            BusinessDateEat: todayEat,
            MtdStartEat: mtdStart,
            CanViewFinancials: includeFinancials,
            SummaryStrip: summaryStrip,
            FleetRows: fleetRows,
            MtdTotals: mtdTotals
        );
    }
}
