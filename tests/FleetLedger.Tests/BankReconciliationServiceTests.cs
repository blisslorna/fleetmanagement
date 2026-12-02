using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Xunit;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.BankIntegration;
using FleetLedger.Infrastructure.BankIntegration.Parsers;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Infrastructure.Services;

namespace FleetLedger.Tests;

public class BankReconciliationServiceTests
{
    private class NullLogger : IAppLogger
    {
        public void LogInfo(string message, string service = "System", string operation = "General", string? performedBy = null) { }
        public void LogWarning(string message, string service = "System", string operation = "General", string? performedBy = null) { }
        public void LogError(string message, Exception? exception = null, string service = "System", string operation = "General", string? performedBy = null) { }
        public void LogCritical(string message, Exception? exception = null, string service = "System", string operation = "General", string? performedBy = null) { }
    }

    private static FleetLedgerDbContext CreateInMemoryDbContext(string dbName)
    {
        var options = new DbContextOptionsBuilder<FleetLedgerDbContext>()
            .UseInMemoryDatabase(databaseName: dbName)
            .Options;

        return new FleetLedgerDbContext(options);
    }

    private static BankReconciliationService CreateService(FleetLedgerDbContext dbContext)
    {
        var csvParser = new ProfileDrivenCsvParser();
        var factory = new BankStatementParserFactory(csvParser);
        var auditService = new AuditService(dbContext);
        var assignmentService = new DriverAssignmentService(dbContext, auditService);
        var resolutionService = new PaymentResolutionService(dbContext, assignmentService, auditService);
        var driverService = new DriverService(dbContext, auditService);
        var allocationService = new PaymentAllocationService(dbContext, auditService);
        var notificationService = new NotificationService(dbContext, new NullLogger());

        return new BankReconciliationService(dbContext, factory, resolutionService, driverService, allocationService, notificationService);
    }

    // ==========================================
    // SECTION 29: 12 REQUIRED TEST SCENARIOS
    // ==========================================

