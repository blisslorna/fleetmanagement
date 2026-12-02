using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Enums;

namespace FleetLedger.Web.Controllers.Api;

[ApiController]
[Route("api/[controller]")]
public class BackupController(IBackupService backupService, ISettingsService settingsService) : ControllerBase
{
    private readonly IBackupService _backupService = backupService;
    private readonly ISettingsService _settingsService = settingsService;

    [HttpGet("history")]
    public async Task<IActionResult> GetHistory()
    {
        var settings = await _settingsService.GetAllSettingsAsync();
        string dir = string.IsNullOrWhiteSpace(settings.BackupDirectory)
            ? _backupService.GetDefaultBackupDirectory()
            : settings.BackupDirectory;

        var history = await _backupService.GetBackupHistoryAsync(dir);
        return Ok(history);
    }

    [HttpPost("create")]
    public async Task<IActionResult> CreateBackup([FromBody] CreateBackupRequest? request)
    {
        var settings = await _settingsService.GetAllSettingsAsync();
        string dir = string.IsNullOrWhiteSpace(settings.BackupDirectory)
            ? _backupService.GetDefaultBackupDirectory()
            : settings.BackupDirectory;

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
            return Ok(new { success = true, backup = metadata });
        }
        catch (Exception ex)
        {
            return BadRequest(new { success = false, message = ex.Message });
        }
    }

    [HttpPost("restore")]
    public async Task<IActionResult> RestoreBackup([FromBody] RestoreBackupRequestDto request)
    {
        if (string.IsNullOrWhiteSpace(request.BackupFilePath) || !System.IO.File.Exists(request.BackupFilePath))
        {
            return BadRequest(new { success = false, message = "Specified backup file does not exist on the server." });
        }

        request.RestoredBy = User.Identity?.Name ?? "Owner";
        request.CreateSafetySnapshot = true; // ALWAYS enforce verified safety snapshot before live mutation

        try
        {
            var result = await _backupService.RestoreBackupAsync(request);
            return Ok(result);
        }
        catch (Exception ex)
        {
            return BadRequest(new { success = false, message = ex.Message });
        }
    }

    [HttpGet("download")]
    public IActionResult DownloadBackup([FromQuery] string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !System.IO.File.Exists(filePath))
        {
            return NotFound(new { message = "Backup archive not found." });
        }

        string fileName = Path.GetFileName(filePath);
        var bytes = System.IO.File.ReadAllBytes(filePath);
        return File(bytes, "application/octet-stream", fileName);
    }
}

public class CreateBackupRequest
{
    public string? CustomFileName { get; set; }
}
