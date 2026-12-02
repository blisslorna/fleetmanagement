using System;
using FleetLedger.Domain.Common;

namespace FleetLedger.Domain.Entities;

public class Owner : BaseEntity
{
    public string Username { get; set; } = string.Empty;
    public string PasswordHash { get; set; } = string.Empty;
    public string PasswordSalt { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;
    public string? Email { get; set; }
    public string? PhoneNumber { get; set; }
    public string Role { get; set; } = "Owner";
    public DateTime? LastLoginAt { get; set; }
}
