using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ClosedXML.Excel;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Data;

namespace FleetLedger.Infrastructure.Services;

public class ReportService(FleetLedgerDbContext dbContext) : IReportService
{
    private readonly FleetLedgerDbContext _dbContext = dbContext;

    public async Task<VehicleProfitLossDto> GetVehicleProfitLossAsync(int vehicleId, DateTime startDate, DateTime endDate)
    {
        var start = startDate.Date;
        var end = endDate.Date;
        var endExclusive = end.AddDays(1);
        var today = DateTime.UtcNow.Date;
        var remittanceEnd = end > today ? today : end;

        var vehicle = await _dbContext.Vehicles
            .Include(v => v.Route)
            .Include(v => v.Assignments.Where(a => a.IsActive))
                .ThenInclude(a => a.Driver)
            .FirstOrDefaultAsync(v => v.Id == vehicleId)
            ?? throw new InvalidOperationException($"Vehicle ID {vehicleId} was not found.");

        string currentDriver = vehicle.Assignments.FirstOrDefault()?.Driver?.FullName ?? "Unassigned";

        // 1. Daily Remittances for Expected Target, Arrears, and Allocated Revenue
        var remittances = await _dbContext.DailyRemittances
            .Include(r => r.Allocations)
            .Include(r => r.Adjustments)
            .Include(r => r.DriverShifts)
            .Where(r => r.VehicleId == vehicleId && r.RemittanceDate >= start && r.RemittanceDate < endExclusive)
            .ToListAsync();

        bool healed = false;
        foreach (var r in remittances)
        {
            bool allGroundedOrOff = r.DriverShifts.Count > 0 && r.DriverShifts.All(s => s.IsDayOff || (s.ScheduleStatus == ScheduleStatus.Cancelled && !string.IsNullOrEmpty(s.OccurrenceReason)));
            if (allGroundedOrOff && (r.Status != DailyRemittanceStatus.Exempted || r.ExpectedAmount != 0m))
            {
                r.Status = DailyRemittanceStatus.Exempted;
                r.ExpectedAmount = 0m;
                healed = true;
            }
        }
        if (healed)
        {
            await _dbContext.SaveChangesAsync();
        }

        var dueRemittances = remittances
            .Where(r => r.RemittanceDate <= remittanceEnd && r.Status != DailyRemittanceStatus.Exempted)
            .ToList();

        decimal expectedRemittances = dueRemittances.Sum(r => r.GetEffectiveTarget());
        decimal outstandingArrears = dueRemittances
            .Where(r => r.Status != DailyRemittanceStatus.FullyPaid && r.Status != DailyRemittanceStatus.Overpaid)
            .Sum(r => r.GetAuthoritativeBalance());

        // Authoritative Allocated Remittances strictly for this vehicle within date range
        var allocations = await _dbContext.PaymentAllocations
            .Include(a => a.DailyRemittance)
            .Where(a => a.Status == PaymentAllocationStatus.Active)
            .Where(a => a.DailyRemittance.VehicleId == vehicleId)
            .Where(a => a.DailyRemittance.RemittanceDate >= start && a.DailyRemittance.RemittanceDate < endExclusive)
            .ToListAsync();

        decimal totalAllocatedFromAllocations = allocations.Sum(a => a.AllocatedAmount);
        decimal totalAllocatedFromRemittances = remittances.Sum(r => r.GetAuthoritativeAllocatedAmount());
        decimal totalAllocated = Math.Max(totalAllocatedFromAllocations, totalAllocatedFromRemittances);

        // 2. Direct vehicle expenses strictly within date range (net of completed supplier refunds)
        var expenses = await _dbContext.Expenses
            .Where(e => e.Status == ExpenseStatus.Active)
            .Where(e => e.ExpenseScope == ExpenseScope.Vehicle && e.VehicleId == vehicleId)
            .Where(e => e.ExpenseDate >= start && e.ExpenseDate < endExclusive)
            .ToListAsync();

        var expenseIds = expenses.Select(e => e.Id).ToList();
        var refundsByExpenseId = expenseIds.Count > 0
            ? await _dbContext.FinancialReversalRecords
                .Where(r => r.EntityType == ReversalEntityType.SupplierRefund
                         && r.Status == FinancialReversalStatus.Completed
                         && expenseIds.Contains(r.EntityId))
                .GroupBy(r => r.EntityId)
                .Select(g => new { ExpenseId = g.Key, Refunded = g.Sum(r => r.ReversedAmount) })
                .ToDictionaryAsync(x => x.ExpenseId, x => x.Refunded)
            : new Dictionary<int, decimal>();

        decimal GetNetExpenseAmount(Expense e)
        {
            decimal refunded = refundsByExpenseId.TryGetValue(e.Id, out var rAmt) ? rAmt : 0m;
            return Math.Max(0m, e.Amount - refunded);
        }

        // Include any standalone MaintenanceRecords not linked to an Expense
        var standaloneMaintCost = await _dbContext.MaintenanceRecords
            .Where(m => m.VehicleId == vehicleId
                     && m.ExpenseId == null
                     && m.Status != MaintenanceStatus.Cancelled
                     && m.ServiceDate >= start && m.ServiceDate < endExclusive)
            .SumAsync(m => (decimal?)m.Cost) ?? 0m;

        decimal fuelCost = expenses.Where(e => e.Category == ExpenseCategory.Fuel).Sum(GetNetExpenseAmount);
        decimal maintenanceCost = expenses.Where(e =>
            e.Category == ExpenseCategory.Maintenance ||
            e.Category == ExpenseCategory.Repairs ||
            e.Category == ExpenseCategory.Tyres ||
            e.Category == ExpenseCategory.SpareParts).Sum(GetNetExpenseAmount) + standaloneMaintCost;
        decimal directExpenses = expenses.Sum(GetNetExpenseAmount) + standaloneMaintCost;
        decimal otherCost = Math.Max(0m, directExpenses - fuelCost - maintenanceCost);

        decimal netOperatingResult = totalAllocated - directExpenses;
        decimal margin = totalAllocated > 0 ? Math.Round((netOperatingResult / totalAllocated) * 100m, 2) : 0.0m;

        return new VehicleProfitLossDto(
            VehicleId: vehicle.Id,
            RegistrationNumber: vehicle.RegistrationNumber,
            RouteName: vehicle.Route?.RouteName ?? "Unassigned Route",
            CurrentDriverName: currentDriver,
            TotalAllocatedRemittances: totalAllocated,
            DirectExpenses: directExpenses,
            NetOperatingResult: netOperatingResult,
            OperatingMarginPercentage: margin,
            FuelCost: fuelCost,
            MaintenanceCost: maintenanceCost,
            OtherCost: otherCost,
            ExpectedRemittances: expectedRemittances,
            OutstandingArrears: outstandingArrears
        );
    }

