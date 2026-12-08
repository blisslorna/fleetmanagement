using System;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Xunit;
using FleetLedger.Application.Common;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Infrastructure.Security;
using FleetLedger.Infrastructure.Services;

namespace FleetLedger.Tests;

public class SettingsServiceTests
{
    private static FleetLedgerDbContext CreateInMemoryDbContext(string dbName)
    {
        var options = new DbContextOptionsBuilder<FleetLedgerDbContext>()
            .UseInMemoryDatabase(databaseName: dbName)
            .Options;
        return new FleetLedgerDbContext(options);
    }

    private class NullLogger : IAppLogger
    {
        public void LogInfo(string message, string service = "System", string operation = "General", string? performedBy = null) { }
        public void LogWarning(string message, string service = "System", string operation = "General", string? performedBy = null) { }
        public void LogError(string message, Exception? exception = null, string service = "System", string operation = "General", string? performedBy = null) { }
        public void LogCritical(string message, Exception? exception = null, string service = "System", string operation = "General", string? performedBy = null) { }
    }

    [Fact]
    public async Task GetAllSettings_WhenEmpty_ReturnsExpectedDefaults()
    {
        // Arrange
        using var context = CreateInMemoryDbContext("SettingsDefaultTestDb");
        var hasher = new Pbkdf2PasswordHasher();
        var audit = new AuditService(context);
        var logger = new NullLogger();
        var settingsService = new SettingsService(context, hasher, audit, logger);

        // Act
        var settings = await settingsService.GetAllSettingsAsync();

        // Assert
        Assert.NotNull(settings);
        Assert.Equal("KES", settings.DefaultCurrency);
        Assert.Equal(10000m, settings.StandardDailyTarget);
        Assert.Equal(2500m, settings.SaccoMonthlyFee);
        Assert.Equal(75, settings.MatchingConfidenceThreshold);
        Assert.Equal(90, settings.AutoConfirmConfidenceThreshold);
        Assert.Equal("Equity Bank", settings.DefaultBankName);
        Assert.Equal(30, settings.DocumentExpiryWarningDays);
        Assert.Equal(500, settings.MaintenanceOverdueMileageBuffer);
        Assert.Equal(30, settings.BackupRetentionCount);
        Assert.Equal(240, settings.StartupBackupCooldownMinutes);
        Assert.Equal(15, settings.SessionAutoLockMinutes);
        Assert.False(settings.HasStoredBackupCredential);
        Assert.Equal(1, settings.HolidayLeadNotificationDays);
        Assert.Equal(HolidayUnansweredFallbackMode.AutoExempt, settings.HolidayUnansweredFallbackMode);
        Assert.Equal(20, settings.HolidayFallbackCutoffHour);
    }

    [Fact]
    public async Task SaveSettings_UpdatesValues_AndLogsAuditEntry()
    {
        // Arrange
        using var context = CreateInMemoryDbContext("SettingsSaveTestDb");
        var hasher = new Pbkdf2PasswordHasher();
        var audit = new AuditService(context);
        var logger = new NullLogger();
        var settingsService = new SettingsService(context, hasher, audit, logger);

        var updated = new SystemSettingsGroupDto
        {
            DefaultCurrency = "USD",
            StandardDailyTarget = 12000m,
            SaccoMonthlyFee = 3000m,
            MatchingConfidenceThreshold = 80,
            AutoConfirmConfidenceThreshold = 95,
            DefaultBankName = "KCB Bank",
            DocumentExpiryWarningDays = 45,
            MaintenanceOverdueMileageBuffer = 1000,
            BackupDirectory = @"C:\FleetBackups",
            AutoBackupSchedule = AutoBackupSchedule.DailyOnExit,
            StartupBackupCooldownMinutes = 120,
            BackupRetentionCount = 60,
            EnableBackupEncryption = true,
            SessionAutoLockMinutes = 30
        };

        // Act
        await settingsService.SaveSettingsAsync(updated, "AdminOwner");

        // Assert
        var fetched = await settingsService.GetAllSettingsAsync();
        Assert.Equal("USD", fetched.DefaultCurrency);
        Assert.Equal(12000m, fetched.StandardDailyTarget);
        Assert.Equal(3000m, fetched.SaccoMonthlyFee);
        Assert.Equal(80, fetched.MatchingConfidenceThreshold);
        Assert.Equal(95, fetched.AutoConfirmConfidenceThreshold);
        Assert.Equal("KCB Bank", fetched.DefaultBankName);
        Assert.Equal(45, fetched.DocumentExpiryWarningDays);
        Assert.Equal(1000, fetched.MaintenanceOverdueMileageBuffer);
        Assert.Equal(@"C:\FleetBackups", fetched.BackupDirectory);
        Assert.Equal(AutoBackupSchedule.DailyOnExit, fetched.AutoBackupSchedule);
        Assert.Equal(120, fetched.StartupBackupCooldownMinutes);
        Assert.Equal(60, fetched.BackupRetentionCount);
        Assert.True(fetched.EnableBackupEncryption);
        Assert.Equal(30, fetched.SessionAutoLockMinutes);

        // Check audit log
        var audits = await context.AuditLogs.ToListAsync();
        Assert.Contains(audits, a => a.Entity == "SystemSettings" && a.Action == "UPDATE_SETTINGS");
    }

