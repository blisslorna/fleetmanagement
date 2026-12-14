using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Application.Common;
using FleetLedger.Domain.Entities;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Infrastructure.Security;
using FleetLedger.Web.Security;

namespace FleetLedger.Web.Controllers.Api;

[ApiController]
[Route("api/[controller]")]
[Authorize]
public class UsersController(
    FleetLedgerDbContext dbContext,
    IPasswordHasher passwordHasher,
    IAuditService auditService,
    IEmailService? emailService = null,
    IOptions<SmtpSettings>? smtpOptions = null) : ControllerBase
{
    private readonly FleetLedgerDbContext _dbContext = dbContext;
    private readonly IPasswordHasher _passwordHasher = passwordHasher;
    private readonly IAuditService _auditService = auditService;
    private readonly IEmailService? _emailService = emailService;
    private readonly SmtpSettings? _smtpSettings = smtpOptions?.Value;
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
    [RequirePermission("admin.roles_view", "admin.roles")]
    public async Task<IActionResult> GetPermissionsMatrix()
    {
        await EnsureMatrixHydratedAsync();
        string? callerRole = User.FindFirstValue(ClaimTypes.Role);
        if (string.IsNullOrWhiteSpace(callerRole) || !RolePermissions.CanViewRoles(callerRole))
            return StatusCode(403, new { success = false, message = "You do not have permission to view the roles & permissions matrix." });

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
    [RequirePermission("admin.roles")]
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
    [RequirePermission("admin.roles")]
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
        if (!RolePermissions.CanViewUsers(callerRole))
            return StatusCode(403, new { success = false, message = "You do not have permission to view system users." });

        var users = await _dbContext.Owners
            .OrderBy(u => u.FullName)
            .Select(u => new OwnerDto(u.Id, u.Username, u.FullName, u.Email, u.PhoneNumber, u.Role, u.LastLoginAt))
            .ToListAsync();

        return Ok(users);
    }

    [HttpGet("{id:int}")]
    public async Task<IActionResult> GetUserById(int id)
    {
        await EnsureMatrixHydratedAsync();
        string? callerRole = User.FindFirstValue(ClaimTypes.Role);
        if (!RolePermissions.CanViewUsers(callerRole))
            return StatusCode(403, new { success = false, message = "You do not have permission to view system user details." });

        var user = await _dbContext.Owners
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == id);
        if (user == null)
            return NotFound(new { success = false, message = "User not found." });

        return Ok(new
        {
            success = true,
            user = new
            {
                user.Id,
                user.Username,
                user.FullName,
                user.Email,
                user.PhoneNumber,
                user.Role,
                user.LastLoginAt,
                user.CreatedAt,
                permissions = RolePermissions.GetRolePermissionsMap(user.Role)
            }
        });
    }

    [HttpPut("{id:int}")]
    [RequirePermission("admin.users")]
    public async Task<IActionResult> UpdateUser(int id, [FromBody] UpdateUserDto dto)
    {
        await EnsureMatrixHydratedAsync();
        string? callerRole = User.FindFirstValue(ClaimTypes.Role);
        if (string.IsNullOrWhiteSpace(callerRole) || !RolePermissions.CanManageUsers(callerRole))
            return StatusCode(403, new { success = false, message = "You do not have permission to edit system users." });

        if (dto == null || string.IsNullOrWhiteSpace(dto.Username) || string.IsNullOrWhiteSpace(dto.FullName))
            return BadRequest(new { success = false, message = "Username and full name are required." });

        var user = await _dbContext.Owners.FindAsync(id);
        if (user == null)
            return NotFound(new { success = false, message = "User not found." });

        bool callerIsOwner = string.Equals(callerRole, RolePermissions.Owner, StringComparison.OrdinalIgnoreCase);
        bool targetIsOwner = string.Equals(user.Role, RolePermissions.Owner, StringComparison.OrdinalIgnoreCase);
        bool requestedOwnerRole = !string.IsNullOrWhiteSpace(dto.Role) &&
                                  string.Equals(dto.Role.Trim(), RolePermissions.Owner, StringComparison.OrdinalIgnoreCase);
        if (!callerIsOwner && (targetIsOwner || requestedOwnerRole))
        {
            await _auditService.LogAsync(
                "AuthorizationDenied",
                "Owner",
                user.Id.ToString(),
                user.Role,
                dto.Role ?? user.Role,
                $"Non-Owner '{User.Identity?.Name ?? "Unknown"}' ({callerRole}) blocked from modifying Owner account '{user.Username}'.",
                User.Identity?.Name ?? "System");
            return StatusCode(403, new { success = false, message = "Only an Owner can modify an Owner account or assign the Owner role." });
        }

        string nextUsername = dto.Username.Trim();
        string nextFullName = dto.FullName.Trim();
        string? nextEmail = string.IsNullOrWhiteSpace(dto.Email) ? null : dto.Email.Trim();
        string? nextPhone = string.IsNullOrWhiteSpace(dto.PhoneNumber) ? null : dto.PhoneNumber.Trim();

        bool usernameTaken = await _dbContext.Owners
            .AnyAsync(o => o.Id != id && o.Username.ToLower() == nextUsername.ToLower());
        if (usernameTaken)
            return BadRequest(new { success = false, message = $"Username '{nextUsername}' already exists." });

        string prevSummary = $"{user.Username} | {user.FullName} | {user.Email} | {user.Role}";

        if (!string.IsNullOrWhiteSpace(dto.Role) &&
            !string.Equals(dto.Role.Trim(), user.Role, StringComparison.OrdinalIgnoreCase))
        {
            if (!RolePermissions.CanDelegateRoles(callerRole))
                return StatusCode(403, new { success = false, message = "Only the Owner can change a user's role." });

            if (!RolePermissions.IsValidRole(dto.Role))
                return BadRequest(new { success = false, message = $"Invalid role specified: '{dto.Role}'." });

            var canonicalRole = RolePermissions.AllRoles.First(r => r.Equals(dto.Role.Trim(), StringComparison.OrdinalIgnoreCase));
            if (user.Role == RolePermissions.Owner && canonicalRole != RolePermissions.Owner)
            {
                if (await _dbContext.Owners.CountAsync(o => o.Role == RolePermissions.Owner) <= 1)
                    return BadRequest(new { success = false, message = "Cannot demote the only Owner." });
            }

            user.Role = canonicalRole;
        }

        user.Username = nextUsername;
        user.FullName = nextFullName;
        user.Email = nextEmail;
        user.PhoneNumber = nextPhone;
        user.UpdatedAt = DateTime.UtcNow;

        await _dbContext.SaveChangesAsync();

        string newSummary = $"{user.Username} | {user.FullName} | {user.Email} | {user.Role}";
        await _auditService.LogAsync(
            "UserUpdated",
            "Owner",
            user.Id.ToString(),
            prevSummary,
            newSummary,
            $"User '{user.Username}' profile updated.",
            User.Identity?.Name ?? "System");

        return Ok(new
        {
            success = true,
            message = $"User '{user.Username}' updated successfully.",
            user = new OwnerDto(user.Id, user.Username, user.FullName, user.Email, user.PhoneNumber, user.Role, user.LastLoginAt)
        });
    }

    [HttpPost]
    [RequirePermission("admin.users")]
    public async Task<IActionResult> CreateUser([FromBody] CreateUserDto dto)
    {
        await EnsureMatrixHydratedAsync();
        string? callerRole = User.FindFirstValue(ClaimTypes.Role);
        if (!RolePermissions.CanManageUsers(callerRole))
            return StatusCode(403, new { success = false, message = "You do not have permission to create users." });

        if (string.IsNullOrWhiteSpace(dto.Username) || string.IsNullOrWhiteSpace(dto.FullName))
            return BadRequest(new { success = false, message = "Username and full name are required." });

        if (await _dbContext.Owners.AnyAsync(o => o.Username == dto.Username.Trim()))
            return BadRequest(new { success = false, message = "Username already exists." });

        if (string.IsNullOrWhiteSpace(dto.Password))
            return BadRequest(new { success = false, message = "Password and confirmation are required when creating a user." });

        if (!string.Equals(dto.Password, dto.ConfirmPassword, StringComparison.Ordinal))
            return BadRequest(new { success = false, message = "Password and confirm password do not match." });

        if (!ValidatePasswordPolicy(dto.Password, out string policyError))
            return BadRequest(new { success = false, message = policyError });

        string passwordHash = _passwordHasher.HashPassword(dto.Password, out string salt);
        string requestedRole = dto.Role ?? RolePermissions.Viewer;

        if (!RolePermissions.IsValidRole(requestedRole))
            return BadRequest(new { success = false, message = $"Invalid role specified: '{requestedRole}'." });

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

        await _auditService.LogAsync("UserCreated", "Owner", user.Id.ToString(), null, $"{user.Username} ({user.Role})", $"User '{user.Username}' created with role '{user.Role}'.", User.Identity?.Name ?? "System");

        var (smtpConfigured, emailSent, deliveryNote) = await TrySendUserCredentialEmailAsync(
            user, dto.Password, isReset: false);

        return Ok(new
        {
            success = true,
            emailSent,
            smtpConfigured,
            username = user.Username,
            message = deliveryNote
        });
    }

    [HttpPut("{id}/role")]
    [RequirePermission("admin.roles")]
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
    [RequirePermission("admin.users")]
    public async Task<IActionResult> DeleteUser(int id)
    {
        await EnsureMatrixHydratedAsync();
        string? callerRole = User.FindFirstValue(ClaimTypes.Role);
        if (string.IsNullOrWhiteSpace(callerRole) || !RolePermissions.CanManageUsers(callerRole))
            return StatusCode(403, new { success = false, message = "You do not have permission to delete users." });

        var user = await _dbContext.Owners.FindAsync(id);
        if (user == null) return NotFound(new { success = false, message = "User not found." });

        if (string.Equals(user.Username, User.Identity?.Name, StringComparison.OrdinalIgnoreCase))
            return BadRequest(new { success = false, message = "You cannot delete your own active signed-in account." });

        if (string.Equals(user.Role, RolePermissions.Owner, StringComparison.OrdinalIgnoreCase))
        {
            if (!string.Equals(callerRole, RolePermissions.Owner, StringComparison.OrdinalIgnoreCase))
            {
                await _auditService.LogAsync(
                    "AuthorizationDenied",
                    "Owner",
                    user.Id.ToString(),
                    user.Role,
                    null,
                    $"Non-Owner '{User.Identity?.Name ?? "Unknown"}' ({callerRole}) blocked from deleting Owner account '{user.Username}'.",
                    User.Identity?.Name ?? "System");
                return StatusCode(403, new { success = false, message = "Only an Owner can delete an Owner account." });
            }

            if (await _dbContext.Owners.CountAsync(o => o.Role == RolePermissions.Owner) <= 1)
                return BadRequest(new { success = false, message = "Cannot delete the only Owner." });
        }

        _dbContext.Owners.Remove(user);
        await _dbContext.SaveChangesAsync();

        await _auditService.LogAsync("UserDeleted", "Owner", user.Id.ToString(), user.Username, null, $"User '{user.Username}' deleted.", User.Identity?.Name ?? "System");

        return Ok(new { success = true, message = "User deleted successfully." });
    }

    [HttpPost("{id}/reset-password")]
    [RequirePermission("admin.users")]
    public async Task<IActionResult> ResetUserPassword(int id, [FromBody] ResetUserPasswordDto dto)
    {
        await EnsureMatrixHydratedAsync();
        string? callerRole = User.FindFirstValue(ClaimTypes.Role);
        if (string.IsNullOrWhiteSpace(callerRole) || !RolePermissions.CanManageUsers(callerRole))
            return StatusCode(403, new { success = false, message = "You do not have permission to reset user passwords." });

        if (dto == null || string.IsNullOrWhiteSpace(dto.NewPassword))
            return BadRequest(new { success = false, message = "New password and confirmation are required." });

        if (!string.Equals(dto.NewPassword, dto.ConfirmNewPassword, StringComparison.Ordinal))
            return BadRequest(new { success = false, message = "New password and confirmation do not match." });

        if (!ValidatePasswordPolicy(dto.NewPassword, out string policyError))
            return BadRequest(new { success = false, message = policyError });

        var user = await _dbContext.Owners.FindAsync(id);
        if (user == null) return NotFound(new { success = false, message = "User not found." });

        if (string.Equals(user.Role, RolePermissions.Owner, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(callerRole, RolePermissions.Owner, StringComparison.OrdinalIgnoreCase))
        {
            await _auditService.LogAsync(
                "AuthorizationDenied",
                "Owner",
                user.Id.ToString(),
                user.Role,
                null,
                $"Non-Owner '{User.Identity?.Name ?? "Unknown"}' ({callerRole}) blocked from resetting password for Owner account '{user.Username}'.",
                User.Identity?.Name ?? "System");
            return StatusCode(403, new { success = false, message = "Only an Owner can reset an Owner account's password." });
        }

        string passwordHash = _passwordHasher.HashPassword(dto.NewPassword, out string salt);

        user.PasswordHash = passwordHash;
        user.PasswordSalt = salt;
        user.UpdatedAt = DateTime.UtcNow;
        await _dbContext.SaveChangesAsync();

        await _auditService.LogAsync("PasswordResetAdmin", "Owner", user.Id.ToString(), null, null, $"Admin reset password for '{user.Username}'.", User.Identity?.Name ?? "System");

        var (smtpConfigured, emailSent, deliveryNote) = await TrySendUserCredentialEmailAsync(
            user, dto.NewPassword, isReset: true);

        return Ok(new
        {
            success = true,
            emailSent,
            smtpConfigured,
            username = user.Username,
            message = deliveryNote
        });
    }

    private static bool ValidatePasswordPolicy(string password, out string error)
    {
        if (string.IsNullOrWhiteSpace(password) || password.Length < 8)
        {
            error = "Password must be at least 8 characters long.";
            return false;
        }
        bool hasUpper = false, hasLower = false, hasDigit = false, hasSymbol = false;
        foreach (char c in password)
        {
            if (char.IsUpper(c)) hasUpper = true;
            else if (char.IsLower(c)) hasLower = true;
            else if (char.IsDigit(c)) hasDigit = true;
            else if (!char.IsWhiteSpace(c)) hasSymbol = true;
        }
        if (!hasUpper || !hasLower || !hasDigit || !hasSymbol)
        {
            error = "Password must include uppercase, lowercase, numeric digit, and special character.";
            return false;
        }
        error = string.Empty;
        return true;
    }

    private async Task<(bool SmtpConfigured, bool EmailSent, string Message)> TrySendUserCredentialEmailAsync(
        Owner user,
        string password,
        bool isReset)
    {
        bool smtpConfigured = _smtpSettings?.Enabled == true
            && !string.IsNullOrWhiteSpace(_smtpSettings.Host)
            && _emailService != null;
        string actionWord = isReset ? "Password updated" : "User created";

        if (string.IsNullOrWhiteSpace(user.Email) || !smtpConfigured)
        {
            return (smtpConfigured, false, $"{actionWord} for '{user.Username}'. SMTP email is not configured — share the password securely with the user.");
        }

        try
        {
            if (isReset)
            {
                string encodedName = WebUtility.HtmlEncode(user.FullName);
                string encodedUser = WebUtility.HtmlEncode(user.Username);
                string encodedPwd = WebUtility.HtmlEncode(password);
                string html = $"""
                    <h2>FleetLedger — Password Reset</h2>
                    <p>Hi {encodedName},</p>
                    <p>An administrator set a new password for your FleetLedger account (<strong>{encodedUser}</strong>).</p>
                    <p><strong>Password:</strong> <code style="background:#f3f4f6;padding:4px 8px;border-radius:4px;">{encodedPwd}</code></p>
                    <p>Please sign in and change your password promptly.</p>
                    <hr><small>FleetLedger — Track Every Payment</small>
                    """;
                await _emailService!.SendAsync(user.Email, user.FullName, "FleetLedger — Your Password Was Reset", html);
            }
            else
            {
                await _emailService!.SendUserInviteAsync(user.Email, user.FullName, password);
            }

            return (true, true, $"{actionWord} successfully. Notification sent to {user.Email}.");
        }
        catch (Exception ex)
        {
            return (true, false, $"{actionWord} for '{user.Username}', but email notification failed ({ex.Message}). Share the password securely.");
        }
    }
}
