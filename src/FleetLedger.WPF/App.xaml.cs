using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure;
using FleetLedger.Infrastructure.Data;
using FleetLedger.WPF.ViewModels;

namespace FleetLedger.WPF;

public partial class App : System.Windows.Application
{
    public static IServiceProvider ServiceProvider { get; private set; } = null!;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        // Global Exception Handling to protect the owner from crash
        AppDomain.CurrentDomain.UnhandledException += (s, args) =>
        {
            try
            {
                var logger = ServiceProvider?.GetService<IAppLogger>();
                logger?.LogCritical($"Unhandled AppDomain exception: {args.ExceptionObject}");
            }
            catch { }

            MessageBox.Show(
                $"An unexpected system error occurred:\n{args.ExceptionObject}",
                "FleetLedger Error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        };

        DispatcherUnhandledException += (s, args) =>
        {
            try
            {
                var logger = ServiceProvider?.GetService<IAppLogger>();
                logger?.LogError($"Dispatcher unhandled error: {args.Exception.Message}", args.Exception);
            }
            catch { }

            MessageBox.Show(
                $"An unhandled application error occurred:\n{args.Exception.Message}",
                "FleetLedger Warning",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            args.Handled = true;
        };

        // Build Configuration
        var configBuilder = new ConfigurationBuilder()
            .SetBasePath(AppDomain.CurrentDomain.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: true, reloadOnChange: true);

        if (Directory.GetCurrentDirectory() != AppDomain.CurrentDomain.BaseDirectory &&
            File.Exists(Path.Combine(Directory.GetCurrentDirectory(), "appsettings.json")))
        {
            configBuilder.AddJsonFile(Path.Combine(Directory.GetCurrentDirectory(), "appsettings.json"), optional: true, reloadOnChange: true);
        }

        var configuration = configBuilder.Build();

        // Configure Services
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddInfrastructure(configuration);

        // Register ViewModels
        services.AddTransient<MainWindowViewModel>();
        services.AddTransient<DashboardViewModel>();
        services.AddTransient<LoginViewModel>();
        services.AddTransient<FirstRunSetupViewModel>();
        services.AddTransient<VehiclesViewModel>();
        services.AddTransient<DriversViewModel>();
        services.AddTransient<AssignmentsViewModel>();
        services.AddTransient<DocumentsViewModel>();
        services.AddTransient<RoutesViewModel>();
        services.AddTransient<BankReconciliationViewModel>();
        services.AddTransient<RemittancesViewModel>();
        services.AddTransient<ExpensesViewModel>();
        services.AddTransient<MaintenanceViewModel>();
        services.AddTransient<ReportsViewModel>();
        services.AddTransient<SettingsViewModel>();
        services.AddTransient<AuditViewModel>();
        services.AddTransient<NotificationsViewModel>();

        // Register Windows
        services.AddSingleton<MainWindow>();

        ServiceProvider = services.BuildServiceProvider();

        // Initialize Database & seed defaults
        try
        {
            using var scope = ServiceProvider.CreateScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<FleetLedgerDbContext>();
            bool seedSampleData = DatabaseInitializationPolicy.ShouldSeedSampleData(configuration);
            await DatabaseInitializer.InitializeAsync(dbContext, seedSampleData: seedSampleData);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"Database connection warning:\n{ex.Message}\n\nPlease ensure MySQL Server is active on port 3306.",
                "FleetLedger Database Notice",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }

        // Trigger non-blocking startup auto-backup if configured
        _ = TriggerStartupBackupAsync();

        // Launch MainWindow
        var mainWindow = ServiceProvider.GetRequiredService<MainWindow>();
        MainWindow = mainWindow;
        mainWindow.Show();
        mainWindow.Activate();
        mainWindow.Focus();
        ShutdownMode = ShutdownMode.OnMainWindowClose;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // Execute shutdown auto-backup with strict 15s timeout
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var task = Task.Run(async () =>
            {
                using var scope = ServiceProvider.CreateScope();
                var settingsService = scope.ServiceProvider.GetRequiredService<ISettingsService>();
                var backupService = scope.ServiceProvider.GetRequiredService<IBackupService>();
                var settings = await settingsService.GetAllSettingsAsync();

                if (settings.AutoBackupSchedule == AutoBackupSchedule.DailyOnExit)
                {
                    string? encPass = settings.EnableBackupEncryption
                        ? await settingsService.GetStoredBackupPasswordAsync()
                        : null;

                    var request = new CreateBackupRequestDto
                    {
                        BackupDirectory = settings.BackupDirectory,
                        BackupType = BackupType.FullAutomatedShutdown,
                        CreatedBy = "SystemShutdown",
                        EncryptionPassword = encPass
                    };

                    var created = await backupService.CreateBackupAsync(request);
                    await backupService.PruneExcessBackupsAsync(settings.BackupDirectory, settings.BackupRetentionCount, created.FileName);
                }
            }, cts.Token);

            task.Wait(TimeSpan.FromSeconds(15));
        }
        catch
        {
            // Shutdown backup error should never block application termination
        }

        base.OnExit(e);
    }

    private static async Task TriggerStartupBackupAsync()
    {
        try
        {
            using var scope = ServiceProvider.CreateScope();
            var settingsService = scope.ServiceProvider.GetRequiredService<ISettingsService>();
            var backupService = scope.ServiceProvider.GetRequiredService<IBackupService>();
            var logger = scope.ServiceProvider.GetRequiredService<IAppLogger>();

            var settings = await settingsService.GetAllSettingsAsync();
            if (settings.AutoBackupSchedule == AutoBackupSchedule.DailyOnStartup ||
                settings.AutoBackupSchedule == AutoBackupSchedule.Every12Hours)
            {
                string? encPass = settings.EnableBackupEncryption
                    ? await settingsService.GetStoredBackupPasswordAsync()
                    : null;

                var outcome = await backupService.CreateStartupBackupIfDueAsync(
                    settings.AutoBackupSchedule,
                    settings.BackupDirectory,
                    settings.StartupBackupCooldownMinutes,
                    settings.BackupRetentionCount,
                    encPass,
                    "SystemStartup");

                if (outcome.Triggered)
                {
                    logger.LogInfo("Daily startup backup completed.", "Backup", "StartupBackup");
                }
            }
        }
        catch (Exception ex)
        {
            try
            {
                var logger = ServiceProvider?.GetService<IAppLogger>();
                logger?.LogWarning($"Startup auto-backup notice: {ex.Message}", "Backup", "StartupBackup");
            }
            catch { }
        }
    }
}
