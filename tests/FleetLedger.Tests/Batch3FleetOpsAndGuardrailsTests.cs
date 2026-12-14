using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Xunit;
using FleetLedger.Application.Common;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.BankIntegration;
using FleetLedger.Infrastructure.BankIntegration.Parsers;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Infrastructure.Services;

namespace FleetLedger.Tests;

public class Batch3FleetOpsAndGuardrailsTests
{
    private static FleetLedgerDbContext CreateDb(string name)
    {
        var opts = new DbContextOptionsBuilder<FleetLedgerDbContext>()
            .UseInMemoryDatabase(name)
            .Options;
        return new FleetLedgerDbContext(opts);
    }

    [Fact]
    public async Task CoDrivers_SplitIndicativeTargetWithoutDoubling_AndStatementDoesNotDoubleCredit()
    {
        await using var db = CreateDb(nameof(CoDrivers_SplitIndicativeTargetWithoutDoubling_AndStatementDoesNotDoubleCredit));
        var audit = new AuditService(db);
        var assignSvc = new DriverAssignmentService(db, audit);
        var remSvc = new DailyRemittanceService(db, assignSvc, audit);
        var drvSvc = new DriverService(db, audit);

        var todayEat = BusinessTime.GetCurrentBusinessDateEat();
        var vehicle = new Vehicle { RegistrationNumber = "KCB 100A", ExpectedDailyRemittance = 3001m, Status = VehicleStatus.Active };
        var d1 = new Driver { FullName = "Primary Driver", PhoneNumber = "0711000001", Status = DriverStatus.Active };
        var d2 = new Driver { FullName = "Co Driver", PhoneNumber = "0711000002", Status = DriverStatus.Active };
        db.Vehicles.Add(vehicle);
        db.Drivers.AddRange(d1, d2);
        await db.SaveChangesAsync();

        db.DriverVehicleAssignments.AddRange(
            new DriverVehicleAssignment { DriverId = d1.Id, VehicleId = vehicle.Id, StartDate = todayEat.AddDays(-5), Status = AssignmentStatus.Active, IsCoDriver = false, ShiftType = ShiftType.Morning },
            new DriverVehicleAssignment { DriverId = d2.Id, VehicleId = vehicle.Id, StartDate = todayEat.AddDays(-5), Status = AssignmentStatus.Active, IsCoDriver = true, ShiftType = ShiftType.Afternoon });
        await db.SaveChangesAsync();

        var items = await remSvc.GetOrCreateDailyRemittancesForDateAsync(todayEat);
        var rem = await db.DailyRemittances.Include(r => r.DriverShifts).SingleAsync(r => r.VehicleId == vehicle.Id && r.RemittanceDate == todayEat);

        Assert.Equal(3001m, rem.ExpectedAmount);
        Assert.Equal(2, rem.DriverShifts.Count);
        Assert.Equal(3001m, rem.DriverShifts.Sum(s => s.IndicativeTarget));
        var s1 = rem.DriverShifts.Single(s => s.DriverId == d1.Id);
        var s2 = rem.DriverShifts.Single(s => s.DriverId == d2.Id);
        Assert.Equal(1500.50m, s1.IndicativeTarget);
        Assert.Equal(1500.50m, s2.IndicativeTarget);

        // Primary Driver pays KES 1,500; Co-Driver pays KES 0; vehicle CachedAllocatedAmount = 1,500
        rem.CachedAllocatedAmount = 1500m;
        db.Payments.Add(new Payment
        {
            DriverId = d1.Id,
            VehicleId = vehicle.Id,
            Amount = 1500m,
            PaymentDate = todayEat,
            Status = PaymentStatus.Confirmed,
            MatchingMethod = PaymentMatchingMethod.ManualAssignment
        });
        await db.SaveChangesAsync();

        var stmt1 = await drvSvc.GetDriverStatementAsync(d1.Id, todayEat, todayEat);
        var stmt2 = await drvSvc.GetDriverStatementAsync(d2.Id, todayEat, todayEat);

        Assert.NotNull(stmt1);
        Assert.NotNull(stmt2);
        Assert.Equal(1500m, stmt1!.Shifts.Single().RemittedAmount);
        Assert.Equal(0m, stmt2!.Shifts.Single().RemittedAmount); // Must NOT double-credit Primary's 1,500
    }

    [Fact]
    public async Task FutureScheduledFullShiftMaintenance_DoesNotGroundActiveVehicleToday()
    {
        await using var db = CreateDb(nameof(FutureScheduledFullShiftMaintenance_DoesNotGroundActiveVehicleToday));
        var audit = new AuditService(db);
        var journal = new JournalService(db, audit);
        var expenseSvc = new ExpenseService(db, audit, journal);
        var maintSvc = new MaintenanceService(db, audit, expenseSvc);

        var todayEat = BusinessTime.GetCurrentBusinessDateEat();
        var futureDate = todayEat.AddDays(5);

        var vehicle = new Vehicle { RegistrationNumber = "KCD 200B", ExpectedDailyRemittance = 4000m, Status = VehicleStatus.Active, CurrentMileage = 50000 };
        db.Vehicles.Add(vehicle);
        await db.SaveChangesAsync();

        await maintSvc.CreateMaintenanceAsync(new CreateMaintenanceDto(
            VehicleId: vehicle.Id,
            ServiceDate: futureDate,
            MaintenanceType: MaintenanceType.OilChange,
            Description: "Scheduled future service",
            Mileage: 50000,
            Cost: 8000m,
            Garage: "Nairobi Garage",
            NextServiceDate: null,
            NextServiceMileage: 55000,
            InvoiceNumber: null,
            TechnicianNotes: null,
            Notes: null,
            InitialStatus: MaintenanceStatus.Scheduled,
            AlsoRecordExpense: false,
            ShiftImpactMode: ShiftImpactMode.FullShiftExempt,
            ImpactStartDate: futureDate,
            ImpactEndDate: futureDate.AddDays(1)));

        var reloaded = await db.Vehicles.FindAsync(vehicle.Id);
        Assert.Equal(VehicleStatus.Active, reloaded!.Status);
    }

