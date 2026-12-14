using System;
using System.Collections.Generic;
using System.Text;

namespace FleetLedger.Infrastructure.Backup;

public sealed record SqlValidationResult(
    bool IsValid,
    IReadOnlyList<string> Statements,
    string? ErrorMessage = null);

/// <summary>
/// Syntax-aware MySQL 8.0 restore script validator and statement splitter.
/// Uses a character-level state machine to isolate string literals, backtick identifiers,
/// comments, and conditional MySQL comments before enforcing statement allowlists and
/// strict destination-database isolation.
/// </summary>
public static class SqlRestoreScriptValidator
{
    private enum LexState
    {
        Normal,
        SingleQuote,
        DoubleQuote,
        Backtick,
        LineComment,
        BlockComment,
        ConditionalComment
    }

    private static readonly HashSet<string> AllowedSetVariables = new(StringComparer.OrdinalIgnoreCase)
    {
        "NAMES",
        "TIME_ZONE",
        "CHARACTER_SET_CLIENT",
        "CHARACTER_SET_RESULTS",
        "COLLATION_CONNECTION",
        "FOREIGN_KEY_CHECKS",
        "UNIQUE_CHECKS",
        "SQL_MODE",
        "SQL_NOTES",
        "AUTOCOMMIT",
        "SESSION",
        "CHARACTER"
    };

