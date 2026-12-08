using System;
using System.Collections.Generic;
using FleetLedger.Domain.Enums;

namespace FleetLedger.Application.DTOs;

public class CreateBackupRequestDto
{
    public string? BackupDirectory { get; set; }
    public string? CustomFileName { get; set; }
    public string? EncryptionPassword { get; set; }
    public BackupType BackupType { get; set; } = BackupType.FullManual;
    public string CreatedBy { get; set; } = "Owner";
}

public class BackupMetadataDto
{
    public string FileName { get; set; } = string.Empty;
    public string FullPath { get; set; } = string.Empty;
    public long FileSizeBytes { get; set; }
    public string FormattedSize { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; }
    public DateTime CreatedAtEat { get; set; }
    public BackupType BackupType { get; set; }
    public string SnapshotCategory { get; set; } = "Manual";
    public bool IsEncrypted { get; set; }
    public bool IsSafetySnapshot { get; set; }
    /// <summary>Owner-pinned archive (excluded from automatic retention pruning).</summary>
    public bool IsPinned { get; set; }
    /// <summary>True for PreRestoreSafety snapshots and Owner-pinned archives; never auto-pruned.</summary>
    public bool IsProtected { get; set; }
    public string RelativePath { get; set; } = string.Empty;
    public bool FileExists { get; set; } = true;
    public int SchemaVersion { get; set; }
    public int TableCount { get; set; }
    public string ChecksumSha256 { get; set; } = string.Empty;
    public string ApplicationVersion { get; set; } = string.Empty;
}

public class BackupManifestDto
{
    public string ApplicationVersion { get; set; } = "1.0.0";
    public string BuildNumber { get; set; } = "2026.09.22";
    public int SchemaVersion { get; set; } = 1;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public string CreatedBy { get; set; } = "Owner";
    public string DatabaseName { get; set; } = "fleetledgerdb";
    public BackupType BackupType { get; set; } = BackupType.FullManual;
    public string DatabaseEngine { get; set; } = "MySQL";
    public string DatabaseEngineVersion { get; set; } = "8.0+";
    public int TableCount { get; set; }
    public string PayloadSha256 { get; set; } = string.Empty;
}

public class RestoreBackupRequestDto
{
    public string BackupFilePath { get; set; } = string.Empty;
    public string? FileName { get; set; }
    public string? ConfirmationPhrase { get; set; }
    public string? DecryptionPassword { get; set; }
    public bool CreateSafetySnapshot { get; set; } = true;
    public string RestoredBy { get; set; } = "Owner";
}

public class RestoreValidationResultDto
{
    public bool IsValid { get; set; }
    public List<string> ValidationErrors { get; set; } = [];
    public List<string> ValidationWarnings { get; set; } = [];
    public int TablesVerified { get; set; }
    public bool SchemaVersionMatched { get; set; }
    public bool ReferentialIntegrityPassed { get; set; }
    public bool FinancialLedgerInvariantsPassed { get; set; }
}

public class RestoreResultDto
{
    public bool Success { get; set; }
    public string Message { get; set; } = string.Empty;
    public long DurationMs { get; set; }
    public int TablesRestored { get; set; }
    public string? SafetySnapshotPath { get; set; }
    public string? SafetySnapshotFileName { get; set; }
    public RestoreValidationResultDto? Validation { get; set; }
}

public class BackupPruneResultDto
{
    public int PrunedCount { get; set; }
    public List<string> PrunedFileNames { get; set; } = [];
    public long ReclaimedBytes { get; set; }
    public int RetentionCount { get; set; }
    public string? SkippedReason { get; set; }
}

public class BackupProtectionToggleResultDto
{
    public bool Success { get; set; }
    public string Message { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public bool Before { get; set; }
    public bool After { get; set; }
}

public class BackupDeletionResultDto
{
    public bool Success { get; set; }
    /// <summary>NotFound | SoleBackup | ConfirmationRequired | IoError (null on success).</summary>
    public string? ErrorCode { get; set; }
    public string Message { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public string SnapshotType { get; set; } = string.Empty;
    public bool WasProtected { get; set; }
}

public class StartupBackupExecutionResultDto
{
    public bool Triggered { get; set; }
    public string Reason { get; set; } = string.Empty;
    public BackupMetadataDto? CreatedBackup { get; set; }
    public DateTime? LastAutomatedBackupUtc { get; set; }
}
