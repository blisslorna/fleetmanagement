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
        ("dashboard.view", "Dashboard", "View KPIs & Alerts", null, new(StringComparer.OrdinalIgnoreCase)
        {
            [Owner] = true, [FinanceOfficer] = true, [FleetManager] = true, [OperationsOfficer] = true, [Auditor] = true, [Admin] = true, [Viewer] = true
        }),
        ("drivers.view", "Drivers", "View Profiles & History", null, new(StringComparer.OrdinalIgnoreCase)
        {
            [Owner] = true, [FinanceOfficer] = true, [FleetManager] = true, [OperationsOfficer] = true, [Auditor] = true, [Admin] = true, [Viewer] = true
        }),
        ("drivers.manage", "Drivers", "Create / Edit / Status", null, new(StringComparer.OrdinalIgnoreCase)
        {
            [Owner] = true, [FinanceOfficer] = false, [FleetManager] = true, [OperationsOfficer] = true, [Auditor] = false, [Admin] = true, [Viewer] = false
        }),
        ("fleet.view", "Fleet", "View Vehicles & Routes", null, new(StringComparer.OrdinalIgnoreCase)
        {
            [Owner] = true, [FinanceOfficer] = true, [FleetManager] = true, [OperationsOfficer] = true, [Auditor] = true, [Admin] = true, [Viewer] = true
        }),
        ("fleet.manage", "Fleet", "Create / Edit / Status", null, new(StringComparer.OrdinalIgnoreCase)
        {
            [Owner] = true, [FinanceOfficer] = false, [FleetManager] = true, [OperationsOfficer] = false, [Auditor] = false, [Admin] = true, [Viewer] = false
        }),
        ("fleet.shifts", "Fleet", "Assign / Handover Shift", null, new(StringComparer.OrdinalIgnoreCase)
        {
            [Owner] = true, [FinanceOfficer] = false, [FleetManager] = true, [OperationsOfficer] = true, [Auditor] = false, [Admin] = true, [Viewer] = false
        }),
        ("financial.maintenance", "Financial", "Maintenance & Repairs", null, new(StringComparer.OrdinalIgnoreCase)
        {
            [Owner] = true, [FinanceOfficer] = true, [FleetManager] = true, [OperationsOfficer] = false, [Auditor] = false, [Admin] = true, [Viewer] = false
        }),
        ("financial.view", "Financial", "View Remittances & Banking", null, new(StringComparer.OrdinalIgnoreCase)
        {
            [Owner] = true, [FinanceOfficer] = true, [FleetManager] = true, [OperationsOfficer] = true, [Auditor] = true, [Admin] = true, [Viewer] = true
        }),
        ("financial.remittance", "Financial", "Record Daily Remittance", null, new(StringComparer.OrdinalIgnoreCase)
        {
            [Owner] = true, [FinanceOfficer] = true, [FleetManager] = false, [OperationsOfficer] = true, [Auditor] = false, [Admin] = true, [Viewer] = false
        }),
        ("financial.reconcile", "Financial", "Import & Reconcile Bank", null, new(StringComparer.OrdinalIgnoreCase)
        {
            [Owner] = true, [FinanceOfficer] = true, [FleetManager] = false, [OperationsOfficer] = false, [Auditor] = false, [Admin] = true, [Viewer] = false
        }),
        ("financial.expense", "Financial", "Create Operating Expense", null, new(StringComparer.OrdinalIgnoreCase)
        {
            [Owner] = true, [FinanceOfficer] = true, [FleetManager] = true, [OperationsOfficer] = false, [Auditor] = false, [Admin] = true, [Viewer] = false
        }),
        ("financial.void_expense", "Financial", "Reverse Expense (Full or Partial < 50k)", null, new(StringComparer.OrdinalIgnoreCase)
        {
            [Owner] = true, [FinanceOfficer] = true, [FleetManager] = false, [OperationsOfficer] = false, [Auditor] = false, [Admin] = false, [Viewer] = false
        }),
        ("financial.reverse_allocation", "Financial", "Reverse Allocation / Receipt (< 50k)", null, new(StringComparer.OrdinalIgnoreCase)
        {
            [Owner] = true, [FinanceOfficer] = true, [FleetManager] = false, [OperationsOfficer] = false, [Auditor] = false, [Admin] = false, [Viewer] = false
        }),
        ("financial.initiate_high_risk", "Financial", "Initiate High-Risk Reversal (>= 50k)", "Queued for non-Owners", new(StringComparer.OrdinalIgnoreCase)
        {
            [Owner] = true, [FinanceOfficer] = true, [FleetManager] = false, [OperationsOfficer] = false, [Auditor] = false, [Admin] = false, [Viewer] = false
        }),
        ("financial.approve_high_risk", "Financial", "Approve High-Risk Reversal (>= 50k)", "Two-Person Control", new(StringComparer.OrdinalIgnoreCase)
        {
            [Owner] = true, [FinanceOfficer] = false, [FleetManager] = false, [OperationsOfficer] = false, [Auditor] = false, [Admin] = false, [Viewer] = false
        }),
        ("financial.export_reports", "Financial", "Export Financial Reports", null, new(StringComparer.OrdinalIgnoreCase)
        {
            [Owner] = true, [FinanceOfficer] = true, [FleetManager] = false, [OperationsOfficer] = false, [Auditor] = true, [Admin] = true, [Viewer] = false
        }),
        ("admin.users", "Administration", "User Management (Create/Edit)", null, new(StringComparer.OrdinalIgnoreCase)
        {
            [Owner] = true, [FinanceOfficer] = false, [FleetManager] = false, [OperationsOfficer] = false, [Auditor] = false, [Admin] = true, [Viewer] = false
        }),
        ("admin.roles", "Administration", "Role & Permission Delegation", "Owner Lock", new(StringComparer.OrdinalIgnoreCase)
        {
            [Owner] = true, [FinanceOfficer] = false, [FleetManager] = false, [OperationsOfficer] = false, [Auditor] = false, [Admin] = false, [Viewer] = false
        }),
        ("admin.audit", "Administration", "View / Export Audit Trail", null, new(StringComparer.OrdinalIgnoreCase)
        {
            [Owner] = true, [FinanceOfficer] = true, [FleetManager] = false, [OperationsOfficer] = false, [Auditor] = true, [Admin] = true, [Viewer] = false
        }),
        ("admin.backups", "Administration", "Server Backups & Snapshots", null, new(StringComparer.OrdinalIgnoreCase)
        {
            [Owner] = true, [FinanceOfficer] = false, [FleetManager] = false, [OperationsOfficer] = false, [Auditor] = false, [Admin] = true, [Viewer] = false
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
        HasPermission(role, "financial.expense");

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

    /// <summary>
    /// User account provisioning and edits.
    /// </summary>
    public static bool CanManageUsers(string? role) =>
        HasPermission(role, "admin.users");

    /// <summary>
    /// Role assignment and delegation.
    /// </summary>
    public static bool CanDelegateRoles(string? role) =>
        HasPermission(role, "admin.roles");

    /// <summary>
    /// Audit log inspection and CSV export.
    /// </summary>
    public static bool CanExportAudit(string? role) =>
        HasPermission(role, "admin.audit");

    /// <summary>
    /// Server backups and restore operations.
    /// </summary>
    public static bool CanManageBackups(string? role) =>
        HasPermission(role, "admin.backups");
}
