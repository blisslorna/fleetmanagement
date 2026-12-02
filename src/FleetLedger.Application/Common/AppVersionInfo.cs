using System;

namespace FleetLedger.Application.Common;

public static class AppVersionInfo
{
    public const string ApplicationName = "FleetLedger";
    public const string Version = "1.0.0";
    public const string BuildNumber = "2026.09.22";
    public const int ApplicationSchemaVersion = 1;
    public const string Tagline = "Manage Your Fleet. Track Every Payment.";

    public static string DisplayVersion => $"{ApplicationName} v{Version} (Build {BuildNumber}, Schema v{ApplicationSchemaVersion})";
}