    private static readonly HashSet<string> HardBlockedLeadingKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "GRANT",
        "REVOKE",
        "INSTALL",
        "UNINSTALL",
        "LOAD",
        "SHUTDOWN",
        "RESET",
        "PURGE",
        "FLUSH",
        "KILL",
        "CALL",
        "PREPARE",
        "EXECUTE",
        "DEALLOCATE",
        "RENAME",
        "TRUNCATE"
    };

    public static SqlValidationResult ValidateAndSplitStatements(string sqlScript, string expectedDatabase)
    {
        if (string.IsNullOrWhiteSpace(sqlScript))
        {
            return new SqlValidationResult(false, [], "Restore SQL script is empty.");
        }

        if (string.IsNullOrWhiteSpace(expectedDatabase))
        {
            return new SqlValidationResult(false, [], "Destination database name could not be determined.");
        }

        var statements = new List<string>();
        var currentRaw = new StringBuilder();
        var currentExecutable = new StringBuilder();
        var state = LexState.Normal;
        var returnState = LexState.Normal;
        var activeDelimiter = ";";

        for (int i = 0; i < sqlScript.Length; i++)
        {
            char c = sqlScript[i];
            char next = i + 1 < sqlScript.Length ? sqlScript[i + 1] : '\0';
            char next2 = i + 2 < sqlScript.Length ? sqlScript[i + 2] : '\0';

            // Client-side DELIMITER directive at statement boundary (never forwarded to MySqlCommand)
            if (state == LexState.Normal &&
                string.IsNullOrWhiteSpace(currentExecutable.ToString()) &&
                IsAtLineStartOrWhitespace(sqlScript, i) &&
                TryParseDelimiterDirective(sqlScript, i, out var newDelimiter, out var lineEndIndex, out var delimiterError))
            {
                if (delimiterError != null)
                {
                    return new SqlValidationResult(false, [], delimiterError);
                }

                activeDelimiter = newDelimiter!;
                currentRaw.Clear();
                currentExecutable.Clear();
                i = lineEndIndex;
                continue;
            }

            switch (state)
            {
                case LexState.Normal:
                    if (activeDelimiter != ";" &&
                        i + activeDelimiter.Length <= sqlScript.Length &&
                        string.CompareOrdinal(sqlScript, i, activeDelimiter, 0, activeDelimiter.Length) == 0)
                    {
                        var stmt = currentRaw.ToString().Trim();
                        var execView = currentExecutable.ToString().Trim();
                        if (!string.IsNullOrWhiteSpace(execView))
                        {
                            var check = ValidateSingleStatement(stmt, execView, expectedDatabase);
                            if (!check.IsValid)
                            {
                                return new SqlValidationResult(false, [], check.ErrorMessage);
                            }
                            statements.Add(SanitizeDefinerAndSqlSecurity(stmt));
                        }
                        currentRaw.Clear();
                        currentExecutable.Clear();
                        i += activeDelimiter.Length - 1;
                    }
                    else if (c == '\'')
                    {
                        returnState = LexState.Normal;
                        state = LexState.SingleQuote;
                        currentRaw.Append(c);
                        currentExecutable.Append(' ');
                    }
                    else if (c == '"')
                    {
                        returnState = LexState.Normal;
                        state = LexState.DoubleQuote;
                        currentRaw.Append(c);
                        currentExecutable.Append(' ');
                    }
                    else if (c == '`')
                    {
                        returnState = LexState.Normal;
                        state = LexState.Backtick;
                        currentRaw.Append(c);
                        currentExecutable.Append(c);
                    }
                    else if (c == '-' && next == '-' && (i + 2 >= sqlScript.Length || char.IsWhiteSpace(next2)))
                    {
                        state = LexState.LineComment;
                        currentRaw.Append(c);
                    }
                    else if (c == '#')
                    {
                        state = LexState.LineComment;
                        currentRaw.Append(c);
                    }
                    else if (c == '/' && next == '*')
                    {
                        if (next2 == '!')
                        {
                            // MySQL executable conditional comment /*!40101 ... */
                            state = LexState.ConditionalComment;
                            currentRaw.Append("/*!");
                            i += 2;
                            // Skip optional 5-digit version prefix in executable view
                            int v = 0;
                            while (i + 1 < sqlScript.Length && v < 5 && char.IsDigit(sqlScript[i + 1]))
                            {
                                i++;
                                currentRaw.Append(sqlScript[i]);
                                v++;
                            }
                            currentExecutable.Append(' ');
                        }
                        else
                        {
                            state = LexState.BlockComment;
                            currentRaw.Append("/*");
                            i++;
                        }
                    }
                    else if (activeDelimiter == ";" && c == ';')
                    {
                        var execView = currentExecutable.ToString().Trim();
                        if (IsInsideCompoundBlock(execView))
                        {
                            currentRaw.Append(c);
                            currentExecutable.Append(c);
                        }
                        else
                        {
                            var stmt = currentRaw.ToString().Trim();
                            if (!string.IsNullOrWhiteSpace(execView))
                            {
                                var check = ValidateSingleStatement(stmt, execView, expectedDatabase);
                                if (!check.IsValid)
                                {
                                    return new SqlValidationResult(false, [], check.ErrorMessage);
                                }
                                statements.Add(SanitizeDefinerAndSqlSecurity(stmt));
                            }
                            currentRaw.Clear();
                            currentExecutable.Clear();
                        }
                    }
                    else
                    {
                        currentRaw.Append(c);
                        currentExecutable.Append(c);
                    }
                    break;

                case LexState.SingleQuote:
                    currentRaw.Append(c);
                    if (c == '\\' && i + 1 < sqlScript.Length)
                    {
                        i++;
                        currentRaw.Append(sqlScript[i]);
                    }
                    else if (c == '\'' && next == '\'')
                    {
                        i++;
                        currentRaw.Append('\'');
                    }
                    else if (c == '\'')
                    {
                        state = returnState;
                    }
                    break;

                case LexState.DoubleQuote:
                    currentRaw.Append(c);
                    if (c == '\\' && i + 1 < sqlScript.Length)
                    {
                        i++;
                        currentRaw.Append(sqlScript[i]);
                    }
                    else if (c == '"' && next == '"')
                    {
                        i++;
                        currentRaw.Append('"');
                    }
                    else if (c == '"')
                    {
                        state = returnState;
                    }
                    break;

                case LexState.Backtick:
                    currentRaw.Append(c);
                    currentExecutable.Append(c);
                    if (c == '`' && next == '`')
                    {
                        i++;
                        currentRaw.Append('`');
                        currentExecutable.Append('`');
                    }
                    else if (c == '`')
                    {
                        state = returnState;
                    }
                    break;

                case LexState.LineComment:
                    currentRaw.Append(c);
                    if (c == '\n')
                    {
                        state = LexState.Normal;
                        currentExecutable.Append(' ');
                    }
                    break;

                case LexState.BlockComment:
                    currentRaw.Append(c);
                    if (c == '*' && next == '/')
                    {
                        currentRaw.Append('/');
                        i++;
                        state = LexState.Normal;
                        currentExecutable.Append(' ');
                    }
                    break;

                case LexState.ConditionalComment:
                    if (c == '*' && next == '/')
                    {
                        currentRaw.Append("*/");
                        i++;
                        state = LexState.Normal;
                        currentExecutable.Append(' ');
                    }
                    else if (c == '\'')
                    {
                        returnState = LexState.ConditionalComment;
                        state = LexState.SingleQuote;
                        currentRaw.Append(c);
                        currentExecutable.Append(' ');
                    }
                    else if (c == '"')
                    {
                        returnState = LexState.ConditionalComment;
                        state = LexState.DoubleQuote;
                        currentRaw.Append(c);
                        currentExecutable.Append(' ');
                    }
                    else if (c == '`')
                    {
                        returnState = LexState.ConditionalComment;
                        state = LexState.Backtick;
                        currentRaw.Append(c);
                        currentExecutable.Append(c);
                    }
                    else
                    {
                        currentRaw.Append(c);
                        currentExecutable.Append(c);
                    }
                    break;
            }
        }

        if (state is LexState.SingleQuote or LexState.DoubleQuote or LexState.Backtick or LexState.BlockComment or LexState.ConditionalComment)
        {
            return new SqlValidationResult(false, [], $"Malformed SQL script: unterminated {state} at end of file.");
        }

        var trailingExec = currentExecutable.ToString().Trim();
        if (!string.IsNullOrWhiteSpace(trailingExec))
        {
            var trailingStmt = SanitizeDefinerAndSqlSecurity(currentRaw.ToString().Trim());
            var check = ValidateSingleStatement(trailingStmt, trailingExec, expectedDatabase);
            if (!check.IsValid)
            {
                return new SqlValidationResult(false, [], check.ErrorMessage);
            }
            statements.Add(trailingStmt);
        }

        if (statements.Count == 0)
        {
            return new SqlValidationResult(false, [], "Restore SQL script contained no executable statements.");
        }

        return new SqlValidationResult(true, statements);
    }

    private static (bool IsValid, string? ErrorMessage) ValidateSingleStatement(
        string rawStmt,
        string execView,
        string expectedDatabase)
    {
        // Reject INTO OUTFILE / INTO DUMPFILE / LOAD DATA anywhere in executable SQL
        var tokens = TokenizeExecutable(execView);
        if (tokens.Count == 0) return (true, null);

        for (int i = 0; i < tokens.Count; i++)
        {
            if (tokens[i].Equals("OUTFILE", StringComparison.OrdinalIgnoreCase) ||
                tokens[i].Equals("DUMPFILE", StringComparison.OrdinalIgnoreCase))
            {
                return (false, "Unsafe SQL rejected: INTO OUTFILE / INTO DUMPFILE is prohibited during restore.");
            }
        }

        string lead = tokens[0];

        if (HardBlockedLeadingKeywords.Contains(lead))
        {
            return (false, $"Unsafe SQL rejected: '{lead.ToUpperInvariant()}' statements are not permitted in restore scripts.");
        }

        // Re-tokenize sanitized statement if DEFINER is present so backtick-quoted @`10.0.0.5` hosts are not misread as schema.table
        var checkTokens = execView.Contains("DEFINER", StringComparison.OrdinalIgnoreCase)
            ? TokenizeExecutable(SanitizeDefinerAndSqlSecurity(execView))
            : tokens;

        var localTables = CollectLocalTablesAndAliases(checkTokens);
        bool isTrigger = checkTokens.Any(t => t.Equals("TRIGGER", StringComparison.OrdinalIgnoreCase));

        // Check cross-schema qualified identifiers: ident1 . ident2 (ignoring decimal literals like 8500.00, trigger NEW./OLD., and local table.col)
        for (int i = 1; i < checkTokens.Count - 1; i++)
        {
            if (checkTokens[i] == ".")
            {
                bool isNumericDecimal =
                    checkTokens[i - 1].Length > 0 && checkTokens[i - 1].All(char.IsDigit) &&
                    checkTokens[i + 1].Length > 0 && checkTokens[i + 1].All(char.IsDigit);

                if (isNumericDecimal)
                {
                    continue;
                }

                string schemaIdent = NormalizeIdentifier(checkTokens[i - 1]);
                if (isTrigger && (schemaIdent.Equals("NEW", StringComparison.OrdinalIgnoreCase) ||
                                  schemaIdent.Equals("OLD", StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                if (localTables.Contains(schemaIdent))
                {
                    continue;
                }

                if (!string.Equals(schemaIdent, expectedDatabase, StringComparison.OrdinalIgnoreCase))
                {
                    return (false, $"Cross-schema SQL reference rejected: '{schemaIdent}.{NormalizeIdentifier(checkTokens[i + 1])}' targets a database other than '{expectedDatabase}'.");
                }
            }
        }

        if (lead.Equals("USE", StringComparison.OrdinalIgnoreCase))
        {
            if (tokens.Count < 2)
                return (false, "Malformed USE statement in restore script.");

            string targetDb = NormalizeIdentifier(tokens[1]);
            if (!string.Equals(targetDb, expectedDatabase, StringComparison.OrdinalIgnoreCase))
            {
                return (false, $"Unsafe SQL rejected: USE '{targetDb}' does not match destination database '{expectedDatabase}'.");
            }
            return (true, null);
        }

        if (lead.Equals("CREATE", StringComparison.OrdinalIgnoreCase))
        {
            if (tokens.Count < 2) return (false, "Malformed CREATE statement.");
            string objType = tokens[1];

            if (objType.Equals("DATABASE", StringComparison.OrdinalIgnoreCase) ||
                objType.Equals("SCHEMA", StringComparison.OrdinalIgnoreCase))
            {
                // Allow only CREATE DATABASE [IF NOT EXISTS] <expectedDatabase> (emitted by mysqldump --databases)
                int nameIdx = 2;
                if (tokens.Count >= 5 &&
                    tokens[2].Equals("IF", StringComparison.OrdinalIgnoreCase) &&
                    tokens[3].Equals("NOT", StringComparison.OrdinalIgnoreCase) &&
                    tokens[4].Equals("EXISTS", StringComparison.OrdinalIgnoreCase))
                {
                    nameIdx = 5;
                }

                if (nameIdx >= tokens.Count)
                    return (false, "Malformed CREATE DATABASE statement.");

                string targetDb = NormalizeIdentifier(tokens[nameIdx]);
                if (!string.Equals(targetDb, expectedDatabase, StringComparison.OrdinalIgnoreCase))
                {
                    return (false, $"Unsafe SQL rejected: CREATE DATABASE '{targetDb}' does not match destination '{expectedDatabase}'.");
                }
                return (true, null);
            }

            if (objType.Equals("USER", StringComparison.OrdinalIgnoreCase) ||
                objType.Equals("ROLE", StringComparison.OrdinalIgnoreCase) ||
                objType.Equals("SERVER", StringComparison.OrdinalIgnoreCase) ||
                objType.Equals("TABLESPACE", StringComparison.OrdinalIgnoreCase))
            {
                return (false, $"Unsafe SQL rejected: CREATE {objType.ToUpperInvariant()} is prohibited.");
            }

            if (objType.Equals("TRIGGER", StringComparison.OrdinalIgnoreCase) ||
                objType.Equals("PROCEDURE", StringComparison.OrdinalIgnoreCase) ||
                objType.Equals("FUNCTION", StringComparison.OrdinalIgnoreCase) ||
                objType.Equals("EVENT", StringComparison.OrdinalIgnoreCase))
            {
                var bodyCheck = ValidateCompoundRoutineBody(rawStmt);
                if (!bodyCheck.IsValid)
                    return bodyCheck;
                return (true, null);
            }

            if (objType.Equals("TABLE", StringComparison.OrdinalIgnoreCase) ||
                objType.Equals("VIEW", StringComparison.OrdinalIgnoreCase) ||
                objType.Equals("DEFINER", StringComparison.OrdinalIgnoreCase) ||
                objType.Equals("OR", StringComparison.OrdinalIgnoreCase) ||
                objType.Equals("ALGORITHM", StringComparison.OrdinalIgnoreCase))
            {
                return (true, null);
            }

            return (false, $"Unsupported CREATE '{objType}' statement in restore script.");
        }

        if (lead.Equals("DROP", StringComparison.OrdinalIgnoreCase))
        {
            if (tokens.Count < 2) return (false, "Malformed DROP statement.");
            string objType = tokens[1];
            if (objType.Equals("DATABASE", StringComparison.OrdinalIgnoreCase) ||
                objType.Equals("SCHEMA", StringComparison.OrdinalIgnoreCase) ||
                objType.Equals("USER", StringComparison.OrdinalIgnoreCase) ||
                objType.Equals("ROLE", StringComparison.OrdinalIgnoreCase))
            {
                return (false, $"Unsafe SQL rejected: DROP {objType.ToUpperInvariant()} is prohibited in restore scripts.");
            }

            if (objType.Equals("TABLE", StringComparison.OrdinalIgnoreCase) ||
                objType.Equals("VIEW", StringComparison.OrdinalIgnoreCase) ||
                objType.Equals("TRIGGER", StringComparison.OrdinalIgnoreCase) ||
                objType.Equals("PROCEDURE", StringComparison.OrdinalIgnoreCase) ||
                objType.Equals("FUNCTION", StringComparison.OrdinalIgnoreCase) ||
                objType.Equals("EVENT", StringComparison.OrdinalIgnoreCase))
            {
                return (true, null);
            }

            return (false, $"Unsupported DROP '{objType}' statement in restore script.");
        }

        if (lead.Equals("ALTER", StringComparison.OrdinalIgnoreCase))
        {
            if (tokens.Count >= 2 &&
                (tokens[1].Equals("DATABASE", StringComparison.OrdinalIgnoreCase) ||
                 tokens[1].Equals("SCHEMA", StringComparison.OrdinalIgnoreCase) ||
                 tokens[1].Equals("USER", StringComparison.OrdinalIgnoreCase)))
            {
                return (false, $"Unsafe SQL rejected: ALTER {tokens[1].ToUpperInvariant()} is prohibited.");
            }

            // mysqldump emits ALTER TABLE ... DISABLE/ENABLE KEYS
            if (tokens.Count >= 2 && tokens[1].Equals("TABLE", StringComparison.OrdinalIgnoreCase))
            {
                return (true, null);
            }

            return (false, "Unsupported ALTER statement in restore script.");
        }

        if (lead.Equals("SET", StringComparison.OrdinalIgnoreCase))
        {
            if (tokens.Count >= 2 &&
                (tokens[1].Equals("GLOBAL", StringComparison.OrdinalIgnoreCase) ||
                 tokens[1].Equals("PERSIST", StringComparison.OrdinalIgnoreCase) ||
                 tokens[1].Equals("PERSIST_ONLY", StringComparison.OrdinalIgnoreCase) ||
                 tokens[1].Equals("PASSWORD", StringComparison.OrdinalIgnoreCase) ||
                 tokens[1].Equals("ROLE", StringComparison.OrdinalIgnoreCase) ||
                 tokens[1].StartsWith("@@GLOBAL.", StringComparison.OrdinalIgnoreCase) ||
                 tokens[1].StartsWith("@@PERSIST.", StringComparison.OrdinalIgnoreCase) ||
                 tokens[1].StartsWith("@@PERSIST_ONLY.", StringComparison.OrdinalIgnoreCase) ||
                 rawStmt.Contains("@@GLOBAL.", StringComparison.OrdinalIgnoreCase) ||
                 rawStmt.Contains("@@PERSIST.", StringComparison.OrdinalIgnoreCase) ||
                 rawStmt.Contains("@@PERSIST_ONLY.", StringComparison.OrdinalIgnoreCase)))
            {
                return (false, $"Unsafe SQL rejected: privileged SET '{tokens[1]}' is prohibited.");
            }

            if (tokens.Count >= 2 &&
                (tokens[1].StartsWith("@@SESSION.", StringComparison.OrdinalIgnoreCase) ||
                 rawStmt.Contains("@@SESSION.", StringComparison.OrdinalIgnoreCase)))
            {
                string varName = tokens[1].StartsWith("@@SESSION.", StringComparison.OrdinalIgnoreCase)
                    ? tokens[1]["@@SESSION.".Length..].Split('=')[0].Trim()
                    : string.Empty;
                if (string.IsNullOrWhiteSpace(varName) || !AllowedSetVariables.Contains(varName))
                {
                    return (false, $"Unsafe SQL rejected: SET @@SESSION.{varName} is not in the restore allowlist.");
                }
            }

            if (rawStmt.Contains("ANSI_QUOTES", StringComparison.OrdinalIgnoreCase))
            {
                return (false, "Unsafe SQL rejected: enabling ANSI_QUOTES sql_mode in restore scripts is prohibited.");
            }

            if (rawStmt.Contains("NO_BACKSLASH_ESCAPES", StringComparison.OrdinalIgnoreCase))
            {
                return (false, "Unsafe SQL rejected: enabling NO_BACKSLASH_ESCAPES sql_mode in restore scripts is prohibited.");
            }

            if (tokens.Count >= 2 && (tokens[1].StartsWith('@') || AllowedSetVariables.Contains(tokens[1]) ||
                rawStmt.Contains("@@", StringComparison.OrdinalIgnoreCase)))
            {
                return (true, null);
            }

            return (false, $"Unsupported SET statement in restore script: '{tokens[1]}'.");
        }

        if (lead.Equals("INSERT", StringComparison.OrdinalIgnoreCase) ||
            lead.Equals("LOCK", StringComparison.OrdinalIgnoreCase) ||
            lead.Equals("UNLOCK", StringComparison.OrdinalIgnoreCase))
        {
            return (true, null);
        }

        return (false, $"Unsupported SQL statement '{lead.ToUpperInvariant()}' in restore script.");
    }

    private static List<string> TokenizeExecutable(string execView)
    {
        var tokens = new List<string>();
        int i = 0;
        while (i < execView.Length)
        {
            char c = execView[i];
            if (char.IsWhiteSpace(c) || c == '(' || c == ')' || c == ',' || c == '=' || c == ';')
            {
                i++;
                continue;
            }

            if (c == '.')
            {
                tokens.Add(".");
                i++;
                continue;
            }

            if (c == '`')
            {
                int start = i++;
                while (i < execView.Length)
                {
                    if (execView[i] == '`')
                    {
                        if (i + 1 < execView.Length && execView[i + 1] == '`')
                        {
                            i += 2;
                            continue;
                        }
                        i++;
                        break;
                    }
                    i++;
                }
                tokens.Add(execView[start..i]);
            }
            else
            {
                int start = i;
                while (i < execView.Length && !char.IsWhiteSpace(execView[i]) &&
                       execView[i] != '.' && execView[i] != '(' && execView[i] != ')' &&
                       execView[i] != ',' && execView[i] != '=' && execView[i] != ';')
                {
                    i++;
                }
                tokens.Add(execView[start..i]);
            }
        }
        return tokens;
    }

    public static string NormalizeIdentifier(string token)
    {
        if (string.IsNullOrEmpty(token)) return string.Empty;
        if (token.Length >= 2 && token[0] == '`' && token[^1] == '`')
        {
            return token[1..^1].Replace("``", "`");
        }
        return token;
    }

    private static HashSet<string> CollectLocalTablesAndAliases(IReadOnlyList<string> tokens)
    {
        var tables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < tokens.Count - 1; i++)
        {
            if (tokens[i].Equals("FROM", StringComparison.OrdinalIgnoreCase) ||
                tokens[i].Equals("JOIN", StringComparison.OrdinalIgnoreCase) ||
                tokens[i].Equals("INTO", StringComparison.OrdinalIgnoreCase) ||
                tokens[i].Equals("UPDATE", StringComparison.OrdinalIgnoreCase) ||
                tokens[i].Equals("TABLE", StringComparison.OrdinalIgnoreCase))
            {
                int idx = i + 1;
                if (idx < tokens.Count && tokens[idx].Equals("IF", StringComparison.OrdinalIgnoreCase))
                {
                    // CREATE TABLE IF NOT EXISTS <tbl> / DROP TABLE IF EXISTS <tbl>
                    while (idx < tokens.Count && (tokens[idx].Equals("IF", StringComparison.OrdinalIgnoreCase) ||
                                                  tokens[idx].Equals("NOT", StringComparison.OrdinalIgnoreCase) ||
                                                  tokens[idx].Equals("EXISTS", StringComparison.OrdinalIgnoreCase)))
                    {
                        idx++;
                    }
                }

                if (idx >= tokens.Count) continue;

                // Only treat as local unqualified table if NOT followed by '.' (which would be schema.table)
                if (idx + 1 < tokens.Count && tokens[idx + 1] == ".")
                {
                    // Skip schema.table, but record the table name after '.'
                    if (idx + 2 < tokens.Count)
                    {
                        tables.Add(NormalizeIdentifier(tokens[idx + 2]));
                    }
                    continue;
                }

                string tbl = NormalizeIdentifier(tokens[idx]);
                if (!string.IsNullOrEmpty(tbl) && tbl != ".")
                {
                    tables.Add(tbl);
                }

                // Check for optional alias: AS alias or bare alias (not a SQL clause keyword)
                int aliasIdx = idx + 1;
                if (aliasIdx < tokens.Count && tokens[aliasIdx].Equals("AS", StringComparison.OrdinalIgnoreCase))
                {
                    aliasIdx++;
                }
                if (aliasIdx < tokens.Count && tokens[aliasIdx] != "." && !IsSqlClauseKeyword(tokens[aliasIdx]))
                {
                    tables.Add(NormalizeIdentifier(tokens[aliasIdx]));
                }
            }
        }
        return tables;
    }

    private static bool IsSqlClauseKeyword(string token) =>
        token.Equals("WHERE", StringComparison.OrdinalIgnoreCase) ||
        token.Equals("ON", StringComparison.OrdinalIgnoreCase) ||
        token.Equals("SET", StringComparison.OrdinalIgnoreCase) ||
        token.Equals("VALUES", StringComparison.OrdinalIgnoreCase) ||
        token.Equals("SELECT", StringComparison.OrdinalIgnoreCase) ||
        token.Equals("GROUP", StringComparison.OrdinalIgnoreCase) ||
        token.Equals("ORDER", StringComparison.OrdinalIgnoreCase) ||
        token.Equals("HAVING", StringComparison.OrdinalIgnoreCase) ||
        token.Equals("LIMIT", StringComparison.OrdinalIgnoreCase) ||
        token.Equals("JOIN", StringComparison.OrdinalIgnoreCase) ||
        token.Equals("LEFT", StringComparison.OrdinalIgnoreCase) ||
        token.Equals("RIGHT", StringComparison.OrdinalIgnoreCase) ||
        token.Equals("INNER", StringComparison.OrdinalIgnoreCase) ||
        token.Equals("OUTER", StringComparison.OrdinalIgnoreCase) ||
        token.Equals("CROSS", StringComparison.OrdinalIgnoreCase) ||
        token.Equals("UNION", StringComparison.OrdinalIgnoreCase) ||
        token.Equals("FOR", StringComparison.OrdinalIgnoreCase) ||
        token.Equals("BEGIN", StringComparison.OrdinalIgnoreCase) ||
        token.Equals("END", StringComparison.OrdinalIgnoreCase);

    private static bool IsAtLineStartOrWhitespace(string sqlScript, int index)
    {
        int j = index - 1;
        while (j >= 0 && (sqlScript[j] == ' ' || sqlScript[j] == '\t'))
        {
            j--;
        }
        return j < 0 || sqlScript[j] == '\n' || sqlScript[j] == '\r';
    }

    private static bool TryParseDelimiterDirective(
        string sqlScript,
        int index,
        out string? newDelimiter,
        out int lineEndIndex,
        out string? error)
    {
        newDelimiter = null;
        lineEndIndex = index;
        error = null;

        const string keyword = "DELIMITER";
        if (index + keyword.Length >= sqlScript.Length)
            return false;

        if (string.Compare(sqlScript, index, keyword, 0, keyword.Length, StringComparison.OrdinalIgnoreCase) != 0)
            return false;

        char afterKeyword = sqlScript[index + keyword.Length];
        if (afterKeyword != ' ' && afterKeyword != '\t')
            return false;

        int pos = index + keyword.Length;
        while (pos < sqlScript.Length && (sqlScript[pos] == ' ' || sqlScript[pos] == '\t'))
        {
            pos++;
        }

        int delimStart = pos;
        while (pos < sqlScript.Length && !char.IsWhiteSpace(sqlScript[pos]))
        {
            pos++;
        }

        if (pos == delimStart)
        {
            error = "Malformed DELIMITER directive in restore script: missing delimiter token.";
            return true;
        }

        newDelimiter = sqlScript[delimStart..pos];

        while (pos < sqlScript.Length && sqlScript[pos] != '\n')
        {
            if (sqlScript[pos] != ' ' && sqlScript[pos] != '\t' && sqlScript[pos] != '\r')
            {
                error = $"Malformed DELIMITER directive in restore script: unexpected trailing token near '{newDelimiter}'.";
                return true;
            }
            pos++;
        }

        lineEndIndex = pos < sqlScript.Length ? pos : sqlScript.Length - 1;
        return true;
    }

    private static bool IsInsideCompoundBlock(string execView)
    {
        if (string.IsNullOrWhiteSpace(execView))
            return false;

        var tokens = TokenizeExecutable(execView);
        if (tokens.Count < 3 || !tokens[0].Equals("CREATE", StringComparison.OrdinalIgnoreCase))
            return false;

        bool isCompoundObject = false;
        int beginIndex = -1;
        for (int i = 1; i < tokens.Count; i++)
        {
            if (tokens[i].Equals("PROCEDURE", StringComparison.OrdinalIgnoreCase) ||
                tokens[i].Equals("FUNCTION", StringComparison.OrdinalIgnoreCase) ||
                tokens[i].Equals("TRIGGER", StringComparison.OrdinalIgnoreCase) ||
                tokens[i].Equals("EVENT", StringComparison.OrdinalIgnoreCase))
            {
                isCompoundObject = true;
            }

            if (tokens[i].Equals("BEGIN", StringComparison.OrdinalIgnoreCase))
            {
                beginIndex = i;
                break;
            }
        }

        if (!isCompoundObject || beginIndex < 0)
            return false;

        int depth = 0;
        for (int i = beginIndex; i < tokens.Count; i++)
        {
            string tok = tokens[i];
            string? next = i + 1 < tokens.Count ? tokens[i + 1] : null;
            string? prev = i > 0 ? tokens[i - 1] : null;

            if (tok.Equals("BEGIN", StringComparison.OrdinalIgnoreCase))
            {
                if (next != null &&
                    (next.Equals("WORK", StringComparison.OrdinalIgnoreCase) ||
                     next.Equals("TRANSACTION", StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }
                if (prev != null && prev.Equals("XA", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                depth++;
            }
            else if (tok.Equals("CASE", StringComparison.OrdinalIgnoreCase))
            {
                if (prev == null || !prev.Equals("END", StringComparison.OrdinalIgnoreCase))
                {
                    depth++;
                }
            }
            else if (tok.Equals("END", StringComparison.OrdinalIgnoreCase))
            {
                if (next != null &&
                    (next.Equals("IF", StringComparison.OrdinalIgnoreCase) ||
                     next.Equals("LOOP", StringComparison.OrdinalIgnoreCase) ||
                     next.Equals("WHILE", StringComparison.OrdinalIgnoreCase) ||
                     next.Equals("REPEAT", StringComparison.OrdinalIgnoreCase)))
                {
                    i++;
                    continue;
                }

                if (next != null && next.Equals("CASE", StringComparison.OrdinalIgnoreCase))
                {
                    if (depth > 0) depth--;
                    i++;
                    continue;
                }

                if (depth > 0) depth--;
            }
        }

        return depth > 0;
    }

    /// <summary>
    /// Strips DEFINER clauses (including mysqldump /*!50017 DEFINER=...*/ and /*!50013 DEFINER=... SQL SECURITY DEFINER */)
    /// and normalizes SQL SECURITY DEFINER to SQL SECURITY INVOKER outside string literals and regular comments,
    /// ensuring restored views, triggers, procedures, functions, and events do not require SUPER / SET_USER_ID privileges.
    /// </summary>
    public static string SanitizeDefinerAndSqlSecurity(string stmt)
    {
        if (string.IsNullOrEmpty(stmt) ||
            (!stmt.Contains("DEFINER", StringComparison.OrdinalIgnoreCase) &&
             !stmt.Contains("SQL SECURITY", StringComparison.OrdinalIgnoreCase)))
        {
            return stmt;
        }

        var sb = new StringBuilder(stmt.Length);
        var state = LexState.Normal;
        var returnState = LexState.Normal;

        for (int i = 0; i < stmt.Length; i++)
        {
            char c = stmt[i];
            char next = i + 1 < stmt.Length ? stmt[i + 1] : '\0';
            char next2 = i + 2 < stmt.Length ? stmt[i + 2] : '\0';

            switch (state)
            {
                case LexState.Normal:
                case LexState.ConditionalComment:
                    if (state == LexState.ConditionalComment && c == '*' && next == '/')
                    {
                        sb.Append("*/");
                        i++;
                        state = LexState.Normal;
                        continue;
                    }

                    if (state == LexState.Normal && c == '/' && next == '*')
                    {
                        if (next2 == '!')
                        {
                            // Check if this entire conditional comment is ONLY a DEFINER wrapper: /*!50017 DEFINER=... */
                            if (TrySkipDefinerOnlyConditionalComment(stmt, i, out int endIdx))
                            {
                                sb.Append(' ');
                                i = endIdx;
                                continue;
                            }

                            state = LexState.ConditionalComment;
                            sb.Append("/*!");
                            i += 2;
                            continue;
                        }
                        state = LexState.BlockComment;
                        sb.Append("/*");
                        i++;
                        continue;
                    }

                    if (state == LexState.Normal && c == '-' && next == '-' && (i + 2 >= stmt.Length || char.IsWhiteSpace(next2)))
                    {
                        state = LexState.LineComment;
                        sb.Append(c);
                        continue;
                    }

                    if (state == LexState.Normal && c == '#')
                    {
                        state = LexState.LineComment;
                        sb.Append(c);
                        continue;
                    }

                    if (c == '\'')
                    {
                        returnState = state;
                        state = LexState.SingleQuote;
                        sb.Append(c);
                        continue;
                    }

                    if (c == '"')
                    {
                        returnState = state;
                        state = LexState.DoubleQuote;
                        sb.Append(c);
                        continue;
                    }

                    if (c == '`')
                    {
                        returnState = state;
                        state = LexState.Backtick;
                        sb.Append(c);
                        continue;
                    }

                    // Match standalone DEFINER = ...
                    if ((c == 'D' || c == 'd') &&
                        IsWordBoundaryBefore(stmt, i) &&
                        TrySkipDefinerClause(stmt, i, out int definerEnd))
                    {
                        sb.Append(' ');
                        i = definerEnd;
                        continue;
                    }

                    // Match SQL SECURITY DEFINER -> SQL SECURITY INVOKER
                    if ((c == 'S' || c == 's') &&
                        IsWordBoundaryBefore(stmt, i) &&
                        TryMatchSqlSecurityDefiner(stmt, i, out int secEnd))
                    {
                        sb.Append("SQL SECURITY INVOKER");
                        i = secEnd;
                        continue;
                    }

                    sb.Append(c);
                    break;

                case LexState.SingleQuote:
                    sb.Append(c);
                    if (c == '\\' && i + 1 < stmt.Length)
                    {
                        sb.Append(stmt[++i]);
                    }
                    else if (c == '\'' && next == '\'')
                    {
                        sb.Append(stmt[++i]);
                    }
                    else if (c == '\'')
                    {
                        state = returnState;
                    }
                    break;

                case LexState.DoubleQuote:
                    sb.Append(c);
                    if (c == '\\' && i + 1 < stmt.Length)
                    {
                        sb.Append(stmt[++i]);
                    }
                    else if (c == '"' && next == '"')
                    {
                        sb.Append(stmt[++i]);
                    }
                    else if (c == '"')
                    {
                        state = returnState;
                    }
                    break;

                case LexState.Backtick:
                    sb.Append(c);
                    if (c == '`' && next == '`')
                    {
                        sb.Append(stmt[++i]);
                    }
                    else if (c == '`')
                    {
                        state = returnState;
                    }
                    break;

                case LexState.LineComment:
                    sb.Append(c);
                    if (c == '\n') state = LexState.Normal;
                    break;

                case LexState.BlockComment:
                    sb.Append(c);
                    if (c == '*' && next == '/')
                    {
                        sb.Append('/');
                        i++;
                        state = LexState.Normal;
                    }
                    break;
            }
        }

        return sb.ToString().Trim();
    }

    private static bool IsWordBoundaryBefore(string s, int index)
    {
        if (index == 0) return true;
        char prev = s[index - 1];
        return !char.IsLetterOrDigit(prev) && prev != '_';
    }

    private static bool TrySkipDefinerOnlyConditionalComment(string s, int start, out int endIdx)
    {
        endIdx = start;
        int pos = start + 3; // after /*!
        while (pos < s.Length && char.IsDigit(s[pos])) pos++;
        while (pos < s.Length && char.IsWhiteSpace(s[pos])) pos++;

        if (!TrySkipDefinerClause(s, pos, out int defEnd))
            return false;

        pos = defEnd + 1;
        while (pos < s.Length && char.IsWhiteSpace(s[pos])) pos++;
        if (pos + 1 < s.Length && s[pos] == '*' && s[pos + 1] == '/')
        {
            endIdx = pos + 1;
            return true;
        }
        return false;
    }

    private static bool TrySkipDefinerClause(string s, int start, out int endIdx)
    {
        endIdx = start;
        const string definer = "DEFINER";
        if (start + definer.Length >= s.Length) return false;
        if (string.Compare(s, start, definer, 0, definer.Length, StringComparison.OrdinalIgnoreCase) != 0)
            return false;

        int pos = start + definer.Length;
        if (pos < s.Length && (char.IsLetterOrDigit(s[pos]) || s[pos] == '_')) return false;

        while (pos < s.Length && char.IsWhiteSpace(s[pos])) pos++;
        if (pos >= s.Length || s[pos] != '=') return false;
        pos++;
        while (pos < s.Length && char.IsWhiteSpace(s[pos])) pos++;

        // Account can be CURRENT_USER[()] or user@host (each part quoted with `, ', ", or unquoted)
        pos = SkipAccountToken(s, pos);
        if (pos < 0) return false;

        while (pos < s.Length && char.IsWhiteSpace(s[pos])) pos++;
        if (pos < s.Length && s[pos] == '@')
        {
            pos++;
            while (pos < s.Length && char.IsWhiteSpace(s[pos])) pos++;
            pos = SkipAccountToken(s, pos);
            if (pos < 0) return false;
        }
        else
        {
            // Maybe CURRENT_USER()
            if (pos + 1 < s.Length && s[pos] == '(' && s[pos + 1] == ')')
            {
                pos += 2;
            }
        }

        endIdx = pos - 1;
        return true;
    }

    private static int SkipAccountToken(string s, int pos)
    {
        if (pos >= s.Length) return -1;
        char q = s[pos];
        if (q == '`' || q == '\'' || q == '"')
        {
            pos++;
            while (pos < s.Length)
            {
                if (s[pos] == '\\' && q != '`' && pos + 1 < s.Length)
                {
                    pos += 2;
                    continue;
                }
                if (s[pos] == q)
                {
                    if (pos + 1 < s.Length && s[pos + 1] == q)
                    {
                        pos += 2;
                        continue;
                    }
                    return pos + 1;
                }
                pos++;
            }
            return -1;
        }

        int start = pos;
        while (pos < s.Length && (char.IsLetterOrDigit(s[pos]) || s[pos] == '_' || s[pos] == '-' || s[pos] == '%' || s[pos] == '.'))
        {
            pos++;
        }
        return pos > start ? pos : -1;
    }

    private static bool TryMatchSqlSecurityDefiner(string s, int start, out int endIdx)
    {
        endIdx = start;
        const string prefix = "SQL";
        if (start + 20 > s.Length) return false;
        if (string.Compare(s, start, prefix, 0, prefix.Length, StringComparison.OrdinalIgnoreCase) != 0)
            return false;

        int pos = start + prefix.Length;
        if (pos >= s.Length || !char.IsWhiteSpace(s[pos])) return false;
        while (pos < s.Length && char.IsWhiteSpace(s[pos])) pos++;

        const string sec = "SECURITY";
        if (pos + sec.Length >= s.Length || string.Compare(s, pos, sec, 0, sec.Length, StringComparison.OrdinalIgnoreCase) != 0)
            return false;
        pos += sec.Length;
        if (pos >= s.Length || !char.IsWhiteSpace(s[pos])) return false;
        while (pos < s.Length && char.IsWhiteSpace(s[pos])) pos++;

        const string def = "DEFINER";
        if (pos + def.Length > s.Length || string.Compare(s, pos, def, 0, def.Length, StringComparison.OrdinalIgnoreCase) != 0)
            return false;
        pos += def.Length;
        if (pos < s.Length && (char.IsLetterOrDigit(s[pos]) || s[pos] == '_')) return false;

        endIdx = pos - 1;
        return true;
    }

    private static (bool IsValid, string? ErrorMessage) ValidateCompoundRoutineBody(string rawStmt)
    {
        if (string.IsNullOrWhiteSpace(rawStmt))
            return (true, null);

        // Scan the routine body (especially inside BEGIN ... END) for prohibited SQL operations
        var bodyUpper = rawStmt.ToUpperInvariant();
        string[] forbiddenPatterns =
        [
            "INTO OUTFILE",
            "INTO DUMPFILE",
            "LOAD DATA",
            "LOAD XML",
            "LOAD_FILE(",
            "@@GLOBAL.",
            "@@PERSIST.",
            "@@PERSIST_ONLY.",
            "@@SESSION.",
            "SET GLOBAL",
            "SET PERSIST",
            "CREATE USER",
            "ALTER USER",
            "DROP USER",
            "DROP DATABASE",
            "DROP SCHEMA",
            "INSTALL PLUGIN",
            "UNINSTALL PLUGIN"
        ];

        foreach (var pattern in forbiddenPatterns)
        {
            if (bodyUpper.Contains(pattern, StringComparison.Ordinal))
            {
                return (false, $"Unsafe SQL rejected inside routine/trigger/event body: '{pattern}' is prohibited.");
            }
        }

        // Recursively inspect inner semicolon-delimited statements inside BEGIN ... END
        int beginIdx = bodyUpper.IndexOf("BEGIN", StringComparison.Ordinal);
        if (beginIdx >= 0)
        {
            string inner = rawStmt[(beginIdx + 5)..];
            int endIdx = inner.LastIndexOf("END", StringComparison.OrdinalIgnoreCase);
            if (endIdx > 0) inner = inner[..endIdx];

            string[] forbiddenLeading = ["GRANT", "REVOKE", "PREPARE", "EXECUTE", "DEALLOCATE", "LOAD", "SHUTDOWN", "FLUSH", "RESET", "PURGE", "CHANGE"];
            var innerParts = inner.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (var part in innerParts)
            {
                var firstWord = part.Split([' ', '\t', '\r', '\n', '('], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                if (!string.IsNullOrWhiteSpace(firstWord) &&
                    forbiddenLeading.Contains(firstWord, StringComparer.OrdinalIgnoreCase))
                {
                    return (false, $"Unsafe SQL rejected inside BEGIN...END block: '{firstWord.ToUpperInvariant()}' is prohibited.");
                }
            }
        }

        return (true, null);
    }
}
