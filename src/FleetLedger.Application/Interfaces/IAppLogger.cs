using System;

namespace FleetLedger.Application.Interfaces;

public enum AppLogLevel
{
    Info = 1,
    Warning = 2,
    Error = 3,
    Critical = 4
}

public interface IAppLogger
{
    void LogInfo(string message, string service = "System", string operation = "General", string? performedBy = null);
    void LogWarning(string message, string service = "System", string operation = "General", string? performedBy = null);
    void LogError(string message, Exception? exception = null, string service = "System", string operation = "General", string? performedBy = null);
    void LogCritical(string message, Exception? exception = null, string service = "System", string operation = "General", string? performedBy = null);
}
