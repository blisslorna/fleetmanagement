using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using FleetLedger.Application.Interfaces;

namespace FleetLedger.Infrastructure.Backup;

public class MySqlNativeDumper(IAppLogger logger)
{
    private readonly IAppLogger _logger = logger;

    public static string? LocateBinary(string binaryName)
    {
        string exeName = OperatingSystem.IsWindows() ? $"{binaryName}.exe" : binaryName;

        // 1. Check PATH
        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrEmpty(pathEnv))
        {
            foreach (string path in pathEnv.Split(Path.PathSeparator))
            {
                string fullPath = Path.Combine(path.Trim(), exeName);
                if (File.Exists(fullPath)) return fullPath;
            }
        }

        // 2. Check standard Windows MySQL installation paths
        if (OperatingSystem.IsWindows())
        {
            string[] standardPaths =
            [
                @"C:\Program Files\MySQL\MySQL Server 8.0\bin",
                @"C:\Program Files\MySQL\MySQL Server 8.4\bin",
                @"C:\Program Files (x86)\MySQL\MySQL Server 8.0\bin",
                @"C:\xampp\mysql\bin"
            ];

            foreach (string dir in standardPaths)
            {
                string fullPath = Path.Combine(dir, exeName);
                if (File.Exists(fullPath)) return fullPath;
            }
        }

        return null;
    }

    public async Task<string?> TryDumpAsync(string server, int port, string database, string user, string password)
    {
        string? mysqldumpPath = LocateBinary("mysqldump");
        if (string.IsNullOrEmpty(mysqldumpPath))
        {
            _logger.LogInfo("Native mysqldump binary not detected on PATH. Using Pure C# Metadata Dumper.", "Backup", "LocateBinary");
            return null;
        }

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = mysqldumpPath,
                Arguments = $"--host={server} --port={port} --user={user} --single-transaction --routines --triggers --databases {database}",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8
            };

            if (!string.IsNullOrEmpty(password))
            {
                psi.EnvironmentVariables["MYSQL_PWD"] = password;
            }

            using var process = new Process { StartInfo = psi };
            process.Start();

            string output = await process.StandardOutput.ReadToEndAsync();
            string error = await process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();

            if (process.ExitCode == 0 && !string.IsNullOrWhiteSpace(output))
            {
                _logger.LogInfo($"Native mysqldump completed successfully ({output.Length} chars).", "Backup", "NativeDump");
                return output;
            }

            _logger.LogWarning($"Native mysqldump exited with code {process.ExitCode}: {error}. Falling back to C# Dumper.", "Backup", "NativeDump");
            return null;
        }
        catch (Exception ex)
        {
            _logger.LogWarning($"Exception running native mysqldump: {ex.Message}. Falling back to C# Dumper.", "Backup", "NativeDump");
            return null;
        }
    }
}
