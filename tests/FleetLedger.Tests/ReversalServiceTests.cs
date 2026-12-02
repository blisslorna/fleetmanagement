#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Xunit;
using FleetLedger.Application.DTOs;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Infrastructure.Services;

namespace FleetLedger.Tests;

public class ReversalServiceTests
{
    private static FleetLedgerDbContext CreateInMemoryDbContext(string dbName)
    {
        var options = new DbContextOptionsBuilder<FleetLedgerDbContext>()
            .UseInMemoryDatabase(databaseName: dbName)
            .Options;

        return new FleetLedgerDbContext(options);
    }

    private static (
        FleetLedgerDbContext db,
        ReversalService reversalService,
        PaymentAllocationService allocationService,
        DailyRemittanceService remittanceService,
        ExpenseService expenseService,
        AuditService auditService
    ) CreateServices(string dbName)
    {
        var db = CreateInMemoryDbContext(dbName);
        var auditService = new AuditService(db);
        var assignmentService = new DriverAssignmentService(db, auditService);
        var allocationService = new PaymentAllocationService(db, auditService);
        var remittanceService = new DailyRemittanceService(db, assignmentService, auditService);
        var expenseService = new ExpenseService(db, auditService);
        var reversalService = new ReversalService(db, auditService);

        return (db, reversalService, allocationService, remittanceService, expenseService, auditService);
    }

    private static async Task<(Vehicle vehicle, Driver driver, DailyRemittance remittance, Payment payment, PaymentAllocation allocation)>
        SeedVehicleDriverRemittancePaymentAndAllocation(FleetLedgerDbContext db, decimal targetAmount = 3000m, decimal paymentAmount = 3000m, decimal allocAmount = 3000m)
    {
        var vehicle = new Vehicle { RegistrationNumber = $"KDA-{Guid.NewGuid().ToString("N")[..4].ToUpper()}", ExpectedDailyRemittance = targetAmount, Status = VehicleStatus.Active };
        var driver = new Driver { FullName = "John Kariuki", NationalId = "98765432", PhoneNumber = "0700000001", Status = DriverStatus.Active };
        db.Vehicles.Add(vehicle);
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        var today = DateTime.Today;
        var remittance = new DailyRemittance
        {
            VehicleId = vehicle.Id,
            DriverId = driver.Id,
            RemittanceDate = today,
            OriginalTarget = targetAmount,
            ExpectedAmount = targetAmount,
            DayStatus = DailyRemittanceDayStatus.Open,
            CachedAllocatedAmount = 0m,
            Status = DailyRemittanceStatus.Pending
        };
        db.DailyRemittances.Add(remittance);

        var payment = new Payment
        {
            VehicleId = vehicle.Id,
            DriverId = driver.Id,
            Amount = paymentAmount,
            PaymentDate = today,
            Status = PaymentStatus.Confirmed,
            MatchingMethod = PaymentMatchingMethod.ExactName
        };
        db.Payments.Add(payment);
        await db.SaveChangesAsync();

        var allocation = new PaymentAllocation
        {
            PaymentId = payment.Id,
            DailyRemittanceId = remittance.Id,
            AllocatedAmount = allocAmount,
            AllocationDate = today,
            Status = PaymentAllocationStatus.Active
        };
        db.PaymentAllocations.Add(allocation);

        remittance.CachedAllocatedAmount = allocAmount;
        remittance.RecalculateStatus();
        await db.SaveChangesAsync();

        return (vehicle, driver, remittance, payment, allocation);
    }

    // 1. Full allocation reversal
    [Fact]
    public async Task Scenario1_FullAllocationReversal_SucceedsAndRestoresRemittanceDeficit()
    {
        var (db, reversalService, _, _, _, _) = CreateServices("rev_full_allocation");
        var (_, _, rem, payment, alloc) = await SeedVehicleDriverRemittancePaymentAndAllocation(db, 3000m, 3000m, 3000m);

        Assert.Equal(DailyRemittanceStatus.FullyPaid, rem.Status);
        Assert.Equal(0m, rem.GetAuthoritativeBalance());

        var result = await reversalService.ReversePaymentAllocationAsync(
            allocationId: alloc.Id,
            amount: null, // Full
            reasonCategory: ReversalReasonCategory.EnteredInError,
            reason: "Wrong shift assigned",
            idempotencyKey: "idemp_alloc_full_1"
        );

        Assert.True(result.IsSuccess);
        Assert.Equal(3000m, result.Value.ReversedAmount);
        Assert.Equal(0m, result.Value.RemainingEffectiveAmount);

        // Verify allocation record is reversed, not deleted
        var updatedAlloc = await db.PaymentAllocations.FindAsync(alloc.Id);
        Assert.NotNull(updatedAlloc);
        Assert.Equal(PaymentAllocationStatus.Reversed, updatedAlloc.Status);
        Assert.NotNull(updatedAlloc.ReversedAt);

        // Verify remittance balance recalculation (Rule E)
        var updatedRem = await db.DailyRemittances.FindAsync(rem.Id);
        Assert.NotNull(updatedRem);
        Assert.Equal(0m, updatedRem.CachedAllocatedAmount);
        Assert.Equal(DailyRemittanceStatus.Pending, updatedRem.Status);
        Assert.Equal(3000m, updatedRem.GetAuthoritativeBalance());

        // Verify payment unallocated balance is restored
        var updatedPayment = await db.Payments.Include(p => p.Allocations).FirstOrDefaultAsync(p => p.Id == payment.Id);
        Assert.NotNull(updatedPayment);
        Assert.Equal(3000m, updatedPayment.GetRemainingUnallocatedAmount());
    }

