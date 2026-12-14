using System;
using System.Collections.Generic;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using FleetLedger.Application.Common;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;

namespace FleetLedger.Web.Controllers.Api;

[ApiController]
[Route("api/[controller]")]
public class AuthController(
    IAuthService authService,
    ISettingsService? settingsService = null,
    IAuditService? auditService = null) : ControllerBase
{
    private readonly IAuthService _authService = authService;
    private readonly ISettingsService? _settingsService = settingsService;
    private readonly IAuditService? _auditService = auditService;

    [HttpGet("is-first-run")]
    public async Task<IActionResult> IsFirstRun()
    {
        bool isFirst = await _authService.IsFirstRunAsync();
        return Ok(new { isFirstRun = isFirst });
    }

    [HttpGet("me")]
    public async Task<IActionResult> GetCurrentUser()
    {
        if (User.Identity?.IsAuthenticated != true)
        {
            return Ok(new { isAuthenticated = false });
        }

        string? username = User.FindFirstValue(ClaimTypes.Name);
        string? role = User.FindFirstValue(ClaimTypes.Role);
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(role))
        {
            return Unauthorized(new { isAuthenticated = false, message = "Invalid or incomplete user session." });
        }

        string fullName = User.FindFirstValue("FullName") ?? username;
        string? email = User.FindFirstValue(ClaimTypes.Email);
        int idleTimeoutMinutes = 15;
        if (_settingsService != null)
        {
            var settings = await _settingsService.GetAllSettingsAsync();
            idleTimeoutMinutes = Math.Clamp(settings.SessionIdleTimeoutMinutes, 0, 240);
        }

        return Ok(new
        {
            isAuthenticated = true,
            sessionIdleTimeoutMinutes = idleTimeoutMinutes,
            user = new
            {
                username,
                fullName,
                email,
                role,
                permissions = RolePermissions.GetRolePermissionsMap(role)
            }
        });
    }

    [HttpPost("setup")]
    public async Task<IActionResult> SetupOwner([FromBody] CreateOwnerDto dto)
    {
        var result = await _authService.InitializeOwnerAsync(dto);
        if (!result.IsSuccess || result.Value == null)
        {
            return BadRequest(new { success = false, message = result.ErrorMessage });
        }

        await SignInUserAsync(result.Value.Username, result.Value.FullName, result.Value.Email, result.Value.Role, false);
        return Ok(new { success = true, user = result.Value });
    }

    [HttpPost("login")]
    [EnableRateLimiting("login")]
    public async Task<IActionResult> Login([FromBody] LoginDto dto)
    {
        var result = await _authService.LoginAsync(dto);
        if (!result.IsSuccess || result.Value == null)
        {
            return Unauthorized(new { success = false, message = result.ErrorMessage });
        }

        await SignInUserAsync(result.Value.Username, result.Value.FullName, result.Value.Email, result.Value.Role, dto.RememberMe);
        return Ok(new { success = true, user = result.Value });
    }

    [HttpPost("logout")]
    public async Task<IActionResult> Logout()
    {
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return Ok(new { success = true });
    }

    [Authorize]
    [HttpPost("lock")]
    public async Task<IActionResult> LockSession()
    {
        string username = User.FindFirstValue(ClaimTypes.Name) ?? "Unknown";
        string fullName = User.FindFirstValue("FullName") ?? username;
        string? email = User.FindFirstValue(ClaimTypes.Email);

        // Server-enforced lock: immediately invalidate the active cookie session so no API calls succeed until re-authenticated.
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);

        if (_auditService != null)
        {
            await _auditService.LogAsync(
                "SessionLocked",
                "Authentication",
                username,
                null,
                null,
                $"Session locked due to inactivity for '{username}'.",
                username);
        }

        return Ok(new
        {
            success = true,
            locked = true,
            username,
            fullName,
            email
        });
    }

    [HttpPost("unlock")]
    [EnableRateLimiting("login")]
    public async Task<IActionResult> UnlockSession([FromBody] UnlockSessionDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.Username) || string.IsNullOrWhiteSpace(dto.Password))
        {
            return BadRequest(new { success = false, message = "Username and password are required to unlock the session." });
        }

        var result = await _authService.LoginAsync(new LoginDto(dto.Username.Trim(), dto.Password, dto.RememberMe));
        if (!result.IsSuccess || result.Value == null)
        {
            return Unauthorized(new { success = false, message = result.ErrorMessage ?? "Invalid password." });
        }

        await SignInUserAsync(result.Value.Username, result.Value.FullName, result.Value.Email, result.Value.Role, dto.RememberMe);

        if (_auditService != null)
        {
            await _auditService.LogAsync(
                "SessionUnlocked",
                "Authentication",
                result.Value.Username,
                null,
                null,
                $"Session unlocked by '{result.Value.Username}'.",
                result.Value.Username);
        }

        return Ok(new { success = true, user = result.Value });
    }

    [HttpPost("forgot-password")]
    [EnableRateLimiting("password-reset")]
    public async Task<IActionResult> ForgotPassword([FromBody] ForgotPasswordDto dto)
    {
        var result = await _authService.ForgotPasswordAsync(dto.Email);
        if (!result.IsSuccess)
            return BadRequest(new { success = false, message = result.ErrorMessage });
        return Ok(new { success = true, message = "If an account with that email exists, a verification code has been sent." });
    }

    [HttpPost("verify-code")]
    [EnableRateLimiting("password-reset")]
    public async Task<IActionResult> VerifyCode([FromBody] VerifyCodeDto dto)
    {
        var result = await _authService.VerifyResetCodeAsync(dto.Email, dto.Code);
        if (!result.IsSuccess)
            return BadRequest(new { success = false, message = result.ErrorMessage });
        return Ok(new { success = true });
    }

    [HttpPost("reset-password")]
    [EnableRateLimiting("password-reset")]
    public async Task<IActionResult> ResetPassword([FromBody] ResetPasswordDto dto)
    {
        var result = await _authService.ResetPasswordAsync(dto.Email, dto.Code, dto.NewPassword);
        if (!result.IsSuccess)
            return BadRequest(new { success = false, message = result.ErrorMessage });
        return Ok(new { success = true });
    }

    private async Task SignInUserAsync(string username, string fullName, string? email, string role, bool rememberMe)
    {
        if (string.IsNullOrWhiteSpace(role))
            throw new InvalidOperationException("Cannot sign in a user without an assigned role.");

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, username),
            new(ClaimTypes.Name, username),
            new("FullName", fullName),
            new(ClaimTypes.Role, role)
        };

        if (!string.IsNullOrEmpty(email))
        {
            claims.Add(new Claim(ClaimTypes.Email, email));
        }

        var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
        var principal = new ClaimsPrincipal(identity);

        var authProperties = new AuthenticationProperties
        {
            IsPersistent = rememberMe,
            ExpiresUtc = rememberMe ? DateTimeOffset.UtcNow.AddDays(30) : DateTimeOffset.UtcNow.AddHours(8),
            AllowRefresh = true
        };

        await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal, authProperties);
    }
}
