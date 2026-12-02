using System;

namespace FleetLedger.Application.Common;

public static class PrepaymentAccountingCodes
{
    public const string VehiclePrepaymentLiabilityAccount = "2120";
    public const string OperatingRemittanceRevenueAccount = "4010";
}

public static class BusinessTime
{
    private static readonly TimeZoneInfo EatTimeZone = ResolveEatTimeZone();

    private static TimeZoneInfo ResolveEatTimeZone()
    {
        foreach (var id in new[] { "Africa/Nairobi", "East Africa Standard Time" })
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(id);
            }
            catch (TimeZoneNotFoundException)
            {
            }
            catch (InvalidTimeZoneException)
            {
            }
        }
        return TimeZoneInfo.CreateCustomTimeZone("EAT", TimeSpan.FromHours(3), "East Africa Time", "East Africa Time");
    }

    /// <summary>
    /// Returns the authoritative current operating business date in East Africa Time (UTC+3).
    /// </summary>
    public static DateTime GetCurrentBusinessDateEat(DateTime? utcNow = null)
    {
        var utc = utcNow.HasValue
            ? (utcNow.Value.Kind == DateTimeKind.Utc ? utcNow.Value : DateTime.SpecifyKind(utcNow.Value, DateTimeKind.Utc))
            : DateTime.UtcNow;

        return TimeZoneInfo.ConvertTimeFromUtc(utc, EatTimeZone).Date;
    }

    /// <summary>
    /// Converts a DateTime to its East Africa Time business calendar date.
    /// </summary>
    public static DateTime ToBusinessDateEat(DateTime value)
    {
        return value.Kind == DateTimeKind.Utc
            ? TimeZoneInfo.ConvertTimeFromUtc(value, EatTimeZone).Date
            : value.Date;
    }
}
