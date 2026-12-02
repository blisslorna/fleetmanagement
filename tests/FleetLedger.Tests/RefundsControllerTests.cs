#nullable disable
using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Xunit;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Web.Controllers.Api;

namespace FleetLedger.Tests;

public class RefundsControllerTests
{
    private static (FleetLedgerDbContext db, RefundsController controller) CreateTestContext(string dbName)
    {
        var options = new DbContextOptionsBuilder<FleetLedgerDbContext>()
            .UseInMemoryDatabase(databaseName: dbName)
            .Options;

        var db = new FleetLedgerDbContext(options);
        var controller = new RefundsController(db)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext()
            }
        };

        return (db, controller);
    }

    [Fact]
    public async Task GetRefunds_ReturnsPaginatedSupplierRefunds_WhenRecordsExist()
    {
        var (db, controller) = CreateTestContext(nameof(GetRefunds_ReturnsPaginatedSupplierRefunds_WhenRecordsExist));

        var expense = new Expense
        {
            Category = ExpenseCategory.SpareParts,
            Description = "Front shock absorbers",
            Supplier = "AutoSpares Kenya",
            Amount = 15000m,
            ExpenseDate = DateTime.UtcNow.AddDays(-2)
        };
        db.Expenses.Add(expense);
        await db.SaveChangesAsync();

        var refundRecord = new FinancialReversalRecord
        {
            ReversalReferenceNumber = "REV-20261016-REF01",
            EntityType = ReversalEntityType.SupplierRefund,
            EntityId = expense.Id,
            ActionType = ReversalActionType.Correction,
            OriginalAmount = 15000m,
            ReversedAmount = 3500m,
            RemainingEffectiveAmount = 11500m,
            Currency = "KES",
            ReasonCategory = ReversalReasonCategory.Other,
            ReasonDescription = "Returned defective shock absorber bushing",
            ReversalDate = DateTime.UtcNow,
            EffectiveAccountingDate = DateTime.UtcNow.Date,
            InitiatedBy = "FinanceOfficer",
            Status = FinancialReversalStatus.Completed,
            RelatedReversalReference = "CR-10029",
            IdempotencyKey = "key_ref_01"
        };
        db.FinancialReversalRecords.Add(refundRecord);
        await db.SaveChangesAsync();

        var result = await controller.GetRefunds(page: 1, pageSize: 10) as OkObjectResult;
        Assert.NotNull(result);

        var payload = Assert.IsType<PagedRefundsResultDto>(result.Value);
        Assert.Equal(1, payload.TotalCount);
        Assert.Single(payload.Items);

        var firstItem = payload.Items[0];
        Assert.Equal("REV-20261016-REF01", firstItem.ReversalReferenceNumber);
        Assert.Equal(3500m, firstItem.RefundAmount);
        Assert.Equal(11500m, firstItem.RemainingEffectiveAmount);
        Assert.Equal("AutoSpares Kenya", firstItem.SupplierName);
        Assert.Equal("SpareParts", firstItem.ExpenseCategory);
        Assert.Equal("Completed", firstItem.Status);
    }

    [Fact]
    public async Task GetRefunds_ExcludesOtherReversals_SuchAsAllocationsOrVoids()
    {
        var (db, controller) = CreateTestContext(nameof(GetRefunds_ExcludesOtherReversals_SuchAsAllocationsOrVoids));

        // Allocation Reversal
        db.FinancialReversalRecords.Add(new FinancialReversalRecord
        {
            ReversalReferenceNumber = "REV-ALLOC-001",
            EntityType = ReversalEntityType.PaymentAllocation,
            EntityId = 99,
            OriginalAmount = 3000m,
            ReversedAmount = 3000m,
            RemainingEffectiveAmount = 0m,
            ReasonDescription = "Payment misallocated",
            IdempotencyKey = "key_alloc_rev",
            Status = FinancialReversalStatus.Completed
        });

        // Supplier Refund
        db.FinancialReversalRecords.Add(new FinancialReversalRecord
        {
            ReversalReferenceNumber = "REV-REF-001",
            EntityType = ReversalEntityType.SupplierRefund,
            EntityId = 42,
            OriginalAmount = 5000m,
            ReversedAmount = 1000m,
            RemainingEffectiveAmount = 4000m,
            ReasonDescription = "Returned battery core",
            IdempotencyKey = "key_supplier_ref",
            Status = FinancialReversalStatus.Completed
        });
        await db.SaveChangesAsync();

        var result = await controller.GetRefunds(page: 1, pageSize: 10) as OkObjectResult;
        Assert.NotNull(result);

        var payload = Assert.IsType<PagedRefundsResultDto>(result.Value);
        Assert.Equal(1, payload.TotalCount);
        Assert.Single(payload.Items);
        Assert.Equal("REV-REF-001", payload.Items[0].ReversalReferenceNumber);
    }

    [Fact]
    public async Task GetRefunds_FiltersBySearchTerm_Correctly()
    {
        var (db, controller) = CreateTestContext(nameof(GetRefunds_FiltersBySearchTerm_Correctly));

        var exp1 = new Expense { Category = ExpenseCategory.Fuel, Description = "Shell Petrol Station Diesel", Supplier = "Shell", Amount = 6000m };
        var exp2 = new Expense { Category = ExpenseCategory.Maintenance, Description = "Gearbox Oil Service", Supplier = "Total Energies", Amount = 8000m };
        db.Expenses.AddRange(exp1, exp2);
        await db.SaveChangesAsync();

        db.FinancialReversalRecords.AddRange(
            new FinancialReversalRecord
            {
                ReversalReferenceNumber = "REV-REF-SHELL",
                EntityType = ReversalEntityType.SupplierRefund,
                EntityId = exp1.Id,
                OriginalAmount = 6000m,
                ReversedAmount = 500m,
                RemainingEffectiveAmount = 5500m,
                ReasonDescription = "Pump calibration refund",
                IdempotencyKey = "key_shell",
                Status = FinancialReversalStatus.Completed
            },
            new FinancialReversalRecord
            {
                ReversalReferenceNumber = "REV-REF-TOTAL",
                EntityType = ReversalEntityType.SupplierRefund,
                EntityId = exp2.Id,
                OriginalAmount = 8000m,
                ReversedAmount = 1200m,
                RemainingEffectiveAmount = 6800m,
                ReasonDescription = "Overcharge credit note",
                IdempotencyKey = "key_total",
                Status = FinancialReversalStatus.Completed
            }
        );
        await db.SaveChangesAsync();

        var result = await controller.GetRefunds(page: 1, pageSize: 10, searchTerm: "shell") as OkObjectResult;
        Assert.NotNull(result);

        var payload = Assert.IsType<PagedRefundsResultDto>(result.Value);
        Assert.Equal(1, payload.TotalCount);
        Assert.Equal("REV-REF-SHELL", payload.Items[0].ReversalReferenceNumber);
    }

    [Fact]
    public async Task GetSummary_ReturnsAggregatedMetrics_Accurately()
    {
        var (db, controller) = CreateTestContext(nameof(GetSummary_ReturnsAggregatedMetrics_Accurately));

        var exp = new Expense { Category = ExpenseCategory.SpareParts, Description = "Brake pads", Amount = 10000m };
        db.Expenses.Add(exp);
        await db.SaveChangesAsync();

        db.FinancialReversalRecords.AddRange(
            new FinancialReversalRecord
            {
                ReversalReferenceNumber = "REV-S1",
                EntityType = ReversalEntityType.SupplierRefund,
                EntityId = exp.Id,
                OriginalAmount = 10000m,
                ReversedAmount = 2000m,
                RemainingEffectiveAmount = 8000m,
                Status = FinancialReversalStatus.Completed,
                IdempotencyKey = "k_s1",
                ReasonDescription = "Part return"
            },
            new FinancialReversalRecord
            {
                ReversalReferenceNumber = "REV-S2",
                EntityType = ReversalEntityType.SupplierRefund,
                EntityId = exp.Id,
                OriginalAmount = 10000m,
                ReversedAmount = 1500m,
                RemainingEffectiveAmount = 6500m,
                Status = FinancialReversalStatus.Completed,
                IdempotencyKey = "k_s2",
                ReasonDescription = "Additional voucher"
            }
        );
        await db.SaveChangesAsync();

        var result = await controller.GetSummary() as OkObjectResult;
        Assert.NotNull(result);

        var payload = Assert.IsType<RefundSummaryResultDto>(result.Value);
        Assert.Equal(3500m, payload.TotalRefundedAmount);
        Assert.Equal(2, payload.TotalRefundCount);
        Assert.Equal("SpareParts", payload.TopRefundedCategory);
    }
}
