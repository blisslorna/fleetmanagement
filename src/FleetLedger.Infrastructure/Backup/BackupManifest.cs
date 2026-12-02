using System;
using System.Text.Json;
using FleetLedger.Application.Common;
using FleetLedger.Domain.Enums;

namespace FleetLedger.Infrastructure.Backup;

public class BackupManifest
{
    public string ApplicationVersion { get; set; } = AppVersionInfo.Version;
    public string BuildNumber { get; set; } = AppVersionInfo.BuildNumber;
    public int SchemaVersion { get; set; } = AppVersionInfo.ApplicationSchemaVersion;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public string CreatedBy { get; set; } = "Owner";
    public string DatabaseName { get; set; } = "fleetledgerdb";
    public BackupType BackupType { get; set; } = BackupType.FullManual;
    public string DatabaseEngine { get; set; } = "MySQL";
    public string DatabaseEngineVersion { get; set; } = "8.0+";
    public int TableCount { get; set; }
    public string PayloadSha256 { get; set; } = string.Empty;

    public string ToJson()
    {
        return JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
    }

    public static BackupManifest FromJson(string json)
    {
        return JsonSerializer.Deserialize<BackupManifest>(json)
               ?? throw new InvalidOperationException("Failed to deserialize backup manifest JSON.");
    }
}