    public async Task<FleetProfitLossSummaryDto> GetFleetProfitLossSummaryAsync(DateTime startDate, DateTime endDate)
    {
        var start = startDate.Date;
        var end = endDate.Date;
        var endExclusive = end.AddDays(1);

        var vehicles = await _dbContext.Vehicles.OrderBy(v => v.RegistrationNumber).ToListAsync();
        var vehicleBreakdowns = new List<VehicleProfitLossDto>();

        foreach (var v in vehicles)
        {
            var vPnl = await GetVehicleProfitLossAsync(v.Id, start, end);
            vehicleBreakdowns.Add(vPnl);
        }

        // Fleet General expenses within date range (net of completed supplier refunds)
        var fleetGeneralExpensesList = await _dbContext.Expenses
            .Where(e => e.Status == ExpenseStatus.Active)
            .Where(e => e.ExpenseScope == ExpenseScope.FleetGeneral)
            .Where(e => e.ExpenseDate >= start && e.ExpenseDate < endExclusive)
            .ToListAsync();

        var fgExpenseIds = fleetGeneralExpensesList.Select(e => e.Id).ToList();
        var fgRefundsByExpenseId = fgExpenseIds.Count > 0
            ? await _dbContext.FinancialReversalRecords
                .Where(r => r.EntityType == ReversalEntityType.SupplierRefund
                         && r.Status == FinancialReversalStatus.Completed
                         && fgExpenseIds.Contains(r.EntityId))
                .GroupBy(r => r.EntityId)
                .Select(g => new { ExpenseId = g.Key, Refunded = g.Sum(r => r.ReversedAmount) })
                .ToDictionaryAsync(x => x.ExpenseId, x => x.Refunded)
            : new Dictionary<int, decimal>();

        decimal GetNetFgExpense(Expense e)
        {
            decimal refunded = fgRefundsByExpenseId.TryGetValue(e.Id, out var rAmt) ? rAmt : 0m;
            return Math.Max(0m, e.Amount - refunded);
        }

        decimal fgFuelCost = fleetGeneralExpensesList.Where(e => e.Category == ExpenseCategory.Fuel).Sum(GetNetFgExpense);
        decimal fgMaintCost = fleetGeneralExpensesList.Where(e =>
            e.Category == ExpenseCategory.Maintenance ||
            e.Category == ExpenseCategory.Repairs ||
            e.Category == ExpenseCategory.Tyres ||
            e.Category == ExpenseCategory.SpareParts).Sum(GetNetFgExpense);
        decimal fleetGeneralExpenses = fleetGeneralExpensesList.Sum(GetNetFgExpense);
        decimal fgOtherCost = Math.Max(0m, fleetGeneralExpenses - fgFuelCost - fgMaintCost);

        decimal totalExpected = vehicleBreakdowns.Sum(v => v.ExpectedRemittances);
        decimal totalArrears = vehicleBreakdowns.Sum(v => v.OutstandingArrears);
        decimal totalAllocated = vehicleBreakdowns.Sum(v => v.TotalAllocatedRemittances);
        decimal vehicleDirectExpenses = vehicleBreakdowns.Sum(v => v.DirectExpenses);
        decimal totalOperatingExpenses = vehicleDirectExpenses + fleetGeneralExpenses;
        decimal fleetNetOperatingResult = totalAllocated - totalOperatingExpenses;
        decimal margin = totalAllocated > 0 ? Math.Round((fleetNetOperatingResult / totalAllocated) * 100m, 2) : 0.0m;

        DateTime displayStart = start;
        if (displayStart <= new DateTime(2000, 1, 1))
        {
            var earliestRemit = await _dbContext.DailyRemittances.MinAsync(r => (DateTime?)r.RemittanceDate);
            var earliestExp = await _dbContext.Expenses.Where(e => e.Status == ExpenseStatus.Active).MinAsync(e => (DateTime?)e.ExpenseDate);
            if (earliestRemit.HasValue && earliestExp.HasValue)
                displayStart = earliestRemit.Value < earliestExp.Value ? earliestRemit.Value.Date : earliestExp.Value.Date;
            else if (earliestRemit.HasValue)
                displayStart = earliestRemit.Value.Date;
            else if (earliestExp.HasValue)
                displayStart = earliestExp.Value.Date;
            else
                displayStart = new DateTime(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1);
        }

        return new FleetProfitLossSummaryDto(
            PeriodStart: displayStart,
            PeriodEnd: end,
            TotalAllocatedRemittances: totalAllocated,
            VehicleDirectExpenses: vehicleDirectExpenses,
            FleetGeneralExpenses: fleetGeneralExpenses,
            TotalOperatingExpenses: totalOperatingExpenses,
            FleetNetOperatingResult: fleetNetOperatingResult,
            OperatingMarginPercentage: margin,
            VehicleBreakdowns: vehicleBreakdowns,
            TotalExpectedRemittances: totalExpected,
            TotalOutstandingArrears: totalArrears,
            FleetGeneralFuelCost: fgFuelCost,
            FleetGeneralMaintenanceCost: fgMaintCost,
            FleetGeneralOtherCost: fgOtherCost
        );
    }

