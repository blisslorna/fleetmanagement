using System;
using System.Collections.Generic;

namespace FleetLedger.Application.DTOs;

public enum ActionCenterCategory
{
    HolidayTargets,
    Accounting,
    FleetOps,
    System
}

public enum ActionCenterUrgency
{
    UrgentToday,
    Upcoming,
    Info
}

public enum ActionCenterActionType
{
    OpenModal,
    NavigateUrl
}

public class ActionCenterResponseDto
{
    public int TotalActionableCount { get; set; }
    public int UrgentTodayCount { get; set; }
    public Dictionary<string, int> CountsByCategory { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<ActionCenterItemDto> Items { get; set; } = [];
}

public class ActionCenterItemDto
{
    public string Id { get; set; } = string.Empty;
    public ActionCenterCategory Category { get; set; }
    public ActionCenterUrgency Urgency { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Subtitle { get; set; } = string.Empty;
    public string TimingLabel { get; set; } = string.Empty;
    public ActionCenterActionType ActionType { get; set; }
    public string ActionLabel { get; set; } = string.Empty;
    public string ActionTarget { get; set; } = string.Empty;
    public bool IsPersistent { get; set; } = true;
    public int SortOrder { get; set; }
}
