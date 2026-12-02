using System.Collections.Generic;
using System.Threading.Tasks;
using FleetLedger.Application.DTOs;
using FleetLedger.Domain.Common;
using FleetLedger.Domain.Entities;

namespace FleetLedger.Application.Interfaces;

public interface IPaymentMatchingService
{
    string NormalizeName(string name);
    decimal CalculateSimilarityScore(string source, string target);
    Task<MatchResultDto> EvaluateTransactionMatchAsync(BankTransaction transaction, IReadOnlyList<Driver> driversWithAliases);
    Task<Result<Payment>> ConfirmMatchAsync(int transactionId, int driverId, int vehicleId, string reviewedBy, string? notes = null);
    Task<Result> MarkAsUnmatchedAsync(int transactionId, string reviewedBy, string? notes = null);
    Task<Result> RejectTransactionAsync(int transactionId, string reviewedBy, string? reason = null);
}
