using System;
using System.Text;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Xunit;
using FleetLedger.Application.DTOs;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Infrastructure.Services;

namespace FleetLedger.Tests;

public class AuditTrailTests
{
    private static FleetLedgerDbContext CreateInMemoryDbContext(string dbName)
    {
        var options = new DbContextOptionsBuilder<FleetLedgerDbContext>()
            .UseInMemoryDatabase(databaseName: dbName)
            .Options;
        return new FleetLedgerDbContext(options);
    }

    [Fact]
    public async Task LogAsync_RecordsAuditEntryAccurately()
    {
        // Arrange
        using var context = CreateInMemoryDbContext("AuditRecordTestDb");
        var auditService = new AuditService(context);

        // Act
        await auditService.LogAsync(
            action: "UPDATE_STATUS",
            entity: "Vehicle",
            entityId: "KCA123A",
            oldValue: "Active",
            newValue: "Maintenance",
            description: "Vehicle sent for scheduled engine overhaul",
            performedBy: "FleetBoss");

        // Assert
        var log = await context.AuditLogs.FirstOrDefaultAsync();
        Assert.NotNull(log);
        Assert.Equal("UPDATE_STATUS", log.Action);
        Assert.Equal("Vehicle", log.Entity);
        Assert.Equal("KCA123A", log.EntityId);
        Assert.Equal("Active", log.PreviousValue);
        Assert.Equal("Maintenance", log.NewValue);
        Assert.Equal("Vehicle sent for scheduled engine overhaul", log.Description);
        Assert.Equal("FleetBoss", log.PerformedBy);
        Assert.True(log.Timestamp <= DateTime.UtcNow);
    }

    [Fact]
    public async Task GetAuditLogs_AppliesFilteringAndPagination()
    {
        // Arrange
        using var context = CreateInMemoryDbContext("AuditFilterTestDb");
        var auditService = new AuditService(context);

        // Seed 15 logs across different entities
        for (int i = 1; i <= 10; i++)
        {
            await auditService.LogAsync(
                action: i % 2 == 0 ? "CREATE" : "UPDATE",
                entity: "Payment",
                entityId: $"PAY-{i:D3}",
                oldValue: null,
                newValue: $"Amount={i * 1000}",
                description: $"M-Pesa payment PAY-{i:D3} received",
                performedBy: "System");
        }

        for (int i = 1; i <= 5; i++)
        {
            await auditService.LogAsync(
                action: "UPDATE_SETTING",
                entity: "SystemSettings",
                entityId: $"Setting-{i}",
                oldValue: "OldVal",
                newValue: "NewVal",
                description: "Changed daily target setting",
                performedBy: "FleetBoss");
        }

        // Act 1: Filter by entity "Payment" with page size 4
        var pagedPayments = await auditService.GetAuditLogsAsync(new AuditFilterDto
        {
            EntityType = "Payment",
            PageNumber = 1,
            PageSize = 4
        });

        // Assert 1
        Assert.Equal(10, pagedPayments.TotalCount);
        Assert.Equal(4, pagedPayments.Items.Count);
        Assert.Equal(3, pagedPayments.TotalPages);
        Assert.All(pagedPayments.Items, item => Assert.Equal("Payment", item.Entity));

        // Act 2: Filter by SearchTerm "setting"
        var searchResult = await auditService.GetAuditLogsAsync(new AuditFilterDto
        {
            SearchTerm = "setting",
            PageNumber = 1,
            PageSize = 20
        });

        // Assert 2
        Assert.Equal(5, searchResult.TotalCount);
        Assert.All(searchResult.Items, item => Assert.Equal("SystemSettings", item.Entity));

        // Act 3: Filter by PerformedBy
        var ownerResult = await auditService.GetAuditLogsAsync(new AuditFilterDto
        {
            PerformedBy = "FleetBoss",
            PageNumber = 1,
            PageSize = 20
        });

        Assert.Equal(5, ownerResult.TotalCount);
    }

    [Fact]
    public async Task ExportAuditLogs_GeneratesValidExcelAndCsvPayloads()
    {
        // Arrange
        using var context = CreateInMemoryDbContext("AuditExportTestDb");
        var auditService = new AuditService(context);

        await auditService.LogAsync("CREATE_PAYMENT", "Payment", "REC001", null, "KES 5,000", "Payment processed", "AutoEngine");
        await auditService.LogAsync("UPDATE_VEHICLE", "Vehicle", "KDA555X", "Active", "Inactive", "Decommissioned vehicle", "FleetBoss");

        var filter = new AuditFilterDto();

        // Act 1: Export CSV
        byte[] csvBytes = await auditService.ExportAuditLogsAsync(filter, ReportExportFormat.Csv);
        string csvText = Encoding.UTF8.GetString(csvBytes);

        // Assert 1
        Assert.NotEmpty(csvBytes);
        Assert.Contains("Timestamp,Action,Entity,EntityId,PerformedBy,Description,PreviousValue,NewValue", csvText);
        Assert.Contains("CREATE_PAYMENT,Payment,REC001,AutoEngine", csvText);
        Assert.Contains("UPDATE_VEHICLE,Vehicle,KDA555X,FleetBoss", csvText);

        // Act 2: Export Excel
        byte[] excelBytes = await auditService.ExportAuditLogsAsync(filter, ReportExportFormat.Excel);

        // Assert 2
        Assert.NotEmpty(excelBytes);
        Assert.True(excelBytes.Length > 100); // Valid openxml package starts with PK zip header
        Assert.Equal(0x50, excelBytes[0]);
        Assert.Equal(0x4B, excelBytes[1]);
    }
}