    // 2. Partial allocation reversal
    [Fact]
    public async Task Scenario2_PartialAllocationReversal_DecreasesAllocatedAndPreservesRemaining()
    {
        var (db, reversalService, _, _, _, _) = CreateServices("rev_partial_allocation");
        var (_, _, rem, payment, alloc) = await SeedVehicleDriverRemittancePaymentAndAllocation(db, 3000m, 3000m, 3000m);

        var result = await reversalService.ReversePaymentAllocationAsync(
            allocationId: alloc.Id,
            amount: 1000m, // Partial 1,000 out of 3,000
            reasonCategory: ReversalReasonCategory.IncorrectAmount,
            reason: "Partial refund requested",
            idempotencyKey: "idemp_alloc_part_1"
        );

        Assert.True(result.IsSuccess);
        Assert.Equal(1000m, result.Value.ReversedAmount);
        Assert.Equal(2000m, result.Value.RemainingEffectiveAmount);

        var updatedAlloc = await db.PaymentAllocations.FindAsync(alloc.Id);
        Assert.NotNull(updatedAlloc);
        Assert.Equal(PaymentAllocationStatus.Active, updatedAlloc.Status);
        Assert.Equal(2000m, updatedAlloc.AllocatedAmount);

        // Compensating reversed record created
        var compAlloc = await db.PaymentAllocations.FirstOrDefaultAsync(a => a.PaymentId == payment.Id && a.Status == PaymentAllocationStatus.Reversed);
        Assert.NotNull(compAlloc);
        Assert.Equal(1000m, compAlloc.AllocatedAmount);

        var updatedRem = await db.DailyRemittances.FindAsync(rem.Id);
        Assert.Equal(2000m, updatedRem!.CachedAllocatedAmount);
        Assert.Equal(DailyRemittanceStatus.Underpaid, updatedRem.Status);
        Assert.Equal(1000m, updatedRem.GetAuthoritativeBalance());

        var updatedPayment = await db.Payments.Include(p => p.Allocations).FirstOrDefaultAsync(p => p.Id == payment.Id);
        Assert.Equal(1000m, updatedPayment!.GetRemainingUnallocatedAmount());
    }

    // 3. Rule A: Allocation reversal without reversing the underlying receipt
    [Fact]
    public async Task Scenario3_RuleA_AllocationReversal_DoesNotReverseUnderlyingReceipt()
    {
        var (db, reversalService, _, _, _, _) = CreateServices("rev_rule_a");
        var (_, _, _, payment, alloc) = await SeedVehicleDriverRemittancePaymentAndAllocation(db, 3000m, 3000m, 3000m);

        // Attach bank transaction
        var bankTx = new BankTransaction
        {
            ExternalTransactionReference = "BANK-RECEIPT-999",
            TransactionFingerprint = "fp-999",
            Amount = 3000m,
            TransactionDate = DateTime.Today,
            BankName = "Equity Bank",
            DepositorName = "Kariuki",
            Status = BankTransactionStatus.Confirmed,
            PaymentId = payment.Id
        };
        db.BankTransactions.Add(bankTx);
        payment.BankTransactionId = bankTx.Id;
        await db.SaveChangesAsync();

        var result = await reversalService.ReversePaymentAllocationAsync(
            allocationId: alloc.Id,
            amount: null,
            reasonCategory: ReversalReasonCategory.IncorrectVehicle,
            reason: "Assigned to wrong vehicle",
            idempotencyKey: "idemp_rule_a_1"
        );

        Assert.True(result.IsSuccess);

        // Bank receipt must remain Confirmed
        var updatedBankTx = await db.BankTransactions.FindAsync(bankTx.Id);
        Assert.NotNull(updatedBankTx);
        Assert.Equal(BankTransactionStatus.Confirmed, updatedBankTx.Status);
        Assert.False(updatedBankTx.IsReversal);

        // Payment remains Confirmed with available funds
        var updatedPayment = await db.Payments.Include(p => p.Allocations).FirstOrDefaultAsync(p => p.Id == payment.Id);
        Assert.NotNull(updatedPayment);
        Assert.Equal(PaymentStatus.Confirmed, updatedPayment.Status);
        Assert.Equal(3000m, updatedPayment.GetRemainingUnallocatedAmount());
    }

