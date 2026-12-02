using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Xunit;
using FleetLedger.Application.DTOs;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Backup;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Infrastructure.Logging;
using FleetLedger.Infrastructure.Services;

namespace FleetLedger.Tests;

public class BackupServiceTests : IDisposable
{
    private readonly string _testDir;
    private readonly FleetLedgerDbContext _dbContext;
    private readonly FileAppLogger _logger;
    private readonly AuditService _auditService;
    private readonly BackupService _backupService;

    public BackupServiceTests()
    {
        _testDir = Path.Combine(Path.GetTempPath(), "FleetLedger_BackupServiceTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_testDir);

        var options = new DbContextOptionsBuilder<FleetLedgerDbContext>()
            .UseInMemoryDatabase("BackupServiceTestDb_" + Guid.NewGuid().ToString("N"))
            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
            .Options;

        _dbContext = new FleetLedgerDbContext(options);
        _logger = new FileAppLogger(_testDir);
        _auditService = new AuditService(_dbContext);
        _backupService = new BackupService(_dbContext, _logger, _auditService);

        // Seed core entities
        var vehicle = new Vehicle
        {
            Id = 1,
            RegistrationNumber = "KDB 111A",
            Make = "Toyota",
            Model = "HiAce",
            Status = VehicleStatus.Active,
            ExpectedDailyRemittance = 10000m
        };

        var driver = new Driver
        {
            Id = 1,
            FullName = "David Ochieng",
            NationalId = "12345678",
            PhoneNumber = "0700112233",
            Status = DriverStatus.Active
        };

        var remittance = new DailyRemittance
        {
            Id = 1,
            VehicleId = 1,
            DriverId = 1,
            RemittanceDate = DateTime.UtcNow.Date,
            ExpectedAmount = 10000m,
            CachedAllocatedAmount = 10000m,
            Status = DailyRemittanceStatus.FullyPaid
        };

        var payment = new Payment
        {
            Id = 1,
            VehicleId = 1,
            DriverId = 1,
            Amount = 10000m,
            PaymentDate = DateTime.UtcNow.Date,
            Status = PaymentStatus.Confirmed
        };

        var allocation = new PaymentAllocation
        {
            Id = 1,
            PaymentId = 1,
            DailyRemittanceId = 1,
            AllocatedAmount = 10000m,
            Status = PaymentAllocationStatus.Active
        };

        _dbContext.Vehicles.Add(vehicle);
        _dbContext.Drivers.Add(driver);
        _dbContext.DailyRemittances.Add(remittance);
        _dbContext.Payments.Add(payment);
        _dbContext.PaymentAllocations.Add(allocation);
        _dbContext.SaveChanges();
    }

    public void Dispose()
    {
        _dbContext.Dispose();
        try
        {
            if (Directory.Exists(_testDir))
            {
                Directory.Delete(_testDir, true);
            }
        }
        catch { }
    }

    [Fact]
    public async Task CreateBackup_ProducesValidMetadataAndArchive()
    {
        var request = new CreateBackupRequestDto
        {
            BackupDirectory = _testDir,
            BackupType = BackupType.FullManual,
            CreatedBy = "OwnerUser"
        };

        var meta = await _backupService.CreateBackupAsync(request);

        Assert.NotNull(meta);
        Assert.True(File.Exists(meta.FullPath));
        Assert.True(meta.FileSizeBytes > 0);
        Assert.False(string.IsNullOrWhiteSpace(meta.ChecksumSha256));
        Assert.Equal(BackupType.FullManual, meta.BackupType);

        // Verify integrity
        var verify = await _backupService.VerifyBackupIntegrityAsync(meta.FullPath);
        Assert.True(verify.IsValid);
    }

    [Fact]
    public async Task Restore_PostRestoreValidation_ChecksRelationships()
    {
        var backupReq = new CreateBackupRequestDto
        {
            BackupDirectory = _testDir,
            BackupType = BackupType.FullManual
        };

        var meta = await _backupService.CreateBackupAsync(backupReq);

        var restoreReq = new RestoreBackupRequestDto
        {
            BackupFilePath = meta.FullPath,
            CreateSafetySnapshot = false
        };

        var result = await _backupService.RestoreBackupAsync(restoreReq);

        Assert.True(result.Success);
        Assert.NotNull(result.Validation);
        Assert.True(result.Validation.ReferentialIntegrityPassed);
        Assert.True(result.Validation.FinancialLedgerInvariantsPassed);
    }

    [Fact]
    public async Task BackupRetention_EnforcesRetentionLimit_PreservesSafetySnapshots()
    {
        // Create 5 automated backups
        for (int i = 1; i <= 5; i++)
        {
            await _backupService.CreateBackupAsync(new CreateBackupRequestDto
            {
                BackupDirectory = _testDir,
                CustomFileName = $"auto_backup_{i}.flb",
                BackupType = BackupType.FullAutomatedStartup
            });
            await Task.Delay(20);
        }

        // Create 2 pre-restore safety snapshots
        await _backupService.CreateBackupAsync(new CreateBackupRequestDto
        {
            BackupDirectory = _testDir,
            CustomFileName = "pre_restore_snapshot_1.flb",
            BackupType = BackupType.PreRestoreSnapshot
        });
        await _backupService.CreateBackupAsync(new CreateBackupRequestDto
        {
            BackupDirectory = _testDir,
            CustomFileName = "pre_restore_snapshot_2.flb",
            BackupType = BackupType.PreRestoreSnapshot
        });

        // Enforce retention: keep last 2 automated backups
        int prunedCount = await _backupService.EnforceRetentionPolicyAsync(_testDir, 2);

        Assert.Equal(3, prunedCount); // 5 - 2 = 3 pruned

        var remaining = await _backupService.GetBackupHistoryAsync(_testDir);

        // Safety snapshots must NEVER be deleted automatically
        Assert.Contains(remaining, b => b.FileName == "pre_restore_snapshot_1.flb");
        Assert.Contains(remaining, b => b.FileName == "pre_restore_snapshot_2.flb");
    }

    [Fact]
    public async Task DeleteBackup_RequiresConfirmation_ProtectsActiveSnapshots()
    {
        var meta = await _backupService.CreateBackupAsync(new CreateBackupRequestDto
        {
            BackupDirectory = _testDir,
            CustomFileName = "test_del.flb"
        });

        // Without confirmation -> exception
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _backupService.DeleteBackupAsync(meta.FullPath, "Owner", false));

        // With confirmation -> succeeds
        bool deleted = await _backupService.DeleteBackupAsync(meta.FullPath, "Owner", true);
        Assert.True(deleted);
        Assert.False(File.Exists(meta.FullPath));
    }
}
