using System.Threading.Tasks;
using FleetLedger.Application.DTOs;

namespace FleetLedger.Application.Interfaces;

public interface IDashboardService
{
    Task<DashboardSummaryDto> GetDashboardSummaryAsync(System.DateTime? startDate = null, System.DateTime? endDate = null);
    Task<OwnerOverviewDto> GetOwnerOverviewAsync(string range = "7d", bool includeFinancials = true);
}