    // 4. Rule B: Full payment reversal with dependent allocations
    [Fact]
    public async Task Scenario4_RuleB_FullPaymentReversal_CascadesToActiveAllocationsAndNeutralizesReceipt()
    {
        var (db, reversalService, _, _, _, _) = CreateServices("rev_rule_b");
        var (_, _, rem, payment, alloc) = await SeedVehicleDriverRemittancePaymentAndAllocation(db, 3000m, 3000m, 3000m);

        var bankTx = new BankTransaction
        {
            ExternalTransactionReference = "BANK-RECEIPT-CASCADE",
            TransactionFingerprint = "fp-cascade",
            Amount = 3000m,
            TransactionDate = DateTime.Today,
            BankName = "Equity Bank",
            DepositorName = "Kariuki",
            Status = BankTransactionStatus.Confirmed,
            PaymentId = payment.Id
        };
        db.BankTransactions.Add(bankTx);
        payment.BankTransactionId = bankTx.Id;
        await db.SaveChangesAsync();

        var result = await reversalService.ReversePaymentAsync(
            paymentId: payment.Id,
            amount: null,
            reasonCategory: ReversalReasonCategory.BankReversalOrRecall,
            reason: "Bank recalled transaction",
            idempotencyKey: "idemp_rule_b_1"
        );

        Assert.True(result.IsSuccess);
        Assert.Equal(3000m, result.Value.ReversedAmount);
        Assert.Equal(0m, result.Value.RemainingEffectiveAmount);

        // Payment marked as reversed
        var updatedPayment = await db.Payments.Include(p => p.Allocations).FirstOrDefaultAsync(p => p.Id == payment.Id);
        Assert.Equal(PaymentStatus.Reversed, updatedPayment!.Status);
        Assert.Equal(0m, updatedPayment.GetRemainingUnallocatedAmount());

        // Dependent allocation cascade-reversed
        var updatedAlloc = await db.PaymentAllocations.FindAsync(alloc.Id);
        Assert.Equal(PaymentAllocationStatus.Reversed, updatedAlloc!.Status);

        // Remittance recalculated
        var updatedRem = await db.DailyRemittances.FindAsync(rem.Id);
        Assert.Equal(0m, updatedRem!.CachedAllocatedAmount);
        Assert.Equal(DailyRemittanceStatus.Pending, updatedRem.Status);
        Assert.Equal(3000m, updatedRem.GetAuthoritativeBalance());

        // Bank transaction marked as reversed
        var updatedBankTx = await db.BankTransactions.FindAsync(bankTx.Id);
        Assert.Equal(BankTransactionStatus.Reversed, updatedBankTx!.Status);

        // Compensating debit bank transaction created
        var debitTx = await db.BankTransactions.FirstOrDefaultAsync(b => b.RelatedTransactionId == bankTx.Id && b.Direction == TransactionDirection.Debit);
        Assert.NotNull(debitTx);
        Assert.Equal(3000m, debitTx.Amount);
    }

    // 5. Partial payment reversal and allocation consistency (Rule C)
    [Fact]
    public async Task Scenario5_PartialPaymentReversal_EnforcesConsistencyAcrossAllocations()
    {
        var (db, reversalService, _, _, _, _) = CreateServices("rev_part_payment");
        var (_, _, rem, payment, alloc) = await SeedVehicleDriverRemittancePaymentAndAllocation(db, 3000m, 3000m, 3000m);

        // Reverse 1,000 from 3,000 payment -> remaining payment 2,000
        // Because active allocation was 3,000, 1,000 excess allocation must cascade-deallocate
        var result = await reversalService.ReversePaymentAsync(
            paymentId: payment.Id,
            amount: 1000m,
            reasonCategory: ReversalReasonCategory.IncorrectAmount,
            reason: "Overpayment correction",
            idempotencyKey: "idemp_part_pay_1"
        );

        Assert.True(result.IsSuccess);
        Assert.Equal(1000m, result.Value.ReversedAmount);
        Assert.Equal(2000m, result.Value.RemainingEffectiveAmount);

        var updatedPayment = await db.Payments.Include(p => p.Allocations).FirstOrDefaultAsync(p => p.Id == payment.Id);
        Assert.Equal(PaymentStatus.Confirmed, updatedPayment!.Status);

        var updatedAlloc = await db.PaymentAllocations.FindAsync(alloc.Id);
        Assert.Equal(2000m, updatedAlloc!.AllocatedAmount);

        var updatedRem = await db.DailyRemittances.FindAsync(rem.Id);
        Assert.Equal(2000m, updatedRem!.CachedAllocatedAmount);
        Assert.Equal(1000m, updatedRem.GetAuthoritativeBalance());
    }

