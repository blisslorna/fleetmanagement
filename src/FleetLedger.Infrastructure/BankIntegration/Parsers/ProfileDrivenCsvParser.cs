using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Enums;

namespace FleetLedger.Infrastructure.BankIntegration.Parsers;

public partial class ProfileDrivenCsvParser : IBankStatementParser
{
    private static readonly char[] HeaderDelimiters = [' ', '_', '/', '-'];

    [GeneratedRegex(@"[^\d\.\-\+]")]
    private static partial Regex NonNumericAmountRegex();

    [GeneratedRegex(@"\d+")]
    private static partial Regex DigitsRegex();

    public async Task<ParsedStatementResultDto> ParseAsync(
        Stream stream,
        string fileName,
        BankFormatProfile? profile = null,
        CancellationToken cancellationToken = default)
    {
        profile ??= PredefinedBankProfiles.Generic;

        var validRows = new List<RawParsedRowDto>();
        var partialRows = new List<RawParsedRowDto>();
        var parseErrors = new List<string>();

        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        var lines = new List<string>();
        while (!reader.EndOfStream)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var line = await reader.ReadLineAsync(cancellationToken);
            if (line != null)
            {
                lines.Add(line);
            }
        }

        if (lines.Count == 0)
        {
            parseErrors.Add("File is empty.");
            return new ParsedStatementResultDto(profile.BankName, fileName, validRows, partialRows, parseErrors);
        }

        // 1. Locate header line
        int headerIndex = -1;
        ColumnMapping? mapping = null;

        for (int i = profile.SkipLeadingLines; i < Math.Min(lines.Count, 25); i++)
        {
            var tokens = ParseCsvLine(lines[i], profile.Delimiter);
            if (tokens.Count == 0) continue;

            mapping = TryDetectColumns(tokens, profile);
            if (mapping != null && mapping.HasMinimumColumns)
            {
                headerIndex = i;
                break;
            }
        }

        if (headerIndex == -1 || mapping == null)
        {
            // Fallback: try using index-based layout for first line
            var firstTokens = ParseCsvLine(lines[0], profile.Delimiter);
            mapping = CreateFallbackMapping(firstTokens);
            headerIndex = 0;
            if (!mapping.HasMinimumColumns)
            {
                parseErrors.Add($"Could not detect required statement headers in '{fileName}' for profile '{profile.DisplayName}'.");
                return new ParsedStatementResultDto(profile.BankName, fileName, validRows, partialRows, parseErrors);
            }
        }

        // 2. Parse data lines
        int startRow = headerIndex + 1;
        for (int rowIdx = startRow; rowIdx < lines.Count; rowIdx++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rawLine = lines[rowIdx];
            if (string.IsNullOrWhiteSpace(rawLine)) continue;

            var tokens = ParseCsvLine(rawLine, profile.Delimiter);
            if (tokens.Count == 0) continue;

            // Skip summary/footer lines (e.g. "Total Deposits", "Closing Balance", etc.)
            if (IsSummaryLine(tokens)) continue;

            try
            {
                var rowResult = ParseRow(tokens, mapping, profile, rowIdx + 1);
                if (rowResult.Confidence == ParseConfidence.Valid)
                {
                    validRows.Add(rowResult);
                }
                else if (rowResult.Confidence == ParseConfidence.PartiallyParsed)
                {
                    partialRows.Add(rowResult);
                }
                else
                {
                    parseErrors.Add($"Row {rowIdx + 1}: {rowResult.ParseWarning ?? "Failed validation"}");
                }
            }
            catch (Exception ex)
            {
                parseErrors.Add($"Row {rowIdx + 1}: Parsing exception - {ex.Message}");
            }
        }

