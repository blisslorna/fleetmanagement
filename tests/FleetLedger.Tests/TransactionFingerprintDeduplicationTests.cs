using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Xunit;
using FleetLedger.Application.DTOs;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.BankIntegration;
using FleetLedger.Infrastructure.BankIntegration.Parsers;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Infrastructure.Services;

namespace FleetLedger.Tests;

public class TransactionFingerprintDeduplicationTests
{
    private static FleetLedgerDbContext CreateInMemoryDbContext(string dbName)
    {
        var options = new DbContextOptionsBuilder<FleetLedgerDbContext>()
            .UseInMemoryDatabase(databaseName: dbName)
            .Options;

        return new FleetLedgerDbContext(options);
    }

    private class NullLogger : FleetLedger.Application.Interfaces.IAppLogger
    {
        public void LogInfo(string message, string service = "System", string operation = "General", string? performedBy = null) { }
        public void LogWarning(string message, string service = "System", string operation = "General", string? performedBy = null) { }
        public void LogError(string message, Exception? exception = null, string service = "System", string operation = "General", string? performedBy = null) { }
        public void LogCritical(string message, Exception? exception = null, string service = "System", string operation = "General", string? performedBy = null) { }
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

    [Fact]
    public void Deduplication_DifferentDepositorsOrAmounts_GeneratesDistinctFingerprints()
    {
        // Arrange
        using var db = CreateInMemoryDbContext("fp_distinct_test");
        var service = CreateService(db);
        var date = new DateTime(2026, 9, 22);
        var time = new TimeSpan(10, 30, 0);

        // Act
        var fp1 = service.ComputeFingerprint("EQUITY", date, time, 3000.00m, "JOHN KAMAU", "1234");
        var fp2 = service.ComputeFingerprint("EQUITY", date, time, 3500.00m, "JOHN KAMAU", "1234"); // different amount
        var fp3 = service.ComputeFingerprint("EQUITY", date, time, 3000.00m, "PETER MWANGI", "1234"); // different depositor
        var fp4 = service.ComputeFingerprint("KCB", date, time, 3000.00m, "JOHN KAMAU", "1234"); // different bank
        var fp5 = service.ComputeFingerprint("EQUITY", date, time, 3000.00m, "JOHN KAMAU", "1234"); // identical

        // Assert
        Assert.NotEqual(fp1, fp2);
        Assert.NotEqual(fp1, fp3);
        Assert.NotEqual(fp1, fp4);
        Assert.Equal(fp1, fp5);
        Assert.Equal(64, fp1.Length); // 64-char SHA256 hex string
    }

    [Fact]
    public async Task Deduplication_IdenticalReference_SkippedAsDuplicate()
    {
        // Arrange
        using var db = CreateInMemoryDbContext("dup_ref_test");
        var service = CreateService(db);

        // Pre-seed an existing transaction
        db.BankTransactions.Add(new BankTransaction
        {
            BankName = "Equity Bank",
            ExternalTransactionReference = "EQ_DUP_101",
            TransactionFingerprint = "fp_existing_101",
            Amount = 3000m,
            TransactionDate = new DateTime(2026, 9, 22),
            DepositorName = "JOHN KAMAU",
            Status = BankTransactionStatus.MatchedPendingConfirmation,
            Direction = TransactionDirection.Credit
        });
        await db.SaveChangesAsync();

        var csv =
            "Txn Date,Reference,Particulars,Amount Debited,Amount Credited\n" +
            "22/09/2026,EQ_DUP_101,DEPOSIT BY JOHN KAMAU,,3000.00\n";

        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv));

        // Act
        var result = await service.ImportStatementAsync(stream, "equity.csv", "EQUITY", "Owner");

        // Assert
        Assert.Equal(1, result.DuplicatesSkipped);
        Assert.Equal(0, result.NewImported);
    }

    [Fact]
    public async Task Deduplication_FingerprintCandidateWithAmbiguity_FlagsAsPossibleDuplicateInNeedsReview()
    {
        // Arrange: User Directive 1: Fingerprint is NOT blindly globally unique. If a duplicate fingerprint is found,
        // it enters NeedsReview with reason PossibleDuplicate so legitimate identical deposits are not lost.
        using var db = CreateInMemoryDbContext("dup_fingerprint_flag_test");
        var service = CreateService(db);

        var date = new DateTime(2026, 9, 22);
        var time = TimeSpan.Zero;
        var fp = service.ComputeFingerprint("Equity Bank", date, time, 2500m, "JOHN KAMAU", null);

        // Pre-seed existing transaction with exact same fingerprint but different or empty reference
        db.BankTransactions.Add(new BankTransaction
        {
            BankName = "Equity Bank",
            ExternalTransactionReference = "REF_OLD_1",
            TransactionFingerprint = fp,
            Amount = 2500m,
            TransactionDate = date,
            TransactionTime = time,
            DepositorName = "JOHN KAMAU",
            Status = BankTransactionStatus.Confirmed,
            Direction = TransactionDirection.Credit
        });
        await db.SaveChangesAsync();

        // New CSV with new reference but identical fingerprint (e.g. re-exported or same-day duplicate)
        var csv =
            "Txn Date,Reference,Particulars,Amount Debited,Amount Credited\n" +
            "22/09/2026,REF_NEW_2,DEPOSIT BY JOHN KAMAU,,2500.00\n";

        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv));

        // Act
        var result = await service.ImportStatementAsync(stream, "equity_new.csv", "EQUITY", "Owner");

        // Assert
        Assert.Equal(1, result.NeedsReviewCount);

        var queue = await service.GetQueueItemsAsync(BankTransactionStatus.NeedsReview);
        var flaggedItem = Assert.Single(queue);
        Assert.Equal(ReconciliationReviewReason.PossibleDuplicate, flaggedItem.ReviewReason);
        Assert.Contains("Possible duplicate", flaggedItem.ReviewReasonExplanation);
    }
}