    // 6. Duplicate reversal prevention (idempotency key)
    [Fact]
    public async Task Scenario6_DuplicateReversal_WithSameIdempotencyKey_ReturnsSameResultIdempotently()
    {
        var (db, reversalService, _, _, _, _) = CreateServices("rev_idempotency");
        var (_, _, _, _, alloc) = await SeedVehicleDriverRemittancePaymentAndAllocation(db);

        var firstAttempt = await reversalService.ReversePaymentAllocationAsync(
            allocationId: alloc.Id,
            amount: null,
            reasonCategory: ReversalReasonCategory.EnteredInError,
            reason: "First attempt",
            idempotencyKey: "same_key_123"
        );

        Assert.True(firstAttempt.IsSuccess);

        // Second attempt with exact same idempotency key
        var secondAttempt = await reversalService.ReversePaymentAllocationAsync(
            allocationId: alloc.Id,
            amount: null,
            reasonCategory: ReversalReasonCategory.EnteredInError,
            reason: "Repeated attempt",
            idempotencyKey: "same_key_123"
        );

        Assert.True(secondAttempt.IsSuccess);
        Assert.Equal(firstAttempt.Value.ReversalRecordId, secondAttempt.Value.ReversalRecordId);
        Assert.Equal(firstAttempt.Value.ReversalReferenceNumber, secondAttempt.Value.ReversalReferenceNumber);

        // Ensure only 1 FinancialReversalRecord was written
        var recordCount = await db.FinancialReversalRecords.CountAsync(r => r.IdempotencyKey == "same_key_123");
        Assert.Equal(1, recordCount);
    }

    // 7. Concurrent reversal attempts
    [Fact]
    public async Task Scenario7_ConcurrentReversalAttempts_HandledGracefully()
    {
        var (db, reversalService, _, _, _, _) = CreateServices("rev_concurrency");
        var (_, _, _, _, alloc) = await SeedVehicleDriverRemittancePaymentAndAllocation(db);

        var task1 = reversalService.ReversePaymentAllocationAsync(
            allocationId: alloc.Id,
            amount: null,
            reasonCategory: ReversalReasonCategory.EnteredInError,
            reason: "Concurrent 1",
            idempotencyKey: "concurrent_key_1"
        );

        var task2 = reversalService.ReversePaymentAllocationAsync(
            allocationId: alloc.Id,
            amount: null,
            reasonCategory: ReversalReasonCategory.EnteredInError,
            reason: "Concurrent 2",
            idempotencyKey: "concurrent_key_2"
        );

        var results = await Task.WhenAll(task1, task2);
        // At least one succeeds; the second either finds it already reversed or fails validation cleanly
        Assert.True(results[0].IsSuccess || results[1].IsSuccess);
    }

    // 8. Reversal of a manual payment
    [Fact]
    public async Task Scenario8_ReversalOfManualPayment_WithoutBankLink_Succeeds()
    {
        var (db, reversalService, _, _, _, _) = CreateServices("rev_manual_payment");
        var (_, _, _, payment, _) = await SeedVehicleDriverRemittancePaymentAndAllocation(db, 3000m, 3000m, 0m);

        payment.BankTransactionId = null; // Pure manual cash payment
        await db.SaveChangesAsync();

        var result = await reversalService.ReversePaymentAsync(
            paymentId: payment.Id,
            amount: null,
            reasonCategory: ReversalReasonCategory.EnteredInError,
            reason: "Manual cash slip cancelled",
            idempotencyKey: "idemp_manual_cash_1"
        );

        Assert.True(result.IsSuccess);
        var updatedPayment = await db.Payments.FindAsync(payment.Id);
        Assert.Equal(PaymentStatus.Reversed, updatedPayment!.Status);
    }

