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
    IAuditService auditService) : IBankStatementReconciliationService
{
    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();

    [GeneratedRegex(@"^(MPESA|M-PESA|PAYBILL|TILL|EFT|RTGS|PESALINK|AGENT|DEPOSIT|FUNDS\s+RECEIVED\s+FROM|RECEIVED\s+FROM|TRANSFER\s+FROM|FROM)\s*[-:/]?\s*", RegexOptions.IgnoreCase)]
    private static partial Regex CounterpartyPrefixRegex();

    [GeneratedRegex(@"\D")]
    private static partial Regex NonDigitsRegex();
    private readonly FleetLedgerDbContext _dbContext = dbContext;
    private readonly IPaymentAllocationService _allocationService = allocationService;
    private readonly IExpenseService _expenseService = expenseService;
    private readonly IAuditService _auditService = auditService;

    private static readonly string[] DateHeaderHints = ["transactiondate", "transaction date", "txn date", "trans date", "posting date", "date", "completion time", "value date"];
    private static readonly string[] DescHeaderHints = ["description", "narrative", "narratives", "details", "particulars", "memo", "remarks", "other party info"];
    private static readonly string[] CounterpartyHeaderHints = ["counterpartyname", "counterparty", "depositor", "payer", "customer name", "party"];
    private static readonly string[] RefHeaderHints = ["reference", "ref", "receipt no", "receipt", "transaction id", "trans id", "cheque", "doc no"];
    private static readonly string[] CreditHeaderHints = ["creditkes", "credit", "deposit", "paid in", "money in", "cr", "inflow"];
    private static readonly string[] DebitHeaderHints = ["debitkes", "debit", "withdrawal", "withdrawn", "paid out", "money out", "dr", "outflow"];
    private static readonly string[] AmountHeaderHints = ["amountkes", "amount", "transaction amount", "value"];
    private static readonly string[] BalanceHeaderHints = ["runningbalancekes", "running balance", "balance", "closing balance", "bal"];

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

        // Find the header row (first row within top 10 that looks like headers with >= 2 non-empty cells)
        int headerRowNum = firstRow;
        for (int r = firstRow; r <= Math.Min(lastRow, firstRow + 10); r++)
        {
            int nonEmpty = 0;
            bool hasDateOrDesc = false;
            for (int c = firstCol; c <= lastCol; c++)
            {
                var v = ws.Cell(r, c).GetFormattedString().Trim();
                if (!string.IsNullOrWhiteSpace(v))
                {
                    nonEmpty++;
                    var low = v.ToLowerInvariant();
                    if (low.Contains("date") || low.Contains("desc") || low.Contains("detail") || low.Contains("credit") || low.Contains("debit"))
                        hasDateOrDesc = true;
                }
            }
            if (nonEmpty >= 2 && hasDateOrDesc)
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
            for (int c = firstCol; c <= lastCol; c++)
            {
                var cell = ws.Cell(r, c);
                string val = cell.DataType == XLDataType.DateTime
                    ? cell.GetDateTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                    : cell.GetFormattedString().Trim();
                if (!string.IsNullOrWhiteSpace(val)) anyNonEmpty = true;
                dict[headers[c - firstCol]] = val;
            }
            if (anyNonEmpty) rows.Add(dict);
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
        for (int i = 0; i < Math.Min(allLines.Count, 10); i++)
        {
            var low = allLines[i].ToLowerInvariant();
            if (low.Contains("date") && (low.Contains("desc") || low.Contains("detail") || low.Contains("credit") || low.Contains("debit") || low.Contains("amount") || low.Contains("paid")))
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
            "yyyy-MM-dd", "dd/MM/yyyy", "dd-MM-yyyy", "MM/dd/yyyy", "yyyy/MM/dd",
            "dd MMM yyyy", "d MMM yyyy", "dd-MMM-yyyy", "yyyy-MM-dd HH:mm:ss",
            "dd/MM/yyyy HH:mm:ss", "dd/MM/yyyy HH:mm", "yyyy-MM-ddTHH:mm:ss"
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
        int fallbackSequence)
    {
        string normRef = WhitespaceRegex().Replace((reference ?? string.Empty).Trim().ToUpperInvariant(), " ");
        string balOrSeq = runningBalanceKes.HasValue
            ? runningBalanceKes.Value.ToString("F2", CultureInfo.InvariantCulture)
            : $"SEQ:{fallbackSequence}";
        string raw = $"{bankAccountId}|{transactionDate:yyyy-MM-dd}|{direction}|{amountKes.ToString("F2", CultureInfo.InvariantCulture)}|{normRef}|{balOrSeq}";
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
            RunningBalanceColumn: DetectHeader(headers, mapping?.RunningBalanceColumn, BalanceHeaderHints)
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
                    "Invalid", $"Unrecognized date '{rawDate}'.", null, null, null, null, null));
                continue;
            }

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
            string seqKey = $"{txDate:yyyy-MM-dd}|{dir}|{amount:F2}|{reference}";
            seqCounter.TryGetValue(seqKey, out int seq);
            seq++;
            seqCounter[seqKey] = seq;

            string fp = ComputeFingerprintHash(acctId, txDate, dir, amount, reference, runningBal, seq);
            var counterpartyCol = DetectHeader(headers, null, CounterpartyHeaderHints);
            string explicitCounterparty = GetVal(counterpartyCol);
            string? counterparty = !string.IsNullOrWhiteSpace(explicitCounterparty)
                ? explicitCounterparty.Trim()
                : ExtractCounterparty(desc);

            string rowStatus = "New";
            string? statusNote = null;
            var txDateTime = txDate.ToDateTime(TimeOnly.MinValue);

            if (existingHashes.Contains(fp) || !seenInFile.Add(fp))
            {
                rowStatus = "Duplicate";
                statusNote = "Already imported (matched FingerprintHash).";
            }
            else if (closedPeriods.Any(p => p.StartDate <= txDateTime && p.EndDate >= txDateTime))
            {
                rowStatus = "ClosedPeriod";
                statusNote = $"Date {txDate:yyyy-MM-dd} falls inside a closed accounting period.";
            }

            // Auto-suggest driver match for Credits using PrimaryBankDepositorName, aliases, FullName, or phone
            int? sugDriverId = null;
            string? sugDriverName = null;
            int? sugVehicleId = null;
            string? sugVehicleReg = null;
            decimal? confidence = null;

            if (dir == StatementLineDirection.Credit && rowStatus == "New")
            {
                string haystack = $"{desc} {counterparty} {reference}".ToUpperInvariant();
                var candidates = new List<(Driver Driver, decimal Score)>();

                foreach (var drv in drivers)
                {
                    decimal best = 0m;
                    foreach (var alias in drv.PaymentNames)
                    {
                        var norm = (alias.NormalizedName ?? alias.RecognizedName ?? string.Empty).Trim().ToUpperInvariant();
                        if (norm.Length >= 3 && haystack.Contains(norm, StringComparison.Ordinal))
                        {
                            best = Math.Max(best, alias.IsPrimary ? 98m : 94m);
                        }
                    }
                    var fullUp = (drv.FullName ?? string.Empty).Trim().ToUpperInvariant();
                    if (fullUp.Length >= 4 && haystack.Contains(fullUp, StringComparison.Ordinal))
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
                rowNum, txDate, null,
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
                confidence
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
            Rows: previewRows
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
            var import = new BankStatementImport
            {
                BankAccountId = preview.BankAccountId,
                BankAccountName = preview.BankAccountName,
                FileName = preview.FileName,
                FileFormat = preview.FileFormat,
                DateRangeStart = preview.DateRangeStart,
                DateRangeEnd = preview.DateRangeEnd,
                OpeningBalanceKes = openBal,
                ClosingBalanceKes = closeBal,
                TotalRows = preview.TotalRows,
                ImportedRows = 0,
                DuplicateRowsSkipped = preview.DuplicateRowsCount,
                ClosedPeriodRowsSkipped = preview.ClosedPeriodRowsCount,
                UploadedByUserId = string.IsNullOrWhiteSpace(actorUserId) ? actor : actorUserId,
                UploadedAtUtc = nowUtc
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
                    Description = row.Description,
                    CounterpartyName = row.CounterpartyName,
                    Direction = row.Direction == "Debit" ? StatementLineDirection.Debit : StatementLineDirection.Credit,
                    AmountKes = row.AmountKes,
                    RunningBalanceKes = row.RunningBalanceKes,
                    FingerprintHash = row.FingerprintHash,
                    // Always stage imported lines as PendingMatch; never auto-settle remittances or post GL entries on import.
                    MatchStatus = StatementLineMatchStatus.PendingMatch,
                    MatchedDriverId = row.SuggestedDriverId,
                    MatchedVehicleId = row.SuggestedVehicleId,
                    MatchConfidence = row.MatchConfidence
                };
                _dbContext.BankStatementLines.Add(line);
                insertedLines.Add((line, row));
            }

            import.ImportedRows = insertedLines.Count;
            await _dbContext.SaveChangesAsync();

            int autoMatchedCount = 0;
            int unmatchedCount = insertedLines.Count;

            await _auditService.LogAsync(
                action: "BankStatementImported",
                entity: "BankStatementImport",
                entityId: import.Id.ToString(),
                oldValue: null,
                newValue: $"ImportId={import.Id}, File={import.FileName} ({import.FileFormat}), Imported={import.ImportedRows}, DuplicatesSkipped={import.DuplicateRowsSkipped}, ClosedSkipped={import.ClosedPeriodRowsSkipped}, StagedStatus=PendingMatch",
                description: $"[Financial & Accounting] Imported {import.FileFormat} bank statement '{import.FileName}' into {import.BankAccountName} by {actor} at {nowEat:yyyy-MM-dd HH:mm} EAT ({import.ImportedRows} staged as Pending Match, {import.DuplicateRowsSkipped} duplicates skipped).",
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
            holdSurplusForConfirmation: false,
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
        if (line.MatchStatus is StatementLineMatchStatus.AutoMatched or StatementLineMatchStatus.ManuallyAllocated)
            return Result<BankStatementLineDto>.Failure("Statement line is already matched/allocated.");

        string actor = string.IsNullOrWhiteSpace(actorUserName) ? "Owner" : actorUserName.Trim();
        var prevStatus = line.MatchStatus;
        var res = await AllocateLineCoreAsync(
            line, request.DriverId, request.VehicleId,
            StatementLineMatchStatus.ManuallyAllocated, request.Notes, request.SaveAsDepositorAlias, actor);
        if (!res.IsSuccess) return Result<BankStatementLineDto>.Failure(res.ErrorMessage ?? "Allocation failed.");

        await _auditService.LogAsync(
            action: "BankLineReconciled",
            entity: "BankStatementLine",
            entityId: line.Id.ToString(),
            oldValue: $"MatchStatus={prevStatus}",
            newValue: $"MatchStatus={line.MatchStatus}, DriverId={line.MatchedDriverId}, VehicleId={line.MatchedVehicleId}, PaymentId={line.LinkedPaymentId}, Applied={line.AppliedSummary}",
            description: $"[Financial & Accounting] Bank statement line #{line.Id} (KES {line.AmountKes:N2} on {line.TransactionDate:yyyy-MM-dd}) matched & allocated FIFO by {actor}: {line.AppliedSummary}.",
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
        if (line.Direction != StatementLineDirection.Debit)
            return Result<BankStatementLineDto>.Failure("Only Debit (outflow) statement lines can be recorded as expenses.");
        if (line.MatchStatus is StatementLineMatchStatus.AutoMatched or StatementLineMatchStatus.ManuallyAllocated)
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
            return Result<BankStatementLineDto>.Failure("A reason is required to mark a statement line as Ignored.");

        var line = await _dbContext.BankStatementLines.FirstOrDefaultAsync(l => l.Id == lineId);
        if (line == null) return Result<BankStatementLineDto>.Failure($"Statement line #{lineId} not found.");

        string actor = string.IsNullOrWhiteSpace(actorUserName) ? "Owner" : actorUserName.Trim();
        var prevStatus = line.MatchStatus;
        line.MatchStatus = StatementLineMatchStatus.Ignored;
        line.AppliedSummary = $"Ignored: {request.Reason.Trim()}";
        line.Notes = request.Reason.Trim();
        line.UpdatedAt = DateTime.UtcNow;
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
        if (line.Direction != StatementLineDirection.Credit)
            return Result<BankStatementLineDto>.Failure("Only Credit (inflow) statement lines can be marked as Unallocated Inflow.");
        if (line.MatchStatus is StatementLineMatchStatus.AutoMatched or StatementLineMatchStatus.ManuallyAllocated)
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

        return [.. lines.Select(l =>
        {
            List<StatementLineAllocationChipDto> chips = l.LinkedPaymentId.HasValue && allocsByPay.TryGetValue(l.LinkedPaymentId.Value, out var ch)
                ? ch
                : [];

            DateOnly? paidOn = chips.Count > 0 ? chips[0].PaidOn : (l.LinkedPaymentId.HasValue ? l.TransactionDate : null);
            string appliedToSummary;
            if (l.MatchStatus == StatementLineMatchStatus.PendingMatch)
            {
                appliedToSummary = l.MatchedDriver != null
                    ? $"Pending Match · Suggested: {l.MatchedDriver.FullName}"
                    : "Pending Match";
            }
            else if (l.MatchStatus == StatementLineMatchStatus.UnallocatedInflow || l.MatchStatus == StatementLineMatchStatus.Unmatched)
            {
                appliedToSummary = l.Direction == StatementLineDirection.Credit ? "Unallocated Inflow" : "Unmatched Debit";
            }
            else if (l.MatchStatus == StatementLineMatchStatus.Ignored)
            {
                appliedToSummary = "Ignored";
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
                AppliedToSummary: appliedToSummary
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
        decimal? closingOverride)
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

        static bool IsAccounted(BankStatementLine l) => l.MatchStatus is StatementLineMatchStatus.AutoMatched or StatementLineMatchStatus.ManuallyAllocated or StatementLineMatchStatus.Ignored;

        decimal matchedCredits = lines.Where(l => l.Direction == StatementLineDirection.Credit && IsAccounted(l)).Sum(l => l.AmountKes);
        decimal matchedDebits = lines.Where(l => l.Direction == StatementLineDirection.Debit && IsAccounted(l)).Sum(l => l.AmountKes);
        decimal expectedClosing = Math.Round(openingBal + matchedCredits - matchedDebits, 2, MidpointRounding.AwayFromZero);
        decimal difference = Math.Round(expectedClosing - closingBal, 2, MidpointRounding.AwayFromZero);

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
        var summary = await ComputeMonthlySummaryAsync(acctId, acctName, request.Year, request.Month, request.OpeningBalanceKes, request.ClosingBalanceKes);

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
        rec.ConfirmedByUserId = string.IsNullOrWhiteSpace(actorUserId) ? actor : actorUserId;
        rec.ConfirmedByUserName = actor;
        rec.ConfirmedAtUtc = nowUtc;
        rec.Notes = request.Notes?.Trim();
        rec.UpdatedAt = nowUtc;

        await _dbContext.SaveChangesAsync();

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
}
