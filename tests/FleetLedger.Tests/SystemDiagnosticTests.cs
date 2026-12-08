using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Xunit;
using FleetLedger.Application.Common;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Infrastructure.Services;

namespace FleetLedger.Tests;

public class SystemDiagnosticTests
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

    private class MockBackupService(string dir) : IBackupService
    {
        private readonly string _dir = dir;

        public string GetDefaultBackupDirectory() => _dir;
        public Task<BackupMetadataDto> CreateBackupAsync(CreateBackupRequestDto request) => throw new NotImplementedException();
        public Task<StartupBackupExecutionResultDto> CreateStartupBackupIfDueAsync(
            AutoBackupSchedule schedule,
            string? backupFolder,
            int cooldownMinutes,
            int retentionCount,
            string? encryptionPassword = null,
            string createdBy = "ServerScheduledJob") => throw new NotImplementedException();
        public Task<IReadOnlyList<BackupMetadataDto>> GetBackupHistoryAsync(string? backupFolder = null) => throw new NotImplementedException();
        public Task<RestoreResultDto> RestoreBackupAsync(RestoreBackupRequestDto request) => throw new NotImplementedException();
        public Task<RestoreResultDto> RollbackFromSafetySnapshotAsync(string safetySnapshotPath, string restoredBy = "Owner", string? password = null) => throw new NotImplementedException();
        public Task<RestoreValidationResultDto> VerifyBackupIntegrityAsync(string backupFilePath, string? password = null) => throw new NotImplementedException();
        public Task<bool> DeleteBackupAsync(string backupFilePath, string deletedBy, bool isConfirmed) => throw new NotImplementedException();
        public Task<int> EnforceRetentionPolicyAsync(string backupFolder, int retentionCount) => throw new NotImplementedException();
        public Task<BackupPruneResultDto> PruneExcessBackupsAsync(string backupFolder, int retentionCount, string? newlyCreatedFileName = null) => throw new NotImplementedException();
        public Task<BackupProtectionToggleResultDto> ToggleBackupProtectionAsync(string backupFolder, string fileName) => throw new NotImplementedException();
        public Task<BackupDeletionResultDto> DeleteBackupArchiveAsync(string backupFolder, string fileName, string? confirmationPhrase) => throw new NotImplementedException();
    }

    [Fact]
    public async Task RunDiagnostics_EvaluatesAllSixTiers_Successfully()
    {
        // Arrange
        string testBackupDir = Path.Combine(Path.GetTempPath(), "FleetLedgerDiagTest", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(testBackupDir);

        try
        {
            using var context = CreateInMemoryDbContext("DiagnosticTestDb");
            context.Owners.Add(new Owner
            {
                Id = 1,
                Username = "testowner",
                PasswordHash = "hash",
                PasswordSalt = "salt",
                FullName = "Owner",
                Email = "owner@test.com",
                PhoneNumber = "0700000000",
                CreatedAt = DateTime.UtcNow
            });
            await context.SaveChangesAsync();

            var backupService = new MockBackupService(testBackupDir);
            var logger = new NullLogger();
            var diagService = new SystemDiagnosticService(context, backupService, logger);

            // Act
            var report = await diagService.RunDiagnosticsAsync();

            // Assert
            Assert.NotNull(report);
            Assert.Equal(AppVersionInfo.DisplayVersion, report.ApplicationVersion);
            Assert.Equal(AppVersionInfo.ApplicationSchemaVersion, report.SchemaVersion);
            Assert.True(report.BackupDirectoryWritable);
            Assert.True(report.Checks.Count >= 5);

            // Check categories
            Assert.Contains(report.Checks, c => c.Name == "MySQL Connectivity & Latency");
            Assert.Contains(report.Checks, c => c.Name == "Schema Definition & Tables");
            Assert.Contains(report.Checks, c => c.Name == "Database Query Execution");
            Assert.Contains(report.Checks, c => c.Name == "Backup & Log Storage Permissions");
            Assert.Contains(report.Checks, c => c.Name == "Excel Export Subsystem (ClosedXML)");
            Assert.Contains(report.Checks, c => c.Name == "Cryptography & AES-GCM Engine");

            // Crypography check must be healthy
            var cryptoCheck = Assert.Single(report.Checks, c => c.Name == "Cryptography & AES-GCM Engine");
            Assert.Equal(DiagnosticStatus.Healthy, cryptoCheck.Status);

            // Excel check must be healthy
            var excelCheck = Assert.Single(report.Checks, c => c.Name == "Excel Export Subsystem (ClosedXML)");
            Assert.Equal(DiagnosticStatus.Healthy, excelCheck.Status);
        }
        finally
        {
            if (Directory.Exists(testBackupDir))
            {
                Directory.Delete(testBackupDir, true);
            }
        }
    }
}