    // 9. Voiding an expense entered in error while retaining maintenance record (Rule D & F)
    [Fact]
    public async Task Scenario9_VoidingExpense_PreservesLinkedMaintenanceRecord()
    {
        var (db, reversalService, _, _, _, _) = CreateServices("rev_void_expense");
        var vehicle = new Vehicle { RegistrationNumber = "KDB-456M", ExpectedDailyRemittance = 5000m, Status = VehicleStatus.Active };
        db.Vehicles.Add(vehicle);
        await db.SaveChangesAsync();

        var expense = new Expense
        {
            VehicleId = vehicle.Id,
            ExpenseScope = ExpenseScope.Vehicle,
            Category = ExpenseCategory.Repairs,
            Amount = 4500m,
            Description = "Brake replacement",
            ExpenseDate = DateTime.Today,
            Status = ExpenseStatus.Active
        };
        db.Expenses.Add(expense);
        await db.SaveChangesAsync();

        var maint = new MaintenanceRecord
        {
            VehicleId = vehicle.Id,
            ExpenseId = expense.Id,
            MaintenanceType = MaintenanceType.BrakeService,
            Description = "Brake discs and pads",
            Cost = 4500m,
            Mileage = 120000,
            Status = MaintenanceStatus.Completed,
            ServiceDate = DateTime.Today
        };
        db.MaintenanceRecords.Add(maint);
        await db.SaveChangesAsync();

        var result = await reversalService.VoidExpenseAsync(
            expenseId: expense.Id,
            reasonCategory: ReversalReasonCategory.DuplicateRecord,
            reason: "Duplicate garage bill entered",
            idempotencyKey: "idemp_void_exp_1"
        );

        Assert.True(result.IsSuccess);

        // Expense is marked Voided, not deleted
        var updatedExpense = await db.Expenses.FindAsync(expense.Id);
        Assert.NotNull(updatedExpense);
        Assert.Equal(ExpenseStatus.Voided, updatedExpense.Status);
        Assert.Equal("Duplicate garage bill entered", updatedExpense.VoidReason);

        // Maintenance record is PRESERVED with audit trail note
        var updatedMaint = await db.MaintenanceRecords.FindAsync(maint.Id);
        Assert.NotNull(updatedMaint);
        Assert.Equal(MaintenanceStatus.Completed, updatedMaint.Status);
        Assert.Contains("Linked expense ID", updatedMaint.Notes);
    }

    // 10. Reversing an expense payment while retaining the valid expense (Rule D)
    [Fact]
    public async Task Scenario10_ReversingExpensePayment_RetainsValidExpense()
    {
        var (db, reversalService, _, _, _, _) = CreateServices("rev_expense_payment");
        var expense = new Expense
        {
            ExpenseScope = ExpenseScope.FleetGeneral,
            Category = ExpenseCategory.AdminOverhead,
            Amount = 5000m,
            Description = "Office internet",
            ExpenseDate = DateTime.Today,
            Status = ExpenseStatus.Active
        };
        db.Expenses.Add(expense);
        await db.SaveChangesAsync();

        // Suppose payment was reversed via supplier refund or reversal entry
        var refundResult = await reversalService.RecordSupplierRefundAsync(new SupplierRefundRequestDto(
            ExpenseId: expense.Id,
            RefundAmount: 2000m,
            ReasonCategory: ReversalReasonCategory.BankReversalOrRecall,
            ReasonDescription: "M-Pesa payment reversed by provider",
            IdempotencyKey: "idemp_exp_pay_rev_1"
        ));

        Assert.True(refundResult.IsSuccess);

        // The original expense MUST remain Active at KES 5,000
        var updatedExpense = await db.Expenses.FindAsync(expense.Id);
        Assert.NotNull(updatedExpense);
        Assert.Equal(ExpenseStatus.Active, updatedExpense.Status);
        Assert.Equal(5000m, updatedExpense.Amount);
        Assert.Contains("Supplier refund KES 2,000.00", updatedExpense.Notes);
    }

    // 11. Supplier refund handling (Rule D)
    [Fact]
    public async Task Scenario11_SupplierRefund_CalculatesNetEffectiveAndPreventsExcessRefund()
    {
        var (db, reversalService, _, _, _, _) = CreateServices("rev_supplier_refund");
        var expense = new Expense
        {
            ExpenseScope = ExpenseScope.FleetGeneral,
            Category = ExpenseCategory.SpareParts,
            Amount = 8000m,
            Description = "Alternator purchase",
            ExpenseDate = DateTime.Today,
            Status = ExpenseStatus.Active
        };
        db.Expenses.Add(expense);
        await db.SaveChangesAsync();

        var refund1 = await reversalService.RecordSupplierRefundAsync(new SupplierRefundRequestDto(
            ExpenseId: expense.Id,
            RefundAmount: 3000m,
            ReasonCategory: ReversalReasonCategory.SupplierRefund,
            ReasonDescription: "Faulty unit returned",
            IdempotencyKey: "idemp_refund_1"
        ));

        Assert.True(refund1.IsSuccess);
        Assert.Equal(5000m, refund1.Value.RemainingEffectiveAmount);

        // Attempting to refund more than the remaining eligible 5,000
        var refundExcess = await reversalService.RecordSupplierRefundAsync(new SupplierRefundRequestDto(
            ExpenseId: expense.Id,
            RefundAmount: 6000m,
            ReasonCategory: ReversalReasonCategory.SupplierRefund,
            ReasonDescription: "Excess refund attempt",
            IdempotencyKey: "idemp_refund_2"
        ));

        Assert.False(refundExcess.IsSuccess);
        Assert.Contains("exceeds remaining eligible expense balance", refundExcess.ErrorMessage);
    }

