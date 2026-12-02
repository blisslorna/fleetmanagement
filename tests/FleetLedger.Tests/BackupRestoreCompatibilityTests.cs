using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Xunit;
using FleetLedger.Application.Common;
using FleetLedger.Application.DTOs;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Backup;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Infrastructure.Logging;
using FleetLedger.Infrastructure.Services;

namespace FleetLedger.Tests;

public class BackupRestoreCompatibilityTests : IDisposable
{
    private readonly string _testDir;
    private readonly FleetLedgerDbContext _dbContext;
    private readonly FileAppLogger _logger;
    private readonly AuditService _auditService;
    private readonly BackupService _backupService;

    public BackupRestoreCompatibilityTests()
    {
        _testDir = Path.Combine(Path.GetTempPath(), "FleetLedger_CompatTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_testDir);

        var options = new DbContextOptionsBuilder<FleetLedgerDbContext>()
            .UseInMemoryDatabase("CompatTestDb_" + Guid.NewGuid().ToString("N"))
            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
            .Options;

        _dbContext = new FleetLedgerDbContext(options);
        _logger = new FileAppLogger(_testDir);
        _auditService = new AuditService(_dbContext);
        _backupService = new BackupService(_dbContext, _logger, _auditService);

        // Seed basic owner
        _dbContext.Owners.Add(new Owner
        {
            Username = "owner",
            FullName = "Test Owner",
            PasswordHash = "hash",
            PasswordSalt = "salt"
        });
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
    public async Task Restore_RejectsUnsupportedFlbVersion()
    {
        // Arrange: Create a container with Version = 2
        string filePath = Path.Combine(_testDir, "unsupported_version.flb");
        var header = new FlbHeader
        {
            Version = 2, // Unsupported future version
            AlgorithmId = FlbHeader.AlgoNone,
            KdfId = FlbHeader.KdfNone,
            OriginalLength = 10,
            Checksum = new byte[32]
        };

        using (var fs = new FileStream(filePath, FileMode.Create))
        {
            FlbContainerWriter.WriteContainer(fs, header, [1, 2, 3]);
        }

        var request = new RestoreBackupRequestDto
        {
            BackupFilePath = filePath,
            CreateSafetySnapshot = false
        };

        // Act & Assert
        var ex = await Assert.ThrowsAsync<UnsupportedBackupFormatException>(() => _backupService.RestoreBackupAsync(request));
        Assert.Contains("Unsupported backup container version", ex.Message);
    }

    [Fact]
    public async Task Restore_RejectsUnsupportedEncryptionAlgorithm()
    {
        string filePath = Path.Combine(_testDir, "unsupported_algo.flb");
        var header = new FlbHeader
        {
            Version = FlbHeader.CurrentVersion,
            AlgorithmId = 99, // Unknown cipher algorithm
            KdfId = FlbHeader.KdfPbkdf2Sha256,
            OriginalLength = 10,
            Checksum = new byte[32]
        };

        using (var fs = new FileStream(filePath, FileMode.Create))
        {
            FlbContainerWriter.WriteContainer(fs, header, [1, 2, 3]);
        }

        var request = new RestoreBackupRequestDto
        {
            BackupFilePath = filePath,
            CreateSafetySnapshot = false
        };

        // Act & Assert
        var ex = await Assert.ThrowsAsync<UnsupportedBackupFormatException>(() => _backupService.RestoreBackupAsync(request));
        Assert.Contains("Unsupported encryption algorithm identifier", ex.Message);
    }

    [Fact]
    public async Task Restore_RejectsCorruptedHeader()
    {
        string filePath = Path.Combine(_testDir, "corrupted_magic.flb");
        // Write invalid magic bytes
        byte[] corrupted = [0x58, 0x59, 0x5A, 0x31, 0x01, 0x00, 0x00, 0x00];
        await File.WriteAllBytesAsync(filePath, corrupted);

        var request = new RestoreBackupRequestDto
        {
            BackupFilePath = filePath,
            CreateSafetySnapshot = false
        };

        // Act & Assert
        var ex = await Assert.ThrowsAsync<CorruptedBackupException>(() => _backupService.RestoreBackupAsync(request));
        Assert.Contains("truncated or corrupted", ex.Message);
    }

    [Fact]
    public async Task Restore_RejectsTruncatedPayload()
    {
        // Valid header but payload is 0 bytes
        string filePath = Path.Combine(_testDir, "truncated_payload.flb");
        var header = new FlbHeader
        {
            Version = FlbHeader.CurrentVersion,
            AlgorithmId = FlbHeader.AlgoNone,
            KdfId = FlbHeader.KdfNone,
            OriginalLength = 100,
            Checksum = new byte[32]
        };

        using (var fs = new FileStream(filePath, FileMode.Create))
        {
            FlbContainerWriter.WriteContainer(fs, header, []);
        }

        var request = new RestoreBackupRequestDto
        {
            BackupFilePath = filePath,
            CreateSafetySnapshot = false
        };

        // Act & Assert
        var ex = await Assert.ThrowsAsync<CorruptedBackupException>(() => _backupService.RestoreBackupAsync(request));
        Assert.Contains("empty payload stream", ex.Message);
    }

    [Fact]
    public async Task Restore_RejectsWrongPassword()
    {
        // Create encrypted backup with password A
        var backupReq = new CreateBackupRequestDto
        {
            BackupDirectory = _testDir,
            EncryptionPassword = "CorrectPassword#123",
            BackupType = BackupType.FullManual
        };

        var meta = await _backupService.CreateBackupAsync(backupReq);

        // Attempt restore with password B
        var restoreReq = new RestoreBackupRequestDto
        {
            BackupFilePath = meta.FullPath,
            DecryptionPassword = "WrongPassword#999",
            CreateSafetySnapshot = false
        };

        // Act & Assert
        await Assert.ThrowsAsync<CryptographicException>(() => _backupService.RestoreBackupAsync(restoreReq));
    }

    [Fact]
    public async Task Restore_RejectsBackupWithNewerSchema()
    {
        // Create backup archive whose manifest declares SchemaVersion = 99 (newer than application)
        string filePath = Path.Combine(_testDir, "future_schema.flb");
        var manifest = new BackupManifest
        {
            ApplicationVersion = "2.5.0",
            SchemaVersion = 99, // Future schema
            CreatedAtUtc = DateTime.UtcNow,
            TableCount = 19
        };

        string dummySql = "CREATE TABLE `test` (`id` INT); INSERT INTO `test` VALUES (1);";
        byte[] payloadBytes = BackupIntegrityService.PackPayload(manifest, dummySql);
        byte[] checksum = BackupIntegrityService.ComputeSha256(payloadBytes);
        byte[] compressed = BackupEncryptionService.Compress(payloadBytes);

        var header = new FlbHeader
        {
            Version = FlbHeader.CurrentVersion,
            AlgorithmId = FlbHeader.AlgoNone,
            KdfId = FlbHeader.KdfNone,
            OriginalLength = (ulong)payloadBytes.Length,
            Checksum = checksum
        };

        using (var fs = new FileStream(filePath, FileMode.Create))
        {
            FlbContainerWriter.WriteContainer(fs, header, compressed);
        }

        var request = new RestoreBackupRequestDto
        {
            BackupFilePath = filePath,
            CreateSafetySnapshot = false
        };

        // Act & Assert
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => _backupService.RestoreBackupAsync(request));
        Assert.Contains("newer version of FleetLedger", ex.Message);
    }

    [Fact]
    public async Task Restore_DoesNotModifyLiveDatabase_WhenValidationFails()
    {
        int initialOwners = await _dbContext.Owners.CountAsync();

        // Target file does not exist
        var request = new RestoreBackupRequestDto
        {
            BackupFilePath = Path.Combine(_testDir, "non_existent.flb"),
            CreateSafetySnapshot = true
        };

        await Assert.ThrowsAsync<FileNotFoundException>(() => _backupService.RestoreBackupAsync(request));

        // Invariant: Live database state remains intact
        int postOwners = await _dbContext.Owners.CountAsync();
        Assert.Equal(initialOwners, postOwners);
    }

    [Fact]
    public async Task Restore_CreatesVerifiedSafetySnapshot_BeforeMutation()
    {
        // Arrange: Create a valid backup to restore
        var backupReq = new CreateBackupRequestDto
        {
            BackupDirectory = _testDir,
            BackupType = BackupType.FullManual
        };
        var meta = await _backupService.CreateBackupAsync(backupReq);

        var restoreReq = new RestoreBackupRequestDto
        {
            BackupFilePath = meta.FullPath,
            CreateSafetySnapshot = true
        };

        // Act
        var result = await _backupService.RestoreBackupAsync(restoreReq);

        // Assert
        Assert.True(result.Success);
        Assert.NotNull(result.SafetySnapshotPath);
        Assert.True(File.Exists(result.SafetySnapshotPath));
        Assert.Contains("pre_restore_safety_snapshot", result.SafetySnapshotPath);

        // Verify the created safety snapshot is valid
        var snapshotIntegrity = await _backupService.VerifyBackupIntegrityAsync(result.SafetySnapshotPath);
        Assert.True(snapshotIntegrity.IsValid);
    }
}
