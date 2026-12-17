using System;
using System.Collections.Generic;
using FleetLedger.Domain.Enums;

namespace FleetLedger.Application.DTOs;

public record ChartOfAccountDto(
    int Id,
    string Code,
    string Name,
    AccountCategory Category,
    string SubCategory,
    NormalBalance NormalBalance,
    bool IsSystemAccount,
    bool IsActive,
    string? Description,
    decimal CurrentBalance
);

public record CreateChartOfAccountRequestDto(
    string Code,
    string Name,
    AccountCategory Category,
    string SubCategory,
    NormalBalance NormalBalance,
    string? Description = null
);

public record JournalLineInputDto(
    string AccountCode,
    decimal DebitAmount,
    decimal CreditAmount,
    string? Description = null,
    int? VehicleId = null,
    int? DriverId = null
);

public record PostJournalRequestDto(
    DateTime AccountingDate,
    string Description,
    AccountingSourceType SourceType,
    string SourceRecordId,
    IReadOnlyList<JournalLineInputDto> Lines,
    string? IdempotencyKey = null,
    bool AllowAdjustmentPeriod = false
);

public record JournalEntryLineDto(
    int Id,
    int LineNumber,
    int AccountId,
    string AccountCode,
    string AccountName,
    decimal DebitAmount,
    decimal CreditAmount,
    string? Description,
    int? VehicleId,
    int? DriverId
);

public record JournalEntryDto(
    int Id,
    string JournalReference,
    DateTime AccountingDate,
    string Description,
    AccountingSourceType SourceType,
    string SourceRecordId,
    string? IdempotencyKey,
    JournalEntryStatus Status,
    int? AccountingPeriodId,
    string? PeriodCode,
    int? ReversedJournalEntryId,
    string? ReversalReason,
    string CreatedBy,
    string? PostedBy,
    DateTime? PostedAt,
    decimal TotalDebits,
    decimal TotalCredits,
    IReadOnlyList<JournalEntryLineDto> Lines
);

public record AccountingPeriodDto(
    int Id,
    string PeriodCode,
    string Name,
    DateTime StartDate,
    DateTime EndDate,
    AccountingPeriodStatus Status,
    bool IsAdjustmentPeriod,
    DateTime? ClosedAt,
    string? ClosedBy,
    DateTime? ReopenedAt,
    string? ReopenedBy,
    string? Notes
);

public record CreateAccountingPeriodRequestDto(
    string PeriodCode,
    string Name,
    DateTime StartDate,
    DateTime EndDate,
    bool IsAdjustmentPeriod = false,
    string? Notes = null
);

public record GeneralLedgerLineDto(
    int JournalEntryId,
    string JournalReference,
    DateTime AccountingDate,
    AccountingSourceType SourceType,
    string SourceRecordId,
    string Description,
    decimal DebitAmount,
    decimal CreditAmount,
    decimal RunningBalance,
    int? VehicleId
);

public record GeneralLedgerReportDto(
    string AccountCode,
    string AccountName,
    AccountCategory Category,
    NormalBalance NormalBalance,
    DateTime? FromDate,
    DateTime? ToDate,
    decimal OpeningBalance,
    decimal TotalDebits,
    decimal TotalCredits,
    decimal ClosingBalance,
    IReadOnlyList<GeneralLedgerLineDto> Transactions
);

public record TrialBalanceRowDto(
    string AccountCode,
    string AccountName,
    AccountCategory Category,
    decimal DebitBalance,
    decimal CreditBalance
);

public record TrialBalanceDto(
    DateTime AsOfDate,
    decimal TotalDebits,
    decimal TotalCredits,
    bool IsBalanced,
    IReadOnlyList<TrialBalanceRowDto> Rows
);

public record FinancialStatementLineDto(
    string AccountCode,
    string AccountName,
    string SubCategory,
    decimal Amount
);

public record IncomeStatementDto(
    DateTime FromDate,
    DateTime ToDate,
    decimal OperatingRevenue,
    decimal OtherRevenue,
    decimal TotalRevenue,
    decimal DirectOperatingExpenses,
    decimal AdministrativeExpenses,
    decimal DepreciationExpenses,
    decimal InterestExpenses,
    decimal TotalExpenses,
    decimal NetProfitLoss,
    IReadOnlyList<FinancialStatementLineDto> RevenueLines,
    IReadOnlyList<FinancialStatementLineDto> ExpenseLines
);

public record BalanceSheetDto(
    DateTime AsOfDate,
    decimal TotalAssets,
    decimal TotalLiabilities,
    decimal TotalEquity,
    decimal RetainedAndCurrentEarnings,
    bool IsBalanced,
    IReadOnlyList<FinancialStatementLineDto> AssetLines,
    IReadOnlyList<FinancialStatementLineDto> LiabilityLines,
    IReadOnlyList<FinancialStatementLineDto> EquityLines
);

