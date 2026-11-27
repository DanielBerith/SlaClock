using SlaClock.Domain.Calendars;
using static SlaClock.UnitTests.TestData;

namespace SlaClock.UnitTests.Calendars;

public sealed class BusinessTimeCalculatorTests
{
    private static readonly TimeSpan OneHour = TimeSpan.FromMinutes(60);
    private static readonly TimeSpan TwoHours = TimeSpan.FromMinutes(120);

    [Fact]
    public void Ticket_logged_before_opening_starts_counting_at_opening()
    {
        var due = Calculator().AddBusinessTime(At("2026-03-02T07:30Z"), OneHour);

        Assert.Equal(At("2026-03-02T10:00Z"), due);
    }

    [Fact]
    public void Ticket_logged_after_closing_starts_counting_next_business_morning()
    {
        var due = Calculator().AddBusinessTime(At("2026-03-02T18:00Z"), OneHour);

        Assert.Equal(At("2026-03-03T10:00Z"), due);
    }

    [Fact]
    public void Ticket_logged_on_a_weekend_starts_counting_on_monday()
    {
        var due = Calculator().AddBusinessTime(At("2026-03-07T11:00Z"), OneHour);

        Assert.Equal(At("2026-03-09T10:00Z"), due);
    }

    [Fact]
    public void Ticket_logged_exactly_at_closing_time_starts_counting_next_morning()
    {
        var due = Calculator().AddBusinessTime(At("2026-03-02T17:00Z"), TimeSpan.FromMinutes(30));

        Assert.Equal(At("2026-03-03T09:30Z"), due);
    }

    [Fact]
    public void Target_spanning_a_weekend_skips_saturday_and_sunday()
    {
        // Friday 16:00 + 2h: one hour on Friday, one hour on Monday.
        var due = Calculator().AddBusinessTime(At("2026-03-06T16:00Z"), TwoHours);

        Assert.Equal(At("2026-03-09T10:00Z"), due);
    }

    [Fact]
    public void Holiday_in_the_middle_is_skipped()
    {
        // Tuesday 16:00 + 2h with Wednesday a holiday: one hour Tuesday, one hour Thursday.
        var due = Calculator("2026-03-04").AddBusinessTime(At("2026-03-03T16:00Z"), TwoHours);

        Assert.Equal(At("2026-03-05T10:00Z"), due);
    }

    [Fact]
    public void Deadline_landing_exactly_on_closing_time_stays_on_that_day()
    {
        var due = Calculator().AddBusinessTime(At("2026-03-02T15:00Z"), TwoHours);

        Assert.Equal(At("2026-03-02T17:00Z"), due);
    }

    [Fact]
    public void Multi_day_target_that_fills_whole_days_ends_at_closing_time()
    {
        // 960 minutes = two full business days.
        var due = Calculator().AddBusinessTime(At("2026-03-02T09:00Z"), TimeSpan.FromMinutes(960));

        Assert.Equal(At("2026-03-03T17:00Z"), due);
    }

    [Fact]
    public void Business_time_between_counts_only_open_hours()
    {
        var calculator = Calculator("2026-03-04");

        Assert.Equal(TwoHours, calculator.BusinessTimeBetween(At("2026-03-06T16:00Z"), At("2026-03-09T10:00Z")));
        Assert.Equal(TwoHours, calculator.BusinessTimeBetween(At("2026-03-03T16:00Z"), At("2026-03-05T10:00Z")));
        Assert.Equal(TimeSpan.Zero, calculator.BusinessTimeBetween(At("2026-03-06T17:00Z"), At("2026-03-09T09:00Z")));
    }

    [Fact]
    public void Business_time_between_is_negative_when_the_end_is_earlier()
    {
        var elapsed = Calculator().BusinessTimeBetween(At("2026-03-09T10:00Z"), At("2026-03-06T16:00Z"));

        Assert.Equal(-TwoHours, elapsed);
    }

    [Fact]
    public void Subtract_is_the_inverse_of_add()
    {
        var calculator = Calculator("2026-03-04");

        Assert.Equal(At("2026-03-06T16:00Z"), calculator.SubtractBusinessTime(At("2026-03-09T10:00Z"), TwoHours));
        Assert.Equal(At("2026-03-03T16:00Z"), calculator.SubtractBusinessTime(At("2026-03-05T10:00Z"), TwoHours));
        Assert.Equal(At("2026-03-06T16:30Z"), calculator.SubtractBusinessTime(At("2026-03-09T09:00Z"), TimeSpan.FromMinutes(30)));
    }

    [Fact]
    public void Opening_hours_are_local_to_the_calendar_time_zone_across_daylight_saving()
    {
        // New York: 09:00 EST is 14:00Z; DST starts Sunday 8 March 2026, so Monday 09:00 EDT is 13:00Z.
        var calculator = new BusinessTimeCalculator(Calendar("America/New_York"));

        Assert.Equal(At("2026-03-02T15:00Z"), calculator.AddBusinessTime(At("2026-03-02T13:00Z"), OneHour));

        // Friday 16:00 EST (21:00Z) + 2h: one hour Friday, then Monday 09:00-10:00 EDT (14:00Z).
        Assert.Equal(At("2026-03-09T14:00Z"), calculator.AddBusinessTime(At("2026-03-06T21:00Z"), TwoHours));
    }

    [Fact]
    public void Calendar_with_invalid_opening_hours_is_rejected()
    {
        var result = BusinessCalendar.Create("Bad", "UTC", new TimeOnly(17, 0), new TimeOnly(9, 0), Weekdays, null);

        Assert.True(result.IsFailure);
        Assert.Equal(BusinessCalendarErrors.InvalidOpeningHours, result.Error);
    }
}
