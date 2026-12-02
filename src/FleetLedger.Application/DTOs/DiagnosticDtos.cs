using System;
using System.Collections.Generic;
using FleetLedger.Domain.Enums;

namespace FleetLedger.Application.DTOs;

public class DiagnosticItemDto
{
    public string Name { get; set; } = string.Empty;
    public string Category { get; set; } = "Database";
    public DiagnosticStatus Status { get; set; } = DiagnosticStatus.Healthy;
    public long LatencyMs { get; set; }
    public string Details { get; set; } = string.Empty;
    public string? ResolutionSuggestion { get; set; }
}

public class SystemHealthReportDto
{
    public DiagnosticStatus OverallStatus { get; set; } = DiagnosticStatus.Healthy;
    public DateTime EvaluatedAtUtc { get; set; } = DateTime.UtcNow;
    public string ApplicationVersion { get; set; } = string.Empty;
    public int SchemaVersion { get; set; }
    public long DatabaseLatencyMs { get; set; }
    public int TablesVerified { get; set; }
    public long FreeDiskSpaceMb { get; set; }
    public bool BackupDirectoryWritable { get; set; }
    public bool LogDirectoryWritable { get; set; }
    public List<DiagnosticItemDto> Checks { get; set; } = [];
}
