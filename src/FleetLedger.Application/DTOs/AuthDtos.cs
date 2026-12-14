using System;

namespace FleetLedger.Application.DTOs;

public record LoginDto(string Username, string Password, bool RememberMe = false);

public record CreateOwnerDto(string Username, string Password, string FullName, string? Email, string? PhoneNumber);

public record OwnerDto(int Id, string Username, string FullName, string? Email, string? PhoneNumber, string Role, DateTime? LastLoginAt);

public record ForgotPasswordDto(string Email);
public record VerifyCodeDto(string Email, string Code);
public record ResetPasswordDto(string Email, string Code, string NewPassword);
public record UnlockSessionDto(string Username, string Password, bool RememberMe = false);
