using System;
using System.Collections.Generic;

namespace FleetLedger.Application.DTOs;

public class BankFormatProfile
{
    public string ProfileKey { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string BankName { get; set; } = string.Empty;
    public char Delimiter { get; set; } = ',';
    public int SkipLeadingLines { get; set; } = 0;
    public bool HasHeaderRow { get; set; } = true;

    // Header keywords to auto-detect columns
    public string[] DateKeywords { get; set; } = ["date", "txn date", "transaction date", "value date", "posting date"];
    public string[] TimeKeywords { get; set; } = ["time", "txn time", "transaction time"];
    public string[] ReferenceKeywords { get; set; } = ["reference", "ref", "ref no", "transaction id", "trans id", "receipt no", "doc ref", "cheque no", "trn id"];
    public string[] AmountKeywords { get; set; } = ["amount", "txn amount", "net amount"];
    public string[] CreditKeywords { get; set; } = ["credit", "cr", "deposits", "deposit", "money in", "paid in", "cr amount"];
    public string[] DebitKeywords { get; set; } = ["debit", "dr", "withdrawals", "withdrawal", "money out", "paid out", "dr amount"];
    public string[] DepositorKeywords { get; set; } = ["depositor", "sender", "paid by", "payer", "customer name", "client name"];
    public string[] NarrationKeywords { get; set; } = ["narration", "description", "particulars", "details", "transaction details", "remarks"];
    public string[] AccountKeywords { get; set; } = ["account", "acc", "account no", "acc no", "paybill", "till"];

    public string[] DateFormats { get; set; } =
    [
        "yyyy-MM-dd",
        "dd/MM/yyyy",
        "dd-MM-yyyy",
        "dd-MMM-yyyy",
        "d/M/yyyy",
        "d-M-yyyy",
        "dd/MM/yy",
        "yyyy-MM-dd HH:mm:ss",
        "dd/MM/yyyy HH:mm:ss",
        "dd/MM/yyyy HH:mm",
        "dd-MM-yyyy HH:mm:ss"
    ];

    public string[] TimeFormats { get; set; } =
    [
        "HH:mm:ss",
        "HH:mm",
        "h:mm:ss tt",
        "h:mm tt",
        "hh:mm:ss tt",
        "hh:mm tt"
    ];
}

public static class PredefinedBankProfiles
{
    public static readonly BankFormatProfile Equity = new()
    {
        ProfileKey = "EQUITY",
        DisplayName = "Equity Bank Statement (CSV)",
        BankName = "Equity Bank",
        Delimiter = ',',
        DateKeywords = ["txn date", "date", "transaction date", "value date"],
        ReferenceKeywords = ["reference", "ref no", "trans id", "receipt no"],
        CreditKeywords = ["credit", "amount credited", "deposit", "cr"],
        DebitKeywords = ["debit", "amount debited", "withdrawal", "dr"],
        AmountKeywords = ["amount", "transaction amount"],
        NarrationKeywords = ["particulars", "narration", "transaction details", "description"],
        DepositorKeywords = ["depositor", "customer", "paid by"],
        DateFormats = ["dd/MM/yyyy", "dd-MM-yyyy", "yyyy-MM-dd", "dd-MMM-yyyy"]
    };

    public static readonly BankFormatProfile Coop = new()
    {
        ProfileKey = "COOP",
        DisplayName = "Co-operative Bank Statement (CSV)",
        BankName = "Co-operative Bank",
        Delimiter = ',',
        DateKeywords = ["post date", "val date", "transaction date", "date"],
        ReferenceKeywords = ["ref no", "document number", "reference", "doc ref"],
        CreditKeywords = ["credit amount", "credit", "cr"],
        DebitKeywords = ["debit amount", "debit", "dr"],
        AmountKeywords = ["amount"],
        NarrationKeywords = ["narrative", "narration", "transaction details"],
        DepositorKeywords = ["originator", "depositor", "sender"],
        DateFormats = ["dd/MM/yyyy", "dd-MMM-yyyy", "yyyy-MM-dd"]
    };

