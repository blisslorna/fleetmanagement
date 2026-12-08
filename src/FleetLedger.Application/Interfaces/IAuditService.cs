using System.Threading.Tasks;
using FleetLedger.Application.Common;
using FleetLedger.Application.DTOs;
using FleetLedger.Domain.Enums;

namespace FleetLedger.Application.Interfaces;

public interface IAuditService
{
    Task LogAsync(
        string action,
        string entity,
        string? entityId,
        string? oldValue,
        string? newValue,
        string description,
        string performedBy = "Owner");

    Task LogAsync(
        string action,
        string entity,
        string? entityId,
        string? oldValue,
        string? newValue,
        string description,
        string performedBy,
        string? metadataJson)
        => LogAsync(action, entity, entityId, oldValue, newValue, description, performedBy);

    Task<PagedResult<AuditLogEntryDto>> GetAuditLogsAsync(AuditFilterDto filter);

    Task<byte[]> ExportAuditLogsAsync(AuditFilterDto filter, ReportExportFormat format);
}
