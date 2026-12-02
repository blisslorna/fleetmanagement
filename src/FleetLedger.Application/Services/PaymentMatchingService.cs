using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Common;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;

namespace FleetLedger.Application.Services;

public partial class PaymentMatchingService(IDriverAssignmentService assignmentService) : IPaymentMatchingService
{
    private readonly IDriverAssignmentService _assignmentService = assignmentService;

    /// <summary>
    /// Strips punctuation, collapses consecutive whitespace, and converts to uppercase.
    /// </summary>
    public string NormalizeName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return string.Empty;

        // Remove punctuation and special characters
        var cleaned = MyRegex().Replace(name, " ");
        // Collapse whitespace
        cleaned = Regex.Replace(cleaned, @"\s+", " ").Trim();
        return cleaned.ToUpperInvariant();
    }

    /// <summary>
    /// Calculates similarity score between 0.00 and 100.00 using token overlap and Levenshtein distance.
    /// </summary>
    public decimal CalculateSimilarityScore(string source, string target)
    {
        var s1 = NormalizeName(source);
        var s2 = NormalizeName(target);

        if (string.IsNullOrEmpty(s1) || string.IsNullOrEmpty(s2))
            return 0m;

        if (s1 == s2)
            return 100m;

        // Token set check (handles "KAMAU JOHN" vs "JOHN KAMAU")
        var tokens1 = new HashSet<string>(s1.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        var tokens2 = new HashSet<string>(s2.Split(' ', StringSplitOptions.RemoveEmptyEntries));

        if (tokens1.SetEquals(tokens2))
            return 98m; // Same words, different order

        var intersectionCount = tokens1.Intersect(tokens2).Count();
        var unionCount = tokens1.Union(tokens2).Count();
        var jaccard = (decimal)intersectionCount / unionCount;

        // Levenshtein distance calculation
        int distance = ComputeLevenshteinDistance(s1, s2);
        int maxLength = Math.Max(s1.Length, s2.Length);
        decimal levSimilarity = (1m - ((decimal)distance / maxLength)) * 100m;

        decimal combined = (jaccard * 40m) + (levSimilarity * 0.6m);
        decimal finalScore = Math.Max(levSimilarity, combined);
        return Math.Round(Math.Clamp(finalScore, 0m, 100m), 2);
    }

    private static int ComputeLevenshteinDistance(string s, string t)
    {
        int n = s.Length;
        int m = t.Length;
        int[,] d = new int[n + 1, m + 1];

        if (n == 0) return m;
        if (m == 0) return n;

        for (int i = 0; i <= n; d[i, 0] = i++) { }
        for (int j = 0; j <= m; d[0, j] = j++) { }

        for (int i = 1; i <= n; i++)
        {
            for (int j = 1; j <= m; j++)
            {
                int cost = (t[j - 1] == s[i - 1]) ? 0 : 1;
                d[i, j] = Math.Min(
                    Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1),
                    d[i - 1, j - 1] + cost);
            }
        }
        return d[n, m];
    }

    public async Task<MatchResultDto> EvaluateTransactionMatchAsync(
        BankTransaction transaction,
        IReadOnlyList<Driver> driversWithAliases)
    {
        if (string.IsNullOrWhiteSpace(transaction.DepositorName))
        {
            return new MatchResultDto(
                HasMatch: false,
                MatchedDriverId: null,
                MatchedDriverName: null,
                MatchedVehicleId: null,
                MatchedVehicleReg: null,
                MatchingMethod: PaymentMatchingMethod.ManualAssignment,
                ConfidenceLevel: MatchConfidence.None,
                ConfidenceScore: 0m,
                ResultingStatus: BankTransactionStatus.Unmatched,
                Explanation: "Depositor name is empty in transaction record."
            );
        }

        string rawName = transaction.DepositorName;
        string normalizedName = NormalizeName(rawName);

        // Level 1: Exact Name Match against Driver.FullName
        var exactDriver = driversWithAliases.FirstOrDefault(d => d.FullName.Equals(rawName, StringComparison.OrdinalIgnoreCase));
        if (exactDriver != null)
        {
            return await ResolveAssignmentAndBuildResultAsync(
                transaction, exactDriver, PaymentMatchingMethod.ExactName, MatchConfidence.High, 100m,
                $"Exact name match for '{exactDriver.FullName}'");
        }

        // Level 2: Normalized Name Match against Driver.FullName
        var normalizedDriver = driversWithAliases.FirstOrDefault(d => NormalizeName(d.FullName) == normalizedName);
        if (normalizedDriver != null)
        {
            return await ResolveAssignmentAndBuildResultAsync(
                transaction, normalizedDriver, PaymentMatchingMethod.NormalizedName, MatchConfidence.High, 99m,
                $"Normalized match between '{rawName}' and '{normalizedDriver.FullName}'");
        }

        // Level 3: Registered Alias Match in driver_payment_names
        foreach (var driver in driversWithAliases)
        {
            var matchedAlias = driver.PaymentNames.FirstOrDefault(pn =>
                pn.RecognizedName.Equals(rawName, StringComparison.OrdinalIgnoreCase) ||
                NormalizeName(pn.RecognizedName) == normalizedName ||
                pn.NormalizedName == normalizedName);

            if (matchedAlias != null)
            {
                return await ResolveAssignmentAndBuildResultAsync(
                    transaction, driver, PaymentMatchingMethod.Alias, MatchConfidence.High, 98m,
                    $"Matched registered alias '{matchedAlias.RecognizedName}' for driver '{driver.FullName}'");
            }
        }

        // Level 4: Possible / Fuzzy Match
        CandidateDriverDto? bestCandidate = null;
        decimal highestScore = 0m;

        foreach (var driver in driversWithAliases)
        {
            // Compare against full name
            decimal nameScore = CalculateSimilarityScore(rawName, driver.FullName);
            if (nameScore > highestScore)
            {
                highestScore = nameScore;
                bestCandidate = new CandidateDriverDto(
                    driver.Id, driver.FullName, driver.FullName, nameScore,
                    nameScore >= 75m ? MatchConfidence.Medium : MatchConfidence.Low,
                    PaymentMatchingMethod.ReviewedMatch);
            }

            // Compare against aliases
            foreach (var alias in driver.PaymentNames)
            {
                decimal aliasScore = CalculateSimilarityScore(rawName, alias.RecognizedName);
                if (aliasScore > highestScore)
                {
                    highestScore = aliasScore;
                    bestCandidate = new CandidateDriverDto(
                        driver.Id, driver.FullName, alias.RecognizedName, aliasScore,
                        aliasScore >= 75m ? MatchConfidence.Medium : MatchConfidence.Low,
                        PaymentMatchingMethod.ReviewedMatch);
                }
            }
        }

        if (bestCandidate != null && highestScore >= 75m)
        {
            // Pending Review: Likely match but owner must verify
            var candidateDriver = driversWithAliases.First(d => d.Id == bestCandidate.DriverId);
            var assignedVehicle = await _assignmentService.GetAssignedVehicleAtDateAsync(candidateDriver.Id, transaction.TransactionDate);

            return new MatchResultDto(
                HasMatch: false,
                MatchedDriverId: null,
                MatchedDriverName: candidateDriver.FullName,
                MatchedVehicleId: assignedVehicle?.Id,
                MatchedVehicleReg: assignedVehicle?.RegistrationNumber,
                MatchingMethod: PaymentMatchingMethod.ReviewedMatch,
                ConfidenceLevel: MatchConfidence.Medium,
                ConfidenceScore: highestScore,
                ResultingStatus: BankTransactionStatus.PendingReview,
                Explanation: $"Possible match with '{candidateDriver.FullName}' ({highestScore}% confidence). Owner confirmation required.",
                Candidate: bestCandidate
            );
        }

        // Level 5: Unmatched
        return new MatchResultDto(
            HasMatch: false,
            MatchedDriverId: null,
            MatchedDriverName: null,
            MatchedVehicleId: null,
            MatchedVehicleReg: null,
            MatchingMethod: PaymentMatchingMethod.ManualAssignment,
            ConfidenceLevel: MatchConfidence.None,
            ConfidenceScore: highestScore,
            ResultingStatus: BankTransactionStatus.Unmatched,
            Explanation: "No matching driver or recognized alias found. Money not automatically assigned."
        );
    }

    private async Task<MatchResultDto> ResolveAssignmentAndBuildResultAsync(
        BankTransaction transaction,
        Driver driver,
        PaymentMatchingMethod method,
        MatchConfidence confidence,
        decimal score,
        string explanationPrefix)
    {
        // Check historical assignment on transaction date
        var vehicle = await _assignmentService.GetAssignedVehicleAtDateAsync(driver.Id, transaction.TransactionDate);

        if (vehicle == null)
        {
            // Driver is identified, but has no active vehicle assignment on transaction date
            return new MatchResultDto(
                HasMatch: false,
                MatchedDriverId: driver.Id,
                MatchedDriverName: driver.FullName,
                MatchedVehicleId: null,
                MatchedVehicleReg: null,
                MatchingMethod: method,
                ConfidenceLevel: confidence,
                ConfidenceScore: score,
                ResultingStatus: BankTransactionStatus.PendingReview,
                Explanation: $"{explanationPrefix}. However, {driver.FullName} has no vehicle assignment on {transaction.TransactionDate:yyyy-MM-dd}. Requires manual vehicle assignment."
            );
        }

        return new MatchResultDto(
            HasMatch: true,
            MatchedDriverId: driver.Id,
            MatchedDriverName: driver.FullName,
            MatchedVehicleId: vehicle.Id,
            MatchedVehicleReg: vehicle.RegistrationNumber,
            MatchingMethod: method,
            ConfidenceLevel: confidence,
            ConfidenceScore: score,
            ResultingStatus: BankTransactionStatus.Matched,
            Explanation: $"{explanationPrefix}. Assigned to {vehicle.RegistrationNumber} based on historical assignment on {transaction.TransactionDate:yyyy-MM-dd}."
        );
    }

    public Task<Result<Payment>> ConfirmMatchAsync(int transactionId, int driverId, int vehicleId, string reviewedBy, string? notes = null)
    {
        // Implementation will be wired to DbContext in Infrastructure/Service
        throw new NotImplementedException("Handled via DbContext orchestration in Application/Infrastructure service.");
    }

    public Task<Result> MarkAsUnmatchedAsync(int transactionId, string reviewedBy, string? notes = null)
    {
        throw new NotImplementedException("Handled via DbContext orchestration.");
    }

    public Task<Result> RejectTransactionAsync(int transactionId, string reviewedBy, string? reason = null)
    {
        throw new NotImplementedException("Handled via DbContext orchestration.");
    }

    [GeneratedRegex(@"[^\w\s]")]
    private static partial Regex MyRegex();
}
