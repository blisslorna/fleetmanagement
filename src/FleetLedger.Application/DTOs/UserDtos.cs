namespace FleetLedger.Application.DTOs;

public record CreateUserDto(
    string Username,
    string FullName,
    string Email,
    string PhoneNumber,
    string Role,
    string? Password = null,
    string? ConfirmPassword = null);

public record UpdateUserDto(
    string Username,
    string FullName,
    string? Email,
    string? PhoneNumber,
    string? Role = null);

public record UpdateUserRoleDto(string Role);

public record ResetUserPasswordDto(string NewPassword, string ConfirmNewPassword);
