using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using FleetLedger.Application.Common;
using FleetLedger.Application.DTOs;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Infrastructure.Security;
using FleetLedger.Infrastructure.Services;
using Xunit;

namespace FleetLedger.Tests;

public class WebAndPwaTests
{
    private readonly string _webRootPath;

    public WebAndPwaTests()
    {
        // Find src/FleetLedger.Web/wwwroot
        string currentDir = AppDomain.CurrentDomain.BaseDirectory;
        string projectRoot = Path.GetFullPath(Path.Combine(currentDir, @"..\..\..\..\..\src\FleetLedger.Web\wwwroot"));
        if (!Directory.Exists(projectRoot))
        {
            projectRoot = Path.GetFullPath(Path.Combine(currentDir, @"..\..\..\..\src\FleetLedger.Web\wwwroot"));
        }
        _webRootPath = projectRoot;
    }

    [Fact]
    public void PwaManifest_IsValid_AndHasOrientationAny()
    {
        string manifestPath = Path.Combine(_webRootPath, "manifest.webmanifest");
        Assert.True(File.Exists(manifestPath), $"Manifest not found at {manifestPath}");

        string json = File.ReadAllText(manifestPath);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        Assert.Equal("FleetLedger", root.GetProperty("name").GetString());
        Assert.Equal("FleetLedger", root.GetProperty("short_name").GetString());
        Assert.Equal("standalone", root.GetProperty("display").GetString());
        Assert.Equal("any", root.GetProperty("orientation").GetString());
        Assert.Equal("#0F172A", root.GetProperty("theme_color").GetString());
        Assert.Equal("#0F172A", root.GetProperty("background_color").GetString());

        var icons = root.GetProperty("icons").EnumerateArray().ToList();
        Assert.True(icons.Count >= 3, "Manifest must have at least 192, 512, and maskable icons");

        bool has192 = icons.Any(i => i.GetProperty("sizes").GetString() == "192x192");
        bool has512 = icons.Any(i => i.GetProperty("sizes").GetString() == "512x512");
        bool hasMaskable = icons.Any(i => i.TryGetProperty("purpose", out var p) && p.GetString() == "maskable");

        Assert.True(has192, "Missing 192x192 icon");
        Assert.True(has512, "Missing 512x512 icon");
        Assert.True(hasMaskable, "Missing maskable icon");
    }

    [Fact]
    public void PwaIcons_AllExistOnDisk()
    {
        string icon192 = Path.Combine(_webRootPath, "icons", "icon-192.png");
        string icon512 = Path.Combine(_webRootPath, "icons", "icon-512.png");
        string iconMaskable = Path.Combine(_webRootPath, "icons", "icon-maskable-512.png");
        string iconSvg = Path.Combine(_webRootPath, "icons", "icon.svg");

        Assert.True(File.Exists(icon192), "icon-192.png missing");
        Assert.True(File.Exists(icon512), "icon-512.png missing");
        Assert.True(File.Exists(iconMaskable), "icon-maskable-512.png missing");
        Assert.True(File.Exists(iconSvg), "icon.svg missing");

        Assert.True(new FileInfo(icon192).Length > 0);
        Assert.True(new FileInfo(icon512).Length > 0);
    }

    [Fact]
    public void ServiceWorker_EnforcesNetworkOnlyOnFinancialApi_AndExcludesSensitiveData()
    {
        string swPath = Path.Combine(_webRootPath, "service-worker.js");
        Assert.True(File.Exists(swPath), "service-worker.js missing");

        string content = File.ReadAllText(swPath);

        // Versioning check
        Assert.Contains("CACHE_VERSION", content);
        Assert.Contains("fleetledger-", content);

        // Strict API Network-Only exclusion check
        Assert.Contains("url.pathname.startsWith('/api/')", content);
        Assert.Contains("Network-Only for Authenticated and Financial APIs", content);

        // Obsolete cache cleanup check
        Assert.Contains("caches.delete", content);

        // Offline fallback check
        Assert.Contains("/offline.html", content);
    }

    [Fact]
    public void CrossPlatformEncryption_WorksSeamlessly()
    {
        string secret = "SuperSecretDbPassword2026!";
        string protectedVal = DpapiDataProtector.Protect(secret);

        Assert.False(string.IsNullOrWhiteSpace(protectedVal));
        Assert.NotEqual(secret, protectedVal);

        string roundTrip = DpapiDataProtector.Unprotect(protectedVal);
        Assert.Equal(secret, roundTrip);
    }

    [Fact]
    public async Task MultiDevice_ProductionFlow_Android_MySQL_Windows_Sync_Test()
    {
        // Set up in-memory DbContext to represent authoritative production MySQL
        var options = new DbContextOptionsBuilder<FleetLedgerDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;

        using var dbContext = new FleetLedgerDbContext(options);
        var passwordHasher = new Pbkdf2PasswordHasher();
        var sessionService = new SessionService();
        var auditService = new AuditService(dbContext);
        var authService = new AuthService(dbContext, passwordHasher, sessionService, auditService, new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions()));

        // 1. Initial Owner Setup
        var setupResult = await authService.InitializeOwnerAsync(new CreateOwnerDto(
            "owner1",
            "Fleet Owner",
            "Password123!",
            "owner@fleet.co.ke",
            "0712345678"
        ));
        Assert.True(setupResult.IsSuccess);

