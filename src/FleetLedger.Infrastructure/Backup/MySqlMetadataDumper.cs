using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using FleetLedger.Infrastructure.Data;

namespace FleetLedger.Infrastructure.Backup;

public class MySqlMetadataDumper(FleetLedgerDbContext dbContext)
{
    private readonly FleetLedgerDbContext _dbContext = dbContext;

    public async Task<(string SqlScript, int TableCount)> DumpDatabaseAsync()
    {
        var sb = new StringBuilder();
        sb.AppendLine("-- --------------------------------------------------------");
        sb.AppendLine("-- FleetLedger Database Dump (Pure C# Metadata Dumper)");
        sb.AppendLine($"-- Generated at: {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss} UTC");
        sb.AppendLine("-- --------------------------------------------------------");
        sb.AppendLine("SET FOREIGN_KEY_CHECKS = 0;");
        sb.AppendLine();

        int tableCount = 0;

        // Try extracting from information_schema if real database connection is open and MySQL
        bool isRealMySql = false;
        try
        {
            var conn = _dbContext.Database.GetDbConnection();
            if (conn.State != System.Data.ConnectionState.Open)
            {
                await conn.OpenAsync();
            }
            if (_dbContext.Database.IsMySql())
            {
                isRealMySql = true;
            }
        }
        catch
        {
            isRealMySql = false;
        }

        if (isRealMySql)
        {
            tableCount = await DumpViaMySqlInformationSchemaAsync(sb);
        }
        else
        {
            // Fallback to EF Core Model Metadata (supported across In-Memory, SQLite, and MySQL)
            tableCount = await DumpViaEfCoreModelMetadataAsync(sb);
        }

        sb.AppendLine();
        sb.AppendLine("SET FOREIGN_KEY_CHECKS = 1;");
        sb.AppendLine("-- --------------------------------------------------------");
        sb.AppendLine("-- End of FleetLedger Database Dump");
        sb.AppendLine("-- --------------------------------------------------------");

        return (sb.ToString(), tableCount);
    }