    [Fact]
    public async Task BackupPassword_SetGetClear_WorksAccurately()
    {
        // Arrange
        using var context = CreateInMemoryDbContext("SettingsDpapiTestDb");
        var hasher = new Pbkdf2PasswordHasher();
        var audit = new AuditService(context);
        var logger = new NullLogger();
        var settingsService = new SettingsService(context, hasher, audit, logger);

        // Act 1: Set password
        bool setResult = await settingsService.SetLocalBackupPasswordAsync("StrongFleetBackupSecret!99");
        Assert.True(setResult);

        // Assert 1
        var allSettings = await settingsService.GetAllSettingsAsync();
        Assert.True(allSettings.HasStoredBackupCredential);

        string? retrieved = await settingsService.GetStoredBackupPasswordAsync();
        Assert.Equal("StrongFleetBackupSecret!99", retrieved);

        // Act 2: Clear password
        bool clearResult = await settingsService.ClearLocalBackupPasswordAsync();
        Assert.True(clearResult);

        // Assert 2
        var allSettingsAfterClear = await settingsService.GetAllSettingsAsync();
        Assert.False(allSettingsAfterClear.HasStoredBackupCredential);

        string? retrievedAfterClear = await settingsService.GetStoredBackupPasswordAsync();
        Assert.Null(retrievedAfterClear);
    }

    [Fact]
    public async Task ChangeOwnerPassword_ValidatesCurrentPasswordAndComplexity()
    {
        // Arrange
        using var context = CreateInMemoryDbContext("SettingsPasswordChangeDb");
        var hasher = new Pbkdf2PasswordHasher();
        var audit = new AuditService(context);
        var logger = new NullLogger();
        var settingsService = new SettingsService(context, hasher, audit, logger);

        string hash = hasher.HashPassword("CurrentSecretPass@123", out string salt);
        var owner = new Owner
        {
            Id = 1,
            Username = "fleetboss",
            PasswordHash = hash,
            PasswordSalt = salt,
            FullName = "Fleet Boss",
            Email = "boss@test.com",
            PhoneNumber = "0711111111",
            CreatedAt = DateTime.UtcNow
        };
        context.Owners.Add(owner);
        await context.SaveChangesAsync();

        // Act 1: Wrong current password
        bool wrongCurrentResult = await settingsService.ChangeOwnerPasswordAsync("WrongSecret123", "BrandNewPass@999");
        Assert.False(wrongCurrentResult);

        // Act 2: Too short new password
        bool tooShortResult = await settingsService.ChangeOwnerPasswordAsync("CurrentSecretPass@123", "Short1!");
        Assert.False(tooShortResult);

        // Act 3: Successful change
        bool successResult = await settingsService.ChangeOwnerPasswordAsync("CurrentSecretPass@123", "BrandNewPass@999");
        Assert.True(successResult);

        // Verify owner record updated
        var updatedOwner = await context.Owners.FirstAsync(o => o.Id == 1);
        bool verifyNew = hasher.VerifyPassword("BrandNewPass@999", updatedOwner.PasswordHash, updatedOwner.PasswordSalt);
        Assert.True(verifyNew);

        // Verify audit log
        var audits = await context.AuditLogs.ToListAsync();
        Assert.Contains(audits, a => a.Entity == "Owner" && a.Action == "CHANGE_PASSWORD");
    }
}