        return new ParsedStatementResultDto(profile.BankName, fileName, validRows, partialRows, parseErrors);
    }

    private static RawParsedRowDto ParseRow(
        List<string> tokens,
        ColumnMapping mapping,
        BankFormatProfile profile,
        int rowNumber)
    {
        // 1. Date & Time
        DateTime date = DateTime.MinValue;
        TimeSpan time = TimeSpan.Zero;
        string? dateWarning = null;

        if (mapping.DateIndex >= 0 && mapping.DateIndex < tokens.Count)
        {
            var rawDate = tokens[mapping.DateIndex].Trim();
            if (!TryParseDateTime(rawDate, profile.DateFormats, out date, out var parsedTime))
            {
                dateWarning = $"Unrecognized date format: '{rawDate}'";
            }
            else if (parsedTime != TimeSpan.Zero)
            {
                time = parsedTime;
            }
        }

        if (date == DateTime.MinValue)
        {
            date = DateTime.Today;
        }

        if (mapping.TimeIndex >= 0 && mapping.TimeIndex < tokens.Count)
        {
            var rawTime = tokens[mapping.TimeIndex].Trim();
            if (TimeSpan.TryParse(rawTime, out var t))
            {
                time = t;
            }
            else if (DateTime.TryParse(rawTime, out var dt))
            {
                time = dt.TimeOfDay;
            }
        }

        // 2. Reference
        string reference = string.Empty;
        if (mapping.ReferenceIndex >= 0 && mapping.ReferenceIndex < tokens.Count)
        {
            reference = tokens[mapping.ReferenceIndex].Trim();
        }

        // 3. Narration
        string? narration = null;
        if (mapping.NarrationIndex >= 0 && mapping.NarrationIndex < tokens.Count)
        {
            narration = tokens[mapping.NarrationIndex].Trim();
        }

        // 4. Depositor
        string depositor = string.Empty;
        if (mapping.DepositorIndex >= 0 && mapping.DepositorIndex < tokens.Count)
        {
            depositor = tokens[mapping.DepositorIndex].Trim();
        }

        if (string.IsNullOrWhiteSpace(depositor) && !string.IsNullOrWhiteSpace(narration))
        {
            depositor = ExtractDepositorFromNarration(narration);
        }

        // 5. Account Number
        string? accountNumber = null;
        if (mapping.AccountIndex >= 0 && mapping.AccountIndex < tokens.Count)
        {
            accountNumber = tokens[mapping.AccountIndex].Trim();
        }

        // 6. Amounts & Direction (Credit vs Debit)
        decimal amount = 0m;
        var direction = TransactionDirection.Credit;
        var txType = BankTransactionType.Deposit;

        if (mapping.CreditIndex >= 0 && mapping.DebitIndex >= 0)
        {
            decimal creditVal = 0m;
            decimal debitVal = 0m;

            if (mapping.CreditIndex < tokens.Count)
            {
                _ = TryParseAmount(tokens[mapping.CreditIndex], out creditVal);
            }
            if (mapping.DebitIndex < tokens.Count)
            {
                _ = TryParseAmount(tokens[mapping.DebitIndex], out debitVal);
            }

            if (creditVal > 0m)
            {
                amount = creditVal;
                direction = TransactionDirection.Credit;
                txType = BankTransactionType.Deposit;
            }
            else if (debitVal > 0m)
            {
                amount = debitVal;
                direction = TransactionDirection.Debit;
                txType = IsBankChargeNarration(narration) ? BankTransactionType.BankCharge : BankTransactionType.Withdrawal;
            }
        }
        else if (mapping.AmountIndex >= 0 && mapping.AmountIndex < tokens.Count)
        {
            var rawAmount = tokens[mapping.AmountIndex].Trim();
            bool isDebit = rawAmount.StartsWith('-') ||
                           rawAmount.EndsWith("DR", StringComparison.OrdinalIgnoreCase) ||
                           rawAmount.EndsWith("D", StringComparison.OrdinalIgnoreCase);

            if (TryParseAmount(rawAmount, out var parsedAmt))
            {
                amount = Math.Abs(parsedAmt);
                direction = isDebit ? TransactionDirection.Debit : TransactionDirection.Credit;
                txType = isDebit
                    ? (IsBankChargeNarration(narration) ? BankTransactionType.BankCharge : BankTransactionType.Withdrawal)
                    : BankTransactionType.Deposit;
            }
        }

        // Validate confidence
        var confidence = ParseConfidence.Valid;
        string? warning = dateWarning;

        if (amount <= 0m)
        {
            confidence = ParseConfidence.Invalid;
            warning = "Amount must be greater than 0.";
        }
        else if (string.IsNullOrWhiteSpace(reference) && string.IsNullOrWhiteSpace(depositor))
        {
            confidence = ParseConfidence.PartiallyParsed;
            warning = "Missing both external reference and depositor name.";
        }
        else if (string.IsNullOrWhiteSpace(reference))
        {
            // Synthesize deterministic reference from date and row
            reference = $"REF-R{rowNumber}-{date:yyyyMMdd}";
            confidence = ParseConfidence.PartiallyParsed;
            warning = "Missing statement reference; synthesized fallback reference.";
        }
        else if (string.IsNullOrWhiteSpace(depositor))
        {
            depositor = "UNKNOWN DEPOSITOR";
            confidence = ParseConfidence.PartiallyParsed;
            warning = "Could not extract depositor name from column or narration.";
        }

        return new RawParsedRowDto(
            ExternalReference: reference,
            Date: date,
            Time: time,
            Amount: amount,
            Direction: direction,
            TransactionType: txType,
            DepositorName: depositor,
            RawNarration: narration,
            AccountNumber: accountNumber,
            Confidence: confidence,
            ParseWarning: warning,
            RowNumber: rowNumber
        );
    }

    private static bool TryParseDateTime(string input, string[] formats, out DateTime date, out TimeSpan time)
    {
        date = DateTime.MinValue;
        time = TimeSpan.Zero;
        if (string.IsNullOrWhiteSpace(input)) return false;

        // Clean common noise
        input = input.Replace("\"", "").Trim();

        if (DateTime.TryParseExact(input, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
        {
            date = dt.Date;
            time = dt.TimeOfDay;
            return true;
        }

        if (DateTime.TryParse(input, CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
        {
            date = dt.Date;
            time = dt.TimeOfDay;
            return true;
        }

        return false;
    }

    private static bool TryParseAmount(string input, out decimal amount)
    {
        amount = 0m;
        if (string.IsNullOrWhiteSpace(input)) return false;

        // Remove quotes, currency symbols (KES, KSH, Ksh), and commas
        var cleaned = NonNumericAmountRegex().Replace(input, "");
        return decimal.TryParse(cleaned, NumberStyles.Any, CultureInfo.InvariantCulture, out amount);
    }

    public static string ExtractDepositorFromNarration(string narration)
    {
        if (string.IsNullOrWhiteSpace(narration)) return string.Empty;

        // Patterns common in Kenya banking narrations:
        // "MOBILE MONEY TRANSFER FROM 254712345678 JOHN KAMAU"
        // "MPESA DEPOSIT - JOHN KAMAU - KDA 123A"
        // "TRANSFER FROM 01234567890 PETER MWANGI"
        // "CASH DEPOSIT BY JAMES OCHIENG"
        // "IFT/JOHN KAMAU/TARGET"

        var patterns = new[]
        {
            @"TRANSFER\s+FROM\s+(?:\d+\s+)?([A-Za-z\s]{3,40})",
            @"DEPOSIT\s+(?:BY|FROM)\s+([A-Za-z\s]{3,40})",
            @"MPESA(?:\s+DEPOSIT)?\s*[-/:]\s*([A-Za-z\s]{3,40})",
            @"FROM\s+\d{9,12}\s+([A-Za-z\s]{3,40})",
            @"IFT/([A-Za-z\s]{3,40})/",
            @"([A-Za-z\s]{3,40})\s+REMITTANCE",
            @"CUSTOMER:\s*([A-Za-z\s]{3,40})"
        };

        foreach (var p in patterns)
        {
            var match = Regex.Match(narration, p, RegexOptions.IgnoreCase);
            if (match.Success && match.Groups[1].Success)
            {
                var val = match.Groups[1].Value.Trim();
                if (val.Length >= 3 && !IsBankChargeWord(val))
                {
                    return val;
                }
            }
        }

        // If no regex match, clean the narration and take the first informative chunk
        var cleaned = DigitsRegex().Replace(narration, "").Trim();
        if (cleaned.Length >= 3 && cleaned.Length <= 40)
        {
            return cleaned;
        }

        return narration.Length > 40 ? narration[..40] : narration;
    }

    private static bool IsBankChargeNarration(string? narration)
    {
        if (string.IsNullOrWhiteSpace(narration)) return false;
        var upper = narration.ToUpperInvariant();
        return upper.Contains("CHG") ||
               upper.Contains("CHARGE") ||
               upper.Contains("FEE") ||
               upper.Contains("COMMISSION") ||
               upper.Contains("DUTY") ||
               upper.Contains("MAINTENANCE") ||
               upper.Contains("EXCISE");
    }

    private static bool IsBankChargeWord(string word)
    {
        var upper = word.ToUpperInvariant();
        return upper.Contains("FEE") || upper.Contains("CHG") || upper.Contains("TAX") || upper.Contains("CHARGE");
    }

    private static bool IsSummaryLine(List<string> tokens)
    {
        if (tokens.Count == 0) return true;
        var first = tokens[0].Trim().ToUpperInvariant();
        return first.StartsWith("TOTAL") ||
               first.StartsWith("CLOSING BALANCE") ||
               first.StartsWith("OPENING BALANCE") ||
               first.StartsWith("SUB TOTAL") ||
               first.StartsWith("STATEMENT SUMMARY");
    }

    private static bool MatchesKeyword(string columnHeader, string[] keywords)
    {
        var words = columnHeader.Split(HeaderDelimiters, StringSplitOptions.RemoveEmptyEntries);
        foreach (var kw in keywords)
        {
            if (kw.Length <= 2)
            {
                // Exact word match for short keywords like "cr", "dr", "in"
                if (words.Any(w => string.Equals(w, kw, StringComparison.OrdinalIgnoreCase)))
                {
                    return true;
                }
            }
            else
            {
                if (columnHeader.Contains(kw, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }
        return false;
    }

    private static ColumnMapping? TryDetectColumns(List<string> headerTokens, BankFormatProfile profile)
    {
        int dateIdx = -1;
        int timeIdx = -1;
        int refIdx = -1;
        int amountIdx = -1;
        int creditIdx = -1;
        int debitIdx = -1;
        int depositorIdx = -1;
        int narrationIdx = -1;
        int accountIdx = -1;

        for (int i = 0; i < headerTokens.Count; i++)
        {
            var col = headerTokens[i].Trim().ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(col)) continue;

            if (dateIdx == -1 && MatchesKeyword(col, profile.DateKeywords))
            {
                dateIdx = i;
            }
            else if (timeIdx == -1 && MatchesKeyword(col, profile.TimeKeywords))
            {
                timeIdx = i;
            }
            else if (refIdx == -1 && MatchesKeyword(col, profile.ReferenceKeywords))
            {
                refIdx = i;
            }
            else if (creditIdx == -1 && MatchesKeyword(col, profile.CreditKeywords))
            {
                creditIdx = i;
            }
            else if (debitIdx == -1 && MatchesKeyword(col, profile.DebitKeywords))
            {
                debitIdx = i;
            }
            else if (amountIdx == -1 && MatchesKeyword(col, profile.AmountKeywords))
            {
                amountIdx = i;
            }
            else if (depositorIdx == -1 && MatchesKeyword(col, profile.DepositorKeywords))
            {
                depositorIdx = i;
            }
            else if (narrationIdx == -1 && MatchesKeyword(col, profile.NarrationKeywords))
            {
                narrationIdx = i;
            }
            else if (accountIdx == -1 && MatchesKeyword(col, profile.AccountKeywords))
            {
                accountIdx = i;
            }
        }

        var mapping = new ColumnMapping(
            DateIndex: dateIdx,
            TimeIndex: timeIdx,
            ReferenceIndex: refIdx,
            AmountIndex: amountIdx,
            CreditIndex: creditIdx,
            DebitIndex: debitIdx,
            DepositorIndex: depositorIdx,
            NarrationIndex: narrationIdx,
            AccountIndex: accountIdx
        );

        return mapping.HasMinimumColumns ? mapping : null;
    }

    private static ColumnMapping CreateFallbackMapping(List<string> tokens)
    {
        // Guess standard 5-column CSV layout: [Date, Reference, Narration/Depositor, Debit, Credit]
        if (tokens.Count >= 5)
        {
            return new ColumnMapping(
                DateIndex: 0,
                TimeIndex: -1,
                ReferenceIndex: 1,
                AmountIndex: -1,
                CreditIndex: 4,
                DebitIndex: 3,
                DepositorIndex: -1,
                NarrationIndex: 2,
                AccountIndex: -1
            );
        }

        // Guess 4-column layout: [Date, Reference, Depositor, Amount]
        return new ColumnMapping(
            DateIndex: 0,
            TimeIndex: -1,
            ReferenceIndex: 1,
            AmountIndex: 3,
            CreditIndex: -1,
            DebitIndex: -1,
            DepositorIndex: 2,
            NarrationIndex: 2,
            AccountIndex: -1
        );
    }

    public static List<string> ParseCsvLine(string line, char delimiter)
    {
        var result = new List<string>();
        if (string.IsNullOrEmpty(line)) return result;

        var sb = new StringBuilder();
        bool inQuotes = false;

        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];

            if (c == '\"')
            {
                if (inQuotes && i + 1 < line.Length && line[i + 1] == '\"')
                {
                    sb.Append('\"');
                    i++; // skip escaped quote
                }
                else
                {
                    inQuotes = !inQuotes;
                }
            }
            else if (c == delimiter && !inQuotes)
            {
                result.Add(sb.ToString().Trim());
                sb.Clear();
            }
            else
            {
                sb.Append(c);
            }
        }

        result.Add(sb.ToString().Trim());
        return result;
    }

    private record ColumnMapping(
        int DateIndex,
        int TimeIndex,
        int ReferenceIndex,
        int AmountIndex,
        int CreditIndex,
        int DebitIndex,
        int DepositorIndex,
        int NarrationIndex,
        int AccountIndex)
    {
        public bool HasMinimumColumns =>
            DateIndex >= 0 && (CreditIndex >= 0 || AmountIndex >= 0);
    }
}
