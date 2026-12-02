#nullable disable
using System;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Xunit;
using FleetLedger.Application.DTOs;
using FleetLedger.Domain.Entities;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Infrastructure.Services;
using FleetLedger.Web.Controllers.Api;

namespace FleetLedger.Tests;

public class AuditControllerTests
{
    private static (FleetLedgerDbContext db, AuditController controller, AuditService auditService) CreateTestContext(string dbName, string role = "Owner", string username = "FleetOwner")
    {
        var options = new DbContextOptionsBuilder<FleetLedgerDbContext>()
            .UseInMemoryDatabase(databaseName: dbName)
            .Options;

        var db = new FleetLedgerDbContext(options);
        var auditService = new AuditService(db);

        var httpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(ClaimTypes.Name, username),
                new Claim(ClaimTypes.Role, role)
            ], "TestAuth"))
        };

        var controller = new AuditController(auditService)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = httpContext
            }
        };

        return (db, controller, auditService);
    }

    [Fact]
    public async Task GetLogs_FiltersByOutcome_Denied_ReturnsDeniedOnly()
    {
        var (db, controller, _) = CreateTestContext("audit_filter_outcome");

        db.AuditLogs.AddRange(
            new AuditLog
            {
                Action = "VehicleCreated",
                Entity = "Vehicle",
                EntityId = "1",
                PerformedBy = "FleetManager",
                Timestamp = DateTime.UtcNow.AddMinutes(-10),
                Description = "Registered vehicle KDD-123A"
            },
            new AuditLog
            {
                Action = "AuthorizationDenied",
                Entity = "FinancialReversal",
                EntityId = "99",
                PerformedBy = "JohnViewer",
                Timestamp = DateTime.UtcNow.AddMinutes(-5),
                Description = "User 'JohnViewer' denied permission to execute reversal"
            }
        );
        await db.SaveChangesAsync();

        var result = await controller.GetLogs(outcome: "Denied") as OkObjectResult;
        Assert.NotNull(result);

        var payload = Assert.IsType<PagedAuditResultDto>(result.Value);
        Assert.Equal(1, payload.TotalCount);
        var items = payload.Items.ToList();
        Assert.Single(items);
        Assert.Equal("AuthorizationDenied", items[0].Action);
        Assert.Equal("Denied", items[0].Outcome);
    }

    [Fact]
    public async Task GetRecordAuditHistory_ReturnsRedactedEventsForTargetEntity()
    {
        var (db, controller, _) = CreateTestContext("audit_record_history");

        db.AuditLogs.AddRange(
            new AuditLog
            {
                Action = "DriverStatusUpdated",
                Entity = "Driver",
                EntityId = "42",
                PerformedBy = "Owner",
                PreviousValue = "Status: Active, PasswordSalt: secret_salt_123",
                NewValue = "Status: Suspended",
                Timestamp = DateTime.UtcNow,
                Description = "Driver suspended for compliance violation"
            },
            new AuditLog
            {
                Action = "DriverStatusUpdated",
                Entity = "Driver",
                EntityId = "99",
                PerformedBy = "Owner",
                PreviousValue = "Status: Inactive",
                NewValue = "Status: Active",
                Timestamp = DateTime.UtcNow,
                Description = "Different driver"
            }
        );
        await db.SaveChangesAsync();

        var result = await controller.GetRecordAuditHistory(entity: "Driver", entityId: "42") as OkObjectResult;
        Assert.NotNull(result);

        var list = Assert.IsAssignableFrom<System.Collections.Generic.List<AuditLogEntryDto>>(result.Value);
        Assert.Single(list);
        Assert.Equal("42", list[0].EntityId);

        // Security Sensitive Data is redacted before API response
        Assert.DoesNotContain("secret_salt_123", list[0].PreviousValue);
        Assert.Contains("[REDACTED SECURITY SENSITIVE DATA]", list[0].PreviousValue);
    }

    [Fact]
    public async Task ExportCsv_BlocksUnauthorizedRole_AndEmitsDenialLog()
    {
        var (db, controller, _) = CreateTestContext("audit_export_denied", role: "Viewer", username: "JohnViewer");

        var result = await controller.ExportCsv();
        var status = Assert.IsType<ObjectResult>(result);
        Assert.Equal(403, status.StatusCode);

        // Verify denial event was recorded in audit log
        var denial = await db.AuditLogs.FirstOrDefaultAsync(a => a.Action == "AuthorizationDenied" && a.PerformedBy == "JohnViewer");
        Assert.NotNull(denial);
        Assert.Contains("denied permission to export the audit trail", denial.Description);
    }

    [Fact]
    public async Task ExportCsv_AllowsAuthorizedRole_ReturnsCsvFile()
    {
        var (db, controller, _) = CreateTestContext("audit_export_allowed", role: "Auditor", username: "AuditorAlice");

        db.AuditLogs.Add(new AuditLog
        {
            Action = "ExpenseCreated",
            Entity = "Expense",
            EntityId = "101",
            PerformedBy = "FinanceOfficer",
            Timestamp = DateTime.UtcNow,
            Description = "Fuel expense KES 4,500"
        });
        await db.SaveChangesAsync();

        var result = await controller.ExportCsv();
        var fileResult = Assert.IsType<FileContentResult>(result);
        Assert.Equal("text/csv", fileResult.ContentType);
        Assert.Contains("audit-trail-", fileResult.FileDownloadName);

        // Verify export audit event was logged
        var exportEvent = await db.AuditLogs.FirstOrDefaultAsync(a => a.Action == "AuditExported");
        Assert.NotNull(exportEvent);
    }

    [Fact]
    public async Task GetAuditSummary_CalculatesGroundedMetrics_Accurately()
    {
        var (db, controller, _) = CreateTestContext("audit_summary_metrics");

        db.AuditLogs.AddRange(
            new AuditLog { Action = "VehicleUpdated", Entity = "Vehicle", EntityId = "1", PerformedBy = "FleetManager", Timestamp = DateTime.UtcNow },
            new AuditLog { Action = "ExpenseCreated", Entity = "Expense", EntityId = "2", PerformedBy = "FinanceOfficer", Timestamp = DateTime.UtcNow },
            new AuditLog { Action = "AuthorizationDenied", Entity = "User", EntityId = "3", PerformedBy = "Viewer", Timestamp = DateTime.UtcNow },
            new AuditLog { Action = "ReversalExecutionFailed", Entity = "Payment", EntityId = "4", PerformedBy = "FinanceOfficer", Timestamp = DateTime.UtcNow }
        );
        await db.SaveChangesAsync();

        var result = await controller.GetAuditSummary() as OkObjectResult;
        Assert.NotNull(result);

        var payload = Assert.IsType<AuditSummaryResultDto>(result.Value);
        Assert.Equal(4, payload.TotalEvents);
        Assert.Equal(2, payload.SuccessfulMutations);
        Assert.Equal(1, payload.AuthorizationDenials);
        Assert.Equal(1, payload.FailedOperations);
    }
}
