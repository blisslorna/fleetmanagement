using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.Input;
using FleetLedger.Application.Common;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;

namespace FleetLedger.WPF.ViewModels;

public class MainWindowViewModel : ViewModelBase
{
    private readonly IAuthService _authService;
    private readonly ISessionService _sessionService;
    private readonly IServiceProvider _serviceProvider;
    private readonly INotificationService _notificationService;
    private readonly ISettingsService _settingsService;
    private readonly IAppLogger _logger;

    private object? _currentView;
    public object? CurrentView
    {
        get => _currentView;
        set => SetProperty(ref _currentView, value);
    }

    private string _activeSectionTitle = "Dashboard";
    public string ActiveSectionTitle
    {
        get => _activeSectionTitle;
        set => SetProperty(ref _activeSectionTitle, value);
    }

    private string _currentOwnerName = "Owner";
    public string CurrentOwnerName
    {
        get => _currentOwnerName;
        set => SetProperty(ref _currentOwnerName, value);
    }

    private bool _isAuthenticated;
    public bool IsAuthenticated
    {
        get => _isAuthenticated;
        set => SetProperty(ref _isAuthenticated, value);
    }

    private bool _isDarkTheme = true;
    public bool IsDarkTheme
    {
        get => _isDarkTheme;
        set
        {
            if (SetProperty(ref _isDarkTheme, value))
            {
                ApplyTheme(value);
            }
        }
    }

    // Session Locking & Masking (Phase 6)
    private bool _isSessionLocked;
    public bool IsSessionLocked
    {
        get => _isSessionLocked;
        set => SetProperty(ref _isSessionLocked, value);
    }

    private string _unlockPassword = string.Empty;
    public string UnlockPassword
    {
        get => _unlockPassword;
        set => SetProperty(ref _unlockPassword, value);
    }

    private string _unlockErrorMessage = string.Empty;
    public string UnlockErrorMessage
    {
        get => _unlockErrorMessage;
        set => SetProperty(ref _unlockErrorMessage, value);
    }

    // Notification Badge Counter
    private int _unreadNotificationCount;
    public int UnreadNotificationCount
    {
        get => _unreadNotificationCount;
        set => SetProperty(ref _unreadNotificationCount, value);
    }

    public static string AppVersionDisplay => AppVersionInfo.DisplayVersion;

    private DispatcherTimer? _idleTimer;
    private DateTime _lastActivityUtc = DateTime.UtcNow;

    // Navigation Commands
    public IRelayCommand<string> NavigateCommand { get; }
    public IRelayCommand ToggleThemeCommand { get; }
    public IRelayCommand LogoutCommand { get; }
    public IRelayCommand LockCommand { get; }
    public IAsyncRelayCommand UnlockCommand { get; }

    public MainWindowViewModel(
        IAuthService authService,
        ISessionService sessionService,
        IServiceProvider serviceProvider,
        INotificationService notificationService,
        ISettingsService settingsService,
        IAppLogger logger)
    {
        _authService = authService;
        _sessionService = sessionService;
        _serviceProvider = serviceProvider;
        _notificationService = notificationService;
        _settingsService = settingsService;
        _logger = logger;

        NavigateCommand = new RelayCommand<string>(ExecuteNavigate);
        ToggleThemeCommand = new RelayCommand(() => IsDarkTheme = !IsDarkTheme);
        LogoutCommand = new RelayCommand(ExecuteLogout);
        LockCommand = new RelayCommand(ExecuteLockSession);
        UnlockCommand = new AsyncRelayCommand(ExecuteUnlockSessionAsync);

        SetupIdleTimer();
    }

