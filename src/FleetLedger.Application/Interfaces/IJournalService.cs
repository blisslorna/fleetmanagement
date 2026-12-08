using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FleetLedger.Application.DTOs;
using FleetLedger.Domain.Common;
using FleetLedger.Domain.Enums;

namespace FleetLedger.Application.Interfaces;

public interface IJournalService
{
    Task EnsureSystemAccountsSeededAsync();

    Task<Result<JournalEntryDto>> PostJournalAsync(PostJournalRequestDto request, string actor = "System");
    Task<Result<JournalEntryDto>> ReverseJournalAsync(int journalEntryId, string reason, string idempotencyKey, string actor = "Owner");

    Task<IReadOnlyList<ChartOfAccountDto>> GetChartOfAccountsAsync();
    Task<Result<ChartOfAccountDto>> CreateAccountAsync(CreateChartOfAccountRequestDto request, string actor = "Owner");

    Task<IReadOnlyList<JournalEntryDto>> GetJournalEntriesAsync(
        DateTime? fromDate = null,
        DateTime? toDate = null,
        AccountingSourceType? sourceType = null,
        JournalEntryStatus? status = null,
        int? vehicleId = null);

    Task<JournalPagedResultDto> GetJournalEntriesPagedAsync(
        DateTime? fromDate = null,
        DateTime? toDate = null,
        AccountingSourceType? sourceType = null,
        JournalEntryStatus? status = null,
        int? vehicleId = null,
        string? accountCode = null,
        string? reference = null,
        int page = 1,
        int pageSize = 25);

    Task<Result<AccountingExportFileDto>> ExportReportAsync(
        string reportType,
        string format,
        DateTime? fromDate = null,
        DateTime? toDate = null,
        DateTime? asOfDate = null,
        string? accountCode = null,
        int? vehicleId = null);

    Task<MonthEndStatusDto> GetMonthEndStatusAsync(DateTime? asOfDate = null);
    Task<MonthEndChecklistDto> GetMonthEndChecklistAsync(int? periodId = null);

    Task<Result<GeneralLedgerReportDto>> GetGeneralLedgerAsync(
        string accountCode,
        DateTime? fromDate = null,
        DateTime? toDate = null,
        int? vehicleId = null);

    Task<TrialBalanceDto> GetTrialBalanceAsync(DateTime? asOfDate = null, int? vehicleId = null);
    Task<IncomeStatementDto> GetIncomeStatementAsync(DateTime fromDate, DateTime toDate, int? vehicleId = null);
    Task<BalanceSheetDto> GetBalanceSheetAsync(DateTime? asOfDate = null, int? vehicleId = null);
    Task<CashFlowStatementDto> GetCashFlowStatementAsync(DateTime fromDate, DateTime toDate, int? vehicleId = null);
    Task<SubledgerReconciliationReportDto> ReconcileSubledgersAsync(DateTime? asOfDate = null);

    Task<IReadOnlyList<AccountingPeriodDto>> GetAccountingPeriodsAsync();
    Task<Result<AccountingPeriodDto>> CreateAccountingPeriodAsync(CreateAccountingPeriodRequestDto request, string actor = "Owner");
    Task<Result<AccountingPeriodDto>> CloseAccountingPeriodAsync(int periodId, string actor = "Owner");
    Task<Result<AccountingPeriodDto>> CloseAccountingPeriodAsync(int periodId, string actor, bool enforceChecklist, bool allowOverride = false, string? overrideReason = null);
    Task<Result<AccountingPeriodDto>> ReopenAccountingPeriodAsync(int periodId, string reason, string actor = "Owner");
    Task<int> AutoLockEligiblePeriodsAsync(int autoLockAfterDays, DateTime? asOfBusinessDateEat = null, string actor = "System");

    Task<HistoricalInitializationPreviewDto> GetHistoricalInitializationPreviewAsync();
    Task<Result<HistoricalInitializationResultDto>> InitializeHistoricalAccountingAsync(HistoricalInitializationRequestDto request, string actor = "Owner");
}