    [Fact]
    public async Task SingleTokenOverlap_DoesNotMatch_AndDuplicatePhoneSuffixRoutesToAmbiguous()
    {
        await using var db = CreateDb(nameof(SingleTokenOverlap_DoesNotMatch_AndDuplicatePhoneSuffixRoutesToAmbiguous));
        var audit = new AuditService(db);
        var journal = new JournalService(db, audit);
        var assignSvc = new DriverAssignmentService(db, audit);
        var resSvc = new PaymentResolutionService(db, assignSvc, audit);
        var prepSvc = new VehiclePrepaymentService(db, audit, journal);
        var allocSvc = new PaymentAllocationService(db, audit, prepSvc, journal);
        var bankReconSvc = new BankReconciliationService(
            db,
            new BankStatementParserFactory(new ProfileDrivenCsvParser()),
            resSvc,
            new DriverService(db, audit),
            allocSvc,
            new NotificationService(db, new NullAppLogger()),
            new SubledgerAccountingService(db, journal, audit),
            new ExpenseService(db, audit, journal),
            journal);

        var d1 = new Driver { FullName = "John Kamau", PhoneNumber = "0712345678", Status = DriverStatus.Active };
        var d2 = new Driver { FullName = "Peter Otieno", PhoneNumber = "+254712345678", Status = DriverStatus.Active };
        db.Drivers.AddRange(d1, d2);
        await db.SaveChangesAsync();

        // Single common token "JOHN" must NOT match "John Kamau"
        var singleTokenCandidates = await resSvc.FindCandidateDriversAsync("JOHN");
        Assert.Empty(singleTokenCandidates);

        // Duplicate 9-digit phone suffix must route to manual review (NeedsAttention / Ambiguous)
        var phoneResult = await bankReconSvc.ProcessIncomingBankPaymentAsync(new IncomingBankPaymentRequest(
            Reference: "MPESA-COLLISION-1",
            Amount: 3000m,
            DepositorName: "UNKNOWN SENDER",
            Date: BusinessTime.GetCurrentBusinessDateEat(),
            PhoneNumber: "254712345678"));

        Assert.False(phoneResult.AutoMatched);
        Assert.Equal("NeedsAttention", phoneResult.Status);
        var savedTx = await db.BankTransactions.SingleAsync(t => t.ExternalTransactionReference == "MPESA-COLLISION-1");
        Assert.Equal(ReconciliationReviewReason.MultipleDriverCandidates, savedTx.ReviewReason);
    }

    [Fact]
    public async Task ExpiredStatutoryDocuments_WarnUnderWarnOnly_AndBlockUnderBlockMode()
    {
        await using var db = CreateDb(nameof(ExpiredStatutoryDocuments_WarnUnderWarnOnly_AndBlockUnderBlockMode));
        var audit = new AuditService(db);
        var assignSvc = new DriverAssignmentService(db, audit);
        var todayEat = BusinessTime.GetCurrentBusinessDateEat();

        var vehicle = new Vehicle { RegistrationNumber = "KCE 300C", ExpectedDailyRemittance = 3500m, Status = VehicleStatus.Active };
        var driver = new Driver { FullName = "Expired Doc Driver", PhoneNumber = "0722111333", Status = DriverStatus.Active };
        db.Vehicles.Add(vehicle);
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        db.VehicleDocuments.Add(new VehicleDocument
        {
            VehicleId = vehicle.Id,
            DocumentType = DocumentType.Insurance,
            DocumentNumber = "INS-EXP-1",
            IssueDate = todayEat.AddYears(-1),
            ExpiryDate = todayEat.AddDays(-10)
        });
        await db.SaveChangesAsync();

        // 1. Default WarnOnly mode -> succeeds with structured compliance warning
        var warnRes = await assignSvc.CreateAssignmentAsync(new CreateAssignmentDto(driver.Id, vehicle.Id, todayEat));
        Assert.True(warnRes.IsSuccess);
        Assert.NotNull(warnRes.Value!.Warnings);
        Assert.Contains(warnRes.Value.Warnings!, w => w.Contains("expired Insurance", StringComparison.OrdinalIgnoreCase));

        // End assignment so we can test Block mode cleanly
        await assignSvc.EndAssignmentAsync(warnRes.Value.Id, todayEat, "Reset");

        // 2. Block mode -> rejects assignment cleanly
        db.SystemSettings.Add(new SystemSetting { SettingKey = "ComplianceEnforcementMode", SettingValue = "Block" });
        await db.SaveChangesAsync();

        var blockRes = await assignSvc.CreateAssignmentAsync(new CreateAssignmentDto(driver.Id, vehicle.Id, todayEat.AddDays(1)));
        Assert.False(blockRes.IsSuccess);
        Assert.Contains("compliance policy", blockRes.ErrorMessage ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class NullAppLogger : IAppLogger
    {
        public void LogInfo(string message, string? module = null, string? action = null, string? user = null) { }
        public void LogWarning(string message, string? module = null, string? action = null, string? user = null) { }
        public void LogError(string message, Exception? ex = null, string? module = null, string? action = null, string? user = null) { }
        public void LogCritical(string message, Exception? ex = null, string? module = null, string? action = null, string? user = null) { }
        public string GetLogsDirectory() => Path.GetTempPath();
    }
}
