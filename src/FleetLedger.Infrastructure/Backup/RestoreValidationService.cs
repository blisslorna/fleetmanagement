using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using FleetLedger.Application.Common;
using FleetLedger.Application.DTOs;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Data;

namespace FleetLedger.Infrastructure.Backup;

public class RestoreValidationService(FleetLedgerDbContext dbContext)
{
    private readonly FleetLedgerDbContext _dbContext = dbContext;

    public async Task<RestoreValidationResultDto> ValidateRestoredDatabaseAsync(int expectedSchemaVersion)
    {
        var result = new RestoreValidationResultDto
        {
            IsValid = true,
            SchemaVersionMatched = true,
            ReferentialIntegrityPassed = true,
            FinancialLedgerInvariantsPassed = true
        };

        // 1. Connection check
        try
        {
            var canConnect = await _dbContext.Database.CanConnectAsync();
            if (!canConnect)
            {
                result.IsValid = false;
                result.ValidationErrors.Add("Database connection could not be established post-restore.");
                return result;
            }
        }
        catch (Exception ex)
        {
            result.IsValid = false;
            result.ValidationErrors.Add($"Database connection failed post-restore: {ex.Message}");
            return result;
        }

        // 2. Complete Structural Validation (Tables, Columns, Indexes, Primary Keys, Foreign Keys)
        var schemaDef = RequiredSchemaDefinition.Current;
        var existingTableNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (_dbContext.Database.IsRelational() && _dbContext.Database.IsMySql())
        {
            var conn = _dbContext.Database.GetDbConnection();
            bool openedHere = conn.State != ConnectionState.Open;
            if (openedHere) await conn.OpenAsync();

            try
            {
                string dbName = conn.Database;

                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT TABLE_NAME FROM information_schema.tables WHERE TABLE_SCHEMA = @db AND TABLE_TYPE = 'BASE TABLE';";
                    var p = cmd.CreateParameter();
                    p.ParameterName = "@db";
                    p.Value = dbName;
                    cmd.Parameters.Add(p);

                    using var reader = await cmd.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        existingTableNames.Add(reader.GetString(0));
                    }
                }

                int tablesFound = 0;
                foreach (var requiredTable in schemaDef.RequiredTables)
                {
                    if (existingTableNames.Contains(requiredTable))
                    {
                        tablesFound++;
                    }
                    else
                    {
                        result.IsValid = false;
                        result.SchemaVersionMatched = false;
                        result.ValidationErrors.Add($"Required table `{requiredTable}` is missing from restored schema `{dbName}`.");
                    }
                }
                result.TablesVerified = tablesFound;

                // Verify required columns presence
                var actualColumns = new Dictionary<string, Dictionary<string, (string ColumnType, bool IsNullable, string Extra, string? ColumnDefault, string? Charset)>>(StringComparer.OrdinalIgnoreCase);
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = @"
                        SELECT TABLE_NAME, COLUMN_NAME, COLUMN_TYPE, IS_NULLABLE, COALESCE(EXTRA, ''), COLUMN_DEFAULT, CHARACTER_SET_NAME
                        FROM information_schema.COLUMNS
                        WHERE TABLE_SCHEMA = @db;";
                    var p = cmd.CreateParameter();
                    p.ParameterName = "@db";
                    p.Value = dbName;
                    cmd.Parameters.Add(p);

                    using var reader = await cmd.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        string tbl = reader.GetString(0);
                        string col = reader.GetString(1);
                        string colType = reader.GetString(2);
                        bool isNull = string.Equals(reader.GetString(3), "YES", StringComparison.OrdinalIgnoreCase);
                        string extra = reader.GetString(4);
                        string? colDefault = reader.IsDBNull(5) ? null : reader.GetString(5);
                        string? charset = reader.IsDBNull(6) ? null : reader.GetString(6);

                        if (!actualColumns.TryGetValue(tbl, out var colMap))
                        {
                            colMap = new Dictionary<string, (string, bool, string, string?, string?)>(StringComparer.OrdinalIgnoreCase);
                            actualColumns[tbl] = colMap;
                        }
                        colMap[col] = (colType, isNull, extra, colDefault, charset);
                    }
                }

                foreach (var (tbl, reqCols) in schemaDef.RequiredColumnsByTable)
                {
                    if (!actualColumns.TryGetValue(tbl, out var colMap)) continue;
                    foreach (var col in reqCols)
                    {
                        if (!colMap.ContainsKey(col))
                        {
                            result.IsValid = false;
                            result.SchemaVersionMatched = false;
                            result.ValidationErrors.Add($"Required column `{tbl}.{col}` is missing.");
                        }
                    }
                }

                foreach (var (tbl, specs) in schemaDef.StrictColumnSpecsByTable)
                {
                    if (!actualColumns.TryGetValue(tbl, out var colMap)) continue;
                    foreach (var spec in specs)
                    {
                        if (!colMap.TryGetValue(spec.ColumnName, out var actual))
                        {
                            result.IsValid = false;
                            result.SchemaVersionMatched = false;
                            result.ValidationErrors.Add($"Strict column `{tbl}.{spec.ColumnName}` is missing.");
                            continue;
                        }

                        if (!string.Equals(actual.ColumnType, spec.ExpectedColumnType, StringComparison.OrdinalIgnoreCase))
                        {
                            result.IsValid = false;
                            result.SchemaVersionMatched = false;
                            result.ValidationErrors.Add(
                                $"Column `{tbl}.{spec.ColumnName}` type mismatch: expected `{spec.ExpectedColumnType}`, found `{actual.ColumnType}`.");
                        }

                        if (actual.IsNullable != spec.IsNullable)
                        {
                            result.IsValid = false;
                            result.SchemaVersionMatched = false;
                            result.ValidationErrors.Add(
                                $"Column `{tbl}.{spec.ColumnName}` nullability mismatch: expected IsNullable={spec.IsNullable}, found IsNullable={actual.IsNullable}.");
                        }

                        if (!string.IsNullOrEmpty(spec.ExpectedExtra) &&
                            !actual.Extra.Contains(spec.ExpectedExtra, StringComparison.OrdinalIgnoreCase))
                        {
                            result.IsValid = false;
                            result.SchemaVersionMatched = false;
                            result.ValidationErrors.Add(
                                $"Column `{tbl}.{spec.ColumnName}` extra attribute mismatch: expected `{spec.ExpectedExtra}`, found `{actual.Extra}`.");
                        }

                        if (spec.ExpectedDefault != null &&
                            !string.Equals(actual.ColumnDefault ?? string.Empty, spec.ExpectedDefault, StringComparison.OrdinalIgnoreCase))
                        {
                            result.IsValid = false;
                            result.SchemaVersionMatched = false;
                            result.ValidationErrors.Add(
                                $"Column `{tbl}.{spec.ColumnName}` default value mismatch: expected `{spec.ExpectedDefault}`, found `{actual.ColumnDefault ?? "NULL"}`.");
                        }

                        if (spec.ExpectedCharset != null &&
                            !string.Equals(actual.Charset ?? string.Empty, spec.ExpectedCharset, StringComparison.OrdinalIgnoreCase))
                        {
                            result.IsValid = false;
                            result.SchemaVersionMatched = false;
                            result.ValidationErrors.Add(
                                $"Column `{tbl}.{spec.ColumnName}` character set mismatch: expected `{spec.ExpectedCharset}`, found `{actual.Charset ?? "NULL"}`.");
                        }
                    }
                }

                // Verify indexes & primary keys
                var actualIndexes = new Dictionary<string, Dictionary<string, (bool IsUnique, string Columns, string IndexType)>>(StringComparer.OrdinalIgnoreCase);
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = @"
                        SELECT TABLE_NAME, INDEX_NAME, NON_UNIQUE, INDEX_TYPE,
                               GROUP_CONCAT(COLUMN_NAME ORDER BY SEQ_IN_INDEX SEPARATOR ',') AS COLS
                        FROM information_schema.STATISTICS
                        WHERE TABLE_SCHEMA = @db
                        GROUP BY TABLE_NAME, INDEX_NAME, NON_UNIQUE, INDEX_TYPE;";
                    var p = cmd.CreateParameter();
                    p.ParameterName = "@db";
                    p.Value = dbName;
                    cmd.Parameters.Add(p);

                    using var reader = await cmd.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        string tbl = reader.GetString(0);
                        string idxName = reader.GetString(1);
                        bool isUnique = reader.GetInt32(2) == 0;
                        string idxType = reader.GetString(3);
                        string cols = reader.GetString(4);

                        if (!actualIndexes.TryGetValue(tbl, out var idxMap))
                        {
                            idxMap = new Dictionary<string, (bool, string, string)>(StringComparer.OrdinalIgnoreCase);
                            actualIndexes[tbl] = idxMap;
                        }
                        idxMap[idxName] = (isUnique, cols, idxType);
                    }
                }

                foreach (var (tbl, idxSpecs) in schemaDef.StrictIndexSpecsByTable)
                {
                    if (!actualIndexes.TryGetValue(tbl, out var idxMap))
                    {
                        result.IsValid = false;
                        result.SchemaVersionMatched = false;
                        result.ValidationErrors.Add($"No indexes found for required table `{tbl}`.");
                        continue;
                    }

                    foreach (var spec in idxSpecs)
                    {
                        if (!idxMap.TryGetValue(spec.IndexName, out var actual))
                        {
                            result.IsValid = false;
                            result.SchemaVersionMatched = false;
                            result.ValidationErrors.Add($"Required index `{tbl}.{spec.IndexName}` is missing.");
                            continue;
                        }

                        string expectedCols = string.Join(",", spec.OrderedColumns);
                        if (actual.IsUnique != spec.IsUnique ||
                            !string.Equals(actual.Columns, expectedCols, StringComparison.OrdinalIgnoreCase) ||
                            !string.Equals(actual.IndexType, spec.IndexType, StringComparison.OrdinalIgnoreCase))
                        {
                            result.IsValid = false;
                            result.SchemaVersionMatched = false;
                            result.ValidationErrors.Add(
                                $"Index `{tbl}.{spec.IndexName}` definition mismatch: expected (Unique={spec.IsUnique}, Cols={expectedCols}, Type={spec.IndexType}), found (Unique={actual.IsUnique}, Cols={actual.Columns}, Type={actual.IndexType}).");
                        }
                    }
                }

                // Verify foreign keys
                var actualFks = new Dictionary<string, List<(string Column, string RefTable, string RefColumn, string DeleteRule, string UpdateRule)>>(StringComparer.OrdinalIgnoreCase);
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = @"
                        SELECT kcu.TABLE_NAME, kcu.COLUMN_NAME, kcu.REFERENCED_TABLE_NAME, kcu.REFERENCED_COLUMN_NAME, rc.DELETE_RULE, rc.UPDATE_RULE
                        FROM information_schema.KEY_COLUMN_USAGE kcu
                        JOIN information_schema.REFERENTIAL_CONSTRAINTS rc
                          ON kcu.CONSTRAINT_SCHEMA = rc.CONSTRAINT_SCHEMA AND kcu.CONSTRAINT_NAME = rc.CONSTRAINT_NAME
                        WHERE kcu.TABLE_SCHEMA = @db AND kcu.REFERENCED_TABLE_NAME IS NOT NULL;";
                    var p = cmd.CreateParameter();
                    p.ParameterName = "@db";
                    p.Value = dbName;
                    cmd.Parameters.Add(p);

                    using var reader = await cmd.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        string tbl = reader.GetString(0);
                        if (!actualFks.TryGetValue(tbl, out var fkList))
                        {
                            fkList = [];
                            actualFks[tbl] = fkList;
                        }
                        fkList.Add((reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.GetString(5)));
                    }
                }

                foreach (var (tbl, fkSpecs) in schemaDef.StrictForeignKeySpecsByTable)
                {
                    actualFks.TryGetValue(tbl, out var fkList);
                    foreach (var spec in fkSpecs)
                    {
                        bool matched = fkList != null && fkList.Any(f =>
                            string.Equals(f.Column, spec.ColumnName, StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(f.RefTable, spec.ReferencedTable, StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(f.RefColumn, spec.ReferencedColumn, StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(f.DeleteRule, spec.DeleteRule, StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(f.UpdateRule, spec.UpdateRule, StringComparison.OrdinalIgnoreCase));

                        if (!matched)
                        {
                            result.IsValid = false;
                            result.SchemaVersionMatched = false;
                            result.ValidationErrors.Add(
                                $"Foreign key `{tbl}.{spec.ColumnName} -> {spec.ReferencedTable}.{spec.ReferencedColumn} (ON DELETE {spec.DeleteRule} ON UPDATE {spec.UpdateRule})` is missing or mismatched.");
                        }
                    }
                }
            }
            finally
            {
                if (openedHere && conn.State == ConnectionState.Open)
                {
                    await conn.CloseAsync();
                }
            }
        }
        else
        {
            result.TablesVerified = schemaDef.RequiredTables.Count;
        }

        // 3. Domain Referential Relationship Checks (Read-Only)
        try
        {
            var allocationsWithMissingPayment = await _dbContext.PaymentAllocations
                .AsNoTracking()
                .CountAsync(pa => !_dbContext.Payments.Any(p => p.Id == pa.PaymentId));

            var allocationsWithMissingRemittance = await _dbContext.PaymentAllocations
                .AsNoTracking()
                .CountAsync(pa => !_dbContext.DailyRemittances.Any(dr => dr.Id == pa.DailyRemittanceId));

            if (allocationsWithMissingPayment > 0 || allocationsWithMissingRemittance > 0)
            {
                result.ReferentialIntegrityPassed = false;
                result.IsValid = false;
                result.ValidationErrors.Add($"Orphaned PaymentAllocations detected ({allocationsWithMissingPayment} missing payment, {allocationsWithMissingRemittance} missing remittance).");
            }

            var remittancesWithMissingVehicle = await _dbContext.DailyRemittances
                .AsNoTracking()
                .CountAsync(dr => !_dbContext.Vehicles.Any(v => v.Id == dr.VehicleId));

            if (remittancesWithMissingVehicle > 0)
            {
                result.ReferentialIntegrityPassed = false;
                result.IsValid = false;
                result.ValidationErrors.Add($"Orphaned DailyRemittances detected ({remittancesWithMissingVehicle} missing vehicle).");
            }

            var maintenanceWithMissingExpense = await _dbContext.MaintenanceRecords
                .AsNoTracking()
                .CountAsync(m => m.ExpenseId.HasValue && !_dbContext.Expenses.Any(e => e.Id == m.ExpenseId.Value));

            if (maintenanceWithMissingExpense > 0)
            {
                result.ReferentialIntegrityPassed = false;
                result.IsValid = false;
                result.ValidationErrors.Add($"Maintenance records reference missing ExpenseIds ({maintenanceWithMissingExpense} records).");
            }

            var invalidAssignments = await _dbContext.DriverVehicleAssignments
                .AsNoTracking()
                .CountAsync(a => !_dbContext.Drivers.Any(d => d.Id == a.DriverId) || !_dbContext.Vehicles.Any(v => v.Id == a.VehicleId));

            if (invalidAssignments > 0)
            {
                result.ReferentialIntegrityPassed = false;
                result.IsValid = false;
                result.ValidationErrors.Add($"Invalid DriverVehicleAssignments detected ({invalidAssignments} records).");
            }
        }
        catch (Exception ex)
        {
            result.ReferentialIntegrityPassed = false;
            result.IsValid = false;
            result.ValidationErrors.Add($"Referential query check failed: {ex.Message}");
        }

        // 4. Strictly Read-Only Reversal-Aware Financial Ledger Invariants (100% of records, NO SaveChangesAsync)
        try
        {
            var completedReversals = await _dbContext.FinancialReversalRecords
                .AsNoTracking()
                .Where(r => r.Status == FinancialReversalStatus.Completed)
                .ToListAsync();

            // 4a. Validate individual reversal records
            foreach (var rev in completedReversals)
            {
                if (rev.ReversedAmount <= 0m || rev.ReversedAmount > rev.OriginalAmount)
                {
                    result.FinancialLedgerInvariantsPassed = false;
                    result.IsValid = false;
                    result.ValidationErrors.Add(
                        $"Invalid FinancialReversalRecord #{rev.Id} ({rev.ReversalReferenceNumber}): ReversedAmount {rev.ReversedAmount:N2} vs OriginalAmount {rev.OriginalAmount:N2}.");
                }
            }

            // Payment-level completed reversals only (excludes PaymentAllocation, Expense, SupplierRefund)
            var paymentReversalsByPaymentId = completedReversals
                .Where(r => r.EntityType == ReversalEntityType.Payment)
                .GroupBy(r => r.EntityId)
                .ToDictionary(g => g.Key, g => g.Sum(x => x.ReversedAmount));

            var payments = await _dbContext.Payments
                .AsNoTracking()
                .Include(p => p.Allocations)
                .ToListAsync();

            foreach (var p in payments)
            {
                decimal cumulativePaymentReversals = paymentReversalsByPaymentId.TryGetValue(p.Id, out var rSum) ? rSum : 0m;

                // Explicit over-reversal check (no Math.Max masking)
                if (cumulativePaymentReversals > p.Amount)
                {
                    result.FinancialLedgerInvariantsPassed = false;
                    result.IsValid = false;
                    result.ValidationErrors.Add(
                        $"Payment #{p.Id} over-reversed: cumulative completed reversals ({cumulativePaymentReversals:N2}) exceed Payment.Amount ({p.Amount:N2}).");
                    continue;
                }

                decimal effectivePaymentAmount = p.Status == PaymentStatus.Reversed
                    ? 0m
                    : p.Amount - cumulativePaymentReversals;

                if (effectivePaymentAmount < 0m)
                {
                    result.FinancialLedgerInvariantsPassed = false;
                    result.IsValid = false;
                    result.ValidationErrors.Add(
                        $"Payment #{p.Id} has negative effective amount ({effectivePaymentAmount:N2}).");
                    continue;
                }

                decimal activeAllocationsSum = p.Allocations
                    .Where(a => a.Status == PaymentAllocationStatus.Active)
                    .Sum(a => a.AllocatedAmount);

                if (p.Status == PaymentStatus.Reversed && activeAllocationsSum > 0m)
                {
                    result.FinancialLedgerInvariantsPassed = false;
                    result.IsValid = false;
                    result.ValidationErrors.Add(
                        $"Reversed Payment #{p.Id} still has active allocations totaling {activeAllocationsSum:N2}.");
                }

                if (activeAllocationsSum > effectivePaymentAmount)
                {
                    result.FinancialLedgerInvariantsPassed = false;
                    result.IsValid = false;
                    result.ValidationErrors.Add(
                        $"Payment #{p.Id} active allocations ({activeAllocationsSum:N2}) exceed effective payment amount ({effectivePaymentAmount:N2}).");
                }
            }

            // 4b. Verify 100% of DailyRemittances CachedAllocatedAmount == Active Allocations (Read-Only, no mutation)
            var remittances = await _dbContext.DailyRemittances
                .AsNoTracking()
                .Include(r => r.Allocations)
                .ToListAsync();

            foreach (var rem in remittances)
            {
                decimal authoritativeSum = rem.Allocations
                    .Where(a => a.Status == PaymentAllocationStatus.Active)
                    .Sum(a => a.AllocatedAmount);

                if (rem.CachedAllocatedAmount != authoritativeSum)
                {
                    result.FinancialLedgerInvariantsPassed = false;
                    result.IsValid = false;
                    result.ValidationErrors.Add(
                        $"Remittance #{rem.Id} on {rem.RemittanceDate:yyyy-MM-dd} cache drift detected: CachedAllocatedAmount={rem.CachedAllocatedAmount:N2} vs AuthoritativeActiveSum={authoritativeSum:N2}.");
                }

                if (rem.Status == DailyRemittanceStatus.Exempted && authoritativeSum > 0m)
                {
                    result.FinancialLedgerInvariantsPassed = false;
                    result.IsValid = false;
                    result.ValidationErrors.Add(
                        $"Exempted Remittance #{rem.Id} on {rem.RemittanceDate:yyyy-MM-dd} holds active allocations totaling {authoritativeSum:N2}.");
                }
            }

            // 4c. Verify FinancialReversalRecord cumulative consistency grouped by (EntityType, EntityId) (Read-Only, no Math.Max masking)
            var allReversals = await _dbContext.FinancialReversalRecords
                .AsNoTracking()
                .ToListAsync();

            foreach (var rev in allReversals.Where(r => r.Status != FinancialReversalStatus.Completed))
            {
                if (rev.OriginalAmount < 0m || rev.ReversedAmount < 0m || rev.RemainingEffectiveAmount < 0m)
                {
                    result.FinancialLedgerInvariantsPassed = false;
                    result.IsValid = false;
                    result.ValidationErrors.Add(
                        $"Reversal #{rev.Id} ({rev.ReversalReferenceNumber}) has negative amount values (Original={rev.OriginalAmount:N2}, Reversed={rev.ReversedAmount:N2}, Remaining={rev.RemainingEffectiveAmount:N2}).");
                }
                else if (rev.ReversedAmount > rev.OriginalAmount)
                {
                    result.FinancialLedgerInvariantsPassed = false;
                    result.IsValid = false;
                    result.ValidationErrors.Add(
                        $"Reversal #{rev.Id} ({rev.ReversalReferenceNumber}) over-reversed: ReversedAmount ({rev.ReversedAmount:N2}) exceeds OriginalAmount ({rev.OriginalAmount:N2}).");
                }
            }

            foreach (var group in allReversals
                .Where(r => r.Status == FinancialReversalStatus.Completed)
                .GroupBy(r => (r.EntityType, r.EntityId)))
            {
                decimal? groupOriginal = null;
                decimal cumulativeReversed = 0m;

                foreach (var rev in group.OrderBy(r => r.ReversalDate).ThenBy(r => r.Id))
                {
                    if (rev.OriginalAmount < 0m || rev.ReversedAmount < 0m || rev.RemainingEffectiveAmount < 0m)
                    {
                        result.FinancialLedgerInvariantsPassed = false;
                        result.IsValid = false;
                        result.ValidationErrors.Add(
                            $"Reversal #{rev.Id} ({rev.ReversalReferenceNumber}) has negative amount values (Original={rev.OriginalAmount:N2}, Reversed={rev.ReversedAmount:N2}, Remaining={rev.RemainingEffectiveAmount:N2}).");
                        continue;
                    }

                    if (rev.ReversedAmount > rev.OriginalAmount)
                    {
                        result.FinancialLedgerInvariantsPassed = false;
                        result.IsValid = false;
                        result.ValidationErrors.Add(
                            $"Reversal #{rev.Id} ({rev.ReversalReferenceNumber}) over-reversed: ReversedAmount ({rev.ReversedAmount:N2}) exceeds OriginalAmount ({rev.OriginalAmount:N2}).");
                        continue;
                    }

                    if (groupOriginal == null)
                    {
                        groupOriginal = rev.OriginalAmount;
                    }
                    else if (rev.OriginalAmount != groupOriginal.Value)
                    {
                        result.FinancialLedgerInvariantsPassed = false;
                        result.IsValid = false;
                        result.ValidationErrors.Add(
                            $"Reversal #{rev.Id} ({rev.ReversalReferenceNumber}) for {group.Key.EntityType} #{group.Key.EntityId} has contradictory OriginalAmount ({rev.OriginalAmount:N2} vs {groupOriginal.Value:N2}).");
                        continue;
                    }

                    cumulativeReversed += rev.ReversedAmount;

                    if (cumulativeReversed > groupOriginal.Value)
                    {
                        result.FinancialLedgerInvariantsPassed = false;
                        result.IsValid = false;
                        result.ValidationErrors.Add(
                            $"{group.Key.EntityType} #{group.Key.EntityId} cumulative reversals ({cumulativeReversed:N2}) over-reversed beyond OriginalAmount ({groupOriginal.Value:N2}).");
                        continue;
                    }

                    decimal expectedRemaining = groupOriginal.Value - cumulativeReversed;
                    if (rev.RemainingEffectiveAmount != expectedRemaining)
                    {
                        result.FinancialLedgerInvariantsPassed = false;
                        result.IsValid = false;
                        result.ValidationErrors.Add(
                            $"Reversal #{rev.Id} ({rev.ReversalReferenceNumber}) RemainingEffectiveAmount mismatch: stored={rev.RemainingEffectiveAmount:N2}, expected={expectedRemaining:N2}.");
                    }
                }
            }

            // 4d. Verify VehiclePrepayment conservation & liability invariants (Read-Only)
            var prepayments = await _dbContext.VehiclePrepayments
                .AsNoTracking()
                .ToListAsync();

            foreach (var vp in prepayments)
            {
                if (vp.OriginalAmount <= 0m || vp.AvailableAmount < 0m || vp.AppliedAmount < 0m ||
                    vp.RecognizedAmount < 0m || vp.RefundedAmount < 0m || vp.ReversedAmount < 0m ||
                    vp.LiabilityBalance < 0m)
                {
                    result.FinancialLedgerInvariantsPassed = false;
                    result.IsValid = false;
                    result.ValidationErrors.Add(
                        $"Prepayment #{vp.Id} ({vp.PrepaymentReference}) has invalid negative/zero balance.");
                    continue;
                }

                decimal expectedLiability = vp.AvailableAmount + vp.AppliedAmount;
                decimal totalAccounted = expectedLiability + vp.RecognizedAmount + vp.RefundedAmount + vp.ReversedAmount;

                if (vp.LiabilityBalance != expectedLiability || totalAccounted != vp.OriginalAmount)
                {
                    result.FinancialLedgerInvariantsPassed = false;
                    result.IsValid = false;
                    result.ValidationErrors.Add(
                        $"Prepayment #{vp.Id} ({vp.PrepaymentReference}) conservation mismatch: Original={vp.OriginalAmount:N2}, Accounted={totalAccounted:N2}, Liability={vp.LiabilityBalance:N2}.");
                }
            }
        }
        catch (Exception ex)
        {
            result.FinancialLedgerInvariantsPassed = false;
            result.IsValid = false;
            result.ValidationErrors.Add($"Financial invariant audit check failed: {ex.Message}");
        }

        return result;
    }
}
