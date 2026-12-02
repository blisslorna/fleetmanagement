using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Enums;

namespace FleetLedger.Infrastructure.Backup;

public class BackupRetentionService(IAppLogger logger, IAuditService auditService)
{
    private readonly IAppLogger _logger = logger;
    private readonly IAuditService _auditService = auditService;

    public async Task<int> EnforceRetentionAsync(
        IReadOnlyList<BackupMetadataDto> backups,
        int retentionCount,
        string performedBy = "System")
    {
        if (retentionCount <= 0 || backups.Count <= retentionCount)
        {
            return 0;
        }

        // Separate safety snapshots and regular backups
        // Invariant 1: Never automatically delete PreRestoreSnapshot
        var automatedBackups = backups
            .Where(b => !b.IsSafetySnapshot && b.BackupType != BackupType.PreRestoreSnapshot)
            .OrderByDescending(b => b.CreatedAtUtc)
            .ToList();

        // Invariant 2: Never delete the latest known-good backup
        if (automatedBackups.Count <= 1 || automatedBackups.Count <= retentionCount)
        {
            return 0;
        }

        var backupsToDelete = automatedBackups.Skip(retentionCount).ToList();
        int deletedCount = 0;

        foreach (var backup in backupsToDelete)
        {
            try
            {
                if (File.Exists(backup.FullPath))
                {
                    File.Delete(backup.FullPath);
                    deletedCount++;

                    _logger.LogInfo(
                        $"Retention policy pruned older backup: {backup.FileName}",
                        "Retention",
                        "EnforceRetention",
                        performedBy);

                    await _auditService.LogAsync(
                        "BackupPruned",
                        "Backup",
                        backup.FileName,
                        backup.FullPath,
                        null,
                        $"Automated retention policy pruned backup exceeding threshold of {retentionCount} backups.",
                        performedBy);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    $"Failed to prune backup file {backup.FullPath}: {ex.Message}",
                    "Retention",
                    "EnforceRetention",
                    performedBy);
            }
        }

        return deletedCount;
    }

    public async Task<bool> DeleteBackupManualAsync(
        BackupMetadataDto backup,
        string deletedBy,
        bool isConfirmed)
    {
        if (!isConfirmed)
        {
            throw new InvalidOperationException("Backup deletion requires explicit confirmation.");
        }

        if (backup.IsSafetySnapshot)
        {
            _logger.LogWarning($"Attempt to manually delete active safety snapshot: {backup.FileName}", "Backup", "DeleteManual", deletedBy);
        }

        if (File.Exists(backup.FullPath))
        {
            File.Delete(backup.FullPath);

            _logger.LogInfo($"Backup file manually deleted: {backup.FileName}", "Backup", "DeleteManual", deletedBy);

            await _auditService.LogAsync(
                "BackupDeleted",
                "Backup",
                backup.FileName,
                backup.FullPath,
                null,
                $"Manual deletion of backup {backup.FileName} by {deletedBy}.",
                deletedBy);

            return true;
        }

        return false;
    }
}
