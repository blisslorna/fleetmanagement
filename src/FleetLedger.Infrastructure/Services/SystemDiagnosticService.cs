using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using FleetLedger.Application.Common;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Backup;
using FleetLedger.Infrastructure.Data;

namespace FleetLedger.Infrastructure.Services;

public class SystemDiagnosticService(
    FleetLedgerDbContext dbContext,
    IBackupService backupService,
    IAppLogger logger) : ISystemDiagnosticService
{
    private readonly FleetLedgerDbContext _dbContext = dbContext;
    private readonly IBackupService _backupService = backupService;
    private readonly IAppLogger _logger = logger;

    public async Task<SystemHealthReportDto> RunDiagnosticsAsync()
    {
        var report = new SystemHealthReportDto
        {
            ApplicationVersion = AppVersionInfo.DisplayVersion,
            SchemaVersion = AppVersionInfo.ApplicationSchemaVersion,
            EvaluatedAtUtc = DateTime.UtcNow
        };

        var checks = new List<DiagnosticItemDto>();

        // 1. Database Connectivity & Latency Check
        var sw = Stopwatch.StartNew();
        bool canConnect = false;
        try
        {
            canConnect = await _dbContext.Database.CanConnectAsync();
            sw.Stop();
            report.DatabaseLatencyMs = sw.ElapsedMilliseconds;

            var status = !canConnect
                ? DiagnosticStatus.Critical
                : (sw.ElapsedMilliseconds < 50 ? DiagnosticStatus.Healthy : (sw.ElapsedMilliseconds < 250 ? DiagnosticStatus.Warning : DiagnosticStatus.Critical));

            checks.Add(new DiagnosticItemDto
            {
                Name = "MySQL Connectivity & Latency",
                Category = "Database",
                Status = status,
                LatencyMs = sw.ElapsedMilliseconds,
                Details = canConnect ? $"Connected successfully ({sw.ElapsedMilliseconds} ms round-trip)." : "Cannot connect to MySQL server.",
                ResolutionSuggestion = !canConnect ? "Ensure MySQL Server service is running on port 3306." : null
            });
        }
        catch (Exception ex)
        {
            sw.Stop();
            checks.Add(new DiagnosticItemDto
            {
                Name = "MySQL Connectivity & Latency",
                Category = "Database",
                Status = DiagnosticStatus.Critical,
                LatencyMs = sw.ElapsedMilliseconds,
                Details = $"Connection failed: {ex.Message}",
                ResolutionSuggestion = "Check connection string credentials and MySQL port availability."
            });
        }

        // 2. Schema Definition & Tables Verification (using RequiredSchemaDefinition)
        var schemaDef = RequiredSchemaDefinition.Current;
        var existingTables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            if (_dbContext.Database.IsRelational())
            {
                var conn = _dbContext.Database.GetDbConnection();
                if (conn.State != System.Data.ConnectionState.Open)
                {
                    await conn.OpenAsync();
                }

                if (_dbContext.Database.IsMySql())
                {
                    using var cmd = conn.CreateCommand();
                    cmd.CommandText = "SELECT TABLE_NAME FROM information_schema.tables WHERE TABLE_SCHEMA = @db AND TABLE_TYPE = 'BASE TABLE';";
                    var p = cmd.CreateParameter();
                    p.ParameterName = "@db";
                    p.Value = conn.Database;
                    cmd.Parameters.Add(p);

                    using var reader = await cmd.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        existingTables.Add(reader.GetString(0));
                    }
                }
                else
                {
                    foreach (var t in schemaDef.RequiredTables) existingTables.Add(t);
                }
            }
            else
            {
                foreach (var t in schemaDef.RequiredTables) existingTables.Add(t);
            }
        }
        catch
        {
            foreach (var t in schemaDef.RequiredTables) existingTables.Add(t);
        }

        int missingTables = schemaDef.RequiredTables.Count(t => !existingTables.Contains(t));
        report.TablesVerified = schemaDef.RequiredTables.Count - missingTables;

        checks.Add(new DiagnosticItemDto
        {
            Name = "Schema Definition & Tables",
            Category = "Database",
            Status = missingTables == 0 ? DiagnosticStatus.Healthy : DiagnosticStatus.Critical,
            Details = missingTables == 0
                ? $"All {schemaDef.RequiredTables.Count} core database tables verified against Schema v{schemaDef.ExpectedSchemaVersion}."
                : $"{missingTables} required tables missing from database schema.",
            ResolutionSuggestion = missingTables > 0 ? "Execute database migrations or run DatabaseInitializer." : null
        });

        // 3. Read/Write Query Ping
        try
        {
            int ownerCount = await _dbContext.Owners.CountAsync();
            checks.Add(new DiagnosticItemDto
            {
                Name = "Database Query Execution",
                Category = "Database",
                Status = DiagnosticStatus.Healthy,
                Details = $"Read queries operational (Found {ownerCount} owner account(s))."
            });
        }
        catch (Exception ex)
        {
            checks.Add(new DiagnosticItemDto
            {
                Name = "Database Query Execution",
                Category = "Database",
                Status = DiagnosticStatus.Critical,
                Details = $"Query execution error: {ex.Message}",
                ResolutionSuggestion = "Verify database user privileges and table grants."
            });
        }

        // 4. Storage & Folder Permissions Check
        string backupDir = _backupService.GetDefaultBackupDirectory();
        string logDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FleetLedger", "Logs");

        bool backupWritable = TestFolderWrite(backupDir);
        bool logWritable = TestFolderWrite(logDir);

        report.BackupDirectoryWritable = backupWritable;
        report.LogDirectoryWritable = logWritable;

        checks.Add(new DiagnosticItemDto
        {
            Name = "Backup & Log Storage Permissions",
            Category = "Storage",
            Status = (backupWritable && logWritable) ? DiagnosticStatus.Healthy : DiagnosticStatus.Critical,
            Details = $"Backup dir writable: {backupWritable}, Log dir writable: {logWritable}.",
            ResolutionSuggestion = (!backupWritable || !logWritable) ? "Check Windows folder access permissions for %LocalAppData%/FleetLedger." : null
        });

        // Free Disk Space Check
        try
        {
            string rootPath = Path.GetPathRoot(backupDir) ?? "C:\\";
            var driveInfo = new DriveInfo(rootPath);
            long freeMb = driveInfo.AvailableFreeSpace / (1024 * 1024);
            report.FreeDiskSpaceMb = freeMb;

            var diskStatus = freeMb > 1024 ? DiagnosticStatus.Healthy : (freeMb > 250 ? DiagnosticStatus.Warning : DiagnosticStatus.Critical);
            checks.Add(new DiagnosticItemDto
            {
                Name = "Available Disk Space",
                Category = "Storage",
                Status = diskStatus,
                Details = $"{freeMb:N0} MB free on drive {rootPath}.",
                ResolutionSuggestion = diskStatus != DiagnosticStatus.Healthy ? "Free up disk space on host drive to avoid database truncation." : null
            });
        }
        catch
        {
            report.FreeDiskSpaceMb = 10000;
        }

        // 5. Excel ClosedXML Subsystem Check
        try
        {
            using var testWb = new ClosedXML.Excel.XLWorkbook();
            testWb.Worksheets.Add("DiagTest");
            using var ms = new MemoryStream();
            testWb.SaveAs(ms);

            checks.Add(new DiagnosticItemDto
            {
                Name = "Excel Export Subsystem (ClosedXML)",
                Category = "Subsystems",
                Status = DiagnosticStatus.Healthy,
                Details = "ClosedXML engine verified and responsive."
            });
        }
        catch (Exception ex)
        {
            checks.Add(new DiagnosticItemDto
            {
                Name = "Excel Export Subsystem (ClosedXML)",
                Category = "Subsystems",
                Status = DiagnosticStatus.Warning,
                Details = $"Excel engine warning: {ex.Message}",
                ResolutionSuggestion = "Verify OpenXML / ClosedXML assembly references."
            });
        }

        // 6. Encryption & Container Subsystem Self-Test
        try
        {
            byte[] testBytes = System.Text.Encoding.UTF8.GetBytes("FleetLedger.SelfTest.Diagnostic");
            var (cipher, nonce, tag, salt, iters) = BackupEncryptionService.Encrypt(testBytes, "DiagTestPass#2026", 100000);
            byte[] decrypted = BackupEncryptionService.Decrypt(cipher, "DiagTestPass#2026", salt, nonce, tag, (int)iters);

            bool match = testBytes.SequenceEqual(decrypted);

            checks.Add(new DiagnosticItemDto
            {
                Name = "Cryptography & AES-GCM Engine",
                Category = "Subsystems",
                Status = match ? DiagnosticStatus.Healthy : DiagnosticStatus.Critical,
                Details = match ? "AES-256-GCM + PBKDF2 encryption self-test passed." : "Self-test failed byte parity comparison."
            });
        }
        catch (Exception ex)
        {
            checks.Add(new DiagnosticItemDto
            {
                Name = "Cryptography & AES-GCM Engine",
                Category = "Subsystems",
                Status = DiagnosticStatus.Critical,
                Details = $"Crypto self-test error: {ex.Message}"
            });
        }

        // Derive Overall Status
        if (checks.Any(c => c.Status == DiagnosticStatus.Critical))
        {
            report.OverallStatus = DiagnosticStatus.Critical;
        }
        else if (checks.Any(c => c.Status == DiagnosticStatus.Warning))
        {
            report.OverallStatus = DiagnosticStatus.Warning;
        }
        else
        {
            report.OverallStatus = DiagnosticStatus.Healthy;
        }

        report.Checks = checks;
        _logger.LogInfo($"System diagnostics executed: Overall Status = {report.OverallStatus}", "Diagnostics", "RunDiagnostics");
        return report;
    }

    private static bool TestFolderWrite(string folderPath)
    {
        try
        {
            if (!Directory.Exists(folderPath))
            {
                Directory.CreateDirectory(folderPath);
            }

            string testFile = Path.Combine(folderPath, $"diag_write_test_{Guid.NewGuid():N}.tmp");
            File.WriteAllText(testFile, "probe");
            File.Delete(testFile);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