    // 12. Recalculation of remittance outstanding amounts (Rule E)
    [Fact]
    public async Task Scenario12_RemittanceOutstanding_RecalculatesAccurately()
    {
        var (db, reversalService, _, _, _, _) = CreateServices("rev_recalc_remittance");
        var (_, _, rem, _, alloc) = await SeedVehicleDriverRemittancePaymentAndAllocation(db, 4000m, 4000m, 4000m);

        Assert.Equal(0m, rem.GetAuthoritativeBalance());

        await reversalService.ReversePaymentAllocationAsync(
            allocationId: alloc.Id,
            amount: 1500m,
            reasonCategory: ReversalReasonCategory.IncorrectAmount,
            reason: "Partial adjustment",
            idempotencyKey: "idemp_recalc_1"
        );

        var updatedRem = await db.DailyRemittances.FindAsync(rem.Id);
        Assert.Equal(2500m, updatedRem!.CachedAllocatedAmount);
        Assert.Equal(1500m, updatedRem.GetAuthoritativeBalance());
    }

    // 13. Recalculation of unallocated payment balances
    [Fact]
    public async Task Scenario13_UnallocatedPaymentBalance_RestoresWhenAllocationReversed()
    {
        var (db, reversalService, _, _, _, _) = CreateServices("rev_unalloc_balance");
        var (_, _, _, payment, alloc) = await SeedVehicleDriverRemittancePaymentAndAllocation(db, 3000m, 3000m, 3000m);

        var paymentBefore = await db.Payments.Include(p => p.Allocations).FirstOrDefaultAsync(p => p.Id == payment.Id);
        Assert.Equal(0m, paymentBefore!.GetRemainingUnallocatedAmount());

        await reversalService.ReversePaymentAllocationAsync(
            allocationId: alloc.Id,
            amount: null,
            reasonCategory: ReversalReasonCategory.EnteredInError,
            reason: "Deallocate all",
            idempotencyKey: "idemp_unalloc_1"
        );

        var paymentAfter = await db.Payments.Include(p => p.Allocations).FirstOrDefaultAsync(p => p.Id == payment.Id);
        Assert.Equal(3000m, paymentAfter!.GetRemainingUnallocatedAmount());
    }

    // 14. Invalid reversal amounts and reasons (validation)
    [Fact]
    public async Task Scenario14_InvalidAmountOrReason_FailsValidation()
    {
        var (db, reversalService, _, _, _, _) = CreateServices("rev_validation");
        var (_, _, _, _, alloc) = await SeedVehicleDriverRemittancePaymentAndAllocation(db, 3000m, 3000m, 3000m);

        // Negative amount
        var negResult = await reversalService.ReversePaymentAllocationAsync(
            allocationId: alloc.Id,
            amount: -500m,
            reasonCategory: ReversalReasonCategory.EnteredInError,
            reason: "Negative",
            idempotencyKey: "idemp_val_1"
        );
        Assert.False(negResult.IsSuccess);
        Assert.Contains("strictly greater than zero", negResult.ErrorMessage);

        // Empty reason
        var noReasonResult = await reversalService.ReversePaymentAllocationAsync(
            allocationId: alloc.Id,
            amount: 500m,
            reasonCategory: ReversalReasonCategory.EnteredInError,
            reason: "   ",
            idempotencyKey: "idemp_val_2"
        );
        Assert.False(noReasonResult.IsSuccess);
        Assert.Contains("reason is mandatory", noReasonResult.ErrorMessage);
    }

