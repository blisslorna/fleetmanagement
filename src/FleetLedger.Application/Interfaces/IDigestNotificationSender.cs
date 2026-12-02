using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace FleetLedger.Application.Interfaces;

public record DigestShortfallVehicleDto(
    string RegistrationNumber,
    string DriverName,
    decimal ExpectedAmount,
    decimal ReceivedAmount,
    decimal ShortfallAmount
);

public record DigestComplianceAlertDto(
    string RegistrationNumber,
    string DocumentType,
    string ExpiryDate,
    int DaysRemaining
);

public record DailyDigestDto(
    DateOnly Date,
    decimal TotalExpected,
    decimal TotalCollected,
    decimal CashCollected,
    decimal MpesaCollected,
    decimal BankCollected,
    decimal CollectionRatePct,
    int PendingReviewCount,
    decimal PendingReviewAmount,
    IReadOnlyList<DigestShortfallVehicleDto> ShortfallVehicles,
    IReadOnlyList<string> GroundedVehicles,
    IReadOnlyList<DigestComplianceAlertDto> ExpiringCompliance7Days
);

public interface IDigestNotificationSender
{
    Task<string> SendDigestAsync(DailyDigestDto digest, CancellationToken cancellationToken = default);
}