public record CashFlowStatementDto(
    DateTime FromDate,
    DateTime ToDate,
    decimal OperatingCashInflows,
    decimal OperatingCashOutflows,
    decimal NetOperatingCashFlow,
    decimal InvestingCashInflows,
    decimal InvestingCashOutflows,
    decimal NetInvestingCashFlow,
    decimal FinancingCashInflows,
    decimal FinancingCashOutflows,
    decimal NetFinancingCashFlow,
    decimal NetCashChange,
    decimal OpeningCashBalance,
    decimal ClosingCashBalance,
    decimal GlCashAndBankChange,
    bool IsReconciled
);

public record SubledgerReconciliationItemDto(
    string SubledgerName,
    string AccountCode,
    decimal ExpectedSubledgerBalance,
    decimal GeneralLedgerBalance,
    decimal Difference,
    bool IsReconciled,
    int UnmatchedCount,
    string Notes,
    decimal TimingDifference = 0m,
    IReadOnlyList<string>? AffectedReferences = null
);

public record SubledgerReconciliationReportDto(
    DateTime AsOfDate,
    bool AllReconciled,
    IReadOnlyList<SubledgerReconciliationItemDto> Items
);

public record OpeningBalanceLineDto(
    string AccountCode,
    decimal DebitAmount,
    decimal CreditAmount,
    string? Description = null,
    int? VehicleId = null
);

public record HistoricalInitializationRequestDto(
    DateTime OpeningBalanceDate,
    IReadOnlyList<OpeningBalanceLineDto>? ApprovedOpeningBalances = null,
    bool IncludeUnpostedOperationalHistory = true,
    bool AllowAdjustmentPeriod = false,
    string? SourceReference = null
);

public record HistoricalPreviewCategoryDto(
    string Category,
    int EligibleCount,
    int AlreadyInitializedCount,
    int ExpectedJournals,
    decimal TotalAmount
);

public record HistoricalInitializationPreviewDto(
    int UnpostedPaymentsCount,
    int UnpostedAllocationsCount,
    int UnpostedPrepaymentsCount,
    int UnpostedExpensesCount,
    int UnpostedReversalsCount,
    int AlreadyPostedCount,
    bool HasAnyUnpostedHistory,
    decimal TotalEligibleAmount = 0m,
    IReadOnlyList<HistoricalPreviewCategoryDto>? Categories = null
);

public record JournalPagedResultDto(
    IReadOnlyList<JournalEntryDto> Items,
    int TotalCount,
    int Page,
    int PageSize
);

public record MonthEndStatusDto(
    DateTime AsOfBusinessDateEat,
    int EligiblePrepaymentsCount,
    decimal EligiblePrepaymentsAmount,
    bool AllReconciled,
    int FailedReconciliationCount,
    bool TrialBalanceBalanced,
    decimal TrialBalanceTotalDebits,
    decimal TrialBalanceTotalCredits,
    bool CanClosePeriod
);

public record MonthEndChecklistStepDto(
    string StepKey,
    int StepNumber,
    string Title,
    string Description,
    string Status,
    bool Passed,
    bool BlocksClose,
    string? SummaryMetric,
    string? ActionLabel,
    string? ActionKey,
    IReadOnlyList<string>? Details = null
);

public record MonthEndChecklistDto(
    int? PeriodId,
    string PeriodCode,
    string PeriodName,
    DateTime StartDate,
    DateTime EndDate,
    AccountingPeriodStatus? PeriodStatus,
    int PendingBankTransactionsCount,
    decimal PendingBankTransactionsAmount,
    bool HasDepreciableAssets,
    bool DepreciationRunCompleted,
    int EligibleDepreciableAssetsCount,
    int PostedDepreciationEntriesCount,
    decimal PostedDepreciationAmount,
    bool TrialBalanceBalanced,
    decimal TrialBalanceTotalDebits,
    decimal TrialBalanceTotalCredits,
    bool AllReconciled,
    int FailedReconciliationCount,
    IReadOnlyList<SubledgerReconciliationItemDto> FailedReconciliations,
    bool CanCloseSafely,
    bool CanOwnerOverride,
    IReadOnlyList<MonthEndChecklistStepDto> Steps,
    int UnallocatedPaymentsCount = 0,
    decimal UnallocatedPaymentsAmount = 0m,
    int UnresolvedHolidayDecisionsCount = 0,
    int OpenMaintenanceDowntimeCount = 0
);

public record CloseAccountingPeriodRequestDto(
    bool AllowOverride = false,
    string? OverrideReason = null,
    string? IdempotencyKey = null
);

public record AccountingExportFileDto(
    byte[] Content,
    string ContentType,
    string FileName
);

public record HistoricalInitializationResultDto(
    int AlreadyPostedCount,
    int NewlyPostedJournalsCount,
    int? OpeningBalanceJournalId,
    SubledgerReconciliationReportDto Reconciliation
);

public record OwnerEquityMovementRequestDto(
    OwnerEquityMovementType MovementType,
    decimal Amount,
    DateTime TransactionDate,
    string PaymentMethod = "Bank",
    string? Description = null,
    string? IdempotencyKey = null
);

