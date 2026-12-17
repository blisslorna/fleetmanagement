using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Xunit;
using FleetLedger.Application.Common;
using FleetLedger.Application.DTOs;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Infrastructure.Services;

namespace FleetLedger.Tests;

public class VehicleDisposalWorkflowTests
{
    private static FleetLedgerDbContext CreateDb(string dbName)
    {
        var options = new DbContextOptionsBuilder<FleetLedgerDbContext>()
            .UseInMemoryDatabase(dbName)
            .Options;
        return new FleetLedgerDbContext(options);
    }

    [Fact]
    public async Task DisposeVehicle_RetiresVehicle_UnassignsDriver_PreservesArrearsAndLoan_CancelsFutureItems_AndAudits()
    {
        var dbName = nameof(DisposeVehicle_RetiresVehicle_UnassignsDriver_PreservesArrearsAndLoan_CancelsFutureItems_AndAudits);
        await using var db = CreateDb(dbName);
        var audit = new AuditService(db);
        var todayEat = BusinessTime.GetCurrentBusinessDateEat();
        var saleDate = DateOnly.FromDateTime(todayEat);

        var driver = new Driver { FullName = "Samuel Mwangi", NationalId = "22334455", PhoneNumber = "0711223344", Status = DriverStatus.Active };
        var vehicle = new Vehicle { RegistrationNumber = "KDA 777S", Make = "Toyota", Model = "HiAce", Year = 2021, ExpectedDailyRemittance = 8000m, Status = VehicleStatus.Active };
        db.Drivers.Add(driver);
        db.Vehicles.Add(vehicle);
        await db.SaveChangesAsync();

        var assignment = new DriverVehicleAssignment { DriverId = driver.Id, VehicleId = vehicle.Id, StartDate = todayEat.AddDays(-30), Status = AssignmentStatus.Active };
        db.DriverVehicleAssignments.Add(assignment);

        // Pre-sale unpaid remittance arrears (yesterday)
        var pastArrears = new DailyRemittance
        {
            VehicleId = vehicle.Id,
            DriverId = driver.Id,
            RemittanceDate = todayEat.AddDays(-1),
            ExpectedAmount = 8000m,
            CachedAllocatedAmount = 3000m,
            ActualRemittedAmount = 3000m,
            Status = DailyRemittanceStatus.Underpaid
        };
        // Unworked future-dated remittance target (today)
        var futureTarget = new DailyRemittance
        {
            VehicleId = vehicle.Id,
            DriverId = driver.Id,
            RemittanceDate = todayEat,
            ExpectedAmount = 8000m,
            CachedAllocatedAmount = 0m,
            ActualRemittedAmount = 0m,
            Status = DailyRemittanceStatus.Pending
        };
        db.DailyRemittances.AddRange(pastArrears, futureTarget);

        // Active 1130 driver loan (must stay untouched!)
        var loan = new DriverLoan
        {
            LoanReference = "DL-2026-901",
            DriverId = driver.Id,
            DisbursementDate = todayEat.AddDays(-10),
            PrincipalAmount = 20000m,
            OutstandingPrincipal = 15000m,
            Status = LoanStatus.Active
        };
        db.DriverLoans.Add(loan);

        // Future scheduled maintenance + downtime (must be cancelled!)
        var schedMaint = new MaintenanceRecord
        {
            VehicleId = vehicle.Id,
            ServiceDate = todayEat.AddDays(2),
            NextServiceDate = todayEat.AddDays(2),
            MaintenanceType = MaintenanceType.OilChange,
            Description = "Scheduled service",
            Cost = 4000m,
            Status = MaintenanceStatus.Scheduled
        };
        var schedDowntime = new VehicleDowntime
        {
            VehicleId = vehicle.Id,
            StartDate = todayEat.AddDays(2),
            DowntimeType = "Inspection",
            Reason = "Scheduled NTSA check",
            Status = "Scheduled"
        };
        db.MaintenanceRecords.Add(schedMaint);
        db.VehicleDowntimes.Add(schedDowntime);
        await db.SaveChangesAsync();

        var vehicleSvc = new VehicleService(db, audit);

        // 1. Pre-flight impact check
        var impactRes = await vehicleSvc.GetVehicleDisposalImpactAsync(vehicle.Id, saleDate);
        Assert.True(impactRes.IsSuccess);
        Assert.Equal(5000m, impactRes.Value!.OpenRemittanceArrearsKes);
        Assert.Equal(15000m, impactRes.Value.ActiveDriverLoan1130Kes);
        Assert.Equal(1, impactRes.Value.FutureScheduledMaintenanceCount);
        Assert.Equal(1, impactRes.Value.FutureScheduledDowntimeCount);
        Assert.Equal(1, impactRes.Value.FutureDailyTargetsCount);

        // 2. Execute disposal
        var disposeRes = await vehicleSvc.DisposeVehicleAsync(vehicle.Id, new DisposeVehicleRequestDto(
            SaleDate: saleDate,
            SalePriceKes: 1350000m,
            BuyerName: "Rift Valley Matatu SACCO",
            DisposalReference: "TIMS-2026-991",
            Notes: "Sold cleanly"), "1", "owner");

        Assert.True(disposeRes.IsSuccess, disposeRes.ErrorMessage);
        Assert.Equal(1, disposeRes.Value!.UnassignedAssignmentsCount);
        Assert.Equal(5000m, disposeRes.Value.OpenArrearsCarriedForwardKes);
        Assert.Equal(15000m, disposeRes.Value.ActiveDriverLoan1130PreservedKes);
        Assert.Equal(1, disposeRes.Value.CancelledMaintenanceCount);
        Assert.Equal(1, disposeRes.Value.CancelledDowntimeCount);
        Assert.Equal(1, disposeRes.Value.VoidedFutureRemittancesCount);

        // Verify persisted state
        var reloadedVeh = await db.Vehicles.FindAsync(vehicle.Id);
        Assert.NotNull(reloadedVeh);
        Assert.Equal(VehicleStatus.Sold, reloadedVeh!.Status);
        Assert.Equal(saleDate, reloadedVeh.SaleDate);
        Assert.Equal(1350000m, reloadedVeh.SalePriceKes);
        Assert.Equal("Rift Valley Matatu SACCO", reloadedVeh.BuyerName);

        var reloadedAssign = await db.DriverVehicleAssignments.FindAsync(assignment.Id);
        Assert.Equal(AssignmentStatus.Ended, reloadedAssign!.Status);

        var reloadedLoan = await db.DriverLoans.FindAsync(loan.Id);
        Assert.Equal(LoanStatus.Active, reloadedLoan!.Status);
        Assert.Equal(15000m, reloadedLoan.OutstandingPrincipal);

        var reloadedPast = await db.DailyRemittances.FindAsync(pastArrears.Id);
        Assert.Equal(DailyRemittanceStatus.Underpaid, reloadedPast!.Status);

        var reloadedFuture = await db.DailyRemittances.FindAsync(futureTarget.Id);
        Assert.Equal(DailyRemittanceStatus.Exempted, reloadedFuture!.Status);
        Assert.Equal(0m, reloadedFuture.ExpectedAmount);

        // 3. Action Center / Maintenance overdue alerts exclude sold vehicle & cancelled maintenance
        var maintSvc = new MaintenanceService(db, audit);
        var alerts = await maintSvc.GetOverdueMaintenanceAlertsAsync();
        Assert.DoesNotContain(alerts, a => a.VehicleId == vehicle.Id);

        // 4. DailyRemittance target generation skips Sold vehicle on/after SaleDate
        var remSvc = new DailyRemittanceService(db, new DriverAssignmentService(db, audit), audit);
        var nextDayRemits = await remSvc.GetOrCreateDailyRemittancesForDateAsync(todayEat.AddDays(1));
        Assert.DoesNotContain(nextDayRemits, r => r.VehicleId == vehicle.Id);

        // 5. Dashboard excludes Sold vehicle from active fleet & FleetRows, but STILL includes its 5,000 open arrears!
        var dashSvc = new DashboardService(db);
        var overview = await dashSvc.GetOwnerOverviewAsync("7d", includeFinancials: true);
        Assert.Equal(0, overview.SummaryStrip.TotalVehiclesCount);
        Assert.Empty(overview.FleetRows);
        Assert.Equal(5000m, overview.SummaryStrip.TotalOpenRemittanceArrearsKes);

        // 6. Audit log recorded VehicleDisposed
        var auditEntry = await db.AuditLogs.FirstOrDefaultAsync(a => a.Action == "VehicleDisposed" && a.EntityId == vehicle.Id.ToString());
        Assert.NotNull(auditEntry);
        using var metaDoc = System.Text.Json.JsonDocument.Parse(auditEntry!.MetadataJson!);
        Assert.Equal("Fleet & Vehicles", metaDoc.RootElement.GetProperty("Category").GetString());
        Assert.Contains("KDA 777S", auditEntry.Description);
    }

