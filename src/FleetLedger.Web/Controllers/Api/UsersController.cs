using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Application.Common;
using FleetLedger.Domain.Entities;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Infrastructure.Security;

namespace FleetLedger.Web.Controllers.Api;

[ApiController]
[Route("api/[controller]")]
[Authorize]
public class UsersController(
    FleetLedgerDbContext dbContext,
    IPasswordHasher passwordHasher,
    IAuditService auditService) : ControllerBase
{
    private readonly FleetLedgerDbContext _dbContext = dbContext;
    private readonly IPasswordHasher _passwordHasher = passwordHasher;
    private readonly IAuditService _auditService = auditService;
    private static bool _matrixHydrated;

    private async Task EnsureMatrixHydratedAsync()
    {
        if (_matrixHydrated) return;
        var setting = await _dbContext.SystemSettings
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.SettingKey == RolePermissions.MatrixSettingKey);
        if (setting != null && !string.IsNullOrWhiteSpace(setting.SettingValue))
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, bool>>>(setting.SettingValue);
                RolePermissions.ApplyCustomMatrix(parsed);
            }
            catch
            {
                // Ignore malformed JSON and retain defaults
            }
        }
        _matrixHydrated = true;
    }

    [HttpGet("permissions-matrix")]
    public async Task<IActionResult> GetPermissionsMatrix()
    {
        await EnsureMatrixHydratedAsync();
        string? callerRole = User.FindFirstValue(ClaimTypes.Role) ?? RolePermissions.Owner;
        var hasCustom = await _dbContext.SystemSettings
            .AsNoTracking()
            .AnyAsync(s => s.SettingKey == RolePermissions.MatrixSettingKey);

        return Ok(new
        {
            success = true,
            canEdit = RolePermissions.CanDelegateRoles(callerRole),
            isCustomized = hasCustom,
            roles = RolePermissions.AllRoles,
            matrix = RolePermissions.GetMatrix()
        });
    }

    [HttpPut("permissions-matrix")]
    public async Task<IActionResult> SavePermissionsMatrix([FromBody] Dictionary<string, Dictionary<string, bool>>? grants)
    {
        await EnsureMatrixHydratedAsync();
        string? callerRole = User.FindFirstValue(ClaimTypes.Role);
        if (!RolePermissions.CanDelegateRoles(callerRole))
        {
            return StatusCode(403, new { success = false, message = "Only the Owner can modify role permissions." });
        }

        if (grants == null || grants.Count == 0)
        {
            return BadRequest(new { success = false, message = "Permissions matrix payload is required." });
        }

        RolePermissions.ApplyCustomMatrix(grants);
        string json = JsonSerializer.Serialize(RolePermissions.GetGrantsDictionary());

        var setting = await _dbContext.SystemSettings
            .FirstOrDefaultAsync(s => s.SettingKey == RolePermissions.MatrixSettingKey);

        if (setting == null)
        {
            _dbContext.SystemSettings.Add(new SystemSetting
            {
                SettingKey = RolePermissions.MatrixSettingKey,
                SettingValue = json,
                UpdatedAt = DateTime.UtcNow
            });
        }
        else
        {
            setting.SettingValue = json;
            setting.UpdatedAt = DateTime.UtcNow;
        }

        await _dbContext.SaveChangesAsync();
        _matrixHydrated = true;

        await _auditService.LogAsync(
            "RolePermissionsUpdated",
            "RolePermissions",
            "Matrix",
            null,
            "CustomMatrix",
            "Role permissions matrix updated by Owner.",
            User.Identity?.Name ?? "Owner");

        return Ok(new
        {
            success = true,
            isCustomized = true,
            message = "Role permissions matrix saved and applied.",
            matrix = RolePermissions.GetMatrix()
        });
    }

    [HttpPost("permissions-matrix/reset")]
    public async Task<IActionResult> ResetPermissionsMatrix()
    {
        await EnsureMatrixHydratedAsync();
        string? callerRole = User.FindFirstValue(ClaimTypes.Role);
        if (!RolePermissions.CanDelegateRoles(callerRole))
        {
            return StatusCode(403, new { success = false, message = "Only the Owner can reset role permissions." });
        }

        var setting = await _dbContext.SystemSettings
            .FirstOrDefaultAsync(s => s.SettingKey == RolePermissions.MatrixSettingKey);

        if (setting != null)
        {
            _dbContext.SystemSettings.Remove(setting);
            await _dbContext.SaveChangesAsync();
        }

        RolePermissions.ResetToDefaults();
        _matrixHydrated = true;

        await _auditService.LogAsync(
            "RolePermissionsReset",
            "RolePermissions",
            "Matrix",
            "CustomMatrix",
            "DefaultMatrix",
            "Role permissions matrix reset to system defaults.",
            User.Identity?.Name ?? "Owner");

        return Ok(new
        {
            success = true,
            isCustomized = false,
            message = "Role permissions reset to default boundaries.",
            matrix = RolePermissions.GetMatrix()
        });
    }

    [HttpGet]
    public async Task<IActionResult> GetUsers()
    {
        await EnsureMatrixHydratedAsync();
        string? callerRole = User.FindFirstValue(ClaimTypes.Role);
        if (!RolePermissions.CanManageUsers(callerRole))
            return StatusCode(403, new { success = false, message = "You do not have permission to view or manage users." });

        var users = await _dbContext.Owners
            .OrderBy(u => u.FullName)
            .Select(u => new OwnerDto(u.Id, u.Username, u.FullName, u.Email, u.PhoneNumber, u.Role, u.LastLoginAt))
            .ToListAsync();
        
        return Ok(users);
    }

    [HttpPost]
    public async Task<IActionResult> CreateUser([FromBody] CreateUserDto dto)
    {
        await EnsureMatrixHydratedAsync();
        string? callerRole = User.FindFirstValue(ClaimTypes.Role);
        if (!RolePermissions.CanManageUsers(callerRole))
            return StatusCode(403, new { success = false, message = "You do not have permission to create users." });

        if (await _dbContext.Owners.AnyAsync(o => o.Username == dto.Username.Trim()))
            return BadRequest(new { success = false, message = "Username already exists." });

        string generatedPassword = GenerateRandomPassword();
        string passwordHash = _passwordHasher.HashPassword(generatedPassword, out string salt);

        string requestedRole = dto.Role ?? RolePermissions.Viewer;

        if (requestedRole.Equals(RolePermissions.Owner, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(callerRole, RolePermissions.Owner, StringComparison.OrdinalIgnoreCase))
        {
            return StatusCode(403, new { success = false, message = "Only an Owner can provision another Owner account." });
        }

        var user = new Owner
        {
            Username = dto.Username.Trim(),
            PasswordHash = passwordHash,
            PasswordSalt = salt,
            FullName = dto.FullName.Trim(),
            Email = dto.Email?.Trim(),
            PhoneNumber = dto.PhoneNumber?.Trim(),
            Role = requestedRole
        };

        _dbContext.Owners.Add(user);
        await _dbContext.SaveChangesAsync();

        await _auditService.LogAsync("UserCreated", "Owner", user.Id.ToString(), null, user.Username, $"User '{user.Username}' created with role '{user.Role}'.", User.Identity?.Name ?? "System");

        Console.WriteLine($"[SIMULATED EMAIL] New user created. Username: {user.Username}, Password: {generatedPassword}, Email: {user.Email}");

        return Ok(new { success = true, message = "User created successfully. Password sent to email." });
    }

    [HttpPut("{id}/role")]
    public async Task<IActionResult> UpdateRole(int id, [FromBody] UpdateUserRoleDto dto)
    {
        string? callerRole = User.FindFirstValue(ClaimTypes.Role);
        if (!RolePermissions.CanDelegateRoles(callerRole))
        {
            return StatusCode(403, new { success = false, message = "Only the Owner can modify user roles." });
        }

        if (!RolePermissions.IsValidRole(dto.Role))
        {
            return BadRequest(new { success = false, message = $"Invalid role specified: '{dto.Role}'." });
        }

        var user = await _dbContext.Owners.FindAsync(id);
        if (user == null) return NotFound(new { success = false, message = "User not found." });

        if (user.Role == RolePermissions.Owner && dto.Role != RolePermissions.Owner)
        {
            // Ensure there is at least one other owner before demoting
            if (await _dbContext.Owners.CountAsync(o => o.Role == RolePermissions.Owner) <= 1)
                return BadRequest(new { success = false, message = "Cannot demote the only Owner." });
        }

        string oldRole = user.Role;
        user.Role = dto.Role;
        await _dbContext.SaveChangesAsync();

        await _auditService.LogAsync("RoleUpdated", "Owner", user.Id.ToString(), oldRole, user.Role, $"Role updated for '{user.Username}'.", User.Identity?.Name ?? "System");

        return Ok(new { success = true, message = "Role updated successfully." });
    }

    [HttpDelete("{id}")]
    public async Task<IActionResult> DeleteUser(int id)
    {
        await EnsureMatrixHydratedAsync();
        string? callerRole = User.FindFirstValue(ClaimTypes.Role);
        if (!RolePermissions.CanManageUsers(callerRole))
            return StatusCode(403, new { success = false, message = "You do not have permission to delete users." });

        var user = await _dbContext.Owners.FindAsync(id);
        if (user == null) return NotFound(new { success = false, message = "User not found." });

        if (user.Role == "Owner")
        {
            if (await _dbContext.Owners.CountAsync(o => o.Role == "Owner") <= 1)
                return BadRequest(new { success = false, message = "Cannot delete the only Owner." });
        }

        _dbContext.Owners.Remove(user);
        await _dbContext.SaveChangesAsync();

        await _auditService.LogAsync("UserDeleted", "Owner", user.Id.ToString(), user.Username, null, $"User '{user.Username}' deleted.", User.Identity?.Name ?? "System");

        return Ok(new { success = true, message = "User deleted successfully." });
    }

    [HttpPost("{id}/reset-password")]
    public async Task<IActionResult> ResetUserPassword(int id)
    {
        await EnsureMatrixHydratedAsync();
        string? callerRole = User.FindFirstValue(ClaimTypes.Role);
        if (!RolePermissions.CanManageUsers(callerRole))
            return StatusCode(403, new { success = false, message = "You do not have permission to reset user passwords." });

        var user = await _dbContext.Owners.FindAsync(id);
        if (user == null) return NotFound(new { success = false, message = "User not found." });

        string generatedPassword = GenerateRandomPassword();
        string passwordHash = _passwordHasher.HashPassword(generatedPassword, out string salt);

        user.PasswordHash = passwordHash;
        user.PasswordSalt = salt;
        await _dbContext.SaveChangesAsync();

        await _auditService.LogAsync("PasswordResetAdmin", "Owner", user.Id.ToString(), null, null, $"Admin reset password for '{user.Username}'.", User.Identity?.Name ?? "System");

        Console.WriteLine($"[SIMULATED EMAIL] Password reset. New password for {user.Username}: {generatedPassword}, sent to Email: {user.Email}");

        return Ok(new { success = true, message = "Password reset successfully. Sent to user's email." });
    }

    private static string GenerateRandomPassword()
    {
        const string chars = "ABCDEFGHJKLMNOPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz0123456789!@$?_-";
        return new string(Random.Shared.GetItems<char>(chars, 10));
    }
}
