using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;

namespace FleetLedger.Application.Common;

public record PermissionRowDto(
    string Key,
    string Module,
    string Action,
    string? Note,
    Dictionary<string, bool> Grants
);

/// <summary>
/// Centralized authorization catalog and action-level permission rules.
/// Maps legacy roles (Owner, Admin, Viewer) and configured role templates
/// (Owner, FinanceOfficer, FleetManager, OperationsOfficer, Auditor).
/// Supports live Owner-customized permission overrides persisted in SystemSettings.
/// </summary>
public static class RolePermissions
{
    public const string MatrixSettingKey = "RolePermissionsMatrixJson";

    // Roles
    public const string Owner = "Owner";
    public const string FinanceOfficer = "FinanceOfficer";
    public const string FleetManager = "FleetManager";
    public const string OperationsOfficer = "OperationsOfficer";
    public const string Auditor = "Auditor";
    public const string Admin = "Admin";
    public const string Viewer = "Viewer";

    public static readonly string[] AllRoles =
    [
        Owner, FinanceOfficer, FleetManager, OperationsOfficer, Auditor, Admin, Viewer
    ];

    private static readonly object _syncLock = new();

    public static readonly IReadOnlyList<(string Key, string Module, string Action, string? Note, Dictionary<string, bool> DefaultGrants)> Catalog =
    [
        ("dashboard.view", "Dashboard", "View KPIs & Alerts", "View", new(StringComparer.OrdinalIgnoreCase)
        {
            [Owner] = true, [FinanceOfficer] = true, [FleetManager] = true, [OperationsOfficer] = true, [Auditor] = true, [Admin] = true, [Viewer] = true
        }),
        ("drivers.view", "Drivers", "View Profiles & History", "View", new(StringComparer.OrdinalIgnoreCase)
        {
            [Owner] = true, [FinanceOfficer] = true, [FleetManager] = true, [OperationsOfficer] = true, [Auditor] = true, [Admin] = true, [Viewer] = true
        }),
        ("drivers.manage", "Drivers", "Create / Edit / Status & Aliases", "Edit", new(StringComparer.OrdinalIgnoreCase)
        {
            [Owner] = true, [FinanceOfficer] = false, [FleetManager] = true, [OperationsOfficer] = true, [Auditor] = false, [Admin] = true, [Viewer] = false
        }),
        ("fleet.view", "Fleet", "View Vehicles, Routes & Downtime", "View", new(StringComparer.OrdinalIgnoreCase)
        {
            [Owner] = true, [FinanceOfficer] = true, [FleetManager] = true, [OperationsOfficer] = true, [Auditor] = true, [Admin] = true, [Viewer] = true
        }),
        ("fleet.manage", "Fleet", "Create / Edit Vehicles, Routes & Docs", "Edit", new(StringComparer.OrdinalIgnoreCase)
        {
            [Owner] = true, [FinanceOfficer] = false, [FleetManager] = true, [OperationsOfficer] = false, [Auditor] = false, [Admin] = true, [Viewer] = false
        }),
        ("fleet.shifts", "Fleet", "Assign / Handover Shifts & Holidays", "Edit", new(StringComparer.OrdinalIgnoreCase)
        {
            [Owner] = true, [FinanceOfficer] = false, [FleetManager] = true, [OperationsOfficer] = true, [Auditor] = false, [Admin] = true, [Viewer] = false
        }),
        ("Shifts.Holiday.View", "Shifts & Remittances", "View Holiday Banners, Decisions & Badges", "View", new(StringComparer.OrdinalIgnoreCase)
        {
            [Owner] = true, [FinanceOfficer] = true, [FleetManager] = true, [OperationsOfficer] = true, [Auditor] = true, [Admin] = true, [Viewer] = true
        }),
        ("Shifts.Holiday.MarkAttendance", "Shifts & Remittances", "Mark Driver Holiday Work Outcome (Worked / Off)", "Edit", new(StringComparer.OrdinalIgnoreCase)
        {
            [Owner] = true, [FinanceOfficer] = false, [FleetManager] = true, [OperationsOfficer] = true, [Auditor] = false, [Admin] = true, [Viewer] = false
        }),
        ("Shifts.Holiday.ApproveDecision", "Shifts & Remittances", "Approve Pending Public Holiday Targets", "Edit", new(StringComparer.OrdinalIgnoreCase)
        {
            [Owner] = true, [FinanceOfficer] = false, [FleetManager] = false, [OperationsOfficer] = false, [Auditor] = false, [Admin] = true, [Viewer] = false
        }),
        ("Shifts.Holiday.OverrideDecision", "Shifts & Remittances", "Override Confirmed / Fallback Holiday Decisions", "Edit", new(StringComparer.OrdinalIgnoreCase)
        {
            [Owner] = true, [FinanceOfficer] = false, [FleetManager] = false, [OperationsOfficer] = false, [Auditor] = false, [Admin] = true, [Viewer] = false
        }),
        ("financial.maintenance_view", "Maintenance", "View Maintenance & Repairs", "View", new(StringComparer.OrdinalIgnoreCase)
        {
            [Owner] = true, [FinanceOfficer] = true, [FleetManager] = true, [OperationsOfficer] = true, [Auditor] = true, [Admin] = true, [Viewer] = true
        }),
        ("financial.maintenance", "Maintenance", "Log / Edit / Cancel Repairs", "Edit", new(StringComparer.OrdinalIgnoreCase)
        {
            [Owner] = true, [FinanceOfficer] = true, [FleetManager] = true, [OperationsOfficer] = false, [Auditor] = false, [Admin] = true, [Viewer] = false
        }),
        ("financial.view", "Financial", "View Remittances, Prepayments & Banking", "View", new(StringComparer.OrdinalIgnoreCase)
        {
            [Owner] = true, [FinanceOfficer] = true, [FleetManager] = true, [OperationsOfficer] = true, [Auditor] = true, [Admin] = true, [Viewer] = true
        }),
        ("financial.remittance", "Financial", "Record Remittances, Prepayments & Day Close", "Edit", new(StringComparer.OrdinalIgnoreCase)
        {
            [Owner] = true, [FinanceOfficer] = true, [FleetManager] = false, [OperationsOfficer] = true, [Auditor] = false, [Admin] = true, [Viewer] = false
        }),
        ("financial.reconcile", "Financial", "Import, Confirm & Route Bank/M-Pesa", "Edit", new(StringComparer.OrdinalIgnoreCase)
        {
            [Owner] = true, [FinanceOfficer] = true, [FleetManager] = false, [OperationsOfficer] = false, [Auditor] = false, [Admin] = true, [Viewer] = false
        }),
        ("financial.expense_view", "Expenses", "View Operating Expenses", "View", new(StringComparer.OrdinalIgnoreCase)
        {
            [Owner] = true, [FinanceOfficer] = true, [FleetManager] = true, [OperationsOfficer] = false, [Auditor] = true, [Admin] = true, [Viewer] = true
        }),
        ("financial.expense", "Expenses", "Create / Settle Operating Expenses", "Edit", new(StringComparer.OrdinalIgnoreCase)
        {
            [Owner] = true, [FinanceOfficer] = true, [FleetManager] = true, [OperationsOfficer] = false, [Auditor] = false, [Admin] = true, [Viewer] = false
        }),
        ("financial.void_expense", "Reversals", "Reverse Expense / Refund (< 50k)", "Edit", new(StringComparer.OrdinalIgnoreCase)
        {
            [Owner] = true, [FinanceOfficer] = true, [FleetManager] = false, [OperationsOfficer] = false, [Auditor] = false, [Admin] = false, [Viewer] = false
        }),
        ("financial.reverse_allocation", "Reversals", "Reverse Allocation / Receipt (< 50k)", "Edit", new(StringComparer.OrdinalIgnoreCase)
        {
            [Owner] = true, [FinanceOfficer] = true, [FleetManager] = false, [OperationsOfficer] = false, [Auditor] = false, [Admin] = false, [Viewer] = false
        }),
        ("financial.initiate_high_risk", "Reversals", "Initiate High-Risk Reversal (>= 50k)", "Queued", new(StringComparer.OrdinalIgnoreCase)
        {
            [Owner] = true, [FinanceOfficer] = true, [FleetManager] = false, [OperationsOfficer] = false, [Auditor] = false, [Admin] = false, [Viewer] = false
        }),
        ("financial.approve_high_risk", "Reversals", "Approve High-Risk Reversal (>= 50k)", "Two-Person Control", new(StringComparer.OrdinalIgnoreCase)
        {
            [Owner] = true, [FinanceOfficer] = false, [FleetManager] = false, [OperationsOfficer] = false, [Auditor] = false, [Admin] = false, [Viewer] = false
        }),
        ("financial.export_reports", "Reports", "View & Export Financial Reports", "View", new(StringComparer.OrdinalIgnoreCase)
        {
            [Owner] = true, [FinanceOfficer] = true, [FleetManager] = false, [OperationsOfficer] = false, [Auditor] = true, [Admin] = true, [Viewer] = false
        }),
        ("accounting.view", "Accounting", "View GL, Subledgers & Periods", "View", new(StringComparer.OrdinalIgnoreCase)
        {
            [Owner] = true, [FinanceOfficer] = true, [FleetManager] = false, [OperationsOfficer] = false, [Auditor] = true, [Admin] = true, [Viewer] = false
        }),
        ("accounting.manage", "Accounting", "Post Journals, Loans, Assets & Close Periods", "Edit", new(StringComparer.OrdinalIgnoreCase)
        {
            [Owner] = true, [FinanceOfficer] = true, [FleetManager] = false, [OperationsOfficer] = false, [Auditor] = false, [Admin] = true, [Viewer] = false
        }),
        ("admin.users_view", "Administration", "View System Users", "View", new(StringComparer.OrdinalIgnoreCase)
        {
            [Owner] = true, [FinanceOfficer] = false, [FleetManager] = false, [OperationsOfficer] = false, [Auditor] = true, [Admin] = true, [Viewer] = false
        }),
        ("admin.users", "Administration", "Create / Reset / Delete Users", "Edit", new(StringComparer.OrdinalIgnoreCase)
        {
            [Owner] = true, [FinanceOfficer] = false, [FleetManager] = false, [OperationsOfficer] = false, [Auditor] = false, [Admin] = true, [Viewer] = false
        }),
        ("admin.roles_view", "Administration", "View Roles & Permissions Matrix", "View", new(StringComparer.OrdinalIgnoreCase)
        {
            [Owner] = true, [FinanceOfficer] = false, [FleetManager] = false, [OperationsOfficer] = false, [Auditor] = true, [Admin] = true, [Viewer] = false
        }),
        ("admin.roles", "Administration", "Edit / Reset Role Permissions", "Owner Lock", new(StringComparer.OrdinalIgnoreCase)
        {
            [Owner] = true, [FinanceOfficer] = false, [FleetManager] = false, [OperationsOfficer] = false, [Auditor] = false, [Admin] = false, [Viewer] = false
        }),
        ("admin.audit", "Administration", "View Audit Trail & Webhook Logs", "View", new(StringComparer.OrdinalIgnoreCase)
        {
            [Owner] = true, [FinanceOfficer] = true, [FleetManager] = false, [OperationsOfficer] = false, [Auditor] = true, [Admin] = true, [Viewer] = false
        }),
        ("admin.audit_export", "Administration", "Export Audit CSV & Replay Webhooks", "Edit", new(StringComparer.OrdinalIgnoreCase)
        {
            [Owner] = true, [FinanceOfficer] = false, [FleetManager] = false, [OperationsOfficer] = false, [Auditor] = true, [Admin] = true, [Viewer] = false
        }),
        ("admin.settings_view", "Administration", "View System Settings & Workflow", "View", new(StringComparer.OrdinalIgnoreCase)
        {
            [Owner] = true, [FinanceOfficer] = true, [FleetManager] = false, [OperationsOfficer] = false, [Auditor] = true, [Admin] = true, [Viewer] = false
        }),
        ("admin.settings", "Administration", "Edit System Settings & Encryption", "Edit", new(StringComparer.OrdinalIgnoreCase)
        {
            [Owner] = true, [FinanceOfficer] = false, [FleetManager] = false, [OperationsOfficer] = false, [Auditor] = false, [Admin] = true, [Viewer] = false
        }),
        ("Settings.HolidayPolicy.Edit", "Settings", "Edit Public Holiday Notification & Fallback Policy", "Edit", new(StringComparer.OrdinalIgnoreCase)
        {
            [Owner] = true, [FinanceOfficer] = false, [FleetManager] = false, [OperationsOfficer] = false, [Auditor] = false, [Admin] = true, [Viewer] = false
        }),
        ("admin.backups", "Administration", "Server Backups, Download & Restore", "Owner Only", new(StringComparer.OrdinalIgnoreCase)
        {
            [Owner] = true, [FinanceOfficer] = false, [FleetManager] = false, [OperationsOfficer] = false, [Auditor] = false, [Admin] = false, [Viewer] = false
        })
    ];

