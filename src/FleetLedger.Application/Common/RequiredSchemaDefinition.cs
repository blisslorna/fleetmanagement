using System;
using System.Collections.Generic;

namespace FleetLedger.Application.Common;

public sealed record ExpectedColumnSpec(
    string ColumnName,
    string ExpectedColumnType,
    bool IsNullable,
    string? ExpectedExtra = null,
    string? ExpectedDefault = null,
    string? ExpectedCharset = null);

public sealed record ExpectedIndexSpec(
    string IndexName,
    bool IsUnique,
    IReadOnlyList<string> OrderedColumns,
    string IndexType = "BTREE");

public sealed record ExpectedForeignKeySpec(
    string ColumnName,
    string ReferencedTable,
    string ReferencedColumn,
    string DeleteRule,
    string UpdateRule = "NO ACTION");

public class RequiredSchemaDefinition
{
    public int ExpectedSchemaVersion { get; set; } = AppVersionInfo.ApplicationSchemaVersion;

    public IReadOnlyList<string> MinimumRestorableLegacyTables { get; set; } = new List<string>
    {
        "owners",
        "bank_import_batches",
        "bank_transactions",
        "routes",
        "vehicles",
        "drivers",
        "driver_payment_names",
        "driver_vehicle_assignments",
        "payments",
        "payment_match_reviews",
        "daily_remittances",
        "daily_remittance_adjustments",
        "payment_allocations",
        "expenses",
        "maintenance_records",
        "vehicle_documents",
        "notifications",
        "audit_logs",
        "system_settings"
    };

    public IReadOnlyList<string> RequiredTables { get; set; } = new List<string>
    {
        "owners",
        "bank_import_batches",
        "bank_transactions",
        "routes",
        "vehicles",
        "drivers",
        "driver_compliance_records",
        "driver_payment_names",
        "driver_vehicle_assignments",
        "payments",
        "payment_match_reviews",
        "daily_remittances",
        "daily_remittance_adjustments",
        "daily_remittance_driver_shifts",
        "payment_allocations",
        "expenses",
        "maintenance_records",
        "vehicle_documents",
        "notifications",
        "audit_logs",
        "system_settings",
        "financial_reversal_records",
        "vehicle_downtimes",
        "fleet_lookup_items",
        "vehicle_prepayments",
        "prepayment_movements",
        "chart_of_accounts",
        "accounting_periods",
        "journal_entries",
        "journal_entry_lines",
        "driver_savings_transactions",
        "driver_loans",
        "driver_loan_repayments",
        "business_loans",
        "business_loan_repayments",
        "fixed_assets"
    };

