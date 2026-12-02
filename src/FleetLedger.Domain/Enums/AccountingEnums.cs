namespace FleetLedger.Domain.Enums;

public enum AccountCategory
{
    Asset = 1,
    Liability = 2,
    Equity = 3,
    Revenue = 4,
    Expense = 5
}

public enum NormalBalance
{
    Debit = 1,
    Credit = 2
}

public enum JournalEntryStatus
{
    Draft = 0,
    Posted = 1,
    Reversed = 2,
    Voided = 3
}

public enum AccountingPeriodStatus
{
    Open = 1,
    Closed = 2
}

public enum AccountingSourceType
{
    Manual = 1,
    PaymentReceipt = 2,
    PaymentAllocation = 3,
    PrepaymentCreated = 4,
    PrepaymentAllocation = 5,
    PrepaymentMaturity = 6,
    PrepaymentExemption = 7,
    PrepaymentRefund = 8,
    PrepaymentReversal = 9,
    PaymentReversal = 10,
    AllocationReversal = 11,
    Expense = 12,
    ExpenseVoid = 13,
    SupplierRefund = 14,
    DriverSavings = 15,
    DriverLoan = 16,
    BusinessLoan = 17,
    FixedAsset = 18,
    Depreciation = 19,
    AssetDisposal = 20,
    JournalReversal = 21,
    PeriodClosing = 22
}

public enum DriverSavingsMovementType
{
    Contribution = 1,
    Withdrawal = 2,
    Adjustment = 3,
    Reversal = 4
}

public enum LoanStatus
{
    Active = 1,
    PaidOff = 2,
    Reversed = 3
}

public enum FixedAssetStatus
{
    Active = 1,
    Disposed = 2
}

public enum ExpenseReversalMode
{
    UnpaidCancellation = 1,
    ErroneousRecordCorrection = 2,
    PaidWithoutRefund = 3,
    ActualSupplierRefund = 4
}

public enum OwnerEquityMovementType
{
    Contribution = 1,
    Withdrawal = 2
}

public enum BankDepositPurpose
{
    VehicleRemittance = 1,
    DriverSavings = 2,
    DriverLoanRepayment = 3,
    OwnerCapital = 4,
    BankChargeOrFee = 5,
    OwnerWithdrawal = 6,
    BusinessLoanRepayment = 7,
    SettleUnpaidExpense = 8,
    DriverLoanDisbursement = 9,
    DriverSavingsWithdrawal = 10
}
