using System;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using FleetLedger.Application.Common;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Enums;
using FleetLedger.Web.Security;

namespace FleetLedger.Web.Controllers.Api;

[ApiController]
[Authorize(Roles = "Owner")]
[RequirePermission("admin.backups")]
[Route("api/[controller]")]
[Route("api/backups")]
public class BackupController(
    IBackupService backupService,
    ISettingsService settingsService,
    IAuditService? auditService = null,
    IWebHostEnvironment? webHostEnvironment = null) : ControllerBase
{
    private readonly IBackupService _backupService = backupService;
    private readonly ISettingsService _settingsService = settingsService;
    private readonly IAuditService? _auditService = auditService;
    private readonly IWebHostEnvironment? _webHostEnvironment = webHostEnvironment;

    private bool HasBackupPermission()
    {
        var role = User?.FindFirstValue(ClaimTypes.Role);
        return !string.IsNullOrWhiteSpace(role) && RolePermissions.CanManageBackups(role);
    }

    private string ResolveBackupDir(SystemSettingsGroupDto settings)
    {
        string defaultDir = _backupService.GetDefaultBackupDirectory();
        string candidate = string.IsNullOrWhiteSpace(settings.BackupDirectory)
            ? defaultDir
            : settings.BackupDirectory;

        string fullCandidate = Path.GetFullPath(candidate);
        string? webRoot = _webHostEnvironment?.WebRootPath;
        if (!string.IsNullOrWhiteSpace(webRoot))
        {
            string fullWebRoot = Path.GetFullPath(webRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string checkCandidate = fullCandidate.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (checkCandidate.StartsWith(fullWebRoot, StringComparison.OrdinalIgnoreCase))
                return defaultDir;
        }

        return fullCandidate;
    }

    private static string EnsureTrailingSeparator(string path)
        => Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;

    private bool TryResolveBackupFile(SystemSettingsGroupDto settings, string? fileName, string? filePath, out string resolvedPath)
    {
        resolvedPath = string.Empty;
        string primaryDir = ResolveBackupDir(settings);
        string defaultDir = _backupService.GetDefaultBackupDirectory();
        string allowedRoot = EnsureTrailingSeparator(primaryDir);
        string defaultRoot = EnsureTrailingSeparator(defaultDir);

        string candidate;
        if (!string.IsNullOrWhiteSpace(fileName))
        {
            string safeName = Path.GetFileName(fileName.Trim());
            if (string.IsNullOrWhiteSpace(safeName)) return false;
            candidate = Path.Combine(primaryDir, safeName);
            if (!System.IO.File.Exists(candidate))
            {
                string fallback = Path.Combine(defaultDir, safeName);
                if (System.IO.File.Exists(fallback)) candidate = fallback;
            }
        }
        else if (!string.IsNullOrWhiteSpace(filePath))
        {
            candidate = filePath.Trim();
        }
        else
        {
            return false;
        }

        string fullResolved = Path.GetFullPath(candidate);
        bool inAllowedDir = fullResolved.StartsWith(allowedRoot, StringComparison.OrdinalIgnoreCase)
            || fullResolved.StartsWith(defaultRoot, StringComparison.OrdinalIgnoreCase);

        if (!inAllowedDir) return false;
        resolvedPath = fullResolved;
        return true;
    }

    [HttpGet("history")]
    public async Task<IActionResult> GetHistory([FromQuery] string? category = null, [FromQuery] string? search = null)
    {
        if (!HasBackupPermission())
            return StatusCode(403, new { success = false, message = "Only the Owner can view server backups." });

        var settings = await _settingsService.GetAllSettingsAsync();
        string dir = ResolveBackupDir(settings);

        var history = await _backupService.GetBackupHistoryAsync(dir);
        IEnumerable<BackupMetadataDto> filtered = history;

        if (!string.IsNullOrWhiteSpace(category) && !string.Equals(category.Trim(), "All", StringComparison.OrdinalIgnoreCase))
        {
            string cat = category.Trim();
            filtered = filtered.Where(b =>
                string.Equals(b.SnapshotCategory, cat, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(b.BackupType.ToString(), cat, StringComparison.OrdinalIgnoreCase) ||
                (string.Equals(cat, "SafetySnapshots", StringComparison.OrdinalIgnoreCase) && b.IsSafetySnapshot));
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            string q = search.Trim();
            filtered = filtered.Where(b => b.FileName.Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        return Ok(filtered.Select(b => new
        {
            b.FileName,
            b.CreatedAtUtc,
            CreatedAtEat = b.CreatedAtEat == default ? DateTime.SpecifyKind(b.CreatedAtUtc, DateTimeKind.Utc).AddHours(3) : b.CreatedAtEat,
            b.FileSizeBytes,
            FormattedSize = !b.FileExists ? "File missing" : (!string.IsNullOrWhiteSpace(b.FormattedSize) ? b.FormattedSize : FormatBytesFallback(b.FileSizeBytes)),
            b.FileExists,
            b.BackupType,
            SnapshotCategory = string.IsNullOrWhiteSpace(b.SnapshotCategory) ? "Manual" : b.SnapshotCategory,
            SnapshotType = string.IsNullOrWhiteSpace(b.SnapshotCategory) ? "Manual" : b.SnapshotCategory,
            SizeBytes = b.FileSizeBytes,
            RelativePath = string.IsNullOrWhiteSpace(b.RelativePath) ? b.FileName : b.RelativePath,
            b.IsEncrypted,
            b.IsSafetySnapshot,
            b.IsPinned,
            b.IsProtected
        }));
    }

    private static string FormatBytesFallback(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{(bytes / 1024.0):F1} KB";
        return $"{(bytes / (1024.0 * 1024.0)):F2} MB";
    }

    [HttpPost("create")]
    public async Task<IActionResult> CreateBackup(
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] CreateBackupRequest? request = null)
    {
        if (!HasBackupPermission())
            return StatusCode(403, new { success = false, message = "Only the Owner can create server backups." });

        var settings = await _settingsService.GetAllSettingsAsync();
        string dir = ResolveBackupDir(settings);

        string? encPass = settings.EnableBackupEncryption
            ? await _settingsService.GetStoredBackupPasswordAsync()
            : null;

        string user = User.Identity?.Name ?? "Owner";

        var dto = new CreateBackupRequestDto
        {
            BackupDirectory = dir,
            BackupType = BackupType.FullManual,
            CreatedBy = user,
            CustomFileName = string.IsNullOrWhiteSpace(request?.CustomFileName) ? null : Path.GetFileName(request.CustomFileName.Trim()),
            EncryptionPassword = encPass
        };

        BackupMetadataDto metadata;
        try
        {
            metadata = await _backupService.CreateBackupAsync(dto);
        }
        catch (Exception ex)
        {
            // Backup failed: existing recovery points are left untouched (no retention pruning).
            return BadRequest(new { success = false, message = ex.Message, prunedCount = 0 });
        }

        BackupPruneResultDto prune;
        try
        {
            prune = await _backupService.PruneExcessBackupsAsync(dir, settings.BackupRetentionCount, metadata.FileName);
        }
        catch (Exception ex)
        {
            prune = new BackupPruneResultDto { RetentionCount = settings.BackupRetentionCount, SkippedReason = $"Retention pruning error: {ex.Message}" };
        }

        return Ok(new
        {
            success = true,
            backup = new
            {
                metadata.FileName,
                metadata.CreatedAtUtc,
                metadata.CreatedAtEat,
                metadata.FileSizeBytes,
                metadata.FormattedSize,
                metadata.FileExists,
                metadata.BackupType,
                metadata.SnapshotCategory,
                metadata.IsEncrypted,
                metadata.IsSafetySnapshot,
                metadata.IsProtected
            },
            prunedCount = prune.PrunedCount,
            prunedFileNames = prune.PrunedFileNames,
            retentionCount = prune.RetentionCount,
            pruneSkippedReason = prune.SkippedReason
        });
    }

    private string ActorName => User?.Identity?.Name ?? "Owner";
    private string? ActorUserId => User?.FindFirstValue(ClaimTypes.NameIdentifier);
    private string? ClientIp => HttpContext?.Connection?.RemoteIpAddress?.ToString();

    [HttpPost("{id}/toggle-protect")]
    public async Task<IActionResult> ToggleProtect(string id)
    {
        if (!HasBackupPermission())
            return StatusCode(403, new { success = false, message = "Only the Owner can pin or unpin server backups." });

        var settings = await _settingsService.GetAllSettingsAsync();
        string dir = ResolveBackupDir(settings);
        string safeName = Path.GetFileName(id ?? string.Empty);
        if (string.IsNullOrWhiteSpace(safeName) || !safeName.EndsWith(".flb", StringComparison.OrdinalIgnoreCase))
            return BadRequest(new { success = false, message = "Invalid backup archive identifier." });

        var result = await _backupService.ToggleBackupProtectionAsync(dir, safeName);
        if (!result.Success)
        {
            return string.Equals(result.Message, "Backup archive not found.", StringComparison.Ordinal)
                ? NotFound(new { success = false, message = result.Message })
                : BadRequest(new { success = false, message = result.Message, isProtected = result.After });
        }

        if (_auditService != null)
        {
            string metadataJson = System.Text.Json.JsonSerializer.Serialize(new
            {
                FileName = result.FileName,
                IsProtectedBefore = result.Before,
                IsProtectedAfter = result.After,
                UserId = ActorUserId,
                UserName = ActorName,
                ClientIpAddress = ClientIp
            });
            await _auditService.LogAsync(
                "BackupProtectionToggled",
                "Backup",
                result.FileName,
                result.Before ? "Protected" : "Unprotected",
                result.After ? "Protected" : "Unprotected",
                $"{ActorName} {(result.After ? "pinned" : "unpinned")} backup '{result.FileName}' (IsProtected {result.Before} -> {result.After}).",
                ActorName,
                metadataJson);
        }

        return Ok(new { success = true, message = result.Message, fileName = result.FileName, isProtected = result.After });
    }

    [HttpDelete("{id}")]
    public async Task<IActionResult> DeleteBackup(string id, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] DeleteBackupRequest? request = null)
    {
        if (!HasBackupPermission())
            return StatusCode(403, new { success = false, message = "Only the Owner can delete server backups." });

        var settings = await _settingsService.GetAllSettingsAsync();
        string dir = ResolveBackupDir(settings);
        string safeName = Path.GetFileName(id ?? string.Empty);
        if (string.IsNullOrWhiteSpace(safeName) || !safeName.EndsWith(".flb", StringComparison.OrdinalIgnoreCase))
            return BadRequest(new { success = false, message = "Invalid backup archive identifier." });

        var result = await _backupService.DeleteBackupArchiveAsync(dir, safeName, request?.ConfirmationPhrase);
        if (!result.Success)
        {
            object body = new { success = false, message = result.Message, errorCode = result.ErrorCode, wasProtected = result.WasProtected };
            return result.ErrorCode switch
            {
                "NotFound" => NotFound(body),
                "SoleBackup" => Conflict(body),
                _ => BadRequest(body)
            };
        }

        if (_auditService != null)
        {
            string metadataJson = System.Text.Json.JsonSerializer.Serialize(new
            {
                FileName = result.FileName,
                SizeBytes = result.SizeBytes,
                SnapshotType = result.SnapshotType,
                WasProtected = result.WasProtected,
                UserId = ActorUserId,
                UserName = ActorName,
                ClientIpAddress = ClientIp
            });
            await _auditService.LogAsync(
                "BackupDeleted",
                "Backup",
                result.FileName,
                FormatBytesFallback(result.SizeBytes),
                null,
                $"{ActorName} deleted {result.SnapshotType} backup '{result.FileName}' ({FormatBytesFallback(result.SizeBytes)}, WasProtected={result.WasProtected}) from {ClientIp ?? "unknown IP"}.",
                ActorName,
                metadataJson);
        }

        return Ok(new { success = true, message = result.Message, fileName = result.FileName });
    }

    [HttpPost("restore")]
    public async Task<IActionResult> RestoreBackup([FromBody] RestoreBackupRequestDto request)
    {
        if (!HasBackupPermission())
            return StatusCode(403, new { success = false, message = "Only the Owner can restore server backups." });

        // Reject wrong confirmation before touching any service or file system state
        string requestedName = Path.GetFileName((request.FileName ?? request.BackupFilePath ?? string.Empty).Trim());
        string earlyPhrase = request.ConfirmationPhrase?.Trim() ?? string.Empty;
        bool earlyKeyword = string.Equals(earlyPhrase, "RESTORE", StringComparison.OrdinalIgnoreCase);
        bool earlyFilename = !string.IsNullOrEmpty(requestedName) && string.Equals(earlyPhrase, requestedName, StringComparison.Ordinal);
        if (!earlyKeyword && !earlyFilename)
        {
            return BadRequest(new
            {
                success = false,
                message = "Typed confirmation 'RESTORE' or the exact archive filename is required before restoring a live database backup."
            });
        }

        var settings = await _settingsService.GetAllSettingsAsync();
        if (!TryResolveBackupFile(settings, request.FileName, request.BackupFilePath, out string resolvedPath) ||
            !System.IO.File.Exists(resolvedPath))
        {
            return BadRequest(new { success = false, message = "Specified backup archive was not found in the server backup directory." });
        }

        string targetFileName = Path.GetFileName(resolvedPath);
        string typedPhrase = request.ConfirmationPhrase?.Trim() ?? string.Empty;
        bool confirmedByKeyword = string.Equals(typedPhrase, "RESTORE", StringComparison.OrdinalIgnoreCase);
        bool confirmedByFilename = string.Equals(typedPhrase, targetFileName, StringComparison.Ordinal);

        if (!confirmedByKeyword && !confirmedByFilename)
        {
            return BadRequest(new
            {
                success = false,
                message = $"Typed confirmation 'RESTORE' or exact filename '{targetFileName}' is required before restoring a live database backup."
            });
        }

        string actor = User.Identity?.Name ?? "Owner";
        request.BackupFilePath = resolvedPath;
        request.RestoredBy = actor;
        request.CreateSafetySnapshot = true; // ALWAYS enforce verified safety snapshot before live mutation
        if (string.IsNullOrWhiteSpace(request.DecryptionPassword) &&
            (settings.EnableBackupEncryption || settings.HasStoredBackupCredential))
        {
            request.DecryptionPassword = await _settingsService.GetStoredBackupPasswordAsync();
        }

        try
        {
            var result = await _backupService.RestoreBackupAsync(request);
            string? safetyFileName = result.SafetySnapshotFileName ?? (result.SafetySnapshotPath != null ? Path.GetFileName(result.SafetySnapshotPath) : null);
            if (_auditService != null)
            {
                await _auditService.LogAsync(
                    "BackupRestored",
                    "Backup",
                    targetFileName,
                    null,
                    safetyFileName,
                    $"CRITICAL: Owner restored database from backup archive '{targetFileName}' with pre-restore safety snapshot '{safetyFileName ?? "none"}'.",
                    actor);
            }
            return Ok(new
            {
                result.Success,
                result.Message,
                result.TablesRestored,
                result.DurationMs,
                SafetySnapshotCreated = !string.IsNullOrWhiteSpace(result.SafetySnapshotPath),
                SafetySnapshotFileName = safetyFileName
            });
        }
        catch (Exception ex)
        {
            return BadRequest(new { success = false, message = ex.Message });
        }
    }

    [HttpGet("download")]
    public async Task<IActionResult> DownloadBackup([FromQuery] string? filePath = null, [FromQuery] string? fileName = null)
    {
        if (!HasBackupPermission())
            return StatusCode(403, new { success = false, message = "Only the Owner can download server backups." });

        var settings = await _settingsService.GetAllSettingsAsync();
        if (!TryResolveBackupFile(settings, fileName, filePath, out string fullResolved))
        {
            return StatusCode(403, new { message = "Access to paths outside the server backup directory is forbidden." });
        }

        if (!System.IO.File.Exists(fullResolved))
        {
            return NotFound(new { message = "Backup archive not found." });
        }

        string safeDownloadName = Path.GetFileName(fullResolved);
        var bytes = await System.IO.File.ReadAllBytesAsync(fullResolved);
        if (_auditService != null)
        {
            string actor = User.Identity?.Name ?? "Owner";
            await _auditService.LogAsync(
                "BackupDownloaded",
                "Backup",
                safeDownloadName,
                null,
                FormatBytesFallback(bytes.Length),
                $"Owner downloaded backup archive '{safeDownloadName}'.",
                actor);
        }
        return File(bytes, "application/octet-stream", safeDownloadName);
    }
}

public class CreateBackupRequest
{
    public string? CustomFileName { get; set; }
}

public class DeleteBackupRequest
{
    public string? ConfirmationPhrase { get; set; }
}
