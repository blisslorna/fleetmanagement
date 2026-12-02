using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.Input;
using FleetLedger.Application.Common;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Enums;

namespace FleetLedger.WPF.ViewModels;

public class SettingsViewModel : ViewModelBase
{
    private readonly ISettingsService _settingsService;
    private readonly IBackupService _backupService;
    private readonly ISystemDiagnosticService _diagnosticService;
    private readonly IAppLogger _logger;
    private readonly ISessionService _sessionService;

    private SystemSettingsGroupDto _settings = new();
    public SystemSettingsGroupDto Settings
    {
        get => _settings;
        set => SetProperty(ref _settings, value);
    }

    private ObservableCollection<BackupMetadataDto> _backups = [];
    public ObservableCollection<BackupMetadataDto> Backups
    {
        get => _backups;
        set => SetProperty(ref _backups, value);
    }

    private BackupMetadataDto? _selectedBackup;
    public BackupMetadataDto? SelectedBackup
    {
        get => _selectedBackup;
        set => SetProperty(ref _selectedBackup, value);
    }

    private SystemHealthReportDto? _diagnosticsReport;
    public SystemHealthReportDto? DiagnosticsReport
    {
        get => _diagnosticsReport;
        set => SetProperty(ref _diagnosticsReport, value);
    }

    private bool _isDiagnosticsRunning;
    public bool IsDiagnosticsRunning
    {
        get => _isDiagnosticsRunning;
        set => SetProperty(ref _isDiagnosticsRunning, value);
    }

    private bool _isBackupInProgress;
    public bool IsBackupInProgress
    {
        get => _isBackupInProgress;
        set => SetProperty(ref _isBackupInProgress, value);
    }

    private string _backupStatusMessage = string.Empty;
    public string BackupStatusMessage
    {
        get => _backupStatusMessage;
        set => SetProperty(ref _backupStatusMessage, value);
    }

    // Password Management
    private string _currentPassword = string.Empty;
    public string CurrentPassword
    {
        get => _currentPassword;
        set => SetProperty(ref _currentPassword, value);
    }

    private string _newPassword = string.Empty;
    public string NewPassword
    {
        get => _newPassword;
        set => SetProperty(ref _newPassword, value);
    }

    private string _confirmNewPassword = string.Empty;
    public string ConfirmNewPassword
    {
        get => _confirmNewPassword;
        set => SetProperty(ref _confirmNewPassword, value);
    }

    private string _passwordChangeMessage = string.Empty;
    public string PasswordChangeMessage
    {
        get => _passwordChangeMessage;
        set => SetProperty(ref _passwordChangeMessage, value);
    }

    // Backup Encryption Password
    private string _newBackupPassword = string.Empty;
    public string NewBackupPassword
    {
        get => _newBackupPassword;
        set => SetProperty(ref _newBackupPassword, value);
    }

    private string _confirmBackupPassword = string.Empty;
    public string ConfirmBackupPassword
    {
        get => _confirmBackupPassword;
        set => SetProperty(ref _confirmBackupPassword, value);
    }

    private string _backupPasswordMessage = string.Empty;
    public string BackupPasswordMessage
    {
        get => _backupPasswordMessage;
        set => SetProperty(ref _backupPasswordMessage, value);
    }

    // Restore Dialog
    private string _restorePassword = string.Empty;
    public string RestorePassword
    {
        get => _restorePassword;
        set => SetProperty(ref _restorePassword, value);
    }

    public static string AppVersionDisplay => AppVersionInfo.DisplayVersion;

    // Commands
    public IAsyncRelayCommand LoadSettingsCommand { get; }
    public IAsyncRelayCommand SaveSettingsCommand { get; }
    public IAsyncRelayCommand CreateBackupNowCommand { get; }
    public IAsyncRelayCommand RestoreSelectedBackupCommand { get; }
    public IAsyncRelayCommand DeleteSelectedBackupCommand { get; }
    public IAsyncRelayCommand ChangePasswordCommand { get; }
    public IAsyncRelayCommand SetBackupPasswordCommand { get; }
    public IAsyncRelayCommand ClearBackupPasswordCommand { get; }
    public IAsyncRelayCommand RunDiagnosticsCommand { get; }
    public IAsyncRelayCommand TestConnectionCommand { get; }

