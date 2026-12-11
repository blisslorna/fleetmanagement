using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using FleetLedger.Application.Common;
using FleetLedger.Application.Interfaces;
using FleetLedger.Infrastructure.Data;

namespace FleetLedger.Web.Controllers.Api;

[ApiController]
[Authorize]
[Route("api/[controller]")]
public class AccountController(
    FleetLedgerDbContext dbContext,
    IPasswordHasher passwordHasher,
    IAuditService auditService) : ControllerBase
{
    private readonly FleetLedgerDbContext _dbContext = dbContext;
    private readonly IPasswordHasher _passwordHasher = passwordHasher;
    private readonly IAuditService _auditService = auditService;

    public record UpdateSelfProfileRequest(string FullName, string? Email, string? PhoneNumber);
    public record ChangeSelfPasswordRequest(string CurrentPassword, string NewPassword, string ConfirmNewPassword);

    [HttpGet("me")]
    public async Task<IActionResult> GetMe()
    {
        var user = await ResolveAuthenticatedUserAsync();
        if (user == null)
            return Unauthorized(new { success = false, message = "Authenticated user record not found." });

        return Ok(BuildProfilePayload(user));
    }

    [HttpPut("profile")]
    public async Task<IActionResult> UpdateProfile([FromBody] UpdateSelfProfileRequest request)
    {
        var user = await ResolveAuthenticatedUserAsync();
        if (user == null)
            return Unauthorized(new { success = false, message = "Authenticated user record not found." });

        string fullName = (request.FullName ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(fullName) || fullName.Length < 2)
            return BadRequest(new { success = false, message = "Full name must be at least 2 characters." });

        string? email = string.IsNullOrWhiteSpace(request.Email) ? null : request.Email.Trim();
        if (email != null)
        {
            if (!email.Contains('@') || !email.Contains('.'))
                return BadRequest(new { success = false, message = "Please enter a valid email address." });

            string lowerEmail = email.ToLowerInvariant();
            bool duplicate = await _dbContext.Owners
                .AnyAsync(o => o.Id != user.Id && o.Email != null && o.Email.ToLower() == lowerEmail);
            if (duplicate)
                return Conflict(new { success = false, message = "That email address is already in use by another account." });
        }

        string? phone = string.IsNullOrWhiteSpace(request.PhoneNumber) ? null : request.PhoneNumber.Trim();

        string beforeSummary = $"FullName='{user.FullName}', Email='{user.Email ?? ""}', Phone='{user.PhoneNumber ?? ""}'";
        user.FullName = fullName;
        user.Email = email;
        user.PhoneNumber = phone;
        user.UpdatedAt = DateTime.UtcNow;

        await _dbContext.SaveChangesAsync();

        string afterSummary = $"FullName='{user.FullName}', Email='{user.Email ?? ""}', Phone='{user.PhoneNumber ?? ""}'";
        string clientIp = GetClientIp();

        await _auditService.LogAsync(
            action: "SelfProfileUpdated",
            entity: "Account",
            entityId: user.Id.ToString(),
            oldValue: beforeSummary,
            newValue: afterSummary,
            description: $"[Account & Security] User '{user.Username}' updated their personal profile (IP: {clientIp}).",
            performedBy: user.Username);

        // Refresh cookie claims when HTTP authentication context is available
        await TryRefreshAuthCookieAsync(user);

        return Ok(new { success = true, profile = BuildProfilePayload(user) });
    }

    [HttpPost("change-password")]
    public async Task<IActionResult> ChangePassword([FromBody] ChangeSelfPasswordRequest request)
    {
        var user = await ResolveAuthenticatedUserAsync();
        if (user == null)
            return Unauthorized(new { success = false, message = "Authenticated user record not found." });

        if (string.IsNullOrEmpty(request.CurrentPassword))
            return BadRequest(new { success = false, message = "Current password is required." });

        if (!_passwordHasher.VerifyPassword(request.CurrentPassword, user.PasswordHash, user.PasswordSalt))
            return BadRequest(new { success = false, message = "Current password is incorrect." });

        if (string.IsNullOrEmpty(request.NewPassword) || request.NewPassword != request.ConfirmNewPassword)
            return BadRequest(new { success = false, message = "New password and confirmation password do not match." });

        if (string.Equals(request.NewPassword, request.CurrentPassword, StringComparison.Ordinal))
            return BadRequest(new { success = false, message = "New password must be different from your current password." });

        var policyError = ValidatePasswordPolicy(request.NewPassword);
        if (policyError != null)
            return BadRequest(new { success = false, message = policyError });

        string newHash = _passwordHasher.HashPassword(request.NewPassword, out string newSalt);
        var changedAtUtc = DateTime.UtcNow;
        user.PasswordHash = newHash;
        user.PasswordSalt = newSalt;
        user.UpdatedAt = changedAtUtc;

        await _dbContext.SaveChangesAsync();

        string clientIp = GetClientIp();
        await _auditService.LogAsync(
            action: "SelfPasswordChanged",
            entity: "Account",
            entityId: user.Id.ToString(),
            oldValue: null,
            newValue: $"PasswordChangedAtUtc={changedAtUtc:O}",
            description: $"[Account & Security] User '{user.Username}' changed their own password (IP: {clientIp}).",
            performedBy: user.Username);

        return Ok(new { success = true, passwordChangedAtUtc = changedAtUtc, message = "Password updated successfully." });
    }

    [HttpPost("logout")]
    public async Task<IActionResult> Logout()
    {
        var user = await ResolveAuthenticatedUserAsync();
        string actor = user?.Username ?? User.FindFirstValue(ClaimTypes.Name) ?? "Unknown";
        string? entityId = user?.Id.ToString();
        string clientIp = GetClientIp();

        await _auditService.LogAsync(
            action: "UserLoggedOut",
            entity: "Authentication",
            entityId: entityId,
            oldValue: null,
            newValue: $"LoggedOutAtUtc={DateTime.UtcNow:O}",
            description: $"[Account & Security] User '{actor}' signed out (IP: {clientIp}).",
            performedBy: actor);

        if (HttpContext?.RequestServices?.GetService(typeof(IAuthenticationService)) != null)
        {
            await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        }

        return Ok(new { success = true });
    }

    private async Task<Domain.Entities.Owner?> ResolveAuthenticatedUserAsync()
    {
        string? identifier = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue(ClaimTypes.Name);
        if (string.IsNullOrWhiteSpace(identifier))
            return null;

        var byUsername = await _dbContext.Owners.FirstOrDefaultAsync(o => o.Username == identifier);
        if (byUsername != null) return byUsername;

        if (int.TryParse(identifier, out int numericId))
        {
            return await _dbContext.Owners.FirstOrDefaultAsync(o => o.Id == numericId);
        }

        return null;
    }

    private async Task TryRefreshAuthCookieAsync(Domain.Entities.Owner user)
    {
        if (HttpContext?.RequestServices?.GetService(typeof(IAuthenticationService)) == null)
            return;

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.Username),
            new(ClaimTypes.Name, user.Username),
            new("FullName", user.FullName),
            new(ClaimTypes.Role, string.IsNullOrEmpty(user.Role) ? "Owner" : user.Role)
        };
        if (!string.IsNullOrEmpty(user.Email))
        {
            claims.Add(new Claim(ClaimTypes.Email, user.Email));
        }

        var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
        await HttpContext.SignInAsync(
            CookieAuthenticationDefaults.AuthenticationScheme,
            new ClaimsPrincipal(identity),
            new AuthenticationProperties { IsPersistent = true, AllowRefresh = true });
    }

    private string GetClientIp()
    {
        return HttpContext?.Connection?.RemoteIpAddress?.ToString() ?? "local";
    }

    private static string? ValidatePasswordPolicy(string password)
    {
        if (password.Length < 8)
            return "New password must be at least 8 characters long.";
        if (!password.Any(char.IsUpper))
            return "New password must include at least one uppercase letter.";
        if (!password.Any(char.IsLower))
            return "New password must include at least one lowercase letter.";
        if (!password.Any(char.IsDigit))
            return "New password must include at least one number.";
        return null;
    }

    private static object BuildProfilePayload(Domain.Entities.Owner user)
    {
        return new
        {
            userId = user.Id,
            fullName = user.FullName,
            username = user.Username,
            email = user.Email ?? string.Empty,
            phoneNumber = user.PhoneNumber ?? string.Empty,
            roleName = string.IsNullOrWhiteSpace(user.Role) ? "Owner" : user.Role,
            lastLoginAtUtc = user.LastLoginAt,
            initials = ComputeInitials(user.FullName, user.Username)
        };
    }

    public static string ComputeInitials(string? fullName, string? username)
    {
        var source = !string.IsNullOrWhiteSpace(fullName) ? fullName.Trim() : (username ?? "U").Trim();
        var parts = source.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 2)
        {
            return $"{char.ToUpperInvariant(parts[0][0])}{char.ToUpperInvariant(parts[^1][0])}";
        }
        return source.Length >= 2
            ? source[..2].ToUpperInvariant()
            : source.ToUpperInvariant();
    }
}