    public static readonly BankFormatProfile Kcb = new()
    {
        ProfileKey = "KCB",
        DisplayName = "KCB Bank Statement (CSV)",
        BankName = "KCB Bank",
        Delimiter = ',',
        DateKeywords = ["booking date", "value date", "date", "trans date"],
        ReferenceKeywords = ["ref id", "reference number", "reference", "txn ref"],
        CreditKeywords = ["credit", "credit (kes)", "cr"],
        DebitKeywords = ["debit", "debit (kes)", "dr"],
        AmountKeywords = ["amount", "txn amount"],
        NarrationKeywords = ["narrative", "description", "details"],
        DepositorKeywords = ["payer name", "sender", "depositor"],
        DateFormats = ["dd-MM-yyyy", "dd/MM/yyyy", "yyyy-MM-dd"]
    };

    public static readonly BankFormatProfile Stanbic = new()
    {
        ProfileKey = "STANBIC",
        DisplayName = "Stanbic Bank Statement (CSV)",
        BankName = "Stanbic Bank",
        Delimiter = ',',
        DateKeywords = ["value date", "transaction date", "date"],
        ReferenceKeywords = ["customer reference", "bank reference", "reference"],
        CreditKeywords = ["credit amount", "credit", "cr"],
        DebitKeywords = ["debit amount", "debit", "dr"],
        AmountKeywords = ["amount"],
        NarrationKeywords = ["description", "narrative", "transaction description"],
        DepositorKeywords = ["ordering customer", "depositor", "payer"],
        DateFormats = ["yyyy-MM-dd", "dd/MM/yyyy", "dd-MMM-yyyy"]
    };

    public static readonly BankFormatProfile Ncba = new()
    {
        ProfileKey = "NCBA",
        DisplayName = "NCBA Bank Statement (CSV)",
        BankName = "NCBA Bank",
        Delimiter = ',',
        DateKeywords = ["txn date", "value date", "date"],
        ReferenceKeywords = ["cheque/ref no", "reference", "ref no", "reference number"],
        CreditKeywords = ["credit", "credit amount", "cr"],
        DebitKeywords = ["debit", "debit amount", "dr"],
        AmountKeywords = ["net amount", "amount"],
        NarrationKeywords = ["transaction particulars", "narration", "description"],
        DepositorKeywords = ["depositor name", "customer name", "depositor"],
        DateFormats = ["dd/MM/yyyy", "dd-MM-yyyy", "yyyy-MM-dd"]
    };

    public static readonly BankFormatProfile Generic = new()
    {
        ProfileKey = "GENERIC",
        DisplayName = "Generic Standard CSV Statement",
        BankName = "Generic Bank",
        Delimiter = ',',
        DateKeywords = ["date", "trans date", "txn date", "value date"],
        ReferenceKeywords = ["reference", "ref", "receipt", "trans id", "code"],
        CreditKeywords = ["credit", "deposit", "cr", "in"],
        DebitKeywords = ["debit", "withdrawal", "dr", "out"],
        AmountKeywords = ["amount", "total"],
        NarrationKeywords = ["narration", "description", "details", "memo", "notes"],
        DepositorKeywords = ["depositor", "sender", "from", "name", "payer"],
        DateFormats = ["dd/MM/yyyy", "yyyy-MM-dd", "dd-MM-yyyy", "d/M/yyyy"]
    };

    public static IReadOnlyList<BankFormatProfile> AllProfiles { get; } =
    [
        Equity,
        Coop,
        Kcb,
        Stanbic,
        Ncba,
        Generic
    ];

    public static BankFormatProfile GetByKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return Generic;
        var normalized = key.Trim().ToUpperInvariant();
        return normalized switch
        {
            "EQUITY" => Equity,
            "COOP" or "COOPERATIVE" => Coop,
            "KCB" => Kcb,
            "STANBIC" => Stanbic,
            "NCBA" => Ncba,
            _ => Generic
        };
    }
}
