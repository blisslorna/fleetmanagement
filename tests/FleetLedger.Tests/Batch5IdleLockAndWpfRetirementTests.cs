using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using FleetLedger.Application.Common;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Common;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Infrastructure.Security;
using FleetLedger.Infrastructure.Services;
using FleetLedger.Web.Controllers.Api;

namespace FleetLedger.Tests;

public class Batch5IdleLockAndWpfRetirementTests
{
    private sealed class RecordingAuthService : IAuthenticationService
    {
        public int SignInCount { get; private set; }
        public int SignOutCount { get; private set; }
        public ClaimsPrincipal? LastSignedInPrincipal { get; private set; }

        public Task<AuthenticateResult> AuthenticateAsync(HttpContext context, string? scheme) =>
            Task.FromResult(AuthenticateResult.NoResult());

        public Task ChallengeAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) =>
            Task.CompletedTask;

        public Task ForbidAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) =>
            Task.CompletedTask;

        public Task SignInAsync(HttpContext context, string? scheme, ClaimsPrincipal principal, AuthenticationProperties? properties)
        {
            SignInCount++;
            LastSignedInPrincipal = principal;
            return Task.CompletedTask;
        }

        public Task SignOutAsync(HttpContext context, string? scheme, AuthenticationProperties? properties)
        {
            SignOutCount++;
            return Task.CompletedTask;
        }
    }

    private sealed class StubAppLogger : IAppLogger
    {
        public void LogInfo(string message, string category = "General", string action = "", string? user = null) { }
        public void LogWarning(string message, string category = "General", string action = "", string? user = null) { }
        public void LogError(string message, Exception? ex = null, string category = "General", string action = "", string? user = null) { }
        public void LogCritical(string message, Exception? ex = null, string category = "General", string action = "", string? user = null) { }
    }

    private sealed class StubAuthService : IAuthService
    {
        public Task<bool> IsFirstRunAsync() => Task.FromResult(false);
        public Task<Result<OwnerDto>> InitializeOwnerAsync(CreateOwnerDto dto) => throw new NotImplementedException();
        public Task<Result<OwnerDto>> LoginAsync(LoginDto dto)
        {
            if (dto.Username == "owner" && dto.Password == "Correct#123")
            {
                return Task.FromResult(Result<OwnerDto>.Success(new OwnerDto(
                    1, "owner", "Fleet Owner", "owner@fleetledger.app", "+254700000000", RolePermissions.Owner, DateTime.UtcNow)));
            }
            return Task.FromResult(Result<OwnerDto>.Failure("Invalid username or password."));
        }
        public Task<Result> ChangePasswordAsync(int ownerId, string currentPassword, string newPassword) => throw new NotImplementedException();
        public Task<Result> ForgotPasswordAsync(string email) => throw new NotImplementedException();
        public Task<Result> VerifyResetCodeAsync(string email, string code) => throw new NotImplementedException();
        public Task<Result> ResetPasswordAsync(string email, string code, string newPassword) => throw new NotImplementedException();
    }

    private static FleetLedgerDbContext CreateDb(string dbName)
    {
        var options = new DbContextOptionsBuilder<FleetLedgerDbContext>()
            .UseInMemoryDatabase(dbName)
            .Options;
        return new FleetLedgerDbContext(options);
    }

    private static string ResolveRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "FleetLedger.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate FleetLedger.sln.");
    }

    [Fact]
    public async Task SettingsService_PersistsAndClamps_SessionIdleTimeoutMinutes()
    {
        await using var db = CreateDb(nameof(SettingsService_PersistsAndClamps_SessionIdleTimeoutMinutes));
        var svc = new SettingsService(db, new Pbkdf2PasswordHasher(), new AuditService(db), new StubAppLogger());

        // Default is 15 minutes
        var initial = await svc.GetAllSettingsAsync();
        Assert.Equal(15, initial.SessionIdleTimeoutMinutes);

        // Persist valid value (45 mins)
        initial.SessionIdleTimeoutMinutes = 45;
        await svc.SaveSettingsAsync(initial, "owner");
        var loaded45 = await svc.GetAllSettingsAsync();
        Assert.Equal(45, loaded45.SessionIdleTimeoutMinutes);
        Assert.Equal(45, loaded45.SessionAutoLockMinutes);

        // Persist 0 (disabled)
        loaded45.SessionIdleTimeoutMinutes = 0;
        await svc.SaveSettingsAsync(loaded45, "owner");
        var loadedDisabled = await svc.GetAllSettingsAsync();
        Assert.Equal(0, loadedDisabled.SessionIdleTimeoutMinutes);

        // Out-of-range values clamp to [0, 240]
        loadedDisabled.SessionIdleTimeoutMinutes = 999;
        await svc.SaveSettingsAsync(loadedDisabled, "owner");
        var loadedMax = await svc.GetAllSettingsAsync();
        Assert.Equal(240, loadedMax.SessionIdleTimeoutMinutes);

        loadedMax.SessionIdleTimeoutMinutes = -25;
        await svc.SaveSettingsAsync(loadedMax, "owner");
        var loadedMin = await svc.GetAllSettingsAsync();
        Assert.Equal(0, loadedMin.SessionIdleTimeoutMinutes);
    }

    [Fact]
    public async Task SettingsController_RejectsOutOfRange_SessionIdleTimeoutMinutes()
    {
        await using var db = CreateDb(nameof(SettingsController_RejectsOutOfRange_SessionIdleTimeoutMinutes));
        var svc = new SettingsService(db, new Pbkdf2PasswordHasher(), new AuditService(db), new StubAppLogger());
        var controller = new SettingsController(svc)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                    [
                        new Claim(ClaimTypes.Name, "owner"),
                        new Claim(ClaimTypes.Role, RolePermissions.Owner)
                    ], "TestAuth"))
                }
            }
        };

        var dto = await svc.GetAllSettingsAsync();
        dto.SessionIdleTimeoutMinutes = 300;
        var res = await controller.SaveSettings(dto);
        Assert.IsType<BadRequestObjectResult>(res);
    }

    [Fact]
    public async Task AuthController_LockInvalidatesCookie_AndUnlockRequiresValidPassword()
    {
        await using var db = CreateDb(nameof(AuthController_LockInvalidatesCookie_AndUnlockRequiresValidPassword));
        var audit = new AuditService(db);
        var settings = new SettingsService(db, new Pbkdf2PasswordHasher(), audit, new StubAppLogger());
        var recordingAuth = new RecordingAuthService();

        var services = new ServiceCollection();
        services.AddSingleton<IAuthenticationService>(recordingAuth);
        var sp = services.BuildServiceProvider();

        var httpContext = new DefaultHttpContext
        {
            RequestServices = sp,
            User = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(ClaimTypes.Name, "owner"),
                new Claim("FullName", "Fleet Owner"),
                new Claim(ClaimTypes.Email, "owner@fleetledger.app"),
                new Claim(ClaimTypes.Role, RolePermissions.Owner)
            ], CookieAuthenticationDefaults.AuthenticationScheme))
        };

        var controller = new AuthController(new StubAuthService(), settings, audit)
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext }
        };

        // 1. LockSession immediately signs out server cookie and audits SessionLocked
        var lockRes = await controller.LockSession();
        Assert.IsType<OkObjectResult>(lockRes);
        Assert.Equal(1, recordingAuth.SignOutCount);
        Assert.Equal(1, await db.AuditLogs.CountAsync(a => a.Action == "SessionLocked"));

        // 2. Unlock with wrong password -> 401 Unauthorized, no SignIn
        var badUnlock = await controller.UnlockSession(new UnlockSessionDto("owner", "WrongPass"));
        Assert.IsType<UnauthorizedObjectResult>(badUnlock);
        Assert.Equal(0, recordingAuth.SignInCount);

        // 3. Unlock with valid password -> 200 OK, re-issues auth cookie, audits SessionUnlocked
        var goodUnlock = await controller.UnlockSession(new UnlockSessionDto("owner", "Correct#123"));
        Assert.IsType<OkObjectResult>(goodUnlock);
        Assert.Equal(1, recordingAuth.SignInCount);
        Assert.Equal("owner", recordingAuth.LastSignedInPrincipal?.FindFirstValue(ClaimTypes.Name));
        Assert.Equal(1, await db.AuditLogs.CountAsync(a => a.Action == "SessionUnlocked"));
    }

    [Fact]
    public void SolutionAndWorkspace_ContainZeroWpfReferences()
    {
        string repoRoot = ResolveRepoRoot();
        string slnContent = File.ReadAllText(Path.Combine(repoRoot, "FleetLedger.sln"));
        Assert.DoesNotContain("FleetLedger.WPF", slnContent, StringComparison.OrdinalIgnoreCase);
        Assert.False(Directory.Exists(Path.Combine(repoRoot, "src", "FleetLedger.WPF")));
    }
}