    public IReadOnlyDictionary<string, IReadOnlyList<string>> RequiredColumnsByTable { get; set; } =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["owners"] = ["Id", "Username", "PasswordHash", "PasswordSalt", "FullName", "Role"],
            ["bank_transactions"] = ["Id", "TransactionFingerprint", "Amount", "Currency", "DepositorName", "BankName", "Status"],
            ["vehicles"] = ["Id", "RegistrationNumber", "Make", "Model", "Status", "ExpectedDailyRemittance"],
            ["drivers"] = ["Id", "FullName", "NationalId", "PhoneNumber", "Status", "PhotoUrl", "RoutineDayOff"],
            ["driver_compliance_records"] = ["Id", "DriverId", "DocumentType", "ReferenceNumber", "ExpiryDate", "Status", "Notes", "DocumentUrl", "CreatedAt", "UpdatedAt"],
            ["driver_vehicle_assignments"] = ["Id", "DriverId", "VehicleId", "StartDate", "DailyTarget", "IsActive", "IsCoDriver", "ShiftType"],
            ["payments"] = ["Id", "Amount", "PaymentDate", "Status"],
            ["daily_remittances"] = ["Id", "VehicleId", "RemittanceDate", "ExpectedAmount", "CachedAllocatedAmount", "Status"],
            ["daily_remittance_driver_shifts"] = ["Id", "DailyRemittanceId", "DriverId", "ShiftType", "ScheduleStatus", "StartTime", "EndTime", "IndicativeTarget", "IsDayOff", "DayOffType", "IsReplacementDriver", "OccurrenceReason", "Notes", "CreatedAt", "UpdatedAt"],
            ["payment_allocations"] = ["Id", "PaymentId", "DailyRemittanceId", "AllocatedAmount", "Status"],
            ["expenses"] = ["Id", "Amount", "Description", "ExpenseScope", "Category", "Status"],
            ["maintenance_records"] = ["Id", "VehicleId", "ServiceDate", "Cost", "Status", "ExpenseId"],
            ["vehicle_documents"] = ["Id", "VehicleId", "DocumentName", "DocumentType", "ExpiryDate"],
            ["notifications"] = ["Id", "Title", "Message", "Severity", "IsRead"],
            ["audit_logs"] = ["Id", "Action", "Entity", "PerformedBy", "Timestamp"],
            ["system_settings"] = ["Id", "SettingKey", "SettingValue"],
            ["financial_reversal_records"] = ["Id", "ReversalReferenceNumber", "EntityType", "EntityId", "ActionType", "OriginalAmount", "ReversedAmount", "RemainingEffectiveAmount", "Currency", "ReasonCategory", "ReasonDescription", "ReversalDate", "EffectiveAccountingDate", "InitiatedBy", "AuthorizedBy", "Status", "RelatedReversalReference", "IdempotencyKey", "FinancialImpactSummary", "CreatedAt", "UpdatedAt"],
            ["vehicle_downtimes"] = ["Id", "VehicleId", "StartDate", "EndDate", "DowntimeType", "Reason", "ExemptRemittance", "IsPartialDay", "ReductionPercentage", "MaintenanceRecordId", "Status", "ResolvedAt", "ResolvedBy", "ResolutionNotes", "Notes", "CreatedAt", "UpdatedAt"],
            ["fleet_lookup_items"] = ["Id", "Category", "Code", "DisplayName", "Description", "MetadataJson", "SortOrder", "IsActive", "IsSystemDefault", "CreatedAt", "UpdatedAt"],
            ["vehicle_prepayments"] = ["Id", "PrepaymentReference", "VehicleId", "OriginalAmount", "AvailableAmount", "AppliedAmount", "RecognizedAmount", "RefundedAmount", "ReversedAmount", "LiabilityBalance", "Status", "LiabilityAccountCode", "RevenueAccountCode", "Version"],
            ["prepayment_movements"] = ["Id", "VehiclePrepaymentId", "MovementSequence", "MovementType", "Amount", "AvailableAfter", "AppliedAfter", "RecognizedAfter", "LiabilityAfter", "Actor", "MovementDate"],
            ["chart_of_accounts"] = ["Id", "Code", "Name", "Category", "SubCategory", "NormalBalance", "IsSystemAccount", "IsActive"],
            ["accounting_periods"] = ["Id", "PeriodCode", "Name", "StartDate", "EndDate", "Status", "IsAdjustmentPeriod"],
            ["journal_entries"] = ["Id", "JournalReference", "AccountingDate", "Description", "SourceType", "SourceRecordId", "Status", "CreatedBy", "Version"],
            ["journal_entry_lines"] = ["Id", "JournalEntryId", "LineNumber", "AccountId", "DebitAmount", "CreditAmount"]
        };

    public IReadOnlyDictionary<string, IReadOnlyList<ExpectedColumnSpec>> StrictColumnSpecsByTable { get; set; } =
        new Dictionary<string, IReadOnlyList<ExpectedColumnSpec>>(StringComparer.OrdinalIgnoreCase)
        {
            ["drivers"] =
            [
                new("PhotoUrl", "varchar(500)", true),
                new("RoutineDayOff", "int", true)
            ],
            ["driver_vehicle_assignments"] =
            [
                new("IsCoDriver", "tinyint(1)", false),
                new("ShiftType", "varchar(30)", false)
            ],
            ["driver_compliance_records"] =
            [
                new("Id", "int", false, "auto_increment"),
                new("DriverId", "int", false),
                new("DocumentType", "varchar(100)", false),
                new("ReferenceNumber", "varchar(100)", true),
                new("Status", "varchar(20)", false),
                new("Notes", "varchar(500)", true),
                new("DocumentUrl", "varchar(500)", true)
            ],
            ["daily_remittance_driver_shifts"] =
            [
                new("Id", "int", false, "auto_increment"),
                new("DailyRemittanceId", "int", false),
                new("DriverId", "int", false),
                new("ShiftType", "varchar(30)", false),
                new("ScheduleStatus", "varchar(30)", false, ExpectedDefault: "Scheduled", ExpectedCharset: "utf8mb4"),
                new("IndicativeTarget", "decimal(18,2)", false),
                new("IsDayOff", "tinyint(1)", false),
                new("DayOffType", "varchar(30)", true),
                new("IsReplacementDriver", "tinyint(1)", false),
                new("OccurrenceReason", "varchar(255)", true),
                new("Notes", "varchar(255)", true)
            ],
            ["financial_reversal_records"] =
            [
                new("Id", "int", false, "auto_increment"),
                new("ReversalReferenceNumber", "varchar(64)", false),
                new("EntityType", "varchar(30)", false),
                new("EntityId", "int", false),
                new("ActionType", "varchar(30)", false),
                new("OriginalAmount", "decimal(18,2)", false),
                new("ReversedAmount", "decimal(18,2)", false),
                new("RemainingEffectiveAmount", "decimal(18,2)", false),
                new("Currency", "varchar(10)", false),
                new("ReasonCategory", "varchar(40)", false),
                new("ReasonDescription", "varchar(500)", false),
                new("InitiatedBy", "varchar(100)", false),
                new("AuthorizedBy", "varchar(100)", true),
                new("Status", "varchar(20)", false),
                new("RelatedReversalReference", "varchar(100)", true),
                new("IdempotencyKey", "varchar(128)", false),
                new("FinancialImpactSummary", "varchar(2000)", true)
            ],
            ["vehicle_downtimes"] =
            [
                new("Id", "int", false, "auto_increment"),
                new("VehicleId", "int", false),
                new("DowntimeType", "varchar(50)", false, ExpectedCharset: "utf8mb4"),
                new("Reason", "varchar(255)", false),
                new("ExemptRemittance", "tinyint(1)", false),
                new("IsPartialDay", "tinyint(1)", false),
                new("ReductionPercentage", "decimal(5,2)", false),
                new("MaintenanceRecordId", "int", true),
                new("Status", "varchar(30)", false),
                new("ResolvedBy", "varchar(100)", true),
                new("ResolutionNotes", "varchar(500)", true),
                new("Notes", "varchar(500)", true)
            ],
            ["fleet_lookup_items"] =
            [
                new("Id", "int", false, "auto_increment"),
                new("Category", "varchar(50)", false, ExpectedCharset: "utf8mb4"),
                new("Code", "varchar(100)", false),
                new("DisplayName", "varchar(150)", false),
                new("Description", "varchar(500)", true),
                new("MetadataJson", "varchar(1000)", true),
                new("SortOrder", "int", false),
                new("IsActive", "tinyint(1)", false),
                new("IsSystemDefault", "tinyint(1)", false)
            ]
        };

    public IReadOnlyDictionary<string, IReadOnlyList<ExpectedIndexSpec>> StrictIndexSpecsByTable { get; set; } =
        new Dictionary<string, IReadOnlyList<ExpectedIndexSpec>>(StringComparer.OrdinalIgnoreCase)
        {
            ["driver_compliance_records"] =
            [
                new("PRIMARY", true, ["Id"]),
                new("DriverId", false, ["DriverId"])
            ],
            ["daily_remittance_driver_shifts"] =
            [
                new("PRIMARY", true, ["Id"]),
                new("DailyRemittanceId", false, ["DailyRemittanceId"]),
                new("DriverId", false, ["DriverId"])
            ],
            ["financial_reversal_records"] =
            [
                new("PRIMARY", true, ["Id"]),
                new("uq_fin_rev_ref", true, ["ReversalReferenceNumber"]),
                new("uq_fin_rev_idempotency", true, ["IdempotencyKey"]),
                new("ix_fin_rev_entity", false, ["EntityType", "EntityId"]),
                new("ix_fin_rev_date", false, ["ReversalDate"])
            ],
            ["vehicle_downtimes"] =
            [
                new("PRIMARY", true, ["Id"]),
                new("ix_downtime_veh_date", false, ["VehicleId", "StartDate"]),
                new("ix_downtime_status", false, ["Status"]),
                new("MaintenanceRecordId", false, ["MaintenanceRecordId"])
            ],
            ["fleet_lookup_items"] =
            [
                new("PRIMARY", true, ["Id"]),
                new("ix_lookup_cat", false, ["Category"]),
                new("ix_lookup_active", false, ["IsActive"]),
                new("IX_fleet_lookup_items_Category_Code", true, ["Category", "Code"])
            ]
        };

    public IReadOnlyDictionary<string, IReadOnlyList<ExpectedForeignKeySpec>> StrictForeignKeySpecsByTable { get; set; } =
        new Dictionary<string, IReadOnlyList<ExpectedForeignKeySpec>>(StringComparer.OrdinalIgnoreCase)
        {
            ["driver_compliance_records"] =
            [
                new("DriverId", "drivers", "Id", "CASCADE", "NO ACTION")
            ],
            ["daily_remittance_driver_shifts"] =
            [
                new("DailyRemittanceId", "daily_remittances", "Id", "CASCADE", "NO ACTION"),
                new("DriverId", "drivers", "Id", "RESTRICT", "NO ACTION")
            ],
            ["vehicle_downtimes"] =
            [
                new("VehicleId", "vehicles", "Id", "CASCADE", "NO ACTION"),
                new("MaintenanceRecordId", "maintenance_records", "Id", "SET NULL", "NO ACTION")
            ]
        };

    public static RequiredSchemaDefinition Current { get; } = new();
}
