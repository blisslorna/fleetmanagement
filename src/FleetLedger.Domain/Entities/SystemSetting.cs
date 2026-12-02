using FleetLedger.Domain.Common;

namespace FleetLedger.Domain.Entities;

public class SystemSetting : BaseEntity
{
    public string SettingKey { get; set; } = string.Empty;
    public string SettingValue { get; set; } = string.Empty;
    public string Category { get; set; } = "General";
    public string? Description { get; set; }
}