    [Fact]
    public async Task Test01_ExactAlias_AutomaticallyReconciled()
    {
        // Bank: JOHN KAMAU -> Driver = John Kamau, Automatically reconciled.
        using var db = CreateInMemoryDbContext("test01_exact_alias");
        var service = CreateService(db);

        var driver = new Driver { FullName = "John Kamau", NationalId = "20202020", PhoneNumber = "0711111111", Status = DriverStatus.Active };
        var vehicle = new Vehicle { RegistrationNumber = "KDA 123A", Make = "Toyota", Model = "Hiace", Status = VehicleStatus.Active };
        db.Drivers.Add(driver);
        db.Vehicles.Add(vehicle);
        await db.SaveChangesAsync();

        db.DriverPaymentNames.Add(new DriverPaymentName { DriverId = driver.Id, RecognizedName = "JOHN KAMAU", NormalizedName = "JOHN KAMAU" });
        db.DriverVehicleAssignments.Add(new DriverVehicleAssignment
        {
            DriverId = driver.Id,
            VehicleId = vehicle.Id,
            StartDate = new DateTime(2026, 9, 1),
            EndDate = null,
            DailyTarget = 3000m,
            Status = AssignmentStatus.Active
        });

        // Seed DailyRemittance so allocation succeeds
        db.DailyRemittances.Add(new DailyRemittance
        {
            VehicleId = vehicle.Id,
            DriverId = driver.Id,
            RemittanceDate = new DateTime(2026, 9, 22),
            OriginalTarget = 3000m,
            ExpectedAmount = 3000m,
            CachedAllocatedAmount = 0m,
            Status = DailyRemittanceStatus.Pending
        });
        await db.SaveChangesAsync();

        var csv =
            "Txn Date,Reference,Particulars,Amount Debited,Amount Credited\n" +
            "22/09/2026,EQ_MATCH_01,DEPOSIT BY JOHN KAMAU,,3000.00\n";

        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv));

        // Act
        var batch = await service.ImportStatementAsync(stream, "test.csv", "EQUITY", "Owner");

        // Assert: Automatically reconciled without owner intervention
        Assert.Equal(1, batch.AutoReconciledCount);
        Assert.Equal(0, batch.NeedsReviewCount);

        var payment = await db.Payments.FirstOrDefaultAsync();
        Assert.NotNull(payment);
        Assert.Equal(3000m, payment.Amount);
        Assert.Equal(driver.Id, payment.DriverId);
        Assert.Equal(vehicle.Id, payment.VehicleId);
        Assert.Equal(PaymentStatus.Confirmed, payment.Status);

        var tx = await db.BankTransactions.FirstOrDefaultAsync();
        Assert.NotNull(tx);
        Assert.Equal(BankTransactionStatus.AutoReconciled, tx.Status);
        Assert.Equal(payment.Id, tx.PaymentId);
    }

    [Fact]
    public async Task Test02_HistoricalVehicle_ResolvesToAssignmentOnTransactionDate()
    {
        // John Kamau: KDA123A (Jan-Jun) -> KDB456B (Jul-Present). Payment date in June resolves to KDA123A.
        using var db = CreateInMemoryDbContext("test02_hist_vehicle");
        var service = CreateService(db);

        var driver = new Driver { FullName = "John Kamau", NationalId = "20202020", PhoneNumber = "0711111111", Status = DriverStatus.Active };
        var vehicleA = new Vehicle { RegistrationNumber = "KDA 123A", Make = "Toyota", Model = "Hiace", Status = VehicleStatus.Active };
        var vehicleB = new Vehicle { RegistrationNumber = "KDB 456B", Make = "Toyota", Model = "Hiace", Status = VehicleStatus.Active };
        db.Drivers.Add(driver);
        db.Vehicles.AddRange(vehicleA, vehicleB);
        await db.SaveChangesAsync();

        db.DriverPaymentNames.Add(new DriverPaymentName { DriverId = driver.Id, RecognizedName = "JOHN KAMAU", NormalizedName = "JOHN KAMAU" });

        // Historical assignment Jan-Jun (Status Ended, but historically valid in June)
        db.DriverVehicleAssignments.Add(new DriverVehicleAssignment
        {
            DriverId = driver.Id,
            VehicleId = vehicleA.Id,
            StartDate = new DateTime(2026, 1, 1),
            EndDate = new DateTime(2026, 6, 30),
            DailyTarget = 3000m,
            Status = AssignmentStatus.Ended
        });

        // Current assignment Jul-Present
        db.DriverVehicleAssignments.Add(new DriverVehicleAssignment
        {
            DriverId = driver.Id,
            VehicleId = vehicleB.Id,
            StartDate = new DateTime(2026, 7, 1),
            EndDate = null,
            DailyTarget = 3500m,
            Status = AssignmentStatus.Active
        });

        // Remittance for Vehicle A on June 25th
        var txnDate = new DateTime(2026, 6, 25);
        db.DailyRemittances.Add(new DailyRemittance
        {
            VehicleId = vehicleA.Id,
            DriverId = driver.Id,
            RemittanceDate = txnDate,
            OriginalTarget = 3000m,
            ExpectedAmount = 3000m,
            CachedAllocatedAmount = 0m,
            Status = DailyRemittanceStatus.Pending
        });
        await db.SaveChangesAsync();

        var csv =
            "Txn Date,Reference,Particulars,Amount Debited,Amount Credited\n" +
            "25/06/2026,EQ_HIST_02,DEPOSIT BY JOHN KAMAU,,3000.00\n";

        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv));

        // Act
        var batch = await service.ImportStatementAsync(stream, "equity.csv", "EQUITY", "Owner");

        // Assert
        Assert.Equal(1, batch.AutoReconciledCount);
        var payment = await db.Payments.FirstOrDefaultAsync();
        Assert.NotNull(payment);
        Assert.Equal(vehicleA.Id, payment.VehicleId); // Must resolve to KDA 123A!
        Assert.NotEqual(vehicleB.Id, payment.VehicleId);
    }

    [Fact]
    public async Task Test03_AutomaticPayment_ValidDriverVehicleAssignmentRemittance_NoOwnerConfirmation()
    {
        // Valid driver + vehicle + assignment + DailyRemittance -> Payment + DailyRemittance + Allocated. No owner confirmation.
        using var db = CreateInMemoryDbContext("test03_auto_payment");
        var service = CreateService(db);

        var driver = new Driver { FullName = "Alice Muthoni", NationalId = "11223344", PhoneNumber = "0700112233", Status = DriverStatus.Active };
        var vehicle = new Vehicle { RegistrationNumber = "KDE 999E", Make = "Nissan", Model = "Caravan", Status = VehicleStatus.Active };
        db.Drivers.Add(driver);
        db.Vehicles.Add(vehicle);
        await db.SaveChangesAsync();

        db.DriverPaymentNames.Add(new DriverPaymentName { DriverId = driver.Id, RecognizedName = "ALICE MUTHONI", NormalizedName = "ALICE MUTHONI" });
        db.DriverVehicleAssignments.Add(new DriverVehicleAssignment
        {
            DriverId = driver.Id,
            VehicleId = vehicle.Id,
            StartDate = new DateTime(2026, 9, 1),
            EndDate = null,
            DailyTarget = 3000m,
            Status = AssignmentStatus.Active
        });

        var remittance = new DailyRemittance
        {
            VehicleId = vehicle.Id,
            DriverId = driver.Id,
            RemittanceDate = new DateTime(2026, 9, 25),
            OriginalTarget = 3000m,
            ExpectedAmount = 3000m,
            CachedAllocatedAmount = 0m,
            Status = DailyRemittanceStatus.Pending
        };
        db.DailyRemittances.Add(remittance);
        await db.SaveChangesAsync();

        var csv =
            "Txn Date,Reference,Particulars,Amount Debited,Amount Credited\n" +
            "25/09/2026,EQ_AUTO_03,DEPOSIT BY ALICE MUTHONI,,3000.00\n";

        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv));

        // Act
        var batch = await service.ImportStatementAsync(stream, "equity.csv", "EQUITY", "Owner");

        // Assert: Zero owner touch required
        Assert.Equal(1, batch.AutoReconciledCount);
        Assert.Equal(0, batch.NeedsReviewCount);

        var refreshedRemittance = await db.DailyRemittances.Include(r => r.Allocations).FirstOrDefaultAsync(r => r.Id == remittance.Id);
        Assert.NotNull(refreshedRemittance);
        Assert.Equal(3000m, refreshedRemittance.GetAuthoritativeAllocatedAmount());
        Assert.Equal(DailyRemittanceStatus.FullyPaid, refreshedRemittance.Status);
        Assert.Single(refreshedRemittance.Allocations);
    }

    [Fact]
    public async Task Test04_AmbiguousDriver_TwoDriversMatchSameDepositor_FlagsNeedsReview()
    {
        // Two drivers match the same depositor -> NeedsReview, Owner notification, No Payment, No allocation.
        using var db = CreateInMemoryDbContext("test04_ambiguous_driver");
        var service = CreateService(db);

        var driver1 = new Driver { FullName = "Peter Mwangi Senior", NationalId = "10101010", PhoneNumber = "0711111111", Status = DriverStatus.Active };
        var driver2 = new Driver { FullName = "Peter Mwangi Junior", NationalId = "20202020", PhoneNumber = "0722222222", Status = DriverStatus.Active };
        db.Drivers.AddRange(driver1, driver2);
        await db.SaveChangesAsync();

        // Both have the same alias "PETER MWANGI"
        db.DriverPaymentNames.Add(new DriverPaymentName { DriverId = driver1.Id, RecognizedName = "PETER MWANGI", NormalizedName = "PETER MWANGI" });
        db.DriverPaymentNames.Add(new DriverPaymentName { DriverId = driver2.Id, RecognizedName = "PETER MWANGI", NormalizedName = "PETER MWANGI" });
        await db.SaveChangesAsync();

        var csv =
            "Txn Date,Reference,Particulars,Amount Debited,Amount Credited\n" +
            "25/09/2026,EQ_AMBIG_04,DEPOSIT BY PETER MWANGI,,3000.00\n";

        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv));

        // Act
        var batch = await service.ImportStatementAsync(stream, "equity.csv", "EQUITY", "Owner");

        // Assert
        Assert.Equal(1, batch.NeedsReviewCount);
        Assert.Equal(0, batch.AutoReconciledCount);

        // Crucial invariant: No Payment and No Allocation!
        Assert.Equal(0, await db.Payments.CountAsync());
        Assert.Equal(0, await db.PaymentAllocations.CountAsync());

        // Review queue entry exists
        var queue = await service.GetQueueItemsAsync(BankTransactionStatus.NeedsReview);
        var item = Assert.Single(queue);
        Assert.Equal(ReconciliationReviewReason.MultipleDriverCandidates, item.ReviewReason);

        // Owner notification generated
        var notif = await db.Notifications.FirstOrDefaultAsync();
        Assert.NotNull(notif);
        Assert.Contains("Review", notif.Title);
    }

    [Fact]
    public async Task Test05_UnknownDriver_NoDriverMatch_FlagsNeedsReview()
    {
        // No driver match -> NeedsReview, Owner notification, No Payment.
        using var db = CreateInMemoryDbContext("test05_unknown_driver");
        var service = CreateService(db);

        var csv =
            "Txn Date,Reference,Particulars,Amount Debited,Amount Credited\n" +
            "25/09/2026,EQ_UNK_05,DEPOSIT BY UNKNOWN PERSON,,2500.00\n";

        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv));

        // Act
        var batch = await service.ImportStatementAsync(stream, "equity.csv", "EQUITY", "Owner");

        // Assert
        Assert.Equal(1, batch.NeedsReviewCount);
        Assert.Equal(0, batch.AutoReconciledCount);
        Assert.Equal(0, await db.Payments.CountAsync());

        var queue = await service.GetQueueItemsAsync(BankTransactionStatus.NeedsReview);
        var item = Assert.Single(queue);
        Assert.Equal(ReconciliationReviewReason.UnknownDriver, item.ReviewReason);

        var notif = await db.Notifications.FirstOrDefaultAsync();
        Assert.NotNull(notif);
        Assert.Contains("No driver was found", notif.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Test06_AssignmentMismatch_FlagsNeedsReview_NoAutomaticAllocation()
    {
        // Driver identified but wasn't assigned to referenced vehicle on transaction date.
        using var db = CreateInMemoryDbContext("test06_assignment_mismatch");
        var service = CreateService(db);

        var driver = new Driver { FullName = "John Kamau", NationalId = "20202020", PhoneNumber = "0711111111", Status = DriverStatus.Active };
        var vehicleA = new Vehicle { RegistrationNumber = "KDA 123A", Make = "Toyota", Model = "Hiace", Status = VehicleStatus.Active };
        var vehicleB = new Vehicle { RegistrationNumber = "KDB 456B", Make = "Toyota", Model = "Hiace", Status = VehicleStatus.Active };
        db.Drivers.Add(driver);
        db.Vehicles.AddRange(vehicleA, vehicleB);
        await db.SaveChangesAsync();

        db.DriverPaymentNames.Add(new DriverPaymentName { DriverId = driver.Id, RecognizedName = "JOHN KAMAU", NormalizedName = "JOHN KAMAU" });

        // Assigned to vehicle B on 25/09/2026
        db.DriverVehicleAssignments.Add(new DriverVehicleAssignment
        {
            DriverId = driver.Id,
            VehicleId = vehicleB.Id,
            StartDate = new DateTime(2026, 9, 1),
            EndDate = null,
            DailyTarget = 3000m,
            Status = AssignmentStatus.Active
        });
        await db.SaveChangesAsync();

        // Transaction narration mentions KDA123A, but John was assigned to KDB456B on this date
        var csv =
            "Txn Date,Reference,Particulars,Amount Debited,Amount Credited\n" +
            "25/09/2026,EQ_MISMATCH_06,DEPOSIT REF KDA 123A BY JOHN KAMAU,,3000.00\n";

        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv));

        // Act
        var batch = await service.ImportStatementAsync(stream, "equity.csv", "EQUITY", "Owner");

        // Assert: Mismatch must NOT auto-reconcile
        Assert.Equal(1, batch.NeedsReviewCount);
        Assert.Equal(0, batch.AutoReconciledCount);
        Assert.Equal(0, await db.Payments.CountAsync());

        var queue = await service.GetQueueItemsAsync(BankTransactionStatus.NeedsReview);
        var item = Assert.Single(queue);
        Assert.Equal(ReconciliationReviewReason.AssignmentMismatch, item.ReviewReason);
        Assert.Contains("Driver/vehicle assignment mismatch", item.ReviewReasonExplanation);
    }

    [Fact]
    public async Task Test07_DuplicateExternalReference_SameTransactionImportedTwice_Skipped()
    {
        // Same transaction imported twice -> One BankTransaction, One Payment max, One allocation max.
        using var db = CreateInMemoryDbContext("test07_dup_ref");
        var service = CreateService(db);

        var driver = new Driver { FullName = "John Kamau", NationalId = "20202020", PhoneNumber = "0711111111", Status = DriverStatus.Active };
        var vehicle = new Vehicle { RegistrationNumber = "KDA 123A", Make = "Toyota", Model = "Hiace", Status = VehicleStatus.Active };
        db.Drivers.Add(driver);
        db.Vehicles.Add(vehicle);
        await db.SaveChangesAsync();

        db.DriverPaymentNames.Add(new DriverPaymentName { DriverId = driver.Id, RecognizedName = "JOHN KAMAU", NormalizedName = "JOHN KAMAU" });
        db.DriverVehicleAssignments.Add(new DriverVehicleAssignment
        {
            DriverId = driver.Id,
            VehicleId = vehicle.Id,
            StartDate = new DateTime(2026, 9, 1),
            EndDate = null,
            DailyTarget = 3000m,
            Status = AssignmentStatus.Active
        });

        db.DailyRemittances.Add(new DailyRemittance
        {
            VehicleId = vehicle.Id,
            DriverId = driver.Id,
            RemittanceDate = new DateTime(2026, 9, 22),
            OriginalTarget = 3000m,
            ExpectedAmount = 3000m,
            CachedAllocatedAmount = 0m,
            Status = DailyRemittanceStatus.Pending
        });
        await db.SaveChangesAsync();

        var csv =
            "Txn Date,Reference,Particulars,Amount Debited,Amount Credited\n" +
            "22/09/2026,EQ_DUP_07,DEPOSIT BY JOHN KAMAU,,3000.00\n";

        // Act 1: First Import
        using var stream1 = new MemoryStream(Encoding.UTF8.GetBytes(csv));
        var batch1 = await service.ImportStatementAsync(stream1, "test.csv", "EQUITY", "Owner");
        Assert.Equal(1, batch1.AutoReconciledCount);

        // Act 2: Second Import (Exact duplicate reference)
        using var stream2 = new MemoryStream(Encoding.UTF8.GetBytes(csv));
        var batch2 = await service.ImportStatementAsync(stream2, "test.csv", "EQUITY", "Owner");

        // Assert: Duplicate skipped cleanly
        Assert.Equal(1, batch2.DuplicatesSkipped);
        Assert.Equal(0, batch2.AutoReconciledCount);

        Assert.Equal(1, await db.BankTransactions.CountAsync());
        Assert.Equal(1, await db.Payments.CountAsync());
        Assert.Equal(1, await db.PaymentAllocations.CountAsync());
    }

    [Fact]
    public async Task Test08_PossibleFingerprintDuplicate_FlagsNeedsReview_NoAutomaticAllocation()
    {
        // Two records have different references but same fingerprint -> NeedsReview, No automatic allocation.
        using var db = CreateInMemoryDbContext("test08_fingerprint_dup");
        var service = CreateService(db);

        var date = new DateTime(2026, 9, 22);
        var time = TimeSpan.Zero;
        var fp = service.ComputeFingerprint("Equity Bank", date, time, 2500m, "JOHN KAMAU", null);

        // Pre-seed an existing transaction with this fingerprint
        db.BankTransactions.Add(new BankTransaction
        {
            BankName = "Equity Bank",
            ExternalTransactionReference = "REF_ORIGINAL",
            TransactionFingerprint = fp,
            Amount = 2500m,
            TransactionDate = date,
            TransactionTime = time,
            DepositorName = "JOHN KAMAU",
            Status = BankTransactionStatus.AutoReconciled,
            Direction = TransactionDirection.Credit
        });
        await db.SaveChangesAsync();

        var csv =
            "Txn Date,Reference,Particulars,Amount Debited,Amount Credited\n" +
            "22/09/2026,REF_SECOND_NEW,DEPOSIT BY JOHN KAMAU,,2500.00\n";

        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv));

        // Act
        var batch = await service.ImportStatementAsync(stream, "equity.csv", "EQUITY", "Owner");

        // Assert
        Assert.Equal(1, batch.NeedsReviewCount);
        Assert.Equal(0, batch.AutoReconciledCount);

        var queue = await service.GetQueueItemsAsync(BankTransactionStatus.NeedsReview);
        var item = Assert.Single(queue);
        Assert.Equal(ReconciliationReviewReason.PossibleDuplicate, item.ReviewReason);
        Assert.Contains("Possible duplicate", item.ReviewReasonExplanation);
    }

    [Fact]
    public async Task Test09_DailyRemittanceMissing_PaymentSafelyPreserved_FlagsNeedsReview()
    {
        // Driver and vehicle identified, but DailyRemittance is missing.
        // Payment must be SAFELY PRESERVED, NeedsReview / remittance unavailable, owner notified.
        using var db = CreateInMemoryDbContext("test09_missing_remittance");
        var service = CreateService(db);

        var driver = new Driver { FullName = "John Kamau", NationalId = "20202020", PhoneNumber = "0711111111", Status = DriverStatus.Active };
        var vehicle = new Vehicle { RegistrationNumber = "KDA 123A", Make = "Toyota", Model = "Hiace", Status = VehicleStatus.Active };
        db.Drivers.Add(driver);
        db.Vehicles.Add(vehicle);
        await db.SaveChangesAsync();

        db.DriverPaymentNames.Add(new DriverPaymentName { DriverId = driver.Id, RecognizedName = "JOHN KAMAU", NormalizedName = "JOHN KAMAU" });
        db.DriverVehicleAssignments.Add(new DriverVehicleAssignment
        {
            DriverId = driver.Id,
            VehicleId = vehicle.Id,
            StartDate = new DateTime(2026, 9, 1),
            EndDate = null,
            DailyTarget = 3000m,
            Status = AssignmentStatus.Active
        });
        // NOTE: No DailyRemittance created for 22/09/2026!
        await db.SaveChangesAsync();

        var csv =
            "Txn Date,Reference,Particulars,Amount Debited,Amount Credited\n" +
            "22/09/2026,EQ_NO_REMIT_09,DEPOSIT BY JOHN KAMAU,,3000.00\n";

        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv));

        // Act
        var batch = await service.ImportStatementAsync(stream, "equity.csv", "EQUITY", "Owner");

        // Assert: Crucial financial preservation!
        Assert.Equal(1, batch.NeedsReviewCount);
        var payment = await db.Payments.FirstOrDefaultAsync();
        Assert.NotNull(payment); // Authoritative Payment is PRESERVED!
        Assert.Equal(3000m, payment.Amount);
        Assert.Equal(PaymentStatus.Confirmed, payment.Status);

        var tx = await db.BankTransactions.FirstOrDefaultAsync();
        Assert.NotNull(tx);
        Assert.Equal(BankTransactionStatus.NeedsReview, tx.Status);
        Assert.Equal(ReconciliationReviewReason.RemittanceUnavailable, tx.ReviewReason);
        Assert.Contains("remittance", tx.ReviewReasonExplanation, StringComparison.OrdinalIgnoreCase);

        var notif = await db.Notifications.FirstOrDefaultAsync();
        Assert.NotNull(notif);
        Assert.Contains("DailyRemittance", notif.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Test10_AllocationFailure_PaymentPreserved_NotDuplicated()
    {
        // DailyRemittance exists but cannot accept allocation (Exempted status).
        // Payment is safely preserved, allocation is not duplicated, owner notified.
        using var db = CreateInMemoryDbContext("test10_allocation_failure");
        var service = CreateService(db);

        var driver = new Driver { FullName = "John Kamau", NationalId = "20202020", PhoneNumber = "0711111111", Status = DriverStatus.Active };
        var vehicle = new Vehicle { RegistrationNumber = "KDA 123A", Make = "Toyota", Model = "Hiace", Status = VehicleStatus.Active };
        db.Drivers.Add(driver);
        db.Vehicles.Add(vehicle);
        await db.SaveChangesAsync();

        db.DriverPaymentNames.Add(new DriverPaymentName { DriverId = driver.Id, RecognizedName = "JOHN KAMAU", NormalizedName = "JOHN KAMAU" });
        db.DriverVehicleAssignments.Add(new DriverVehicleAssignment
        {
            DriverId = driver.Id,
            VehicleId = vehicle.Id,
            StartDate = new DateTime(2026, 9, 1),
            EndDate = null,
            DailyTarget = 3000m,
            Status = AssignmentStatus.Active
        });

        // Remittance is Exempted (ineligible for allocation)
        db.DailyRemittances.Add(new DailyRemittance
        {
            VehicleId = vehicle.Id,
            DriverId = driver.Id,
            RemittanceDate = new DateTime(2026, 9, 22),
            OriginalTarget = 3000m,
            ExpectedAmount = 3000m,
            CachedAllocatedAmount = 0m,
            Status = DailyRemittanceStatus.Exempted
        });
        await db.SaveChangesAsync();

        var csv =
            "Txn Date,Reference,Particulars,Amount Debited,Amount Credited\n" +
            "22/09/2026,EQ_EXEMPT_10,DEPOSIT BY JOHN KAMAU,,3000.00\n";

        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv));

        // Act
        var batch = await service.ImportStatementAsync(stream, "equity.csv", "EQUITY", "Owner");

        // Assert: Exempted remittance is skipped; payment is preserved and routed to Phase 1C Vehicle Prepayment (2120)
        Assert.Equal(1, batch.AutoReconciledCount);
        var payment = await db.Payments.FirstOrDefaultAsync();
        Assert.NotNull(payment); // Preserved!
        Assert.Equal(0, await db.PaymentAllocations.CountAsync()); // Not allocated to exempted remittance

        var prep = await db.VehiclePrepayments.SingleAsync(vp => vp.SourcePaymentId == payment!.Id);
        Assert.Equal(3000m, prep.AvailableAmount);
        Assert.Equal(3000m, prep.LiabilityBalance);

        var tx = await db.BankTransactions.FirstOrDefaultAsync();
        Assert.NotNull(tx);
        Assert.Equal(BankTransactionStatus.AutoReconciled, tx.Status);
    }

    [Fact]
    public async Task Test11_ManualCorrection_OwnerSelectsDriverAndVehicle_CreatesPaymentAndAllocationAndReviewAndAudit()
    {
        // Owner selects driver and vehicle -> Payment created, DailyRemittance allocated, PaymentMatchReview created, AuditLog created.
        using var db = CreateInMemoryDbContext("test11_manual_correction");
        var service = CreateService(db);

        var driver = new Driver { FullName = "James Ochieng", NationalId = "40404040", PhoneNumber = "0733333333", Status = DriverStatus.Active };
        var vehicle = new Vehicle { RegistrationNumber = "KDC 789C", Make = "Toyota", Model = "Hiace", Status = VehicleStatus.Active };
        db.Drivers.Add(driver);
        db.Vehicles.Add(vehicle);

        var txnDate = new DateTime(2026, 9, 22);
        var remittance = new DailyRemittance
        {
            VehicleId = vehicle.Id,
            DriverId = driver.Id,
            RemittanceDate = txnDate,
            OriginalTarget = 4000m,
            ExpectedAmount = 4000m,
            CachedAllocatedAmount = 0m,
            Status = DailyRemittanceStatus.Pending
        };
        db.DailyRemittances.Add(remittance);

        var bankTx = new BankTransaction
        {
            BankName = "Equity Bank",
            ExternalTransactionReference = "EQ_UNRESOLVED_11",
            TransactionFingerprint = "fp_unresolved_11",
            Amount = 4000m,
            TransactionDate = txnDate,
            DepositorName = "J OCHIENG BROTHER",
            Status = BankTransactionStatus.NeedsReview,
            ReviewReason = ReconciliationReviewReason.UnknownDriver,
            Direction = TransactionDirection.Credit
        };
        db.BankTransactions.Add(bankTx);
        await db.SaveChangesAsync();

        // Act: Owner manually resolves
        await service.ApplyManualCorrectionAsync(new ManualCorrectionDto(
            BankTransactionId: bankTx.Id,
            DriverId: driver.Id,
            VehicleId: vehicle.Id,
            Reason: "Deposit paid by driver's brother",
            OverriddenBy: "Owner",
            SaveAsRecognizedAlias: false
        ));

        // Assert
        var refreshedTx = await db.BankTransactions.FindAsync(bankTx.Id);
        Assert.Equal(BankTransactionStatus.ManuallyReconciled, refreshedTx!.Status);
        Assert.NotNull(refreshedTx.PaymentId);

        var payment = await db.Payments.FindAsync(refreshedTx.PaymentId.Value);
        Assert.NotNull(payment);
        Assert.Equal(4000m, payment.Amount);
        Assert.Equal(driver.Id, payment.DriverId);
        Assert.Equal(vehicle.Id, payment.VehicleId);
        Assert.Equal(PaymentStatus.Confirmed, payment.Status);

        // Daily remittance allocated
        var allocation = await db.PaymentAllocations.FirstOrDefaultAsync(a => a.PaymentId == payment.Id);
        Assert.NotNull(allocation);
        Assert.Equal(4000m, allocation.AllocatedAmount);

        // PaymentMatchReview created
        var review = await db.PaymentMatchReviews.FirstOrDefaultAsync(r => r.BankTransactionId == bankTx.Id);
        Assert.NotNull(review);
        Assert.Equal(driver.Id, review.AssignedDriverId);
        Assert.Equal(vehicle.Id, review.AssignedVehicleId);
        Assert.Equal("Owner", review.ReviewedBy);

        // AuditLog created
        var audit = await db.AuditLogs.FirstOrDefaultAsync(a => a.Action == "ManualTransactionCorrection");
        Assert.NotNull(audit);
        Assert.Equal("Owner", audit.PerformedBy);
    }

    [Fact]
    public async Task Test12_AliasLearning_ExplicitOptIn_UpdatesAliases_FutureMatchesAutomatically()
    {
        // Owner manually resolves JOHN KAMAL to John Kamau and chooses "Save as alias".
        // DriverPaymentNames updated. Future matching recognizes it automatically.
        using var db = CreateInMemoryDbContext("test12_alias_learning");
        var service = CreateService(db);

        var driver = new Driver { FullName = "John Kamau", NationalId = "20202020", PhoneNumber = "0711111111", Status = DriverStatus.Active };
        var vehicle = new Vehicle { RegistrationNumber = "KDA 123A", Make = "Toyota", Model = "Hiace", Status = VehicleStatus.Active };
        db.Drivers.Add(driver);
        db.Vehicles.Add(vehicle);
        await db.SaveChangesAsync();

        db.DriverVehicleAssignments.Add(new DriverVehicleAssignment
        {
            DriverId = driver.Id,
            VehicleId = vehicle.Id,
            StartDate = new DateTime(2026, 9, 1),
            EndDate = null,
            DailyTarget = 3000m,
            Status = AssignmentStatus.Active
        });

        // Remittance 1
        db.DailyRemittances.Add(new DailyRemittance
        {
            VehicleId = vehicle.Id,
            DriverId = driver.Id,
            RemittanceDate = new DateTime(2026, 9, 22),
            OriginalTarget = 3000m,
            ExpectedAmount = 3000m,
            CachedAllocatedAmount = 0m,
            Status = DailyRemittanceStatus.Pending
        });

        // Remittance 2
        db.DailyRemittances.Add(new DailyRemittance
        {
            VehicleId = vehicle.Id,
            DriverId = driver.Id,
            RemittanceDate = new DateTime(2026, 9, 23),
            OriginalTarget = 3000m,
            ExpectedAmount = 3000m,
            CachedAllocatedAmount = 0m,
            Status = DailyRemittanceStatus.Pending
        });

        var bankTx = new BankTransaction
        {
            BankName = "Equity Bank",
            ExternalTransactionReference = "EQ_TYPO_12A",
            TransactionFingerprint = "fp_typo_12a",
            Amount = 3000m,
            TransactionDate = new DateTime(2026, 9, 22),
            DepositorName = "JOHN KAMAL",
            Status = BankTransactionStatus.NeedsReview,
            ReviewReason = ReconciliationReviewReason.UnknownDriver,
            Direction = TransactionDirection.Credit
        };
        db.BankTransactions.Add(bankTx);
        await db.SaveChangesAsync();

        // Step 1: Owner resolves with SaveAsRecognizedAlias = true
        await service.ApplyManualCorrectionAsync(new ManualCorrectionDto(
            BankTransactionId: bankTx.Id,
            DriverId: driver.Id,
            VehicleId: vehicle.Id,
            Reason: "Typo in depositor name on receipt",
            OverriddenBy: "Owner",
            SaveAsRecognizedAlias: true
        ));

        // Assert alias learned
        var learnedAlias = await db.DriverPaymentNames.FirstOrDefaultAsync(a => a.DriverId == driver.Id && a.RecognizedName == "JOHN KAMAL");
        Assert.NotNull(learnedAlias);

        // Step 2: Next statement import with same depositor name "JOHN KAMAL"
        var nextCsv =
            "Txn Date,Reference,Particulars,Amount Debited,Amount Credited\n" +
            "23/09/2026,EQ_AUTO_12B,DEPOSIT BY JOHN KAMAL,,3000.00\n";

        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(nextCsv));
        var batch = await service.ImportStatementAsync(stream, "equity.csv", "EQUITY", "Owner");

        // Assert: Future matching automatically reconciles without owner review!
        Assert.Equal(1, batch.AutoReconciledCount);
        Assert.Equal(0, batch.NeedsReviewCount);

        var autoTx = await db.BankTransactions.FirstOrDefaultAsync(t => t.ExternalTransactionReference == "EQ_AUTO_12B");
        Assert.NotNull(autoTx);
        Assert.Equal(BankTransactionStatus.AutoReconciled, autoTx.Status);
    }

    // ==========================================
    // ADDITIONAL SUPPORTING TESTS
    // ==========================================

    [Fact]
    public async Task DebitTransactions_FlaggedAsCharges_ExcludedFromRemittanceQueue()
    {
        using var db = CreateInMemoryDbContext("debit_exclusion_test");
        var service = CreateService(db);

        var csv =
            "Txn Date,Reference,Particulars,Amount Debited,Amount Credited\n" +
            "22/09/2026,CHG_001,EXCISE DUTY FEE,20.00,\n";

        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv));

        // Act
        var batch = await service.ImportStatementAsync(stream, "equity.csv", "EQUITY", "Owner");

        // Assert
        Assert.Equal(1, batch.DebitChargesSkipped);
        Assert.Equal(0, batch.AutoReconciledCount);
        Assert.Equal(0, batch.NeedsReviewCount);

        var ignoredItems = await service.GetQueueItemsAsync(BankTransactionStatus.Ignored);
        var feeItem = Assert.Single(ignoredItems);
        Assert.Equal(TransactionDirection.Debit, feeItem.Direction);
        Assert.Equal(BankTransactionType.BankCharge, feeItem.TransactionType);
    }

    [Fact]
    public async Task ConfirmTransaction_IsIdempotent_SecondCallReturnsExistingPayment()
    {
        using var db = CreateInMemoryDbContext("idempotent_confirm_test");
        var service = CreateService(db);

        var driver = new Driver { FullName = "Peter Mwangi", NationalId = "30303030", PhoneNumber = "0722222222", Status = DriverStatus.Active };
        var vehicle = new Vehicle { RegistrationNumber = "KDB 456B", Make = "Isuzu", Model = "NPR", Status = VehicleStatus.Active };
        db.Drivers.Add(driver);
        db.Vehicles.Add(vehicle);
        await db.SaveChangesAsync();

        db.DriverPaymentNames.Add(new DriverPaymentName { DriverId = driver.Id, RecognizedName = "PETER MWANGI", NormalizedName = "PETER MWANGI" });
        db.DriverVehicleAssignments.Add(new DriverVehicleAssignment
        {
            DriverId = driver.Id,
            VehicleId = vehicle.Id,
            StartDate = new DateTime(2026, 9, 1),
            EndDate = null,
            DailyTarget = 3500m,
            Status = AssignmentStatus.Active
        });

        var bankTx = new BankTransaction
        {
            BankName = "Equity Bank",
            ExternalTransactionReference = "EQ_CONFIRM_1",
            TransactionFingerprint = "fp_confirm_1",
            Amount = 3500m,
            TransactionDate = new DateTime(2026, 9, 22),
            DepositorName = "PETER MWANGI",
            Status = BankTransactionStatus.NeedsReview,
            Direction = TransactionDirection.Credit
        };
        db.BankTransactions.Add(bankTx);
        await db.SaveChangesAsync();

        // Act 1: First Confirmation
        var payment1 = await service.ConfirmTransactionAsync(bankTx.Id);

        // Assert 1
        Assert.NotNull(payment1);
        Assert.Equal(3500m, payment1.Amount);
        Assert.Equal(driver.Id, payment1.DriverId);
        Assert.Equal(vehicle.Id, payment1.VehicleId);
        Assert.Equal(PaymentStatus.Confirmed, payment1.Status);
        Assert.Equal(1, await db.Payments.CountAsync());

        // Act 2: Second Call (Idempotent replay)
        var payment2 = await service.ConfirmTransactionAsync(bankTx.Id);

        // Assert 2
        Assert.Equal(payment1.Id, payment2.Id);
        Assert.Equal(1, await db.Payments.CountAsync()); // Still exactly 1 payment!
    }

    [Fact]
    public async Task RecordManualDeposit_RecordsCounterDepositWithProperProvenance()
    {
        using var db = CreateInMemoryDbContext("manual_counter_deposit_test");
        var service = CreateService(db);

        var driver = new Driver { FullName = "David Otieno", NationalId = "50505050", PhoneNumber = "0744444444", Status = DriverStatus.Active };
        var vehicle = new Vehicle { RegistrationNumber = "KDD 101D", Make = "Toyota", Model = "Hiace", Status = VehicleStatus.Active };
        db.Drivers.Add(driver);
        db.Vehicles.Add(vehicle);
        await db.SaveChangesAsync();

        // Act
        var payment = await service.RecordManualDepositAsync(new ManualDepositDto(
            Date: new DateTime(2026, 9, 22),
            Amount: 5000m,
            DriverId: driver.Id,
            VehicleId: vehicle.Id,
            SourceType: PaymentSourceType.CounterDeposit,
            Reference: "RCPT-9821",
            Notes: "Driver handed cash directly at garage office",
            RecordedBy: "Owner"
        ));

        // Assert
        Assert.NotNull(payment);
        Assert.Equal(5000m, payment.Amount);
        Assert.Equal(PaymentStatus.Confirmed, payment.Status);

        var bankTx = await db.BankTransactions.FindAsync(payment.BankTransactionId);
        Assert.NotNull(bankTx);
        Assert.Equal(PaymentSourceType.CounterDeposit, bankTx!.SourceType);
        Assert.Equal("RCPT-9821", bankTx.ExternalTransactionReference);
    }
}