    public async Task InitializeAsync()
    {
        IsBusy = true;
        try
        {
            bool isFirstRun = await _authService.IsFirstRunAsync();
            if (isFirstRun)
            {
                ShowFirstRunSetup();
            }
            else
            {
                ShowLogin();
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"Initialization error: {ex.Message}";
            _logger.LogError(StatusMessage, ex, "Main", "Initialize");
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void SetupIdleTimer()
    {
        _idleTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        _idleTimer.Tick += async (s, e) =>
        {
            if (!IsAuthenticated || IsSessionLocked) return;

            try
            {
                string lockMinStr = await _settingsService.GetSettingValueAsync("SessionAutoLockMinutes", "15");
                if (int.TryParse(lockMinStr, out int minutes) && minutes > 0)
                {
                    if (DateTime.UtcNow - _lastActivityUtc >= TimeSpan.FromMinutes(minutes))
                    {
                        ExecuteLockSession();
                    }
                }
            }
            catch
            {
                // Idle check defensive guard
            }
        };
        _idleTimer.Start();
    }

    public void ReportUserActivity()
    {
        _lastActivityUtc = DateTime.UtcNow;
    }

    public void ExecuteLockSession()
    {
        if (!IsAuthenticated) return;

        IsSessionLocked = true;
        UnlockPassword = string.Empty;
        UnlockErrorMessage = string.Empty;
        _logger.LogInfo("Session locked.", "Security", "LockSession", CurrentOwnerName);
    }

    private async Task ExecuteUnlockSessionAsync()
    {
        UnlockErrorMessage = string.Empty;

        if (string.IsNullOrWhiteSpace(UnlockPassword))
        {
            UnlockErrorMessage = "Please enter your password to unlock.";
            return;
        }

        try
        {
            string username = _sessionService.CurrentOwner?.Username ?? "Owner";
            var result = await _authService.LoginAsync(new LoginDto(username, UnlockPassword));
            if (result.IsSuccess)
            {
                IsSessionLocked = false;
                UnlockPassword = string.Empty;
                UnlockErrorMessage = string.Empty;
                _lastActivityUtc = DateTime.UtcNow;
                _logger.LogInfo("Session unlocked successfully.", "Security", "UnlockSession", CurrentOwnerName);
            }
            else
            {
                UnlockErrorMessage = result.ErrorMessage ?? "Incorrect password.";
            }
        }
        catch (Exception ex)
        {
            UnlockErrorMessage = $"Unlock error: {ex.Message}";
        }
    }

    public async Task RefreshNotificationCountAsync()
    {
        try
        {
            var summary = await _notificationService.GetSummaryAsync();
            UnreadNotificationCount = summary.TotalUnreadCount;
        }
        catch
        {
            // Defensive
        }
    }

    private void ShowFirstRunSetup()
    {
        IsAuthenticated = false;
        var setupVm = new FirstRunSetupViewModel(_authService);
        setupVm.SetupCompleted += owner =>
        {
            OnAuthenticationSuccess(owner);
        };
        CurrentView = setupVm;
    }

    private void ShowLogin()
    {
        IsAuthenticated = false;
        var loginVm = new LoginViewModel(_authService);
        loginVm.LoginSuccessful += owner =>
        {
            OnAuthenticationSuccess(owner);
        };
        CurrentView = loginVm;
    }

    private void OnAuthenticationSuccess(OwnerDto owner)
    {
        _sessionService.SetSession(owner);
        CurrentOwnerName = owner.FullName;
        IsAuthenticated = true;
        IsSessionLocked = false;
        _lastActivityUtc = DateTime.UtcNow;

        _ = RefreshNotificationCountAsync();
        NavigateToDashboard();
    }

    public void NavigateToDashboard()
    {
        ActiveSectionTitle = "Dashboard Overview";
        var dashboardVm = (DashboardViewModel)_serviceProvider.GetService(typeof(DashboardViewModel))!;
        _ = dashboardVm.ExecuteLoadDashboardAsync();
        CurrentView = dashboardVm;
        _ = RefreshNotificationCountAsync();
    }

    private void ExecuteNavigate(string? destination)
    {
        if (string.IsNullOrWhiteSpace(destination) || IsSessionLocked) return;

        ReportUserActivity();

        ActiveSectionTitle = destination switch
        {
            "Dashboard" => "Dashboard Overview",
            "Fleet" => "Matatus & Fleet Management",
            "Drivers" => "Driver Profiles & Recognition Aliases",
            "Routes" => "Route Management & Daily Targets",
            "Bank" => "Bank Transactions & Reconciliation",
            "Matching" => "Payment Matching & Auto Allocation",
            "Remittances" => "Daily Fleet Remittances",
            "Expenses" => "Fleet & Vehicle Expenses",
            "Assignments" => "Driver Vehicle Assignments History",
            "Maintenance" => "Maintenance & Service Schedules",
            "Documents" => "Vehicle Documents & Expiry Alerts",
            "Reports" => "Financial & Performance Reports",
            "Notifications" => "System Notifications & Alert Center",
            "Audit" => "System Audit Log & Traceability",
            "Settings" => "System Configuration & Database Backups",
            _ => destination
        };

        if (destination == "Dashboard")
        {
            NavigateToDashboard();
        }
        else if (destination == "Fleet")
        {
            var vm = (VehiclesViewModel)_serviceProvider.GetService(typeof(VehiclesViewModel))!;
            _ = vm.InitializeAsync();
            CurrentView = vm;
        }
        else if (destination == "Drivers")
        {
            var vm = (DriversViewModel)_serviceProvider.GetService(typeof(DriversViewModel))!;
            _ = vm.InitializeAsync();
            CurrentView = vm;
        }
        else if (destination == "Assignments")
        {
            var vm = (AssignmentsViewModel)_serviceProvider.GetService(typeof(AssignmentsViewModel))!;
            _ = vm.InitializeAsync();
            CurrentView = vm;
        }
        else if (destination == "Documents")
        {
            var vm = (DocumentsViewModel)_serviceProvider.GetService(typeof(DocumentsViewModel))!;
            _ = vm.InitializeAsync();
            CurrentView = vm;
        }
        else if (destination == "Routes")
        {
            var vm = (RoutesViewModel)_serviceProvider.GetService(typeof(RoutesViewModel))!;
            _ = vm.InitializeAsync();
            CurrentView = vm;
        }
        else if (destination == "Bank" || destination == "Matching")
        {
            var vm = (BankReconciliationViewModel)_serviceProvider.GetService(typeof(BankReconciliationViewModel))!;
            _ = vm.InitializeAsync();
            CurrentView = vm;
        }
        else if (destination == "Remittances")
        {
            var vm = (RemittancesViewModel)_serviceProvider.GetService(typeof(RemittancesViewModel))!;
            _ = vm.InitializeAsync();
            CurrentView = vm;
        }
        else if (destination == "Expenses")
        {
            var vm = (ExpensesViewModel)_serviceProvider.GetService(typeof(ExpensesViewModel))!;
            _ = vm.InitializeAsync();
            CurrentView = vm;
        }
        else if (destination == "Maintenance")
        {
            var vm = (MaintenanceViewModel)_serviceProvider.GetService(typeof(MaintenanceViewModel))!;
            _ = vm.InitializeAsync();
            CurrentView = vm;
        }
        else if (destination == "Reports")
        {
            var vm = (ReportsViewModel)_serviceProvider.GetService(typeof(ReportsViewModel))!;
            _ = vm.InitializeAsync();
            CurrentView = vm;
        }
        else if (destination == "Notifications")
        {
            var vm = new NotificationsViewModel(
                _notificationService,
                _logger,
                dest => ExecuteNavigate(dest));
            _ = vm.InitializeAsync();
            CurrentView = vm;
            _ = RefreshNotificationCountAsync();
        }
        else if (destination == "Audit")
        {
            var vm = (AuditViewModel)_serviceProvider.GetService(typeof(AuditViewModel))!;
            _ = vm.InitializeAsync();
            CurrentView = vm;
        }
        else if (destination == "Settings")
        {
            var vm = (SettingsViewModel)_serviceProvider.GetService(typeof(SettingsViewModel))!;
            _ = vm.InitializeAsync();
            CurrentView = vm;
        }
        else
        {
            CurrentView = new ModulePlaceholderViewModel(ActiveSectionTitle);
        }
    }

    private void ExecuteLogout()
    {
        _sessionService.ClearSession();
        IsAuthenticated = false;
        IsSessionLocked = false;
        ShowLogin();
    }

    private static void ApplyTheme(bool isDark)
    {
        var app = System.Windows.Application.Current;
        if (app == null) return;

        var themeUri = isDark
            ? new Uri("Resources/DarkTheme.xaml", UriKind.Relative)
            : new Uri("Resources/LightTheme.xaml", UriKind.Relative);

        var existingTheme = app.Resources.MergedDictionaries
            .FirstOrDefault(d => d.Source != null && (d.Source.OriginalString.Contains("DarkTheme.xaml") || d.Source.OriginalString.Contains("LightTheme.xaml")));

        if (existingTheme != null)
        {
            app.Resources.MergedDictionaries.Remove(existingTheme);
        }

        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = themeUri });
    }
}

public class ModulePlaceholderViewModel(string moduleName) : ViewModelBase
{
    public string ModuleName { get; } = moduleName;
}
