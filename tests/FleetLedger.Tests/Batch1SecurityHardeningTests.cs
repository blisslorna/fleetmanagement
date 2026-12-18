using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Xunit;
using FleetLedger.Application.Common;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Common;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Infrastructure.Security;
using FleetLedger.Infrastructure.Services;
using FleetLedger.Web;
using FleetLedger.Web.Controllers.Api;

namespace FleetLedger.Tests;

public class Batch1SecurityHardeningTests
{
    private static FleetLedgerDbContext CreateDb(string name)
    {
        var opts = new DbContextOptionsBuilder<FleetLedgerDbContext>()
            .UseInMemoryDatabase(name)
            .Options;
        return new FleetLedgerDbContext(opts);
    }

    [Fact]
    public async Task StartupOwnerSeeder_NonDevelopment_DoesNotResetExistingOwnerPassword()
    {
        await using var db = CreateDb(nameof(StartupOwnerSeeder_NonDevelopment_DoesNotResetExistingOwnerPassword));
        var hasher = new Pbkdf2PasswordHasher();
        string originalHash = hasher.HashPassword("MyCustomProdPass!99", out string originalSalt);

        db.Owners.Add(new Owner
        {
            Username = "owner",
            FullName = "Real Owner",
            Email = "real@fleetledger.app",
            PasswordHash = originalHash,
            PasswordSalt = originalSalt,
            Role = RolePermissions.Owner,
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();

        await StartupOwnerSeeder.EnsureDevelopmentOwnerAsync(db, hasher, isDevelopment: false);

        var reloaded = await db.Owners.SingleAsync(o => o.Username == "owner");
        Assert.Equal(originalHash, reloaded.PasswordHash);
        Assert.Equal(originalSalt, reloaded.PasswordSalt);
        Assert.True(hasher.VerifyPassword("MyCustomProdPass!99", reloaded.PasswordHash, reloaded.PasswordSalt));
        Assert.False(hasher.VerifyPassword("Owner@123", reloaded.PasswordHash, reloaded.PasswordSalt));
    }

    [Fact]
    public async Task StartupOwnerSeeder_Development_DoesNotOverwriteExistingOwner()
    {
        await using var db = CreateDb(nameof(StartupOwnerSeeder_Development_DoesNotOverwriteExistingOwner));
        var hasher = new Pbkdf2PasswordHasher();
        string customHash = hasher.HashPassword("CustomDevPass!77", out string customSalt);

        db.Owners.Add(new Owner
        {
            Username = "owner",
            FullName = "Dev Owner",
            Email = "dev@fleetledger.app",
            PasswordHash = customHash,
            PasswordSalt = customSalt,
            Role = RolePermissions.Owner,
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();

        await StartupOwnerSeeder.EnsureDevelopmentOwnerAsync(db, hasher, isDevelopment: true);

        var reloaded = await db.Owners.SingleAsync(o => o.Username == "owner");
        Assert.Equal(customHash, reloaded.PasswordHash);
    }

    [Fact]
    public async Task UsersController_AdminCannotResetOrEditOwnerAccount()
    {
        await using var db = CreateDb(nameof(UsersController_AdminCannotResetOrEditOwnerAccount));
        var hasher = new Pbkdf2PasswordHasher();
        var auditService = new AuditService(db);

        string ownerHash = hasher.HashPassword("OwnerStrong#1", out string ownerSalt);
        var owner = new Owner
        {
            Username = "owner",
            FullName = "Fleet Owner",
            Email = "owner@fleetledger.app",
            PasswordHash = ownerHash,
            PasswordSalt = ownerSalt,
            Role = RolePermissions.Owner
        };
        db.Owners.Add(owner);
        await db.SaveChangesAsync();

        var controller = new UsersController(db, hasher, auditService);
        var adminClaims = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.Name, "staff_admin"),
            new Claim(ClaimTypes.Role, RolePermissions.Admin)
        ], "TestAuth"));
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = adminClaims }
        };

        var resetRes = await controller.ResetUserPassword(owner.Id, new ResetUserPasswordDto("NewStrong#99", "NewStrong#99"));
        var resetObj = Assert.IsType<ObjectResult>(resetRes);
        Assert.Equal(403, resetObj.StatusCode);

        var editRes = await controller.UpdateUser(owner.Id, new UpdateUserDto("owner", "Hijacked Name", "attacker@evil.com", null, null));
        var editObj = Assert.IsType<ObjectResult>(editRes);
        Assert.Equal(403, editObj.StatusCode);

        var reloaded = await db.Owners.FindAsync(owner.Id);
        Assert.NotNull(reloaded);
        Assert.Equal(ownerHash, reloaded!.PasswordHash);
        Assert.Equal("owner@fleetledger.app", reloaded.Email);
        Assert.Equal(2, await db.AuditLogs.CountAsync(a => a.Action == "AuthorizationDenied"));
    }

    [Fact]
    public async Task BankWebhook_UnconfiguredOrInvalidHmac_Returns401_AndReplayBlocks401()
    {
        await using var db = CreateDb(nameof(BankWebhook_UnconfiguredOrInvalidHmac_Returns401_AndReplayBlocks401));
        var reconStub = new StubBankReconciliationService();
        var auditService = new AuditService(db);

        // 1. Unconfigured secret -> fail closed (401)
        var emptyConfig = new ConfigurationBuilder().AddInMemoryCollection([]).Build();
        var controllerUnconfigured = new BankReconController(reconStub, db, emptyConfig);
        string bodyJson = "{\"reference\":\"REF-100\",\"amount\":2500,\"depositorName\":\"JOHN DOE\"}";
        var ctx1 = new DefaultHttpContext();
        ctx1.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(bodyJson));
        controllerUnconfigured.ControllerContext = new ControllerContext { HttpContext = ctx1 };

        var unconfiguredResult = await controllerUnconfigured.BankWebhook();
        Assert.IsType<UnauthorizedObjectResult>(unconfiguredResult);

        // 2. Configured secret + invalid HMAC -> 401
        var secretConfig = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["WebhookSettings:SharedSecret"] = "super-secret-webhook-key"
        }).Build();
        var controllerConfigured = new BankReconController(reconStub, db, secretConfig);
        var ctx2 = new DefaultHttpContext();
        ctx2.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(bodyJson));
        ctx2.Request.Headers["X-Webhook-Signature"] = "sha256=" + new string('a', 64);
        controllerConfigured.ControllerContext = new ControllerContext { HttpContext = ctx2 };

        var badHmacResult = await controllerConfigured.BankWebhook();
        Assert.IsType<UnauthorizedObjectResult>(badHmacResult);

        // 3. Valid HMAC-SHA256 -> 200 OK
        var validMac = Convert.ToHexString(HMACSHA256.HashData(
            Encoding.UTF8.GetBytes("super-secret-webhook-key"),
            Encoding.UTF8.GetBytes(bodyJson))).ToLowerInvariant();
        var ctx3 = new DefaultHttpContext();
        ctx3.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(bodyJson));
        ctx3.Request.Headers["X-Webhook-Signature"] = $"sha256={validMac}";
        controllerConfigured.ControllerContext = new ControllerContext { HttpContext = ctx3 };

        var validResult = await controllerConfigured.BankWebhook();
        Assert.IsType<OkObjectResult>(validResult);

        // 4. ReplayWebhook blocks replaying any 401 log entry
        var rejectedLog = await db.WebhookAuditLogs.FirstAsync(w => w.HttpStatusCode == 401);
        var auditController = new AuditController(auditService, db, reconStub)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                    [
                        new Claim(ClaimTypes.Name, "owner"),
                        new Claim(ClaimTypes.Role, RolePermissions.Owner)
                    ], "TestAuth"))
                }
            }
        };

        var replayRes = await auditController.ReplayWebhook(rejectedLog.Id);
        Assert.IsType<BadRequestObjectResult>(replayRes);
    }

    [Theory]
    [InlineData("exploit.html", "text/html", "<html><script>alert(1)</script></html>")]
    [InlineData("xss.svg", "image/svg+xml", "<svg onload='alert(1)'></svg>")]
    [InlineData("fake.pdf", "application/pdf", "<html>not a real pdf</html>")]
    public async Task DriversController_AddCompliance_RejectsDisallowedOrSpoofedUploads(
        string fileName,
        string contentType,
        string content)
    {
        await using var db = CreateDb(nameof(DriversController_AddCompliance_RejectsDisallowedOrSpoofedUploads) + "_" + fileName);
        var driver = new Driver
        {
            FullName = "Test Driver",
            PhoneNumber = "0712345678",
            Status = DriverStatus.Active
        };
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        var driverService = new DriverService(db, new AuditService(db));
        var env = new StubWebHostEnvironment { WebRootPath = Path.GetTempPath() };
        var controller = new DriversController(driverService, db, env);

        var bytes = Encoding.UTF8.GetBytes(content);
        var formFile = new FormFile(new MemoryStream(bytes), 0, bytes.Length, "DocumentFile", fileName)
        {
            Headers = new HeaderDictionary(),
            ContentType = contentType
        };

        var req = new AddComplianceRequest
        {
            DocumentType = "PSV Badge",
            ReferenceNumber = "PSV-001",
            ExpiryDate = DateTime.UtcNow.AddYears(1),
            DocumentFile = formFile
        };

        var result = await controller.AddCompliance(driver.Id, req);
        Assert.IsType<BadRequestObjectResult>(result);
        Assert.Equal(0, await db.DriverComplianceRecords.CountAsync());
    }

    private sealed class StubWebHostEnvironment : IWebHostEnvironment
    {
        public string ApplicationName { get; set; } = "FleetLedger.Tests";
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string WebRootPath { get; set; } = Path.GetTempPath();
        public string EnvironmentName { get; set; } = "Production";
        public string ContentRootPath { get; set; } = Path.GetTempPath();
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class StubBankReconciliationService : IBankReconciliationService
    {
        public Task<IncomingPaymentResultDto> ProcessIncomingBankPaymentAsync(IncomingBankPaymentRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new IncomingPaymentResultDto(true, 1, 1, request.DepositorName, request.Amount, "John Doe", "KCA 123A", "AutoReconciled", "OK"));

        public Task<BankImportBatchSummaryDto> ImportStatementAsync(Stream stream, string fileName, string bankProfileKey, string importedBy, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<WebhookReversalResultDto> ProcessWebhookReversalAsync(WebhookReversalRequestDto request, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<ReconciliationQueueItemDto>> GetQueueItemsAsync(BankTransactionStatus? status = null, string? searchTerm = null, DateTime? startDate = null, DateTime? endDate = null, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<ReconciliationSummaryDto> GetSummaryAsync(CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<Payment> ConfirmTransactionAsync(int bankTransactionId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<int> BatchConfirmMatchedAsync(IEnumerable<int> bankTransactionIds, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task ApplyManualCorrectionAsync(ManualCorrectionDto dto, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<RouteBankDepositResultDto> RouteDepositAsync(RouteBankDepositDto dto, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task IgnoreTransactionAsync(int bankTransactionId, string reason, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task RestoreIgnoredTransactionAsync(int bankTransactionId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<Payment> RecordManualDepositAsync(ManualDepositDto dto, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<int> RecordManualReceiptAsync(ManualCashMpesaReceiptDto dto, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task RecordReversalAsync(int originalTxId, decimal amount, string reason, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public string ComputeFingerprint(string bankName, DateTime date, TimeSpan time, decimal amount, string normalizedDepositor, string? accountNumber) => throw new NotImplementedException();
        public Task<StatementUploadPreviewDto> PreviewStatementUploadAsync(Stream stream, string fileName, string sourceChannel, string bankName, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<StatementUploadCommitResultDto> CommitStatementUploadAsync(Stream stream, string fileName, string sourceChannel, string bankName, string importedBy, CancellationToken cancellationToken = default) => throw new NotImplementedException();
    }
}
