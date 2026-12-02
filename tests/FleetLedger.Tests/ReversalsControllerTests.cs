#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Xunit;
using FleetLedger.Application.DTOs;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Infrastructure.Services;
using FleetLedger.Web.Controllers.Api;

namespace FleetLedger.Tests;

public class ReversalsControllerTests
{
    private static (FleetLedgerDbContext db, ReversalsController controller, ReversalService reversalService, PaymentAllocationService allocService)
        CreateTestContext(string dbName)
    {
        var options = new DbContextOptionsBuilder<FleetLedgerDbContext>()
            .UseInMemoryDatabase(databaseName: dbName)
            .Options;

        var db = new FleetLedgerDbContext(options);
        var auditService = new AuditService(db);
        var assignmentService = new DriverAssignmentService(db, auditService);
        var allocService = new PaymentAllocationService(db, auditService);
        var reversalService = new ReversalService(db, auditService);

        var httpContext = new DefaultHttpContext();
        httpContext.User = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.Name, "Owner"),
            new Claim(ClaimTypes.Role, "Owner")
        ], "TestAuth"));

        var controller = new ReversalsController(reversalService, db, auditService)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = httpContext
            }
        };

        return (db, controller, reversalService, allocService);
    }

    private static async Task<(Vehicle vehicle, Driver driver, DailyRemittance remittance, Payment payment, PaymentAllocation allocation)>
        SeedData(FleetLedgerDbContext db, decimal target = 3000m, decimal paymentAmt = 3000m, decimal allocAmt = 3000m)
    {
        var vehicle = new Vehicle { RegistrationNumber = $"KDA-{Guid.NewGuid():N}"[..8].ToUpper(), ExpectedDailyRemittance = target, Status = VehicleStatus.Active };
        var driver = new Driver { FullName = "James Mwangi", NationalId = "12345678", PhoneNumber = "0711000111", Status = DriverStatus.Active };
        db.Vehicles.Add(vehicle);
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        var today = DateTime.Today;
        var remittance = new DailyRemittance
        {
            VehicleId = vehicle.Id,
            DriverId = driver.Id,
            RemittanceDate = today,
            OriginalTarget = target,
            ExpectedAmount = target,
            DayStatus = DailyRemittanceDayStatus.Open,
            CachedAllocatedAmount = allocAmt,
            Status = DailyRemittanceStatus.FullyPaid
        };
        db.DailyRemittances.Add(remittance);

        var payment = new Payment
        {
            VehicleId = vehicle.Id,
            DriverId = driver.Id,
            Amount = paymentAmt,
            PaymentDate = today,
            Status = PaymentStatus.Confirmed,
            MatchingMethod = PaymentMatchingMethod.ExactName
        };
        db.Payments.Add(payment);
        await db.SaveChangesAsync();

        var alloc = new PaymentAllocation
        {
            PaymentId = payment.Id,
            DailyRemittanceId = remittance.Id,
            AllocatedAmount = allocAmt,
            AllocationDate = today,
            Status = PaymentAllocationStatus.Active
        };
        db.PaymentAllocations.Add(alloc);
        await db.SaveChangesAsync();

        return (vehicle, driver, remittance, payment, alloc);
    }

    [Fact]
    public async Task Test01_Preview_ValidAllocationReversal_ReturnsCanExecuteTrueAndImpactSummary()
    {
        var (db, controller, _, _) = CreateTestContext("rev_ctrl_preview_valid");
        var (_, _, _, _, alloc) = await SeedData(db, 3000m, 3000m, 3000m);

        var request = new ReversalPreviewRequestDto(
            EntityType: ReversalEntityType.PaymentAllocation,
            EntityId: alloc.Id,
            Amount: 3000m
        );

        var actionResult = await controller.Preview(request);
        var okResult = Assert.IsType<OkObjectResult>(actionResult);
        var response = Assert.IsType<ReversalPreviewResponseDto>(okResult.Value);

        Assert.True(response.CanExecute);
        Assert.Equal(3000m, response.ProposedReversalAmount);
        Assert.Contains("Reversing allocation of KES 3,000.00", response.ImpactSummary);
        Assert.Contains("Bank receipt remains confirmed", response.ImpactSummary);
    }

    [Fact]
    public async Task Test02_Preview_InvalidEntityOrExceedingAmount_ReturnsValidationErrors()
    {
        var (db, controller, _, _) = CreateTestContext("rev_ctrl_preview_invalid");
        var (_, _, _, _, alloc) = await SeedData(db, 3000m, 3000m, 3000m);

        // Case A: Amount exceeds allocated amount
        var requestExceeding = new ReversalPreviewRequestDto(
            EntityType: ReversalEntityType.PaymentAllocation,
            EntityId: alloc.Id,
            Amount: 5000m
        );

        var actionResult = await controller.Preview(requestExceeding);
        var okResult = Assert.IsType<OkObjectResult>(actionResult);
        var response = Assert.IsType<ReversalPreviewResponseDto>(okResult.Value);

        Assert.False(response.CanExecute);
        Assert.NotEmpty(response.ValidationErrors);
        Assert.Contains("exceeds allocated amount", response.ValidationErrors[0]);

        // Case B: Non-existent entity
        var requestNotFound = new ReversalPreviewRequestDto(
            EntityType: ReversalEntityType.PaymentAllocation,
            EntityId: 99999
        );

        var notFoundActionResult = await controller.Preview(requestNotFound);
        var notFoundOk = Assert.IsType<OkObjectResult>(notFoundActionResult);
        var notFoundResponse = Assert.IsType<ReversalPreviewResponseDto>(notFoundOk.Value);
        Assert.False(notFoundResponse.CanExecute);
        Assert.Contains("not found", notFoundResponse.ValidationErrors[0]);
    }

    [Fact]
    public async Task Test03_Execute_ReversePaymentAllocation_RuleA_RestoresUnallocatedWithoutTouchingBankReceipt()
    {
        var (db, controller, _, _) = CreateTestContext("rev_ctrl_alloc_rule_a");
        var (_, _, rem, payment, alloc) = await SeedData(db, 3000m, 3000m, 3000m);

        var bankTx = new BankTransaction
        {
            ExternalTransactionReference = "BANK-TX-RULEA",
            TransactionFingerprint = "fp-rulea",
            Amount = 3000m,
            TransactionDate = DateTime.Today,
            BankName = "Equity Bank",
            Status = BankTransactionStatus.Confirmed,
            PaymentId = payment.Id
        };
        db.BankTransactions.Add(bankTx);
        payment.BankTransactionId = bankTx.Id;
        await db.SaveChangesAsync();

        var request = new ExecuteReversalRequestDto(
            EntityType: ReversalEntityType.PaymentAllocation,
            EntityId: alloc.Id,
            ActionType: ReversalActionType.Reversal,
            Amount: null, // Full reversal
            ReasonCategory: ReversalReasonCategory.EnteredInError,
            ReasonDescription: "Credited to wrong shift roster",
            IdempotencyKey: "idemp_ctrl_alloc_1",
            InitiatedBy: "Owner"
        );

        var actionResult = await controller.Execute(request);
        var okResult = Assert.IsType<OkObjectResult>(actionResult);
        var resultDto = Assert.IsType<ReversalResultDto>(okResult.Value);

        Assert.Equal(3000m, resultDto.ReversedAmount);
        Assert.Equal(0m, resultDto.RemainingEffectiveAmount);

        // Verification 1: Allocation is marked Reversed, not deleted
        var updatedAlloc = await db.PaymentAllocations.FindAsync(alloc.Id);
        Assert.Equal(PaymentAllocationStatus.Reversed, updatedAlloc.Status);

        // Verification 2: Remittance balance is restored
        var updatedRem = await db.DailyRemittances.FindAsync(rem.Id);
        Assert.Equal(0m, updatedRem.CachedAllocatedAmount);
        Assert.Equal(3000m, updatedRem.GetAuthoritativeBalance());

        // Verification 3: Payment unallocated balance is restored
        var updatedPayment = await db.Payments.Include(p => p.Allocations).FirstOrDefaultAsync(p => p.Id == payment.Id);
        Assert.Equal(3000m, updatedPayment.GetRemainingUnallocatedAmount());

        // Verification 4: Bank transaction remains CONFIRMED (Rule A)
        var updatedBankTx = await db.BankTransactions.FindAsync(bankTx.Id);
        Assert.Equal(BankTransactionStatus.Confirmed, updatedBankTx.Status);
    }

    [Fact]
    public async Task Test04_Execute_ReversePayment_RuleB_CascadesToAllocationsAndCreatesCompensatingDebit()
    {
        var (db, controller, _, _) = CreateTestContext("rev_ctrl_payment_rule_b");
        var (_, _, rem, payment, alloc) = await SeedData(db, 3000m, 3000m, 3000m);

        var bankTx = new BankTransaction
        {
            ExternalTransactionReference = "BANK-TX-CASCADE",
            TransactionFingerprint = "fp-cascade-1",
            Amount = 3000m,
            TransactionDate = DateTime.Today,
            BankName = "KCB",
            Status = BankTransactionStatus.Confirmed,
            PaymentId = payment.Id
        };
        db.BankTransactions.Add(bankTx);
        payment.BankTransactionId = bankTx.Id;
        await db.SaveChangesAsync();

        var request = new ExecuteReversalRequestDto(
            EntityType: ReversalEntityType.Payment,
            EntityId: payment.Id,
            ActionType: ReversalActionType.Reversal,
            Amount: null,
            ReasonCategory: ReversalReasonCategory.BankReversalOrRecall,
            ReasonDescription: "M-Pesa reversal notification received",
            IdempotencyKey: "idemp_ctrl_payment_1",
            InitiatedBy: "Owner"
        );

        var actionResult = await controller.Execute(request);
        var okResult = Assert.IsType<OkObjectResult>(actionResult);
        var resultDto = Assert.IsType<ReversalResultDto>(okResult.Value);

        Assert.Equal(3000m, resultDto.ReversedAmount);

        // Payment status is Reversed
        var updatedPayment = await db.Payments.FindAsync(payment.Id);
        Assert.Equal(PaymentStatus.Reversed, updatedPayment.Status);

        // Dependent allocation cascade-reversed
        var updatedAlloc = await db.PaymentAllocations.FindAsync(alloc.Id);
        Assert.Equal(PaymentAllocationStatus.Reversed, updatedAlloc.Status);

        // Remittance recalculated
        var updatedRem = await db.DailyRemittances.FindAsync(rem.Id);
        Assert.Equal(0m, updatedRem.CachedAllocatedAmount);
        Assert.Equal(3000m, updatedRem.GetAuthoritativeBalance());

        // Bank transaction marked reversed
        var updatedBankTx = await db.BankTransactions.FindAsync(bankTx.Id);
        Assert.Equal(BankTransactionStatus.Reversed, updatedBankTx.Status);

        // Compensating debit transaction exists
        var debitTx = await db.BankTransactions.FirstOrDefaultAsync(b => b.RelatedTransactionId == bankTx.Id && b.Direction == TransactionDirection.Debit);
        Assert.NotNull(debitTx);
        Assert.Equal(3000m, debitTx.Amount);
    }

    [Fact]
    public async Task Test05_Execute_VoidExpense_PreservesLinkedMaintenanceHistory()
    {
        var (db, controller, _, _) = CreateTestContext("rev_ctrl_void_expense");
        var vehicle = new Vehicle { RegistrationNumber = "KDD-111X", ExpectedDailyRemittance = 4000m, Status = VehicleStatus.Active };
        db.Vehicles.Add(vehicle);
        await db.SaveChangesAsync();

        var expense = new Expense
        {
            VehicleId = vehicle.Id,
            ExpenseScope = ExpenseScope.Vehicle,
            Category = ExpenseCategory.Repairs,
            Amount = 6000m,
            Description = "Alternator repair",
            ExpenseDate = DateTime.Today,
            Status = ExpenseStatus.Active
        };
        db.Expenses.Add(expense);
        await db.SaveChangesAsync();

        var maint = new MaintenanceRecord
        {
            VehicleId = vehicle.Id,
            ExpenseId = expense.Id,
            MaintenanceType = MaintenanceType.Electrical,
            Description = "Alternator brushes replacement",
            Cost = 6000m,
            Status = MaintenanceStatus.Completed,
            ServiceDate = DateTime.Today
        };
        db.MaintenanceRecords.Add(maint);
        await db.SaveChangesAsync();

        var request = new ExecuteReversalRequestDto(
            EntityType: ReversalEntityType.Expense,
            EntityId: expense.Id,
            ActionType: ReversalActionType.Cancellation,
            Amount: null,
            ReasonCategory: ReversalReasonCategory.DuplicateRecord,
            ReasonDescription: "Duplicate garage bill entered by mistake",
            IdempotencyKey: "idemp_ctrl_void_exp_1",
            InitiatedBy: "Owner"
        );

        var actionResult = await controller.Execute(request);
        var okResult = Assert.IsType<OkObjectResult>(actionResult);
        var resultDto = Assert.IsType<ReversalResultDto>(okResult.Value);

        Assert.Equal(6000m, resultDto.ReversedAmount);

        // Expense is marked Voided, not deleted (Rule D)
        var updatedExpense = await db.Expenses.FindAsync(expense.Id);
        Assert.Equal(ExpenseStatus.Voided, updatedExpense.Status);

        // Maintenance record is PRESERVED with audit trail annotation (Rule F)
        var updatedMaint = await db.MaintenanceRecords.FindAsync(maint.Id);
        Assert.NotNull(updatedMaint);
        Assert.Equal(MaintenanceStatus.Completed, updatedMaint.Status);
        Assert.Contains("Linked expense ID", updatedMaint.Notes);
    }

    [Fact]
    public async Task Test06_Execute_RecordSupplierRefund_CreditsFundsAndRetainsValidExpense()
    {
        var (db, controller, _, _) = CreateTestContext("rev_ctrl_supplier_refund");
        var expense = new Expense
        {
            ExpenseScope = ExpenseScope.FleetGeneral,
            Category = ExpenseCategory.AdminOverhead,
            Amount = 8000m,
            Description = "Annual software subscription",
            ExpenseDate = DateTime.Today,
            Status = ExpenseStatus.Active
        };
        db.Expenses.Add(expense);
        await db.SaveChangesAsync();

        var request = new ExecuteReversalRequestDto(
            EntityType: ReversalEntityType.SupplierRefund,
            EntityId: expense.Id,
            ActionType: ReversalActionType.Correction,
            Amount: 3000m,
            ReasonCategory: ReversalReasonCategory.SupplierRefund,
            ReasonDescription: "Partial credit memo for unused license seats",
            IdempotencyKey: "idemp_ctrl_supp_refund_1",
            InitiatedBy: "Owner"
        );

        var actionResult = await controller.Execute(request);
        var okResult = Assert.IsType<OkObjectResult>(actionResult);
        var resultDto = Assert.IsType<ReversalResultDto>(okResult.Value);

        Assert.Equal(3000m, resultDto.ReversedAmount);
        Assert.Equal(5000m, resultDto.RemainingEffectiveAmount);

        // Original expense MUST remain Active at KES 8,000 (Rule D)
        var updatedExpense = await db.Expenses.FindAsync(expense.Id);
        Assert.Equal(ExpenseStatus.Active, updatedExpense.Status);
        Assert.Equal(8000m, updatedExpense.Amount);
        Assert.Contains("Supplier refund KES 3,000.00", updatedExpense.Notes);
    }

    [Fact]
    public async Task Test07_Execute_IdempotencyKeyHeader_PreventsDuplicateReversals()
    {
        var (db, controller, _, _) = CreateTestContext("rev_ctrl_idempotency");
        var (_, _, _, _, alloc) = await SeedData(db, 3000m, 3000m, 3000m);

        controller.ControllerContext.HttpContext.Request.Headers["Idempotency-Key"] = "idemp_header_shared_key";

        var request1 = new ExecuteReversalRequestDto(
            EntityType: ReversalEntityType.PaymentAllocation,
            EntityId: alloc.Id,
            ActionType: ReversalActionType.Reversal,
            Amount: null,
            ReasonCategory: ReversalReasonCategory.EnteredInError,
            ReasonDescription: "Attempt 1",
            IdempotencyKey: "idemp_header_shared_key",
            InitiatedBy: "Owner"
        );

        var result1 = await controller.Execute(request1);
        var ok1 = Assert.IsType<OkObjectResult>(result1);
        var dto1 = Assert.IsType<ReversalResultDto>(ok1.Value);

        // Immediate retry with exact same idempotency key
        var request2 = new ExecuteReversalRequestDto(
            EntityType: ReversalEntityType.PaymentAllocation,
            EntityId: alloc.Id,
            ActionType: ReversalActionType.Reversal,
            Amount: null,
            ReasonCategory: ReversalReasonCategory.EnteredInError,
            ReasonDescription: "Attempt 2 (Retry)",
            IdempotencyKey: "idemp_header_shared_key",
            InitiatedBy: "Owner"
        );

        var result2 = await controller.Execute(request2);
        var ok2 = Assert.IsType<OkObjectResult>(result2);
        var dto2 = Assert.IsType<ReversalResultDto>(ok2.Value);

        // Exact same reversal record is returned idempotently
        Assert.Equal(dto1.ReversalRecordId, dto2.ReversalRecordId);
        Assert.Equal(dto1.ReversalReferenceNumber, dto2.ReversalReferenceNumber);

        var recordsCount = await db.FinancialReversalRecords.CountAsync(r => r.IdempotencyKey == "idemp_header_shared_key");
        Assert.Equal(1, recordsCount);
    }

    [Fact]
    public async Task Test08_GetHistory_ReturnsUniversalAuditRecords()
    {
        var (db, controller, _, _) = CreateTestContext("rev_ctrl_history");
        var (_, _, _, _, alloc) = await SeedData(db, 3000m, 3000m, 3000m);

        var request = new ExecuteReversalRequestDto(
            EntityType: ReversalEntityType.PaymentAllocation,
            EntityId: alloc.Id,
            ActionType: ReversalActionType.Reversal,
            Amount: null,
            ReasonCategory: ReversalReasonCategory.EnteredInError,
            ReasonDescription: "History test audit record",
            IdempotencyKey: "idemp_hist_1",
            InitiatedBy: "Admin"
        );
        await controller.Execute(request);

        var historyResult = await controller.GetHistory(ReversalEntityType.PaymentAllocation, alloc.Id);
        var okResult = Assert.IsType<OkObjectResult>(historyResult);
        var records = Assert.IsAssignableFrom<IEnumerable<FinancialReversalRecord>>(okResult.Value).ToList();

        Assert.Single(records);
        Assert.Equal(alloc.Id, records[0].EntityId);
        Assert.Equal("History test audit record", records[0].ReasonDescription);
    }

    [Fact]
    public async Task Test09_HighRiskReversal_QueuedAsPending_WhenInitiatedByFinanceOfficer()
    {
        var (db, controller, _, _) = CreateTestContext("rev_ctrl_highrisk_pending");

        // Set caller as FinanceOfficer
        controller.ControllerContext.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.Name, "JaneFinance"),
            new Claim(ClaimTypes.Role, "FinanceOfficer")
        ], "TestAuth"));

        var expense = new Expense
        {
            Category = ExpenseCategory.SpareParts,
            Description = "Engine overhaul parts",
            Amount = 80000m,
            Status = ExpenseStatus.Active
        };
        db.Expenses.Add(expense);
        await db.SaveChangesAsync();

        var request = new ExecuteReversalRequestDto(
            EntityType: ReversalEntityType.SupplierRefund,
            EntityId: expense.Id,
            ActionType: ReversalActionType.Correction,
            Amount: 60000m, // >= 50,000 threshold
            ReasonCategory: ReversalReasonCategory.Other,
            ReasonDescription: "Faulty engine cylinder kit returned to supplier",
            IdempotencyKey: "idemp_highrisk_1",
            InitiatedBy: "JaneFinance"
        );

        var result = await controller.Execute(request);
        var okResult = Assert.IsType<OkObjectResult>(result);

        // Verify that it is queued as pending
        var val = Assert.IsType<PendingReversalResponseDto>(okResult.Value);
        Assert.True(val.PendingApproval);

        var record = await db.FinancialReversalRecords.FirstOrDefaultAsync(r => r.IdempotencyKey == "idemp_highrisk_1");
        Assert.NotNull(record);
        Assert.Equal(FinancialReversalStatus.Pending, record.Status);
        Assert.Equal("JaneFinance", record.InitiatedBy);

        // Financial balance has NOT been modified yet (Rule: zero balance mutation before approval)
        var freshExpense = await db.Expenses.FindAsync(expense.Id);
        Assert.DoesNotContain("Supplier refund", freshExpense.Notes ?? "");
    }

    [Fact]
    public async Task Test10_ApprovePendingReversal_ByOwner_ExecutesAtomically()
    {
        var (db, controller, _, _) = CreateTestContext("rev_ctrl_approve_owner");

        var expense = new Expense
        {
            Category = ExpenseCategory.SpareParts,
            Description = "Transmission rebuild kit",
            Amount = 70000m,
            Status = ExpenseStatus.Active
        };
        db.Expenses.Add(expense);
        await db.SaveChangesAsync();

        var pending = new FinancialReversalRecord
        {
            ReversalReferenceNumber = "REV-PENDING-001",
            EntityType = ReversalEntityType.SupplierRefund,
            EntityId = expense.Id,
            ActionType = ReversalActionType.Correction,
            OriginalAmount = 70000m,
            ReversedAmount = 55000m,
            RemainingEffectiveAmount = 15000m,
            ReasonCategory = ReversalReasonCategory.Other,
            ReasonDescription = "Return of duplicate gearbox parts",
            IdempotencyKey = "key_pending_01",
            InitiatedBy = "JaneFinance",
            Status = FinancialReversalStatus.Pending
        };
        db.FinancialReversalRecords.Add(pending);
        await db.SaveChangesAsync();

        // Caller is Owner
        controller.ControllerContext.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.Name, "FleetOwner"),
            new Claim(ClaimTypes.Role, "Owner")
        ], "TestAuth"));

        var approveResult = await controller.ApprovePendingReversal(pending.Id);
        var okResult = Assert.IsType<OkObjectResult>(approveResult);
        var val = Assert.IsType<ApproveReversalResponseDto>(okResult.Value);
        Assert.True(val.Success);

        // Record is now Completed and AuthorizedBy is FleetOwner
        var updated = await db.FinancialReversalRecords.FindAsync(pending.Id);
        Assert.Equal(FinancialReversalStatus.Completed, updated.Status);
        Assert.Equal("FleetOwner", updated.AuthorizedBy);

        // Net expense notes updated atomically
        var updatedExp = await db.Expenses.FindAsync(expense.Id);
        Assert.Contains("Supplier refund KES 55,000.00", updatedExp.Notes);
    }

    [Fact]
    public async Task Test11_AntiSelfApproval_RejectsInitiatorFromApproving()
    {
        var (db, controller, _, _) = CreateTestContext("rev_ctrl_antiselfapproval");

        var pending = new FinancialReversalRecord
        {
            ReversalReferenceNumber = "REV-PENDING-002",
            EntityType = ReversalEntityType.SupplierRefund,
            EntityId = 1,
            ActionType = ReversalActionType.Correction,
            OriginalAmount = 60000m,
            ReversedAmount = 60000m,
            ReasonDescription = "High risk return",
            IdempotencyKey = "key_pending_02",
            InitiatedBy = "FleetOwner", // Initiator is FleetOwner
            Status = FinancialReversalStatus.Pending
        };
        db.FinancialReversalRecords.Add(pending);
        await db.SaveChangesAsync();

        // Approver attempts self-approval
        controller.ControllerContext.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.Name, "FleetOwner"),
            new Claim(ClaimTypes.Role, "Owner")
        ], "TestAuth"));

        var result = await controller.ApprovePendingReversal(pending.Id);
        var badReq = Assert.IsType<BadRequestObjectResult>(result);
        var val = Assert.IsType<ReversalActionResponseDto>(badReq.Value);
        Assert.Contains("Separation of duties violation", val.Message);
    }

    [Fact]
    public async Task Test12_UnauthorizedRole_CannotExecuteReversal()
    {
        var (db, controller, _, _) = CreateTestContext("rev_ctrl_unauth_viewer");

        // Caller is Viewer
        controller.ControllerContext.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.Name, "JohnViewer"),
            new Claim(ClaimTypes.Role, "Viewer")
        ], "TestAuth"));

        var request = new ExecuteReversalRequestDto(
            EntityType: ReversalEntityType.Expense,
            EntityId: 10,
            ActionType: ReversalActionType.Cancellation,
            Amount: null,
            ReasonCategory: ReversalReasonCategory.EnteredInError,
            ReasonDescription: "Unauthorized attempt",
            IdempotencyKey: "key_viewer_fail",
            InitiatedBy: "JohnViewer"
        );

        var result = await controller.Execute(request);
        var statusResult = Assert.IsType<ObjectResult>(result);
        Assert.Equal(403, statusResult.StatusCode);

        // Verify audit log captured denial
        var denialLog = await db.AuditLogs.FirstOrDefaultAsync(a => a.Action == "AuthorizationDenied");
        Assert.NotNull(denialLog);
        Assert.Equal("JohnViewer", denialLog.PerformedBy);
    }
}
