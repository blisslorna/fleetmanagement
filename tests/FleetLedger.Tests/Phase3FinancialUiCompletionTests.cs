using System;
using System.Linq;
using System.Reflection;
using System.Security.Claims;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;
using Xunit;
using FleetLedger.Application.DTOs;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Infrastructure.Services;
using FleetLedger.Web.Controllers.Api;

namespace FleetLedger.Tests;

[Collection("BackupEnvironment")]
public class Phase3FinancialUiCompletionTests
{
    private const string RootConnBase = "Server=localhost;Port=3306;User=root;Password=1234;TreatTinyAsBoolean=true;SslMode=None;AllowUserVariables=True;";

    private static FleetLedgerDbContext CreateInMemoryDb(string name)
        => new(new DbContextOptionsBuilder<FleetLedgerDbContext>()
            .UseInMemoryDatabase(name)
            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
            .Options);

    private static FleetLedgerDbContext CreateMySqlContext(string dbName)
        => new(new DbContextOptionsBuilder<FleetLedgerDbContext>()
            .UseMySql($"{RootConnBase}Database={dbName};", new MySqlServerVersion(new Version(8, 0, 43)))
            .Options);

    private static async Task CreateEphemeralDatabaseAsync(string dbName)
    {
        await using var conn = new MySqlConnection(RootConnBase);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"DROP DATABASE IF EXISTS `{dbName}`; CREATE DATABASE `{dbName}` CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;";
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task DropEphemeralDatabaseAsync(string dbName)
    {
        await using var conn = new MySqlConnection(RootConnBase);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"DROP DATABASE IF EXISTS `{dbName}`;";
        await cmd.ExecuteNonQueryAsync();
    }

    private static (JournalService Journal, SubledgerAccountingService Subledger, ExpenseService Expense, ReversalService Reversal) CreateServices(FleetLedgerDbContext db)
    {
        var audit = new AuditService(db);
        var journal = new JournalService(db, audit);
        var subledger = new SubledgerAccountingService(db, journal, audit);
        var expense = new ExpenseService(db, audit, journal);
        var reversal = new ReversalService(db, audit, journal);
        return (journal, subledger, expense, reversal);
    }

    private static ClaimsPrincipal CreateUser(string role, string name = "TestUser")
        => new(new ClaimsIdentity([new Claim(ClaimTypes.Name, name), new Claim(ClaimTypes.Role, role)], "TestAuth"));

    [Fact]
    public void WorkstreamA_Controllers_EnforceOwnerAdminAuthorizationOnMutations()
    {
        Assert.NotNull(typeof(AccountingController).GetCustomAttribute<AuthorizeAttribute>());
        Assert.NotNull(typeof(ExpensesController).GetCustomAttribute<AuthorizeAttribute>());

        var acctMutations = new[]
        {
            nameof(AccountingController.PostJournal),
            nameof(AccountingController.ReverseJournal),
            nameof(AccountingController.CreatePeriod),
            nameof(AccountingController.ClosePeriod),
            nameof(AccountingController.ReopenPeriod),
            nameof(AccountingController.RecordSavingsContribution),
            nameof(AccountingController.RecordSavingsWithdrawal),
            nameof(AccountingController.DisburseDriverLoan),
            nameof(AccountingController.RepayDriverLoan),
            nameof(AccountingController.CreateBusinessLoan),
            nameof(AccountingController.RepayBusinessLoan),
            nameof(AccountingController.AcquireFixedAsset),
            nameof(AccountingController.DepreciateFixedAsset),
            nameof(AccountingController.DisposeFixedAsset),
            nameof(AccountingController.RecordEquityMovement),
            nameof(AccountingController.InitializeHistoricalAccounting)
        };

        foreach (var methodName in acctMutations)
        {
            var method = typeof(AccountingController).GetMethod(methodName);
            Assert.NotNull(method);
            var perm = method!.GetCustomAttribute<FleetLedger.Web.Security.RequirePermissionAttribute>();
            Assert.NotNull(perm);
            Assert.Contains("accounting.manage", perm!.PermissionKeys);
        }

        var expRecord = typeof(ExpensesController).GetMethod(nameof(ExpensesController.RecordExpense))!
            .GetCustomAttribute<FleetLedger.Web.Security.RequirePermissionAttribute>();
        var expRev = typeof(ExpensesController).GetMethod(nameof(ExpensesController.ReverseWithMode))!
            .GetCustomAttribute<FleetLedger.Web.Security.RequirePermissionAttribute>();
        Assert.NotNull(expRecord);
        Assert.Contains("financial.expense", expRecord!.PermissionKeys);
        Assert.NotNull(expRev);
        Assert.Contains("financial.void_expense", expRev!.PermissionKeys);

        // Owner, Admin, and FinanceOfficer (accountant) hold accounting.manage; read-only/ops roles do not
        Assert.True(FleetLedger.Application.Common.RolePermissions.HasPermission("Owner", "accounting.manage"));
        Assert.True(FleetLedger.Application.Common.RolePermissions.HasPermission("Admin", "accounting.manage"));
        Assert.True(FleetLedger.Application.Common.RolePermissions.HasPermission("FinanceOfficer", "accounting.manage"));
        Assert.False(FleetLedger.Application.Common.RolePermissions.HasPermission("OperationsOfficer", "accounting.manage"));
        Assert.False(FleetLedger.Application.Common.RolePermissions.HasPermission("Auditor", "accounting.manage"));
        Assert.False(FleetLedger.Application.Common.RolePermissions.HasPermission("Viewer", "accounting.manage"));
    }

    [Fact]
    public async Task WorkstreamA_SubledgerRoundtrips_Savings_Loans_FixedAssets()
    {
        await using var db = CreateInMemoryDb($"p3_subledgers_{Guid.NewGuid():N}");
        var (journal, subledger, _, _) = CreateServices(db);
        await journal.EnsureSystemAccountsSeededAsync();

        var driver = new Driver { FullName = "Grace Wanjiku", PhoneNumber = "0711000111", Status = DriverStatus.Active };
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        var cRes = await subledger.RecordSavingsContributionAsync(new DriverSavingsRequestDto(driver.Id, 5000m, DateTime.UtcNow.Date, "M-Pesa"), "Owner");
        Assert.True(cRes.IsSuccess);
        var wRes = await subledger.RecordSavingsWithdrawalAsync(new DriverSavingsRequestDto(driver.Id, 1500m, DateTime.UtcNow.Date, "Cash"), "Owner");
        Assert.True(wRes.IsSuccess);
        var savings = await subledger.GetDriverSavingsAsync(driver.Id);
        Assert.Equal(2, savings.Count);

        var dlRes = await subledger.DisburseDriverLoanAsync(new DisburseDriverLoanRequestDto(driver.Id, 10000m, 5m, DateTime.UtcNow.Date, "Bank"), "Owner");
        Assert.True(dlRes.IsSuccess);
        var dlrRes = await subledger.RecordDriverLoanRepaymentAsync(new DriverLoanRepaymentRequestDto(dlRes.Value!.Id, 4000m, 200m, DateTime.UtcNow.Date, "M-Pesa"), "Owner");
        Assert.True(dlrRes.IsSuccess);
        Assert.Equal(6000m, dlrRes.Value!.OutstandingPrincipal);

        var blRes = await subledger.RecordBusinessLoanProceedsAsync(new CreateBusinessLoanRequestDto("Equity Bank", 200000m, 12m, DateTime.UtcNow.Date, null, "Bank"), "Owner");
        Assert.True(blRes.IsSuccess);
        var blrRes = await subledger.RecordBusinessLoanRepaymentAsync(new BusinessLoanRepaymentRequestDto(blRes.Value!.Id, 25000m, 2000m, DateTime.UtcNow.Date, "Bank"), "Owner");
        Assert.True(blrRes.IsSuccess);
        Assert.Equal(175000m, blrRes.Value!.OutstandingPrincipal);

        var faRes = await subledger.AcquireFixedAssetAsync(new AcquireFixedAssetRequestDto("Diagnostic Scanner", 120000m, 20000m, 60, DateTime.UtcNow.Date, null, "Bank"), "Owner");
        Assert.True(faRes.IsSuccess);
        var depRes = await subledger.RecordDepreciationAsync(new RecordDepreciationRequestDto(faRes.Value!.Id, 5000m, DateTime.UtcNow.Date), "Owner");
        Assert.True(depRes.IsSuccess);
        Assert.Equal(115000m, depRes.Value!.NetBookValue);
        var dispRes = await subledger.DisposeFixedAssetAsync(new DisposeFixedAssetRequestDto(faRes.Value!.Id, DateTime.UtcNow.Date, 110000m, "Bank"), "Owner");
        Assert.True(dispRes.IsSuccess);
        Assert.Equal(FixedAssetStatus.Disposed, dispRes.Value!.Status);
    }

    [Fact]
    public async Task WorkstreamB_ExpenseReversalModeController_SupportsAllFourScenarios()
    {
        await using var db = CreateInMemoryDb($"p3_exprev_{Guid.NewGuid():N}");
        var (journal, _, expenseSvc, reversalSvc) = CreateServices(db);
        await journal.EnsureSystemAccountsSeededAsync();

        var controller = new ExpensesController(expenseSvc, reversalSvc)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = CreateUser("Owner") } }
        };

        // 1. Unpaid Credit Expense -> UnpaidCancellation
        var unpaidExp = await expenseSvc.RecordExpenseAsync(new CreateExpenseDto(ExpenseScope.FleetGeneral, null, ExpenseCategory.Maintenance, 3000m, DateTime.UtcNow.Date, "Unpaid repair", "Credit", "AutoGarage"));
        Assert.True(unpaidExp.IsSuccess);
        var res1 = await controller.ReverseWithMode(unpaidExp.Value!.Id, new ExpenseReversalModeRequest(ExpenseReversalMode.UnpaidCancellation, "Cancelled invoice")) as OkObjectResult;
        Assert.NotNull(res1);

        // 2. Paid Expense -> ErroneousRecordCorrection
        var paidExp1 = await expenseSvc.RecordExpenseAsync(new CreateExpenseDto(ExpenseScope.FleetGeneral, null, ExpenseCategory.Fuel, 2000m, DateTime.UtcNow.Date, "Paid fuel", "Cash", "Shell"));
        var res2 = await controller.ReverseWithMode(paidExp1.Value!.Id, new ExpenseReversalModeRequest(ExpenseReversalMode.ErroneousRecordCorrection, "Entered twice")) as OkObjectResult;
        Assert.NotNull(res2);

        // 3. Paid Expense -> PaidWithoutRefund -> creates Receivable 1110 + FinancialReversalRecord
        var paidExp2 = await expenseSvc.RecordExpenseAsync(new CreateExpenseDto(ExpenseScope.FleetGeneral, null, ExpenseCategory.Maintenance, 4500m, DateTime.UtcNow.Date, "Spare part", "Bank", "PartsLtd"));
        var res3 = await controller.ReverseWithMode(paidExp2.Value!.Id, new ExpenseReversalModeRequest(ExpenseReversalMode.PaidWithoutRefund, "Returned part awaiting refund")) as OkObjectResult;
        Assert.NotNull(res3);
        Assert.True(await db.FinancialReversalRecords.AnyAsync(r => r.EntityType == ReversalEntityType.Expense && r.EntityId == paidExp2.Value!.Id));

        // 4. ActualSupplierRefund on that same PaidWithoutRefund expense settles 1110 Receivable cleanly
        var res4 = await controller.ReverseWithMode(paidExp2.Value!.Id, new ExpenseReversalModeRequest(ExpenseReversalMode.ActualSupplierRefund, "Supplier settled credit", 4500m, DateTime.UtcNow.Date, "BNK-REF-01")) as OkObjectResult;
        Assert.NotNull(res4);

        var tb = await journal.GetTrialBalanceAsync();
        Assert.True(tb.IsBalanced);
    }

    [Fact]
    public async Task CreditExpenseSettlement_And_OutgoingBankDebitRouting_WorkEndToEnd()
    {
        await using var db = CreateInMemoryDb($"p3_settle_out_{Guid.NewGuid():N}");
        var (journal, subledger, expenseSvc, _, audit) = CreateServicesWithAudit(db);
        await journal.EnsureSystemAccountsSeededAsync();

        var creditExp = await expenseSvc.RecordExpenseAsync(new CreateExpenseDto(
            ExpenseScope.FleetGeneral, null, ExpenseCategory.Maintenance, 6500m, DateTime.UtcNow.Date,
            "Tyres on credit", "Credit", "TyreMart"));
        Assert.True(creditExp.IsSuccess);
        Assert.False(creditExp.Value!.IsCreditSettled);

        var settleRes = await expenseSvc.SettleCreditExpenseAsync(new SettleCreditExpenseDto(
            creditExp.Value!.Id, "M-Pesa", DateTime.UtcNow.Date, "MPESA-PAY-01", "Owner"));
        Assert.True(settleRes.IsSuccess);
        Assert.True(settleRes.Value!.IsCreditSettled);

        var dupSettle = await expenseSvc.SettleCreditExpenseAsync(new SettleCreditExpenseDto(
            creditExp.Value!.Id, "Cash", DateTime.UtcNow.Date, "DUP", "Owner"));
        Assert.False(dupSettle.IsSuccess);

        var bizLoan = await subledger.RecordBusinessLoanProceedsAsync(
            new CreateBusinessLoanRequestDto("KCB Bank", 100000m, 10m, DateTime.UtcNow.Date, null, "Bank"), "Owner");
        Assert.True(bizLoan.IsSuccess);

        var creditExp2 = await expenseSvc.RecordExpenseAsync(new CreateExpenseDto(
            ExpenseScope.FleetGeneral, null, ExpenseCategory.Maintenance, 3200m, DateTime.UtcNow.Date,
            "Battery on credit", "Credit", "AutoParts"));
        Assert.True(creditExp2.IsSuccess);

        var parserFactory = new FleetLedger.Infrastructure.BankIntegration.BankStatementParserFactory(
            new FleetLedger.Infrastructure.BankIntegration.Parsers.ProfileDrivenCsvParser());
        var assignSvc = new DriverAssignmentService(db, audit);
        var prepSvc = new VehiclePrepaymentService(db, audit, journal);
        var allocSvc = new PaymentAllocationService(db, audit, prepSvc, journal);
        var resSvc = new PaymentResolutionService(db, assignSvc, audit);
        var drvSvc = new DriverService(db, audit);
        var notifSvc = new NotificationService(db, new NullAppLogger());
        var reconSvc = new BankReconciliationService(db, parserFactory, resSvc, drvSvc, allocSvc, notifSvc, subledger, expenseSvc, journal);

        var txFee = new BankTransaction { BankName = "Equity Bank", ExternalTransactionReference = "FEE-01", TransactionFingerprint = "fp-fee-01", Amount = 250m, TransactionDate = DateTime.UtcNow.Date, DepositorName = "Bank Fee", OriginalDepositorName = "Bank Fee", Direction = TransactionDirection.Debit, SourceType = PaymentSourceType.BankStatement, Status = BankTransactionStatus.NeedsReview };
        var txDraw = new BankTransaction { BankName = "Equity Bank", ExternalTransactionReference = "DRW-01", TransactionFingerprint = "fp-drw-01", Amount = 5000m, TransactionDate = DateTime.UtcNow.Date, DepositorName = "Owner Draw", OriginalDepositorName = "Owner Draw", Direction = TransactionDirection.Debit, SourceType = PaymentSourceType.BankStatement, Status = BankTransactionStatus.NeedsReview };
        var txLoan = new BankTransaction { BankName = "Equity Bank", ExternalTransactionReference = "BLN-01", TransactionFingerprint = "fp-bln-01", Amount = 15000m, TransactionDate = DateTime.UtcNow.Date, DepositorName = "KCB Loan", OriginalDepositorName = "KCB Loan", Direction = TransactionDirection.Debit, SourceType = PaymentSourceType.BankStatement, Status = BankTransactionStatus.NeedsReview };
        var txExp = new BankTransaction { BankName = "Equity Bank", ExternalTransactionReference = "EXP-01", TransactionFingerprint = "fp-exp-01", Amount = 3200m, TransactionDate = DateTime.UtcNow.Date, DepositorName = "AutoParts", OriginalDepositorName = "AutoParts", Direction = TransactionDirection.Debit, SourceType = PaymentSourceType.BankStatement, Status = BankTransactionStatus.NeedsReview };
        db.BankTransactions.AddRange(txFee, txDraw, txLoan, txExp);
        await db.SaveChangesAsync();

        Assert.Equal(BankDepositPurpose.BankChargeOrFee, (await reconSvc.RouteDepositAsync(new RouteBankDepositDto(txFee.Id, BankDepositPurpose.BankChargeOrFee, Reason: "Monthly fee"))).Purpose);
        Assert.Equal(BankDepositPurpose.OwnerWithdrawal, (await reconSvc.RouteDepositAsync(new RouteBankDepositDto(txDraw.Id, BankDepositPurpose.OwnerWithdrawal, Reason: "Owner drawings"))).Purpose);
        Assert.Equal(BankDepositPurpose.BusinessLoanRepayment, (await reconSvc.RouteDepositAsync(new RouteBankDepositDto(txLoan.Id, BankDepositPurpose.BusinessLoanRepayment, BusinessLoanId: bizLoan.Value!.Id, PrincipalPaid: 15000m, InterestPaid: 0m, Reason: "Loan installment"))).Purpose);
        Assert.Equal(BankDepositPurpose.SettleUnpaidExpense, (await reconSvc.RouteDepositAsync(new RouteBankDepositDto(txExp.Id, BankDepositPurpose.SettleUnpaidExpense, ExpenseId: creditExp2.Value!.Id, Reason: "Paid supplier"))).Purpose);

        var tb2 = await journal.GetTrialBalanceAsync();
        Assert.True(tb2.IsBalanced);
    }

    [Fact]
    public async Task MaintenanceService_CreateUpdateCancel_PostsAndReversesGeneralLedgerAtomically()
    {
        await using var db = CreateInMemoryDb($"p3_maint_gl_{Guid.NewGuid():N}");
        var (journal, _, expenseSvc, _, audit) = CreateServicesWithAudit(db);
        await journal.EnsureSystemAccountsSeededAsync();

        var vehicle = new Vehicle { RegistrationNumber = "KDP 100A", Make = "Toyota", Model = "HiAce", CurrentMileage = 10000, Status = VehicleStatus.Active };
        db.Vehicles.Add(vehicle);
        await db.SaveChangesAsync();

        var maintSvc = new MaintenanceService(db, audit, expenseSvc);
        var created = await maintSvc.CreateMaintenanceAsync(new CreateMaintenanceDto(
            VehicleId: vehicle.Id,
            ServiceDate: DateTime.UtcNow.Date,
            MaintenanceType: MaintenanceType.EngineService,
            Description: "Oil and filter",
            Mileage: 10500,
            Cost: 8000m,
            Garage: "AutoCare",
            InitialStatus: MaintenanceStatus.InProgress,
            AlsoRecordExpense: true));

        Assert.NotNull(created.ExpenseId);
        Assert.Equal(1, await db.JournalEntries.CountAsync(j => j.SourceType == AccountingSourceType.Expense));

        await maintSvc.UpdateMaintenanceAsync(new UpdateMaintenanceDto(
            Id: created.Id,
            ServiceDate: DateTime.UtcNow.Date,
            MaintenanceType: MaintenanceType.EngineService,
            Description: "Oil, filter & plugs",
            Mileage: 10500,
            Cost: 9500m,
            Garage: "AutoCare",
            NextServiceDate: null,
            NextServiceMileage: null,
            Status: MaintenanceStatus.InProgress,
            InvoiceNumber: null,
            TechnicianNotes: null,
            Notes: null,
            AlsoRecordExpense: true));

        Assert.True(await db.JournalEntries.AnyAsync(j => j.SourceType == AccountingSourceType.ExpenseVoid || j.Status == JournalEntryStatus.Reversed));

        await maintSvc.TransitionStatusAsync(created.Id, MaintenanceStatus.Cancelled, "Cancelled job");
        var tb = await journal.GetTrialBalanceAsync();
        Assert.True(tb.IsBalanced);
        var maintGl = tb.Rows.FirstOrDefault(l => l.AccountCode == "5120");
        Assert.Equal(0m, (maintGl?.DebitBalance ?? 0m) - (maintGl?.CreditBalance ?? 0m));
    }

    private static (JournalService Journal, SubledgerAccountingService Subledger, ExpenseService Expense, ReversalService Reversal, AuditService Audit) CreateServicesWithAudit(FleetLedgerDbContext db)
    {
        var audit = new AuditService(db);
        var journal = new JournalService(db, audit);
        var subledger = new SubledgerAccountingService(db, journal, audit);
        var expense = new ExpenseService(db, audit, journal);
        var reversal = new ReversalService(db, audit, journal);
        return (journal, subledger, expense, reversal, audit);
    }

    [Fact]
    public async Task BankReconciliation_RouteDeposit_SupportsSavings_LoanRepayment_And_OwnerCapital()
    {
        await using var db = CreateInMemoryDb($"p3_route_dep_{Guid.NewGuid():N}");
        var (journal, subledger, _, _, audit) = CreateServicesWithAudit(db);
        await journal.EnsureSystemAccountsSeededAsync();

        var driver = new Driver { FullName = "Samuel Kamau", PhoneNumber = "0712345678", Status = DriverStatus.Active };
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        var loanRes = await subledger.DisburseDriverLoanAsync(
            new DisburseDriverLoanRequestDto(driver.Id, 10000m, 0m, DateTime.UtcNow.Date, "Cash"), "Owner");
        Assert.True(loanRes.IsSuccess);

        var parserFactory = new FleetLedger.Infrastructure.BankIntegration.BankStatementParserFactory(
            new FleetLedger.Infrastructure.BankIntegration.Parsers.ProfileDrivenCsvParser());
        var assignSvc = new DriverAssignmentService(db, audit);
        var prepSvc = new VehiclePrepaymentService(db, audit, journal);
        var allocSvc = new PaymentAllocationService(db, audit, prepSvc, journal);
        var resSvc = new PaymentResolutionService(db, assignSvc, audit);
        var drvSvc = new DriverService(db, audit);
        var notifSvc = new NotificationService(db, new NullAppLogger());
        var reconSvc = new BankReconciliationService(db, parserFactory, resSvc, drvSvc, allocSvc, notifSvc, subledger);

        var txSavings = new BankTransaction
        {
            BankName = "M-Pesa",
            ExternalTransactionReference = "MP-SAV-01",
            TransactionFingerprint = "fp-sav-01",
            Amount = 3000m,
            TransactionDate = DateTime.UtcNow.Date,
            DepositorName = "Unknown",
            OriginalDepositorName = "Unknown",
            Direction = TransactionDirection.Credit,
            SourceType = PaymentSourceType.BankStatement,
            Status = BankTransactionStatus.NeedsReview
        };
        var txLoan = new BankTransaction
        {
            BankName = "Equity Bank",
            ExternalTransactionReference = "EQ-LN-01",
            TransactionFingerprint = "fp-ln-01",
            Amount = 4000m,
            TransactionDate = DateTime.UtcNow.Date,
            DepositorName = "Unknown",
            OriginalDepositorName = "Unknown",
            Direction = TransactionDirection.Credit,
            SourceType = PaymentSourceType.BankStatement,
            Status = BankTransactionStatus.NeedsReview
        };
        var txCap = new BankTransaction
        {
            BankName = "Equity Bank",
            ExternalTransactionReference = "EQ-CAP-01",
            TransactionFingerprint = "fp-cap-01",
            Amount = 20000m,
            TransactionDate = DateTime.UtcNow.Date,
            DepositorName = "Owner",
            OriginalDepositorName = "Owner",
            Direction = TransactionDirection.Credit,
            SourceType = PaymentSourceType.BankStatement,
            Status = BankTransactionStatus.NeedsReview
        };
        db.BankTransactions.AddRange(txSavings, txLoan, txCap);
        await db.SaveChangesAsync();

        var r1 = await reconSvc.RouteDepositAsync(new RouteBankDepositDto(txSavings.Id, BankDepositPurpose.DriverSavings, DriverId: driver.Id, Reason: "Driver savings"));
        Assert.Equal(BankDepositPurpose.DriverSavings, r1.Purpose);
        Assert.Equal(BankTransactionStatus.ManuallyReconciled, (await db.BankTransactions.FindAsync(txSavings.Id))!.Status);
        Assert.Single(await subledger.GetDriverSavingsAsync(driver.Id));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            reconSvc.RouteDepositAsync(new RouteBankDepositDto(txSavings.Id, BankDepositPurpose.DriverSavings, DriverId: driver.Id)));

        var r2 = await reconSvc.RouteDepositAsync(new RouteBankDepositDto(txLoan.Id, BankDepositPurpose.DriverLoanRepayment, DriverId: driver.Id, DriverLoanId: loanRes.Value!.Id, PrincipalPaid: 4000m, InterestPaid: 0m, Reason: "Loan repay"));
        Assert.Equal(BankDepositPurpose.DriverLoanRepayment, r2.Purpose);
        var updatedLoan = (await subledger.GetDriverLoansAsync(driver.Id)).Single();
        Assert.Equal(6000m, updatedLoan.OutstandingPrincipal);

        var r3 = await reconSvc.RouteDepositAsync(new RouteBankDepositDto(txCap.Id, BankDepositPurpose.OwnerCapital, Reason: "Owner capital"));
        Assert.Equal(BankDepositPurpose.OwnerCapital, r3.Purpose);

        var tb = await journal.GetTrialBalanceAsync();
        Assert.True(tb.IsBalanced);
    }

    private sealed class NullAppLogger : FleetLedger.Application.Interfaces.IAppLogger
    {
        public void LogInfo(string message, string service = "System", string operation = "General", string? performedBy = null) { }
        public void LogWarning(string message, string service = "System", string operation = "General", string? performedBy = null) { }
        public void LogError(string message, Exception? exception = null, string service = "System", string operation = "General", string? performedBy = null) { }
        public void LogCritical(string message, Exception? exception = null, string service = "System", string operation = "General", string? performedBy = null) { }
    }

    [Fact]
    public async Task WorkstreamC_PagedJournals_And_OverlappingPeriodValidation()
    {
        await using var db = CreateInMemoryDb($"p3_journals_{Guid.NewGuid():N}");
        var (journal, _, _, _) = CreateServices(db);
        await journal.EnsureSystemAccountsSeededAsync();

        for (var i = 1; i <= 5; i++)
        {
            await journal.PostJournalAsync(new PostJournalRequestDto(
                DateTime.UtcNow.Date,
                $"Batch entry {i}",
                i % 2 == 0 ? AccountingSourceType.Manual : AccountingSourceType.Expense,
                $"BATCH-{i}",
                [
                    new JournalLineInputDto("5110", 1000m * i, 0m, "Debit"),
                    new JournalLineInputDto("1010", 0m, 1000m * i, "Credit")
                ]), "Owner");
        }

        var paged = await journal.GetJournalEntriesPagedAsync(sourceType: AccountingSourceType.Manual, page: 1, pageSize: 2);
        Assert.Equal(2, paged.TotalCount);
        Assert.Equal(2, paged.Items.Count);

        var p1 = await journal.CreateAccountingPeriodAsync(new CreateAccountingPeriodRequestDto("2027-01", "January 2027", new DateTime(2027, 1, 1), new DateTime(2027, 1, 31)), "Owner");
        Assert.True(p1.IsSuccess);
        var overlap = await journal.CreateAccountingPeriodAsync(new CreateAccountingPeriodRequestDto("2027-01B", "Overlap", new DateTime(2027, 1, 15), new DateTime(2027, 2, 15)), "Owner");
        Assert.False(overlap.IsSuccess);
        Assert.Contains("overlap", overlap.ErrorMessage!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task WorkstreamD_E_F_HistoricalPreview_MonthEndStatus_And_Exports()
    {
        await using var db = CreateInMemoryDb($"p3_def_{Guid.NewGuid():N}");
        var (journal, _, _, _) = CreateServices(db);
        await journal.EnsureSystemAccountsSeededAsync();

        db.Expenses.Add(new Expense
        {
            Category = ExpenseCategory.Fuel,
            Amount = 1800m,
            ExpenseDate = DateTime.UtcNow.Date,
            Description = "Historical unposted fuel",
            Status = ExpenseStatus.Active,
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();

        var preview = await journal.GetHistoricalInitializationPreviewAsync();
        Assert.True(preview.UnpostedExpensesCount >= 1);
        Assert.True(preview.TotalEligibleAmount >= 1800m);
        Assert.NotNull(preview.Categories);
        Assert.NotEmpty(preview.Categories!);
        Assert.Empty(db.JournalEntries); // Preview must remain read-only

        var status = await journal.GetMonthEndStatusAsync();
        Assert.True(status.TrialBalanceBalanced);

        var xlsxRes = await journal.ExportReportAsync("trial-balance", "xlsx");
        Assert.True(xlsxRes.IsSuccess);
        Assert.StartsWith("PK", Encoding.ASCII.GetString(xlsxRes.Value!.Content, 0, 2));
        Assert.Equal("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", xlsxRes.Value!.ContentType);

        var csvRes = await journal.ExportReportAsync("income-statement", "csv");
        Assert.True(csvRes.IsSuccess);
        var csvText = Encoding.UTF8.GetString(csvRes.Value!.Content);
        Assert.Contains("Total Revenue", csvText);
    }

    [Fact]
    public async Task Phase3_MySql8_EndToEnd_Subledgers_ExpenseReversal_And_Exports()
    {
        var dbName = $"fl_p3_{Guid.NewGuid():N}"[..18];
        await CreateEphemeralDatabaseAsync(dbName);
        try
        {
            await using var db = CreateMySqlContext(dbName);
            await db.Database.MigrateAsync();
            var (journal, subledger, expenseSvc, _) = CreateServices(db);
            await journal.EnsureSystemAccountsSeededAsync();

            var driver = new Driver { FullName = "MySQL P3 Driver", PhoneNumber = "0722999888", Status = DriverStatus.Active };
            db.Drivers.Add(driver);
            await db.SaveChangesAsync();

            var sav = await subledger.RecordSavingsContributionAsync(new DriverSavingsRequestDto(driver.Id, 2500m, DateTime.UtcNow.Date, "M-Pesa"), "Owner");
            Assert.True(sav.IsSuccess);

            var exp = await expenseSvc.RecordExpenseAsync(new CreateExpenseDto(ExpenseScope.FleetGeneral, null, ExpenseCategory.Maintenance, 1200m, DateTime.UtcNow.Date, "MySQL credit repair", "Credit", "Garage"));
            Assert.True(exp.IsSuccess);

            var paged = await journal.GetJournalEntriesPagedAsync(page: 1, pageSize: 10);
            Assert.True(paged.TotalCount >= 2);

            var tbXlsx = await journal.ExportReportAsync("trial-balance", "xlsx");
            Assert.True(tbXlsx.IsSuccess);
            Assert.True(tbXlsx.Value!.Content.Length > 500);
        }
        finally
        {
            await DropEphemeralDatabaseAsync(dbName);
        }
    }
}