public record OwnerEquityMovementDto(
    int JournalEntryId,
    string JournalReference,
    OwnerEquityMovementType MovementType,
    decimal Amount,
    DateTime TransactionDate,
    string PaymentMethod
);

// Subledger operation DTOs
public record DriverSavingsRequestDto(
    int DriverId,
    decimal Amount,
    DateTime TransactionDate,
    string PaymentMethod = "Cash",
    string? Reference = null,
    string? Notes = null
);

public record DriverSavingsDto(
    int Id,
    int DriverId,
    string DriverName,
    DriverSavingsMovementType MovementType,
    decimal Amount,
    DateTime TransactionDate,
    string PaymentMethod,
    string Reference,
    int? JournalEntryId
);

public record LiquidAccountBalanceDto(
    string AccountCode,
    string AccountName,
    decimal AvailableBalance
);

public record DisburseDriverLoanRequestDto(
    int DriverId,
    decimal PrincipalAmount,
    decimal InterestRatePercent,
    DateTime DisbursementDate,
    string PaymentMethod = "Cash",
    string? Notes = null,
    string? SourceAccountCode = null,
    bool IsNonCashConversion = false,
    string? NonCashCreditAccountCode = null,
    bool AllowOverdraft = false,
    bool ValidateSourceBalance = false,
    string? IdempotencyKey = null,
    decimal? AutoDeductLoanOnSurplusKes = null
);

public record DriverLoanRepaymentRequestDto(
    int DriverLoanId,
    decimal PrincipalPaid,
    decimal InterestPaid,
    DateTime PaymentDate,
    string PaymentMethod = "Cash",
    string? Reference = null,
    int? ExpectedDriverId = null
);

public record DriverLoanDto(
    int Id,
    string LoanReference,
    int DriverId,
    string DriverName,
    decimal PrincipalAmount,
    decimal InterestRatePercent,
    decimal OutstandingPrincipal,
    DateTime DisbursementDate,
    LoanStatus Status,
    int? JournalEntryId
);

public record CreateBusinessLoanRequestDto(
    string LenderName,
    decimal PrincipalAmount,
    decimal InterestRatePercent,
    DateTime StartDate,
    int? VehicleId = null,
    string PaymentMethod = "Bank",
    string? Notes = null,
    bool PaidDirectlyToVehicleAsset = false,
    string? DebitAccountCode = null,
    string? IdempotencyKey = null
);

public record BusinessLoanRepaymentRequestDto(
    int BusinessLoanId,
    decimal PrincipalPaid,
    decimal InterestPaid,
    DateTime PaymentDate,
    string PaymentMethod = "Bank",
    string? Reference = null,
    int? ExpectedVehicleId = null,
    string? SourceAccountCode = null,
    bool AllowOverdraft = false,
    bool ValidateSourceBalance = false,
    string? IdempotencyKey = null
);

public record BusinessLoanDto(
    int Id,
    string LoanReference,
    string LenderName,
    int? VehicleId,
    decimal PrincipalAmount,
    decimal OutstandingPrincipal,
    decimal InterestRatePercent,
    DateTime StartDate,
    LoanStatus Status,
    int? JournalEntryId
);

public record AcquireFixedAssetRequestDto(
    string Name,
    decimal AcquisitionCost,
    decimal SalvageValue,
    int UsefulLifeMonths,
    DateTime AcquisitionDate,
    int? VehicleId = null,
    string PaymentMethod = "Bank"
);

public record RecordDepreciationRequestDto(
    int FixedAssetId,
    decimal Amount,
    DateTime DepreciationDate,
    string? Notes = null
);

public record DisposeFixedAssetRequestDto(
    int FixedAssetId,
    DateTime DisposalDate,
    decimal DisposalProceeds,
    string PaymentMethod = "Bank"
);

public record FixedAssetDto(
    int Id,
    string AssetCode,
    string Name,
    int? VehicleId,
    DateTime AcquisitionDate,
    decimal AcquisitionCost,
    decimal SalvageValue,
    int UsefulLifeMonths,
    decimal AccumulatedDepreciation,
    decimal NetBookValue,
    FixedAssetStatus Status,
    DateTime? DisposalDate,
    decimal? DisposalProceeds
);

public record RunDepreciationRequestDto(string PeriodMonth);

public record RunDepreciationResultDto(
    string PeriodMonth,
    int AssetsEvaluated,
    int AssetsDepreciated,
    int AssetsSkipped,
    decimal TotalDepreciationPosted
);

public record VehicleRoiItemDto(
    int VehicleId,
    string RegistrationNumber,
    decimal PurchaseCost,
    decimal AccumulatedDepreciation,
    decimal NetBookValue,
    decimal OutstandingVehicleLoan,
    decimal CumulativeRevenue,
    decimal DirectOperatingExpenses,
    decimal LoanInterestPaid,
    decimal NetCashContribution,
    decimal PaybackProgressPct,
    decimal? EstimatedMonthsToBreakEven
);
