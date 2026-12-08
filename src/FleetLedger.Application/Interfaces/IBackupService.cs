using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FleetLedger.Application.DTOs;
using FleetLedger.Domain.Enums;

namespace FleetLedger.Application.Interfaces;

public interface IBackupService
{
    string GetDefaultBackupDirectory();
    Task<BackupMetadataDto> CreateBackupAsync(CreateBackupRequestDto request);
    Task<StartupBackupExecutionResultDto> CreateStartupBackupIfDueAsync(
        AutoBackupSchedule schedule,
        string? backupFolder,
        int cooldownMinutes,
        int retentionCount,
        string? encryptionPassword = null,
        string createdBy = "ServerScheduledJob");
    Task<IReadOnlyList<BackupMetadataDto>> GetBackupHistoryAsync(string? backupFolder = null);
    Task<RestoreResultDto> RestoreBackupAsync(RestoreBackupRequestDto request);
    Task<RestoreResultDto> RollbackFromSafetySnapshotAsync(string safetySnapshotPath, string restoredBy = "Owner", string? password = null);
    Task<RestoreValidationResultDto> VerifyBackupIntegrityAsync(string backupFilePath, string? password = null);
    Task<bool> DeleteBackupAsync(string backupFilePath, string deletedBy, bool isConfirmed);
    Task<int> EnforceRetentionPolicyAsync(string backupFolder, int retentionCount);
    Task<BackupPruneResultDto> PruneExcessBackupsAsync(string backupFolder, int retentionCount, string? newlyCreatedFileName = null);
    Task<BackupProtectionToggleResultDto> ToggleBackupProtectionAsync(string backupFolder, string fileName);
    Task<BackupDeletionResultDto> DeleteBackupArchiveAsync(string backupFolder, string fileName, string? confirmationPhrase);
}