    public SettingsViewModel(
        ISettingsService settingsService,
        IBackupService backupService,
        ISystemDiagnosticService diagnosticService,
        IAppLogger logger,
        ISessionService sessionService)
    {
        _settingsService = settingsService;
        _backupService = backupService;
        _diagnosticService = diagnosticService;
        _logger = logger;
        _sessionService = sessionService;

        LoadSettingsCommand = new AsyncRelayCommand(ExecuteLoadSettingsAsync);
        SaveSettingsCommand = new AsyncRelayCommand(ExecuteSaveSettingsAsync);
        CreateBackupNowCommand = new AsyncRelayCommand(ExecuteCreateBackupNowAsync);
        RestoreSelectedBackupCommand = new AsyncRelayCommand(ExecuteRestoreSelectedBackupAsync);
        DeleteSelectedBackupCommand = new AsyncRelayCommand(ExecuteDeleteSelectedBackupAsync);
        ChangePasswordCommand = new AsyncRelayCommand(ExecuteChangePasswordAsync);
        SetBackupPasswordCommand = new AsyncRelayCommand(ExecuteSetBackupPasswordAsync);
        ClearBackupPasswordCommand = new AsyncRelayCommand(ExecuteClearBackupPasswordAsync);
        RunDiagnosticsCommand = new AsyncRelayCommand(ExecuteRunDiagnosticsAsync);
        TestConnectionCommand = new AsyncRelayCommand(ExecuteTestConnectionAsync);
    }

    public async Task InitializeAsync()
    {
        await ExecuteLoadSettingsAsync();
    }

