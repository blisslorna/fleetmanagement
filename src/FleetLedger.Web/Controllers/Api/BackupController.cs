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
    public async Task<IActionResult> GetHistory()
    {
        if (!HasBackupPermission())
            return StatusCode(403, new { success = false, message = "Only the Owner can view server backups." });

        var settings = await _settingsService.GetAllSettingsAsync();
        string dir = ResolveBackupDir(settings);

        var history = await _backupService.GetBackupHistoryAsync(dir);
        return Ok(history.Select(b => new
        {
            b.FileName,
            b.CreatedAtUtc,
            b.FormattedSize,
            b.BackupType,
            b.IsSafetySnapshot
        }));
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
            CustomFileName = request?.CustomFileName,
            EncryptionPassword = encPass
        };

        try
        {
            var metadata = await _backupService.CreateBackupAsync(dto);
            await _backupService.EnforceRetentionPolicyAsync(dir, settings.BackupRetentionCount);
            return Ok(new
            {
                success = true,
                backup = new
                {
                    metadata.FileName,
                    metadata.CreatedAtUtc,
                    metadata.FormattedSize,
                    metadata.BackupType,
                    metadata.IsSafetySnapshot
                }
            });
        }
        catch (Exception ex)
        {
            return BadRequest(new { success = false, message = ex.Message });
        }
    }

    [HttpPost("restore")]
    public async Task<IActionResult> RestoreBackup([FromBody] RestoreBackupRequestDto request)
    {
        if (!HasBackupPermission())
            return StatusCode(403, new { success = false, message = "Only the Owner can restore server backups." });

        if (!string.Equals(request.ConfirmationPhrase?.Trim(), "RESTORE", StringComparison.OrdinalIgnoreCase))
        {
            return BadRequest(new
            {
                success = false,
                message = "Typed confirmation 'RESTORE' is required before restoring a live database backup."
            });
        }

        var settings = await _settingsService.GetAllSettingsAsync();
        if (!TryResolveBackupFile(settings, request.FileName, request.BackupFilePath, out string resolvedPath) ||
            !System.IO.File.Exists(resolvedPath))
        {
            return BadRequest(new { success = false, message = "Specified backup archive was not found in the server backup directory." });
        }

        string actor = User.Identity?.Name ?? "Owner";
        request.BackupFilePath = resolvedPath;
        request.RestoredBy = actor;
        request.CreateSafetySnapshot = true; // ALWAYS enforce verified safety snapshot before live mutation
        if (string.IsNullOrWhiteSpace(request.DecryptionPassword) && settings.EnableBackupEncryption)
        {
            request.DecryptionPassword = await _settingsService.GetStoredBackupPasswordAsync();
        }

        try
        {
            var result = await _backupService.RestoreBackupAsync(request);
            if (_auditService != null)
            {
                await _auditService.LogAsync(
                    "BackupRestored",
                    "Backup",
                    Path.GetFileName(resolvedPath),
                    null,
                    result.SafetySnapshotPath != null ? Path.GetFileName(result.SafetySnapshotPath) : null,
                    $"CRITICAL: Owner restored database from backup archive '{Path.GetFileName(resolvedPath)}' with pre-restore safety snapshot.",
                    actor);
            }
            return Ok(new
            {
                result.Success,
                result.Message,
                result.TablesRestored,
                result.DurationMs,
                SafetySnapshotCreated = !string.IsNullOrWhiteSpace(result.SafetySnapshotPath)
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
        return File(bytes, "application/octet-stream", safeDownloadName);
    }
}

public class CreateBackupRequest
{
    public string? CustomFileName { get; set; }
}
