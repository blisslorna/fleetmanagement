using System;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using FleetLedger.Application.Common;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Common;
using FleetLedger.Domain.Entities;
using FleetLedger.Infrastructure.Data;

using Microsoft.Extensions.Caching.Memory;

namespace FleetLedger.Infrastructure.Services;

public class AuthService(
    FleetLedgerDbContext dbContext,
    IPasswordHasher passwordHasher,
    ISessionService sessionService,
    IAuditService auditService,
    IMemoryCache memoryCache) : IAuthService
{
    private readonly FleetLedgerDbContext _dbContext = dbContext;
    private readonly IPasswordHasher _passwordHasher = passwordHasher;
    private readonly ISessionService _sessionService = sessionService;
    private readonly IAuditService _auditService = auditService;
    private readonly IMemoryCache _memoryCache = memoryCache;

    public async Task<bool> IsFirstRunAsync()
    {
        return !await _dbContext.Owners.AnyAsync();
    }

    public async Task<Result<OwnerDto>> InitializeOwnerAsync(CreateOwnerDto dto)
    {
        if (await _dbContext.Owners.AnyAsync())
            return Result<OwnerDto>.Failure("Owner account already initialized.");

        if (string.IsNullOrWhiteSpace(dto.Username) || dto.Username.Length < 3)
            return Result<OwnerDto>.Failure("Username must be at least 3 characters.");

        if (string.IsNullOrWhiteSpace(dto.Password) || dto.Password.Length < 6)
            return Result<OwnerDto>.Failure("Password must be at least 6 characters.");

        if (string.IsNullOrWhiteSpace(dto.FullName))
            return Result<OwnerDto>.Failure("Full name is required.");

        string passwordHash = _passwordHasher.HashPassword(dto.Password, out string salt);

        var owner = new Owner
        {
            Username = dto.Username.Trim(),
            PasswordHash = passwordHash,
            PasswordSalt = salt,
            FullName = dto.FullName.Trim(),
            Email = dto.Email?.Trim(),
            PhoneNumber = dto.PhoneNumber?.Trim(),
            LastLoginAt = DateTime.UtcNow
        };

        _dbContext.Owners.Add(owner);
        await _dbContext.SaveChangesAsync();

        var ownerDto = new OwnerDto(owner.Id, owner.Username, owner.FullName, owner.Email, owner.PhoneNumber, owner.Role, owner.LastLoginAt);
        _sessionService.SetSession(ownerDto);

        await _auditService.LogAsync(
            action: "OwnerInitialized",
            entity: "Owner",
            entityId: owner.Id.ToString(),
            oldValue: null,
            newValue: owner.Username,
            description: $"Initial owner account '{owner.Username}' created during first-run setup.",
            performedBy: owner.Username);

        return Result<OwnerDto>.Success(ownerDto);
    }

    public async Task<Result<OwnerDto>> LoginAsync(LoginDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.Username) || string.IsNullOrWhiteSpace(dto.Password))
            return Result<OwnerDto>.Failure("Username and password are required.");

        var owner = await _dbContext.Owners.FirstOrDefaultAsync(o => o.Username == dto.Username.Trim());
        if (owner == null)
        {
            await _auditService.LogAsync("FailedLoginAttempt", "Owner", null, null, null, $"Failed login for unknown username '{dto.Username}'.", "System");
            return Result<OwnerDto>.Failure("Invalid username or password.");
        }

        bool isValid = _passwordHasher.VerifyPassword(dto.Password, owner.PasswordHash, owner.PasswordSalt);
        if (!isValid)
        {
            await _auditService.LogAsync("FailedLoginAttempt", "Owner", owner.Id.ToString(), null, null, $"Invalid password entered for '{owner.Username}'.", "System");
            return Result<OwnerDto>.Failure("Invalid username or password.");
        }

        owner.LastLoginAt = DateTime.UtcNow;
        await _dbContext.SaveChangesAsync();

        var ownerDto = new OwnerDto(owner.Id, owner.Username, owner.FullName, owner.Email, owner.PhoneNumber, owner.Role, owner.LastLoginAt);
        _sessionService.SetSession(ownerDto);

        await _auditService.LogAsync("OwnerLogin", "Owner", owner.Id.ToString(), null, null, $"Owner '{owner.Username}' logged in successfully.", owner.Username);

        return Result<OwnerDto>.Success(ownerDto);
    }

    public async Task<Result> ChangePasswordAsync(int ownerId, string currentPassword, string newPassword)
    {
        var owner = await _dbContext.Owners.FindAsync(ownerId);
        if (owner == null)
            return Result.Failure("Owner not found.");

        if (!_passwordHasher.VerifyPassword(currentPassword, owner.PasswordHash, owner.PasswordSalt))
            return Result.Failure("Current password is incorrect.");

        if (string.IsNullOrWhiteSpace(newPassword) || newPassword.Length < 6)
            return Result.Failure("New password must be at least 6 characters.");

        string newHash = _passwordHasher.HashPassword(newPassword, out string newSalt);
        owner.PasswordHash = newHash;
        owner.PasswordSalt = newSalt;
        owner.UpdatedAt = DateTime.UtcNow;

        await _dbContext.SaveChangesAsync();

        await _auditService.LogAsync("PasswordChanged", "Owner", owner.Id.ToString(), null, null, $"Password changed for owner '{owner.Username}'.", owner.Username);

        return Result.Success();
    }

    public async Task<Result> ForgotPasswordAsync(string email)
    {
        var owner = await _dbContext.Owners.FirstOrDefaultAsync(o => o.Email == email.Trim());
        if (owner == null)
            return Result.Failure("Email not found in the system.");

        var code = new Random().Next(100000, 999999).ToString();
        _memoryCache.Set($"pwd_reset_{email}", code, TimeSpan.FromMinutes(15));

        // Simulate sending email (in a real app, send via SMTP/SendGrid)
        Console.WriteLine($"[SIMULATED EMAIL] Password reset code for {email}: {code}");

        return Result.Success();
    }

    public Task<Result> VerifyResetCodeAsync(string email, string code)
    {
        if (_memoryCache.TryGetValue($"pwd_reset_{email}", out string? savedCode) && savedCode == code)
            return Task.FromResult(Result.Success());
        
        return Task.FromResult(Result.Failure("Invalid or expired code."));
    }

    public async Task<Result> ResetPasswordAsync(string email, string code, string newPassword)
    {
        if (!_memoryCache.TryGetValue($"pwd_reset_{email}", out string? savedCode) || savedCode != code)
            return Result.Failure("Invalid or expired code.");

        if (newPassword.Length < 6)
            return Result.Failure("Password must be at least 6 characters.");

        var owner = await _dbContext.Owners.FirstOrDefaultAsync(o => o.Email == email.Trim());
        if (owner == null)
            return Result.Failure("Email not found.");

        string passwordHash = _passwordHasher.HashPassword(newPassword, out string salt);
        owner.PasswordHash = passwordHash;
        owner.PasswordSalt = salt;

        await _dbContext.SaveChangesAsync();
        _memoryCache.Remove($"pwd_reset_{email}");

        await _auditService.LogAsync("PasswordReset", "Owner", owner.Id.ToString(), null, null, $"Password reset for '{owner.Username}'.", "System");

        return Result.Success();
    }
}
