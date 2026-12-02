using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FleetLedger.Application.DTOs;

namespace FleetLedger.Application.Interfaces;

public interface IBackupService
{
    string GetDefaultBackupDirectory();
    Task<BackupMetadataDto> CreateBackupAsync(CreateBackupRequestDto request);
    Task<IReadOnlyList<BackupMetadataDto>> GetBackupHistoryAsync(string? backupFolder = null);
    Task<RestoreResultDto> RestoreBackupAsync(RestoreBackupRequestDto request);
    Task<RestoreResultDto> RollbackFromSafetySnapshotAsync(string safetySnapshotPath, string restoredBy = "Owner", string? password = null);
    Task<RestoreValidationResultDto> VerifyBackupIntegrityAsync(string backupFilePath, string? password = null);
    Task<bool> DeleteBackupAsync(string backupFilePath, string deletedBy, bool isConfirmed);
    Task<int> EnforceRetentionPolicyAsync(string backupFolder, int retentionCount);
}
