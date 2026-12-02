using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Enums;

namespace FleetLedger.Web.Services;

public class BackupHostedService(IServiceProvider serviceProvider, IAppLogger logger) : BackgroundService
{
    private readonly IServiceProvider _serviceProvider = serviceProvider;
    private readonly IAppLogger _logger = logger;
    private DateTime _lastBackupDateUtc = DateTime.MinValue;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInfo("FleetLedger Server Backup Background Service initialized.", "Backup", "ServiceStart");

        // Initial check on startup
        await CheckAndRunScheduledBackupAsync();

        // Check hourly
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));

        while (!stoppingToken.IsCancellationRequested && await timer.WaitForNextTickAsync(stoppingToken))
        {
            await CheckAndRunScheduledBackupAsync();
        }
    }

    private async Task CheckAndRunScheduledBackupAsync()
    {
        try
        {
            using var scope = _serviceProvider.CreateScope();
            var settingsService = scope.ServiceProvider.GetRequiredService<ISettingsService>();
            var backupService = scope.ServiceProvider.GetRequiredService<IBackupService>();

            var settings = await settingsService.GetAllSettingsAsync();

            // Run if scheduled daily and hasn't run today
            if (settings.AutoBackupSchedule != AutoBackupSchedule.Disabled)
            {
                if (_lastBackupDateUtc.Date < DateTime.UtcNow.Date)
                {
                    _logger.LogInfo("Triggering scheduled server database backup...", "Backup", "ScheduledBackup");

                    string? encPass = settings.EnableBackupEncryption
                        ? await settingsService.GetStoredBackupPasswordAsync()
                        : null;

                    string backupDir = string.IsNullOrWhiteSpace(settings.BackupDirectory)
                        ? backupService.GetDefaultBackupDirectory()
                        : settings.BackupDirectory;

                    var request = new CreateBackupRequestDto
                    {
                        BackupDirectory = backupDir,
                        BackupType = BackupType.FullAutomatedStartup,
                        CreatedBy = "ServerScheduledJob",
                        EncryptionPassword = encPass
                    };

                    await backupService.CreateBackupAsync(request);
                    await backupService.EnforceRetentionPolicyAsync(backupDir, settings.BackupRetentionCount);

                    _lastBackupDateUtc = DateTime.UtcNow;
                    _logger.LogInfo("Scheduled server database backup completed successfully.", "Backup", "ScheduledBackup");
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError($"Scheduled backup execution error: {ex.Message}", ex, "Backup", "ScheduledBackup");
        }
    }
}