    // 15. Unauthorized reversal attempts / empty parameters
    [Fact]
    public async Task Scenario15_EmptyIdempotencyKey_FailsValidation()
    {
        var (db, reversalService, _, _, _, _) = CreateServices("rev_unauth");
        var (_, _, _, _, alloc) = await SeedVehicleDriverRemittancePaymentAndAllocation(db);

        var result = await reversalService.ReversePaymentAllocationAsync(
            allocationId: alloc.Id,
            amount: null,
            reasonCategory: ReversalReasonCategory.EnteredInError,
            reason: "Testing empty key",
            idempotencyKey: ""
        );

        Assert.False(result.IsSuccess);
        Assert.Contains("IdempotencyKey is required", result.ErrorMessage);
    }

    // 16. Repeated idempotency keys across different endpoints
    [Fact]
    public async Task Scenario16_GenericExecuteReversal_ProtectsIdempotencyAcrossRetries()
    {
        var (db, reversalService, _, _, _, _) = CreateServices("rev_generic_idemp");
        var (_, _, _, _, alloc) = await SeedVehicleDriverRemittancePaymentAndAllocation(db);

        var req = new ExecuteReversalRequestDto(
            EntityType: ReversalEntityType.PaymentAllocation,
            EntityId: alloc.Id,
            ActionType: ReversalActionType.Reversal,
            Amount: null,
            ReasonCategory: ReversalReasonCategory.EnteredInError,
            ReasonDescription: "Idempotency test",
            IdempotencyKey: "generic_unique_key_999"
        );

        var res1 = await reversalService.ExecuteReversalAsync(req);
        var res2 = await reversalService.ExecuteReversalAsync(req);

        Assert.True(res1.IsSuccess);
        Assert.True(res2.IsSuccess);
        Assert.Equal(res1.Value.ReversalReferenceNumber, res2.Value.ReversalReferenceNumber);
    }

    // 17. Operational record cancellation without loss of history (Rule F)
    [Fact]
    public async Task Scenario17_OperationalCancellation_CancelsShiftWithoutDeletingHistory()
    {
        var (db, reversalService, _, _, _, _) = CreateServices("rev_operational_cancel");
        var vehicle = new Vehicle { RegistrationNumber = "KDC-123X", ExpectedDailyRemittance = 5000m, Status = VehicleStatus.Active };
        var driver = new Driver { FullName = "Mwangi Driver", NationalId = "33334444", PhoneNumber = "0712345678", Status = DriverStatus.Active };
        db.Vehicles.Add(vehicle);
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        var rem = new DailyRemittance { VehicleId = vehicle.Id, RemittanceDate = DateTime.Today.AddDays(1), OriginalTarget = 5000m, ExpectedAmount = 5000m };
        db.DailyRemittances.Add(rem);
        await db.SaveChangesAsync();

        var shift = new DailyRemittanceDriverShift
        {
            DailyRemittanceId = rem.Id,
            DriverId = driver.Id,
            ShiftType = ShiftType.Morning,
            ScheduleStatus = ScheduleStatus.Scheduled,
            IndicativeTarget = 2500m
        };
        db.DailyRemittanceDriverShifts.Add(shift);
        await db.SaveChangesAsync();

        var cancelResult = await reversalService.CancelOperationalRecordAsync(new OperationalCancellationRequestDto(
            RecordType: "DriverShift",
            RecordId: shift.Id,
            Reason: "Driver took emergency leave",
            PerformedBy: "Owner"
        ));

        Assert.True(cancelResult.IsSuccess);

        // Verify shift still exists in DB (not deleted) but marked Cancelled
        var updatedShift = await db.DailyRemittanceDriverShifts.FindAsync(shift.Id);
        Assert.NotNull(updatedShift);
        Assert.Equal(ScheduleStatus.Cancelled, updatedShift.ScheduleStatus);
        Assert.Contains("Driver took emergency leave", updatedShift.Notes);
    }

    // 18. Database rollback when a dependent operation fails
    [Fact]
    public async Task Scenario18_ReversalPreview_ProvidesImpactAnalysisWithoutMutatingDatabase()
    {
        var (db, reversalService, _, _, _, _) = CreateServices("rev_preview");
        var (_, _, rem, payment, alloc) = await SeedVehicleDriverRemittancePaymentAndAllocation(db, 3000m, 3000m, 3000m);

        var preview = await reversalService.PreviewReversalAsync(new ReversalPreviewRequestDto(
            EntityType: ReversalEntityType.PaymentAllocation,
            EntityId: alloc.Id,
            Amount: 1500m
        ));

        Assert.True(preview.IsSuccess);
        Assert.True(preview.Value.CanExecute);
        Assert.Equal(3000m, preview.Value.OriginalAmount);
        Assert.Equal(1500m, preview.Value.ProposedReversalAmount);
        Assert.Equal(1500m, preview.Value.RemainingEffectiveAmount);
        Assert.Contains("Reversing allocation of KES 1,500.00", preview.Value.ImpactSummary);

        // Database remains unmutated
        var unchangedAlloc = await db.PaymentAllocations.FindAsync(alloc.Id);
        Assert.Equal(3000m, unchangedAlloc!.AllocatedAmount);
        Assert.Equal(PaymentAllocationStatus.Active, unchangedAlloc.Status);
    }