    private async Task<int> DumpViaMySqlInformationSchemaAsync(StringBuilder sb)
    {
        var conn = _dbContext.Database.GetDbConnection();
        string dbName = conn.Database;
        int tableCount = 0;

        // 1. Fetch tables
        var tables = new List<string>();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT TABLE_NAME FROM information_schema.tables WHERE TABLE_SCHEMA = @db AND TABLE_TYPE = 'BASE TABLE' ORDER BY TABLE_NAME;";
            var p = cmd.CreateParameter();
            p.ParameterName = "@db";
            p.Value = dbName;
            cmd.Parameters.Add(p);

            using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                tables.Add(reader.GetString(0));
            }
        }

        foreach (var tableName in tables)
        {
            tableCount++;
            sb.AppendLine($"-- Table: `{tableName}`");
            sb.AppendLine($"DROP TABLE IF EXISTS `{tableName}`;");

            // Fetch CREATE TABLE statement
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = $"SHOW CREATE TABLE `{tableName}`;";
                try
                {
                    using var reader = await cmd.ExecuteReaderAsync();
                    if (await reader.ReadAsync())
                    {
                        string createSql = reader.GetString(1);
                        sb.AppendLine(createSql + ";");
                        sb.AppendLine();
                    }
                }
                catch
                {
                    // Fallback to model metadata for this table if SHOW CREATE fails
                    AppendCreateTableFromModel(sb, tableName);
                }
            }

            // Fetch table data rows
            await DumpTableDataAsync(sb, tableName, conn);
        }

        return tableCount;
    }

    private async Task<int> DumpViaEfCoreModelMetadataAsync(StringBuilder sb)
    {
        var model = _dbContext.Model;
        var entityTypes = model.GetEntityTypes().ToList();
        int tableCount = 0;

        foreach (var entityType in entityTypes)
        {
            string? tableName = entityType.GetTableName();
            if (string.IsNullOrEmpty(tableName)) continue;

            tableCount++;
            sb.AppendLine($"-- Table: `{tableName}`");
            sb.AppendLine($"DROP TABLE IF EXISTS `{tableName}`;");

            AppendCreateTableFromEntityType(sb, entityType, tableName);
            sb.AppendLine();

            await DumpEntityTypeDataAsync(sb, entityType, tableName);
        }

        return tableCount;
    }

    private static void AppendCreateTableFromEntityType(StringBuilder sb, IEntityType entityType, string tableName)
    {
        sb.AppendLine($"CREATE TABLE `{tableName}` (");

        var columnDefs = new List<string>();
        var primaryKeyProps = entityType.FindPrimaryKey()?.Properties;

        foreach (var prop in entityType.GetProperties())
        {
            string colName = prop.GetColumnName();
            string colType = GetSqlTypeForProperty(prop);
            string nullability = prop.IsNullable ? "NULL" : "NOT NULL";
            string autoInc = (primaryKeyProps != null && primaryKeyProps.Contains(prop) && prop.ClrType == typeof(int))
                ? " AUTO_INCREMENT"
                : "";

            columnDefs.Add($"  `{colName}` {colType} {nullability}{autoInc}");
        }

        if (primaryKeyProps != null && primaryKeyProps.Count > 0)
        {
            string pkCols = string.Join(", ", primaryKeyProps.Select(p => $"`{p.GetColumnName()}`"));
            columnDefs.Add($"  PRIMARY KEY ({pkCols})");
        }

        foreach (var index in entityType.GetIndexes())
        {
            string idxCols = string.Join(", ", index.Properties.Select(p => $"`{p.GetColumnName()}`"));
            string unique = index.IsUnique ? "UNIQUE " : "";
            string idxName = index.GetDatabaseName() ?? $"idx_{tableName}_{string.Join("_", index.Properties.Select(p => p.GetColumnName()))}";
            columnDefs.Add($"  {unique}KEY `{idxName}` ({idxCols})");
        }

        sb.AppendLine(string.Join("," + Environment.NewLine, columnDefs));
        sb.AppendLine(") ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;");
    }

    private void AppendCreateTableFromModel(StringBuilder sb, string tableName)
    {
        var entityType = _dbContext.Model.GetEntityTypes().FirstOrDefault(e => e.GetTableName() == tableName);
        if (entityType != null)
        {
            AppendCreateTableFromEntityType(sb, entityType, tableName);
        }
    }

    private static string GetSqlTypeForProperty(IProperty prop)
    {
        var clrType = Nullable.GetUnderlyingType(prop.ClrType) ?? prop.ClrType;

        if (clrType == typeof(int)) return "INT";
        if (clrType == typeof(long)) return "BIGINT";
        if (clrType == typeof(short)) return "SMALLINT";
        if (clrType == typeof(decimal)) return "DECIMAL(18,2)";
        if (clrType == typeof(double) || clrType == typeof(float)) return "DOUBLE";
        if (clrType == typeof(bool)) return "TINYINT(1)";
        if (clrType == typeof(DateTime)) return "DATETIME(6)";
        if (clrType == typeof(TimeSpan)) return "TIME";
        if (clrType == typeof(Guid)) return "VARCHAR(36)";
        if (clrType.IsEnum) return "VARCHAR(50)";

        int? maxLength = prop.GetMaxLength();
        if (maxLength.HasValue) return $"VARCHAR({maxLength.Value})";

        return "TEXT";
    }

    private static async Task DumpTableDataAsync(StringBuilder sb, string tableName, DbConnection conn)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT * FROM `{tableName}`;";

        using var reader = await cmd.ExecuteReaderAsync();
        var rowValues = new List<string>();

        while (await reader.ReadAsync())
        {
            var vals = new List<string>();
            for (int i = 0; i < reader.FieldCount; i++)
            {
                if (reader.IsDBNull(i))
                {
                    vals.Add("NULL");
                }
                else
                {
                    object val = reader.GetValue(i);
                    vals.Add(FormatSqlValue(val));
                }
            }
            rowValues.Add($"({string.Join(", ", vals)})");

            // Batch insert every 500 rows
            if (rowValues.Count >= 500)
            {
                sb.AppendLine($"INSERT INTO `{tableName}` VALUES {string.Join(", ", rowValues)};");
                rowValues.Clear();
            }
        }

        if (rowValues.Count > 0)
        {
            sb.AppendLine($"INSERT INTO `{tableName}` VALUES {string.Join(", ", rowValues)};");
            sb.AppendLine();
        }
    }

    private async Task DumpEntityTypeDataAsync(StringBuilder sb, IEntityType entityType, string tableName)
    {
        var props = entityType.GetProperties().ToList();
        var propNames = props.Select(p => $"`{p.GetColumnName()}`").ToList();
        string colList = string.Join(", ", propNames);

        try
        {
            if (_dbContext.Database.IsRelational())
            {
                var conn = _dbContext.Database.GetDbConnection();
                if (conn.State != System.Data.ConnectionState.Open)
                {
                    await conn.OpenAsync();
                }

                using var cmd = conn.CreateCommand();
                cmd.CommandText = $"SELECT {colList} FROM `{tableName}`;";
                using var reader = await cmd.ExecuteReaderAsync();

                var rowValues = new List<string>();
                while (await reader.ReadAsync())
                {
                    var vals = new List<string>();
                    for (int i = 0; i < reader.FieldCount; i++)
                    {
                        if (reader.IsDBNull(i))
                        {
                            vals.Add("NULL");
                        }
                        else
                        {
                            vals.Add(FormatSqlValue(reader.GetValue(i)));
                        }
                    }
                    rowValues.Add($"({string.Join(", ", vals)})");

                    if (rowValues.Count >= 500)
                    {
                        sb.AppendLine($"INSERT INTO `{tableName}` ({colList}) VALUES {string.Join(", ", rowValues)};");
                        rowValues.Clear();
                    }
                }

                if (rowValues.Count > 0)
                {
                    sb.AppendLine($"INSERT INTO `{tableName}` ({colList}) VALUES {string.Join(", ", rowValues)};");
                    sb.AppendLine();
                }
            }
            else
            {
                // In-Memory or non-relational EF Core provider
                var clrType = entityType.ClrType;
                var setMethod = typeof(DbContext).GetMethod(nameof(DbContext.Set), Type.EmptyTypes)?.MakeGenericMethod(clrType);
                if (setMethod != null)
                {
                    if (setMethod.Invoke(_dbContext, null) is System.Collections.IEnumerable queryable)
                    {
                        var rowValues = new List<string>();
                        foreach (var item in queryable)
                        {
                            var vals = new List<string>();
                            foreach (var p in props)
                            {
                                var propInfo = p.PropertyInfo;
                                object? val = propInfo?.GetValue(item);
                                vals.Add(FormatSqlValue(val));
                            }
                            rowValues.Add($"({string.Join(", ", vals)})");
                        }

                        if (rowValues.Count > 0)
                        {
                            sb.AppendLine($"INSERT INTO `{tableName}` ({colList}) VALUES {string.Join(", ", rowValues)};");
                            sb.AppendLine();
                        }
                    }
                }
            }
        }
        catch
        {
            // Table might be empty in mock context
        }
    }

    private static string FormatSqlValue(object? val)
    {
        if (val == null || val is DBNull) return "NULL";

        if (val is bool b) return b ? "1" : "0";
        if (val is int || val is long || val is short || val is byte) return val.ToString()!;
        if (val is decimal dec) return dec.ToString("F2", System.Globalization.CultureInfo.InvariantCulture);
        if (val is double dbl) return dbl.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (val is float flt) return flt.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (val is DateTime dt) return $"'{dt:yyyy-MM-dd HH:mm:ss.ffffff}'";
        if (val is TimeSpan ts) return $"'{ts:hh\\:mm\\:ss}'";
        if (val is byte[] bytes) return $"0x{Convert.ToHexString(bytes)}";

        string str = val.ToString() ?? string.Empty;
        string escaped = str.Replace("\\", "\\\\").Replace("'", "''").Replace("\0", "");
        return $"'{escaped}'";
    }
}
