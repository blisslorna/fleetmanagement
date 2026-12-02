using System.Threading.Tasks;
using FleetLedger.Application.DTOs;

namespace FleetLedger.Application.Interfaces;

public interface ISystemDiagnosticService
{
    Task<SystemHealthReportDto> RunDiagnosticsAsync();
}