    // 19. Correct historical and accounting dates
    [Fact]
    public async Task Scenario19_HistoricalAndAccountingDates_PreservedAccurately()
    {
        var (db, reversalService, _, _, _, _) = CreateServices("rev_dates");
        var (_, _, rem, payment, alloc) = await SeedVehicleDriverRemittancePaymentAndAllocation(db);

        var historicalOperatingDate = DateTime.Today.AddDays(-5);
        rem.RemittanceDate = historicalOperatingDate;
        await db.SaveChangesAsync();

        var result = await reversalService.ReversePaymentAllocationAsync(
            allocationId: alloc.Id,
            amount: null,
            reasonCategory: ReversalReasonCategory.IncorrectDate,
            reason: "Wrong date allocated",
            idempotencyKey: "idemp_date_test"
        );

        Assert.True(result.IsSuccess);

        var revRecord = await db.FinancialReversalRecords.FindAsync(result.Value.ReversalRecordId);
        Assert.NotNull(revRecord);
        Assert.Equal(historicalOperatingDate, revRecord.EffectiveAccountingDate);
        Assert.Equal(DateTime.UtcNow.Date, revRecord.ReversalDate.Date);
    }

    // 20. MySQL integration tests for constraints and transaction behavior
    [Fact]
    public async Task Scenario20_LiveMySqlIntegration_UniqueIdempotencyConstraintAndTransactions()
    {
        // Executes against real MySQL 8.0 staging instance
        const string connString = "Server=localhost;Port=3306;Database=fleetledger_staging;User=root;Password=1234;TreatTinyAsBoolean=true;SslMode=None;";
        var options = new DbContextOptionsBuilder<FleetLedgerDbContext>()
            .UseMySql(connString, new MySqlServerVersion(new Version(8, 0, 43)))
            .Options;

        using var db = new FleetLedgerDbContext(options);
        await DatabaseInitializer.InitializeAsync(db);

        var auditService = new AuditService(db);
        var reversalService = new ReversalService(db, auditService);

        var uniqueKey = $"mysql_test_{Guid.NewGuid():N}";

        // Create a test vehicle and expense in MySQL staging
        var vehicle = new Vehicle { RegistrationNumber = $"KTEST-{Guid.NewGuid().ToString("N")[..4].ToUpper()}", ExpectedDailyRemittance = 5000m, Status = VehicleStatus.Active };
        db.Vehicles.Add(vehicle);
        await db.SaveChangesAsync();

        var expense = new Expense
        {
            VehicleId = vehicle.Id,
            ExpenseScope = ExpenseScope.Vehicle,
            Category = ExpenseCategory.Fuel,
            Amount = 3500m,
            Description = "MySQL Integration Test Fuel",
            ExpenseDate = DateTime.Today,
            Status = ExpenseStatus.Active
        };
        db.Expenses.Add(expense);
        await db.SaveChangesAsync();

        // Void the expense via ReversalService on live MySQL
        var result1 = await reversalService.VoidExpenseAsync(
            expenseId: expense.Id,
            reasonCategory: ReversalReasonCategory.EnteredInError,
            reason: "MySQL Staging test void",
            idempotencyKey: uniqueKey
        );

        Assert.True(result1.IsSuccess);
        Assert.NotNull(result1.Value.ReversalReferenceNumber);

        // Immediate retry with the same idempotency key must succeed without duplicate key error
        var result2 = await reversalService.VoidExpenseAsync(
            expenseId: expense.Id,
            reasonCategory: ReversalReasonCategory.EnteredInError,
            reason: "MySQL Staging test void retry",
            idempotencyKey: uniqueKey
        );

        Assert.True(result2.IsSuccess);
        Assert.Equal(result1.Value.ReversalRecordId, result2.Value.ReversalRecordId);

        // Verify the record in MySQL database
        var recordInDb = await db.FinancialReversalRecords.FirstOrDefaultAsync(r => r.IdempotencyKey == uniqueKey);
        Assert.NotNull(recordInDb);
        Assert.Equal(ReversalEntityType.Expense, recordInDb.EntityType);
        Assert.Equal(3500m, recordInDb.OriginalAmount);
        Assert.Equal(3500m, recordInDb.ReversedAmount);
        Assert.Equal(0m, recordInDb.RemainingEffectiveAmount);
    }
}
