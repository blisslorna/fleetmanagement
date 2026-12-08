using System.Threading.Tasks;
using FleetLedger.Application.DTOs;

namespace FleetLedger.Application.Interfaces;

public interface ISettingsService
{
    Task<SystemSettingsGroupDto> GetAllSettingsAsync();
    Task<string> GetSettingValueAsync(string key, string defaultValue = "");
    Task SaveSettingsAsync(SystemSettingsGroupDto settings, string updatedBy = "Owner");
    Task SaveSettingsAsync(SystemSettingsGroupDto settings, string updatedBy, string? clientIpAddress)
        => SaveSettingsAsync(settings, updatedBy);
    Task<bool> ChangeOwnerPasswordAsync(string currentPassword, string newPassword);
    Task<bool> SetLocalBackupPasswordAsync(string password);
    Task<bool> ClearLocalBackupPasswordAsync();
    Task<string?> GetStoredBackupPasswordAsync();
    Task<bool> TestDatabaseConnectionAsync(string connectionString);
}