    public async Task<IReadOnlyList<DriverComplianceScorecardDto>> GetDriverComplianceScorecardsAsync(DateTime startDate, DateTime endDate, int? driverId = null)
    {
        var start = startDate.Date;
        var end = endDate.Date;

        var query = _dbContext.Drivers
            .Include(d => d.Assignments.Where(a => a.IsActive))
                .ThenInclude(a => a.Vehicle)
            .AsQueryable();

        if (driverId.HasValue)
            query = query.Where(d => d.Id == driverId.Value);

        var drivers = await query.OrderBy(d => d.FullName).ToListAsync();
        var scorecards = new List<DriverComplianceScorecardDto>();

        foreach (var driver in drivers)
        {
            var assignedVehicleReg = driver.Assignments.FirstOrDefault()?.Vehicle?.RegistrationNumber ?? "Unassigned";

            // Query daily remittances for this driver in date range (primary driver or assigned shift)
            var remittances = await _dbContext.DailyRemittances
                .Include(r => r.Allocations)
                    .ThenInclude(a => a.Payment)
                .Include(r => r.DriverShifts)
                .Where(r => (r.DriverId == driver.Id || r.DriverShifts.Any(s => s.DriverId == driver.Id))
                         && r.RemittanceDate >= start && r.RemittanceDate <= end)
                .ToListAsync();

            int eligibleDays = 0;
            int daysMetTarget = 0;
            int daysUnderpaid = 0;
            int daysNoRemittance = 0;
            decimal cumulativeTarget = 0m;
            decimal cumulativeRemitted = 0m;
            decimal totalArrears = 0m;

            foreach (var r in remittances)
            {
                // Invariant: Non-exempt operating days only
                if (r.Status == DailyRemittanceStatus.Exempted)
                    continue;

                // An approved day off is not an eligible operating day for this driver
                var driverShift = r.DriverShifts.FirstOrDefault(s => s.DriverId == driver.Id);
                if (driverShift != null && driverShift.IsDayOff)
                    continue;

                eligibleDays++;

                // Track actual payments deposited by this driver (operational tracking)
                var activeAllocations = r.Allocations
                    .Where(a => a.Status == PaymentAllocationStatus.Active)
                    .ToList();

                decimal received = activeAllocations
                    .Where(a => a.Payment != null && (a.Payment.DriverId == driver.Id || (a.Payment.DriverId == 0 && r.DriverId == driver.Id)))
                    .Sum(a => a.AllocatedAmount);

                cumulativeRemitted += received;

                if (received > 0m)
                {
                    daysMetTarget++;
                }
                else
                {
                    daysNoRemittance++;
                }
            }

            decimal complianceRate = eligibleDays > 0
                ? Math.Round(((decimal)daysMetTarget / eligibleDays) * 100m, 2)
                : 0.0m;

            // Rule: Vehicles have daily remittance targets and deficits.
            // Drivers do not have individual daily remittance targets, nor do they inherit vehicle deficits as personal debt.
            cumulativeTarget = 0m;
            totalArrears = 0m;
            daysUnderpaid = 0;

            scorecards.Add(new DriverComplianceScorecardDto(
                DriverId: driver.Id,
                DriverName: driver.FullName,
                PhoneNumber: driver.PhoneNumber,
                AssignedVehicleRegistration: assignedVehicleReg,
                EligibleOperatingDays: eligibleDays,
                DaysMetTarget: daysMetTarget,
                DaysUnderpaid: daysUnderpaid,
                DaysNoRemittance: daysNoRemittance,
                ComplianceRatePercentage: complianceRate,
                CumulativeTarget: cumulativeTarget,
                CumulativeRemitted: cumulativeRemitted,
                TotalArrears: totalArrears
            ));
        }

        return scorecards;
    }

