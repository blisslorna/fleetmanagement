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

    [Fact]
    public async Task ExportCsv_AppliesFilters_InclusiveToDate_AndRedactsSecrets()
    {
        var (db, controller, _) = CreateTestContext("audit_export_filtered", role: "Owner", username: "OwnerUser");
        var targetDay = new DateTime(2026, 12, 4, 14, 30, 0, DateTimeKind.Utc);

        db.AuditLogs.AddRange(
            new AuditLog
            {
                Action = "JournalPosted",
                Entity = "JournalEntry",
                EntityId = "10",
                PerformedBy = "OwnerAlice",
                Timestamp = targetDay,
                Description = "Posted monthly journal",
                PreviousValue = "Token=secret_tok_999"
            },
            new AuditLog
            {
                Action = "ExpenseCreated",
                Entity = "Expense",
                EntityId = "11",
                PerformedBy = "OwnerAlice",
                Timestamp = targetDay,
                Description = "Should be excluded by entity filter"
            },
            new AuditLog
            {
                Action = "JournalPosted",
                Entity = "JournalEntry",
                EntityId = "12",
                PerformedBy = "OtherUser",
                Timestamp = targetDay.AddDays(-5),
                Description = "Should be excluded by date/user filter"
            }
        );
        await db.SaveChangesAsync();

        var result = await controller.ExportCsv(
            entity: "JournalEntry",
            user: "OwnerAlice",
            fromDate: new DateTime(2026, 12, 4),
            toDate: new DateTime(2026, 12, 4));

        var fileResult = Assert.IsType<FileContentResult>(result);
        string csv = System.Text.Encoding.UTF8.GetString(fileResult.FileContents);

        Assert.Contains("Posted monthly journal", csv);
        Assert.Contains("[REDACTED SECURITY SENSITIVE DATA]", csv);
        Assert.DoesNotContain("secret_tok_999", csv);
        Assert.DoesNotContain("Should be excluded by entity filter", csv);
        Assert.DoesNotContain("Should be excluded by date/user filter", csv);
    }

    [Fact]
    public async Task SettingsAndBackupControllers_EnforceAuthorizationAndRoleBoundaries()
    {
        var settingsAuth = typeof(SettingsController).GetCustomAttributes(typeof(Microsoft.AspNetCore.Authorization.AuthorizeAttribute), inherit: true);
        Assert.NotEmpty(settingsAuth);

        var saveMethod = typeof(SettingsController).GetMethod(nameof(SettingsController.SaveSettings));
        var savePerm = Assert.Single(saveMethod!.GetCustomAttributes(typeof(FleetLedger.Web.Security.RequirePermissionAttribute), inherit: true)
            .Cast<FleetLedger.Web.Security.RequirePermissionAttribute>());
        Assert.Contains("admin.settings", savePerm.PermissionKeys);

        var backupAuth = Assert.Single(typeof(BackupController).GetCustomAttributes(typeof(Microsoft.AspNetCore.Authorization.AuthorizeAttribute), inherit: true)
            .Cast<Microsoft.AspNetCore.Authorization.AuthorizeAttribute>());
        Assert.Equal("Owner", backupAuth.Roles);

        foreach (var role in new[] { "Viewer", "Admin" })
        {
            var backupController = new BackupController(null!, null!)
            {
                ControllerContext = new ControllerContext
                {
                    HttpContext = new DefaultHttpContext
                    {
                        User = new ClaimsPrincipal(new ClaimsIdentity(
                        [
                            new Claim(ClaimTypes.Name, role + "User"),
                            new Claim(ClaimTypes.Role, role)
                        ], "TestAuth"))
                    }
                }
            };

            var deniedHist = Assert.IsType<ObjectResult>(await backupController.GetHistory());
            Assert.Equal(403, deniedHist.StatusCode);

            var deniedCreate = Assert.IsType<ObjectResult>(await backupController.CreateBackup(new CreateBackupRequest()));
            Assert.Equal(403, deniedCreate.StatusCode);

            var deniedRestore = Assert.IsType<ObjectResult>(await backupController.RestoreBackup(new RestoreBackupRequestDto { BackupFilePath = "C:\\fake.flb", ConfirmationPhrase = "RESTORE" }));
            Assert.Equal(403, deniedRestore.StatusCode);

            var deniedDownload = Assert.IsType<ObjectResult>(await backupController.DownloadBackup("C:\\fake.flb"));
            Assert.Equal(403, deniedDownload.StatusCode);
        }

        var ownerBackupController = new BackupController(null!, null!)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                    [
                        new Claim(ClaimTypes.Name, "OwnerMain"),
                        new Claim(ClaimTypes.Role, "Owner")
                    ], "TestAuth"))
                }
            }
        };

        var missingConfirmRes = Assert.IsType<BadRequestObjectResult>(
            await ownerBackupController.RestoreBackup(new RestoreBackupRequestDto { FileName = "test.flb", ConfirmationPhrase = "WRONG" }));
        Assert.Equal(400, missingConfirmRes.StatusCode);
    }

    private sealed class StubPasswordHasher : FleetLedger.Application.Common.IPasswordHasher
    {
        public string HashPassword(string password, out string salt) { salt = "salt"; return "hash:" + password; }
        public bool VerifyPassword(string password, string hash, string salt) => hash == "hash:" + password;
    }

    private sealed class StubEmailService : FleetLedger.Application.Interfaces.IEmailService
    {
        public int InviteCount { get; private set; }
        public int ResetCustomCount { get; private set; }
        public string LastTempPassword { get; private set; }
        public Task SendAsync(string toAddress, string toName, string subject, string htmlBody) { ResetCustomCount++; return Task.CompletedTask; }
        public Task SendDocumentExpiryAlertAsync(string toAddress, string toName, string vehicleReg, string documentType, int daysRemaining) => Task.CompletedTask;
        public Task SendOutstandingRemittanceAlertAsync(string toAddress, string toName, string vehicleReg, decimal outstanding, DateTime date) => Task.CompletedTask;
        public Task SendUserInviteAsync(string toAddress, string fullName, string temporaryPassword) { InviteCount++; LastTempPassword = temporaryPassword; return Task.CompletedTask; }
        public Task SendPasswordResetAsync(string toAddress, string fullName, string resetCode) => Task.CompletedTask;
    }

    [Fact]
    public async Task UsersController_EnforcesPasswordPolicy_DispatchesEmailAndNeverExposesRawPasswords()
    {
        var (db, _, auditService) = CreateTestContext("users_email_dispatch");
        var ownerIdentity = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.Name, "OwnerMain"),
            new Claim(ClaimTypes.Role, "Owner")
        ], "TestAuth"));

        var emailStubOff = new StubEmailService();
        var smtpOff = Microsoft.Extensions.Options.Options.Create(new FleetLedger.Application.Common.SmtpSettings { Enabled = false });
        var usersCtrlOff = new UsersController(db, new StubPasswordHasher(), auditService, emailStubOff, smtpOff)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = ownerIdentity } }
        };

        // Mismatched confirm password -> 400
        Assert.IsType<BadRequestObjectResult>(await usersCtrlOff.CreateUser(
            new CreateUserDto("bad.match", "Bad Match", "bad@fleet.test", "0712000000", "OperationsOfficer", "StrongP@ss1!", "Mismatch1!")));

        // Weak password -> 400
        Assert.IsType<BadRequestObjectResult>(await usersCtrlOff.CreateUser(
            new CreateUserDto("bad.weak", "Bad Weak", "weak@fleet.test", "0712000000", "OperationsOfficer", "weak", "weak")));

        // 1. SMTP disabled -> succeeds with explicit password, never echoes raw password in JSON or audit logs
        var createOffRes = Assert.IsType<OkObjectResult>(await usersCtrlOff.CreateUser(
            new CreateUserDto("alice.ops", "Alice Ops", "alice@fleet.test", "0712000001", "OperationsOfficer", "StrongP@ss1!", "StrongP@ss1!")));
        string jsonOff = System.Text.Json.JsonSerializer.Serialize(createOffRes.Value);
        Assert.Contains("\"emailSent\":false", jsonOff);
        Assert.DoesNotContain("StrongP@ss1!", jsonOff);
        Assert.DoesNotContain("temporaryPassword", jsonOff);
        Assert.Equal(0, emailStubOff.InviteCount);

        // 2. SMTP enabled -> sends invite email and never exposes password
        var emailStubOn = new StubEmailService();
        var smtpOn = Microsoft.Extensions.Options.Options.Create(new FleetLedger.Application.Common.SmtpSettings { Enabled = true, Host = "smtp.fleet.test" });
        var usersCtrlOn = new UsersController(db, new StubPasswordHasher(), auditService, emailStubOn, smtpOn)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = ownerIdentity } }
        };

        var createOnRes = Assert.IsType<OkObjectResult>(await usersCtrlOn.CreateUser(
            new CreateUserDto("bob.fin", "Bob Fin", "bob@fleet.test", "0712000002", "FinanceOfficer", "BobF1n@2026!", "BobF1n@2026!")));
        string jsonOn = System.Text.Json.JsonSerializer.Serialize(createOnRes.Value);
        Assert.Contains("\"emailSent\":true", jsonOn);
        Assert.DoesNotContain("BobF1n@2026!", jsonOn);
        Assert.Equal(1, emailStubOn.InviteCount);
        Assert.Equal("BobF1n@2026!", emailStubOn.LastTempPassword);

        // 3. Password reset requires matching confirmed password, sends email when SMTP enabled, and never exposes/logs password
        var bob = await db.Owners.FirstAsync(o => o.Username == "bob.fin");
        Assert.IsType<BadRequestObjectResult>(await usersCtrlOn.ResetUserPassword(bob.Id, new ResetUserPasswordDto("NewStr0ng!Pass", "WrongConfirm!")));

        var resetOnRes = Assert.IsType<OkObjectResult>(await usersCtrlOn.ResetUserPassword(bob.Id, new ResetUserPasswordDto("NewStr0ng!Pass", "NewStr0ng!Pass")));
        string jsonReset = System.Text.Json.JsonSerializer.Serialize(resetOnRes.Value);
        Assert.Contains("\"emailSent\":true", jsonReset);
        Assert.DoesNotContain("NewStr0ng!Pass", jsonReset);
        Assert.Equal(1, emailStubOn.ResetCustomCount);

        var updatedBob = await db.Owners.AsNoTracking().FirstAsync(o => o.Id == bob.Id);
        Assert.Equal("hash:NewStr0ng!Pass", updatedBob.PasswordHash);

        var allLogs = await db.AuditLogs.AsNoTracking().ToListAsync();
        Assert.DoesNotContain(allLogs, l => (l.Description ?? "").Contains("NewStr0ng!Pass") || (l.Description ?? "").Contains("StrongP@ss1!"));
    }

    [Fact]
    public async Task AuditController_FiltersByCategoryAndSeverity_AndPopulatesActorRoleAndSource()
    {
        var (db, controller, _) = CreateTestContext("audit_category_severity");
        db.Owners.Add(new Owner
        {
            Username = "OwnerMain",
            FullName = "Owner Main",
            Role = "Owner",
            PasswordHash = "h",
            PasswordSalt = "s"
        });
        db.AuditLogs.AddRange(
            new AuditLog
            {
                Action = "BackupRestored",
                Entity = "SystemBackup",
                EntityId = "b1.flb",
                PerformedBy = "OwnerMain",
                Timestamp = DateTime.UtcNow.AddMinutes(-2),
                Description = "Restored backup b1.flb after safety snapshot"
            },
            new AuditLog
            {
                Action = "VehicleCreated",
                Entity = "Vehicle",
                EntityId = "10",
                PerformedBy = "OwnerMain",
                Timestamp = DateTime.UtcNow.AddMinutes(-1),
                Description = "Registered KDA 123B"
            }
        );
        await db.SaveChangesAsync();

        var filteredRes = Assert.IsType<OkObjectResult>(await controller.GetLogs(category: "System & Backups", severity: "Critical"));
        var payload = Assert.IsType<PagedAuditResultDto>(filteredRes.Value);
        Assert.Equal(1, payload.TotalCount);
        var item = Assert.Single(payload.Items);
        Assert.Equal("BackupRestored", item.Action);
        Assert.Equal("System & Backups", item.Category);
        Assert.Equal("Critical", item.Severity);
        Assert.Equal("Owner", item.ActorRole);
        Assert.False(string.IsNullOrWhiteSpace(item.Source));

        var csvResult = Assert.IsType<FileContentResult>(await controller.ExportCsv(category: "System & Backups", severity: "Critical"));
        string csvText = System.Text.Encoding.UTF8.GetString(csvResult.FileContents);
        Assert.Contains("Category", csvText);
        Assert.Contains("Severity", csvText);
        Assert.Contains("BackupRestored", csvText);
        Assert.DoesNotContain("VehicleCreated", csvText);
    }

    [Fact]
    public async Task UsersController_EnforcesGranularViewVsManagePermissions()
    {
        var (db, _, auditService) = CreateTestContext("users_granular_perms");
        db.Owners.Add(new Owner
        {
            Username = "auditor.jane",
            FullName = "Auditor Jane",
            Role = "Auditor",
            PasswordHash = "h",
            PasswordSalt = "s"
        });
        await db.SaveChangesAsync();

        var auditorIdentity = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.Name, "auditor.jane"),
            new Claim(ClaimTypes.Role, "Auditor")
        ], "TestAuth"));

        var usersCtrl = new UsersController(
            db,
            new StubPasswordHasher(),
            auditService,
            new StubEmailService(),
            Microsoft.Extensions.Options.Options.Create(new FleetLedger.Application.Common.SmtpSettings()))
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = auditorIdentity } }
        };

        // Auditor has admin.users_view -> 200 on GetUsers
        Assert.IsType<OkObjectResult>(await usersCtrl.GetUsers());

        // Auditor lacks admin.users -> 403 on CreateUser
        var createDenied = Assert.IsType<ObjectResult>(await usersCtrl.CreateUser(
            new CreateUserDto("new.user", "New User", "new@fleet.test", "0712000003", "Viewer", "StrongP@ss1!", "StrongP@ss1!")));
        Assert.Equal(403, createDenied.StatusCode);
    }

    [Fact]
    public async Task RequirePermissionAttribute_EnforcesFinanceOfficerAndCustomMatrixOverrides()
    {
        FleetLedger.Application.Common.RolePermissions.ResetToDefaults();
        try
        {
            static Microsoft.AspNetCore.Mvc.Filters.AuthorizationFilterContext BuildFilterContext(string role)
            {
                var http = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                    [
                        new Claim(ClaimTypes.Name, role + "User"),
                        new Claim(ClaimTypes.Role, role)
                    ], "TestAuth"))
                };
                var actionCtx = new ActionContext(
                    http,
                    new Microsoft.AspNetCore.Routing.RouteData(),
                    new Microsoft.AspNetCore.Mvc.Abstractions.ActionDescriptor
                    {
                        EndpointMetadata = []
                    });
                return new Microsoft.AspNetCore.Mvc.Filters.AuthorizationFilterContext(actionCtx, []);
            }

            // 1. FinanceOfficer (Accountant) passes accounting.manage & financial.expense
            var acctCtx = BuildFilterContext("FinanceOfficer");
            await new FleetLedger.Web.Security.RequirePermissionAttribute("accounting.manage").OnAuthorizationAsync(acctCtx);
            Assert.Null(acctCtx.Result);

            var expCtx = BuildFilterContext("FinanceOfficer");
            await new FleetLedger.Web.Security.RequirePermissionAttribute("financial.expense").OnAuthorizationAsync(expCtx);
            Assert.Null(expCtx.Result);

            // 2. FinanceOfficer is blocked (403) on admin.users & admin.backups
            var usersCtx = BuildFilterContext("FinanceOfficer");
            await new FleetLedger.Web.Security.RequirePermissionAttribute("admin.users").OnAuthorizationAsync(usersCtx);
            var deniedUsers = Assert.IsType<ObjectResult>(usersCtx.Result);
            Assert.Equal(403, deniedUsers.StatusCode);

            var backupsCtx = BuildFilterContext("FinanceOfficer");
            await new FleetLedger.Web.Security.RequirePermissionAttribute("admin.backups").OnAuthorizationAsync(backupsCtx);
            var deniedBackups = Assert.IsType<ObjectResult>(backupsCtx.Result);
            Assert.Equal(403, deniedBackups.StatusCode);

            // 3. Custom matrix override dynamically revokes accounting.manage from FinanceOfficer, but cannot delegate admin.backups
            var overrides = FleetLedger.Application.Common.RolePermissions.GetGrantsDictionary();
            overrides["accounting.manage"]["FinanceOfficer"] = false;
            overrides["admin.backups"]["FinanceOfficer"] = true;
            FleetLedger.Application.Common.RolePermissions.ApplyCustomMatrix(overrides);

            var revokedCtx = BuildFilterContext("FinanceOfficer");
            await new FleetLedger.Web.Security.RequirePermissionAttribute("accounting.manage").OnAuthorizationAsync(revokedCtx);
            var revokedRes = Assert.IsType<ObjectResult>(revokedCtx.Result);
            Assert.Equal(403, revokedRes.StatusCode);

            var stillLockedBackupsCtx = BuildFilterContext("FinanceOfficer");
            await new FleetLedger.Web.Security.RequirePermissionAttribute("admin.backups").OnAuthorizationAsync(stillLockedBackupsCtx);
            var stillLockedRes = Assert.IsType<ObjectResult>(stillLockedBackupsCtx.Result);
            Assert.Equal(403, stillLockedRes.StatusCode);
        }
        finally
        {
            FleetLedger.Application.Common.RolePermissions.ResetToDefaults();
        }
    }

    [Theory]
    [InlineData("Owner", new[] { "dashboard.view", "drivers.manage", "fleet.manage", "accounting.manage", "financial.approve_high_risk", "admin.roles", "admin.backups" }, new string[0])]
    [InlineData("FleetManager", new[] { "dashboard.view", "drivers.manage", "fleet.manage", "fleet.shifts", "financial.maintenance", "financial.expense", "financial.view" }, new[] { "financial.remittance", "financial.reconcile", "accounting.manage", "admin.users", "admin.backups" })]
    [InlineData("OperationsOfficer", new[] { "dashboard.view", "drivers.manage", "fleet.shifts", "financial.remittance", "financial.view" }, new[] { "fleet.manage", "financial.expense", "financial.maintenance", "financial.reconcile", "accounting.manage", "admin.audit", "admin.backups" })]
    [InlineData("Auditor", new[] { "dashboard.view", "drivers.view", "fleet.view", "financial.view", "accounting.view", "admin.users_view", "admin.roles_view", "admin.audit", "admin.audit_export", "admin.settings_view" }, new[] { "drivers.manage", "fleet.manage", "fleet.shifts", "financial.remittance", "financial.reconcile", "financial.expense", "financial.maintenance", "accounting.manage", "admin.users", "admin.roles", "admin.settings", "admin.backups" })]
    [InlineData("Admin", new[] { "dashboard.view", "drivers.manage", "fleet.manage", "accounting.manage", "admin.users", "admin.settings" }, new[] { "financial.void_expense", "financial.approve_high_risk", "admin.roles", "admin.backups" })]
    [InlineData("Viewer", new[] { "dashboard.view", "drivers.view", "fleet.view", "financial.view", "financial.maintenance_view", "financial.expense_view" }, new[] { "drivers.manage", "fleet.manage", "fleet.shifts", "financial.remittance", "accounting.view", "admin.audit", "admin.backups" })]
    public async Task RequirePermissionAttribute_EnforcesAllRolesBoundaries(string role, string[] allowedKeys, string[] deniedKeys)
    {
        FleetLedger.Application.Common.RolePermissions.ResetToDefaults();
        try
        {
            static Microsoft.AspNetCore.Mvc.Filters.AuthorizationFilterContext BuildFilterContext(string r)
            {
                var http = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                    [
                        new Claim(ClaimTypes.Name, r + "User"),
                        new Claim(ClaimTypes.Role, r)
                    ], "TestAuth"))
                };
                var actionCtx = new ActionContext(
                    http,
                    new Microsoft.AspNetCore.Routing.RouteData(),
                    new Microsoft.AspNetCore.Mvc.Abstractions.ActionDescriptor { EndpointMetadata = [] });
                return new Microsoft.AspNetCore.Mvc.Filters.AuthorizationFilterContext(actionCtx, []);
            }

            foreach (var key in allowedKeys)
            {
                var ctx = BuildFilterContext(role);
                await new FleetLedger.Web.Security.RequirePermissionAttribute(key).OnAuthorizationAsync(ctx);
                Assert.Null(ctx.Result);
            }

            foreach (var key in deniedKeys)
            {
                var ctx = BuildFilterContext(role);
                await new FleetLedger.Web.Security.RequirePermissionAttribute(key).OnAuthorizationAsync(ctx);
                var denied = Assert.IsType<ObjectResult>(ctx.Result);
                Assert.Equal(403, denied.StatusCode);
            }
        }
        finally
        {
            FleetLedger.Application.Common.RolePermissions.ResetToDefaults();
        }
    }

    [Fact]
    public async Task UsersController_SupportsViewEditAndDelete_WithSelfDeleteAndDuplicateGuards()
    {
        var (db, _, auditService) = CreateTestContext("users_view_edit_delete");
        var owner = new Owner
        {
            Username = "OwnerMain",
            FullName = "Main Owner",
            Email = "owner@fleet.test",
            Role = "Owner",
            PasswordHash = "h",
            PasswordSalt = "s"
        };
        var staff = new Owner
        {
            Username = "jane.ops",
            FullName = "Jane Ops",
            Email = "jane@fleet.test",
            PhoneNumber = "0712111222",
            Role = "OperationsOfficer",
            PasswordHash = "h",
            PasswordSalt = "s"
        };
        db.Owners.AddRange(owner, staff);
        await db.SaveChangesAsync();

        var ownerIdentity = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.Name, "OwnerMain"),
            new Claim(ClaimTypes.Role, "Owner")
        ], "TestAuth"));

        var ctrl = new UsersController(
            db,
            new StubPasswordHasher(),
            auditService,
            new StubEmailService(),
            Microsoft.Extensions.Options.Options.Create(new FleetLedger.Application.Common.SmtpSettings()))
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = ownerIdentity } }
        };

        // 1. View user details + permissions map
        var viewRes = Assert.IsType<OkObjectResult>(await ctrl.GetUserById(staff.Id));
        string viewJson = System.Text.Json.JsonSerializer.Serialize(viewRes.Value);
        Assert.Contains("jane.ops", viewJson);
        Assert.Contains("financial.remittance", viewJson);

        // 2. Duplicate username rejected on edit
        Assert.IsType<BadRequestObjectResult>(await ctrl.UpdateUser(
            staff.Id,
            new UpdateUserDto("OwnerMain", "Jane Updated", "jane2@fleet.test", "0712999888", "FinanceOfficer")));

        // 3. Valid edit updates username, full name, contact & role
        var editRes = Assert.IsType<OkObjectResult>(await ctrl.UpdateUser(
            staff.Id,
            new UpdateUserDto("jane.fin", "Jane Finance", "jane.fin@fleet.test", "0712999888", "FinanceOfficer")));
        string editJson = System.Text.Json.JsonSerializer.Serialize(editRes.Value);
        Assert.Contains("\"success\":true", editJson);
        var updated = await db.Owners.AsNoTracking().FirstAsync(o => o.Id == staff.Id);
        Assert.Equal("jane.fin", updated.Username);
        Assert.Equal("Jane Finance", updated.FullName);
        Assert.Equal("0712999888", updated.PhoneNumber);
        Assert.Equal("FinanceOfficer", updated.Role);

        // 4. Cannot self-delete active signed-in user
        Assert.IsType<BadRequestObjectResult>(await ctrl.DeleteUser(owner.Id));

        // 5. Can delete target staff user
        var delRes = Assert.IsType<OkObjectResult>(await ctrl.DeleteUser(staff.Id));
        string delJson = System.Text.Json.JsonSerializer.Serialize(delRes.Value);
        Assert.Contains("\"success\":true", delJson);
        Assert.Null(await db.Owners.FirstOrDefaultAsync(o => o.Id == staff.Id));
    }

    [Fact]
    public async Task AuditController_SummaryChips_PresetGroups_SubjectTags_AndSummaryRedactionWorkEndToEnd()
    {
        var (db, controller, _) = CreateTestContext("audit_chips_presets_tags");
        db.AuditLogs.AddRange(
            new AuditLog
            {
                Action = "AuthorizationDenied",
                Entity = "Backup",
                EntityId = "b2.flb",
                PerformedBy = "ViewerBob",
                Timestamp = DateTime.UtcNow.AddMinutes(-4),
                Description = "Denied access to backup archive Password=secret_pw"
            },
            new AuditLog
            {
                Action = "BusinessLoanDisbursed",
                Entity = "BusinessLoan",
                EntityId = "BLN-2026-01",
                PerformedBy = "FinanceOfficer",
                Timestamp = DateTime.UtcNow.AddMinutes(-3),
                Description = "Disbursed KES 250,000 into 1020 Bank (credit 2210 Business Loans)"
            },
            new AuditLog
            {
                Action = "PublicHolidayCreated",
                Entity = "PublicHoliday",
                EntityId = "7",
                PerformedBy = "FleetManager",
                Timestamp = DateTime.UtcNow.AddMinutes(-2),
                Description = "Added Jamhuri Day exemption for DailyRemittance"
            },
            new AuditLog
            {
                Action = "VehicleUpdated",
                Entity = "Vehicle",
                EntityId = "19",
                PerformedBy = "FleetManager",
                Timestamp = DateTime.UtcNow.AddMinutes(-1),
                Description = "Updated vehicle KDA-999Z status"
            }
        );
        await db.SaveChangesAsync();

        var summaryRes = Assert.IsType<OkObjectResult>(await controller.GetAuditSummary());
        var summary = Assert.IsType<AuditSummaryResultDto>(summaryRes.Value);
        Assert.Equal(4, summary.TotalEvents);
        Assert.Equal(1, summary.CriticalAndWarnings);
        Assert.Equal(1, summary.FinancialAndLoans);
        Assert.Equal(2, summary.ShiftsHolidaysAndFleet);

        // Filter by financial_loans presetGroup -> BusinessLoan with SubjectTag = Account
        var finRes = Assert.IsType<OkObjectResult>(await controller.GetLogs(presetGroup: "financial_loans"));
        var finPayload = Assert.IsType<PagedAuditResultDto>(finRes.Value);
        var finItem = Assert.Single(finPayload.Items);
        Assert.Equal("Account", finItem.SubjectTag);
        Assert.Contains("BLN-2026-01", finItem.CorrelationId);
        Assert.Contains("2210 Business Loans", finItem.Summary);

        // Filter by shifts_holidays_fleet presetGroup -> PublicHoliday (Period) & Vehicle (Vehicle)
        var opsRes = Assert.IsType<OkObjectResult>(await controller.GetLogs(presetGroup: "shifts_holidays_fleet"));
        var opsPayload = Assert.IsType<PagedAuditResultDto>(opsRes.Value);
        Assert.Equal(2, opsPayload.TotalCount);
        Assert.Contains(opsPayload.Items, i => i.SubjectTag == "Period");
        Assert.Contains(opsPayload.Items, i => i.SubjectTag == "Vehicle");

        // Export CSV with critical_warnings presetGroup redacts secrets in Summary & Description
        var csvRes = Assert.IsType<FileContentResult>(await controller.ExportCsv(presetGroup: "critical_warnings"));
        string csv = System.Text.Encoding.UTF8.GetString(csvRes.FileContents);
        Assert.Contains("SubjectTag", csv);
        Assert.Contains("Summary", csv);
        Assert.Contains("AuthorizationDenied", csv);
        Assert.DoesNotContain("secret_pw", csv);
        Assert.DoesNotContain("BusinessLoanDisbursed", csv);
    }
}
