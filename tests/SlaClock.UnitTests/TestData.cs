using System.Globalization;
using SlaClock.Domain.Calendars;
using SlaClock.Domain.Customers;
using SlaClock.Domain.Policies;

namespace SlaClock.UnitTests;

/// <summary>
/// Reference week used throughout: Monday 2 March 2026 to Monday 9 March 2026.
/// Business hours are 09:00-17:00 UTC, Monday to Friday (480 business minutes per day).
/// </summary>
internal static class TestData
{
    public static readonly DayOfWeek[] Weekdays =
        [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday];

    public static DateTimeOffset At(string iso) =>
        DateTimeOffset.Parse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);

    public static BusinessCalendar Calendar(params string[] holidays) => Calendar("UTC", holidays);

    public static BusinessCalendar Calendar(string timeZoneId, params string[] holidays)
    {
        var result = BusinessCalendar.Create(
            "Test",
            timeZoneId,
            new TimeOnly(9, 0),
            new TimeOnly(17, 0),
            Weekdays,
            holidays.Select(h => new HolidayDefinition(DateOnly.Parse(h, CultureInfo.InvariantCulture), "Holiday")).ToList());

        return result.Value;
    }

    public static BusinessTimeCalculator Calculator(params string[] holidays) => new(Calendar(holidays));

    /// <summary>Low 480/2400, Medium 240/1440, High 120/960, Critical 60/480 (first response/resolution).</summary>
    public static SlaPolicy StandardPolicy() =>
        SlaPolicy.Create(
            "Standard",
            null,
            [
                new(Priority.Low, 480, 2400),
                new(Priority.Medium, 240, 1440),
                new(Priority.High, 120, 960),
                new(Priority.Critical, 60, 480),
            ]).Value;

    public static Customer CustomerOn(SlaPolicy policy) => Customer.Create("Acme", policy.Id).Value;
}
