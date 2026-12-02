using System;
using FleetLedger.Domain.Common;

namespace FleetLedger.Domain.Entities;

public class WebhookAuditLog : BaseEntity
{
    public string SourceChannel { get; set; } = "Bank";
    public string Endpoint { get; set; } = string.Empty;
    public string EventType { get; set; } = "Payment";
    public string? ExternalTransactionId { get; set; }
    public int HttpStatusCode { get; set; }
    public string Outcome { get; set; } = "Created";
    public string RawPayload { get; set; } = string.Empty;
    public string? ErrorMessage { get; set; }
    public long ElapsedMs { get; set; }
    public string? RemoteIp { get; set; }
}
