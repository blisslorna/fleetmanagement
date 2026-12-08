using System;
using System.Collections.Generic;
using FleetLedger.Domain.Common;

namespace FleetLedger.Domain.Entities;

public class PublicHoliday : BaseEntity
{
    public DateOnly Date { get; set; }
    public string Name { get; set; } = string.Empty;
    public bool IsRecurringAnnual { get; set; }
    public string? Notes { get; set; }

    public ICollection<PublicHolidayOccurrenceDecision> OccurrenceDecisions { get; set; } = [];
}