    private async Task ExecuteLoadSettingsAsync()
    {
        IsBusy = true;
        try
        {
            Settings = await _settingsService.GetAllSettingsAsync();
            if (string.IsNullOrWhiteSpace(Settings.BackupDirectory))
            {
                Settings.BackupDirectory = _backupService.GetDefaultBackupDirectory();
            }

            var history = await _backupService.GetBackupHistoryAsync(Settings.BackupDirectory);
            Backups = [.. history];

            StatusMessage = "Settings loaded.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed to load settings: {ex.Message}";
            _logger.LogError(StatusMessage, ex, "Settings", "Load");
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task ExecuteSaveSettingsAsync()
    {
        IsBusy = true;
        try
        {
            string owner = _sessionService.CurrentOwner?.Username ?? "Owner";
            await _settingsService.SaveSettingsAsync(Settings, owner);
            StatusMessage = "System settings saved successfully.";

            // Run retention check if count changed
            await _backupService.EnforceRetentionPolicyAsync(Settings.BackupDirectory, Settings.BackupRetentionCount);
        }
        catch (Exception ex)
        {
            StatusMessage = $"Save error: {ex.Message}";
            _logger.LogError(StatusMessage, ex, "Settings", "Save");
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task ExecuteCreateBackupNowAsync()
    {
        IsBackupInProgress = true;
        BackupStatusMessage = "Creating backup archive...";
        try
        {
            string? encPass = null;
            if (Settings.EnableBackupEncryption)
            {
                encPass = await _settingsService.GetStoredBackupPasswordAsync();
                if (string.IsNullOrEmpty(encPass))
                {
                    encPass = NewBackupPassword;
                }
            }

            string owner = _sessionService.CurrentOwner?.Username ?? "Owner";
            var request = new CreateBackupRequestDto
            {
                BackupDirectory = Settings.BackupDirectory,
                BackupType = BackupType.FullManual,
                CreatedBy = owner,
                EncryptionPassword = encPass
            };

            var meta = await _backupService.CreateBackupAsync(request);
            BackupStatusMessage = $"Backup created: {meta.FileName} ({meta.FormattedSize})";

            // Refresh history
            var history = await _backupService.GetBackupHistoryAsync(Settings.BackupDirectory);
            Backups = [.. history];
        }
        catch (Exception ex)
        {
            BackupStatusMessage = $"Backup failed: {ex.Message}";
            _logger.LogError(BackupStatusMessage, ex, "Settings", "CreateBackup");
        }
        finally
        {
            IsBackupInProgress = false;
        }
    }

    private async Task ExecuteRestoreSelectedBackupAsync()
    {
        if (SelectedBackup == null)
        {
            MessageBox.Show("Please select a backup from the history list to restore.", "Select Backup", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var confirmResult = MessageBox.Show(
            $"WARNING: Restoring will replace the live database with backup:\n'{SelectedBackup.FileName}' ({SelectedBackup.CreatedAtUtc:yyyy-MM-dd HH:mm} UTC).\n\n" +
            "A verified safety snapshot will be created automatically before any changes are made.\n\n" +
            "Are you sure you want to proceed with database restoration?",
            "Confirm Database Restore",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (confirmResult != MessageBoxResult.Yes) return;

        IsBackupInProgress = true;
        BackupStatusMessage = "Restoring database... Please do not close FleetLedger.";

        try
        {
            string? pass = null;
            if (SelectedBackup.IsEncrypted)
            {
                pass = await _settingsService.GetStoredBackupPasswordAsync();
                if (string.IsNullOrEmpty(pass))
                {
                    pass = RestorePassword;
                }

                if (string.IsNullOrEmpty(pass))
                {
                    MessageBox.Show("This backup is encrypted. Please enter the decryption password in the field provided.", "Password Required", MessageBoxButton.OK, MessageBoxImage.Warning);
                    BackupStatusMessage = "Restore aborted: Encryption password required.";
                    return;
                }
            }

            string owner = _sessionService.CurrentOwner?.Username ?? "Owner";
            var request = new RestoreBackupRequestDto
            {
                BackupFilePath = SelectedBackup.FullPath,
                DecryptionPassword = pass,
                CreateSafetySnapshot = true,
                RestoredBy = owner
            };

            var result = await _backupService.RestoreBackupAsync(request);

            if (result.Success)
            {
                BackupStatusMessage = $"Restore completed and validated successfully ({result.DurationMs} ms).";
                MessageBox.Show(
                    $"Database restored and validated successfully!\n\nSafety snapshot saved to:\n{result.SafetySnapshotPath}\n\nTables restored: {result.TablesRestored}",
                    "Restore Complete",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);

                // Refresh history
                var history = await _backupService.GetBackupHistoryAsync(Settings.BackupDirectory);
                Backups = [.. history];
            }
            else
            {
                BackupStatusMessage = $"Restore finished with warnings: {result.Message}";
                MessageBox.Show(
                    $"Restore finished with warnings:\n{result.Message}\n\nPlease check System Diagnostics.",
                    "Restore Warning",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }
        catch (Exception ex)
        {
            BackupStatusMessage = $"Restore failed: {ex.Message}";
            MessageBox.Show(
                $"Restore execution error:\n{ex.Message}\n\nLive database state preserved via safety snapshot if created.",
                "Restore Error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            IsBackupInProgress = false;
        }
    }

    private async Task ExecuteDeleteSelectedBackupAsync()
    {
        if (SelectedBackup == null) return;

        if (SelectedBackup.IsSafetySnapshot)
        {
            var safetyConfirm = MessageBox.Show(
                $"'{SelectedBackup.FileName}' is a verified safety snapshot. Deleting safety snapshots removes your rollback protection.\n\nAre you sure you want to delete it?",
                "Delete Safety Snapshot",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (safetyConfirm != MessageBoxResult.Yes) return;
        }
        else
        {
            var confirm = MessageBox.Show(
                $"Delete backup '{SelectedBackup.FileName}'?\nThis cannot be undone.",
                "Confirm Deletion",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (confirm != MessageBoxResult.Yes) return;
        }

        try
        {
            string owner = _sessionService.CurrentOwner?.Username ?? "Owner";
            bool deleted = await _backupService.DeleteBackupAsync(SelectedBackup.FullPath, owner, true);

            if (deleted)
            {
                Backups.Remove(SelectedBackup);
                SelectedBackup = null;
                StatusMessage = "Backup deleted.";
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed to delete backup: {ex.Message}";
        }
    }

    private async Task ExecuteChangePasswordAsync()
    {
        PasswordChangeMessage = string.Empty;

        if (string.IsNullOrWhiteSpace(NewPassword) || NewPassword.Length < 6)
        {
            PasswordChangeMessage = "New password must be at least 6 characters.";
            return;
        }

        if (NewPassword != ConfirmNewPassword)
        {
            PasswordChangeMessage = "New passwords do not match.";
            return;
        }

        try
        {
            bool success = await _settingsService.ChangeOwnerPasswordAsync(CurrentPassword, NewPassword);
            if (success)
            {
                PasswordChangeMessage = "Password changed successfully!";
                CurrentPassword = string.Empty;
                NewPassword = string.Empty;
                ConfirmNewPassword = string.Empty;
            }
            else
            {
                PasswordChangeMessage = "Current password was incorrect.";
            }
        }
        catch (Exception ex)
        {
            PasswordChangeMessage = $"Error: {ex.Message}";
        }
    }

    private async Task ExecuteSetBackupPasswordAsync()
    {
        BackupPasswordMessage = string.Empty;

        if (string.IsNullOrWhiteSpace(NewBackupPassword) || NewBackupPassword.Length < 6)
        {
            BackupPasswordMessage = "Backup password must be at least 6 characters.";
            return;
        }

        if (NewBackupPassword != ConfirmBackupPassword)
        {
            BackupPasswordMessage = "Passwords do not match.";
            return;
        }

        try
        {
            bool success = await _settingsService.SetLocalBackupPasswordAsync(NewBackupPassword);
            if (success)
            {
                BackupPasswordMessage = "Backup password configured with Windows DPAPI protection.";
                Settings.HasStoredBackupCredential = true;
                Settings.EnableBackupEncryption = true;
                NewBackupPassword = string.Empty;
                ConfirmBackupPassword = string.Empty;
            }
        }
        catch (Exception ex)
        {
            BackupPasswordMessage = $"Error: {ex.Message}";
        }
    }

    private async Task ExecuteClearBackupPasswordAsync()
    {
        var confirm = MessageBox.Show(
            "Clear stored local backup password?\nExisting encrypted backups will still require this password when restored.",
            "Clear Backup Password",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm == MessageBoxResult.Yes)
        {
            await _settingsService.ClearLocalBackupPasswordAsync();
            Settings.HasStoredBackupCredential = false;
            BackupPasswordMessage = "Stored local backup password cleared.";
        }
    }

    private async Task ExecuteRunDiagnosticsAsync()
    {
        IsDiagnosticsRunning = true;
        try
        {
            DiagnosticsReport = await _diagnosticService.RunDiagnosticsAsync();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Diagnostics error: {ex.Message}";
            _logger.LogError(StatusMessage, ex, "Diagnostics", "Run");
        }
        finally
        {
            IsDiagnosticsRunning = false;
        }
    }

    private async Task ExecuteTestConnectionAsync()
    {
        string raw = _sessionService.CurrentOwner != null
            ? "Server=localhost;Port=3306;Database=fleetledgerdb;User=root;Password=1234;"
            : "Server=localhost;Port=3306;Database=fleetledgerdb;User=root;Password=1234;";

        bool ok = await _settingsService.TestDatabaseConnectionAsync(raw);
        MessageBox.Show(
            ok ? "Database connection test succeeded!" : "Database connection test failed. Check MySQL service status.",
            "Connection Test",
            MessageBoxButton.OK,
            ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }
}