    public async Task<ExportResultDto> ExportReportAsync(ExportRequestDto request)
    {
        string exportDir = Path.Combine(Path.GetTempPath(), "FleetLedger", "Exports");
        Directory.CreateDirectory(exportDir);

        string timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);

        return request.ReportType switch
        {
            ReportType.FleetProfitLoss => await ExportFleetPnlAsync(request, exportDir, timestamp),
            ReportType.DriverCompliance => await ExportDriverComplianceAsync(request, exportDir, timestamp),
            ReportType.VehicleProfitLoss => await ExportVehiclePnlAsync(request, exportDir, timestamp),
            _ => await ExportFleetPnlAsync(request, exportDir, timestamp)
        };
    }

    private async Task<ExportResultDto> ExportFleetPnlAsync(ExportRequestDto request, string exportDir, string timestamp)
    {
        var data = await GetFleetProfitLossSummaryAsync(request.DateRange.StartDate, request.DateRange.EndDate);

        if (request.Format == ReportExportFormat.Excel)
        {
            string fileName = $"Fleet_PnL_{timestamp}.xlsx";
            string filePath = Path.Combine(exportDir, fileName);

            using var workbook = new XLWorkbook();
            var ws = workbook.Worksheets.Add("Fleet P&L");

            // Header banner
            ws.Cell(1, 1).Value = "FLEETLEDGER - FLEET PROFIT & LOSS STATEMENT";
            ws.Cell(1, 1).Style.Font.Bold = true;
            ws.Cell(1, 1).Style.Font.FontSize = 14;
            ws.Cell(2, 1).Value = $"Period: {data.PeriodStart:dd-MMM-yyyy} to {data.PeriodEnd:dd-MMM-yyyy}";
            ws.Cell(2, 1).Style.Font.Italic = true;

            // Table headers
            string[] headers = ["Matatu", "Route", "Driver", "Allocated Remittances", "Fuel Cost", "Maintenance Cost", "Other Cost", "Total Expenses", "Net Operating Result", "Margin %"];
            for (int i = 0; i < headers.Length; i++)
            {
                var cell = ws.Cell(4, i + 1);
                cell.Value = headers[i];
                cell.Style.Font.Bold = true;
                cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#1E293B");
                cell.Style.Font.FontColor = XLColor.White;
            }

            int row = 5;
            foreach (var v in data.VehicleBreakdowns)
            {
                ws.Cell(row, 1).Value = v.RegistrationNumber;
                ws.Cell(row, 2).Value = v.RouteName;
                ws.Cell(row, 3).Value = v.CurrentDriverName;
                ws.Cell(row, 4).Value = v.TotalAllocatedRemittances;
                ws.Cell(row, 4).Style.NumberFormat.Format = "KES #,##0.00";
                ws.Cell(row, 5).Value = v.FuelCost;
                ws.Cell(row, 5).Style.NumberFormat.Format = "KES #,##0.00";
                ws.Cell(row, 6).Value = v.MaintenanceCost;
                ws.Cell(row, 6).Style.NumberFormat.Format = "KES #,##0.00";
                ws.Cell(row, 7).Value = v.OtherCost;
                ws.Cell(row, 7).Style.NumberFormat.Format = "KES #,##0.00";
                ws.Cell(row, 8).Value = v.DirectExpenses;
                ws.Cell(row, 8).Style.NumberFormat.Format = "KES #,##0.00";
                ws.Cell(row, 9).Value = v.NetOperatingResult;
                ws.Cell(row, 9).Style.NumberFormat.Format = "KES #,##0.00";
                ws.Cell(row, 10).Value = $"{v.OperatingMarginPercentage:F1}%";
                row++;
            }

            // Summary Totals row
            ws.Cell(row, 1).Value = "TOTAL FLEET SUMMARY";
            ws.Cell(row, 1).Style.Font.Bold = true;
            ws.Cell(row, 4).Value = data.TotalAllocatedRemittances;
            ws.Cell(row, 4).Style.Font.Bold = true;
            ws.Cell(row, 4).Style.NumberFormat.Format = "KES #,##0.00";
            ws.Cell(row, 8).Value = data.TotalOperatingExpenses;
            ws.Cell(row, 8).Style.Font.Bold = true;
            ws.Cell(row, 8).Style.NumberFormat.Format = "KES #,##0.00";
            ws.Cell(row, 9).Value = data.FleetNetOperatingResult;
            ws.Cell(row, 9).Style.Font.Bold = true;
            ws.Cell(row, 9).Style.NumberFormat.Format = "KES #,##0.00";
            ws.Cell(row, 10).Value = $"{data.OperatingMarginPercentage:F1}%";
            ws.Cell(row, 10).Style.Font.Bold = true;

            ws.Columns().AdjustToContents();
            workbook.SaveAs(filePath);

            return new ExportResultDto(fileName, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", filePath);
        }
        else if (request.Format == ReportExportFormat.Csv)
        {
            string fileName = $"Fleet_PnL_{timestamp}.csv";
            string filePath = Path.Combine(exportDir, fileName);

            var sb = new StringBuilder();
            sb.AppendLine("RegistrationNumber,Route,Driver,AllocatedRemittances,FuelCost,MaintenanceCost,OtherCost,DirectExpenses,NetOperatingResult,MarginPercentage");

            foreach (var v in data.VehicleBreakdowns)
            {
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "{0},{1},{2},{3:F2},{4:F2},{5:F2},{6:F2},{7:F2},{8:F2},{9:F2}",
                    EscapeCsv(v.RegistrationNumber),
                    EscapeCsv(v.RouteName),
                    EscapeCsv(v.CurrentDriverName),
                    v.TotalAllocatedRemittances,
                    v.FuelCost,
                    v.MaintenanceCost,
                    v.OtherCost,
                    v.DirectExpenses,
                    v.NetOperatingResult,
                    v.OperatingMarginPercentage
                ));
            }

            sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "TOTAL,Fleet Consolidated,All Drivers,{0:F2},0.00,0.00,0.00,{1:F2},{2:F2},{3:F2}",
                data.TotalAllocatedRemittances,
                data.TotalOperatingExpenses,
                data.FleetNetOperatingResult,
                data.OperatingMarginPercentage
            ));

            await File.WriteAllTextAsync(filePath, sb.ToString(), Encoding.UTF8);
            return new ExportResultDto(fileName, "text/csv", filePath);
        }
        else
        {
            // Printable HTML
            string fileName = $"Fleet_PnL_{timestamp}.html";
            string filePath = Path.Combine(exportDir, fileName);

            var html = GenerateHtmlPnlReport(data);
            await File.WriteAllTextAsync(filePath, html, Encoding.UTF8);
            return new ExportResultDto(fileName, "text/html", filePath);
        }
    }

    private async Task<ExportResultDto> ExportDriverComplianceAsync(ExportRequestDto request, string exportDir, string timestamp)
    {
        var data = await GetDriverComplianceScorecardsAsync(request.DateRange.StartDate, request.DateRange.EndDate, request.TargetDriverId);

        if (request.Format == ReportExportFormat.Excel)
        {
            string fileName = $"Driver_Scorecard_{timestamp}.xlsx";
            string filePath = Path.Combine(exportDir, fileName);

            using var workbook = new XLWorkbook();
            var ws = workbook.Worksheets.Add("Driver Scorecard");

            ws.Cell(1, 1).Value = "FLEETLEDGER - DRIVER COMPLIANCE & ARREARS SCORECARD";
            ws.Cell(1, 1).Style.Font.Bold = true;
            ws.Cell(1, 1).Style.Font.FontSize = 14;
            ws.Cell(2, 1).Value = $"Period: {request.DateRange.StartDate:dd-MMM-yyyy} to {request.DateRange.EndDate:dd-MMM-yyyy}";
            ws.Cell(2, 1).Style.Font.Italic = true;

            string[] headers = ["Driver Name", "Phone", "Assigned Matatu", "Eligible Days", "Target Met", "Underpaid", "No Remittance", "Compliance %", "Target", "Remitted", "Arrears", "Reliability Tier"];
            for (int i = 0; i < headers.Length; i++)
            {
                var cell = ws.Cell(4, i + 1);
                cell.Value = headers[i];
                cell.Style.Font.Bold = true;
                cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#1E293B");
                cell.Style.Font.FontColor = XLColor.White;
            }

            int row = 5;
            foreach (var d in data)
            {
                ws.Cell(row, 1).Value = d.DriverName;
                ws.Cell(row, 2).Value = d.PhoneNumber;
                ws.Cell(row, 3).Value = d.AssignedVehicleRegistration;
                ws.Cell(row, 4).Value = d.EligibleOperatingDays;
                ws.Cell(row, 5).Value = d.DaysMetTarget;
                ws.Cell(row, 6).Value = d.DaysUnderpaid;
                ws.Cell(row, 7).Value = d.DaysNoRemittance;
                ws.Cell(row, 8).Value = $"{d.ComplianceRatePercentage:F1}%";
                ws.Cell(row, 9).Value = d.CumulativeTarget;
                ws.Cell(row, 9).Style.NumberFormat.Format = "KES #,##0.00";
                ws.Cell(row, 10).Value = d.CumulativeRemitted;
                ws.Cell(row, 10).Style.NumberFormat.Format = "KES #,##0.00";
                ws.Cell(row, 11).Value = d.TotalArrears;
                ws.Cell(row, 11).Style.NumberFormat.Format = "KES #,##0.00";
                ws.Cell(row, 12).Value = d.ReliabilityTier.ToString();
                row++;
            }

            ws.Columns().AdjustToContents();
            workbook.SaveAs(filePath);

            return new ExportResultDto(fileName, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", filePath);
        }
        else if (request.Format == ReportExportFormat.Csv)
        {
            string fileName = $"Driver_Scorecard_{timestamp}.csv";
            string filePath = Path.Combine(exportDir, fileName);

            var sb = new StringBuilder();
            sb.AppendLine("DriverName,PhoneNumber,AssignedVehicle,EligibleDays,DaysMetTarget,DaysUnderpaid,DaysNoRemittance,ComplianceRatePercentage,CumulativeTarget,CumulativeRemitted,TotalArrears,ReliabilityTier");

            foreach (var d in data)
            {
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "{0},{1},{2},{3},{4},{5},{6},{7:F2},{8:F2},{9:F2},{10:F2},{11}",
                    EscapeCsv(d.DriverName),
                    EscapeCsv(d.PhoneNumber),
                    EscapeCsv(d.AssignedVehicleRegistration),
                    d.EligibleOperatingDays,
                    d.DaysMetTarget,
                    d.DaysUnderpaid,
                    d.DaysNoRemittance,
                    d.ComplianceRatePercentage,
                    d.CumulativeTarget,
                    d.CumulativeRemitted,
                    d.TotalArrears,
                    d.ReliabilityTier
                ));
            }

            await File.WriteAllTextAsync(filePath, sb.ToString(), Encoding.UTF8);
            return new ExportResultDto(fileName, "text/csv", filePath);
        }
        else
        {
            string fileName = $"Driver_Scorecard_{timestamp}.html";
            string filePath = Path.Combine(exportDir, fileName);

            var html = GenerateHtmlDriverScorecard(data, request.DateRange.StartDate, request.DateRange.EndDate);
            await File.WriteAllTextAsync(filePath, html, Encoding.UTF8);
            return new ExportResultDto(fileName, "text/html", filePath);
        }
    }

    private async Task<ExportResultDto> ExportVehiclePnlAsync(ExportRequestDto request, string exportDir, string timestamp)
    {
        if (!request.TargetVehicleId.HasValue)
            return await ExportFleetPnlAsync(request, exportDir, timestamp);

        var v = await GetVehicleProfitLossAsync(request.TargetVehicleId.Value, request.DateRange.StartDate, request.DateRange.EndDate);

        if (request.Format == ReportExportFormat.Excel)
        {
            string fileName = $"Vehicle_PnL_{v.RegistrationNumber}_{timestamp}.xlsx";
            string filePath = Path.Combine(exportDir, fileName);

            using var workbook = new XLWorkbook();
            var ws = workbook.Worksheets.Add("Vehicle P&L");

            ws.Cell(1, 1).Value = $"FLEETLEDGER - P&L STATEMENT: {v.RegistrationNumber}";
            ws.Cell(1, 1).Style.Font.Bold = true;
            ws.Cell(1, 1).Style.Font.FontSize = 14;

            ws.Cell(3, 1).Value = "Metric";
            ws.Cell(3, 2).Value = "Value";
            ws.Row(3).Style.Font.Bold = true;

            ws.Cell(4, 1).Value = "Vehicle Registration";
            ws.Cell(4, 2).Value = v.RegistrationNumber;
            ws.Cell(5, 1).Value = "Route";
            ws.Cell(5, 2).Value = v.RouteName;
            ws.Cell(6, 1).Value = "Assigned Driver";
            ws.Cell(6, 2).Value = v.CurrentDriverName;

            ws.Cell(7, 1).Value = "Total Allocated Remittances";
            ws.Cell(7, 2).Value = v.TotalAllocatedRemittances;
            ws.Cell(7, 2).Style.NumberFormat.Format = "KES #,##0.00";

            ws.Cell(8, 1).Value = "Direct Expenses (Fuel)";
            ws.Cell(8, 2).Value = v.FuelCost;
            ws.Cell(8, 2).Style.NumberFormat.Format = "KES #,##0.00";

            ws.Cell(9, 1).Value = "Direct Expenses (Maintenance)";
            ws.Cell(9, 2).Value = v.MaintenanceCost;
            ws.Cell(9, 2).Style.NumberFormat.Format = "KES #,##0.00";

            ws.Cell(10, 1).Value = "Direct Expenses (Other)";
            ws.Cell(10, 2).Value = v.OtherCost;
            ws.Cell(10, 2).Style.NumberFormat.Format = "KES #,##0.00";

            ws.Cell(11, 1).Value = "Total Direct Expenses";
            ws.Cell(11, 2).Value = v.DirectExpenses;
            ws.Cell(11, 2).Style.NumberFormat.Format = "KES #,##0.00";

            ws.Cell(12, 1).Value = "Net Operating Result";
            ws.Cell(12, 2).Value = v.NetOperatingResult;
            ws.Cell(12, 2).Style.Font.Bold = true;
            ws.Cell(12, 2).Style.NumberFormat.Format = "KES #,##0.00";

            ws.Cell(13, 1).Value = "Operating Margin";
            ws.Cell(13, 2).Value = $"{v.OperatingMarginPercentage:F1}%";
            ws.Cell(13, 2).Style.Font.Bold = true;

            ws.Columns().AdjustToContents();
            workbook.SaveAs(filePath);

            return new ExportResultDto(fileName, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", filePath);
        }
        else
        {
            // Default to fleet CSV/HTML
            return await ExportFleetPnlAsync(request, exportDir, timestamp);
        }
    }

    private static string EscapeCsv(string value)
    {
        if (string.IsNullOrEmpty(value)) return "\"\"";
        if (value.Contains(',') || value.Contains('"') || value.Contains('\n') || value.Contains('\r'))
        {
            return $"\"{value.Replace("\"", "\"\"")}\"";
        }
        return value;
    }

    private static string GenerateHtmlPnlReport(FleetProfitLossSummaryDto data)
    {
        var sb = new StringBuilder();
        sb.AppendLine("<!DOCTYPE html><html><head><meta charset='utf-8'><title>Fleet P&L Statement</title>");
        sb.AppendLine("<style>");
        sb.AppendLine("body { font-family: -apple-system, BlinkMacSystemFont, 'Segoe UI', Roboto, Helvetica, Arial, sans-serif; margin: 30px; color: #1E293B; }");
        sb.AppendLine("h1 { color: #0F172A; font-size: 24px; margin-bottom: 4px; }");
        sb.AppendLine(".meta { color: #64748B; font-size: 14px; margin-bottom: 24px; }");
        sb.AppendLine("table { width: 100%; border-collapse: collapse; margin-top: 16px; font-size: 13px; }");
        sb.AppendLine("th { background-color: #1E293B; color: #FFFFFF; text-align: left; padding: 10px; }");
        sb.AppendLine("td { padding: 9px 10px; border-bottom: 1px solid #E2E8F0; }");
        sb.AppendLine("tr:nth-child(even) { background-color: #F8FAFC; }");
        sb.AppendLine(".num { text-align: right; }");
        sb.AppendLine(".total { font-weight: bold; background-color: #E2E8F0 !important; }");
        sb.AppendLine("@media print { button { display: none; } body { margin: 0; } }");
        sb.AppendLine("</style></head><body>");

        sb.AppendLine("<button onclick='window.print()' style='float:right; padding:8px 16px; background:#0F172A; color:#FFF; border:none; border-radius:4px; cursor:pointer;'>🖨️ Print to PDF</button>");
        sb.AppendLine("<h1>FleetLedger — Fleet Profit & Loss Statement</h1>");
        sb.AppendLine($"<div class='meta'>Period: {data.PeriodStart:dd-MMM-yyyy} to {data.PeriodEnd:dd-MMM-yyyy} | Generated: {DateTime.Now:dd-MMM-yyyy HH:mm}</div>");

        sb.AppendLine("<table>");
        sb.AppendLine("<tr><th>Matatu</th><th>Route</th><th>Driver</th><th class='num'>Remittances</th><th class='num'>Fuel</th><th class='num'>Maintenance</th><th class='num'>Total Expenses</th><th class='num'>Net Result</th><th class='num'>Margin</th></tr>");

        foreach (var v in data.VehicleBreakdowns)
        {
            sb.AppendLine($"<tr><td><strong>{v.RegistrationNumber}</strong></td><td>{v.RouteName}</td><td>{v.CurrentDriverName}</td><td class='num'>KES {v.TotalAllocatedRemittances:N2}</td><td class='num'>KES {v.FuelCost:N2}</td><td class='num'>KES {v.MaintenanceCost:N2}</td><td class='num'>KES {v.DirectExpenses:N2}</td><td class='num'><strong>KES {v.NetOperatingResult:N2}</strong></td><td class='num'>{v.OperatingMarginPercentage:F1}%</td></tr>");
        }

        sb.AppendLine($"<tr class='total'><td>TOTAL</td><td colspan='2'>Fleet Consolidated</td><td class='num'>KES {data.TotalAllocatedRemittances:N2}</td><td class='num'>-</td><td class='num'>-</td><td class='num'>KES {data.TotalOperatingExpenses:N2}</td><td class='num'>KES {data.FleetNetOperatingResult:N2}</td><td class='num'>{data.OperatingMarginPercentage:F1}%</td></tr>");
        sb.AppendLine("</table></body></html>");

        return sb.ToString();
    }

    private static string GenerateHtmlDriverScorecard(IReadOnlyList<DriverComplianceScorecardDto> data, DateTime start, DateTime end)
    {
        var sb = new StringBuilder();
        sb.AppendLine("<!DOCTYPE html><html><head><meta charset='utf-8'><title>Driver Compliance Scorecard</title>");
        sb.AppendLine("<style>");
        sb.AppendLine("body { font-family: -apple-system, BlinkMacSystemFont, 'Segoe UI', Roboto, Helvetica, Arial, sans-serif; margin: 30px; color: #1E293B; }");
        sb.AppendLine("h1 { color: #0F172A; font-size: 24px; margin-bottom: 4px; }");
        sb.AppendLine(".meta { color: #64748B; font-size: 14px; margin-bottom: 24px; }");
        sb.AppendLine("table { width: 100%; border-collapse: collapse; margin-top: 16px; font-size: 13px; }");
        sb.AppendLine("th { background-color: #1E293B; color: #FFFFFF; text-align: left; padding: 10px; }");
        sb.AppendLine("td { padding: 9px 10px; border-bottom: 1px solid #E2E8F0; }");
        sb.AppendLine(".num { text-align: right; }");
        sb.AppendLine(".badge { padding: 2px 8px; border-radius: 9999px; font-size: 11px; font-weight: bold; }");
        sb.AppendLine(".reliable { background: #DCFCE7; color: #15803D; }");
        sb.AppendLine(".fair { background: #FEF9C3; color: #A16207; }");
        sb.AppendLine(".highrisk { background: #FEE2E2; color: #B91C1C; }");
        sb.AppendLine("@media print { button { display: none; } body { margin: 0; } }");
        sb.AppendLine("</style></head><body>");

        sb.AppendLine("<button onclick='window.print()' style='float:right; padding:8px 16px; background:#0F172A; color:#FFF; border:none; border-radius:4px; cursor:pointer;'>🖨️ Print to PDF</button>");
        sb.AppendLine("<h1>FleetLedger — Driver Remittance Compliance Scorecard</h1>");
        sb.AppendLine($"<div class='meta'>Period: {start:dd-MMM-yyyy} to {end:dd-MMM-yyyy} | Generated: {DateTime.Now:dd-MMM-yyyy HH:mm}</div>");

        sb.AppendLine("<table>");
        sb.AppendLine("<tr><th>Driver Name</th><th>Assigned Vehicle</th><th class='num'>Operating Days</th><th class='num'>Days Remitted</th><th class='num'>No Remit</th><th class='num'>Activity Rate %</th><th class='num'>Total Remitted</th><th>Tier</th></tr>");

        foreach (var d in data)
        {
            string badgeClass = d.ReliabilityTier switch
            {
                DriverReliabilityTier.Reliable => "reliable",
                DriverReliabilityTier.Fair => "fair",
                _ => "highrisk"
            };

            sb.AppendLine($"<tr><td><strong>{d.DriverName}</strong><br><small>{d.PhoneNumber}</small></td><td>{d.AssignedVehicleRegistration}</td><td class='num'>{d.EligibleOperatingDays}</td><td class='num'>{d.DaysMetTarget}</td><td class='num'>{d.DaysNoRemittance}</td><td class='num'><strong>{d.ComplianceRatePercentage:F1}%</strong></td><td class='num'>KES {d.CumulativeRemitted:N2}</td><td><span class='badge {badgeClass}'>{d.ReliabilityTier}</span></td></tr>");
        }

        sb.AppendLine("</table></body></html>");
        return sb.ToString();
    }
}
