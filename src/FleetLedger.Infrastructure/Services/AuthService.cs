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

    private const int MaxResetAttempts = 5;

    private static string NormalizeResetKey(string email) =>
        (email ?? string.Empty).Trim().ToLowerInvariant();

    public async Task<Result> ForgotPasswordAsync(string email)
    {
        string normalized = NormalizeResetKey(email);
        if (string.IsNullOrWhiteSpace(normalized))
            return Result.Success();

        var owner = await _dbContext.Owners
            .FirstOrDefaultAsync(o => o.Email != null && o.Email.ToLower() == normalized);

        if (owner != null)
        {
            var code = System.Security.Cryptography.RandomNumberGenerator.GetInt32(100000, 1000000).ToString();
            _memoryCache.Set($"pwd_reset_{normalized}", code, TimeSpan.FromMinutes(15));
            _memoryCache.Set($"pwd_reset_attempts_{normalized}", 0, TimeSpan.FromMinutes(15));

            await _auditService.LogAsync(
                "PasswordResetRequested",
                "Owner",
                owner.Id.ToString(),
                null,
                "CodeIssued",
                $"Password reset code issued for account '{owner.Username}'.",
                "System");
        }

        // Uniform generic response regardless of whether email exists (prevents email enumeration)
        return Result.Success();
    }

    public Task<Result> VerifyResetCodeAsync(string email, string code)
    {
        string normalized = NormalizeResetKey(email);
        string codeKey = $"pwd_reset_{normalized}";
        string attemptsKey = $"pwd_reset_attempts_{normalized}";

        if (!_memoryCache.TryGetValue(codeKey, out string? savedCode) || string.IsNullOrEmpty(savedCode))
            return Task.FromResult(Result.Failure("Invalid or expired code."));

        if (string.Equals(savedCode, code?.Trim(), StringComparison.Ordinal))
            return Task.FromResult(Result.Success());

        int attempts = (_memoryCache.TryGetValue(attemptsKey, out int current) ? current : 0) + 1;
        if (attempts >= MaxResetAttempts)
        {
            _memoryCache.Remove(codeKey);
            _memoryCache.Remove(attemptsKey);
            return Task.FromResult(Result.Failure("Too many invalid attempts. Please request a new reset code."));
        }

        _memoryCache.Set(attemptsKey, attempts, TimeSpan.FromMinutes(15));
        return Task.FromResult(Result.Failure("Invalid or expired code."));
    }

    public async Task<Result> ResetPasswordAsync(string email, string code, string newPassword)
    {
        string normalized = NormalizeResetKey(email);
        string codeKey = $"pwd_reset_{normalized}";
        string attemptsKey = $"pwd_reset_attempts_{normalized}";

        if (!_memoryCache.TryGetValue(codeKey, out string? savedCode) || string.IsNullOrEmpty(savedCode))
            return Result.Failure("Invalid or expired code.");

        if (!string.Equals(savedCode, code?.Trim(), StringComparison.Ordinal))
        {
            int attempts = (_memoryCache.TryGetValue(attemptsKey, out int current) ? current : 0) + 1;
            if (attempts >= MaxResetAttempts)
            {
                _memoryCache.Remove(codeKey);
                _memoryCache.Remove(attemptsKey);
                return Result.Failure("Too many invalid attempts. Please request a new reset code.");
            }
            _memoryCache.Set(attemptsKey, attempts, TimeSpan.FromMinutes(15));
            return Result.Failure("Invalid or expired code.");
        }

        if (string.IsNullOrWhiteSpace(newPassword) || newPassword.Length < 6)
            return Result.Failure("Password must be at least 6 characters.");

        var owner = await _dbContext.Owners
            .FirstOrDefaultAsync(o => o.Email != null && o.Email.ToLower() == normalized);
        if (owner == null)
            return Result.Failure("Invalid or expired code.");

        string passwordHash = _passwordHasher.HashPassword(newPassword, out string salt);
        owner.PasswordHash = passwordHash;
        owner.PasswordSalt = salt;
        owner.UpdatedAt = DateTime.UtcNow;

        await _dbContext.SaveChangesAsync();
        _memoryCache.Remove(codeKey);
        _memoryCache.Remove(attemptsKey);

        await _auditService.LogAsync("PasswordReset", "Owner", owner.Id.ToString(), null, null, $"Password reset for '{owner.Username}'.", "System");

        return Result.Success();
    }
}