    [Fact]
    public async Task DisposeVehicle_BlocksSaleDateInsideClosedAccountingPeriod()
    {
        await using var db = CreateDb(nameof(DisposeVehicle_BlocksSaleDateInsideClosedAccountingPeriod));
        var audit = new AuditService(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDB 100L", Make = "Isuzu", Model = "NQR", Year = 2020, ExpectedDailyRemittance = 10000m, Status = VehicleStatus.Active };
        db.Vehicles.Add(vehicle);
        db.AccountingPeriods.Add(new AccountingPeriod
        {
            PeriodCode = "2026-10",
            StartDate = new DateTime(2026, 10, 1),
            EndDate = new DateTime(2026, 10, 31),
            Status = AccountingPeriodStatus.Closed
        });
        await db.SaveChangesAsync();

        var svc = new VehicleService(db, audit);
        var res = await svc.DisposeVehicleAsync(vehicle.Id, new DisposeVehicleRequestDto(new DateOnly(2026, 10, 15)), "1", "owner");
        Assert.False(res.IsSuccess);
        Assert.Contains("closed accounting period", res.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        var reloaded = await db.Vehicles.FindAsync(vehicle.Id);
        Assert.Equal(VehicleStatus.Active, reloaded!.Status);
    }

    [Theory]
    [InlineData(Prepayment2120HandlingMode.ApplyToArrears)]
    [InlineData(Prepayment2120HandlingMode.TransferToNewVehicle)]
    [InlineData(Prepayment2120HandlingMode.RefundToDriver)]
    public async Task DisposeVehicle_Handles2120Prepayments_AcrossAllThreeModes(Prepayment2120HandlingMode mode)
    {
        await using var db = CreateDb($"{nameof(DisposeVehicle_Handles2120Prepayments_AcrossAllThreeModes)}_{mode}");
        var audit = new AuditService(db);
        var todayEat = BusinessTime.GetCurrentBusinessDateEat();
        var saleDate = DateOnly.FromDateTime(todayEat);

        var driver = new Driver { FullName = "Grace Wanjiku", NationalId = "33445566", PhoneNumber = "0722334455", Status = DriverStatus.Active };
        var soldVeh = new Vehicle { RegistrationNumber = "KDC 200A", Make = "Toyota", Model = "HiAce", Year = 2020, ExpectedDailyRemittance = 5000m, Status = VehicleStatus.Active };
        var targetVeh = new Vehicle { RegistrationNumber = "KDC 201B", Make = "Toyota", Model = "HiAce", Year = 2022, ExpectedDailyRemittance = 5000m, Status = VehicleStatus.Active };
        db.Drivers.Add(driver);
        db.Vehicles.AddRange(soldVeh, targetVeh);
        await db.SaveChangesAsync();

        var pastArrears = new DailyRemittance
        {
            VehicleId = soldVeh.Id,
            DriverId = driver.Id,
            RemittanceDate = todayEat.AddDays(-2),
            ExpectedAmount = 5000m,
            CachedAllocatedAmount = 1000m,
            ActualRemittedAmount = 1000m,
            Status = DailyRemittanceStatus.Underpaid
        };
        db.DailyRemittances.Add(pastArrears);

        var prep = new VehiclePrepayment
        {
            PrepaymentReference = "PREP-DISP-001",
            VehicleId = soldVeh.Id,
            DriverId = driver.Id,
            OriginalAmount = 3000m,
            AvailableAmount = 3000m,
            LiabilityBalance = 3000m,
            Status = PrepaymentStatus.Available
        };
        db.VehiclePrepayments.Add(prep);
        await db.SaveChangesAsync();

        var svc = new VehicleService(db, audit);
        var res = await svc.DisposeVehicleAsync(soldVeh.Id, new DisposeVehicleRequestDto(
            SaleDate: saleDate,
            Prepayment2120Handling: mode,
            TargetVehicleId: mode == Prepayment2120HandlingMode.TransferToNewVehicle ? targetVeh.Id : null,
            RefundMethod: "M-Pesa"), "1", "owner");

        Assert.True(res.IsSuccess, res.ErrorMessage);
        Assert.Equal(3000m, res.Value!.Prepayment2120HandledKes);

        var reloadedPrep = await db.VehiclePrepayments.FindAsync(prep.Id);
        Assert.NotNull(reloadedPrep);

        if (mode == Prepayment2120HandlingMode.ApplyToArrears)
        {
            Assert.Equal(0m, reloadedPrep!.LiabilityBalance);
            Assert.Equal(3000m, reloadedPrep.RecognizedAmount);
            Assert.Equal(1000m, res.Value.OpenArrearsCarriedForwardKes); // 4000 arrears - 3000 applied = 1000
        }
        else if (mode == Prepayment2120HandlingMode.TransferToNewVehicle)
        {
            Assert.Equal(targetVeh.Id, reloadedPrep!.VehicleId);
            Assert.Equal(3000m, reloadedPrep.LiabilityBalance);
            Assert.Equal(4000m, res.Value.OpenArrearsCarriedForwardKes);
        }
        else if (mode == Prepayment2120HandlingMode.RefundToDriver)
        {
            Assert.Equal(0m, reloadedPrep!.LiabilityBalance);
            Assert.Equal(3000m, reloadedPrep.RefundedAmount);
            Assert.Equal(PrepaymentStatus.FullyRefunded, reloadedPrep.Status);
            Assert.Equal(4000m, res.Value.OpenArrearsCarriedForwardKes);
        }
    }

    [Theory]
    [InlineData(VehicleStatus.UnderMaintenance, "Repair")]
    [InlineData(VehicleStatus.Impounded, "Impound")]
    public async Task TemporaryGrounding_AndReturnToActive_SyncsTargetsDowntimeDashboardAndAudit(VehicleStatus groundingStatus, string expectedDowntimeType)
    {
        await using var db = CreateDb($"{nameof(TemporaryGrounding_AndReturnToActive_SyncsTargetsDowntimeDashboardAndAudit)}_{groundingStatus}");
        var audit = new AuditService(db);
        var todayEat = BusinessTime.GetCurrentBusinessDateEat();

        var driver = new Driver { FullName = "Peter Kamau", NationalId = "55667788", PhoneNumber = "0733445566", Status = DriverStatus.Active };
        var vehicle = new Vehicle { RegistrationNumber = "KDD 505M", Make = "Toyota", Model = "HiAce", Year = 2022, ExpectedDailyRemittance = 6000m, Status = VehicleStatus.Active };
        db.Drivers.Add(driver);
        db.Vehicles.Add(vehicle);
        await db.SaveChangesAsync();

        var assign = new DriverVehicleAssignment { DriverId = driver.Id, VehicleId = vehicle.Id, StartDate = todayEat.AddDays(-10), Status = AssignmentStatus.Active };
        db.DriverVehicleAssignments.Add(assign);

        // Existing 2120 prepayment must remain held during temporary grounding
        var prep = new VehiclePrepayment
        {
            PrepaymentReference = "PREP-HOLD-01",
            VehicleId = vehicle.Id,
            DriverId = driver.Id,
            OriginalAmount = 2000m,
            AvailableAmount = 2000m,
            LiabilityBalance = 2000m,
            Status = PrepaymentStatus.Available
        };
        db.VehiclePrepayments.Add(prep);
        await db.SaveChangesAsync();

        var svc = new VehicleService(db, audit);

        // 1. Ground vehicle -> keeps driver, exempts target, creates active downtime, holds 2120, increments GroundedVehiclesCount
        var groundRes = await svc.ChangeVehicleStatusAsync(new VehicleStatusChangeDto(
            VehicleId: vehicle.Id,
            NewStatus: groundingStatus,
            EffectiveDate: todayEat,
            Reason: "Police inspection / brake repair",
            ChangedBy: "owner"));
        Assert.True(groundRes.IsSuccess, groundRes.ErrorMessage);

        Assert.Equal(AssignmentStatus.Active, (await db.DriverVehicleAssignments.FindAsync(assign.Id))!.Status);
        Assert.Equal(2000m, (await db.VehiclePrepayments.FindAsync(prep.Id))!.LiabilityBalance);

        var activeDt = await db.VehicleDowntimes.FirstOrDefaultAsync(d => d.VehicleId == vehicle.Id && d.Status == "Active");
        Assert.NotNull(activeDt);
        Assert.Equal(expectedDowntimeType, activeDt!.DowntimeType);

        var todayRem = await db.DailyRemittances.Include(r => r.DriverShifts).FirstOrDefaultAsync(r => r.VehicleId == vehicle.Id && r.RemittanceDate == todayEat);
        Assert.NotNull(todayRem);
        Assert.Equal(0m, todayRem!.ExpectedAmount);
        Assert.Equal(DailyRemittanceStatus.Exempted, todayRem.Status);
        Assert.Contains(todayRem.DriverShifts, s => s.ScheduleStatus == ScheduleStatus.VehicleOffRoad);

        var dashSvc = new DashboardService(db);
        var groundedOverview = await dashSvc.GetOwnerOverviewAsync("7d", includeFinancials: true);
        Assert.Equal(1, groundedOverview.SummaryStrip.GroundedVehiclesCount);
        Assert.Equal(0, groundedOverview.SummaryStrip.ActiveVehiclesCount);

        // 2. Return to Active -> resolves downtime, resumes target, restores ActiveVehiclesCount
        var returnRes = await svc.ChangeVehicleStatusAsync(new VehicleStatusChangeDto(
            VehicleId: vehicle.Id,
            NewStatus: VehicleStatus.Active,
            EffectiveDate: todayEat,
            Reason: "Cleared and back on road",
            ChangedBy: "owner"));
        Assert.True(returnRes.IsSuccess, returnRes.ErrorMessage);

        Assert.Equal("Resolved", (await db.VehicleDowntimes.FindAsync(activeDt.Id))!.Status);
        var resumedRem = await db.DailyRemittances.Include(r => r.DriverShifts).FirstAsync(r => r.Id == todayRem.Id);
        Assert.Equal(6000m, resumedRem.ExpectedAmount);
        Assert.Equal(DailyRemittanceStatus.Pending, resumedRem.Status);
        Assert.Contains(resumedRem.DriverShifts, s => s.ScheduleStatus == ScheduleStatus.Scheduled);

        var activeOverview = await dashSvc.GetOwnerOverviewAsync("7d", includeFinancials: true);
        Assert.Equal(1, activeOverview.SummaryStrip.ActiveVehiclesCount);
        Assert.Equal(0, activeOverview.SummaryStrip.GroundedVehiclesCount);

        // 3. Audit trail recorded both transitions under Fleet & Vehicles
        var statusLogs = await db.AuditLogs.Where(a => a.Action == "VehicleStatusChanged" && a.EntityId == vehicle.Id.ToString()).ToListAsync();
        Assert.Equal(2, statusLogs.Count);
    }

    [Fact]
    public async Task ChangeStatusToDecommissioned_BlocksBypassWhen2120PrepaymentExists()
    {
        await using var db = CreateDb(nameof(ChangeStatusToDecommissioned_BlocksBypassWhen2120PrepaymentExists));
        var audit = new AuditService(db);
        var todayEat = BusinessTime.GetCurrentBusinessDateEat();

        var vehicle = new Vehicle { RegistrationNumber = "KDE 808D", Make = "Isuzu", Model = "Bus", Year = 2019, ExpectedDailyRemittance = 7000m, Status = VehicleStatus.Active };
        db.Vehicles.Add(vehicle);
        await db.SaveChangesAsync();

        db.VehiclePrepayments.Add(new VehiclePrepayment
        {
            PrepaymentReference = "PREP-BLOCK-01",
            VehicleId = vehicle.Id,
            OriginalAmount = 1500m,
            AvailableAmount = 1500m,
            LiabilityBalance = 1500m,
            Status = PrepaymentStatus.Available
        });
        await db.SaveChangesAsync();

        var svc = new VehicleService(db, audit);
        var simpleFlip = await svc.ChangeVehicleStatusAsync(new VehicleStatusChangeDto(vehicle.Id, VehicleStatus.Decommissioned, todayEat, "End of life", "owner"));
        Assert.False(simpleFlip.IsSuccess);
        Assert.Contains("2120", simpleFlip.ErrorMessage);
    }
}
