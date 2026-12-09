using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Xunit;
using FleetLedger.Application.DTOs;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Backup;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Infrastructure.Logging;
using FleetLedger.Infrastructure.Security;
using FleetLedger.Infrastructure.Services;
using FleetLedger.Web.Controllers.Api;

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

    [Fact]
    public async Task PruneExcessBackups_RemovesOldestUnprotectedOnlyAfterNewBackup_AndKeepsSafetyAndPinned()
    {
        var created = new List<BackupMetadataDto>();
        for (int i = 1; i <= 3; i++)
        {
            created.Add(await _backupService.CreateBackupAsync(new CreateBackupRequestDto
            {
                BackupDirectory = _testDir,
                CustomFileName = $"keep_{i}.flb",
                BackupType = BackupType.FullManual
            }));
            File.SetCreationTimeUtc(created[^1].FullPath, DateTime.UtcNow.AddMinutes(-100 + i));
        }

        var safety = await _backupService.CreateBackupAsync(new CreateBackupRequestDto
        {
            BackupDirectory = _testDir,
            CustomFileName = "pre_restore_old.flb",
            BackupType = BackupType.PreRestoreSnapshot
        });
        File.SetCreationTimeUtc(safety.FullPath, DateTime.UtcNow.AddMinutes(-200));
        Assert.True(safety.IsProtected);

        // Pin the oldest manual archive
        var pin = await _backupService.ToggleBackupProtectionAsync(_testDir, "keep_1.flb");
        Assert.True(pin.Success);
        Assert.True(pin.After);

        // Retention = 3: 3 unprotected (2,3 + new) after 4th backup... keep_1 is pinned so unprotected = keep_2, keep_3, new
        var fourth = await _backupService.CreateBackupAsync(new CreateBackupRequestDto
        {
            BackupDirectory = _testDir,
            CustomFileName = "keep_4.flb",
            BackupType = BackupType.FullManual
        });
        var noPrune = await _backupService.PruneExcessBackupsAsync(_testDir, 3, fourth.FileName);
        Assert.Equal(0, noPrune.PrunedCount);
        Assert.True(File.Exists(Path.Combine(_testDir, "keep_2.flb")));

        // 5th backup => 4 unprotected (keep_2, keep_3, keep_4, keep_5); oldest unprotected keep_2 pruned
        var fifth = await _backupService.CreateBackupAsync(new CreateBackupRequestDto
        {
            BackupDirectory = _testDir,
            CustomFileName = "keep_5.flb",
            BackupType = BackupType.FullManual
        });
        var prune = await _backupService.PruneExcessBackupsAsync(_testDir, 3, fifth.FileName);
        Assert.Equal(1, prune.PrunedCount);
        Assert.Equal("keep_2.flb", Assert.Single(prune.PrunedFileNames));
        Assert.False(File.Exists(Path.Combine(_testDir, "keep_2.flb")));
        Assert.True(File.Exists(Path.Combine(_testDir, "keep_1.flb")));          // pinned
        Assert.True(File.Exists(Path.Combine(_testDir, "pre_restore_old.flb"))); // safety
        Assert.True(File.Exists(Path.Combine(_testDir, "keep_5.flb")));          // newest

        var audits = await _dbContext.AuditLogs.Where(a => a.Action == "BackupRetentionPruned").ToListAsync();
        var audit = Assert.Single(audits);
        Assert.Equal("keep_2.flb", audit.EntityId);
        Assert.Equal("System Retention", audit.PerformedBy);
        Assert.Contains("RetentionLimitExceeded", audit.MetadataJson);
        Assert.Contains("\"BackupRetentionCount\":3", audit.MetadataJson);
    }

    [Fact]
    public async Task PruneExcessBackups_SkipsWhenNewBackupMissing_SoFailedWriteNeverDeletesRecoveryPoints()
    {
        for (int i = 1; i <= 4; i++)
        {
            await _backupService.CreateBackupAsync(new CreateBackupRequestDto
            {
                BackupDirectory = _testDir,
                CustomFileName = $"existing_{i}.flb",
                BackupType = BackupType.FullManual
            });
            await Task.Delay(20);
        }

        // Simulated failed backup: file never made it to disk
        var result = await _backupService.PruneExcessBackupsAsync(_testDir, 1, "never_written.flb");
        Assert.Equal(0, result.PrunedCount);
        Assert.False(string.IsNullOrWhiteSpace(result.SkippedReason));
        Assert.Equal(4, Directory.GetFiles(_testDir, "*.flb").Length);

        // Real create failure (invalid target) must not prune either
        await Assert.ThrowsAnyAsync<Exception>(() => _backupService.CreateBackupAsync(new CreateBackupRequestDto
        {
            BackupDirectory = _testDir,
            CustomFileName = "bad<>name?.flb",
            BackupType = BackupType.FullManual
        }));
        Assert.Equal(4, Directory.GetFiles(_testDir, "*.flb").Length);
    }

    [Fact]
    public async Task DeleteBackupArchive_BlocksSoleBackup_RequiresConfirmationWhenProtected()
    {
        var only = await _backupService.CreateBackupAsync(new CreateBackupRequestDto
        {
            BackupDirectory = _testDir,
            CustomFileName = "only.flb",
            BackupType = BackupType.FullManual
        });

        var sole = await _backupService.DeleteBackupArchiveAsync(_testDir, only.FileName, null);
        Assert.False(sole.Success);
        Assert.Equal("SoleBackup", sole.ErrorCode);
        Assert.True(File.Exists(only.FullPath));

        await _backupService.CreateBackupAsync(new CreateBackupRequestDto
        {
            BackupDirectory = _testDir,
            CustomFileName = "second.flb",
            BackupType = BackupType.FullManual
        });
        await _backupService.ToggleBackupProtectionAsync(_testDir, only.FileName);

        var noConfirm = await _backupService.DeleteBackupArchiveAsync(_testDir, only.FileName, null);
        Assert.False(noConfirm.Success);
        Assert.Equal("ConfirmationRequired", noConfirm.ErrorCode);
        Assert.True(noConfirm.WasProtected);

        var confirmed = await _backupService.DeleteBackupArchiveAsync(_testDir, only.FileName, "DELETE");
        Assert.True(confirmed.Success);
        Assert.False(File.Exists(only.FullPath));

        var safety = await _backupService.CreateBackupAsync(new CreateBackupRequestDto
        {
            BackupDirectory = _testDir,
            CustomFileName = "pre_restore_x.flb",
            BackupType = BackupType.PreRestoreSnapshot
        });
        var unpinSafety = await _backupService.ToggleBackupProtectionAsync(_testDir, safety.FileName);
        Assert.False(unpinSafety.Success);
    }

    [Fact]
    public async Task BackupController_ToggleProtectAndDelete_WriteAuditEntries_WithActorAndSize()
    {
        var hasher = new Pbkdf2PasswordHasher();
        var settingsService = new SettingsService(_dbContext, hasher, _auditService, _logger);
        await settingsService.SaveSettingsAsync(new SystemSettingsGroupDto { BackupDirectory = _testDir, BackupRetentionCount = 3 }, "Owner");

        await _backupService.CreateBackupAsync(new CreateBackupRequestDto { BackupDirectory = _testDir, CustomFileName = "a.flb" });
        var b = await _backupService.CreateBackupAsync(new CreateBackupRequestDto { BackupDirectory = _testDir, CustomFileName = "b.flb" });

        var controller = new BackupController(_backupService, settingsService, _auditService);
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(
                [
                    new Claim(ClaimTypes.Name, "OwnerMain"),
                    new Claim(ClaimTypes.NameIdentifier, "7"),
                    new Claim(ClaimTypes.Role, "Owner")
                ], "TestAuth"))
            }
        };

        Assert.IsType<OkObjectResult>(await controller.ToggleProtect("b.flb"));
        Assert.IsType<OkObjectResult>(await controller.DeleteBackup("b.flb", new DeleteBackupRequest { ConfirmationPhrase = "DELETE" }));
        Assert.False(File.Exists(b.FullPath));

        var toggled = await _dbContext.AuditLogs.SingleAsync(x => x.Action == "BackupProtectionToggled");
        Assert.Equal("b.flb", toggled.EntityId);
        Assert.Equal("OwnerMain", toggled.PerformedBy);
        Assert.Equal("Unprotected", toggled.PreviousValue);
        Assert.Equal("Protected", toggled.NewValue);

        var deleted = await _dbContext.AuditLogs.SingleAsync(x => x.Action == "BackupDeleted");
        Assert.Equal("b.flb", deleted.EntityId);
        Assert.Equal("OwnerMain", deleted.PerformedBy);
        Assert.Contains("\"WasProtected\":true", deleted.MetadataJson);
        Assert.Contains("\"SizeBytes\":", deleted.MetadataJson);

        Assert.Equal("Backup & Recovery", AuditService.ClassifyAudit("BackupRetentionPruned", "Backup").Category);
    }

    [Fact]
    public async Task CreateStartupBackupIfDueAsync_RespectsCooldownAndSchedule()
    {
        // 1. Disabled & DailyOnExit skip startup backup
        var disabledRes = await _backupService.CreateStartupBackupIfDueAsync(AutoBackupSchedule.Disabled, _testDir, 240, 30);
        Assert.False(disabledRes.Triggered);

        var exitRes = await _backupService.CreateStartupBackupIfDueAsync(AutoBackupSchedule.DailyOnExit, _testDir, 240, 30);
        Assert.False(exitRes.Triggered);

        // 2. First startup creates archive
        var firstRun = await _backupService.CreateStartupBackupIfDueAsync(AutoBackupSchedule.DailyOnStartup, _testDir, 240, 30);
        Assert.True(firstRun.Triggered);
        Assert.NotNull(firstRun.CreatedBackup);
        Assert.Equal("Startup", firstRun.CreatedBackup!.SnapshotCategory);
        Assert.True(File.Exists(firstRun.CreatedBackup.FullPath));

        // 3. Immediate second restart within 240m cooldown is throttled
        var secondRun = await _backupService.CreateStartupBackupIfDueAsync(AutoBackupSchedule.DailyOnStartup, _testDir, 240, 30);
        Assert.False(secondRun.Triggered);
        Assert.NotNull(secondRun.LastAutomatedBackupUtc);

        // 4. Once archive age exceeds cooldown, startup backup runs again
        File.SetCreationTimeUtc(firstRun.CreatedBackup.FullPath, DateTime.UtcNow.AddMinutes(-250));
        var thirdRun = await _backupService.CreateStartupBackupIfDueAsync(AutoBackupSchedule.DailyOnStartup, _testDir, 240, 30);
        Assert.True(thirdRun.Triggered);
        Assert.NotNull(thirdRun.CreatedBackup);
        Assert.NotEqual(firstRun.CreatedBackup.FileName, thirdRun.CreatedBackup!.FileName);
    }

    [Fact]
    public async Task GetBackupHistoryAsync_ReturnsRealSizes_EatTimestamps_AndSnapshotCategories()
    {
        var manual = await _backupService.CreateBackupAsync(new CreateBackupRequestDto
        {
            BackupDirectory = _testDir,
            BackupType = BackupType.FullManual
        });
        var startup = await _backupService.CreateBackupAsync(new CreateBackupRequestDto
        {
            BackupDirectory = _testDir,
            BackupType = BackupType.FullAutomatedStartup
        });
        var safety = await _backupService.CreateBackupAsync(new CreateBackupRequestDto
        {
            BackupDirectory = _testDir,
            BackupType = BackupType.PreRestoreSnapshot
        });

        var history = await _backupService.GetBackupHistoryAsync(_testDir);
        Assert.Equal(3, history.Count);

        var mDto = history.Single(b => b.FileName == manual.FileName);
        var sDto = history.Single(b => b.FileName == startup.FileName);
        var pDto = history.Single(b => b.FileName == safety.FileName);

        Assert.Equal("Manual", mDto.SnapshotCategory);
        Assert.Equal("Startup", sDto.SnapshotCategory);
        Assert.Equal("PreRestoreSafety", pDto.SnapshotCategory);
        Assert.True(pDto.IsSafetySnapshot);

        foreach (var item in history)
        {
            Assert.True(item.FileExists);
            Assert.True(item.FileSizeBytes > 0);
            Assert.False(string.IsNullOrWhiteSpace(item.FormattedSize));
            Assert.Equal(item.CreatedAtUtc.AddHours(3), item.CreatedAtEat);
        }
    }

    [Fact]
    public async Task BackupController_HistoryFiltering_AndTypedRestoreConfirmation_WorkCorrectly()
    {
        var hasher = new Pbkdf2PasswordHasher();
        var settingsService = new SettingsService(_dbContext, hasher, _auditService, _logger);
        await settingsService.SaveSettingsAsync(new SystemSettingsGroupDto
        {
            BackupDirectory = _testDir,
            BackupRetentionCount = 10,
            StartupBackupCooldownMinutes = 240,
            EnableBackupEncryption = false
        }, "Owner");

        var manual = await _backupService.CreateBackupAsync(new CreateBackupRequestDto
        {
            BackupDirectory = _testDir,
            CustomFileName = "manual_smoke.flb",
            BackupType = BackupType.FullManual
        });
        await _backupService.CreateBackupAsync(new CreateBackupRequestDto
        {
            BackupDirectory = _testDir,
            CustomFileName = "startup_smoke.flb",
            BackupType = BackupType.FullAutomatedStartup
        });

        var controller = new BackupController(_backupService, settingsService, _auditService);
        var ownerIdentity = new ClaimsIdentity(
        [
            new Claim(ClaimTypes.Name, "Owner"),
            new Claim(ClaimTypes.Role, "Owner")
        ], "TestAuth");
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(ownerIdentity) }
        };

        // Filter by Startup + Search
        var startupRes = Assert.IsType<OkObjectResult>(await controller.GetHistory(category: "Startup", search: "startup_smoke"));
        using var startupDoc = JsonDocument.Parse(JsonSerializer.Serialize(startupRes.Value));
        Assert.Single(startupDoc.RootElement.EnumerateArray());
        var row = startupDoc.RootElement[0];
        Assert.True(row.GetProperty("FileSizeBytes").GetInt64() > 0);
        Assert.False(string.IsNullOrWhiteSpace(row.GetProperty("FormattedSize").GetString()));
        Assert.Equal("Startup", row.GetProperty("SnapshotCategory").GetString());

        // Reject invalid confirmation phrase
        var badRestore = await controller.RestoreBackup(new RestoreBackupRequestDto
        {
            FileName = manual.FileName,
            ConfirmationPhrase = "WRONG"
        });
        Assert.IsType<BadRequestObjectResult>(badRestore);

        // Accept exact filename confirmation and verify safety snapshot creation + audit log
        var okRestore = Assert.IsType<OkObjectResult>(await controller.RestoreBackup(new RestoreBackupRequestDto
        {
            FileName = manual.FileName,
            ConfirmationPhrase = manual.FileName
        }));
        using var restoreDoc = JsonDocument.Parse(JsonSerializer.Serialize(okRestore.Value));
        Assert.True(restoreDoc.RootElement.GetProperty("Success").GetBoolean());
        Assert.True(restoreDoc.RootElement.GetProperty("SafetySnapshotCreated").GetBoolean());
        string? safetyFile = restoreDoc.RootElement.GetProperty("SafetySnapshotFileName").GetString();
        Assert.False(string.IsNullOrWhiteSpace(safetyFile));
        Assert.Contains("pre_restore_safety_snapshot", safetyFile!);
        Assert.True(File.Exists(Path.Combine(_testDir, safetyFile!)));

        var audits = await _dbContext.AuditLogs.ToListAsync();
        Assert.Contains(audits, a => a.Action == "BackupRestored" && a.NewValue == safetyFile);
    }
}
