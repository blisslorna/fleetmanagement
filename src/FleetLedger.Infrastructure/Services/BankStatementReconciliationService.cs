using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using FleetLedger.Application.Common;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Common;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Data;

namespace FleetLedger.Infrastructure.Services;

public partial class BankStatementReconciliationService(
    FleetLedgerDbContext dbContext,
    IPaymentAllocationService allocationService,
    IExpenseService expenseService,
    IAuditService auditService,
    IJournalService? journalService = null,
    ISubledgerAccountingService? subledgerService = null,
    IVehiclePrepaymentService? prepaymentService = null) : IBankStatementReconciliationService
{
    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();

    [GeneratedRegex(@"^(MPESA|M-PESA|PAYBILL|TILL|EFT|RTGS|PESALINK|AGENT|DEPOSIT|FUNDS\s+RECEIVED\s+FROM|RECEIVED\s+FROM|TRANSFER\s+FROM|FROM)\s*[-:/]?\s*", RegexOptions.IgnoreCase)]
    private static partial Regex CounterpartyPrefixRegex();

    [GeneratedRegex(@"\D")]
    private static partial Regex NonDigitsRegex();

    [GeneratedRegex(@"[\s\-]+")]
    private static partial Regex RefStripRegex();

    [GeneratedRegex(@"\bK[A-Z]{2,3}\s?\d{3}[A-Z]\b", RegexOptions.IgnoreCase)]
    private static partial Regex KenyanPlateRegex();

    [GeneratedRegex(@"[^\p{L}\p{N}\s]")]
    private static partial Regex PunctuationRegex();

    private static string NormalizeDepositorText(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var stripped = PunctuationRegex().Replace(raw.Trim().ToLowerInvariant(), " ");
        return WhitespaceRegex().Replace(stripped, " ").Trim();
    }

    private static bool IsTrailingFooterOrDisclaimerRow(IEnumerable<string> cells)
    {
        var joined = WhitespaceRegex().Replace(string.Join(" ", cells.Where(c => !string.IsNullOrWhiteSpace(c))).Trim(), " ").ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(joined)) return false;
        return joined.StartsWith("total ")
            || joined == "total"
            || joined == "totals"
            || joined.StartsWith("totals ")
            || joined.StartsWith("grand total")
            || joined.StartsWith("closing balance")
            || joined.StartsWith("end of statement")
            || joined.Contains("computer generated")
            || joined.Contains("disclaimer")
            || joined.Contains("errors and omissions")
            || joined.StartsWith("page ");
    }

    private static List<string> DetectBalanceChainBreaks(IReadOnlyList<(int RowNum, DateOnly Date, string Direction, decimal Amount, decimal? RunningBalance)> rows)
    {
        var warnings = new List<string>();
        var withBal = rows.Where(r => r.RunningBalance.HasValue).ToList();
        if (withBal.Count < 2) return warnings;

        // Handle descending statement order cleanly by checking chronological sequence
        bool descending = withBal[0].Date > withBal[^1].Date;
        if (descending) withBal.Reverse();

        for (int i = 1; i < withBal.Count; i++)
        {
            var prev = withBal[i - 1];
            var curr = withBal[i];
            decimal expected = curr.Direction == "Credit"
                ? Math.Round(prev.RunningBalance!.Value + curr.Amount, 2, MidpointRounding.AwayFromZero)
                : Math.Round(prev.RunningBalance!.Value - curr.Amount, 2, MidpointRounding.AwayFromZero);
            decimal delta = Math.Round(curr.RunningBalance!.Value - expected, 2, MidpointRounding.AwayFromZero);
            if (Math.Abs(delta) > 0.01m)
            {
                warnings.Add($"Row #{curr.RowNum} ({curr.Date:yyyy-MM-dd}): expected running balance KES {expected:N2} vs statement KES {curr.RunningBalance.Value:N2} (gap KES {delta:N2}).");
                if (warnings.Count >= 10) break;
            }
        }
        return warnings;
    }

    public static string? NormalizeBankReference(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var norm = RefStripRegex().Replace(raw.Trim().ToUpperInvariant(), "");
        return norm.Length == 0 ? null : norm;
    }

    private static bool IsFeeOrTaxRow(string? transactionType, string? description)
    {
        var text = $"{transactionType} {description}".ToUpperInvariant();
        return text.Contains("MOBILE PAYMENTS CHARGES")
            || text.Contains("KE EXCISE DUTY")
            || text.Contains("EXCISE DUTY")
            || text.Contains("ONLINE ACCESS FEE")
            || text.Contains("LEDGER FEE")
            || text.Contains("BANK CHARGE")
            || text.Contains("COMMISSION CHARGE");
    }

    private static (string? VehicleReg, string? CategoryHint) ExtractNonBindingHints(string? transactionType, string? description)
    {
        string text = $"{transactionType} {description}";
        string? plate = null;
        var m = KenyanPlateRegex().Match(text);
        if (m.Success)
        {
            plate = WhitespaceRegex().Replace(m.Value.Trim().ToUpperInvariant(), " ");
        }

        string upper = text.ToUpperInvariant();
        string? cat = null;
        if (upper.Contains("EXCISE DUTY") || upper.Contains("KE EXCISE"))
            cat = "ExciseDuty";
        else if (upper.Contains("MOBILE PAYMENTS CHARGES") || upper.Contains("ONLINE ACCESS FEE") || upper.Contains("BANK CHARGE") || upper.Contains("LEDGER FEE"))
            cat = "BankCharges";
        else if (upper.Contains("ADVANCE TO") || upper.Contains("LOAN ADVANCE") || upper.Contains("LOAN REPAYMENT"))
            cat = "LoanAdvance";

        return (plate, cat);
    }

    private readonly FleetLedgerDbContext _dbContext = dbContext;
    private readonly IPaymentAllocationService _allocationService = allocationService;
    private readonly IExpenseService _expenseService = expenseService;
    private readonly IAuditService _auditService = auditService;
    private readonly IJournalService _journalService = journalService ?? new JournalService(dbContext, auditService);
    private readonly ISubledgerAccountingService _subledgerService = subledgerService ?? new SubledgerAccountingService(dbContext, journalService ?? new JournalService(dbContext, auditService), auditService);
    private readonly IVehiclePrepaymentService _prepaymentService = prepaymentService ?? new VehiclePrepaymentService(dbContext, auditService, journalService ?? new JournalService(dbContext, auditService));

    private static readonly string[] DateHeaderHints = ["posting date", "transactiondate", "transaction date", "txn date", "trans date", "date", "completion time"];
    private static readonly string[] ValueDateHeaderHints = ["value date", "valuedate", "val date"];
    private static readonly string[] TxTypeHeaderHints = ["transaction type", "transactiontype", "txn type", "type"];
    private static readonly string[] DescHeaderHints = ["transaction details", "description", "narrative", "narratives", "details", "particulars", "memo", "remarks", "other party info"];
    private static readonly string[] CounterpartyHeaderHints = ["counterpartyname", "counterparty", "depositor", "payer", "customer name", "party"];
    private static readonly string[] RefHeaderHints = ["bank reference", "reference", "ref", "receipt no", "receipt", "transaction id", "trans id", "cheque", "doc no"];
    private static readonly string[] CreditHeaderHints = ["credit amount", "creditkes", "credit", "deposit", "paid in", "money in", "cr", "inflow"];
    private static readonly string[] DebitHeaderHints = ["debit amount", "debitkes", "debit", "withdrawal", "withdrawn", "paid out", "money out", "dr", "outflow"];
    private static readonly string[] AmountHeaderHints = ["amountkes", "amount", "transaction amount", "value"];
    private static readonly string[] BalanceHeaderHints = ["running balance", "runningbalancekes", "balance", "closing balance", "bal"];

    private async Task<(int Id, string Code, string Name, List<BankAccountOptionDto> AllOptions)> ResolveBankAccountAsync(int? bankAccountId)
    {
        var accounts = await _dbContext.ChartOfAccounts
            .AsNoTracking()
            .Where(a => a.IsActive && (a.Code == "1020" || a.Code == "1030" || a.Code == "1010"))
            .OrderBy(a => a.Code)
            .Select(a => new BankAccountOptionDto(a.Id, a.Code, $"{a.Name} ({a.Code})"))
            .ToListAsync();

        if (accounts.Count == 0)
        {
            var fallback = new BankAccountOptionDto(1, "1020", "Primary Bank Account (1020)");
            return (1, "1020", fallback.Name, [fallback]);
        }

        var chosen = bankAccountId.HasValue
            ? accounts.FirstOrDefault(a => a.Id == bankAccountId.Value)
            : null;
        chosen ??= accounts.FirstOrDefault(a => a.Code == "1020") ?? accounts[0];
        return (chosen.Id, chosen.Code, chosen.Name, accounts);
    }

    private static (string Format, List<string> Headers, List<Dictionary<string, string>> RawRows) ParseFile(Stream stream, string fileName)
    {
        var ext = Path.GetExtension(fileName ?? string.Empty).Trim().ToLowerInvariant();
        if (ext == ".xlsx" || ext == ".xlsm")
        {
            return ("XLSX", ParseXlsx(stream, out var rows), rows);
        }
        return ("CSV", ParseCsv(stream, out var csvRows), csvRows);
    }

    private static List<string> ParseXlsx(Stream stream, out List<Dictionary<string, string>> rows)
    {
        rows = [];
        using var wb = new XLWorkbook(stream);
        var ws = wb.Worksheets.FirstOrDefault();
        if (ws == null) return [];

        var usedRange = ws.RangeUsed();
        if (usedRange == null) return [];

        int firstRow = usedRange.FirstRow().RowNumber();
        int lastRow = usedRange.LastRow().RowNumber();
        int firstCol = usedRange.FirstColumn().ColumnNumber();
        int lastCol = usedRange.LastColumn().ColumnNumber();

        // Find the header row (scan up to 30 rows to skip preamble metadata like 'Generated by', 'Currency', blank rows)
        int headerRowNum = firstRow;
        for (int r = firstRow; r <= Math.Min(lastRow, firstRow + 30); r++)
        {
            int nonEmpty = 0;
            bool hasDate = false;
            bool hasFinancialCol = false;
            for (int c = firstCol; c <= lastCol; c++)
            {
                var v = ws.Cell(r, c).GetFormattedString().Trim();
                if (!string.IsNullOrWhiteSpace(v))
                {
                    nonEmpty++;
                    var low = v.ToLowerInvariant();
                    if (low.Contains("date")) hasDate = true;
                    if (low.Contains("debit") || low.Contains("credit") || low.Contains("amount") || low.Contains("balance") || low.Contains("detail") || low.Contains("desc"))
                        hasFinancialCol = true;
                }
            }
            if (nonEmpty >= 3 && hasDate && hasFinancialCol)
            {
                headerRowNum = r;
                break;
            }
        }

        var headers = new List<string>();
        for (int c = firstCol; c <= lastCol; c++)
        {
            var h = ws.Cell(headerRowNum, c).GetFormattedString().Trim();
            if (string.IsNullOrWhiteSpace(h)) h = $"Column{c}";
            if (headers.Contains(h)) h = $"{h}_{c}";
            headers.Add(h);
        }

        for (int r = headerRowNum + 1; r <= lastRow; r++)
        {
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            bool anyNonEmpty = false;
            var rowCells = new List<string>(lastCol - firstCol + 1);
            for (int c = firstCol; c <= lastCol; c++)
            {
                var cell = ws.Cell(r, c);
                string val = cell.DataType == XLDataType.DateTime
                    ? cell.GetDateTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                    : cell.GetFormattedString().Trim();
                if (!string.IsNullOrWhiteSpace(val)) anyNonEmpty = true;
                rowCells.Add(val);
                dict[headers[c - firstCol]] = val;
            }
            if (!anyNonEmpty) continue;
            if (IsTrailingFooterOrDisclaimerRow(rowCells)) break;
            rows.Add(dict);
        }

        return headers;
    }

    private static List<string> ParseCsv(Stream stream, out List<Dictionary<string, string>> rows)
    {
        rows = [];
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        var allLines = new List<string>();
        while (!reader.EndOfStream)
        {
            var line = reader.ReadLine();
            if (!string.IsNullOrWhiteSpace(line)) allLines.Add(line);
        }
        if (allLines.Count == 0) return [];

        int headerIdx = 0;
        for (int i = 0; i < Math.Min(allLines.Count, 30); i++)
        {
            var low = allLines[i].ToLowerInvariant();
            if (low.Contains("date") && (low.Contains("desc") || low.Contains("detail") || low.Contains("credit") || low.Contains("debit") || low.Contains("amount") || low.Contains("paid") || low.Contains("balance")))
            {
                headerIdx = i;
                break;
            }
        }

        var rawHeaders = SplitCsvLine(allLines[headerIdx]);
        var headers = new List<string>();
        for (int c = 0; c < rawHeaders.Count; c++)
        {
            var h = rawHeaders[c].Trim();
            if (string.IsNullOrWhiteSpace(h)) h = $"Column{c + 1}";
            if (headers.Contains(h)) h = $"{h}_{c + 1}";
            headers.Add(h);
        }

        for (int i = headerIdx + 1; i < allLines.Count; i++)
        {
            var fields = SplitCsvLine(allLines[i]);
            if (fields.All(string.IsNullOrWhiteSpace)) continue;
            if (IsTrailingFooterOrDisclaimerRow(fields)) break;
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int c = 0; c < headers.Count; c++)
            {
                dict[headers[c]] = c < fields.Count ? fields[c].Trim() : string.Empty;
            }
            rows.Add(dict);
        }

        return headers;
    }

    private static List<string> SplitCsvLine(string line)
    {
        var result = new List<string>();
        var sb = new StringBuilder();
        bool inQuotes = false;
        for (int i = 0; i < line.Length; i++)
        {
            char ch = line[i];
            if (ch == '"')
            {
                if (inQuotes && i + 1 < line.Length && line[i + 1] == '"')
                {
                    sb.Append('"');
                    i++;
                }
                else
                {
                    inQuotes = !inQuotes;
                }
            }
            else if (ch == ',' && !inQuotes)
            {
                result.Add(sb.ToString());
                sb.Clear();
            }
            else
            {
                sb.Append(ch);
            }
        }
        result.Add(sb.ToString());
        return result;
    }

    private static string? DetectHeader(IReadOnlyList<string> headers, string? explicitChoice, string[] hints)
    {
        if (!string.IsNullOrWhiteSpace(explicitChoice))
        {
            var exact = headers.FirstOrDefault(h => string.Equals(h, explicitChoice.Trim(), StringComparison.OrdinalIgnoreCase));
            if (exact != null) return exact;
        }
        foreach (var hint in hints)
        {
            var match = headers.FirstOrDefault(h => h.Equals(hint, StringComparison.OrdinalIgnoreCase))
                ?? headers.FirstOrDefault(h => h.Contains(hint, StringComparison.OrdinalIgnoreCase));
            if (match != null) return match;
        }
        return null;
    }

    private static bool TryParseDateEat(string raw, out DateOnly date)
    {
        date = default;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        raw = raw.Trim();
        string[] formats =
        [
            "dd/MM/yyyy", "d/M/yyyy", "dd-MM-yyyy", "dd/MM/yyyy HH:mm:ss", "dd/MM/yyyy HH:mm",
            "yyyy-MM-dd", "yyyy/MM/dd", "dd MMM yyyy", "d MMM yyyy", "dd-MMM-yyyy",
            "yyyy-MM-dd HH:mm:ss", "yyyy-MM-ddTHH:mm:ss", "MM/dd/yyyy"
        ];
        if (DateTime.TryParseExact(raw, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
        {
            date = DateOnly.FromDateTime(dt);
            return true;
        }
        if (DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
        {
            date = DateOnly.FromDateTime(dt);
            return true;
        }
        return false;
    }

    private static bool TryParseMoney(string? raw, out decimal value)
    {
        value = 0m;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var cleaned = raw.Replace("KES", "", StringComparison.OrdinalIgnoreCase)
            .Replace("Ksh", "", StringComparison.OrdinalIgnoreCase)
            .Replace(",", "")
            .Replace(" ", "")
            .Trim();
        bool negParen = cleaned.StartsWith('(') && cleaned.EndsWith(')');
        if (negParen) cleaned = "-" + cleaned[1..^1];
        if (decimal.TryParse(cleaned, NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed))
        {
            value = Math.Round(parsed, 2, MidpointRounding.AwayFromZero);
            return true;
        }
        return false;
    }

    public static string ComputeFingerprintHash(
        int bankAccountId,
        DateOnly transactionDate,
        StatementLineDirection direction,
        decimal amountKes,
        string? reference,
        decimal? runningBalanceKes,
        int fallbackSequence,
        DateOnly? valueDate = null,
        string? transactionType = null)
    {
        string normRef = NormalizeBankReference(reference) ?? string.Empty;
        string normType = WhitespaceRegex().Replace((transactionType ?? string.Empty).Trim().ToUpperInvariant(), " ");
        string valDateStr = valueDate.HasValue ? valueDate.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : string.Empty;
        decimal debit = direction == StatementLineDirection.Debit ? amountKes : 0m;
        decimal credit = direction == StatementLineDirection.Credit ? amountKes : 0m;
        string balOrSeq = runningBalanceKes.HasValue
            ? runningBalanceKes.Value.ToString("F2", CultureInfo.InvariantCulture)
            : $"SEQ:{fallbackSequence}";
        string raw = $"{bankAccountId}|{transactionDate:yyyy-MM-dd}|{valDateStr}|{normRef}|{normType}|{debit.ToString("F2", CultureInfo.InvariantCulture)}|{credit.ToString("F2", CultureInfo.InvariantCulture)}|{balOrSeq}";
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private static string? ExtractCounterparty(string description)
    {
        if (string.IsNullOrWhiteSpace(description)) return null;
        // Strip common M-Pesa / Kenyan bank narrative prefixes
        var cleaned = CounterpartyPrefixRegex().Replace(description, "").Trim();
        return cleaned.Length > 180 ? cleaned[..180] : cleaned;
    }

    private async Task<StatementPreviewResponseDto> BuildPreviewInternalAsync(
        Stream fileStream,
        string fileName,
        int? bankAccountId,
        StatementColumnMappingDto? mapping)
    {
        var (acctId, _, acctName, _) = await ResolveBankAccountAsync(bankAccountId);
        var (format, headers, rawRows) = ParseFile(fileStream, fileName);

        var applied = new StatementColumnMappingDto(
            DateColumn: DetectHeader(headers, mapping?.DateColumn, DateHeaderHints),
            DescriptionColumn: DetectHeader(headers, mapping?.DescriptionColumn, DescHeaderHints),
            ReferenceColumn: DetectHeader(headers, mapping?.ReferenceColumn, RefHeaderHints),
            CreditColumn: DetectHeader(headers, mapping?.CreditColumn, CreditHeaderHints),
            DebitColumn: DetectHeader(headers, mapping?.DebitColumn, DebitHeaderHints),
            AmountColumn: DetectHeader(headers, mapping?.AmountColumn, AmountHeaderHints),
            RunningBalanceColumn: DetectHeader(headers, mapping?.RunningBalanceColumn, BalanceHeaderHints),
            ValueDateColumn: DetectHeader(headers, mapping?.ValueDateColumn, ValueDateHeaderHints),
            TransactionTypeColumn: DetectHeader(headers, mapping?.TransactionTypeColumn, TxTypeHeaderHints)
        );

        var existingHashes = new HashSet<string>(
            await _dbContext.BankStatementLines
                .AsNoTracking()
                .Where(l => l.BankAccountId == acctId)
                .Select(l => l.FingerprintHash)
                .ToListAsync(),
            StringComparer.OrdinalIgnoreCase);

        var closedPeriods = await _dbContext.AccountingPeriods
            .AsNoTracking()
            .Where(p => p.Status == AccountingPeriodStatus.Closed)
            .Select(p => new { p.StartDate, p.EndDate })
            .ToListAsync();

        var drivers = await _dbContext.Drivers
            .AsNoTracking()
            .Include(d => d.PaymentNames)
            .Include(d => d.Assignments)
                .ThenInclude(a => a.Vehicle)
            .Where(d => d.Status == DriverStatus.Active)
            .ToListAsync();

        var previewRows = new List<StatementPreviewRowDto>();
        var seenInFile = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seqCounter = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        int rowNum = 0;
        foreach (var raw in rawRows)
        {
            rowNum++;
            string GetVal(string? col) => col != null && raw.TryGetValue(col, out var v) ? v : string.Empty;

            string rawDate = GetVal(applied.DateColumn);
            string rawValueDate = GetVal(applied.ValueDateColumn);
            string txType = GetVal(applied.TransactionTypeColumn);
            string desc = GetVal(applied.DescriptionColumn);
            string reference = GetVal(applied.ReferenceColumn);
            string rawCredit = GetVal(applied.CreditColumn);
            string rawDebit = GetVal(applied.DebitColumn);
            string rawAmount = GetVal(applied.AmountColumn);
            string rawBal = GetVal(applied.RunningBalanceColumn);

            if (!TryParseDateEat(rawDate, out var txDate))
            {
                previewRows.Add(new StatementPreviewRowDto(
                    rowNum, DateOnly.FromDateTime(BusinessTime.GetCurrentBusinessDateEat()), null,
                    reference, desc, null, "Credit", 0m, null, string.Empty,
                    "Invalid", $"Unrecognized date '{rawDate}'.", null, null, null, null, null,
                    string.IsNullOrWhiteSpace(txType) ? null : txType));
                continue;
            }

            DateOnly? valDate = TryParseDateEat(rawValueDate, out var parsedValDate) ? parsedValDate : null;

            StatementLineDirection dir;
            decimal amount = 0m;
            bool hasCredit = TryParseMoney(rawCredit, out var crVal) && Math.Abs(crVal) > 0m;
            bool hasDebit = TryParseMoney(rawDebit, out var drVal) && Math.Abs(drVal) > 0m;

            if (hasCredit && !hasDebit)
            {
                dir = StatementLineDirection.Credit;
                amount = Math.Abs(crVal);
            }
            else if (hasDebit && !hasCredit)
            {
                dir = StatementLineDirection.Debit;
                amount = Math.Abs(drVal);
            }
            else if (TryParseMoney(rawAmount, out var amtVal) && amtVal != 0m)
            {
                dir = amtVal > 0m ? StatementLineDirection.Credit : StatementLineDirection.Debit;
                amount = Math.Abs(amtVal);
            }
            else
            {
                previewRows.Add(new StatementPreviewRowDto(
                    rowNum, txDate, null, reference, desc, null, "Credit", 0m, null, string.Empty,
                    "Invalid", "Missing or zero transaction amount.", null, null, null, null, null));
                continue;
            }

            decimal? runningBal = TryParseMoney(rawBal, out var balVal) ? balVal : null;
            string seqKey = $"{txDate:yyyy-MM-dd}|{valDate:yyyy-MM-dd}|{dir}|{amount:F2}|{reference}|{txType}";
            seqCounter.TryGetValue(seqKey, out int seq);
            seq++;
            seqCounter[seqKey] = seq;

            string fp = ComputeFingerprintHash(acctId, txDate, dir, amount, reference, runningBal, seq, valDate, txType);
            var (hintVehReg, hintCategory) = ExtractNonBindingHints(txType, desc);
            var counterpartyCol = DetectHeader(headers, null, CounterpartyHeaderHints);
            string explicitCounterparty = GetVal(counterpartyCol);
            string? counterparty = !string.IsNullOrWhiteSpace(explicitCounterparty)
                ? explicitCounterparty.Trim()
                : ExtractCounterparty(desc);

            string rowStatus = "New";
            string? statusNote = null;
            var postingDateTime = txDate.ToDateTime(TimeOnly.MinValue);
            var effectiveDate = valDate ?? txDate;
            var effectiveDateTime = effectiveDate.ToDateTime(TimeOnly.MinValue);
            bool postingInClosed = closedPeriods.Any(p => p.StartDate <= postingDateTime && p.EndDate >= postingDateTime);
            bool effectiveInClosed = closedPeriods.Any(p => p.StartDate <= effectiveDateTime && p.EndDate >= effectiveDateTime);

            if (existingHashes.Contains(fp) || !seenInFile.Add(fp))
            {
                rowStatus = "Duplicate";
                statusNote = "Already imported (matched FingerprintHash).";
            }
            else if (postingInClosed)
            {
                rowStatus = "ClosedPeriod";
                statusNote = $"Posting date {txDate:yyyy-MM-dd} falls inside a closed accounting period.";
            }
            else if (effectiveInClosed)
            {
                // Late-arriving transaction whose ValueDate is in a closed month but PostingDate is in an open month -> stage as Prior-Period Posting
                rowStatus = "New";
                statusNote = $"Prior-Period Posting: Value Date {effectiveDate:yyyy-MM-dd} is in a closed month; will post into current open EAT period.";
            }

            // Auto-suggest driver match for Credits using normalized depositor text (lowercase, stripped punctuation, collapsed whitespace)
            int? sugDriverId = null;
            string? sugDriverName = null;
            int? sugVehicleId = null;
            string? sugVehicleReg = null;
            decimal? confidence = null;

            if (dir == StatementLineDirection.Credit && rowStatus == "New")
            {
                string haystack = NormalizeDepositorText($"{desc} {counterparty} {reference}");
                var candidates = new List<(Driver Driver, decimal Score)>();

                foreach (var drv in drivers)
                {
                    decimal best = 0m;
                    foreach (var alias in drv.PaymentNames)
                    {
                        var norm = NormalizeDepositorText(alias.NormalizedName ?? alias.RecognizedName);
                        if (norm.Length >= 3 && haystack.Contains(norm, StringComparison.Ordinal))
                        {
                            best = Math.Max(best, alias.IsPrimary ? 98m : 94m);
                        }
                    }
                    var fullNorm = NormalizeDepositorText(drv.FullName);
                    if (fullNorm.Length >= 4 && haystack.Contains(fullNorm, StringComparison.Ordinal))
                    {
                        best = Math.Max(best, 92m);
                    }
                    var phoneDigits = NonDigitsRegex().Replace(drv.PhoneNumber ?? string.Empty, "");
                    if (phoneDigits.Length >= 9)
                    {
                        var last9 = phoneDigits[^9..];
                        if (haystack.Contains(last9, StringComparison.Ordinal))
                            best = Math.Max(best, 96m);
                    }
                    if (best > 0m) candidates.Add((drv, best));
                }

                if (candidates.Count > 0)
                {
                    var ordered = candidates.OrderByDescending(c => c.Score).ToList();
                    bool ambiguous = ordered.Count > 1 && ordered[0].Score == ordered[1].Score;
                    if (!ambiguous)
                    {
                        var winner = ordered[0].Driver;
                        var activeAssign = winner.Assignments.FirstOrDefault(a => a.Status == AssignmentStatus.Active);
                        sugDriverId = winner.Id;
                        sugDriverName = winner.FullName;
                        sugVehicleId = activeAssign?.VehicleId;
                        sugVehicleReg = activeAssign?.Vehicle?.RegistrationNumber;
                        confidence = ordered[0].Score;
                    }
                }
            }

            previewRows.Add(new StatementPreviewRowDto(
                rowNum, txDate, valDate,
                string.IsNullOrWhiteSpace(reference) ? null : reference,
                string.IsNullOrWhiteSpace(desc) ? "(No description)" : desc,
                counterparty,
                dir.ToString(),
                amount,
                runningBal,
                fp,
                rowStatus,
                statusNote,
                sugDriverId,
                sugDriverName,
                sugVehicleId,
                sugVehicleReg,
                confidence,
                string.IsNullOrWhiteSpace(txType) ? null : txType,
                hintVehReg,
                hintCategory
            ));
        }

        var validRows = previewRows.Where(r => r.RowStatus != "Invalid").ToList();
        DateOnly? rangeStart = validRows.Count > 0 ? validRows.Min(r => r.TransactionDate) : null;
        DateOnly? rangeEnd = validRows.Count > 0 ? validRows.Max(r => r.TransactionDate) : null;

        // Infer opening & closing balances if running balance column is present
        decimal? openingBal = null;
        decimal? closingBal = null;
        var withBal = validRows.Where(r => r.RunningBalanceKes.HasValue).ToList();
        if (withBal.Count > 0)
        {
            var first = withBal.First();
            var last = withBal.Last();
            bool ascending = first.TransactionDate <= last.TransactionDate;
            var earliest = ascending ? first : last;
            var latest = ascending ? last : first;
            openingBal = earliest.Direction == "Credit"
                ? earliest.RunningBalanceKes!.Value - earliest.AmountKes
                : earliest.RunningBalanceKes!.Value + earliest.AmountKes;
            closingBal = latest.RunningBalanceKes!.Value;
        }

        var chainWarnings = DetectBalanceChainBreaks([.. validRows.Select(r => (r.RowNumber, r.TransactionDate, r.Direction, r.AmountKes, r.RunningBalanceKes))]);

        return new StatementPreviewResponseDto(
            FileName: fileName,
            FileFormat: format,
            BankAccountId: acctId,
            BankAccountName: acctName,
            DetectedHeaders: headers,
            AppliedMapping: applied,
            DateRangeStart: rangeStart,
            DateRangeEnd: rangeEnd,
            OpeningBalanceKes: openingBal,
            ClosingBalanceKes: closingBal,
            TotalRows: previewRows.Count,
            NewRowsCount: previewRows.Count(r => r.RowStatus == "New"),
            DuplicateRowsCount: previewRows.Count(r => r.RowStatus == "Duplicate"),
            ClosedPeriodRowsCount: previewRows.Count(r => r.RowStatus == "ClosedPeriod"),
            InvalidRowsCount: previewRows.Count(r => r.RowStatus == "Invalid"),
            SuggestedMatchesCount: previewRows.Count(r => r.RowStatus == "New" && r.SuggestedDriverId.HasValue),
            Rows: previewRows,
            BalanceChainWarnings: chainWarnings
        );
    }

    public async Task<Result<StatementPreviewResponseDto>> PreviewStatementAsync(
        Stream fileStream,
        string fileName,
        int? bankAccountId,
        StatementColumnMappingDto? mapping = null)
    {
        try
        {
            var preview = await BuildPreviewInternalAsync(fileStream, fileName, bankAccountId, mapping);
            return Result<StatementPreviewResponseDto>.Success(preview);
        }
        catch (Exception ex)
        {
            return Result<StatementPreviewResponseDto>.Failure($"Failed to parse statement file: {ex.Message}");
        }
    }

    public async Task<Result<StatementCommitResultDto>> CommitStatementImportAsync(
        Stream fileStream,
        string fileName,
        int? bankAccountId,
        StatementColumnMappingDto? mapping,
        decimal? openingBalanceOverride,
        decimal? closingBalanceOverride,
        bool autoMatchHighConfidence,
        string actorUserId,
        string actorUserName)
    {
        var preview = await BuildPreviewInternalAsync(fileStream, fileName, bankAccountId, mapping);
        var actor = string.IsNullOrWhiteSpace(actorUserName) ? "Owner" : actorUserName.Trim();
        var nowUtc = DateTime.UtcNow;
        var nowEat = nowUtc.AddHours(3);

        var openBal = openingBalanceOverride ?? preview.OpeningBalanceKes;
        var closeBal = closingBalanceOverride ?? preview.ClosingBalanceKes;

        var isRelational = _dbContext.Database.IsRelational();
        using var tx = isRelational ? await _dbContext.Database.BeginTransactionAsync() : null;

        try
        {
            var periodAnchor = preview.DateRangeEnd ?? preview.DateRangeStart ?? DateOnly.FromDateTime(nowEat);
            var import = new BankStatementImport
            {
                BankAccountId = preview.BankAccountId,
                BankAccountName = preview.BankAccountName,
                FileName = preview.FileName,
                FileFormat = preview.FileFormat,
                DateRangeStart = preview.DateRangeStart,
                DateRangeEnd = preview.DateRangeEnd,
                StatementYear = periodAnchor.Year,
                StatementMonth = periodAnchor.Month,
                OpeningBalanceKes = openBal,
                ClosingBalanceKes = closeBal,
                TotalRows = preview.TotalRows,
                ImportedRows = 0,
                DuplicateRowsSkipped = preview.DuplicateRowsCount,
                ClosedPeriodRowsSkipped = preview.ClosedPeriodRowsCount,
                Status = "InProgress",
                UploadedByUserId = string.IsNullOrWhiteSpace(actorUserId) ? actor : actorUserId,
                UploadedAtUtc = nowUtc,
                LastSavedAtUtc = nowUtc
            };
            _dbContext.BankStatementImports.Add(import);
            await _dbContext.SaveChangesAsync();

            var insertedLines = new List<(BankStatementLine Entity, StatementPreviewRowDto Preview)>();
            foreach (var row in preview.Rows.Where(r => r.RowStatus == "New"))
            {
                var line = new BankStatementLine
                {
                    ImportId = import.Id,
                    BankAccountId = preview.BankAccountId,
                    TransactionDate = row.TransactionDate,
                    ValueDate = row.ValueDate,
                    Reference = row.Reference,
                    NormalizedReference = NormalizeBankReference(row.Reference),
                    TransactionType = row.TransactionType,
                    Description = row.Description,
                    CounterpartyName = row.CounterpartyName,
                    Direction = row.Direction == "Debit" ? StatementLineDirection.Debit : StatementLineDirection.Credit,
                    AmountKes = row.AmountKes,
                    RunningBalanceKes = row.RunningBalanceKes,
                    FingerprintHash = row.FingerprintHash,
                    // Always stage imported credits as PendingMatch; never auto-settle remittances or loans on import.
                    MatchStatus = StatementLineMatchStatus.PendingMatch,
                    MatchedDriverId = row.SuggestedDriverId,
                    MatchedVehicleId = row.SuggestedVehicleId,
                    MatchConfidence = row.MatchConfidence,
                    HintVehicleReg = row.HintVehicleReg,
                    HintCategory = row.HintCategory
                };
                _dbContext.BankStatementLines.Add(line);
                insertedLines.Add((line, row));
            }

            import.ImportedRows = insertedLines.Count;
            await _dbContext.SaveChangesAsync();

            // Run immediate 1-to-Many Debit auto-match pass against recorded Expenses / Maintenance by normalized BankReference
            var autoMatchResult = await RunDebitAutoMatchCoreAsync(import.Id, actor);
            int autoMatchedCount = autoMatchResult.SingleMatchedCount + autoMatchResult.SplitMatchedCount;
            int unmatchedCount = Math.Max(0, insertedLines.Count - autoMatchedCount);

            await _auditService.LogAsync(
                action: "BankStatementImported",
                entity: "BankStatementImport",
                entityId: import.Id.ToString(),
                oldValue: null,
                newValue: $"ImportId={import.Id}, File={import.FileName} ({import.FileFormat}), Imported={import.ImportedRows}, DebitAutoMatched={autoMatchedCount}, DuplicatesSkipped={import.DuplicateRowsSkipped}, ClosedSkipped={import.ClosedPeriodRowsSkipped}",
                description: $"[Financial & Accounting] Imported {import.FileFormat} bank statement '{import.FileName}' into {import.BankAccountName} by {actor} at {nowEat:yyyy-MM-dd HH:mm} EAT ({import.ImportedRows} rows imported, {autoMatchedCount} debit(s) auto-matched by bank reference, {import.DuplicateRowsSkipped} duplicates skipped).",
                performedBy: actor);

            if (tx != null) await tx.CommitAsync();

            return Result<StatementCommitResultDto>.Success(new StatementCommitResultDto(
                ImportId: import.Id,
                FileName: import.FileName,
                FileFormat: import.FileFormat,
                BankAccountId: import.BankAccountId,
                BankAccountName: import.BankAccountName,
                TotalRows: import.TotalRows,
                ImportedRows: import.ImportedRows,
                DuplicateRowsSkipped: import.DuplicateRowsSkipped,
                ClosedPeriodRowsSkipped: import.ClosedPeriodRowsSkipped,
                AutoMatchedCount: autoMatchedCount,
                UnmatchedCount: unmatchedCount,
                OpeningBalanceKes: import.OpeningBalanceKes,
                ClosingBalanceKes: import.ClosingBalanceKes
            ));
        }
        catch (Exception ex)
        {
            if (tx != null) await tx.RollbackAsync();
            return Result<StatementCommitResultDto>.Failure($"Failed to commit statement import: {ex.Message}");
        }
    }

    private async Task<Result<BankStatementLine>> AllocateLineCoreAsync(
        BankStatementLine line,
        int driverId,
        int vehicleId,
        StatementLineMatchStatus targetStatus,
        string? notes,
        bool saveAlias,
        string actor)
    {
        if (line.Direction != StatementLineDirection.Credit)
            return Result<BankStatementLine>.Failure("Only Credit (inflow) statement lines can be allocated to daily remittances.");

        var txDate = line.TransactionDate.ToDateTime(TimeOnly.MinValue);
        bool inClosed = await _dbContext.AccountingPeriods
            .AsNoTracking()
            .AnyAsync(p => p.Status == AccountingPeriodStatus.Closed && p.StartDate <= txDate && p.EndDate >= txDate);
        if (inClosed)
            return Result<BankStatementLine>.Failure($"Cannot allocate statement line dated {line.TransactionDate:yyyy-MM-dd} because that accounting period is closed.");

        var payment = new Payment
        {
            VehicleId = vehicleId,
            DriverId = driverId,
            Amount = line.AmountKes,
            PaymentDate = txDate,
            MatchingMethod = targetStatus == StatementLineMatchStatus.AutoMatched
                ? PaymentMatchingMethod.ExactName
                : PaymentMatchingMethod.ManualAssignment,
            Status = PaymentStatus.Confirmed,
            Notes = string.IsNullOrWhiteSpace(notes)
                ? $"Bank Statement Import #{line.ImportId} Ref: {line.Reference ?? line.Id.ToString()}"
                : notes.Trim()
        };
        _dbContext.Payments.Add(payment);
        await _dbContext.SaveChangesAsync();

        var fifoRes = await _allocationService.AllocateArrearsFirstAsync(
            paymentId: payment.Id,
            targetDate: txDate,
            maxAmount: line.AmountKes,
            holdSurplusForConfirmation: true,
            actor: actor);

        if (!fifoRes.IsSuccess)
        {
            _dbContext.Payments.Remove(payment);
            await _dbContext.SaveChangesAsync();
            return Result<BankStatementLine>.Failure(fifoRes.ErrorMessage ?? "FIFO allocation failed.");
        }

        if (saveAlias && !string.IsNullOrWhiteSpace(line.CounterpartyName))
        {
            var norm = line.CounterpartyName.Trim().ToUpperInvariant();
            bool exists = await _dbContext.DriverPaymentNames
                .AnyAsync(p => p.DriverId == driverId && p.NormalizedName == norm);
            if (!exists)
            {
                _dbContext.DriverPaymentNames.Add(new DriverPaymentName
                {
                    DriverId = driverId,
                    RecognizedName = line.CounterpartyName.Trim(),
                    NormalizedName = norm,
                    IsPrimary = false
                });
            }
        }

        var allocs = await _dbContext.PaymentAllocations
            .AsNoTracking()
            .Include(a => a.DailyRemittance)
            .Where(a => a.PaymentId == payment.Id && a.Status == PaymentAllocationStatus.Active)
            .OrderBy(a => a.DailyRemittance.RemittanceDate)
            .ToListAsync();

        string appliedSummary = allocs.Count > 0
            ? string.Join(", ", allocs.Select(a => $"{a.DailyRemittance.RemittanceDate:yyyy-MM-dd} (KES {a.AllocatedAmount:N0})"))
            : $"Payment #{payment.Id} (KES {line.AmountKes:N0})";

        line.MatchedDriverId = driverId;
        line.MatchedVehicleId = vehicleId;
        line.LinkedPaymentId = payment.Id;
        line.MatchStatus = targetStatus;
        line.AppliedSummary = appliedSummary.Length > 480 ? appliedSummary[..480] : appliedSummary;
        line.Notes = notes?.Trim();
        line.UpdatedAt = DateTime.UtcNow;

        await _dbContext.SaveChangesAsync();
        return Result<BankStatementLine>.Success(line);
    }

    public async Task<Result<BankStatementLineDto>> AllocateLineFifoAsync(
        int lineId,
        AllocateStatementLineFifoRequestDto request,
        string actorUserName)
    {
        var line = await _dbContext.BankStatementLines.FirstOrDefaultAsync(l => l.Id == lineId);
        if (line == null) return Result<BankStatementLineDto>.Failure($"Statement line #{lineId} not found.");
        var lockErr = await EnsureLineMutableAsync(line, "allocate FIFO", actorUserName);
        if (lockErr != null) return Result<BankStatementLineDto>.Failure(lockErr);
        if (line.MatchStatus is StatementLineMatchStatus.AutoMatched or StatementLineMatchStatus.ManuallyAllocated or StatementLineMatchStatus.Adjusted)
            return Result<BankStatementLineDto>.Failure("Statement line is already matched/allocated.");

        decimal splitLoan = Math.Round(Math.Max(0m, request.SplitDriverLoanAmountKes ?? 0m), 2, MidpointRounding.AwayFromZero);
        decimal splitPrepay = Math.Round(Math.Max(0m, request.SplitPrepaymentAmountKes ?? 0m), 2, MidpointRounding.AwayFromZero);
        if (splitLoan + splitPrepay > line.AmountKes)
            return Result<BankStatementLineDto>.Failure($"Split amounts (Loan KES {splitLoan:N2} + Prepayment KES {splitPrepay:N2}) cannot exceed statement credit KES {line.AmountKes:N2}.");

        string actor = string.IsNullOrWhiteSpace(actorUserName) ? "Owner" : actorUserName.Trim();
        var prevStatus = line.MatchStatus;

        // If re-allocating a Carry-Forward (GL 2140) credit, clear/reverse the prior 2140 journal first so GL 2140 is never double-credited
        if (prevStatus == StatementLineMatchStatus.CarryForward && line.LinkedJournalEntryId.HasValue)
        {
            int priorJeId = line.LinkedJournalEntryId.Value;
            var revRes = await _journalService.ReverseJournalAsync(
                priorJeId,
                $"Cleared Carry-Forward GL 2140 upon allocating bank line #{line.Id} to driver #{request.DriverId}",
                $"STMT_CF_CLR:{line.Id}:{priorJeId}",
                actor);
            if (!revRes.IsSuccess)
                return Result<BankStatementLineDto>.Failure($"Could not clear prior Carry-Forward GL 2140 journal #{priorJeId}: {revRes.ErrorMessage}");

            line.LinkedJournalEntryId = null;
            line.ExclusionReason = null;
            await _auditService.LogAsync(
                action: "CarryForward2140Cleared",
                entity: "BankStatementLine",
                entityId: line.Id.ToString(),
                oldValue: $"MatchStatus=CarryForward, JournalId={priorJeId}",
                newValue: $"ClearedJournalId={revRes.Value?.Id}, ReallocatedToDriverId={request.DriverId}",
                description: $"[Financial & Accounting] Cleared Carry-Forward GL 2140 journal #{priorJeId} for bank line #{line.Id} (KES {line.AmountKes:N2}) by {actor} at {DateTime.UtcNow.AddHours(3):yyyy-MM-dd HH:mm} EAT.",
                performedBy: actor);
        }

        string? splitNotes = request.Notes;
        if (splitLoan > 0m || splitPrepay > 0m)
        {
            var splitParts = new List<string>();
            decimal remitPart = Math.Round(line.AmountKes - splitLoan - splitPrepay, 2, MidpointRounding.AwayFromZero);
            if (remitPart > 0m) splitParts.Add($"Remittance FIFO KES {remitPart:N2}");
            if (splitLoan > 0m) splitParts.Add($"Driver Loan (1130) KES {splitLoan:N2}");
            if (splitPrepay > 0m) splitParts.Add($"Prepayment (2120) KES {splitPrepay:N2}");
            splitNotes = string.IsNullOrWhiteSpace(request.Notes)
                ? $"Split: {string.Join(" + ", splitParts)}"
                : $"{request.Notes.Trim()} | Split: {string.Join(" + ", splitParts)}";
        }
        var res = await AllocateLineCoreAsync(
            line, request.DriverId, request.VehicleId,
            StatementLineMatchStatus.ManuallyAllocated, splitNotes, request.SaveAsDepositorAlias, actor);
        if (!res.IsSuccess) return Result<BankStatementLineDto>.Failure(res.ErrorMessage ?? "Allocation failed.");
        if (splitLoan > 0m || splitPrepay > 0m)
        {
            line.AppliedSummary = splitNotes!.Length > 480 ? splitNotes[..480] : splitNotes;
            await _dbContext.SaveChangesAsync();
        }

        await _auditService.LogAsync(
            action: "BankLineReconciled",
            entity: "BankStatementLine",
            entityId: line.Id.ToString(),
            oldValue: $"MatchStatus={prevStatus}",
            newValue: $"MatchStatus={line.MatchStatus}, DriverId={line.MatchedDriverId}, VehicleId={line.MatchedVehicleId}, PaymentId={line.LinkedPaymentId}, Applied={line.AppliedSummary}",
            description: $"[Financial & Accounting] Bank statement line #{line.Id} (KES {line.AmountKes:N2} on {line.TransactionDate:yyyy-MM-dd}) matched & allocated FIFO by {actor}: {line.AppliedSummary}.",
            performedBy: actor);

        var dto = await MapSingleLineDtoAsync(line.Id);
        decimal allocatedSum = dto?.Allocations?.Sum(a => a.AmountKes) ?? 0m;
        decimal remainingSurplus = Math.Max(0m, Math.Round(line.AmountKes - allocatedSum - splitLoan - splitPrepay, 2, MidpointRounding.AwayFromZero));
        return Result<BankStatementLineDto>.Success(dto! with { RemainingSurplusKes = remainingSurplus });
    }

    public async Task<Result<BankStatementLineDto>> MarkLineCarryForwardAsync(
        int lineId,
        CarryForwardStatementLineRequestDto request,
        string actorUserName)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.Note))
            return Result<BankStatementLineDto>.Failure("An Owner note is required to mark a statement line as Carry-Forward.");

        var line = await _dbContext.BankStatementLines.FirstOrDefaultAsync(l => l.Id == lineId);
        if (line == null) return Result<BankStatementLineDto>.Failure($"Statement line #{lineId} not found.");
        var lockErr = await EnsureLineMutableAsync(line, "mark carry-forward", actorUserName);
        if (lockErr != null) return Result<BankStatementLineDto>.Failure(lockErr);
        if (line.MatchStatus is StatementLineMatchStatus.AutoMatched or StatementLineMatchStatus.ManuallyAllocated or StatementLineMatchStatus.Adjusted)
            return Result<BankStatementLineDto>.Failure("Statement line is already matched/adjusted. Unmatch it first if needed.");

        string actor = string.IsNullOrWhiteSpace(actorUserName) ? "Owner" : actorUserName.Trim();
        var prevStatus = line.MatchStatus;
        var postDate = await ResolveOpenPostingDateAsync(line.TransactionDate);
        var acct = await _dbContext.ChartOfAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == line.BankAccountId);
        string bankCode = acct?.Code ?? AccountingCodes.BankAccount;

        // Post DR Bank (1020/1030) / CR Unapplied Cash (2140) so Carry-Forward stays on-ledger and ties out in Subledger Reconciliation
        if (line.Direction == StatementLineDirection.Credit && !line.LinkedJournalEntryId.HasValue)
        {
            var jeRes = await _journalService.PostJournalAsync(new PostJournalRequestDto(
                AccountingDate: postDate,
                Description: $"Carry-Forward Unapplied Cash (GL 2140): {line.Description} — {request.Note.Trim()}",
                SourceType: AccountingSourceType.Manual,
                SourceRecordId: line.Id.ToString(CultureInfo.InvariantCulture),
                Lines:
                [
                    new JournalLineInputDto(bankCode, line.AmountKes, 0m, Description: $"Bank statement #{line.ImportId} Carry-Forward credit"),
                    new JournalLineInputDto(AccountingCodes.AccountsPayable, 0m, line.AmountKes, Description: $"Unapplied Cash 2140 hold: {request.Note.Trim()}")
                ],
                IdempotencyKey: $"STMT_CF_2140:{line.Id}"), actor);
            if (jeRes.IsSuccess && jeRes.Value != null)
            {
                line.LinkedJournalEntryId = jeRes.Value.Id;
            }
        }

        line.MatchStatus = StatementLineMatchStatus.CarryForward;
        line.ExclusionReason = request.Note.Trim();
        line.Notes = request.Note.Trim();
        line.AppliedSummary = $"Carry-Forward (GL 2140): {request.Note.Trim()}";
        line.UpdatedAt = DateTime.UtcNow;

        await TouchStatementSavedAsync(line.ImportId);
        await _dbContext.SaveChangesAsync();

        await _auditService.LogAsync(
            action: "BankLineCarriedForward",
            entity: "BankStatementLine",
            entityId: line.Id.ToString(),
            oldValue: $"MatchStatus={prevStatus}",
            newValue: $"MatchStatus=CarryForward, Note={request.Note.Trim()}",
            description: $"[Financial & Accounting] Bank statement line #{line.Id} (KES {line.AmountKes:N2}) flagged as Carry-Forward by {actor}: {request.Note.Trim()}",
            performedBy: actor);

        var dto = await MapSingleLineDtoAsync(line.Id);
        return Result<BankStatementLineDto>.Success(dto!);
    }

    public async Task<Result<BankStatementLineDto>> RecordDebitAsExpenseAsync(
        int lineId,
        RecordStatementDebitExpenseRequestDto request,
        string actorUserName)
    {
        var line = await _dbContext.BankStatementLines.FirstOrDefaultAsync(l => l.Id == lineId);
        if (line == null) return Result<BankStatementLineDto>.Failure($"Statement line #{lineId} not found.");
        var lockErr = await EnsureLineMutableAsync(line, "record debit as expense", actorUserName);
        if (lockErr != null) return Result<BankStatementLineDto>.Failure(lockErr);
        if (line.Direction != StatementLineDirection.Debit)
            return Result<BankStatementLineDto>.Failure("Only Debit (outflow) statement lines can be recorded as expenses.");
        if (line.MatchStatus is StatementLineMatchStatus.AutoMatched or StatementLineMatchStatus.ManuallyAllocated or StatementLineMatchStatus.Adjusted)
            return Result<BankStatementLineDto>.Failure("Statement line is already matched.");

        var scope = string.Equals(request.Scope, "Vehicle", StringComparison.OrdinalIgnoreCase)
            ? ExpenseScope.Vehicle
            : ExpenseScope.FleetGeneral;
        if (scope == ExpenseScope.Vehicle && (!request.VehicleId.HasValue || request.VehicleId.Value <= 0))
            return Result<BankStatementLineDto>.Failure("A Vehicle must be selected for Vehicle-Specific expenses.");

        var acct = await _dbContext.ChartOfAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == line.BankAccountId);
        string payMethod = acct?.Code == "1030" ? "M-Pesa" : "Bank";
        string actor = string.IsNullOrWhiteSpace(actorUserName) ? "Owner" : actorUserName.Trim();

        var expRes = await _expenseService.RecordExpenseAsync(new CreateExpenseDto(
            Scope: scope,
            VehicleId: scope == ExpenseScope.Vehicle ? request.VehicleId : null,
            Category: request.Category,
            Amount: line.AmountKes,
            ExpenseDate: line.TransactionDate.ToDateTime(TimeOnly.MinValue),
            Description: string.IsNullOrWhiteSpace(request.Description) ? line.Description : request.Description.Trim(),
            PaymentMethod: payMethod,
            Supplier: line.CounterpartyName,
            Reference: line.Reference ?? $"STMT-{line.Id}",
            Notes: request.Notes ?? $"Matched from Bank Statement Line #{line.Id}"
        ));

        if (!expRes.IsSuccess || expRes.Value == null)
            return Result<BankStatementLineDto>.Failure(expRes.ErrorMessage ?? "Failed to record expense.");

        var prevStatus = line.MatchStatus;
        line.LinkedExpenseId = expRes.Value.Id;
        line.MatchedVehicleId = scope == ExpenseScope.Vehicle ? request.VehicleId : null;
        line.MatchStatus = StatementLineMatchStatus.ManuallyAllocated;
        line.AppliedSummary = $"{request.Category} ({(scope == ExpenseScope.Vehicle ? "Vehicle Direct" : "General Overhead")})";
        line.Notes = request.Notes?.Trim();
        line.UpdatedAt = DateTime.UtcNow;
        await _dbContext.SaveChangesAsync();

        await _auditService.LogAsync(
            action: "BankLineMatched",
            entity: "BankStatementLine",
            entityId: line.Id.ToString(),
            oldValue: $"MatchStatus={prevStatus}",
            newValue: $"MatchStatus={line.MatchStatus}, ExpenseId={expRes.Value.Id}, Category={request.Category}, Scope={scope}",
            description: $"[Financial & Accounting] Bank statement debit #{line.Id} (KES {line.AmountKes:N2}) booked as {request.Category} ({scope}) by {actor}.",
            performedBy: actor);

        var dto = await MapSingleLineDtoAsync(line.Id);
        return Result<BankStatementLineDto>.Success(dto!);
    }

    public async Task<Result<BankStatementLineDto>> IgnoreLineAsync(
        int lineId,
        IgnoreStatementLineRequestDto request,
        string actorUserName)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.Reason))
            return Result<BankStatementLineDto>.Failure("A plain-English reason is required to exclude a statement line.");

        var line = await _dbContext.BankStatementLines.FirstOrDefaultAsync(l => l.Id == lineId);
        if (line == null) return Result<BankStatementLineDto>.Failure($"Statement line #{lineId} not found.");
        var lockErr = await EnsureLineMutableAsync(line, "exclude statement line", actorUserName);
        if (lockErr != null) return Result<BankStatementLineDto>.Failure(lockErr);

        string actor = string.IsNullOrWhiteSpace(actorUserName) ? "Owner" : actorUserName.Trim();
        var prevStatus = line.MatchStatus;
        line.MatchStatus = StatementLineMatchStatus.Ignored;
        line.ExclusionReason = request.Reason.Trim();
        line.AppliedSummary = $"Excluded: {request.Reason.Trim()}";
        line.Notes = request.Reason.Trim();
        line.UpdatedAt = DateTime.UtcNow;
        await TouchStatementSavedAsync(line.ImportId);
        await _dbContext.SaveChangesAsync();

        await _auditService.LogAsync(
            action: "BankLineMatched",
            entity: "BankStatementLine",
            entityId: line.Id.ToString(),
            oldValue: $"MatchStatus={prevStatus}",
            newValue: $"MatchStatus=Ignored, Reason={request.Reason.Trim()}",
            description: $"[Financial & Accounting] Bank statement line #{line.Id} marked Ignored by {actor}: {request.Reason.Trim()}",
            performedBy: actor);

        var dto = await MapSingleLineDtoAsync(line.Id);
        return Result<BankStatementLineDto>.Success(dto!);
    }

    public async Task<Result<BankStatementLineDto>> MarkLineUnallocatedAsync(
        int lineId,
        string? notes,
        string actorUserName)
    {
        var line = await _dbContext.BankStatementLines.FirstOrDefaultAsync(l => l.Id == lineId);
        if (line == null) return Result<BankStatementLineDto>.Failure($"Statement line #{lineId} not found.");
        var lockErr = await EnsureLineMutableAsync(line, "mark unallocated inflow", actorUserName);
        if (lockErr != null) return Result<BankStatementLineDto>.Failure(lockErr);
        if (line.Direction != StatementLineDirection.Credit)
            return Result<BankStatementLineDto>.Failure("Only Credit (inflow) statement lines can be marked as Unallocated Inflow.");
        if (line.MatchStatus is StatementLineMatchStatus.AutoMatched or StatementLineMatchStatus.ManuallyAllocated or StatementLineMatchStatus.Adjusted)
            return Result<BankStatementLineDto>.Failure("Statement line is already matched/allocated.");

        string actor = string.IsNullOrWhiteSpace(actorUserName) ? "Owner" : actorUserName.Trim();
        var prevStatus = line.MatchStatus;
        line.MatchStatus = StatementLineMatchStatus.UnallocatedInflow;
        line.AppliedSummary = string.IsNullOrWhiteSpace(notes) ? "Unallocated Inflow (awaiting driver identification)" : $"Unallocated Inflow: {notes.Trim()}";
        line.Notes = notes?.Trim();
        line.UpdatedAt = DateTime.UtcNow;
        await _dbContext.SaveChangesAsync();

        await _auditService.LogAsync(
            action: "BankLineMatched",
            entity: "BankStatementLine",
            entityId: line.Id.ToString(),
            oldValue: $"MatchStatus={prevStatus}",
            newValue: $"MatchStatus=UnallocatedInflow, Notes={line.Notes ?? "None"}",
            description: $"[Financial & Accounting] Bank statement credit #{line.Id} (KES {line.AmountKes:N2}) marked as Unallocated Inflow by {actor}.",
            performedBy: actor);

        var dto = await MapSingleLineDtoAsync(line.Id);
        return Result<BankStatementLineDto>.Success(dto!);
    }

    private async Task<List<BankStatementLineDto>> MapLineDtosAsync(List<BankStatementLine> lines)
    {
        var paymentIds = lines.Where(l => l.LinkedPaymentId.HasValue).Select(l => l.LinkedPaymentId!.Value).Distinct().ToList();
        var allocsByPay = new Dictionary<int, List<StatementLineAllocationChipDto>>();

        if (paymentIds.Count > 0)
        {
            var allocs = await _dbContext.PaymentAllocations
                .AsNoTracking()
                .Include(a => a.Payment)
                .Include(a => a.DailyRemittance)
                .Where(a => paymentIds.Contains(a.PaymentId))
                .OrderBy(a => a.DailyRemittance.RemittanceDate)
                .ToListAsync();

            foreach (var a in allocs)
            {
                if (!allocsByPay.TryGetValue(a.PaymentId, out var list))
                {
                    list = [];
                    allocsByPay[a.PaymentId] = list;
                }
                var paidOnDate = DateOnly.FromDateTime(a.Payment.PaymentDate);
                var settledDate = DateOnly.FromDateTime(a.DailyRemittance.RemittanceDate);
                string allocType = a.VehiclePrepaymentId.HasValue
                    ? "2120 Prepayment"
                    : (settledDate < paidOnDate ? "Arrears (FIFO)" : "Daily Remittance");
                list.Add(new StatementLineAllocationChipDto(
                    a.Id,
                    paidOnDate,
                    settledDate,
                    a.AllocatedAmount,
                    a.Status.ToString(),
                    allocType
                ));
            }
        }

        var lineIds = lines.Select(l => l.Id).Where(id => id > 0).Distinct().ToList();
        var linkedItemsByLine = new Dictionary<int, List<LinkedLedgerItemDto>>();
        if (lineIds.Count > 0)
        {
            var linkedExpenses = await _dbContext.Expenses
                .AsNoTracking()
                .Where(e => e.LinkedBankStatementLineId.HasValue && lineIds.Contains(e.LinkedBankStatementLineId.Value))
                .ToListAsync();
            foreach (var e in linkedExpenses)
            {
                int lid = e.LinkedBankStatementLineId!.Value;
                if (!linkedItemsByLine.TryGetValue(lid, out var lst))
                {
                    lst = [];
                    linkedItemsByLine[lid] = lst;
                }
                lst.Add(new LinkedLedgerItemDto("Expense", e.Id, DateOnly.FromDateTime(e.ExpenseDate), e.Amount, e.Description, e.BankReference ?? e.Reference));
            }

            var linkedMaints = await _dbContext.MaintenanceRecords
                .AsNoTracking()
                .Where(m => m.LinkedBankStatementLineId.HasValue && lineIds.Contains(m.LinkedBankStatementLineId.Value))
                .ToListAsync();
            foreach (var m in linkedMaints)
            {
                int lid = m.LinkedBankStatementLineId!.Value;
                if (!linkedItemsByLine.TryGetValue(lid, out var lst))
                {
                    lst = [];
                    linkedItemsByLine[lid] = lst;
                }
                lst.Add(new LinkedLedgerItemDto("Maintenance", m.Id, DateOnly.FromDateTime(m.ServiceDate), m.Cost, m.Description, m.BankReference ?? m.InvoiceNumber));
            }
        }

        return [.. lines.Select(l =>
        {
            List<StatementLineAllocationChipDto> chips = l.LinkedPaymentId.HasValue && allocsByPay.TryGetValue(l.LinkedPaymentId.Value, out var ch)
                ? ch
                : [];
            List<LinkedLedgerItemDto> linkedItems = linkedItemsByLine.TryGetValue(l.Id, out var li) ? li : [];

            DateOnly? paidOn = chips.Count > 0 ? chips[0].PaidOn : (l.LinkedPaymentId.HasValue ? l.TransactionDate : null);
            string appliedToSummary;
            if (l.MatchStatus == StatementLineMatchStatus.Adjusted)
            {
                appliedToSummary = string.IsNullOrWhiteSpace(l.AppliedSummary) ? "Adjusted" : l.AppliedSummary;
            }
            else if (l.MatchStatus == StatementLineMatchStatus.PendingMatch)
            {
                appliedToSummary = !string.IsNullOrWhiteSpace(l.MatchWarning)
                    ? $"Conflict · {l.MatchWarning}"
                    : (l.MatchedDriver != null
                        ? $"Pending Match · Suggested: {l.MatchedDriver.FullName}"
                        : "Pending Match");
            }
            else if (l.MatchStatus == StatementLineMatchStatus.UnallocatedInflow || l.MatchStatus == StatementLineMatchStatus.Unmatched)
            {
                appliedToSummary = l.Direction == StatementLineDirection.Credit ? "Unallocated Inflow" : "Unmatched Debit";
            }
            else if (l.MatchStatus == StatementLineMatchStatus.CarryForward)
            {
                appliedToSummary = !string.IsNullOrWhiteSpace(l.ExclusionReason) ? $"Carry-Forward: {l.ExclusionReason}" : "Carry-Forward";
            }
            else if (l.MatchStatus == StatementLineMatchStatus.Ignored)
            {
                appliedToSummary = !string.IsNullOrWhiteSpace(l.ExclusionReason) ? $"Excluded: {l.ExclusionReason}" : "Excluded";
            }
            else if (l.MatchStatus == StatementLineMatchStatus.Reversed)
            {
                appliedToSummary = "Reversed";
            }
            else if (chips.Count > 1)
            {
                var first = chips.Min(c => c.SettledForDate);
                var last = chips.Max(c => c.SettledForDate);
                appliedToSummary = $"{first:MMM d}–{last:MMM d} ({chips.Count} days)";
            }
            else if (chips.Count == 1)
            {
                appliedToSummary = $"{chips[0].SettledForDate:MMM d, yyyy} ({chips[0].AllocationType})";
            }
            else
            {
                appliedToSummary = string.IsNullOrWhiteSpace(l.AppliedSummary) ? l.MatchStatus.ToString() : l.AppliedSummary;
            }

            return new BankStatementLineDto(
                Id: l.Id,
                ImportId: l.ImportId,
                BankAccountId: l.BankAccountId,
                TransactionDate: l.TransactionDate,
                ValueDate: l.ValueDate,
                Reference: l.Reference,
                Description: l.Description,
                CounterpartyName: l.CounterpartyName,
                Direction: l.Direction.ToString(),
                AmountKes: l.AmountKes,
                RunningBalanceKes: l.RunningBalanceKes,
                MatchStatus: l.MatchStatus.ToString(),
                MatchedDriverId: l.MatchedDriverId,
                MatchedDriverName: l.MatchedDriver?.FullName,
                MatchedVehicleId: l.MatchedVehicleId,
                MatchedVehicleReg: l.MatchedVehicle?.RegistrationNumber,
                LinkedPaymentId: l.LinkedPaymentId,
                LinkedExpenseId: l.LinkedExpenseId,
                AppliedSummary: l.AppliedSummary,
                Allocations: chips,
                PaidOn: paidOn,
                AppliedToSummary: appliedToSummary,
                TransactionType: l.TransactionType,
                NormalizedReference: l.NormalizedReference,
                LinkedMaintenanceRecordId: l.LinkedMaintenanceRecordId,
                LinkedJournalEntryId: l.LinkedJournalEntryId,
                HintVehicleReg: l.HintVehicleReg,
                HintCategory: l.HintCategory,
                MatchWarning: l.MatchWarning,
                ExclusionReason: l.ExclusionReason,
                IsAdjustment: l.IsAdjustment,
                LinkedItems: linkedItems
            );
        })];
    }

    private async Task<BankStatementLineDto?> MapSingleLineDtoAsync(int lineId)
    {
        var line = await _dbContext.BankStatementLines
            .AsNoTracking()
            .Include(l => l.MatchedDriver)
            .Include(l => l.MatchedVehicle)
            .FirstOrDefaultAsync(l => l.Id == lineId);
        if (line == null) return null;
        return (await MapLineDtosAsync([line])).FirstOrDefault();
    }

    private async Task<MonthlyReconciliationSummaryDto> ComputeMonthlySummaryAsync(
        int acctId,
        string acctName,
        int year,
        int month,
        decimal? openingOverride,
        decimal? closingOverride,
        decimal depositsInTransit = 0m,
        decimal outstandingWithdrawals = 0m)
    {
        var rangeStart = new DateOnly(year, month, 1);
        var rangeEnd = new DateOnly(year, month, DateTime.DaysInMonth(year, month));

        var lines = await _dbContext.BankStatementLines
            .AsNoTracking()
            .Include(l => l.LinkedExpense)
            .Where(l => l.BankAccountId == acctId && l.TransactionDate >= rangeStart && l.TransactionDate <= rangeEnd)
            .OrderBy(l => l.TransactionDate)
            .ThenBy(l => l.Id)
            .ToListAsync();

        var existingRec = await _dbContext.MonthlyBankReconciliations
            .AsNoTracking()
            .FirstOrDefaultAsync(r => r.BankAccountId == acctId && r.Year == year && r.Month == month);

        var imports = await _dbContext.BankStatementImports
            .AsNoTracking()
            .Where(i => i.BankAccountId == acctId && i.DateRangeStart <= rangeEnd && i.DateRangeEnd >= rangeStart)
            .OrderBy(i => i.DateRangeStart)
            .ToListAsync();

        decimal openingBal = openingOverride
            ?? existingRec?.StatementOpeningBalanceKes
            ?? imports.FirstOrDefault(i => i.OpeningBalanceKes.HasValue)?.OpeningBalanceKes
            ?? (lines.FirstOrDefault(l => l.RunningBalanceKes.HasValue) is { } firstBal
                ? (firstBal.Direction == StatementLineDirection.Credit ? firstBal.RunningBalanceKes!.Value - firstBal.AmountKes : firstBal.RunningBalanceKes!.Value + firstBal.AmountKes)
                : 0m);

        decimal closingBal = closingOverride
            ?? existingRec?.StatementClosingBalanceKes
            ?? imports.LastOrDefault(i => i.ClosingBalanceKes.HasValue)?.ClosingBalanceKes
            ?? lines.LastOrDefault(l => l.RunningBalanceKes.HasValue)?.RunningBalanceKes
            ?? openingBal;

        static bool IsAccounted(BankStatementLine l) => l.MatchStatus is StatementLineMatchStatus.AutoMatched
            or StatementLineMatchStatus.ManuallyAllocated
            or StatementLineMatchStatus.Adjusted
            or StatementLineMatchStatus.CarryForward
            or StatementLineMatchStatus.Ignored;

        decimal matchedCredits = lines.Where(l => l.Direction == StatementLineDirection.Credit && IsAccounted(l)).Sum(l => l.AmountKes);
        decimal matchedDebits = lines.Where(l => l.Direction == StatementLineDirection.Debit && IsAccounted(l)).Sum(l => l.AmountKes);
        decimal expectedClosing = Math.Round(openingBal + matchedCredits - matchedDebits, 2, MidpointRounding.AwayFromZero);
        // Proper Bank Timing Formula: Statement Closing + Deposits in Transit - Outstanding Withdrawals = Adjusted GL Book Balance
        decimal adjustedBankClosing = Math.Round(closingBal + depositsInTransit - outstandingWithdrawals, 2, MidpointRounding.AwayFromZero);
        decimal difference = Math.Round(expectedClosing - adjustedBankClosing, 2, MidpointRounding.AwayFromZero);

        static bool IsUnresolved(BankStatementLine l) => l.MatchStatus is StatementLineMatchStatus.Unmatched or StatementLineMatchStatus.PendingMatch or StatementLineMatchStatus.UnallocatedInflow;
        var unmatchedCredits = lines.Where(l => l.Direction == StatementLineDirection.Credit && IsUnresolved(l)).ToList();
        var unmatchedDebits = lines.Where(l => l.Direction == StatementLineDirection.Debit && IsUnresolved(l)).ToList();
        decimal bankCharges = lines
            .Where(l => l.Direction == StatementLineDirection.Debit && l.LinkedExpense?.Category == ExpenseCategory.BankAndMobileMoneyFees)
            .Sum(l => l.AmountKes);

        var blockers = new List<string>();
        if (lines.Count == 0) blockers.Add("No bank statement lines imported for this month.");
        if (unmatchedCredits.Count > 0) blockers.Add($"{unmatchedCredits.Count} unmatched credit line(s) totaling KES {unmatchedCredits.Sum(x => x.AmountKes):N2}.");
        if (unmatchedDebits.Count > 0) blockers.Add($"{unmatchedDebits.Count} unmatched debit line(s) totaling KES {unmatchedDebits.Sum(x => x.AmountKes):N2}.");
        if (difference != 0m) blockers.Add($"Closing balance variance of KES {difference:N2} (Expected KES {expectedClosing:N2} vs Statement KES {closingBal:N2}).");

        return new MonthlyReconciliationSummaryDto(
            BankAccountId: acctId,
            BankAccountName: acctName,
            Year: year,
            Month: month,
            StatementOpeningBalanceKes: openingBal,
            TotalMatchedCreditsKes: matchedCredits,
            TotalMatchedDebitsKes: matchedDebits,
            ExpectedClosingBalanceKes: expectedClosing,
            StatementClosingBalanceKes: closingBal,
            DifferenceKes: difference,
            IsBalanced: difference == 0m && lines.Count > 0,
            UnmatchedCreditsCount: unmatchedCredits.Count,
            UnmatchedCreditsKes: unmatchedCredits.Sum(x => x.AmountKes),
            UnmatchedDebitsCount: unmatchedDebits.Count,
            UnmatchedDebitsKes: unmatchedDebits.Sum(x => x.AmountKes),
            UnallocatedInflowsKes: unmatchedCredits.Sum(x => x.AmountKes),
            TotalBankChargesKes: bankCharges,
            IsConfirmedReconciled: existingRec?.IsReconciled == true,
            ConfirmedByUserName: existingRec?.ConfirmedByUserName,
            ConfirmedAtUtc: existingRec?.ConfirmedAtUtc,
            CanConfirm: blockers.Count == 0,
            Blockers: blockers
        );
    }

    public async Task<Result<ReconciliationSummaryResponseDto>> GetReconciliationSummaryAsync(
        int? bankAccountId,
        string mode,
        DateOnly? date,
        string? month,
        DateOnly? startDate,
        DateOnly? endDate,
        decimal? openingBalanceOverride = null,
        decimal? closingBalanceOverride = null)
    {
        var (acctId, _, acctName, allAccounts) = await ResolveBankAccountAsync(bankAccountId);
        var todayEat = DateOnly.FromDateTime(BusinessTime.GetCurrentBusinessDateEat());
        string normMode = (mode ?? "daily").Trim().ToLowerInvariant();

        DateOnly rangeStart;
        DateOnly rangeEnd;
        MonthlyReconciliationSummaryDto? monthlySummary = null;

        if (normMode == "monthly")
        {
            int yr = todayEat.Year;
            int mo = todayEat.Month;
            if (!string.IsNullOrWhiteSpace(month) && month.Length >= 7 && int.TryParse(month.AsSpan(0, 4), out var py) && int.TryParse(month.AsSpan(5, 2), out var pm) && pm >= 1 && pm <= 12)
            {
                yr = py;
                mo = pm;
            }
            rangeStart = new DateOnly(yr, mo, 1);
            rangeEnd = new DateOnly(yr, mo, DateTime.DaysInMonth(yr, mo));
            monthlySummary = await ComputeMonthlySummaryAsync(acctId, acctName, yr, mo, openingBalanceOverride, closingBalanceOverride);
        }
        else if (normMode == "custom" && startDate.HasValue && endDate.HasValue)
        {
            rangeStart = startDate.Value;
            rangeEnd = endDate.Value >= startDate.Value ? endDate.Value : startDate.Value;
        }
        else
        {
            normMode = "daily";
            var d = date ?? todayEat;
            rangeStart = d;
            rangeEnd = d;
        }

        var lines = await _dbContext.BankStatementLines
            .AsNoTracking()
            .Include(l => l.MatchedDriver)
            .Include(l => l.MatchedVehicle)
            .Where(l => l.BankAccountId == acctId && l.TransactionDate >= rangeStart && l.TransactionDate <= rangeEnd)
            .OrderByDescending(l => l.TransactionDate)
            .ThenByDescending(l => l.Id)
            .ToListAsync();

        var mapped = await MapLineDtosAsync(lines);

        // Also include live BankTransactions (webhooks / manual Cash & M-Pesa receipts / bank feed)
        // in the same date range so reconciled payments and unmatched deposits appear in the unified table.
        var rangeStartDt = rangeStart.ToDateTime(TimeOnly.MinValue);
        var rangeEndDtExclusive = rangeEnd.AddDays(1).ToDateTime(TimeOnly.MinValue);
        var linkedPaymentIds = new HashSet<int>(lines.Where(l => l.LinkedPaymentId.HasValue).Select(l => l.LinkedPaymentId!.Value));
        var linkedRefs = new HashSet<string>(lines.Where(l => !string.IsNullOrWhiteSpace(l.Reference)).Select(l => l.Reference!.Trim()), StringComparer.OrdinalIgnoreCase);

        var bankTxs = await _dbContext.BankTransactions
            .AsNoTracking()
            .Include(b => b.Payment)
                .ThenInclude(p => p!.Driver)
            .Include(b => b.Payment)
                .ThenInclude(p => p!.Vehicle)
            .Where(b => b.TransactionDate >= rangeStartDt && b.TransactionDate < rangeEndDtExclusive)
            .OrderByDescending(b => b.TransactionDate)
            .ThenByDescending(b => b.Id)
            .ToListAsync();

        var extraBankTxs = bankTxs.Where(b =>
            (!b.PaymentId.HasValue || !linkedPaymentIds.Contains(b.PaymentId.Value)) &&
            (string.IsNullOrWhiteSpace(b.ExternalTransactionReference) || !linkedRefs.Contains(b.ExternalTransactionReference.Trim()))
        ).ToList();

        if (extraBankTxs.Count > 0)
        {
            var txPayIds = extraBankTxs.Where(b => b.PaymentId.HasValue).Select(b => b.PaymentId!.Value).Distinct().ToList();
            var txAllocsByPay = new Dictionary<int, List<StatementLineAllocationChipDto>>();
            if (txPayIds.Count > 0)
            {
                var txAllocs = await _dbContext.PaymentAllocations
                    .AsNoTracking()
                    .Include(a => a.Payment)
                    .Include(a => a.DailyRemittance)
                    .Where(a => txPayIds.Contains(a.PaymentId))
                    .OrderBy(a => a.DailyRemittance.RemittanceDate)
                    .ToListAsync();

                foreach (var a in txAllocs)
                {
                    if (!txAllocsByPay.TryGetValue(a.PaymentId, out var list))
                    {
                        list = [];
                        txAllocsByPay[a.PaymentId] = list;
                    }
                    var paidOnDate = DateOnly.FromDateTime(a.Payment.PaymentDate);
                    var settledDate = DateOnly.FromDateTime(a.DailyRemittance.RemittanceDate);
                    string allocType = a.VehiclePrepaymentId.HasValue
                        ? "2120 Prepayment"
                        : (settledDate < paidOnDate ? "Arrears (FIFO)" : "Daily Remittance");
                    list.Add(new StatementLineAllocationChipDto(a.Id, paidOnDate, settledDate, a.AllocatedAmount, a.Status.ToString(), allocType));
                }
            }

            foreach (var bt in extraBankTxs)
            {
                var txDateOnly = DateOnly.FromDateTime(bt.TransactionDate);
                List<StatementLineAllocationChipDto> chips = bt.PaymentId.HasValue && txAllocsByPay.TryGetValue(bt.PaymentId.Value, out var cList)
                    ? cList
                    : [];

                string matchStatus = bt.Status switch
                {
                    BankTransactionStatus.Reversed => "Reversed",
                    BankTransactionStatus.Ignored => "Ignored",
                    BankTransactionStatus.AutoReconciled => "AutoMatched",
                    BankTransactionStatus.Confirmed or BankTransactionStatus.ManuallyReconciled => "ManuallyAllocated",
                    _ => bt.PaymentId.HasValue ? "ManuallyAllocated" : "Unmatched"
                };

                string appliedTo;
                if (matchStatus == "Reversed") appliedTo = "Reversed";
                else if (matchStatus == "Ignored") appliedTo = "Ignored";
                else if (matchStatus == "Unmatched") appliedTo = "Unallocated Inflow";
                else if (chips.Count > 1) appliedTo = $"{chips.Min(c => c.SettledForDate):MMM d}–{chips.Max(c => c.SettledForDate):MMM d} ({chips.Count} days)";
                else if (chips.Count == 1) appliedTo = $"{chips[0].SettledForDate:MMM d, yyyy} ({chips[0].AllocationType})";
                else appliedTo = bt.Payment?.Vehicle != null ? $"Credited to {bt.Payment.Vehicle.RegistrationNumber}" : "Reconciled";

                mapped.Add(new BankStatementLineDto(
                    Id: -bt.Id,
                    ImportId: 0,
                    BankAccountId: acctId,
                    TransactionDate: txDateOnly,
                    ValueDate: null,
                    Reference: bt.ExternalTransactionReference,
                    Description: $"{bt.BankName} • {bt.DepositorName}".Trim(' ', '•'),
                    CounterpartyName: bt.DepositorName,
                    Direction: "Credit",
                    AmountKes: bt.Amount,
                    RunningBalanceKes: null,
                    MatchStatus: matchStatus,
                    MatchedDriverId: bt.Payment?.DriverId,
                    MatchedDriverName: bt.Payment?.Driver?.FullName,
                    MatchedVehicleId: bt.Payment?.VehicleId,
                    MatchedVehicleReg: bt.Payment?.Vehicle?.RegistrationNumber,
                    LinkedPaymentId: bt.PaymentId,
                    LinkedExpenseId: null,
                    AppliedSummary: appliedTo,
                    Allocations: chips,
                    PaidOn: bt.PaymentId.HasValue ? txDateOnly : null,
                    AppliedToSummary: appliedTo
                ));
            }

            mapped = [.. mapped.OrderByDescending(x => x.TransactionDate).ThenByDescending(x => Math.Abs(x.Id))];
        }

        int unmatchedCount = mapped.Count(l => l.MatchStatus == "Unmatched");
        decimal unallocInflows = mapped
            .Where(l => l.Direction == "Credit" && l.MatchStatus == "Unmatched")
            .Sum(l => l.AmountKes);

        return Result<ReconciliationSummaryResponseDto>.Success(new ReconciliationSummaryResponseDto(
            Mode: normMode,
            BankAccountId: acctId,
            BankAccountName: acctName,
            RangeStart: rangeStart,
            RangeEnd: rangeEnd,
            Lines: mapped,
            UnmatchedCount: unmatchedCount,
            UnallocatedInflowsKes: unallocInflows,
            MonthlySummary: monthlySummary,
            BankAccounts: allAccounts
        ));
    }

    public async Task<Result<MonthlyReconciliationSummaryDto>> ConfirmMonthlyReconciliationAsync(
        ConfirmMonthlyReconciliationRequestDto request,
        string actorUserId,
        string actorUserName)
    {
        if (request.Month < 1 || request.Month > 12 || request.Year < 2000)
            return Result<MonthlyReconciliationSummaryDto>.Failure("Valid year and month are required.");

        var (acctId, _, acctName, _) = await ResolveBankAccountAsync(request.BankAccountId);
        var summary = await ComputeMonthlySummaryAsync(
            acctId, acctName, request.Year, request.Month,
            request.OpeningBalanceKes, request.ClosingBalanceKes,
            request.DepositsInTransitKes ?? 0m, request.OutstandingWithdrawalsKes ?? 0m);

        if (!summary.CanConfirm)
            return Result<MonthlyReconciliationSummaryDto>.Failure("Cannot confirm monthly reconciliation: " + string.Join(" ", summary.Blockers));

        string actor = string.IsNullOrWhiteSpace(actorUserName) ? "Owner" : actorUserName.Trim();
        var nowUtc = DateTime.UtcNow;
        var nowEat = nowUtc.AddHours(3);

        var rec = await _dbContext.MonthlyBankReconciliations
            .FirstOrDefaultAsync(r => r.BankAccountId == acctId && r.Year == request.Year && r.Month == request.Month);
        if (rec == null)
        {
            rec = new MonthlyBankReconciliation
            {
                BankAccountId = acctId,
                BankAccountName = acctName,
                Year = request.Year,
                Month = request.Month
            };
            _dbContext.MonthlyBankReconciliations.Add(rec);
        }

        rec.StatementOpeningBalanceKes = summary.StatementOpeningBalanceKes;
        rec.TotalMatchedCreditsKes = summary.TotalMatchedCreditsKes;
        rec.TotalMatchedDebitsKes = summary.TotalMatchedDebitsKes;
        rec.ExpectedClosingBalanceKes = summary.ExpectedClosingBalanceKes;
        rec.StatementClosingBalanceKes = summary.StatementClosingBalanceKes;
        rec.DifferenceKes = summary.DifferenceKes;
        rec.IsReconciled = true;
        rec.StatementImportId = request.StatementId ?? rec.StatementImportId;
        rec.ConfirmedByUserId = string.IsNullOrWhiteSpace(actorUserId) ? actor : actorUserId;
        rec.ConfirmedByUserName = actor;
        rec.ConfirmedAtUtc = nowUtc;
        rec.Notes = request.Notes?.Trim();
        rec.UpdatedAt = nowUtc;

        // Also lock the associated statement import(s) for this account & month
        var monthStart = new DateOnly(request.Year, request.Month, 1);
        var monthEnd = new DateOnly(request.Year, request.Month, DateTime.DaysInMonth(request.Year, request.Month));
        var matchingImports = await _dbContext.BankStatementImports
            .Where(i => i.BankAccountId == acctId &&
                ((request.StatementId.HasValue && i.Id == request.StatementId.Value) ||
                 (i.StatementYear == request.Year && i.StatementMonth == request.Month) ||
                 (i.DateRangeStart <= monthEnd && i.DateRangeEnd >= monthStart)))
            .ToListAsync();

        foreach (var imp in matchingImports)
        {
            imp.Status = "Finalized";
            imp.FinalizedAtUtc = nowUtc;
            imp.FinalizedByUserId = rec.ConfirmedByUserId;
            imp.FinalizedByUserName = actor;
            imp.LastSavedAtUtc = nowUtc;
            imp.UpdatedAt = nowUtc;
            rec.StatementImportId ??= imp.Id;
        }

        await _dbContext.SaveChangesAsync();

        await _auditService.LogAsync(
            action: "BankStatementFinalized",
            entity: "BankStatementImport",
            entityId: (rec.StatementImportId ?? rec.Id).ToString(),
            oldValue: $"Status=InProgress, Month={request.Year:0000}-{request.Month:00}",
            newValue: $"Status=Finalized, Opening={rec.StatementOpeningBalanceKes:N2}, Credits={rec.TotalMatchedCreditsKes:N2}, Debits={rec.TotalMatchedDebitsKes:N2}, Closing={rec.StatementClosingBalanceKes:N2}, Diff=0.00",
            description: $"[Financial & Accounting] Bank statement finalized for {acctName} ({request.Year:0000}-{request.Month:00}) by {actor} at {nowEat:yyyy-MM-dd HH:mm} EAT.",
            performedBy: actor);

        await _auditService.LogAsync(
            action: "MonthlyReconciliationCompleted",
            entity: "MonthlyBankReconciliation",
            entityId: rec.Id.ToString(),
            oldValue: $"Month={request.Year:0000}-{request.Month:00}, IsReconciled=false",
            newValue: $"Month={request.Year:0000}-{request.Month:00}, Opening={rec.StatementOpeningBalanceKes:N2}, Credits={rec.TotalMatchedCreditsKes:N2}, Debits={rec.TotalMatchedDebitsKes:N2}, Closing={rec.StatementClosingBalanceKes:N2}, Diff=0.00",
            description: $"[Financial & Accounting] Monthly bank reconciliation confirmed for {acctName} ({request.Year:0000}-{request.Month:00}) by {actor} at {nowEat:yyyy-MM-dd HH:mm} EAT.",
            performedBy: actor);

        var refreshed = await ComputeMonthlySummaryAsync(acctId, acctName, request.Year, request.Month, rec.StatementOpeningBalanceKes, rec.StatementClosingBalanceKes);
        return Result<MonthlyReconciliationSummaryDto>.Success(refreshed);
    }

    // =========================================================================
    // Period / Finalization Lock Guard (409 Conflict Enforcement)
    // =========================================================================

    private async Task<string?> EnsureLineMutableAsync(BankStatementLine line, string operation, string actorUserName)
    {
        string actor = string.IsNullOrWhiteSpace(actorUserName) ? "Owner" : actorUserName.Trim();
        var import = await _dbContext.BankStatementImports.AsNoTracking().FirstOrDefaultAsync(i => i.Id == line.ImportId);
        if (import != null && string.Equals(import.Status, "Finalized", StringComparison.OrdinalIgnoreCase))
        {
            await LogBlockedMutationAsync("BankStatementImport", import.Id.ToString(), operation, "Statement is finalized and read-only.", actor);
            return $"CONFLICT:Statement #{import.Id} ({import.FileName}) is finalized and read-only. Post corrections via Owner Reversal in an open period.";
        }

        bool monthLocked = await _dbContext.MonthlyBankReconciliations
            .AsNoTracking()
            .AnyAsync(r => r.BankAccountId == line.BankAccountId
                        && r.Year == line.TransactionDate.Year
                        && r.Month == line.TransactionDate.Month
                        && r.IsReconciled);
        if (monthLocked)
        {
            await LogBlockedMutationAsync("MonthlyBankReconciliation", $"{line.BankAccountId}:{line.TransactionDate:yyyy-MM}", operation, "Monthly reconciliation is finalized.", actor);
            return $"CONFLICT:Monthly reconciliation for {line.TransactionDate:yyyy-MM} is finalized and locked. Post corrections in the current open EAT period.";
        }

        var postingDt = line.TransactionDate.ToDateTime(TimeOnly.MinValue);
        bool postingClosed = await _dbContext.AccountingPeriods
            .AsNoTracking()
            .AnyAsync(p => p.Status == AccountingPeriodStatus.Closed && p.StartDate <= postingDt && p.EndDate >= postingDt);
        if (postingClosed)
        {
            await LogBlockedMutationAsync("BankStatementLine", line.Id.ToString(), operation, $"Accounting period for posting date {line.TransactionDate:yyyy-MM-dd} is closed.", actor);
            return $"CONFLICT:Accounting period covering posting date {line.TransactionDate:yyyy-MM-dd} is closed. Post corrections in the current open EAT period.";
        }

        return null;
    }

    private async Task<DateTime> ResolveOpenPostingDateAsync(DateOnly preferredDate)
    {
        var dt = preferredDate.ToDateTime(TimeOnly.MinValue);
        bool isClosed = await _dbContext.AccountingPeriods
            .AsNoTracking()
            .AnyAsync(p => p.Status == AccountingPeriodStatus.Closed && p.StartDate <= dt && p.EndDate >= dt);
        return isClosed ? BusinessTime.GetCurrentBusinessDateEat().Date : dt;
    }

    private async Task LogBlockedMutationAsync(string entity, string entityId, string operation, string reason, string actor)
    {
        var nowEat = DateTime.UtcNow.AddHours(3);
        await _auditService.LogAsync(
            action: "ReconciliationMutationBlocked",
            entity: entity,
            entityId: entityId,
            oldValue: $"Operation={operation}",
            newValue: $"Blocked=409Conflict, Reason={reason}",
            description: $"[Financial & Accounting] Blocked attempted '{operation}' on locked {entity} #{entityId} by {actor} at {nowEat:yyyy-MM-dd HH:mm} EAT: {reason}",
            performedBy: actor);
    }

    private async Task TouchStatementSavedAsync(int importId)
    {
        var imp = await _dbContext.BankStatementImports.FirstOrDefaultAsync(i => i.Id == importId);
        if (imp != null)
        {
            imp.LastSavedAtUtc = DateTime.UtcNow;
            imp.UpdatedAt = DateTime.UtcNow;
        }
    }

    // =========================================================================
    // 1-to-Many Debit Auto-Match Engine (Normalized Bank Reference + Amount)
    // =========================================================================

    private async Task<AutoMatchPassResultDto> RunDebitAutoMatchCoreAsync(int statementId, string actorUserName)
    {
        string actor = string.IsNullOrWhiteSpace(actorUserName) ? "Owner" : actorUserName.Trim();
        var nowEat = DateTime.UtcNow.AddHours(3);

        var debitLines = await _dbContext.BankStatementLines
            .Where(l => l.ImportId == statementId
                     && l.Direction == StatementLineDirection.Debit
                     && (l.MatchStatus == StatementLineMatchStatus.PendingMatch || l.MatchStatus == StatementLineMatchStatus.Unmatched))
            .OrderBy(l => l.TransactionDate)
            .ThenBy(l => l.Id)
            .ToListAsync();

        var creditLines = await _dbContext.BankStatementLines
            .Where(l => l.ImportId == statementId
                     && l.Direction == StatementLineDirection.Credit
                     && (l.MatchStatus == StatementLineMatchStatus.PendingMatch || l.MatchStatus == StatementLineMatchStatus.Unmatched))
            .OrderBy(l => l.TransactionDate)
            .ThenBy(l => l.Id)
            .ToListAsync();

        if (debitLines.Count == 0 && creditLines.Count == 0)
            return new AutoMatchPassResultDto(statementId, 0, 0, 0, 0, []);

        int singleMatched = 0;
        int splitMatched = 0;
        int conflictsFlagged = 0;
        var messages = new List<string>();

        // Cross-Channel Bridge: auto-link imported credits that already exist in Live Bank Inflows (manual / webhook)
        // using normalized receipt/ref token + exact AmountKes + EAT date tolerance (±2 days) — zero double-counting!
        if (creditLines.Count > 0)
        {
            var minCredDate = creditLines.Min(c => c.TransactionDate).AddDays(-2).ToDateTime(TimeOnly.MinValue);
            var maxCredDate = creditLines.Max(c => c.TransactionDate).AddDays(3).ToDateTime(TimeOnly.MinValue);

            var liveInflows = await _dbContext.BankTransactions
                .AsNoTracking()
                .Include(b => b.Payment)
                .Where(b => b.TransactionDate >= minCredDate
                         && b.TransactionDate < maxCredDate
                         && b.Direction == TransactionDirection.Credit
                         && (b.PaymentId != null || b.Status == BankTransactionStatus.AutoReconciled || b.Status == BankTransactionStatus.Confirmed || b.Status == BankTransactionStatus.ManuallyReconciled))
                .ToListAsync();

            if (liveInflows.Count > 0)
            {
                var alreadyLinkedPayIds = new HashSet<int>(
                    await _dbContext.BankStatementLines
                        .AsNoTracking()
                        .Where(l => l.LinkedPaymentId.HasValue)
                        .Select(l => l.LinkedPaymentId!.Value)
                        .ToListAsync());

                foreach (var cLine in creditLines)
                {
                    var normLineRef = cLine.NormalizedReference ?? NormalizeBankReference(cLine.Reference);
                    var normDesc = NormalizeBankReference(cLine.Description) ?? string.Empty;

                    var matchedLive = liveInflows.FirstOrDefault(b =>
                    {
                        if (b.PaymentId.HasValue && alreadyLinkedPayIds.Contains(b.PaymentId.Value)) return false;
                        if (Math.Abs(b.Amount - cLine.AmountKes) > 0.01m) return false;
                        var bDate = DateOnly.FromDateTime(b.TransactionDate);
                        if (Math.Abs(bDate.DayNumber - cLine.TransactionDate.DayNumber) > 2) return false;

                        var normLiveRef = NormalizeBankReference(b.ExternalTransactionReference);
                        if (string.IsNullOrWhiteSpace(normLiveRef) || normLiveRef.Length < 4) return false;
                        return (!string.IsNullOrWhiteSpace(normLineRef) && string.Equals(normLineRef, normLiveRef, StringComparison.OrdinalIgnoreCase))
                            || normDesc.Contains(normLiveRef, StringComparison.OrdinalIgnoreCase);
                    });

                    if (matchedLive != null)
                    {
                        cLine.LinkedPaymentId = matchedLive.PaymentId;
                        cLine.MatchedDriverId = matchedLive.Payment?.DriverId ?? cLine.MatchedDriverId;
                        cLine.MatchedVehicleId = matchedLive.Payment?.VehicleId ?? cLine.MatchedVehicleId;
                        cLine.MatchStatus = StatementLineMatchStatus.AutoMatched;
                        cLine.MatchConfidence = 100m;
                        cLine.MatchWarning = null;
                        cLine.AppliedSummary = $"Matched (Already Booked · Live Ref {matchedLive.ExternalTransactionReference})";
                        cLine.UpdatedAt = DateTime.UtcNow;
                        if (matchedLive.PaymentId.HasValue) alreadyLinkedPayIds.Add(matchedLive.PaymentId.Value);
                        singleMatched++;
                        messages.Add($"Credit #{cLine.Id} ({cLine.Reference}): auto-linked to existing Live Inflow ({matchedLive.ExternalTransactionReference}) with zero double-counting.");

                        await _auditService.LogAsync(
                            action: "BankLineAutoMatched",
                            entity: "BankStatementLine",
                            entityId: cLine.Id.ToString(),
                            oldValue: "MatchStatus=PendingMatch",
                            newValue: $"MatchStatus=AutoMatched, LiveBankTxId={matchedLive.Id}, PaymentId={matchedLive.PaymentId}, AlreadyBooked=true",
                            description: $"[Financial & Accounting] Cross-channel bridge auto-linked statement credit #{cLine.Id} (KES {cLine.AmountKes:N2}) to existing Live Bank Inflow #{matchedLive.Id} ({matchedLive.ExternalTransactionReference}) without creating duplicate revenue.",
                            performedBy: actor);
                    }
                }
            }
        }

        // Load unlinked active expenses & standalone maintenance records (avoid double-counting maintenance that already posted an Expense)
        var unlinkedExpenses = await _dbContext.Expenses
            .Where(e => e.Status == ExpenseStatus.Active && e.LinkedBankStatementLineId == null)
            .ToListAsync();

        var unlinkedMaints = await _dbContext.MaintenanceRecords
            .Where(m => m.LinkedBankStatementLineId == null && m.ExpenseId == null && m.Cost > 0m)
            .ToListAsync();

        // Group candidate non-fee debit lines by normalized reference to detect ambiguous multi-line conflicts
        var nonFeeDebitsByRef = debitLines
            .Where(l => !IsFeeOrTaxRow(l.TransactionType, l.Description) && !string.IsNullOrWhiteSpace(l.NormalizedReference))
            .GroupBy(l => l.NormalizedReference!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        foreach (var line in debitLines)
        {
            if (IsFeeOrTaxRow(line.TransactionType, line.Description))
            {
                // Keep fee/excise rows eligible for Adjustment even when their narrative repeats a parent FTC... reference
                continue;
            }

            var normRef = line.NormalizedReference ?? NormalizeBankReference(line.Reference);
            if (string.IsNullOrWhiteSpace(normRef)) continue;
            line.NormalizedReference = normRef;

            var candExpenses = unlinkedExpenses
                .Where(e => e.LinkedBankStatementLineId == null
                         && (!e.BankAccountId.HasValue || e.BankAccountId.Value == line.BankAccountId)
                         && string.Equals(e.NormalizedBankReference ?? NormalizeBankReference(e.BankReference ?? e.Reference), normRef, StringComparison.OrdinalIgnoreCase))
                .ToList();

            var candMaints = unlinkedMaints
                .Where(m => m.LinkedBankStatementLineId == null
                         && (!m.BankAccountId.HasValue || m.BankAccountId.Value == line.BankAccountId)
                         && string.Equals(m.NormalizedBankReference ?? NormalizeBankReference(m.BankReference ?? m.InvoiceNumber), normRef, StringComparison.OrdinalIgnoreCase))
                .ToList();

            int totalCandCount = candExpenses.Count + candMaints.Count;
            if (totalCandCount == 0) continue;

            // Check if multiple non-fee bank debit lines share this exact reference (ambiguous)
            if (nonFeeDebitsByRef.TryGetValue(normRef, out var siblingLines) && siblingLines.Count > 1)
            {
                // Only auto-match if there is a unique 1-to-1 exact amount match among candidates
                var exactExp = candExpenses.Where(e => e.Amount == line.AmountKes).ToList();
                var exactMnt = candMaints.Where(m => m.Cost == line.AmountKes).ToList();
                if (exactExp.Count + exactMnt.Count != 1)
                {
                    line.MatchWarning = $"Ambiguous ref {line.Reference}: {siblingLines.Count} bank lines share this reference — match manually.";
                    conflictsFlagged++;
                    messages.Add($"Line #{line.Id} ({line.Reference}): ambiguous multi-line reference conflict.");
                    continue;
                }
                candExpenses = exactExp;
                candMaints = exactMnt;
                totalCandCount = 1;
            }

            decimal totalCandSum = Math.Round(candExpenses.Sum(e => e.Amount) + candMaints.Sum(m => m.Cost), 2, MidpointRounding.AwayFromZero);

            if (totalCandCount == 1 && totalCandSum == line.AmountKes)
            {
                if (candExpenses.Count == 1)
                {
                    var exp = candExpenses[0];
                    exp.LinkedBankStatementLineId = line.Id;
                    line.LinkedExpenseId = exp.Id;
                    line.MatchedVehicleId = exp.VehicleId;
                    line.AppliedSummary = $"Auto-matched Expense #{exp.Id} ({exp.Category})";
                }
                else
                {
                    var mnt = candMaints[0];
                    mnt.LinkedBankStatementLineId = line.Id;
                    line.LinkedMaintenanceRecordId = mnt.Id;
                    line.MatchedVehicleId = mnt.VehicleId;
                    line.AppliedSummary = $"Auto-matched Maintenance #{mnt.Id} ({mnt.MaintenanceType})";
                }

                line.MatchStatus = StatementLineMatchStatus.AutoMatched;
                line.MatchConfidence = 100m;
                line.MatchWarning = null;
                line.UpdatedAt = DateTime.UtcNow;
                singleMatched++;
                messages.Add($"Line #{line.Id} ({line.Reference}): exact auto-match (KES {line.AmountKes:N2}).");

                await _auditService.LogAsync(
                    action: "BankLineAutoMatched",
                    entity: "BankStatementLine",
                    entityId: line.Id.ToString(),
                    oldValue: "MatchStatus=PendingMatch",
                    newValue: $"MatchStatus=AutoMatched, Ref={normRef}, Amount={line.AmountKes:N2}, {line.AppliedSummary}",
                    description: $"[Financial & Accounting] Bank debit #{line.Id} (Ref {line.Reference}, KES {line.AmountKes:N2}) auto-matched by {actor} at {nowEat:yyyy-MM-dd HH:mm} EAT: {line.AppliedSummary}.",
                    performedBy: actor);
            }
            else if (totalCandCount > 1 && totalCandSum == line.AmountKes)
            {
                // 1-to-Many split match!
                foreach (var exp in candExpenses) exp.LinkedBankStatementLineId = line.Id;
                foreach (var mnt in candMaints) mnt.LinkedBankStatementLineId = line.Id;

                line.LinkedExpenseId = candExpenses.FirstOrDefault()?.Id;
                line.LinkedMaintenanceRecordId = candMaints.FirstOrDefault()?.Id;
                line.MatchedVehicleId = candExpenses.FirstOrDefault(e => e.VehicleId.HasValue)?.VehicleId
                    ?? candMaints.FirstOrDefault()?.VehicleId;
                line.MatchStatus = StatementLineMatchStatus.AutoMatched;
                line.MatchConfidence = 100m;
                line.MatchWarning = null;
                line.AppliedSummary = $"Auto-matched 1-to-Many ({totalCandCount} items · Ref {line.Reference})";
                line.UpdatedAt = DateTime.UtcNow;
                splitMatched++;
                messages.Add($"Line #{line.Id} ({line.Reference}): 1-to-Many split match ({totalCandCount} items totaling KES {line.AmountKes:N2}).");

                await _auditService.LogAsync(
                    action: "BankLineAutoMatched",
                    entity: "BankStatementLine",
                    entityId: line.Id.ToString(),
                    oldValue: "MatchStatus=PendingMatch",
                    newValue: $"MatchStatus=AutoMatched, SplitCount={totalCandCount}, Ref={normRef}, Amount={line.AmountKes:N2}",
                    description: $"[Financial & Accounting] Bank debit #{line.Id} (Ref {line.Reference}, KES {line.AmountKes:N2}) auto-matched 1-to-Many ({totalCandCount} expenses/maintenance items) at {nowEat:yyyy-MM-dd HH:mm} EAT.",
                    performedBy: actor);
            }
            else
            {
                // Reference matched but amount differs -> keep PendingMatch with warning
                line.MatchWarning = $"Ref {line.Reference} matches {totalCandCount} record(s) totaling KES {totalCandSum:N2} vs bank KES {line.AmountKes:N2} (variance KES {line.AmountKes - totalCandSum:N2}).";
                line.UpdatedAt = DateTime.UtcNow;
                conflictsFlagged++;
                messages.Add($"Line #{line.Id} ({line.Reference}): amount mismatch ({totalCandSum:N2} vs {line.AmountKes:N2}).");
            }
        }

        if (singleMatched > 0 || splitMatched > 0 || conflictsFlagged > 0)
        {
            await TouchStatementSavedAsync(statementId);
            await _dbContext.SaveChangesAsync();
        }

        int remaining = await _dbContext.BankStatementLines
            .CountAsync(l => l.ImportId == statementId
                          && (l.MatchStatus == StatementLineMatchStatus.PendingMatch || l.MatchStatus == StatementLineMatchStatus.Unmatched));

        return new AutoMatchPassResultDto(statementId, singleMatched, splitMatched, conflictsFlagged, remaining, messages);
    }

    public async Task<Result<AutoMatchPassResultDto>> RunAutoMatchPassAsync(int statementId, string actorUserName)
    {
        var import = await _dbContext.BankStatementImports.AsNoTracking().FirstOrDefaultAsync(i => i.Id == statementId);
        if (import == null) return Result<AutoMatchPassResultDto>.Failure($"Statement #{statementId} not found.");
        if (string.Equals(import.Status, "Finalized", StringComparison.OrdinalIgnoreCase))
        {
            await LogBlockedMutationAsync("BankStatementImport", statementId.ToString(), "auto-match", "Statement is finalized.", actorUserName);
            return Result<AutoMatchPassResultDto>.Failure($"CONFLICT:Statement #{statementId} is finalized and read-only.");
        }

        var result = await RunDebitAutoMatchCoreAsync(statementId, actorUserName);
        return Result<AutoMatchPassResultDto>.Success(result);
    }

    // =========================================================================
    // Manual Ledger Linking, Unmatch, & Adjustments
    // =========================================================================

    public async Task<Result<BankStatementLineDto>> LinkLineToLedgerAsync(
        int lineId,
        LinkStatementLineToLedgerRequestDto request,
        string actorUserName)
    {
        var line = await _dbContext.BankStatementLines.FirstOrDefaultAsync(l => l.Id == lineId);
        if (line == null) return Result<BankStatementLineDto>.Failure($"Statement line #{lineId} not found.");
        var lockErr = await EnsureLineMutableAsync(line, "link to ledger", actorUserName);
        if (lockErr != null) return Result<BankStatementLineDto>.Failure(lockErr);

        string actor = string.IsNullOrWhiteSpace(actorUserName) ? "Owner" : actorUserName.Trim();
        var expIds = request.ExpenseIds?.Distinct().ToList() ?? [];
        var mntIds = request.MaintenanceRecordIds?.Distinct().ToList() ?? [];

        if (expIds.Count == 0 && mntIds.Count == 0 && !request.JournalEntryId.HasValue && !request.BusinessLoanId.HasValue && !request.DriverLoanId.HasValue)
            return Result<BankStatementLineDto>.Failure("Select at least one Expense, Maintenance record, Loan, or Journal Entry to link.");

        if (request.BusinessLoanId.HasValue || request.DriverLoanId.HasValue)
        {
            var prevSt = line.MatchStatus;
            string loanLabel = request.BusinessLoanId.HasValue
                ? $"Matched Business Loan #{request.BusinessLoanId.Value} (2310/1310)"
                : $"Matched Driver Loan #{request.DriverLoanId!.Value} (1130)";
            line.MatchStatus = StatementLineMatchStatus.ManuallyAllocated;
            line.MatchWarning = null;
            line.ExclusionReason = null;
            line.IsAdjustment = false;
            line.AppliedSummary = loanLabel;
            line.Notes = request.Notes?.Trim() ?? loanLabel;
            line.UpdatedAt = DateTime.UtcNow;
            await TouchStatementSavedAsync(line.ImportId);
            await _dbContext.SaveChangesAsync();

            await _auditService.LogAsync(
                action: "BankLineMatched",
                entity: "BankStatementLine",
                entityId: line.Id.ToString(),
                oldValue: $"MatchStatus={prevSt}",
                newValue: $"MatchStatus=ManuallyAllocated, {loanLabel}",
                description: $"[Financial & Accounting] Bank line #{line.Id} (KES {line.AmountKes:N2}) linked to {loanLabel} by {actor}.",
                performedBy: actor);

            var loanDto = await MapSingleLineDtoAsync(line.Id);
            return Result<BankStatementLineDto>.Success(loanDto!);
        }

        var expenses = expIds.Count > 0
            ? await _dbContext.Expenses.Where(e => expIds.Contains(e.Id) && e.Status == ExpenseStatus.Active).ToListAsync()
            : [];
        var maints = mntIds.Count > 0
            ? await _dbContext.MaintenanceRecords.Where(m => mntIds.Contains(m.Id)).ToListAsync()
            : [];

        if (!request.AllowPartialSettlement && expenses.Any(e => e.LinkedBankStatementLineId.HasValue && e.LinkedBankStatementLineId != line.Id))
            return Result<BankStatementLineDto>.Failure("One or more selected expenses are already linked to another bank statement line.");
        if (maints.Any(m => m.LinkedBankStatementLineId.HasValue && m.LinkedBankStatementLineId != line.Id))
            return Result<BankStatementLineDto>.Failure("One or more selected maintenance records are already linked to another bank statement line.");

        decimal selectedSum = Math.Round(expenses.Sum(e => e.Amount) + maints.Sum(m => m.Cost), 2, MidpointRounding.AwayFromZero);
        decimal? remainingPayable = null;

        if (request.AllowPartialSettlement && expenses.Count == 1 && maints.Count == 0)
        {
            // Many-to-1 partial settlement against a single large Credit Expense / Payable
            var targetExp = expenses[0];
            decimal alreadySettled = await _dbContext.BankStatementLines
                .AsNoTracking()
                .Where(l => l.Id != line.Id
                         && l.LinkedExpenseId == targetExp.Id
                         && (l.MatchStatus == StatementLineMatchStatus.AutoMatched || l.MatchStatus == StatementLineMatchStatus.ManuallyAllocated))
                .SumAsync(l => l.AmountKes);
            decimal newTotalSettled = Math.Round(alreadySettled + line.AmountKes, 2, MidpointRounding.AwayFromZero);
            if (newTotalSettled > targetExp.Amount + 0.01m)
                return Result<BankStatementLineDto>.Failure($"Partial payments totaling KES {newTotalSettled:N2} would exceed Expense #{targetExp.Id} amount KES {targetExp.Amount:N2}.");
            remainingPayable = Math.Max(0m, Math.Round(targetExp.Amount - newTotalSettled, 2, MidpointRounding.AwayFromZero));
        }
        else if ((expenses.Count > 0 || maints.Count > 0) && Math.Abs(selectedSum - line.AmountKes) > 0.01m)
        {
            return Result<BankStatementLineDto>.Failure(
                $"Selected ledger items total KES {selectedSum:N2}, which does not equal the bank line amount KES {line.AmountKes:N2}. Select all split items, enable Partial Settlement for payables, or use Adjustment for the difference.");
        }

        var prevStatus = line.MatchStatus;
        if (!request.AllowPartialSettlement)
        {
            foreach (var e in expenses) e.LinkedBankStatementLineId = line.Id;
        }
        else if (remainingPayable == 0m && expenses.Count == 1)
        {
            expenses[0].LinkedBankStatementLineId = line.Id;
        }
        foreach (var m in maints) m.LinkedBankStatementLineId = line.Id;

        line.LinkedExpenseId = expenses.FirstOrDefault()?.Id ?? line.LinkedExpenseId;
        line.LinkedMaintenanceRecordId = maints.FirstOrDefault()?.Id ?? line.LinkedMaintenanceRecordId;
        line.LinkedJournalEntryId = request.JournalEntryId ?? line.LinkedJournalEntryId;
        line.MatchedVehicleId = expenses.FirstOrDefault(e => e.VehicleId.HasValue)?.VehicleId
            ?? maints.FirstOrDefault()?.VehicleId
            ?? line.MatchedVehicleId;
        line.MatchStatus = StatementLineMatchStatus.ManuallyAllocated;
        line.MatchWarning = null;
        line.ExclusionReason = null;
        line.IsAdjustment = false;
        int totalLinked = expenses.Count + maints.Count + (request.JournalEntryId.HasValue ? 1 : 0);
        line.AppliedSummary = remainingPayable.HasValue
            ? $"Partial Settlement Expense #{expenses[0].Id} (Remaining Payable: KES {remainingPayable.Value:N2})"
            : totalLinked > 1
                ? $"Matched to {totalLinked} ledger items"
                : expenses.Count == 1
                    ? $"Matched Expense #{expenses[0].Id} ({expenses[0].Category})"
                    : maints.Count == 1
                        ? $"Matched Maintenance #{maints[0].Id}"
                        : $"Matched Journal #{request.JournalEntryId}";
        line.Notes = request.Notes?.Trim() ?? line.Notes;
        line.UpdatedAt = DateTime.UtcNow;

        await TouchStatementSavedAsync(line.ImportId);
        await _dbContext.SaveChangesAsync();

        await _auditService.LogAsync(
            action: "BankLineMatched",
            entity: "BankStatementLine",
            entityId: line.Id.ToString(),
            oldValue: $"MatchStatus={prevStatus}",
            newValue: $"MatchStatus=ManuallyAllocated, ExpenseIds=[{string.Join(",", expIds)}], MaintenanceIds=[{string.Join(",", mntIds)}], JournalId={request.JournalEntryId}",
            description: $"[Financial & Accounting] Bank line #{line.Id} (KES {line.AmountKes:N2}) manually matched by {actor}: {line.AppliedSummary}.",
            performedBy: actor);

        var dto = await MapSingleLineDtoAsync(line.Id);
        return Result<BankStatementLineDto>.Success(dto!);
    }

    public async Task<Result<BankStatementLineDto>> UnmatchLineAsync(
        int lineId,
        string? reason,
        string actorUserName)
    {
        var line = await _dbContext.BankStatementLines.FirstOrDefaultAsync(l => l.Id == lineId);
        if (line == null) return Result<BankStatementLineDto>.Failure($"Statement line #{lineId} not found.");
        var lockErr = await EnsureLineMutableAsync(line, "unmatch statement line", actorUserName);
        if (lockErr != null) return Result<BankStatementLineDto>.Failure(lockErr);

        string actor = string.IsNullOrWhiteSpace(actorUserName) ? "Owner" : actorUserName.Trim();
        var prevStatus = line.MatchStatus;

        // If unmatching a Carry-Forward (GL 2140) line, reverse its 2140 journal so GL 2140 stays reconciled
        if (prevStatus == StatementLineMatchStatus.CarryForward && line.LinkedJournalEntryId.HasValue)
        {
            int priorJeId = line.LinkedJournalEntryId.Value;
            var revRes = await _journalService.ReverseJournalAsync(
                priorJeId,
                $"Unmatched Carry-Forward bank line #{line.Id}",
                $"STMT_CF_UNM:{line.Id}:{priorJeId}",
                actor);
            if (!revRes.IsSuccess)
                return Result<BankStatementLineDto>.Failure($"Could not reverse Carry-Forward GL 2140 journal #{priorJeId}: {revRes.ErrorMessage}");
        }

        // Release 1-to-Many links on Expenses & MaintenanceRecords
        var linkedExps = await _dbContext.Expenses.Where(e => e.LinkedBankStatementLineId == line.Id).ToListAsync();
        foreach (var e in linkedExps) e.LinkedBankStatementLineId = null;

        var linkedMnts = await _dbContext.MaintenanceRecords.Where(m => m.LinkedBankStatementLineId == line.Id).ToListAsync();
        foreach (var m in linkedMnts) m.LinkedBankStatementLineId = null;

        line.MatchStatus = StatementLineMatchStatus.PendingMatch;
        line.LinkedExpenseId = null;
        line.LinkedMaintenanceRecordId = null;
        line.LinkedJournalEntryId = null;
        line.ExclusionReason = null;
        line.IsAdjustment = false;
        line.AppliedSummary = null;
        line.MatchWarning = null;
        line.Notes = string.IsNullOrWhiteSpace(reason) ? line.Notes : $"Unmatched: {reason.Trim()}";
        line.UpdatedAt = DateTime.UtcNow;

        await TouchStatementSavedAsync(line.ImportId);
        await _dbContext.SaveChangesAsync();

        await _auditService.LogAsync(
            action: "BankLineUnmatched",
            entity: "BankStatementLine",
            entityId: line.Id.ToString(),
            oldValue: $"MatchStatus={prevStatus}",
            newValue: $"MatchStatus=PendingMatch, ReleasedExpenses={linkedExps.Count}, ReleasedMaintenance={linkedMnts.Count}",
            description: $"[Financial & Accounting] Bank statement line #{line.Id} unmatched back to Pending Match by {actor}.",
            performedBy: actor);

        var dto = await MapSingleLineDtoAsync(line.Id);
        return Result<BankStatementLineDto>.Success(dto!);
    }

    public async Task<Result<BankStatementLineDto>> CreateAdjustmentForLineAsync(
        int lineId,
        CreateStatementAdjustmentRequestDto request,
        string actorUserName)
    {
        var line = await _dbContext.BankStatementLines.FirstOrDefaultAsync(l => l.Id == lineId);
        if (line == null) return Result<BankStatementLineDto>.Failure($"Statement line #{lineId} not found.");
        var lockErr = await EnsureLineMutableAsync(line, "book statement adjustment", actorUserName);
        if (lockErr != null) return Result<BankStatementLineDto>.Failure(lockErr);
        if (line.MatchStatus is StatementLineMatchStatus.AutoMatched or StatementLineMatchStatus.ManuallyAllocated or StatementLineMatchStatus.Adjusted)
            return Result<BankStatementLineDto>.Failure("Statement line is already matched or adjusted. Unmatch it first if needed.");

        string actor = string.IsNullOrWhiteSpace(actorUserName) ? "Owner" : actorUserName.Trim();
        var acct = await _dbContext.ChartOfAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == line.BankAccountId);
        string payMethod = acct?.Code == "1030" ? "M-Pesa" : "Bank";

        var adjType = (request.AdjustmentType ?? "BankCharges").Trim();
        var scope = string.Equals(request.Scope, "Vehicle", StringComparison.OrdinalIgnoreCase)
            ? ExpenseScope.Vehicle
            : ExpenseScope.FleetGeneral;
        if (scope == ExpenseScope.Vehicle && (!request.VehicleId.HasValue || request.VehicleId.Value <= 0))
            return Result<BankStatementLineDto>.Failure("Select a vehicle for a Vehicle-Specific adjustment.");

        ExpenseCategory category = request.Category ?? adjType switch
        {
            "ExciseDuty" or "BankCharges" or "OnlineAccessFee" => ExpenseCategory.BankAndMobileMoneyFees,
            "VehicleExpense" => ExpenseCategory.Repairs,
            _ => ExpenseCategory.BankAndMobileMoneyFees
        };

        string desc = !string.IsNullOrWhiteSpace(request.Description)
            ? request.Description.Trim()
            : $"{adjType}: {line.Description}";

        var prevStatus = line.MatchStatus;
        if (line.Direction == StatementLineDirection.Debit)
        {
            var expRes = await _expenseService.RecordExpenseAsync(new CreateExpenseDto(
                Scope: scope,
                VehicleId: scope == ExpenseScope.Vehicle ? request.VehicleId : null,
                Category: category,
                Amount: line.AmountKes,
                ExpenseDate: line.TransactionDate.ToDateTime(TimeOnly.MinValue),
                Description: desc.Length > 240 ? desc[..240] : desc,
                PaymentMethod: payMethod,
                Supplier: line.CounterpartyName ?? acct?.Name ?? "Bank",
                Reference: line.Reference ?? $"ADJ-{line.Id}",
                Notes: request.Notes ?? $"Bank statement adjustment ({adjType}) for line #{line.Id}",
                BankReference: line.Reference,
                BankAccountId: line.BankAccountId
            ));

            if (!expRes.IsSuccess || expRes.Value == null)
                return Result<BankStatementLineDto>.Failure(expRes.ErrorMessage ?? "Failed to create adjustment expense.");

            var createdExp = await _dbContext.Expenses.FirstOrDefaultAsync(e => e.Id == expRes.Value.Id);
            if (createdExp != null)
            {
                createdExp.LinkedBankStatementLineId = line.Id;
                createdExp.BankReference = line.Reference;
                createdExp.NormalizedBankReference = line.NormalizedReference;
                createdExp.BankAccountId = line.BankAccountId;
            }
            line.LinkedExpenseId = expRes.Value.Id;
        }

        line.MatchStatus = StatementLineMatchStatus.Adjusted;
        line.IsAdjustment = true;
        line.MatchWarning = null;
        line.ExclusionReason = null;
        line.MatchedVehicleId = scope == ExpenseScope.Vehicle ? request.VehicleId : line.MatchedVehicleId;
        line.AppliedSummary = $"Adjusted ({adjType}) · {category}";
        line.Notes = request.Notes?.Trim() ?? line.Notes;
        line.UpdatedAt = DateTime.UtcNow;

        await TouchStatementSavedAsync(line.ImportId);
        await _dbContext.SaveChangesAsync();

        await _auditService.LogAsync(
            action: "BankLineAdjusted",
            entity: "BankStatementLine",
            entityId: line.Id.ToString(),
            oldValue: $"MatchStatus={prevStatus}",
            newValue: $"MatchStatus=Adjusted, AdjustmentType={adjType}, ExpenseId={line.LinkedExpenseId}, Amount={line.AmountKes:N2}",
            description: $"[Financial & Accounting] Bank statement line #{line.Id} (KES {line.AmountKes:N2}) booked as {adjType} adjustment by {actor}.",
            performedBy: actor);

        var dto = await MapSingleLineDtoAsync(line.Id);
        return Result<BankStatementLineDto>.Success(dto!);
    }

    // =========================================================================
    // Dual-Pane Workspace, Archive History, Snapshot & CSV Export
    // =========================================================================

    public async Task<Result<StatementWorkspaceResponseDto>> GetStatementWorkspaceAsync(
        int statementId,
        string ledgerFilter = "all")
    {
        var import = await _dbContext.BankStatementImports.AsNoTracking().FirstOrDefaultAsync(i => i.Id == statementId);
        if (import == null) return Result<StatementWorkspaceResponseDto>.Failure($"Statement #{statementId} not found.");

        var (_, _, _, allAccounts) = await ResolveBankAccountAsync(import.BankAccountId);
        var lines = await _dbContext.BankStatementLines
            .AsNoTracking()
            .Include(l => l.MatchedDriver)
            .Include(l => l.MatchedVehicle)
            .Where(l => l.ImportId == statementId)
            .OrderBy(l => l.TransactionDate)
            .ThenBy(l => l.Id)
            .ToListAsync();

        var mappedLines = await MapLineDtosAsync(lines);
        var anchor = import.DateRangeEnd ?? import.DateRangeStart ?? DateOnly.FromDateTime(BusinessTime.GetCurrentBusinessDateEat());
        int year = import.StatementYear ?? anchor.Year;
        int month = import.StatementMonth ?? anchor.Month;
        var periodStart = new DateOnly(year, month, 1);
        var periodEnd = new DateOnly(year, month, DateTime.DaysInMonth(year, month));

        var monthlyRec = await _dbContext.MonthlyBankReconciliations
            .AsNoTracking()
            .FirstOrDefaultAsync(r => r.BankAccountId == import.BankAccountId && r.Year == year && r.Month == month);

        bool isFinalized = string.Equals(import.Status, "Finalized", StringComparison.OrdinalIgnoreCase)
            || (monthlyRec?.IsReconciled == true);

        decimal openBal = import.OpeningBalanceKes
            ?? monthlyRec?.StatementOpeningBalanceKes
            ?? (lines.FirstOrDefault(l => l.RunningBalanceKes.HasValue) is { } firstBal
                ? (firstBal.Direction == StatementLineDirection.Credit ? firstBal.RunningBalanceKes!.Value - firstBal.AmountKes : firstBal.RunningBalanceKes!.Value + firstBal.AmountKes)
                : 0m);

        decimal endBal = import.ClosingBalanceKes
            ?? monthlyRec?.StatementClosingBalanceKes
            ?? lines.LastOrDefault(l => l.RunningBalanceKes.HasValue)?.RunningBalanceKes
            ?? openBal;

        static bool IsResolved(BankStatementLine l) => l.MatchStatus is StatementLineMatchStatus.AutoMatched
            or StatementLineMatchStatus.ManuallyAllocated
            or StatementLineMatchStatus.Adjusted
            or StatementLineMatchStatus.CarryForward
            or StatementLineMatchStatus.Ignored;

        decimal clearedCredits = lines.Where(l => l.Direction == StatementLineDirection.Credit && IsResolved(l)).Sum(l => l.AmountKes);
        decimal clearedDebits = lines.Where(l => l.Direction == StatementLineDirection.Debit && IsResolved(l)).Sum(l => l.AmountKes);
        decimal outstandingDeposits = lines.Where(l => l.Direction == StatementLineDirection.Credit && !IsResolved(l)).Sum(l => l.AmountKes);
        decimal outstandingChecks = lines.Where(l => l.Direction == StatementLineDirection.Debit && !IsResolved(l)).Sum(l => l.AmountKes);

        decimal bookBalance = Math.Round(openBal + clearedCredits - clearedDebits, 2, MidpointRounding.AwayFromZero);
        decimal difference = Math.Round(bookBalance - endBal, 2, MidpointRounding.AwayFromZero);

        int resolvedCount = lines.Count(IsResolved);
        int pendingCount = lines.Count - resolvedCount;
        decimal progressPct = lines.Count > 0 ? Math.Round((decimal)resolvedCount * 100m / lines.Count, 1) : 0m;

        var blockers = new List<string>();
        if (lines.Count == 0) blockers.Add("Statement has no imported lines.");
        if (pendingCount > 0) blockers.Add($"{pendingCount} line(s) still pending match or adjustment.");
        if (lines.Any(l => l.MatchStatus == StatementLineMatchStatus.Ignored && string.IsNullOrWhiteSpace(l.ExclusionReason) && string.IsNullOrWhiteSpace(l.Notes)))
            blockers.Add("Every excluded line must have a plain-English reason.");
        if (lines.Any(l => l.MatchStatus == StatementLineMatchStatus.CarryForward && string.IsNullOrWhiteSpace(l.ExclusionReason) && string.IsNullOrWhiteSpace(l.Notes)))
            blockers.Add("Every carry-forward line must have an Owner note.");
        if (difference != 0m) blockers.Add($"Difference must be KES 0.00 to finalize (currently KES {difference:N2}).");

        var chainWarnings = DetectBalanceChainBreaks([.. lines.Select((l, idx) => (idx + 1, l.TransactionDate, l.Direction.ToString(), l.AmountKes, l.RunningBalanceKes))]);

        // Build Right-Pane Ledger Candidates (unlinked Expenses & standalone Maintenance up to periodEnd)
        var periodEndDt = periodEnd.AddDays(1).ToDateTime(TimeOnly.MinValue);
        var periodStartDt = periodStart.ToDateTime(TimeOnly.MinValue);
        var bankRefsInStatement = new HashSet<string>(
            lines.Where(l => !string.IsNullOrWhiteSpace(l.NormalizedReference)).Select(l => l.NormalizedReference!),
            StringComparer.OrdinalIgnoreCase);

        bool loansOnly = string.Equals(ledgerFilter, "loans", StringComparison.OrdinalIgnoreCase);
        var candidates = new List<StatementLedgerCandidateDto>();
        if (!isFinalized)
        {
            if (!loansOnly)
            {
            var candExps = await _dbContext.Expenses
                .AsNoTracking()
                .Where(e => e.Status == ExpenseStatus.Active
                         && e.LinkedBankStatementLineId == null
                         && e.ExpenseDate < periodEndDt
                         && (!e.BankAccountId.HasValue || e.BankAccountId.Value == import.BankAccountId))
                .OrderByDescending(e => e.ExpenseDate)
                .Take(200)
                .ToListAsync();

            foreach (var e in candExps)
            {
                bool isPrior = e.ExpenseDate < periodStartDt;
                if (string.Equals(ledgerFilter, "prior", StringComparison.OrdinalIgnoreCase) && !isPrior) continue;

                var normRef = e.NormalizedBankReference ?? NormalizeBankReference(e.BankReference ?? e.Reference);
                string? conflict = normRef != null && bankRefsInStatement.Contains(normRef)
                    ? $"Ref matches statement ({e.BankReference ?? e.Reference})"
                    : null;

                candidates.Add(new StatementLedgerCandidateDto(
                    CandidateType: "Expense",
                    EntityId: e.Id,
                    JournalEntryId: null,
                    JournalReference: $"EXP-{e.Id}",
                    Date: DateOnly.FromDateTime(e.ExpenseDate),
                    NetAmountKes: -Math.Abs(e.Amount),
                    Description: $"{e.Category} · {e.Description}",
                    BankReference: e.BankReference ?? e.Reference,
                    NormalizedReference: normRef,
                    IsPriorUncleared: isPrior,
                    ConflictHint: conflict
                ));
            }

            var candMaints = await _dbContext.MaintenanceRecords
                .AsNoTracking()
                .Where(m => m.LinkedBankStatementLineId == null
                         && m.ExpenseId == null
                         && m.Cost > 0m
                         && m.ServiceDate < periodEndDt
                         && (!m.BankAccountId.HasValue || m.BankAccountId.Value == import.BankAccountId))
                .OrderByDescending(m => m.ServiceDate)
                .Take(100)
                .ToListAsync();

            foreach (var m in candMaints)
            {
                bool isPrior = m.ServiceDate < periodStartDt;
                if (string.Equals(ledgerFilter, "prior", StringComparison.OrdinalIgnoreCase) && !isPrior) continue;

                var normRef = m.NormalizedBankReference ?? NormalizeBankReference(m.BankReference ?? m.InvoiceNumber);
                string? conflict = normRef != null && bankRefsInStatement.Contains(normRef)
                    ? $"Ref matches statement ({m.BankReference ?? m.InvoiceNumber})"
                    : null;

                candidates.Add(new StatementLedgerCandidateDto(
                    CandidateType: "Maintenance",
                    EntityId: m.Id,
                    JournalEntryId: null,
                    JournalReference: $"MNT-{m.Id}",
                    Date: DateOnly.FromDateTime(m.ServiceDate),
                    NetAmountKes: -Math.Abs(m.Cost),
                    Description: $"{m.MaintenanceType} · {m.Description}",
                    BankReference: m.BankReference ?? m.InvoiceNumber,
                    NormalizedReference: normRef,
                    IsPriorUncleared: isPrior,
                    ConflictHint: conflict
                ));
            }
            }

            // Surface Business Loans (2310/1310) & Driver Loans (1130) for Loan/Advance lines (e.g. Advance to Finsco)
            if (loansOnly || !string.Equals(ledgerFilter, "prior", StringComparison.OrdinalIgnoreCase))
            {
                bool hasLoanHintInStmt = lines.Any(l => l.HintCategory == "LoanAdvance");
                var bizLoans = await _dbContext.BusinessLoans
                    .AsNoTracking()
                    .Where(b => b.Status == LoanStatus.Active && b.OutstandingPrincipal > 0m)
                    .OrderByDescending(b => b.StartDate)
                    .Take(50)
                    .ToListAsync();

                foreach (var b in bizLoans)
                {
                    var normRef = NormalizeBankReference(b.LoanReference);
                    string? hint = hasLoanHintInStmt
                        ? "Business Loan (2310/1310) — candidate for loan/advance line"
                        : null;
                    candidates.Add(new StatementLedgerCandidateDto(
                        CandidateType: "BusinessLoan",
                        EntityId: b.Id,
                        JournalEntryId: null,
                        JournalReference: $"BLN-{b.Id}",
                        Date: DateOnly.FromDateTime(b.StartDate),
                        NetAmountKes: -Math.Abs(b.OutstandingPrincipal),
                        Description: $"Business Loan ({b.LenderName}) · Bal KES {b.OutstandingPrincipal:N2}",
                        BankReference: b.LoanReference,
                        NormalizedReference: normRef,
                        IsPriorUncleared: b.StartDate < periodStartDt,
                        ConflictHint: hint
                    ));
                }

                var drvLoans = await _dbContext.DriverLoans
                    .AsNoTracking()
                    .Include(d => d.Driver)
                    .Where(d => d.Status == LoanStatus.Active && d.OutstandingPrincipal > 0m)
                    .OrderByDescending(d => d.DisbursementDate)
                    .Take(50)
                    .ToListAsync();

                foreach (var d in drvLoans)
                {
                    var normRef = NormalizeBankReference(d.LoanReference);
                    candidates.Add(new StatementLedgerCandidateDto(
                        CandidateType: "DriverLoan",
                        EntityId: d.Id,
                        JournalEntryId: null,
                        JournalReference: $"DLN-{d.Id}",
                        Date: DateOnly.FromDateTime(d.DisbursementDate),
                        NetAmountKes: -Math.Abs(d.OutstandingPrincipal),
                        Description: $"Driver Loan 1130 ({d.Driver?.FullName ?? $"Driver #{d.DriverId}"}) · Bal KES {d.OutstandingPrincipal:N2}",
                        BankReference: d.LoanReference,
                        NormalizedReference: normRef,
                        IsPriorUncleared: d.DisbursementDate < periodStartDt,
                        ConflictHint: hasLoanHintInStmt ? "Driver Loan (1130) candidate" : null
                    ));
                }

                // Also include Driver Savings (2130) withdrawals so bank payouts match cleanly
                var savingsWithdrawals = await _dbContext.DriverSavingsTransactions
                    .AsNoTracking()
                    .Include(s => s.Driver)
                    .Where(s => !s.IsReversed && s.MovementType == DriverSavingsMovementType.Withdrawal && s.TransactionDate < periodEndDt)
                    .OrderByDescending(s => s.TransactionDate)
                    .Take(50)
                    .ToListAsync();

                foreach (var sw in savingsWithdrawals)
                {
                    candidates.Add(new StatementLedgerCandidateDto(
                        CandidateType: "DriverSavingsWithdrawal",
                        EntityId: sw.Id,
                        JournalEntryId: sw.JournalEntryId,
                        JournalReference: $"SAV-{sw.Id}",
                        Date: DateOnly.FromDateTime(sw.TransactionDate),
                        NetAmountKes: -Math.Abs(sw.Amount),
                        Description: $"Driver Savings 2130 Payout ({sw.Driver?.FullName ?? $"Driver #{sw.DriverId}"})",
                        BankReference: sw.Reference,
                        NormalizedReference: NormalizeBankReference(sw.Reference),
                        IsPriorUncleared: sw.TransactionDate < periodStartDt,
                        ConflictHint: "Driver Savings (2130) withdrawal"
                    ));
                }
            }
        }

        // Auto-detect self-reversing failed transfer pairs (unresolved Debit + Credit sharing same NormalizedReference & exact AmountKes)
        var selfReversingPairs = new List<SelfReversingPairSuggestionDto>();
        if (!isFinalized)
        {
            var unresolvedDebits = lines.Where(l => l.Direction == StatementLineDirection.Debit && !IsResolved(l) && !string.IsNullOrWhiteSpace(l.NormalizedReference)).ToList();
            var unresolvedCredits = lines.Where(l => l.Direction == StatementLineDirection.Credit && !IsResolved(l) && !string.IsNullOrWhiteSpace(l.NormalizedReference)).ToList();
            var usedCreditIds = new HashSet<int>();
            foreach (var dLine in unresolvedDebits)
            {
                var cMatch = unresolvedCredits.FirstOrDefault(c =>
                    !usedCreditIds.Contains(c.Id)
                    && string.Equals(c.NormalizedReference, dLine.NormalizedReference, StringComparison.OrdinalIgnoreCase)
                    && Math.Abs(c.AmountKes - dLine.AmountKes) < 0.01m);
                if (cMatch != null)
                {
                    usedCreditIds.Add(cMatch.Id);
                    selfReversingPairs.Add(new SelfReversingPairSuggestionDto(
                        dLine.Id, cMatch.Id, dLine.Reference ?? dLine.NormalizedReference!, dLine.AmountKes, dLine.TransactionDate, dLine.Description));
                }
            }
        }

        return Result<StatementWorkspaceResponseDto>.Success(new StatementWorkspaceResponseDto(
            StatementId: import.Id,
            BankAccountId: import.BankAccountId,
            BankAccountName: import.BankAccountName,
            Currency: "KES",
            Period: $"{year:0000}-{month:00}",
            Year: year,
            Month: month,
            FileName: import.FileName,
            Status: isFinalized ? "Finalized" : "InProgress",
            IsReadOnly: isFinalized,
            UploadedAtUtc: import.UploadedAtUtc,
            LastSavedAtUtc: import.LastSavedAtUtc ?? import.UploadedAtUtc,
            FinalizedAtUtc: import.FinalizedAtUtc ?? monthlyRec?.ConfirmedAtUtc,
            FinalizedByUserName: import.FinalizedByUserName ?? monthlyRec?.ConfirmedByUserName,
            StatementOpeningKes: openBal,
            StatementEndingKes: endBal,
            BookBalanceKes: bookBalance,
            OutstandingDepositsKes: outstandingDeposits,
            OutstandingChecksKes: outstandingChecks,
            DifferenceKes: difference,
            ProgressPct: progressPct,
            TotalLinesCount: lines.Count,
            ResolvedLinesCount: resolvedCount,
            PendingLinesCount: pendingCount,
            CanFinalize: !isFinalized && blockers.Count == 0,
            Blockers: blockers,
            BankLines: mappedLines,
            LedgerCandidates: candidates,
            BankAccounts: allAccounts,
            BalanceChainWarnings: chainWarnings,
            SelfReversingPairs: selfReversingPairs
        ));
    }

    public async Task<Result<StatementWorkspaceResponseDto>> GetStatementSnapshotAsync(int statementId)
    {
        return await GetStatementWorkspaceAsync(statementId, "all");
    }

    public async Task<Result<IReadOnlyList<ReconciliationHistoryItemDto>>> GetReconciliationHistoryAsync(
        int? bankAccountId = null,
        int? year = null)
    {
        var query = _dbContext.BankStatementImports
            .AsNoTracking()
            .Include(i => i.Lines)
            .AsQueryable();

        if (bankAccountId.HasValue && bankAccountId.Value > 0)
            query = query.Where(i => i.BankAccountId == bankAccountId.Value);
        if (year.HasValue && year.Value >= 2000)
            query = query.Where(i => (i.StatementYear ?? (i.DateRangeEnd.HasValue ? i.DateRangeEnd.Value.Year : i.UploadedAtUtc.Year)) == year.Value);

        var imports = await query
            .OrderByDescending(i => i.UploadedAtUtc)
            .Take(100)
            .ToListAsync();

        var monthlyMap = (await _dbContext.MonthlyBankReconciliations.AsNoTracking().ToListAsync())
            .ToDictionary(r => (r.BankAccountId, r.Year, r.Month));

        var items = new List<ReconciliationHistoryItemDto>();
        foreach (var imp in imports)
        {
            var anchor = imp.DateRangeEnd ?? imp.DateRangeStart ?? DateOnly.FromDateTime(imp.UploadedAtUtc.AddHours(3));
            int yr = imp.StatementYear ?? anchor.Year;
            int mo = imp.StatementMonth ?? anchor.Month;
            monthlyMap.TryGetValue((imp.BankAccountId, yr, mo), out var mRec);

            bool isFinal = string.Equals(imp.Status, "Finalized", StringComparison.OrdinalIgnoreCase) || (mRec?.IsReconciled == true);
            var lines = imp.Lines.ToList();
            static bool IsRes(BankStatementLine l) => l.MatchStatus is StatementLineMatchStatus.AutoMatched or StatementLineMatchStatus.ManuallyAllocated or StatementLineMatchStatus.Adjusted or StatementLineMatchStatus.CarryForward or StatementLineMatchStatus.Ignored;

            decimal openBal = imp.OpeningBalanceKes ?? mRec?.StatementOpeningBalanceKes ?? 0m;
            decimal endBal = imp.ClosingBalanceKes ?? mRec?.StatementClosingBalanceKes ?? openBal;
            decimal cr = lines.Where(l => l.Direction == StatementLineDirection.Credit && IsRes(l)).Sum(l => l.AmountKes);
            decimal dr = lines.Where(l => l.Direction == StatementLineDirection.Debit && IsRes(l)).Sum(l => l.AmountKes);
            decimal bookBal = Math.Round(openBal + cr - dr, 2, MidpointRounding.AwayFromZero);
            decimal diff = Math.Round(bookBal - endBal, 2, MidpointRounding.AwayFromZero);

            items.Add(new ReconciliationHistoryItemDto(
                StatementId: imp.Id,
                BankAccountId: imp.BankAccountId,
                BankAccountName: imp.BankAccountName,
                Year: yr,
                Month: mo,
                Period: $"{yr:0000}-{mo:00}",
                FileName: imp.FileName,
                Status: isFinal ? "Finalized" : "InProgress",
                IsReconciled: isFinal,
                StatementOpeningKes: openBal,
                StatementEndingKes: endBal,
                BookBalanceKes: bookBal,
                DifferenceKes: diff,
                TotalLinesCount: lines.Count,
                MatchedCount: lines.Count(l => l.MatchStatus is StatementLineMatchStatus.AutoMatched or StatementLineMatchStatus.ManuallyAllocated),
                AdjustedCount: lines.Count(l => l.MatchStatus == StatementLineMatchStatus.Adjusted),
                ExcludedCount: lines.Count(l => l.MatchStatus == StatementLineMatchStatus.Ignored),
                FinalizedByUserName: imp.FinalizedByUserName ?? mRec?.ConfirmedByUserName,
                FinalizedAtUtc: imp.FinalizedAtUtc ?? mRec?.ConfirmedAtUtc,
                UploadedAtUtc: imp.UploadedAtUtc
            ));
        }

        return Result<IReadOnlyList<ReconciliationHistoryItemDto>>.Success(items);
    }

    public async Task<Result<(string FileName, byte[] Content)>> ExportStatementCsvAsync(int statementId)
    {
        var wsRes = await GetStatementWorkspaceAsync(statementId, "all");
        if (!wsRes.IsSuccess || wsRes.Value == null)
            return Result<(string, byte[])>.Failure(wsRes.ErrorMessage ?? "Statement not found.");

        var ws = wsRes.Value;
        static string CsvEsc(string? s) => "\"" + (s ?? string.Empty).Replace("\"", "\"\"") + "\"";

        var sb = new StringBuilder();
        sb.AppendLine($"Statement,{CsvEsc(ws.FileName)},Account,{CsvEsc(ws.BankAccountName)},Period,{ws.Period},Status,{ws.Status}");
        sb.AppendLine($"Opening (KES),{ws.StatementOpeningKes:F2},Ending (KES),{ws.StatementEndingKes:F2},Book Balance (KES),{ws.BookBalanceKes:F2},Difference (KES),{ws.DifferenceKes:F2}");
        sb.AppendLine();
        sb.AppendLine("Posting Date,Value Date,Bank Reference,Transaction Type,Transaction Details,Debit Amount,Credit Amount,Running Balance,Status,Applied / Linked Summary,Exclusion Reason");

        foreach (var l in ws.BankLines)
        {
            string debit = l.Direction == "Debit" ? l.AmountKes.ToString("F2", CultureInfo.InvariantCulture) : "";
            string credit = l.Direction == "Credit" ? l.AmountKes.ToString("F2", CultureInfo.InvariantCulture) : "";
            string bal = l.RunningBalanceKes.HasValue ? l.RunningBalanceKes.Value.ToString("F2", CultureInfo.InvariantCulture) : "";
            sb.AppendLine(string.Join(",",
                l.TransactionDate.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture),
                l.ValueDate?.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) ?? "",
                CsvEsc(l.Reference),
                CsvEsc(l.TransactionType),
                CsvEsc(l.Description),
                debit,
                credit,
                bal,
                CsvEsc(l.MatchStatus),
                CsvEsc(l.AppliedToSummary ?? l.AppliedSummary),
                CsvEsc(l.ExclusionReason)));
        }

        string safeName = $"FleetLedger_Reconciliation_{ws.Period}_Stmt{ws.StatementId}.csv";
        return Result<(string, byte[])>.Success((safeName, Encoding.UTF8.GetBytes(sb.ToString())));
    }

    public async Task<IReadOnlyList<BankReferenceMatchHintDto>> FindStagedDebitHintsByBankReferenceAsync(
        string? bankReference,
        decimal amountKes,
        int? bankAccountId = null)
    {
        var normRef = NormalizeBankReference(bankReference);
        if (string.IsNullOrWhiteSpace(normRef)) return [];

        var lines = await _dbContext.BankStatementLines
            .AsNoTracking()
            .Where(l => l.Direction == StatementLineDirection.Debit
                     && l.NormalizedReference == normRef
                     && (!bankAccountId.HasValue || l.BankAccountId == bankAccountId.Value))
            .OrderByDescending(l => l.TransactionDate)
            .Take(10)
            .ToListAsync();

        return [.. lines.Select(l =>
        {
            bool alreadyMatched = l.MatchStatus is StatementLineMatchStatus.AutoMatched or StatementLineMatchStatus.ManuallyAllocated or StatementLineMatchStatus.Adjusted;
            bool amtMatch = Math.Abs(l.AmountKes - amountKes) < 0.01m;
            string msg = alreadyMatched
                ? $"Bank line #{l.Id} ({l.Reference}, KES {l.AmountKes:N2}) is already {l.MatchStatus}."
                : amtMatch
                    ? $"Matches staged bank debit #{l.Id} ({l.TransactionDate:yyyy-MM-dd}, KES {l.AmountKes:N2}). Run Auto-match to link."
                    : $"Ref {l.Reference} matches staged bank debit #{l.Id} (KES {l.AmountKes:N2}) — amount differs by KES {l.AmountKes - amountKes:N2}.";
            return new BankReferenceMatchHintDto(l.Id, l.TransactionDate, l.AmountKes, l.Reference ?? normRef, l.Description, amtMatch && !alreadyMatched, msg);
        })];
    }

    // =========================================================================
    // Addendum: Internal Transfers, Self-Reversing Pairs, Create-from-Bank, Split Loan
    // =========================================================================

    public async Task<Result<BankStatementLineDto>> PostInternalTransferAsync(
        int lineId,
        InternalTransferRequestDto request,
        string actorUserName)
    {
        var line = await _dbContext.BankStatementLines.FirstOrDefaultAsync(l => l.Id == lineId);
        if (line == null) return Result<BankStatementLineDto>.Failure($"Statement line #{lineId} not found.");
        var lockErr = await EnsureLineMutableAsync(line, "post internal transfer", actorUserName);
        if (lockErr != null) return Result<BankStatementLineDto>.Failure(lockErr);

        string targetCode = (request.CounterpartyAccountCode ?? string.Empty).Trim();
        if (targetCode is not (AccountingCodes.CashOnHand or AccountingCodes.BankAccount or AccountingCodes.MpesaClearing))
            return Result<BankStatementLineDto>.Failure("Counterparty account must be Cash (1010), Bank (1020), or M-Pesa (1030).");

        var bankAcct = await _dbContext.ChartOfAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == line.BankAccountId);
        string bankCode = bankAcct?.Code ?? AccountingCodes.BankAccount;
        if (string.Equals(bankCode, targetCode, StringComparison.OrdinalIgnoreCase))
            return Result<BankStatementLineDto>.Failure("Counterparty account must differ from the statement bank account.");

        string actor = string.IsNullOrWhiteSpace(actorUserName) ? "Owner" : actorUserName.Trim();
        var postDate = await ResolveOpenPostingDateAsync(line.TransactionDate);

        // Debit on bank statement = money leaving bank -> DR targetCode / CR bankCode
        // Credit on bank statement = money entering bank -> DR bankCode / CR targetCode
        string drCode = line.Direction == StatementLineDirection.Debit ? targetCode : bankCode;
        string crCode = line.Direction == StatementLineDirection.Debit ? bankCode : targetCode;

        var jeRes = await _journalService.PostJournalAsync(new PostJournalRequestDto(
            AccountingDate: postDate,
            Description: $"Internal Contra Transfer ({drCode} ← {crCode}): {line.Description}",
            SourceType: AccountingSourceType.Manual,
            SourceRecordId: line.Id.ToString(CultureInfo.InvariantCulture),
            Lines:
            [
                new JournalLineInputDto(drCode, line.AmountKes, 0m, Description: $"Internal transfer from {crCode}"),
                new JournalLineInputDto(crCode, 0m, line.AmountKes, Description: $"Internal transfer to {drCode}")
            ],
            IdempotencyKey: $"STMT_CONTRA:{line.Id}"), actor);

        if (!jeRes.IsSuccess || jeRes.Value == null)
            return Result<BankStatementLineDto>.Failure(jeRes.ErrorMessage ?? "Failed to post internal contra transfer.");

        var prevSt = line.MatchStatus;
        line.LinkedJournalEntryId = jeRes.Value.Id;
        line.MatchStatus = StatementLineMatchStatus.ManuallyAllocated;
        line.MatchWarning = null;
        line.ExclusionReason = null;
        line.AppliedSummary = $"Matched (Internal Transfer {bankCode} ↔ {targetCode})";
        line.Notes = request.Notes?.Trim() ?? line.AppliedSummary;
        line.UpdatedAt = DateTime.UtcNow;

        await TouchStatementSavedAsync(line.ImportId);
        await _dbContext.SaveChangesAsync();

        await _auditService.LogAsync(
            action: "BankLineInternalTransfer",
            entity: "BankStatementLine",
            entityId: line.Id.ToString(),
            oldValue: $"MatchStatus={prevSt}",
            newValue: $"MatchStatus=ManuallyAllocated, JournalId={jeRes.Value.Id}, Contra={drCode}/{crCode}, Amount={line.AmountKes:N2}",
            description: $"[Financial & Accounting] Posted internal contra transfer ({drCode} ← {crCode}, KES {line.AmountKes:N2}) for bank line #{line.Id} by {actor}.",
            performedBy: actor);

        var dto = await MapSingleLineDtoAsync(line.Id);
        return Result<BankStatementLineDto>.Success(dto!);
    }

    public async Task<Result<IReadOnlyList<BankStatementLineDto>>> PairSelfReversingLinesAsync(
        PairSelfReversingRequestDto request,
        string actorUserName)
    {
        var debitLine = await _dbContext.BankStatementLines.FirstOrDefaultAsync(l => l.Id == request.DebitLineId);
        var creditLine = await _dbContext.BankStatementLines.FirstOrDefaultAsync(l => l.Id == request.CreditLineId);
        if (debitLine == null || creditLine == null)
            return Result<IReadOnlyList<BankStatementLineDto>>.Failure("Both debit and credit lines must exist to pair.");
        if (debitLine.Direction != StatementLineDirection.Debit || creditLine.Direction != StatementLineDirection.Credit)
            return Result<IReadOnlyList<BankStatementLineDto>>.Failure("Self-reversing pair requires one Debit line and one Credit line.");
        if (Math.Abs(debitLine.AmountKes - creditLine.AmountKes) > 0.01m)
            return Result<IReadOnlyList<BankStatementLineDto>>.Failure("Debit and Credit amounts must match exactly to pair as self-reversing.");

        var lock1 = await EnsureLineMutableAsync(debitLine, "pair self-reversing", actorUserName);
        if (lock1 != null) return Result<IReadOnlyList<BankStatementLineDto>>.Failure(lock1);
        var lock2 = await EnsureLineMutableAsync(creditLine, "pair self-reversing", actorUserName);
        if (lock2 != null) return Result<IReadOnlyList<BankStatementLineDto>>.Failure(lock2);

        string actor = string.IsNullOrWhiteSpace(actorUserName) ? "Owner" : actorUserName.Trim();
        string reasonText = string.IsNullOrWhiteSpace(request.Reason)
            ? $"Bank Reversal Pair: failed transfer & reversal (Ref {debitLine.Reference ?? creditLine.Reference}, KES {debitLine.AmountKes:N2})"
            : $"Bank Reversal Pair: {request.Reason.Trim()}";

        debitLine.MatchStatus = StatementLineMatchStatus.Ignored;
        debitLine.ExclusionReason = reasonText;
        debitLine.AppliedSummary = $"Excluded (Bank Reversal Pair ↔ Line #{creditLine.Id})";
        debitLine.Notes = $"Paired with Credit Line #{creditLine.Id}";
        debitLine.UpdatedAt = DateTime.UtcNow;

        creditLine.MatchStatus = StatementLineMatchStatus.Ignored;
        creditLine.ExclusionReason = reasonText;
        creditLine.AppliedSummary = $"Excluded (Bank Reversal Pair ↔ Line #{debitLine.Id})";
        creditLine.Notes = $"Paired with Debit Line #{debitLine.Id}";
        creditLine.UpdatedAt = DateTime.UtcNow;

        await TouchStatementSavedAsync(debitLine.ImportId);
        await _dbContext.SaveChangesAsync();

        await _auditService.LogAsync(
            action: "BankReversalPairExcluded",
            entity: "BankStatementLine",
            entityId: $"{debitLine.Id},{creditLine.Id}",
            oldValue: "MatchStatus=PendingMatch",
            newValue: $"MatchStatus=Ignored (Bank Reversal Pair), Amount={debitLine.AmountKes:N2}",
            description: $"[Financial & Accounting] Paired self-reversing failed transfer Debit #{debitLine.Id} and Credit #{creditLine.Id} (KES {debitLine.AmountKes:N2}) by {actor}: {reasonText}",
            performedBy: actor);

        var dtos = await MapLineDtosAsync([debitLine, creditLine]);
        return Result<IReadOnlyList<BankStatementLineDto>>.Success(dtos);
    }

    public async Task<Result<BankStatementLineDto>> CreateEntryFromBankLineAsync(
        int lineId,
        CreateFromBankLineRequestDto request,
        string actorUserName)
    {
        var line = await _dbContext.BankStatementLines.FirstOrDefaultAsync(l => l.Id == lineId);
        if (line == null) return Result<BankStatementLineDto>.Failure($"Statement line #{lineId} not found.");
        var lockErr = await EnsureLineMutableAsync(line, "create entry from bank line", actorUserName);
        if (lockErr != null) return Result<BankStatementLineDto>.Failure(lockErr);
        if (line.Direction != StatementLineDirection.Debit)
            return Result<BankStatementLineDto>.Failure("Create Entry from Bank Line applies to Debit (outflow) lines.");

        string actor = string.IsNullOrWhiteSpace(actorUserName) ? "Owner" : actorUserName.Trim();
        var postDate = await ResolveOpenPostingDateAsync(line.TransactionDate);
        var bankAcct = await _dbContext.ChartOfAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == line.BankAccountId);
        string payMethod = bankAcct?.Code == AccountingCodes.MpesaClearing ? "M-Pesa" : "Bank";
        string entryType = (request.EntryType ?? "GeneralOverhead").Trim();
        var prevSt = line.MatchStatus;

        if (entryType is "VehicleExpense" or "GeneralOverhead")
        {
            var scope = entryType == "VehicleExpense" ? ExpenseScope.Vehicle : ExpenseScope.FleetGeneral;
            if (scope == ExpenseScope.Vehicle && (!request.VehicleId.HasValue || request.VehicleId.Value <= 0))
                return Result<BankStatementLineDto>.Failure("Select a vehicle for Vehicle Expense.");

            var cat = request.Category ?? (scope == ExpenseScope.Vehicle ? ExpenseCategory.Repairs : ExpenseCategory.Other);
            var expRes = await _expenseService.RecordExpenseAsync(new CreateExpenseDto(
                Scope: scope,
                VehicleId: scope == ExpenseScope.Vehicle ? request.VehicleId : null,
                Category: cat,
                Amount: line.AmountKes,
                ExpenseDate: postDate,
                Description: string.IsNullOrWhiteSpace(request.Description) ? line.Description : request.Description.Trim(),
                PaymentMethod: payMethod,
                Supplier: line.CounterpartyName,
                Reference: line.Reference ?? $"STMT-{line.Id}",
                Notes: request.Notes ?? $"Created directly from Bank Statement Line #{line.Id}",
                BankReference: line.Reference,
                BankAccountId: line.BankAccountId));

            if (!expRes.IsSuccess || expRes.Value == null)
                return Result<BankStatementLineDto>.Failure(expRes.ErrorMessage ?? "Failed to create expense.");

            var expEntity = await _dbContext.Expenses.FirstOrDefaultAsync(e => e.Id == expRes.Value.Id);
            if (expEntity != null) expEntity.LinkedBankStatementLineId = line.Id;
            line.LinkedExpenseId = expRes.Value.Id;
            line.MatchedVehicleId = scope == ExpenseScope.Vehicle ? request.VehicleId : null;
            line.AppliedSummary = $"Created {cat} Expense #{expRes.Value.Id}";
        }
        else if (entryType == "DriverLoanPayout")
        {
            if (!request.DriverId.HasValue || request.DriverId.Value <= 0)
                return Result<BankStatementLineDto>.Failure("Select a driver for Driver Loan (1130) payout.");
            var loanRes = await _subledgerService.DisburseDriverLoanAsync(new DisburseDriverLoanRequestDto(
                DriverId: request.DriverId.Value,
                PrincipalAmount: line.AmountKes,
                InterestRatePercent: 0m,
                DisbursementDate: postDate,
                PaymentMethod: payMethod,
                Notes: request.Notes ?? $"Disbursed from Bank Statement Line #{line.Id} ({line.Reference})"), actor);
            if (!loanRes.IsSuccess || loanRes.Value == null)
                return Result<BankStatementLineDto>.Failure(loanRes.ErrorMessage ?? "Failed to create Driver Loan payout.");
            line.MatchedDriverId = request.DriverId.Value;
            line.AppliedSummary = $"Created Driver Loan 1130 #{loanRes.Value.Id}";
        }
        else if (entryType == "DriverSavingsPayout")
        {
            if (!request.DriverId.HasValue || request.DriverId.Value <= 0)
                return Result<BankStatementLineDto>.Failure("Select a driver for Driver Savings (2130) payout.");
            var savRes = await _subledgerService.RecordSavingsWithdrawalAsync(new DriverSavingsRequestDto(
                DriverId: request.DriverId.Value,
                Amount: line.AmountKes,
                TransactionDate: postDate,
                PaymentMethod: payMethod,
                Reference: line.Reference ?? $"STMT-{line.Id}",
                Notes: request.Notes ?? $"Paid from Bank Statement Line #{line.Id}"), actor);
            if (!savRes.IsSuccess || savRes.Value == null)
                return Result<BankStatementLineDto>.Failure(savRes.ErrorMessage ?? "Failed to create Driver Savings payout.");
            line.MatchedDriverId = request.DriverId.Value;
            line.AppliedSummary = $"Created Driver Savings 2130 Payout #{savRes.Value.Id}";
        }
        else
        {
            return Result<BankStatementLineDto>.Failure($"Unsupported entry type '{entryType}'.");
        }

        line.MatchStatus = StatementLineMatchStatus.ManuallyAllocated;
        line.MatchWarning = null;
        line.ExclusionReason = null;
        line.UpdatedAt = DateTime.UtcNow;

        await TouchStatementSavedAsync(line.ImportId);
        await _dbContext.SaveChangesAsync();

        await _auditService.LogAsync(
            action: "BankLineEntryCreated",
            entity: "BankStatementLine",
            entityId: line.Id.ToString(),
            oldValue: $"MatchStatus={prevSt}",
            newValue: $"MatchStatus=ManuallyAllocated, EntryType={entryType}, {line.AppliedSummary}",
            description: $"[Financial & Accounting] Created {entryType} directly from bank debit #{line.Id} (KES {line.AmountKes:N2}) by {actor}.",
            performedBy: actor);

        var dto = await MapSingleLineDtoAsync(line.Id);
        return Result<BankStatementLineDto>.Success(dto!);
    }

    public async Task<Result<BankStatementLineDto>> PostSplitLoanRepaymentAsync(
        int lineId,
        SplitLoanRepaymentFromBankDto request,
        string actorUserName)
    {
        var line = await _dbContext.BankStatementLines.FirstOrDefaultAsync(l => l.Id == lineId);
        if (line == null) return Result<BankStatementLineDto>.Failure($"Statement line #{lineId} not found.");
        var lockErr = await EnsureLineMutableAsync(line, "split loan repayment", actorUserName);
        if (lockErr != null) return Result<BankStatementLineDto>.Failure(lockErr);
        if (line.Direction != StatementLineDirection.Debit)
            return Result<BankStatementLineDto>.Failure("Split loan repayment applies to Debit (outflow) lines.");

        decimal principal = Math.Round(Math.Max(0m, request.PrincipalKes), 2, MidpointRounding.AwayFromZero);
        decimal interest = Math.Round(Math.Max(0m, request.InterestKes), 2, MidpointRounding.AwayFromZero);
        decimal fee = Math.Round(Math.Max(0m, request.FeeKes), 2, MidpointRounding.AwayFromZero);
        decimal total = Math.Round(principal + interest + fee, 2, MidpointRounding.AwayFromZero);

        if (Math.Abs(total - line.AmountKes) > 0.01m)
            return Result<BankStatementLineDto>.Failure($"Principal ({principal:N2}) + Interest ({interest:N2}) + Fee ({fee:N2}) = KES {total:N2}, which must equal bank withdrawal KES {line.AmountKes:N2}.");

        var loan = await _dbContext.BusinessLoans.FirstOrDefaultAsync(b => b.Id == request.BusinessLoanId);
        if (loan == null) return Result<BankStatementLineDto>.Failure($"Business Loan #{request.BusinessLoanId} not found.");
        if (principal > loan.OutstandingPrincipal + 0.01m)
            return Result<BankStatementLineDto>.Failure($"Principal payment KES {principal:N2} exceeds outstanding loan balance KES {loan.OutstandingPrincipal:N2}.");

        string actor = string.IsNullOrWhiteSpace(actorUserName) ? "Owner" : actorUserName.Trim();
        var postDate = await ResolveOpenPostingDateAsync(line.TransactionDate);
        var bankAcct = await _dbContext.ChartOfAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == line.BankAccountId);
        string bankCode = bankAcct?.Code ?? AccountingCodes.BankAccount;
        string payMethod = bankCode == AccountingCodes.MpesaClearing ? "M-Pesa" : "Bank";

        var jeLines = new List<JournalLineInputDto>();
        if (principal > 0m)
            jeLines.Add(new JournalLineInputDto(AccountingCodes.BusinessLoansPayable, principal, 0m, Description: $"Business Loan {loan.LoanReference} principal", VehicleId: loan.VehicleId));
        if (interest > 0m)
            jeLines.Add(new JournalLineInputDto(AccountingCodes.LoanInterestExpense, interest, 0m, Description: $"Business Loan {loan.LoanReference} interest", VehicleId: loan.VehicleId));
        if (fee > 0m)
            jeLines.Add(new JournalLineInputDto(AccountingCodes.BankAndMpesaCharges, fee, 0m, Description: $"Loan repayment bank fee ({line.Reference})"));
        jeLines.Add(new JournalLineInputDto(bankCode, 0m, total, Description: $"Bank withdrawal {line.Reference ?? $"STMT-{line.Id}"}"));

        var jeRes = await _journalService.PostJournalAsync(new PostJournalRequestDto(
            AccountingDate: postDate,
            Description: $"Split Business Loan Repayment ({loan.LenderName} · {loan.LoanReference}): Principal {principal:N2}, Interest {interest:N2}, Fee {fee:N2}",
            SourceType: AccountingSourceType.BusinessLoan,
            SourceRecordId: loan.Id.ToString(CultureInfo.InvariantCulture),
            Lines: jeLines,
            IdempotencyKey: $"STMT_BLN_SPLIT:{line.Id}"), actor);

        if (!jeRes.IsSuccess || jeRes.Value == null)
            return Result<BankStatementLineDto>.Failure(jeRes.ErrorMessage ?? "Failed to post split loan repayment journal.");

        loan.OutstandingPrincipal = Math.Max(0m, Math.Round(loan.OutstandingPrincipal - principal, 2, MidpointRounding.AwayFromZero));
        if (loan.OutstandingPrincipal == 0m) loan.Status = LoanStatus.PaidOff;
        loan.UpdatedAt = DateTime.UtcNow;

        _dbContext.BusinessLoanRepayments.Add(new BusinessLoanRepayment
        {
            BusinessLoanId = loan.Id,
            PaymentDate = postDate,
            PrincipalPaid = principal,
            InterestPaid = interest,
            PaymentMethod = payMethod,
            Reference = line.Reference ?? $"STMT-{line.Id}",
            JournalEntryId = jeRes.Value.Id
        });

        var prevSt = line.MatchStatus;
        line.LinkedJournalEntryId = jeRes.Value.Id;
        line.MatchStatus = StatementLineMatchStatus.ManuallyAllocated;
        line.MatchWarning = null;
        line.ExclusionReason = null;
        line.AppliedSummary = $"Loan Split ({loan.LenderName}): Principal {principal:N2} + Interest {interest:N2}" + (fee > 0m ? $" + Fee {fee:N2}" : "");
        line.Notes = request.Notes?.Trim() ?? line.AppliedSummary;
        line.UpdatedAt = DateTime.UtcNow;

        await TouchStatementSavedAsync(line.ImportId);
        await _dbContext.SaveChangesAsync();

        await _auditService.LogAsync(
            action: "BankLineLoanSplitPosted",
            entity: "BankStatementLine",
            entityId: line.Id.ToString(),
            oldValue: $"MatchStatus={prevSt}",
            newValue: $"MatchStatus=ManuallyAllocated, BusinessLoanId={loan.Id}, Principal={principal:N2}, Interest={interest:N2}, Fee={fee:N2}, JournalId={jeRes.Value.Id}",
            description: $"[Financial & Accounting] Posted split Business Loan repayment for {loan.LenderName} ({loan.LoanReference}) from bank line #{line.Id} by {actor}.",
            performedBy: actor);

        var dto = await MapSingleLineDtoAsync(line.Id);
        return Result<BankStatementLineDto>.Success(dto!);
    }

    // =========================================================================
    // Surplus Decision Posting (2120 Prepayment / 1130 Loan / 2130 Savings)
    // =========================================================================

    public async Task<Result<ApplyStatementSurplusResultDto>> ApplySurplusAsync(
        int lineId,
        ApplyStatementSurplusRequestDto request,
        string actorUserName)
    {
        var line = await _dbContext.BankStatementLines.FirstOrDefaultAsync(l => l.Id == lineId);
        if (line == null) return Result<ApplyStatementSurplusResultDto>.Failure($"Statement line #{lineId} not found.");
        var lockErr = await EnsureLineMutableAsync(line, "apply surplus", actorUserName);
        if (lockErr != null) return Result<ApplyStatementSurplusResultDto>.Failure(lockErr);

        if (line.Direction != StatementLineDirection.Credit)
            return Result<ApplyStatementSurplusResultDto>.Failure("Surplus allocation applies only to Credit (inflow) lines.");
        if (!line.LinkedPaymentId.HasValue || !line.MatchedDriverId.HasValue)
            return Result<ApplyStatementSurplusResultDto>.Failure("Allocate the credit line to a driver/vehicle via FIFO before applying remaining surplus.");

        decimal amt = Math.Round(request.AmountKes, 2, MidpointRounding.AwayFromZero);
        if (amt <= 0m) return Result<ApplyStatementSurplusResultDto>.Failure("Surplus amount must be greater than zero.");

        int paymentId = line.LinkedPaymentId.Value;
        int driverId = line.MatchedDriverId.Value;
        string dest = (request.Destination ?? string.Empty).Trim();
        string actor = string.IsNullOrWhiteSpace(actorUserName) ? "Owner" : actorUserName.Trim();
        var postDate = await ResolveOpenPostingDateAsync(line.TransactionDate);
        var nowEat = DateTime.UtcNow.AddHours(3);

        // Compute remaining unallocated surplus on this payment (prevents duplicate/over-posting)
        decimal activeAllocs = await _dbContext.PaymentAllocations
            .AsNoTracking()
            .Where(a => a.PaymentId == paymentId && a.Status == PaymentAllocationStatus.Active)
            .SumAsync(a => a.AllocatedAmount);
        decimal existingPreps = await _dbContext.VehiclePrepayments
            .AsNoTracking()
            .Where(p => p.SourcePaymentId == paymentId)
            .SumAsync(p => p.OriginalAmount - p.ReversedAmount);
        string surplusRefPrefix = $"STMT-SURPLUS-{line.Id}";
        decimal priorLoanRepays = await _dbContext.DriverLoanRepayments
            .AsNoTracking()
            .Where(r => !r.IsReversed && r.Reference == surplusRefPrefix)
            .SumAsync(r => r.PrincipalPaid + r.InterestPaid);
        decimal priorSavings = await _dbContext.DriverSavingsTransactions
            .AsNoTracking()
            .Where(s => !s.IsReversed && s.Reference == surplusRefPrefix && s.MovementType == DriverSavingsMovementType.Contribution)
            .SumAsync(s => s.Amount);

        decimal remainingAvailable = Math.Max(0m, Math.Round(line.AmountKes - activeAllocs - existingPreps - priorLoanRepays - priorSavings, 2, MidpointRounding.AwayFromZero));
        if (remainingAvailable <= 0m)
            return Result<ApplyStatementSurplusResultDto>.Failure("No remaining unallocated surplus is available on this statement line (already applied).");
        if (amt > remainingAvailable + 0.01m)
            return Result<ApplyStatementSurplusResultDto>.Failure($"Requested surplus KES {amt:N2} exceeds remaining unallocated surplus KES {remainingAvailable:N2}.");

        var isRelational = _dbContext.Database.IsRelational();
        var manageTx = isRelational && _dbContext.Database.CurrentTransaction == null;
        using var tx = manageTx ? await _dbContext.Database.BeginTransactionAsync() : null;

        try
        {
            int? createdRecordId;
            string summary;

            if (string.Equals(dest, "Prepayment2120", StringComparison.OrdinalIgnoreCase))
            {
                var prepRes = await _prepaymentService.CreatePrepaymentFromPaymentAsync(new CreatePrepaymentRequestDto(
                    PaymentId: paymentId,
                    Amount: amt,
                    Notes: request.Notes ?? $"Surplus from Bank Statement Line #{line.Id} ({line.Reference})",
                    IdempotencyKey: $"STMT_SURPLUS_2120:{line.Id}"), actor);
                if (!prepRes.IsSuccess || prepRes.Value == null)
                {
                    if (tx != null) await tx.RollbackAsync();
                    return Result<ApplyStatementSurplusResultDto>.Failure(prepRes.ErrorMessage ?? "Failed to create Vehicle Prepayment (2120).");
                }
                createdRecordId = prepRes.Value.Id;
                summary = $"Surplus KES {amt:N2} → Vehicle Prepayment 2120 (#{prepRes.Value.Id})";
            }
            else if (string.Equals(dest, "DriverLoan1130", StringComparison.OrdinalIgnoreCase))
            {
                var loan = request.DriverLoanId.HasValue
                    ? await _dbContext.DriverLoans.FirstOrDefaultAsync(l => l.Id == request.DriverLoanId.Value && l.DriverId == driverId && l.Status == LoanStatus.Active)
                    : await _dbContext.DriverLoans
                        .Where(l => l.DriverId == driverId && l.Status == LoanStatus.Active && l.OutstandingPrincipal > 0m)
                        .OrderBy(l => l.DisbursementDate)
                        .FirstOrDefaultAsync();
                if (loan == null)
                {
                    if (tx != null) await tx.RollbackAsync();
                    return Result<ApplyStatementSurplusResultDto>.Failure("No active Driver Loan (1130) found for this driver.");
                }
                if (amt > loan.OutstandingPrincipal + 0.01m)
                {
                    if (tx != null) await tx.RollbackAsync();
                    return Result<ApplyStatementSurplusResultDto>.Failure($"Surplus KES {amt:N2} exceeds active Driver Loan #{loan.Id} balance KES {loan.OutstandingPrincipal:N2}.");
                }

                var repRes = await _subledgerService.RecordDriverLoanRepaymentAsync(new DriverLoanRepaymentRequestDto(
                    DriverLoanId: loan.Id,
                    PrincipalPaid: amt,
                    InterestPaid: 0m,
                    PaymentDate: postDate,
                    PaymentMethod: "Clearing",
                    Reference: surplusRefPrefix,
                    ExpectedDriverId: driverId), actor);
                if (!repRes.IsSuccess || repRes.Value == null)
                {
                    if (tx != null) await tx.RollbackAsync();
                    return Result<ApplyStatementSurplusResultDto>.Failure(repRes.ErrorMessage ?? "Failed to apply surplus to Driver Loan (1130).");
                }
                createdRecordId = loan.Id;
                summary = $"Surplus KES {amt:N2} → Driver Loan 1130 (#{loan.Id})";
            }
            else if (string.Equals(dest, "DriverSavings2130", StringComparison.OrdinalIgnoreCase))
            {
                var savRes = await _subledgerService.RecordSavingsContributionAsync(new DriverSavingsRequestDto(
                    DriverId: driverId,
                    Amount: amt,
                    TransactionDate: postDate,
                    PaymentMethod: "Clearing",
                    Reference: surplusRefPrefix,
                    Notes: request.Notes ?? $"Surplus from Bank Statement Line #{line.Id} ({line.Reference})"), actor);
                if (!savRes.IsSuccess || savRes.Value == null)
                {
                    if (tx != null) await tx.RollbackAsync();
                    return Result<ApplyStatementSurplusResultDto>.Failure(savRes.ErrorMessage ?? "Failed to credit Driver Savings (2130).");
                }
                createdRecordId = savRes.Value.Id;
                summary = $"Surplus KES {amt:N2} → Driver Savings 2130 (#{savRes.Value.Id})";
            }
            else
            {
                if (tx != null) await tx.RollbackAsync();
                return Result<ApplyStatementSurplusResultDto>.Failure("Destination must be Prepayment2120, DriverLoan1130, or DriverSavings2130.");
            }

            line.AppliedSummary = string.IsNullOrWhiteSpace(line.AppliedSummary)
                ? summary
                : $"{line.AppliedSummary} | {summary}";
            if (line.AppliedSummary.Length > 480) line.AppliedSummary = line.AppliedSummary[..480];
            line.UpdatedAt = DateTime.UtcNow;
            await TouchStatementSavedAsync(line.ImportId);
            await _dbContext.SaveChangesAsync();

            await _auditService.LogAsync(
                action: "BankLineSurplusApplied",
                entity: "BankStatementLine",
                entityId: line.Id.ToString(),
                oldValue: $"RemainingSurplus={remainingAvailable:N2}",
                newValue: $"Destination={dest}, Amount={amt:N2}, RecordId={createdRecordId}",
                description: $"[Financial & Accounting] Applied surplus KES {amt:N2} from bank line #{line.Id} to {dest} by {actor} at {nowEat:yyyy-MM-dd HH:mm} EAT.",
                performedBy: actor);

            if (tx != null) await tx.CommitAsync();

            return Result<ApplyStatementSurplusResultDto>.Success(new ApplyStatementSurplusResultDto(
                LineId: line.Id,
                Destination: dest,
                AmountAppliedKes: amt,
                LinkedPaymentId: paymentId,
                CreatedRecordId: createdRecordId,
                Summary: summary));
        }
        catch (Exception ex)
        {
            if (tx != null) await tx.RollbackAsync();
            return Result<ApplyStatementSurplusResultDto>.Failure($"Failed to apply surplus: {ex.Message}");
        }
    }

    // =========================================================================
    // Open-Period Clearing for Prior-Month Closed CarryForward (GL 2140) Credits
    // Leaves the closed statement snapshot 100% untouched!
    // =========================================================================

    public async Task<Result<ClearCarryForwardOpenPeriodResultDto>> ClearCarryForwardOpenPeriodAsync(
        int lineId,
        ClearCarryForwardOpenPeriodRequestDto request,
        string actorUserName)
    {
        var line = await _dbContext.BankStatementLines
            .AsNoTracking()
            .FirstOrDefaultAsync(l => l.Id == lineId);
        if (line == null) return Result<ClearCarryForwardOpenPeriodResultDto>.Failure($"Statement line #{lineId} not found.");
        if (line.Direction != StatementLineDirection.Credit || line.MatchStatus != StatementLineMatchStatus.CarryForward)
            return Result<ClearCarryForwardOpenPeriodResultDto>.Failure("Only Credit lines flagged as CarryForward can be cleared via Open-Period Clearing.");
        if (!line.LinkedJournalEntryId.HasValue)
            return Result<ClearCarryForwardOpenPeriodResultDto>.Failure("CarryForward line has no linked GL 2140 journal entry to clear.");

        string idempKey = $"STMT_CF_OPEN_CLR:{line.Id}";
        bool alreadyCleared = await _dbContext.JournalEntries
            .AsNoTracking()
            .AnyAsync(j => j.IdempotencyKey == idempKey && (j.Status == JournalEntryStatus.Posted || j.Status == JournalEntryStatus.Reversed));
        if (alreadyCleared)
            return Result<ClearCarryForwardOpenPeriodResultDto>.Failure($"Carry-Forward line #{line.Id} has already been cleared in an open period.");

        var todayEat = BusinessTime.GetCurrentBusinessDateEat().Date;
        bool todayClosed = await _dbContext.AccountingPeriods
            .AsNoTracking()
            .AnyAsync(p => p.Status == AccountingPeriodStatus.Closed && p.StartDate <= todayEat && p.EndDate >= todayEat);
        if (todayClosed)
            return Result<ClearCarryForwardOpenPeriodResultDto>.Failure($"CONFLICT:Current EAT business date ({todayEat:yyyy-MM-dd}) falls in a closed accounting period.");

        string actor = string.IsNullOrWhiteSpace(actorUserName) ? "Owner" : actorUserName.Trim();
        var nowEat = DateTime.UtcNow.AddHours(3);

        var isRelational = _dbContext.Database.IsRelational();
        var manageTx = isRelational && _dbContext.Database.CurrentTransaction == null;
        using var tx = manageTx ? await _dbContext.Database.BeginTransactionAsync() : null;

        try
        {
            // 1. Post open-period clearing journal: DR 2140 (Unapplied Cash) / CR 2110 (Unallocated Payment Clearing)
            var jeRes = await _journalService.PostJournalAsync(new PostJournalRequestDto(
                AccountingDate: todayEat,
                Description: $"Open-Period Carry-Forward Clear (GL 2140 → 2110) for Closed Statement #{line.ImportId} Line #{line.Id} (PaidOn {line.TransactionDate:yyyy-MM-dd})",
                SourceType: AccountingSourceType.Manual,
                SourceRecordId: line.Id.ToString(CultureInfo.InvariantCulture),
                Lines:
                [
                    new JournalLineInputDto(AccountingCodes.AccountsPayable, line.AmountKes, 0m, Description: $"Clear Carry-Forward GL 2140 from closed line #{line.Id}"),
                    new JournalLineInputDto(AccountingCodes.UnallocatedPaymentClearing, 0m, line.AmountKes, Description: $"Transfer cleared carry-forward to driver payment clearing", VehicleId: request.VehicleId, DriverId: request.DriverId)
                ],
                IdempotencyKey: idempKey), actor);

            if (!jeRes.IsSuccess || jeRes.Value == null)
            {
                if (tx != null) await tx.RollbackAsync();
                return Result<ClearCarryForwardOpenPeriodResultDto>.Failure(jeRes.ErrorMessage ?? "Failed to post open-period GL 2140 clearing journal.");
            }

            // 2. Create Payment in the current open EAT period and allocate FIFO (PaidOn vs SettledForDate)
            //    Note: Do NOT touch BankStatementLine or BankStatementImport — closed snapshot stays byte/state-unchanged!
            var payment = new Payment
            {
                VehicleId = request.VehicleId,
                DriverId = request.DriverId,
                Amount = line.AmountKes,
                PaymentDate = todayEat,
                MatchingMethod = PaymentMatchingMethod.ManualAssignment,
                Status = PaymentStatus.Confirmed,
                Notes = string.IsNullOrWhiteSpace(request.Notes)
                    ? $"Cleared Carry-Forward from closed statement #{line.ImportId} line #{line.Id} (Original PaidOn: {line.TransactionDate:yyyy-MM-dd})"
                    : $"{request.Notes.Trim()} | Cleared Carry-Forward Line #{line.Id} (PaidOn: {line.TransactionDate:yyyy-MM-dd})"
            };
            _dbContext.Payments.Add(payment);
            await _dbContext.SaveChangesAsync();

            var allocRes = await _allocationService.AllocateArrearsFirstAsync(
                paymentId: payment.Id,
                targetDate: todayEat,
                maxAmount: line.AmountKes,
                holdSurplusForConfirmation: false,
                actor: actor);

            if (!allocRes.IsSuccess)
            {
                if (tx != null) await tx.RollbackAsync();
                return Result<ClearCarryForwardOpenPeriodResultDto>.Failure(allocRes.ErrorMessage ?? "FIFO allocation failed during Carry-Forward clearing.");
            }

            string summary = $"Cleared GL 2140 (JE #{jeRes.Value.Id}) on {todayEat:yyyy-MM-dd} EAT → Payment #{payment.Id} allocated FIFO";

            await _auditService.LogAsync(
                action: "CarryForwardClearedOpenPeriod",
                entity: "BankStatementLine",
                entityId: line.Id.ToString(),
                oldValue: $"ClosedLineId={line.Id}, StatementId={line.ImportId}, PaidOn={line.TransactionDate:yyyy-MM-dd}, GL2140Held={line.AmountKes:N2}",
                newValue: $"ClearingDateEat={todayEat:yyyy-MM-dd}, ClearingJournalId={jeRes.Value.Id}, PaymentId={payment.Id}, DriverId={request.DriverId}, VehicleId={request.VehicleId}",
                description: $"[Financial & Accounting] Cleared closed-period Carry-Forward GL 2140 credit (Line #{line.Id}, KES {line.AmountKes:N2}) in open EAT period ({todayEat:yyyy-MM-dd}) by {actor} at {nowEat:yyyy-MM-dd HH:mm} EAT without mutating closed statement #{line.ImportId}.",
                performedBy: actor);

            if (tx != null) await tx.CommitAsync();

            return Result<ClearCarryForwardOpenPeriodResultDto>.Success(new ClearCarryForwardOpenPeriodResultDto(
                ClosedLineId: line.Id,
                ClearingDateEat: DateOnly.FromDateTime(todayEat),
                ClearingJournalEntryId: jeRes.Value.Id,
                CreatedPaymentId: payment.Id,
                ClearedAmountKes: line.AmountKes,
                Summary: summary));
        }
        catch (Exception ex)
        {
            if (tx != null) await tx.RollbackAsync();
            return Result<ClearCarryForwardOpenPeriodResultDto>.Failure($"Failed to clear Carry-Forward in open period: {ex.Message}");
        }
    }
}
