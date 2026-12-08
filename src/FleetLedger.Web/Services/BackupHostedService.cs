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
            if (settings.AutoBackupSchedule == AutoBackupSchedule.Disabled ||
                settings.AutoBackupSchedule == AutoBackupSchedule.DailyOnExit)
            {
                return;
            }

            string? encPass = settings.EnableBackupEncryption
                ? await settingsService.GetStoredBackupPasswordAsync()
                : null;

            string backupDir = string.IsNullOrWhiteSpace(settings.BackupDirectory)
                ? backupService.GetDefaultBackupDirectory()
                : settings.BackupDirectory;

            var outcome = await backupService.CreateStartupBackupIfDueAsync(
                settings.AutoBackupSchedule,
                backupDir,
                settings.StartupBackupCooldownMinutes,
                settings.BackupRetentionCount,
                encPass,
                "ServerScheduledJob");

            if (outcome.Triggered)
            {
                _logger.LogInfo(
                    $"Scheduled server database backup completed: {outcome.CreatedBackup?.FileName} ({outcome.CreatedBackup?.FormattedSize})",
                    "Backup",
                    "ScheduledBackup");
            }
        }
        catch (Exception ex)
        {
            _logger.LogError($"Scheduled backup execution error: {ex.Message}", ex, "Backup", "ScheduledBackup");
        }
    }
}