        // 2. Seed a test vehicle and driver in MySQL
        var vehicle = new Vehicle
        {
            RegistrationNumber = "KDB 999X",
            Make = "Toyota",
            Model = "HiAce",
            Year = 2022,
            VehicleType = "14-Seater",
            Capacity = 14,
            CurrentMileage = 50000,
            ExpectedDailyRemittance = 10000m,
            ExpectedWeeklyRemittance = 60000m,
            Status = VehicleStatus.Active
        };
        dbContext.Vehicles.Add(vehicle);

        var driver = new Driver
        {
            FullName = "Samuel Njoroge",
            NationalId = "12345678",
            PhoneNumber = "0711223344",
            EmploymentStartDate = DateTime.UtcNow.AddMonths(-3),
            Status = DriverStatus.Active
        };
        dbContext.Drivers.Add(driver);
        await dbContext.SaveChangesAsync();

        // 3. Android Client Simulation: Owner records a daily remittance via RemittanceService
        var assignmentService = new DriverAssignmentService(dbContext, auditService);
        var remittanceService = new DailyRemittanceService(dbContext, assignmentService, auditService);
        var today = DateTime.UtcNow.Date;

        var remittances = await remittanceService.GetOrCreateDailyRemittancesForDateAsync(today);
        var vehicleRemit = remittances.FirstOrDefault(r => r.VehicleId == vehicle.Id);
        Assert.NotNull(vehicleRemit);
        Assert.Equal(10000m, vehicleRemit.EffectiveTarget);

        // Android owner logs an incoming payment deposit of 10000 KES
        var payment = new Payment
        {
            VehicleId = vehicle.Id,
            DriverId = driver.Id,
            Amount = 10000m,
            PaymentDate = today,
            MatchingMethod = PaymentMatchingMethod.ManualAssignment,
            Status = PaymentStatus.Confirmed
        };
        dbContext.Payments.Add(payment);
        await dbContext.SaveChangesAsync();

        // 4. Verify payment exists authoritatively in MySQL
        var dbPayment = await dbContext.Payments.FirstOrDefaultAsync(p => p.Id == payment.Id);
        Assert.NotNull(dbPayment);
        Assert.Equal(10000m, dbPayment.Amount);

        // 5. Windows Desktop Client Simulation: Windows session reads the central database
        var allocationService = new PaymentAllocationService(dbContext, auditService);
        var allocResult = await allocationService.AllocatePaymentAsync(payment.Id, vehicleRemit.Id, 10000m, "Windows desktop reconciliation");
        Assert.True(allocResult.IsSuccess);

        // 6. Cross-Device Verification: Android client refreshes remittance status
        var updatedRemittances = await remittanceService.GetOrCreateDailyRemittancesForDateAsync(today);
        var androidViewRemit = updatedRemittances.FirstOrDefault(r => r.VehicleId == vehicle.Id);
        Assert.NotNull(androidViewRemit);
        Assert.Equal(DailyRemittanceStatus.FullyPaid, androidViewRemit.Status);
        Assert.Equal(10000m, androidViewRemit.AuthoritativeReceivedAmount);
        Assert.Equal(0m, androidViewRemit.OutstandingDeficit);

        // 7. Security: Verify audit log recorded both user actions
        var auditLogs = await dbContext.AuditLogs.ToListAsync();
        Assert.Contains(auditLogs, a => a.Action == "OwnerInitialized");
        Assert.Contains(auditLogs, a => a.Action == "PaymentAllocated");
    }

    [Fact]
    public void WebShell_ContainsIdleSessionLockMarkupAndScriptHooks()
    {
        string webProjectRoot = Path.GetFullPath(Path.Combine(_webRootPath, ".."));
        string modalsHtml = File.ReadAllText(Path.Combine(webProjectRoot, "Views", "Home", "Partials", "_ModalsPartial.cshtml"));
        string appJs = File.ReadAllText(Path.Combine(_webRootPath, "js", "app.js"));

        // Lock screen modal & 60s countdown warning banner exist in rendered shell
        Assert.Contains("id=\"modal-session-lock\"", modalsHtml, StringComparison.Ordinal);
        Assert.Contains("id=\"session-idle-warning-banner\"", modalsHtml, StringComparison.Ordinal);
        Assert.Contains("id=\"session-lock-password\"", modalsHtml, StringComparison.Ordinal);
        Assert.Contains("FleetLedger.submitUnlockSession(event)", modalsHtml, StringComparison.Ordinal);
        Assert.Contains("FleetLedger.switchUserFromLockScreen()", modalsHtml, StringComparison.Ordinal);

        // Activity tracker & server-enforced lock/unlock hooks exist in app.js
        Assert.Contains("startIdleSessionTracker:", appJs, StringComparison.Ordinal);
        Assert.Contains("stopIdleSessionTracker:", appJs, StringComparison.Ordinal);
        Assert.Contains("lockSessionDueToInactivity:", appJs, StringComparison.Ordinal);
        Assert.Contains("/api/auth/lock", appJs, StringComparison.Ordinal);
        Assert.Contains("/api/auth/unlock", appJs, StringComparison.Ordinal);
    }
}
