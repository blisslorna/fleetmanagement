using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using FleetLedger.Application.Common;
using FleetLedger.Application.Interfaces;
using FleetLedger.Application.Services;
using FleetLedger.Infrastructure.BankIntegration;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Infrastructure.Security;
using FleetLedger.Infrastructure.Services;

namespace FleetLedger.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        string? connectionString = configuration.GetConnectionString("FleetLedgerConnection")
            ?? configuration.GetConnectionString("DefaultConnection");

        if (string.IsNullOrWhiteSpace(connectionString) || connectionString.Contains("school_management", System.StringComparison.OrdinalIgnoreCase))
        {
            // Default development connection string if not configured in appsettings
            connectionString = "Server=localhost;Port=3306;Database=fleetledgerdb;User=root;Password=1234;TreatTinyAsBoolean=true;";
        }

        services.AddDbContext<FleetLedgerDbContext>(options =>
        {
            options.UseMySql(connectionString, new MySqlServerVersion(new Version(8, 0, 43)));
        });

        // Security & Session
        services.AddSingleton<IPasswordHasher, Pbkdf2PasswordHasher>();
        services.AddSingleton<ISessionService, SessionService>();

        // Application Services
        services.AddScoped<IAuthService, AuthService>();
        services.AddScoped<IAuditService, AuditService>();
        services.AddScoped<IDriverAssignmentService, DriverAssignmentService>();
        services.AddScoped<IPaymentAllocationService, PaymentAllocationService>();
        services.AddScoped<IVehicleService, VehicleService>();
        services.AddScoped<IDriverService, DriverService>();
        services.AddScoped<IRouteService, RouteService>();
        services.AddScoped<IVehicleDocumentService, VehicleDocumentService>();
        services.AddScoped<IPaymentResolutionService, PaymentResolutionService>();
        services.AddScoped<IPaymentMatchingService, PaymentMatchingService>();
        services.AddScoped<IDashboardService, DashboardService>();
        services.AddScoped<IBankTransactionSource, CsvBankTransactionSource>();
        services.AddScoped<DailyRemittanceService>();
        services.AddScoped<IDailyRemittanceService>(sp => sp.GetRequiredService<DailyRemittanceService>());
        services.AddScoped<HolidayDecisionProcessor>();
        services.AddScoped<IExpenseService, ExpenseService>();
        services.AddScoped<IMaintenanceService, MaintenanceService>();
        services.AddScoped<IReportService, ReportService>();
        services.AddScoped<IReversalService, ReversalService>();
        services.AddScoped<ILedgerReversalService, LedgerReversalService>();
        services.AddScoped<IFleetLookupService, FleetLookupService>();
        services.AddScoped<IVehiclePrepaymentService, VehiclePrepaymentService>();
        services.AddScoped<IJournalService, JournalService>();
        services.AddScoped<ISubledgerAccountingService, SubledgerAccountingService>();

        // Phase 6 Logging, Backup, Settings, Notifications & Diagnostics
        services.AddSingleton<IAppLogger, FleetLedger.Infrastructure.Logging.FileAppLogger>();
        services.AddScoped<IBackupService, FleetLedger.Infrastructure.Backup.BackupService>();
        services.AddScoped<ISettingsService, SettingsService>();
        services.AddScoped<INotificationService, NotificationService>();
        services.AddScoped<IActionCenterService, ActionCenterService>();
        services.AddScoped<ISystemDiagnosticService, SystemDiagnosticService>();

        // Bank Ingestion, Parsers & Reconciliation
        services.AddSingleton<FleetLedger.Infrastructure.BankIntegration.Parsers.ProfileDrivenCsvParser>();
        services.AddSingleton<BankStatementParserFactory>();
        services.AddScoped<IBankReconciliationService, BankReconciliationService>();
        services.AddScoped<IBankStatementReconciliationService, BankStatementReconciliationService>();

        return services;
    }
}
