namespace FleetLedger.Application.Common;

public static class AccountingCodes
{
    // Assets
    public const string CashOnHand = "1010";
    public const string BankAccount = "1020";
    public const string MpesaClearing = "1030";
    public const string AccountsReceivable = "1110";
    public const string DriverLoansReceivable = "1130";
    public const string VehicleFixedAssets = "1510";
    public const string OtherFixedAssets = "1520";
    public const string AccumulatedDepreciation = "1590";

    // Liabilities
    public const string UnallocatedPaymentClearing = "2110";
    public const string VehiclePrepaymentLiability = PrepaymentAccountingCodes.VehiclePrepaymentLiabilityAccount; // "2120"
    public const string DriverSavingsLiability = "2130";
    public const string AccountsPayable = "2140";
    public const string BusinessLoansPayable = "2210";

    // Equity
    public const string OwnerCapital = "3010";
    public const string OwnerContributions = "3020";
    public const string OwnerWithdrawals = "3030";
    public const string RetainedEarnings = "3040";

    // Revenue
    public const string OperatingRemittanceRevenue = PrepaymentAccountingCodes.OperatingRemittanceRevenueAccount; // "4010"
    public const string OtherOperatingIncome = "4020";
    public const string GainOnAssetDisposal = "4030";

    // Expenses
    public const string FuelAndOperatingCosts = "5010";
    public const string RepairsAndMaintenance = "5020";
    public const string InsuranceAndLicensing = "5030";
    public const string VehicleOperatingExpenses = "5040";
    public const string AdministrativeExpenses = "5110";
    public const string BankAndMpesaCharges = "5120";
    public const string DepreciationExpense = "5210";
    public const string LoanInterestExpense = "5310";
    public const string LossOnAssetDisposal = "5410";

    public static string ResolveCashOrBankAccount(string? paymentMethod)
    {
        if (string.IsNullOrWhiteSpace(paymentMethod))
            return CashOnHand;

        var m = paymentMethod.Trim();
        if (m.Contains("M-Pesa", System.StringComparison.OrdinalIgnoreCase) ||
            m.Contains("MPesa", System.StringComparison.OrdinalIgnoreCase))
            return MpesaClearing;

        if (m.Contains("Bank", System.StringComparison.OrdinalIgnoreCase) ||
            m.Contains("Equity", System.StringComparison.OrdinalIgnoreCase) ||
            m.Contains("KCB", System.StringComparison.OrdinalIgnoreCase) ||
            m.Contains("Co-op", System.StringComparison.OrdinalIgnoreCase) ||
            m.Contains("Transfer", System.StringComparison.OrdinalIgnoreCase) ||
            m.Contains("Cheque", System.StringComparison.OrdinalIgnoreCase))
            return BankAccount;

        return CashOnHand;
    }

    public static bool IsUnpaidOrCreditMethod(string? paymentMethod)
    {
        if (string.IsNullOrWhiteSpace(paymentMethod))
            return false;

        var m = paymentMethod.Trim();
        return m.Contains("Credit", System.StringComparison.OrdinalIgnoreCase)
            || m.Contains("Payable", System.StringComparison.OrdinalIgnoreCase)
            || m.Contains("Unpaid", System.StringComparison.OrdinalIgnoreCase)
            || m.Contains("Supplier", System.StringComparison.OrdinalIgnoreCase);
    }
}
