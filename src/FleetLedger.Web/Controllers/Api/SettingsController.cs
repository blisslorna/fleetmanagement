using System;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using FleetLedger.Application.Common;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Web.Security;

namespace FleetLedger.Web.Controllers.Api;

[ApiController]
[Authorize]
[Route("api/[controller]")]
public class SettingsController(ISettingsService settingsService) : ControllerBase
{
    private readonly ISettingsService _settingsService = settingsService;

    [HttpGet]
    [RequirePermission("admin.settings_view", "admin.settings")]
    public async Task<IActionResult> GetSettings()
    {
        var settings = await _settingsService.GetAllSettingsAsync();
        settings.BackupDirectory = string.IsNullOrWhiteSpace(settings.BackupDirectory)
            ? "Server Default (Protected)"
            : "Configured (Protected)";
        return Ok(settings);
    }

    [Authorize(Roles = "Owner,Admin")]
    [RequirePermission("admin.settings")]
    [HttpPost]
    public async Task<IActionResult> SaveSettings([FromBody] SystemSettingsGroupDto dto)
    {
        string user = User.Identity?.Name ?? "Owner";
        string? role = User.FindFirstValue(ClaimTypes.Role);
        var current = await _settingsService.GetAllSettingsAsync();

        // Keep raw server directory paths & backup encryption controls Owner-managed and never overwrite from masked UI strings
        dto.BackupDirectory = current.BackupDirectory;
        if (!RolePermissions.CanManageBackups(role))
        {
            dto.AutoBackupSchedule = current.AutoBackupSchedule;
            dto.EnableBackupEncryption = current.EnableBackupEncryption;
            dto.BackupRetentionCount = current.BackupRetentionCount;
        }

        await _settingsService.SaveSettingsAsync(dto, user);
        return Ok(new { success = true });
    }

    [Authorize(Roles = "Owner")]
    [RequirePermission("admin.backups")]
    [HttpPost("backup-password")]
    public async Task<IActionResult> SaveBackupPassword([FromBody] SetBackupPasswordRequestDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.Password) || dto.Password.Length < 6)
            return BadRequest(new { success = false, message = "Backup passphrase must be at least 6 characters." });

        if (!string.IsNullOrEmpty(dto.ConfirmPassword) && dto.Password != dto.ConfirmPassword)
            return BadRequest(new { success = false, message = "Backup passphrase confirmation does not match." });

        bool saved = await _settingsService.SetLocalBackupPasswordAsync(dto.Password);
        return saved
            ? Ok(new { success = true, hasStoredBackupCredential = true, message = "Backup encryption passphrase saved with DPAPI protection." })
            : BadRequest(new { success = false, message = "Unable to store backup passphrase." });
    }

    [Authorize(Roles = "Owner")]
    [RequirePermission("admin.backups")]
    [HttpDelete("backup-password")]
    public async Task<IActionResult> ClearBackupPassword()
    {
        await _settingsService.ClearLocalBackupPasswordAsync();
        return Ok(new { success = true, hasStoredBackupCredential = false, message = "Backup encryption passphrase cleared." });
    }
}
