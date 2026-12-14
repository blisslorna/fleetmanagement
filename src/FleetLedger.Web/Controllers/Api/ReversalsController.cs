using System;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using FleetLedger.Application.Common;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Web.Security;

namespace FleetLedger.Web.Controllers.Api;

[ApiController]
[Authorize]
[Route("api/[controller]")]
public class ReversalsController(
    IReversalService reversalService,
    FleetLedgerDbContext dbContext,
    IAuditService auditService) : ControllerBase
{
    private readonly IReversalService _reversalService = reversalService;
    private readonly FleetLedgerDbContext _dbContext = dbContext;
    private readonly IAuditService _auditService = auditService;

    public const decimal HighRiskThreshold = 50_000m;

    /// <summary>
    /// Evaluates a prospective reversal and projects the financial impact without committing changes.
    /// </summary>
    [HttpPost("preview")]
    [RequirePermission("financial.view", "financial.void_expense", "financial.reverse_allocation")]
    public async Task<IActionResult> Preview([FromBody] ReversalPreviewRequestDto request)
    {
        if (request == null)
            return BadRequest(new { success = false, message = "Preview request payload is required." });

        if (request.EntityId <= 0)
            return BadRequest(new { success = false, message = "Valid EntityId is required." });

        var result = await _reversalService.PreviewReversalAsync(request);
        if (!result.IsSuccess)
        {
            return BadRequest(new { success = false, message = result.ErrorMessage });
        }

        return Ok(result.Value);
    }

    /// <summary>
    /// Executes an atomic, idempotent, non-destructive universal reversal, void, or supplier refund.
    /// Enforces two-person control for high-risk reversals (>= KES 50,000) initiated by non-Owners.
    /// </summary>
    [HttpPost("execute")]
    public async Task<IActionResult> Execute([FromBody] ExecuteReversalRequestDto request)
    {
        string? role = User.FindFirstValue(ClaimTypes.Role);
        string initiator = User?.Identity?.Name ?? "Owner";

        if (request == null)
            return BadRequest(new { success = false, message = "Execute request payload is required." });

        string requiredPermKey = (request.EntityType == ReversalEntityType.Expense || request.EntityType == ReversalEntityType.SupplierRefund)
            ? "financial.void_expense"
            : "financial.reverse_allocation";

        if (!RolePermissions.HasPermission(role, requiredPermKey))
        {
            await _auditService.LogAsync(
                action: "AuthorizationDenied",
                entity: "FinancialReversal",
                entityId: request?.EntityId.ToString(),
                oldValue: null,
                newValue: null,
                description: $"User '{initiator}' with role '{role}' was denied permission '{requiredPermKey}' to execute a financial reversal.",
                performedBy: initiator);

            return StatusCode(403, new { success = false, message = "You do not have permission to execute this financial reversal or void action." });
        }

        if (request.EntityId <= 0)
            return BadRequest(new { success = false, message = "Valid EntityId is required." });

        if (string.IsNullOrWhiteSpace(request.ReasonDescription))
            return BadRequest(new { success = false, message = "A mandatory reversal reason description must be provided." });

        // Retrieve idempotency key from payload or HTTP header
        string idempotencyKey = !string.IsNullOrWhiteSpace(request.IdempotencyKey)
            ? request.IdempotencyKey.Trim()
            : Request.Headers["Idempotency-Key"].ToString()?.Trim() ?? string.Empty;

        if (string.IsNullOrWhiteSpace(idempotencyKey))
        {
            idempotencyKey = $"rev_{Guid.NewGuid():N}";
        }

        // Two-Person Control: If reversal amount is >= 50,000 KES and caller is not an Owner, queue as Pending
        decimal amountToCheck = request.Amount ?? 0m;
        if (amountToCheck == 0m)
        {
            // Preview to get prospective amount
            var preview = await _reversalService.PreviewReversalAsync(new ReversalPreviewRequestDto(
                request.EntityType, request.EntityId, request.Amount));
            if (preview.IsSuccess && preview.Value != null)
            {
                amountToCheck = preview.Value.ProposedReversalAmount;
            }
        }

        if (amountToCheck >= HighRiskThreshold && !RolePermissions.HasPermission(role, "financial.initiate_high_risk"))
        {
            return StatusCode(403, new { success = false, message = $"Role '{role}' is not permitted to initiate high-risk reversals (>= KES 50,000)." });
        }

        bool canApproveDirectly = string.Equals(role, RolePermissions.Owner, StringComparison.OrdinalIgnoreCase) &&
                                  RolePermissions.CanApproveHighRiskReversals(role);
        if (!canApproveDirectly && amountToCheck >= HighRiskThreshold)
        {
            // Queue pending record WITHOUT mutating financial balances
            var pendingRef = $"REV-{DateTime.UtcNow:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";
            var pendingRecord = new FinancialReversalRecord
            {
                ReversalReferenceNumber = pendingRef,
                EntityType = request.EntityType,
                EntityId = request.EntityId,
                ActionType = request.ActionType,
                OriginalAmount = amountToCheck,
                ReversedAmount = amountToCheck,
                RemainingEffectiveAmount = 0m,
                Currency = "KES",
                ReasonCategory = request.ReasonCategory,
                ReasonDescription = request.ReasonDescription,
                ReversalDate = DateTime.UtcNow,
                EffectiveAccountingDate = DateTime.UtcNow.Date,
                InitiatedBy = initiator,
                Status = FinancialReversalStatus.Pending,
                IdempotencyKey = idempotencyKey,
                FinancialImpactSummary = $"QUEUED PENDING APPROVAL: High-risk reversal of KES {amountToCheck:N2} requires Owner authorization before balances are modified."
            };

            _dbContext.FinancialReversalRecords.Add(pendingRecord);
            await _dbContext.SaveChangesAsync();

            await _auditService.LogAsync(
                action: "ReversalPendingApproval",
                entity: request.EntityType.ToString(),
                entityId: request.EntityId.ToString(),
                oldValue: null,
                newValue: $"Pending: KES {amountToCheck:N2}",
                description: $"Reversal {pendingRef} queued for Owner approval by '{initiator}'. Reason: {request.ReasonDescription}",
                performedBy: initiator);

            return Ok(new PendingReversalResponseDto(
                Success: true,
                PendingApproval: true,
                ReversalRecordId: pendingRecord.Id,
                ReversalReferenceNumber: pendingRef,
                Message: $"High-risk reversal of KES {amountToCheck:N2} has been queued with status 'Pending' and requires separate Owner approval before balances are modified."
            ));
        }

        var normalizedRequest = request with
        {
            IdempotencyKey = idempotencyKey,
            InitiatedBy = initiator
        };

        var result = await _reversalService.ExecuteReversalAsync(normalizedRequest);
        if (!result.IsSuccess)
        {
            return BadRequest(new ReversalActionResponseDto(false, result.ErrorMessage ?? "Failed to execute reversal."));
        }

        return Ok(result.Value);
    }

    /// <summary>
    /// Approves and atomically executes a pending high-risk financial reversal.
    /// Enforces separation of duties (caller must be an Owner and cannot be the initiator).
    /// </summary>
    [HttpPost("{id:int}/approve")]
    public async Task<IActionResult> ApprovePendingReversal(int id)
    {
        string? role = User.FindFirstValue(ClaimTypes.Role);
        string approver = User?.Identity?.Name ?? "Owner";

        if (!RolePermissions.CanApproveHighRiskReversals(role))
        {
            return StatusCode(403, new ReversalActionResponseDto(false, "Only the Fleet Owner can approve high-risk financial reversals."));
        }

        var record = await _dbContext.FinancialReversalRecords.FindAsync(id);
        if (record == null)
            return NotFound(new ReversalActionResponseDto(false, $"Reversal record #{id} not found."));

        if (record.Status != FinancialReversalStatus.Pending)
            return BadRequest(new ReversalActionResponseDto(false, $"Reversal #{id} cannot be approved because its status is '{record.Status}'."));

        // Anti-Self-Approval Enforcement
        if (string.Equals(record.InitiatedBy, approver, StringComparison.OrdinalIgnoreCase))
        {
            return BadRequest(new ReversalActionResponseDto(false, "Separation of duties violation: The initiator cannot approve their own high-risk reversal."));
        }

        // Atomically execute the reversal mutation
        var execRequest = new ExecuteReversalRequestDto(
            record.EntityType,
            record.EntityId,
            record.ActionType,
            record.ReversedAmount,
            record.ReasonCategory,
            record.ReasonDescription,
            $"{record.IdempotencyKey}_approved",
            record.InitiatedBy
        );

        var result = await _reversalService.ExecuteReversalAsync(execRequest);
        if (!result.IsSuccess)
        {
            return BadRequest(new ReversalActionResponseDto(false, result.ErrorMessage ?? "Reversal execution failed."));
        }

        // Update pending record
        record.Status = FinancialReversalStatus.Completed;
        record.AuthorizedBy = approver;
        record.EffectiveAccountingDate = DateTime.UtcNow.Date;
        await _dbContext.SaveChangesAsync();

        await _auditService.LogAsync(
            action: "ReversalApproved",
            entity: record.EntityType.ToString(),
            entityId: record.EntityId.ToString(),
            oldValue: "Status: Pending",
            newValue: $"Status: Completed, AuthorizedBy: {approver}",
            description: $"Owner '{approver}' authorized pending high-risk reversal {record.ReversalReferenceNumber}.",
            performedBy: approver);

        return Ok(new ApproveReversalResponseDto(
            Success: true,
            Message: $"Reversal {record.ReversalReferenceNumber} has been successfully authorized and executed.",
            ReversalResult: result.Value!
        ));
    }

    /// <summary>
    /// Rejects a pending high-risk financial reversal without modifying any balances.
    /// </summary>
    [HttpPost("{id:int}/reject")]
    public async Task<IActionResult> RejectPendingReversal(int id, [FromBody] RejectReversalDto dto)
    {
        string? role = User.FindFirstValue(ClaimTypes.Role);
        string rejector = User?.Identity?.Name ?? "Owner";

        if (!RolePermissions.CanApproveHighRiskReversals(role))
        {
            return StatusCode(403, new ReversalActionResponseDto(false, "Only the Fleet Owner can reject high-risk financial reversals."));
        }

        var record = await _dbContext.FinancialReversalRecords.FindAsync(id);
        if (record == null)
            return NotFound(new ReversalActionResponseDto(false, $"Reversal record #{id} not found."));

        if (record.Status != FinancialReversalStatus.Pending)
            return BadRequest(new ReversalActionResponseDto(false, $"Reversal #{id} cannot be rejected because its status is '{record.Status}'."));

        record.Status = FinancialReversalStatus.Failed;
        record.AuthorizedBy = rejector;
        record.ReasonDescription += $" [Rejected by {rejector}: {dto?.Reason ?? "Declined"}]";
        await _dbContext.SaveChangesAsync();

        await _auditService.LogAsync(
            action: "ReversalRejected",
            entity: record.EntityType.ToString(),
            entityId: record.EntityId.ToString(),
            oldValue: "Status: Pending",
            newValue: "Status: Failed",
            description: $"Pending reversal {record.ReversalReferenceNumber} was rejected by '{rejector}'. Reason: {dto?.Reason}",
            performedBy: rejector);

        return Ok(new ReversalActionResponseDto(true, $"Reversal {record.ReversalReferenceNumber} was rejected."));
    }

    /// <summary>
    /// Retrieves immutable reversal ledger history for audit and transparency.
    /// </summary>
    [HttpGet("history")]
    [RequirePermission("financial.view", "financial.void_expense", "financial.reverse_allocation")]
    public async Task<IActionResult> GetHistory(
        [FromQuery] ReversalEntityType? entityType = null,
        [FromQuery] int? entityId = null)
    {
        var records = await _reversalService.GetReversalHistoryAsync(entityType, entityId);
        return Ok(records);
    }
}

public class RejectReversalDto
{
    public string? Reason { get; set; }
}

public record PendingReversalResponseDto(
    bool Success,
    bool PendingApproval,
    int ReversalRecordId,
    string ReversalReferenceNumber,
    string Message
);

public record ApproveReversalResponseDto(
    bool Success,
    string Message,
    ReversalResultDto ReversalResult
);

public record ReversalActionResponseDto(
    bool Success,
    string Message
);
