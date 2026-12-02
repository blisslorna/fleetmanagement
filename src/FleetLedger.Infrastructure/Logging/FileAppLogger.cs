using System;
using System.IO;
using System.Text.RegularExpressions;
using FleetLedger.Application.Interfaces;

namespace FleetLedger.Infrastructure.Logging;

public partial class FileAppLogger : IAppLogger
{
    private readonly string _logDirectory;
    private readonly object _lock = new();

    private static readonly Regex PasswordRegex = MyRegex();

    public FileAppLogger(string? customLogDirectory = null)
    {
        _logDirectory = string.IsNullOrWhiteSpace(customLogDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FleetLedger", "Logs")
            : customLogDirectory;

        try
        {
            if (!Directory.Exists(_logDirectory))
            {
                Directory.CreateDirectory(_logDirectory);
            }
        }
        catch
        {
            // Directory creation failure fallback handled defensively
        }
    }

    public void LogInfo(string message, string service = "System", string operation = "General", string? performedBy = null)
    {
        WriteEntry(AppLogLevel.Info, message, null, service, operation, performedBy);
    }

    public void LogWarning(string message, string service = "System", string operation = "General", string? performedBy = null)
    {
        WriteEntry(AppLogLevel.Warning, message, null, service, operation, performedBy);
    }

    public void LogError(string message, Exception? exception = null, string service = "System", string operation = "General", string? performedBy = null)
    {
        WriteEntry(AppLogLevel.Error, message, exception, service, operation, performedBy);
    }

    public void LogCritical(string message, Exception? exception = null, string service = "System", string operation = "General", string? performedBy = null)
    {
        WriteEntry(AppLogLevel.Critical, message, exception, service, operation, performedBy);
    }

    private void WriteEntry(
        AppLogLevel level,
        string message,
        Exception? exception,
        string service,
        string operation,
        string? performedBy)
    {
        try
        {
            string sanitizedMessage = RedactSensitiveData(message);
            string timestamp = DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss.fff");
            string correlationId = Guid.NewGuid().ToString("N")[..8];
            string user = performedBy ?? "System";

            string line = $"[{timestamp}] [{level.ToString().ToUpperInvariant()}] [Corr:{correlationId}] [{service}:{operation}] [User:{user}] {sanitizedMessage}";

            if (exception != null)
            {
                string sanitizedException = RedactSensitiveData(exception.ToString());
                line += $"{Environment.NewLine}    Exception: {exception.GetType().FullName}: {RedactSensitiveData(exception.Message)}{Environment.NewLine}    StackTrace: {sanitizedException}";
            }

            string logFileName = $"fleetledger-{DateTime.UtcNow:yyyyMMdd}.log";
            string logFilePath = Path.Combine(_logDirectory, logFileName);

            lock (_lock)
            {
                File.AppendAllText(logFilePath, line + Environment.NewLine);
            }
        }
        catch
        {
            // Logging failure should never crash the application
        }
    }

    public static string RedactSensitiveData(string input)
    {
        if (string.IsNullOrEmpty(input)) return string.Empty;
        return PasswordRegex.Replace(input, "$1=***REDACTED***");
    }

    [GeneratedRegex(@"(password|pwd|secret|token|passphrase|connectionstring)=[^;,\s]+", RegexOptions.IgnoreCase | RegexOptions.Compiled, "en-KE")]
    private static partial Regex MyRegex();
}
