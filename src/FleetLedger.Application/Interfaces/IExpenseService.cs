using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FleetLedger.Application.DTOs;
using FleetLedger.Domain.Common;

namespace FleetLedger.Application.Interfaces;

public interface IExpenseService
{
    Task<Result<ExpenseDto>> RecordExpenseAsync(CreateExpenseDto dto);
    Task<Result<SplitExpenseResultDto>> RecordSplitExpenseAsync(CreateSplitExpenseDto dto);
    Task<Result<ExpenseDto>> UpdateExpenseAsync(UpdateExpenseDto dto);
    Task<Result> VoidExpenseAsync(VoidExpenseDto dto);
    Task<Result<ExpenseDto>> SettleCreditExpenseAsync(SettleCreditExpenseDto dto);
    Task<Result<ExpenseDto>> GetExpenseByIdAsync(int id);
    Task<IReadOnlyList<ExpenseDto>> GetExpensesAsync(ExpenseFilterDto filter);
    Task<ExpenseSummaryDto> GetExpenseSummaryAsync(DateTime startDate, DateTime endDate, int? vehicleId = null);
}
