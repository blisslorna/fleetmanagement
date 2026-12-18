using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.BankIntegration;
using FleetLedger.Infrastructure.BankIntegration.Parsers;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Infrastructure.Services;
using FleetLedger.Web.Controllers.Api;
using Xunit;

namespace FleetLedger.Tests;

public class BankReconStatementImportTests
{
    private static FleetLedgerDbContext CreateInMemoryDb()
    {
        var opts = new DbContextOptionsBuilder<FleetLedgerDbContext>()
            .UseInMemoryDatabase($"BankReconStmtImport_{Guid.NewGuid():N}")
            .Options;
        return new FleetLedgerDbContext(opts);
    }

    private static BankReconciliationService CreateService(FleetLedgerDbContext db)
    {
        var csvParser = new ProfileDrivenCsvParser();
        var parserFactory = new BankStatementParserFactory(csvParser);
        var audit = new AuditService(db);
        var assignmentSvc = new DriverAssignmentService(db, audit);
        var resSvc = new PaymentResolutionService(db, assignmentSvc, audit);
        var driverSvc = new DriverService(db, audit);
        var allocSvc = new PaymentAllocationService(db, audit);
        var notif = new NotificationService(db, new NullAppLogger());
        return new BankReconciliationService(db, parserFactory, resSvc, driverSvc, allocSvc, notif);
    }

    private sealed class NullAppLogger : IAppLogger
    {
        public void LogInfo(string message, string category = "General", string source = "System", string? user = null) { }
        public void LogWarning(string message, string category = "General", string source = "System", string? user = null) { }
        public void LogError(string message, Exception? ex = null, string category = "General", string source = "System", string? user = null) { }
        public void LogCritical(string message, Exception? ex = null, string category = "General", string source = "System", string? user = null) { }
    }

    [Fact]
    public async Task ImportStatement_StagesCreditsAsUnmatched_SkipsDebitsDuplicatesAndClosedPeriods()
    {
        await using var db = CreateInMemoryDb();

        // Seed a closed accounting period for November 2026
        db.AccountingPeriods.Add(new AccountingPeriod
        {
            Name = "Nov 2026",
            StartDate = new DateTime(2026, 11, 1),
            EndDate = new DateTime(2026, 11, 30),
            Status = AccountingPeriodStatus.Closed
        });
        await db.SaveChangesAsync();

        var svc = CreateService(db);

        const string csv = """
            Date,Depositor / Description,Reference,Credit (KES),Debit (KES),Balance (KES)
            2026-12-18,MPESA DEPOSIT MOSES KIOGORA,TKA100001,18000.00,,18000.00
            2026-12-18,BANK CHARGE FEE,CHG0001,,250.00,17750.00
            2026-11-15,OLD CLOSED MONTH DEPOSIT,OLD99999,15000.00,,32750.00
            2026-12-18,MPESA DEPOSIT MOSES KIOGORA,TKA100001,18000.00,,50750.00
            """;

        // 1. Preview
        using (var previewStream = new MemoryStream(Encoding.UTF8.GetBytes(csv)))
        {
            var preview = await svc.PreviewStatementUploadAsync(previewStream, "dec-statement.csv", "Bank", "Equity Bank");
            Assert.Equal(4, preview.TotalRows);
            Assert.Equal(1, preview.ReadyCount);
            Assert.Equal(1, preview.DuplicateCount);
            Assert.Equal(1, preview.SkippedDebitCount);
            Assert.Equal(1, preview.ClosedPeriodCount);
            Assert.Equal(18000m, preview.ReadyTotalAmount);
        }

        // 2. Commit
        using (var commitStream = new MemoryStream(Encoding.UTF8.GetBytes(csv)))
        {
            var result = await svc.CommitStatementUploadAsync(commitStream, "dec-statement.csv", "Bank", "Equity Bank", "Owner");
            Assert.Equal(1, result.ImportedCount);
            Assert.Equal(1, result.DuplicateCount);
            Assert.Equal(1, result.SkippedDebitCount);
            Assert.Equal(1, result.ClosedPeriodCount);
            Assert.Equal("2026-12-18", result.DateRangeStart);
            Assert.Equal("2026-12-18", result.DateRangeEnd);
        }

        // Verify staged as Unmatched with zero auto-settlement
        var txs = await db.BankTransactions.ToListAsync();
        Assert.Single(txs);
        Assert.Equal(BankTransactionStatus.Unmatched, txs[0].Status);
        Assert.Null(txs[0].PaymentId);
        Assert.Equal(18000m, txs[0].Amount);
        Assert.Equal("TKA100001", txs[0].ExternalTransactionReference);
        Assert.Empty(await db.Payments.ToListAsync());
        Assert.Contains(await db.AuditLogs.ToListAsync(), a => a.Action == "BankStatementImported");

        // 3. Re-uploading the exact same file skips all previously imported deposits
        using (var reuploadStream = new MemoryStream(Encoding.UTF8.GetBytes(csv)))
        {
            var secondPreview = await svc.PreviewStatementUploadAsync(reuploadStream, "dec-statement.csv", "Bank", "Equity Bank");
            Assert.Equal(0, secondPreview.ReadyCount);
            Assert.Equal(2, secondPreview.DuplicateCount);
        }
    }

    [Fact]
    public void DownloadImportTemplate_ReturnsBlankSampleOnly_WithoutLiveData()
    {
        using var db = CreateInMemoryDb();
        db.BankTransactions.Add(new BankTransaction
        {
            ExternalTransactionReference = "SECRET-LIVE-REF-999",
            DepositorName = "REAL LIVE CUSTOMER",
            Amount = 55000m,
            TransactionDate = new DateTime(2026, 12, 18),
            SourceChannel = "Bank",
            BankName = "Equity Bank"
        });
        db.SaveChanges();

        var svc = CreateService(db);
        var cfg = new ConfigurationBuilder().Build();
        var ctrl = new BankReconController(svc, db, cfg);

        var fileResult = Assert.IsType<FileContentResult>(ctrl.DownloadImportTemplate());
        var text = Encoding.UTF8.GetString(fileResult.FileContents);

        Assert.Contains("Date,Depositor / Description,Reference,Credit (KES),Debit (KES),Balance (KES)", text);
        Assert.DoesNotContain("SECRET-LIVE-REF-999", text);
        Assert.DoesNotContain("REAL LIVE CUSTOMER", text);
    }
}
