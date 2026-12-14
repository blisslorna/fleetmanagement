using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using FleetLedger.Application.Common;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Common;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Data;

namespace FleetLedger.Infrastructure.Services;

public partial class PaymentResolutionService(
    FleetLedgerDbContext dbContext,
    IDriverAssignmentService assignmentService,
    IAuditService auditService) : IPaymentResolutionService
{
    private readonly FleetLedgerDbContext _dbContext = dbContext;
    private readonly IDriverAssignmentService _assignmentService = assignmentService;
    private readonly IAuditService _auditService = auditService;

    public async Task<PaymentResolutionResultDto> ResolvePaymentAsync(PaymentResolutionRequestDto request)
    {
        var normalizedDepositor = DriverService.NormalizeAlias(request.DepositorName);
        if (string.IsNullOrWhiteSpace(normalizedDepositor))
        {
            return new PaymentResolutionResultDto(
                Status: PaymentResolutionStatus.Unmatched,
                DriverId: null,
                DriverName: null,
                DriverAliasId: null,
                MatchedAlias: null,
                VehicleId: null,
                VehicleRegistrationNumber: null,
                AssignmentId: null,
                EffectiveDailyTarget: null,
                Amount: request.Amount,
                TransactionDate: request.TransactionDate,
                VehicleFinancialSummary: null,
                ResolutionExplanation: "Depositor name is empty or invalid."
            );
        }

        // =========================================================================
        // LEVEL 1: Exact Normalized Alias Match (Takes Strict Precedence)
        // =========================================================================
        var exactAliases = await _dbContext.DriverPaymentNames
            .Include(a => a.Driver)
            .Where(a => a.NormalizedName == normalizedDepositor)
            .ToListAsync();

        Driver? matchedDriver = null;
        int? matchedAliasId = null;
        string? matchedAliasText = null;

        var distinctDrivers = exactAliases
            .Where(a => a.Driver != null)
            .GroupBy(a => a.DriverId)
            .Select(g => g.First())
            .ToList();

        if (distinctDrivers.Count > 1)
        {
            var candidates = distinctDrivers.Select(a => new ResolutionCandidateDriverDto(
                DriverId: a.DriverId,
                DriverName: a.Driver.FullName,
                MatchedAlias: a.RecognizedName,
                CurrentVehicleId: null,
                CurrentVehicleRegistration: null
            )).ToList();

            return new PaymentResolutionResultDto(
                Status: PaymentResolutionStatus.Ambiguous,
                DriverId: null,
                DriverName: null,
                DriverAliasId: null,
                MatchedAlias: null,
                VehicleId: null,
                VehicleRegistrationNumber: null,
                AssignmentId: null,
                EffectiveDailyTarget: null,
                Amount: request.Amount,
                TransactionDate: request.TransactionDate,
                VehicleFinancialSummary: null,
                ResolutionExplanation: $"Two drivers have matching payment aliases for depositor '{request.DepositorName}'. Manual owner review required.",
                AmbiguousCandidates: candidates
            );
        }

        if (distinctDrivers.Count == 1)
        {
            var single = distinctDrivers[0];
            matchedDriver = single.Driver;
            matchedAliasId = single.Id;
            matchedAliasText = single.RecognizedName;
        }
        else
        {
            // =========================================================================
            // LEVEL 2: Secondary / Candidate Matching (Subject to Ambiguity Check)
            // =========================================================================
            var candidates = await FindCandidateDriversAsync(request.DepositorName);

            if (candidates.Count > 1)
            {
                var candidateNames = string.Join(", ", candidates.Select(c => $"'{c.DriverName}' (Matched: '{c.MatchedAlias}')"));
                return new PaymentResolutionResultDto(
                    Status: PaymentResolutionStatus.Ambiguous,
                    DriverId: null,
                    DriverName: null,
                    DriverAliasId: null,
                    MatchedAlias: null,
                    VehicleId: null,
                    VehicleRegistrationNumber: null,
                    AssignmentId: null,
                    EffectiveDailyTarget: null,
                    Amount: request.Amount,
                    TransactionDate: request.TransactionDate,
                    VehicleFinancialSummary: null,
                    ResolutionExplanation: $"Two or more drivers matched depositor name '{request.DepositorName}': {candidateNames}. Manual owner review required.",
                    AmbiguousCandidates: candidates
                );
            }

            if (candidates.Count == 1)
            {
                var candidate = candidates[0];
                matchedDriver = await _dbContext.Drivers.FindAsync(candidate.DriverId);
                matchedAliasText = candidate.MatchedAlias;
            }
        }

        // LEVEL 2A: Fallback alias check against RawTransactionReference / narration when DepositorName didn't match
        if (matchedDriver == null && !string.IsNullOrWhiteSpace(request.RawTransactionReference))
        {
            var rawCandidates = await FindCandidateDriversAsync(request.RawTransactionReference);
            if (rawCandidates.Count == 1)
            {
                var candidate = rawCandidates[0];
                matchedDriver = await _dbContext.Drivers.FindAsync(candidate.DriverId);
                matchedAliasText = candidate.MatchedAlias;
            }
        }

        // LEVEL 2B: Phone Number Resolution Check
        if (matchedDriver == null && !string.IsNullOrWhiteSpace(request.RawTransactionReference))
        {
            var phoneMatch = MyRegex().Match(request.RawTransactionReference);
            if (phoneMatch.Success)
            {
                var digits = phoneMatch.Groups[1].Value;
                var driversWithPhone = await _dbContext.Drivers
                    .Where(d => d.Status == DriverStatus.Active && (d.PhoneNumber.EndsWith(digits) || d.PhoneNumber.Contains(digits)))
                    .ToListAsync();

                if (driversWithPhone.Count == 1)
                {
                    matchedDriver = driversWithPhone[0];
                    matchedAliasText = $"Phone ({matchedDriver.PhoneNumber})";
                }
            }
        }

        if (matchedDriver == null)
        {
            return new PaymentResolutionResultDto(
                Status: PaymentResolutionStatus.Unmatched,
                DriverId: null,
                DriverName: null,
                DriverAliasId: null,
                MatchedAlias: null,
                VehicleId: null,
                VehicleRegistrationNumber: null,
                AssignmentId: null,
                EffectiveDailyTarget: null,
                Amount: request.Amount,
                TransactionDate: request.TransactionDate,
                VehicleFinancialSummary: null,
                ResolutionExplanation: $"No driver was found for depositor {request.DepositorName}."
            );
        }

        // =========================================================================
        // LEVEL 3: Historical Vehicle Assignment Resolution on Transaction Date
        // =========================================================================
        var targetDate = request.TransactionDate.Date;
        var assignment = await _assignmentService.GetAssignmentAtDateAsync(matchedDriver.Id, targetDate);

        if (assignment == null)
        {
            // Driver recognized, but vehicle is unresolved on transaction date
            return new PaymentResolutionResultDto(
                Status: PaymentResolutionStatus.DriverMatchedVehicleUnresolved,
                DriverId: matchedDriver.Id,
                DriverName: matchedDriver.FullName,
                DriverAliasId: matchedAliasId,
                MatchedAlias: matchedAliasText,
                VehicleId: null,
                VehicleRegistrationNumber: null,
                AssignmentId: null,
                EffectiveDailyTarget: null,
                Amount: request.Amount,
                TransactionDate: request.TransactionDate,
                VehicleFinancialSummary: null,
                ResolutionExplanation: $"Driver '{matchedDriver.FullName}' recognized via alias '{matchedAliasText}', but no active vehicle assignment existed on {targetDate:yyyy-MM-dd} (was not assigned to any vehicle on that date)."
            );
        }

        // Section 10: Check if transaction explicitly references a vehicle registration
        var allVehicles = await _dbContext.Vehicles.AsNoTracking().ToListAsync();
        var rawCombined = $"{request.RawTransactionReference} {request.DepositorName}".ToUpperInvariant();
        var cleanRaw = WhitespaceDashRegex().Replace(rawCombined, "");

        foreach (var v in allVehicles)
        {
            var cleanReg = WhitespaceDashRegex().Replace(v.RegistrationNumber.ToUpperInvariant(), "");
            if (!string.IsNullOrEmpty(cleanReg) && cleanRaw.Contains(cleanReg))
            {
                if (v.Id != assignment.VehicleId)
                {
                    return new PaymentResolutionResultDto(
                        Status: PaymentResolutionStatus.DriverMatchedVehicleUnresolved,
                        DriverId: matchedDriver.Id,
                        DriverName: matchedDriver.FullName,
                        DriverAliasId: matchedAliasId,
                        MatchedAlias: matchedAliasText,
                        VehicleId: null,
                        VehicleRegistrationNumber: null,
                        AssignmentId: null,
                        EffectiveDailyTarget: null,
                        Amount: request.Amount,
                        TransactionDate: request.TransactionDate,
                        VehicleFinancialSummary: null,
                        ResolutionExplanation: $"Driver/vehicle assignment mismatch on transaction date. Driver {matchedDriver.FullName} was assigned to {assignment.Vehicle?.RegistrationNumber} on {targetDate:yyyy-MM-dd}, but transaction references {v.RegistrationNumber}."
                    );
                }
                break;
            }
        }

        // Vehicle successfully identified via historical assignment!
        var vehicle = assignment.Vehicle;
        decimal effectiveTarget = vehicle.ExpectedDailyRemittance > 0 
            ? vehicle.ExpectedDailyRemittance 
            : (vehicle.Route?.StandardDailyTarget ?? (assignment.DailyTarget > 0 ? assignment.DailyTarget : 0m));

        // Calculate cumulative financials on that date including this transaction
        var existingPaidToday = await _dbContext.Payments
            .Where(p => p.VehicleId == vehicle.Id
                     && p.PaymentDate.Date == targetDate
                     && p.Status == PaymentStatus.Confirmed)
            .SumAsync(p => (decimal?)p.Amount) ?? 0m;

        var existingCount = await _dbContext.Payments
            .CountAsync(p => p.VehicleId == vehicle.Id
                          && p.PaymentDate.Date == targetDate
                          && p.Status == PaymentStatus.Confirmed);

        decimal totalCumulative = existingPaidToday + request.Amount;
        decimal outstanding = Math.Max(0m, effectiveTarget - totalCumulative);
        decimal surplus = Math.Max(0m, totalCumulative - effectiveTarget);

        var financialSummary = new DailyVehicleFinancialSummaryDto(
            Date: targetDate,
            VehicleId: vehicle.Id,
            RegistrationNumber: vehicle.RegistrationNumber,
            DriverId: matchedDriver.Id,
            DriverName: matchedDriver.FullName,
            EffectiveTarget: effectiveTarget,
            RecognizedPayments: totalCumulative,
            Outstanding: outstanding,
            Surplus: surplus,
            PaymentCount: existingCount + 1
        );

        return new PaymentResolutionResultDto(
            Status: PaymentResolutionStatus.Matched,
            DriverId: matchedDriver.Id,
            DriverName: matchedDriver.FullName,
            DriverAliasId: matchedAliasId,
            MatchedAlias: matchedAliasText,
            VehicleId: vehicle.Id,
            VehicleRegistrationNumber: vehicle.RegistrationNumber,
            AssignmentId: assignment.Id,
            EffectiveDailyTarget: effectiveTarget,
            Amount: request.Amount,
            TransactionDate: request.TransactionDate,
            VehicleFinancialSummary: financialSummary,
            ResolutionExplanation: $"Successfully matched: Depositor '{request.DepositorName}' -> Driver '{matchedDriver.FullName}' -> Matatu '{vehicle.RegistrationNumber}' on {targetDate:yyyy-MM-dd} (Target: KES {effectiveTarget:N2}, Cumulative Paid: KES {totalCumulative:N2}, Outstanding: KES {outstanding:N2})."
        );
    }

    public async Task<Result<PaymentResolutionResultDto>> ApplyManualOverrideAsync(ManualOverrideResolutionDto overrideDto)
    {
        var transaction = await _dbContext.BankTransactions.FindAsync(overrideDto.BankTransactionId);
        if (transaction == null)
            return Result<PaymentResolutionResultDto>.Failure($"Bank transaction with ID {overrideDto.BankTransactionId} not found.");

        var driver = await _dbContext.Drivers.FindAsync(overrideDto.DriverId);
        if (driver == null)
            return Result<PaymentResolutionResultDto>.Failure($"Driver with ID {overrideDto.DriverId} not found.");

        var vehicle = await _dbContext.Vehicles.FindAsync(overrideDto.VehicleId);
        if (vehicle == null)
            return Result<PaymentResolutionResultDto>.Failure($"Vehicle with ID {overrideDto.VehicleId} not found.");

        var targetDate = transaction.TransactionDate.Date;

        // Check if assignment exists on that date for target information
        var assignment = await _assignmentService.GetAssignmentAtDateAsync(driver.Id, targetDate);
        decimal effectiveTarget = vehicle.ExpectedDailyRemittance > 0
            ? vehicle.ExpectedDailyRemittance
            : (vehicle.Route?.StandardDailyTarget ?? (assignment != null && assignment.DailyTarget > 0 ? assignment.DailyTarget : 0m));

        // Calculate cumulative financials on that date
        var existingPaidToday = await _dbContext.Payments
            .Where(p => p.VehicleId == vehicle.Id
                     && p.PaymentDate.Date == targetDate
                     && p.Status == PaymentStatus.Confirmed)
            .SumAsync(p => (decimal?)p.Amount) ?? 0m;

        var existingCount = await _dbContext.Payments
            .CountAsync(p => p.VehicleId == vehicle.Id
                          && p.PaymentDate.Date == targetDate
                          && p.Status == PaymentStatus.Confirmed);

        decimal totalCumulative = existingPaidToday + transaction.Amount;
        decimal outstanding = Math.Max(0m, effectiveTarget - totalCumulative);
        decimal surplus = Math.Max(0m, totalCumulative - effectiveTarget);

        var financialSummary = new DailyVehicleFinancialSummaryDto(
            Date: targetDate,
            VehicleId: vehicle.Id,
            RegistrationNumber: vehicle.RegistrationNumber,
            DriverId: driver.Id,
            DriverName: driver.FullName,
            EffectiveTarget: effectiveTarget,
            RecognizedPayments: totalCumulative,
            Outstanding: outstanding,
            Surplus: surplus,
            PaymentCount: existingCount + 1
        );

        // Record Auditable Manual Override
        await _auditService.LogAsync(
            action: "ManualPaymentOverride",
            entity: "BankTransaction",
            entityId: transaction.Id.ToString(),
            oldValue: $"AutomatedStatus: {transaction.Status}, Depositor: {transaction.DepositorName}",
            newValue: $"Driver: {driver.FullName} ({driver.Id}) -> Matatu: {vehicle.RegistrationNumber} ({vehicle.Id})",
            description: $"Manual override by {overrideDto.OverriddenBy}: {overrideDto.Reason}. Transaction: KES {transaction.Amount:N2} dated {targetDate:yyyy-MM-dd}");

        var result = new PaymentResolutionResultDto(
            Status: PaymentResolutionStatus.ManuallyAssigned,
            DriverId: driver.Id,
            DriverName: driver.FullName,
            DriverAliasId: null,
            MatchedAlias: $"Manual Override: {overrideDto.Reason}",
            VehicleId: vehicle.Id,
            VehicleRegistrationNumber: vehicle.RegistrationNumber,
            AssignmentId: assignment?.Id,
            EffectiveDailyTarget: effectiveTarget,
            Amount: transaction.Amount,
            TransactionDate: transaction.TransactionDate,
            VehicleFinancialSummary: financialSummary,
            ResolutionExplanation: $"Manual override applied by {overrideDto.OverriddenBy}. Assigned to driver '{driver.FullName}' and vehicle '{vehicle.RegistrationNumber}'. Reason: {overrideDto.Reason}.",
            IsManualOverride: true,
            OverriddenBy: overrideDto.OverriddenBy,
            OverrideReason: overrideDto.Reason
        );

        return Result<PaymentResolutionResultDto>.Success(result);
    }

    public async Task<IReadOnlyList<ResolutionCandidateDriverDto>> FindCandidateDriversAsync(string depositorName)
    {
        var normalizedDepositor = DriverService.NormalizeAlias(depositorName);
        if (string.IsNullOrWhiteSpace(normalizedDepositor))
            return [];

        var tokens = normalizedDepositor.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0)
            return [];

        var allDrivers = await _dbContext.Drivers
            .Include(d => d.PaymentNames)
            .Include(d => d.Assignments)
                .ThenInclude(a => a.Vehicle)
            .Where(d => d.Status == DriverStatus.Active)
            .ToListAsync();

        var today = BusinessTime.GetCurrentBusinessDateEat();
        var candidates = new List<ResolutionCandidateDriverDto>();

        static bool IsStrongNameMatch(string normalizedInput, string[] inputTokens, string normalizedTarget)
        {
            if (string.IsNullOrWhiteSpace(normalizedTarget))
                return false;

            if (string.Equals(normalizedInput, normalizedTarget, StringComparison.Ordinal))
                return true;

            var targetTokens = normalizedTarget.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (targetTokens.Length == 0)
                return false;

            // Never allow a single common word (e.g. "JOHN") to fuzzy-match a multi-word driver name
            int overlap = inputTokens.Intersect(targetTokens, StringComparer.Ordinal).Count();
            if (overlap < 2)
                return false;

            // Accept when all tokens of a multi-word alias/name appear in the narration, or all input tokens match with strong Jaccard overlap
            bool fullTargetInInput = targetTokens.Length >= 2 && targetTokens.All(t => inputTokens.Contains(t, StringComparer.Ordinal));
            if (fullTargetInInput)
                return true;

            int union = inputTokens.Union(targetTokens, StringComparer.Ordinal).Count();
            double jaccard = union > 0 ? (double)overlap / union : 0.0;
            bool fullInputInTarget = inputTokens.All(t => targetTokens.Contains(t, StringComparer.Ordinal));
            return fullInputInTarget && jaccard >= 0.65;
        }

        foreach (var driver in allDrivers)
        {
            var activeAssignment = driver.Assignments
                .FirstOrDefault(a => a.StartDate.Date <= today && (!a.EndDate.HasValue || a.EndDate.Value.Date >= today));

            string? matchedAlias = null;

            // Check if any alias has exact or strong multi-token match
            foreach (var alias in driver.PaymentNames)
            {
                if (IsStrongNameMatch(normalizedDepositor, tokens, alias.NormalizedName))
                {
                    matchedAlias = alias.RecognizedName;
                    break;
                }
            }

            // Check if driver's full name has exact or strong multi-token match
            if (matchedAlias == null)
            {
                var driverNormalized = DriverService.NormalizeAlias(driver.FullName);
                if (IsStrongNameMatch(normalizedDepositor, tokens, driverNormalized))
                {
                    matchedAlias = driver.FullName;
                }
            }

            if (matchedAlias != null)
            {
                candidates.Add(new ResolutionCandidateDriverDto(
                    DriverId: driver.Id,
                    DriverName: driver.FullName,
                    MatchedAlias: matchedAlias,
                    CurrentVehicleId: activeAssignment?.VehicleId,
                    CurrentVehicleRegistration: activeAssignment?.Vehicle?.RegistrationNumber
                ));
            }
        }

        return candidates;
    }

    [GeneratedRegex(@"(?:\+?254|0)(\d{9})")]
    private static partial Regex MyRegex();

    [GeneratedRegex(@"[\s\-_]+")]
    private static partial Regex WhitespaceDashRegex();
}
