namespace FleetLedger.Application.DTOs;

public record CreateUserDto(string Username, string FullName, string Email, string PhoneNumber, string Role);
public record UpdateUserRoleDto(string Role);
