using System;
using FleetLedger.Domain.Common;

namespace FleetLedger.Domain.Entities;

public class DailyDigestLog : BaseEntity
{
    public DateOnly DigestDate { get; set; }
    public DateTime SentAtUtc { get; set; } = DateTime.UtcNow;
    public string Channel { get; set; } = "InApp";
    public string SummaryJson { get; set; } = "{}";
}