    private static Dictionary<string, Dictionary<string, bool>> _activeGrants = BuildDefaultGrants();

    private static Dictionary<string, Dictionary<string, bool>> BuildDefaultGrants()
    {
        var result = new Dictionary<string, Dictionary<string, bool>>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in Catalog)
        {
            var roleMap = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            foreach (var role in AllRoles)
            {
                roleMap[role] = item.DefaultGrants.TryGetValue(role, out bool granted) && granted;
            }
            roleMap[Owner] = true; // Owner always retains full superuser permissions
            result[item.Key] = roleMap;
        }
        return result;
    }

    public static List<PermissionRowDto> GetMatrix()
    {
        lock (_syncLock)
        {
            return [.. Catalog.Select(item =>
            {
                var grants = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
                foreach (var role in AllRoles)
                {
                    if (string.Equals(role, Owner, StringComparison.OrdinalIgnoreCase))
                    {
                        grants[role] = true;
                    }
                    else if (_activeGrants.TryGetValue(item.Key, out var rMap) && rMap.TryGetValue(role, out bool val))
                    {
                        grants[role] = val;
                    }
                    else
                    {
                        grants[role] = item.DefaultGrants.TryGetValue(role, out bool defVal) && defVal;
                    }
                }
                return new PermissionRowDto(item.Key, item.Module, item.Action, item.Note, grants);
            })];
        }
    }

    public static Dictionary<string, Dictionary<string, bool>> GetGrantsDictionary()
    {
        lock (_syncLock)
        {
            var copy = new Dictionary<string, Dictionary<string, bool>>(StringComparer.OrdinalIgnoreCase);
            foreach (var kvp in _activeGrants)
            {
                copy[kvp.Key] = new Dictionary<string, bool>(kvp.Value, StringComparer.OrdinalIgnoreCase);
            }
            return copy;
        }
    }

    public static void ApplyCustomMatrix(Dictionary<string, Dictionary<string, bool>>? customMatrix)
    {
        lock (_syncLock)
        {
            var next = BuildDefaultGrants();
            if (customMatrix != null)
            {
                foreach (var (permKey, roleDict) in customMatrix)
                {
                    if (!next.TryGetValue(permKey, out var targetRoles) || roleDict == null)
                        continue;

                    if (string.Equals(permKey, "admin.backups", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(permKey, "admin.roles", StringComparison.OrdinalIgnoreCase))
                    {
                        continue; // Owner-only locks cannot be delegated via matrix JSON
                    }

                    foreach (var (role, isGranted) in roleDict)
                    {
                        if (string.Equals(role, Owner, StringComparison.OrdinalIgnoreCase))
                        {
                            targetRoles[Owner] = true; // Never allow Owner to be locked out
                            continue;
                        }
                        if (IsValidRole(role))
                        {
                            // Find canonical role name
                            var canonical = AllRoles.First(r => r.Equals(role.Trim(), StringComparison.OrdinalIgnoreCase));
                            targetRoles[canonical] = isGranted;
                        }
                    }
                }
            }
            _activeGrants = next;
        }
    }

    public static void ResetToDefaults()
    {
        lock (_syncLock)
        {
            _activeGrants = BuildDefaultGrants();
        }
    }

    public static bool HasPermission(string? role, string permissionKey)
    {
        if (string.IsNullOrWhiteSpace(role))
            return false;

        if (string.Equals(role.Trim(), Owner, StringComparison.OrdinalIgnoreCase))
            return true;

        lock (_syncLock)
        {
            if (_activeGrants.TryGetValue(permissionKey, out var roleMap) &&
                roleMap.TryGetValue(role.Trim(), out bool granted))
            {
                return granted;
            }
        }
        return false;
    }

    public static bool IsValidRole(string? role) =>
        !string.IsNullOrWhiteSpace(role) && Array.Exists(AllRoles, r => r.Equals(role.Trim(), StringComparison.OrdinalIgnoreCase));

    public static Dictionary<string, bool> GetRolePermissionsMap(string? role)
    {
        var map = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in Catalog)
        {
            map[item.Key] = HasPermission(role, item.Key);
        }
        return map;
    }

    /// <summary>
    /// Checks whether the role has mutation (write) access in any operational/financial module.
    /// </summary>
    public static bool CanMutate(string? role) =>
        HasPermission(role, "drivers.manage") ||
        HasPermission(role, "fleet.manage") ||
        HasPermission(role, "fleet.shifts") ||
        HasPermission(role, "financial.maintenance") ||
        HasPermission(role, "financial.remittance") ||
        HasPermission(role, "financial.reconcile") ||
        HasPermission(role, "financial.expense") ||
        HasPermission(role, "accounting.manage");

    /// <summary>
    /// Checks whether the role may initiate financial reversals, voids, or supplier refunds.
    /// </summary>
    public static bool CanExecuteReversals(string? role) =>
        HasPermission(role, "financial.void_expense") ||
        HasPermission(role, "financial.refund") ||
        HasPermission(role, "financial.reverse_allocation") ||
        HasPermission(role, "financial.initiate_high_risk");

    /// <summary>
    /// Two-person approval for high-risk reversals (>= 50k).
    /// </summary>
    public static bool CanApproveHighRiskReversals(string? role) =>
        HasPermission(role, "financial.approve_high_risk");

    public static bool CanViewUsers(string? role) =>
        HasPermission(role, "admin.users_view") || HasPermission(role, "admin.users");

    /// <summary>
    /// User account provisioning and edits.
    /// </summary>
    public static bool CanManageUsers(string? role) =>
        HasPermission(role, "admin.users");

    public static bool CanViewRoles(string? role) =>
        HasPermission(role, "admin.roles_view") || HasPermission(role, "admin.roles");

    /// <summary>
    /// Role assignment and delegation.
    /// </summary>
    public static bool CanDelegateRoles(string? role) =>
        string.Equals(role?.Trim(), Owner, StringComparison.OrdinalIgnoreCase) &&
        HasPermission(role, "admin.roles");

    public static bool CanViewAudit(string? role) =>
        HasPermission(role, "admin.audit") || HasPermission(role, "admin.audit_export");

    /// <summary>
    /// Audit CSV export and webhook replay.
    /// </summary>
    public static bool CanExportAudit(string? role) =>
        HasPermission(role, "admin.audit_export");

    public static bool CanViewSettings(string? role) =>
        HasPermission(role, "admin.settings_view") || HasPermission(role, "admin.settings");

    public static bool CanManageSettings(string? role) =>
        HasPermission(role, "admin.settings");

    public static bool CanViewHoliday(string? role) =>
        HasPermission(role, "Shifts.Holiday.View");

    public static bool CanMarkHolidayAttendance(string? role) =>
        HasPermission(role, "Shifts.Holiday.MarkAttendance");

    public static bool CanApproveHolidayDecision(string? role) =>
        HasPermission(role, "Shifts.Holiday.ApproveDecision");

    public static bool CanOverrideHolidayDecision(string? role) =>
        HasPermission(role, "Shifts.Holiday.OverrideDecision");

    public static bool CanEditHolidayPolicy(string? role) =>
        HasPermission(role, "Settings.HolidayPolicy.Edit");

    /// <summary>
    /// Owner-only server backups, download, and restore operations.
    /// </summary>
    public static bool CanManageBackups(string? role) =>
        !string.IsNullOrWhiteSpace(role) &&
        string.Equals(role.Trim(), Owner, StringComparison.OrdinalIgnoreCase) &&
        HasPermission(role, "admin.backups");
}
