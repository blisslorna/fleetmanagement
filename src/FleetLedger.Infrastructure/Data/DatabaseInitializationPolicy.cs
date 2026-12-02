using System;
using Microsoft.Extensions.Configuration;

namespace FleetLedger.Infrastructure.Data;

/// <summary>
/// Fail-closed, conflict-rejecting runtime environment policy for sample operational data seeding.
/// Missing, empty, unrecognized, Production/Staging, or conflicting environment settings always disable sample seeding.
/// </summary>
public static class DatabaseInitializationPolicy
{
    public static bool ShouldSeedSampleData(
        IConfiguration? configuration = null,
        Func<string, string?>? getEnvironmentVariable = null)
    {
        var readEnv = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;

        string?[] rawSources =
        [
            readEnv("FLEETLEDGER_ENVIRONMENT"),
            readEnv("DOTNET_ENVIRONMENT"),
            readEnv("ASPNETCORE_ENVIRONMENT"),
            configuration?["Environment"],
            configuration?["FleetLedger:Environment"]
        ];

        bool hasDevelopment = false;

        foreach (var raw in rawSources)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            string normalized = raw.Trim();
            if (!string.Equals(normalized, "Development", StringComparison.OrdinalIgnoreCase))
            {
                // Any non-Development value (Production, Staging, Testing, invalid, or conflicting) fails closed.
                return false;
            }

            hasDevelopment = true;
        }

        return hasDevelopment;
    }
}
