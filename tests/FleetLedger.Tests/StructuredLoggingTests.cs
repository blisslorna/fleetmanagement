using System;
using System.IO;
using Xunit;
using FleetLedger.Infrastructure.Logging;

namespace FleetLedger.Tests;

public class StructuredLoggingTests
{
    [Fact]
    public void RedactSensitiveData_MasksPasswordsAndSecrets()
    {
        // Arrange
        string sensitive1 = "Server=localhost;Database=fleetledger;Uid=root;Password=SuperSecret123!;";
        string sensitive2 = "Error during token generation: token=eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9";
        string sensitive3 = "User configured secret=MySuperVaultKey_2026 for backup service";

        // Act
        string redacted1 = FileAppLogger.RedactSensitiveData(sensitive1);
        string redacted2 = FileAppLogger.RedactSensitiveData(sensitive2);
        string redacted3 = FileAppLogger.RedactSensitiveData(sensitive3);

        // Assert
        Assert.DoesNotContain("SuperSecret123!", redacted1);
        Assert.Contains("Password=***REDACTED***", redacted1);

        Assert.DoesNotContain("eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9", redacted2);
        Assert.Contains("token=***REDACTED***", redacted2);

        Assert.DoesNotContain("MySuperVaultKey_2026", redacted3);
        Assert.Contains("secret=***REDACTED***", redacted3);
    }

    [Fact]
    public void FileAppLogger_WritesFormattedEntry_ToDailyLogFile()
    {
        // Arrange
        string tempDir = Path.Combine(Path.GetTempPath(), "FleetLedgerLogTest", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            var logger = new FileAppLogger(tempDir);

            // Act
            logger.LogInfo("Daily remittance batch processed successfully", "RemittanceService", "ProcessBatch", "FleetAdmin");
            logger.LogWarning("Potential duplicate payment detected", "PaymentService", "AllocatePayment");
            logger.LogError("Database connection timed out", new TimeoutException("Socket timed out"), "Database", "Connect");

            // Assert
            string expectedFileName = $"fleetledger-{DateTime.UtcNow:yyyyMMdd}.log";
            string logFilePath = Path.Combine(tempDir, expectedFileName);

            Assert.True(File.Exists(logFilePath));
            string content = File.ReadAllText(logFilePath);

            Assert.Contains("[INFO]", content);
            Assert.Contains("[WARNING]", content);
            Assert.Contains("[ERROR]", content);
            Assert.Contains("[RemittanceService:ProcessBatch]", content);
            Assert.Contains("[User:FleetAdmin]", content);
            Assert.Contains("Daily remittance batch processed successfully", content);
            Assert.Contains("TimeoutException", content);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }
}
