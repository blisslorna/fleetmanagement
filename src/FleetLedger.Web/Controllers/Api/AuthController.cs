using System;
using System.Collections.Generic;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using FleetLedger.Application.Common;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;

namespace FleetLedger.Web.Controllers.Api;

[ApiController]
[Route("api/[controller]")]
public class AuthController(IAuthService authService) : ControllerBase
{
    private readonly IAuthService _authService = authService;

    [HttpGet("is-first-run")]
    public async Task<IActionResult> IsFirstRun()
    {
        bool isFirst = await _authService.IsFirstRunAsync();
        return Ok(new { isFirstRun = isFirst });
    }

    [HttpGet("me")]
    public IActionResult GetCurrentUser()
    {
        if (User.Identity?.IsAuthenticated != true)
        {
            return Ok(new { isAuthenticated = false });
        }

        string username = User.FindFirstValue(ClaimTypes.Name) ?? "Owner";
        string fullName = User.FindFirstValue("FullName") ?? username;
        string? email = User.FindFirstValue(ClaimTypes.Email);
        string role = User.FindFirstValue(ClaimTypes.Role) ?? "Owner";

        return Ok(new
        {
            isAuthenticated = true,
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

    [HttpPost("forgot-password")]
    public async Task<IActionResult> ForgotPassword([FromBody] ForgotPasswordDto dto)
    {
        var result = await _authService.ForgotPasswordAsync(dto.Email);
        if (!result.IsSuccess)
            return BadRequest(new { success = false, message = result.ErrorMessage });
        return Ok(new { success = true });
    }

    [HttpPost("verify-code")]
    public async Task<IActionResult> VerifyCode([FromBody] VerifyCodeDto dto)
    {
        var result = await _authService.VerifyResetCodeAsync(dto.Email, dto.Code);
        if (!result.IsSuccess)
            return BadRequest(new { success = false, message = result.ErrorMessage });
        return Ok(new { success = true });
    }

    [HttpPost("reset-password")]
    public async Task<IActionResult> ResetPassword([FromBody] ResetPasswordDto dto)
    {
        var result = await _authService.ResetPasswordAsync(dto.Email, dto.Code, dto.NewPassword);
        if (!result.IsSuccess)
            return BadRequest(new { success = false, message = result.ErrorMessage });
        return Ok(new { success = true });
    }

    private async Task SignInUserAsync(string username, string fullName, string? email, string role, bool rememberMe)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, username),
            new(ClaimTypes.Name, username),
            new("FullName", fullName),
            new(ClaimTypes.Role, string.IsNullOrEmpty(role) ? "Owner" : role)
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
