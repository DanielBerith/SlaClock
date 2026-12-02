using System.Globalization;
using SlaClock.Domain.Calendars;
using SlaClock.Domain.Policies;
using static SlaClock.UnitTests.TestData;

namespace SlaClock.UnitTests.Calendars;

public sealed class BusinessTimeCalculatorScenarioTests
{
    [Fact]
    public void A_zero_duration_returns_the_start_unchanged_even_outside_hours()
    {
        var calculator = Calculator();
        var saturday = At("2026-03-07T11:00Z");

        Assert.Equal(saturday, calculator.AddBusinessTime(saturday, TimeSpan.Zero));
        Assert.Equal(saturday, calculator.SubtractBusinessTime(saturday, TimeSpan.Zero));
    }

    [Fact]
    public void Negative_durations_are_rejected()
    {
        var calculator = Calculator();
        var monday = At("2026-03-02T10:00Z");

        Assert.Throws<ArgumentOutOfRangeException>(() => calculator.AddBusinessTime(monday, TimeSpan.FromMinutes(-1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => calculator.SubtractBusinessTime(monday, TimeSpan.FromMinutes(-1)));
    }

    [Fact]
    public void A_null_calendar_is_rejected()
    {
        Assert.Throws<ArgumentNullException>(() => new BusinessTimeCalculator(null!));
    }

    [Fact]
    public void A_run_of_holidays_over_the_new_year_is_skipped()
    {
        // Thursday 24 December 2026, 16:00. Friday 25th and every working day until Friday 1 January
        // are holidays, so the second hour is worked on Monday 4 January 2027.
        var calculator = Calculator("2026-12-25", "2026-12-28", "2026-12-29", "2026-12-30", "2026-12-31", "2027-01-01");

        var due = calculator.AddBusinessTime(At("2026-12-24T16:00Z"), TimeSpan.FromMinutes(120));

        Assert.Equal(At("2027-01-04T10:00Z"), due);
        Assert.Equal(TimeSpan.FromMinutes(120), calculator.BusinessTimeBetween(At("2026-12-24T16:00Z"), due));
    }

    [Fact]
    public void A_holiday_on_a_weekend_changes_nothing()
    {
        var withHoliday = Calculator("2026-03-07");
        var without = Calculator();
        var start = At("2026-03-06T16:00Z");

        Assert.Equal(
            without.AddBusinessTime(start, TimeSpan.FromMinutes(120)),
            withHoliday.AddBusinessTime(start, TimeSpan.FromMinutes(120)));
    }

    [Fact]
    public void A_weekend_only_calendar_works_saturdays_and_sundays()
    {
        var calendar = BusinessCalendar.Create(
            "Weekend desk", "UTC", new TimeOnly(10, 0), new TimeOnly(14, 0), [DayOfWeek.Saturday, DayOfWeek.Sunday], null).Value;
        var calculator = new BusinessTimeCalculator(calendar);

        // Friday noon: Saturday gives 240 minutes, the remaining 60 end at Sunday 11:00.
        var due = calculator.AddBusinessTime(At("2026-03-06T12:00Z"), TimeSpan.FromMinutes(300));

        Assert.Equal(At("2026-03-08T11:00Z"), due);
        Assert.False(calculator.IsWorkingDay(new DateOnly(2026, 3, 9)));
    }

    [Fact]
    public void Opening_hours_that_are_not_whole_hours_are_respected()
    {
        var calendar = BusinessCalendar.Create(
            "Mornings", "UTC", new TimeOnly(8, 30), new TimeOnly(12, 15), Weekdays, null).Value;
        var calculator = new BusinessTimeCalculator(calendar);

        // 15 minutes left on Monday, 15 more on Tuesday from 08:30.
        Assert.Equal(At("2026-03-03T08:45Z"), calculator.AddBusinessTime(At("2026-03-02T12:00Z"), TimeSpan.FromMinutes(30)));
        Assert.Equal(TimeSpan.FromMinutes(225), calculator.BusinessTimeBetween(At("2026-03-02T00:00Z"), At("2026-03-03T00:00Z")));
    }

    [Fact]
    public void The_largest_allowed_target_is_calculated()
    {
        // 525,600 minutes = 1,095 business days = 219 five-day weeks, ending on a Friday at closing.
        var calculator = Calculator();
        var start = At("2026-03-02T09:00Z");

        var due = calculator.AddBusinessTime(start, TimeSpan.FromMinutes(SlaPolicy.MaxTargetMinutes));

        Assert.Equal(At("2026-03-02T17:00Z").AddDays((219 * 7) - 3), due);
        Assert.Equal(TimeSpan.FromMinutes(SlaPolicy.MaxTargetMinutes), calculator.BusinessTimeBetween(start, due));
    }

    [Theory]
    [InlineData("2026-03-02", true)] // Monday
    [InlineData("2026-03-04", false)] // Wednesday holiday
    [InlineData("2026-03-06", true)] // Friday
    [InlineData("2026-03-07", false)] // Saturday
    [InlineData("2026-03-08", false)] // Sunday
    public void Working_days_exclude_weekends_and_holidays(string date, bool expected)
    {
        var calculator = Calculator("2026-03-04");

        Assert.Equal(expected, calculator.IsWorkingDay(DateOnly.Parse(date, CultureInfo.InvariantCulture)));
    }

    [Theory]
    [InlineData("2026-03-02T10:00Z", "2026-03-02T10:00Z", 0)]
    [InlineData("2026-03-02T10:00Z", "2026-03-02T10:30Z", 30)]
    [InlineData("2026-03-02T07:00Z", "2026-03-02T20:00Z", 480)]
    [InlineData("2026-03-02T16:30Z", "2026-03-03T09:30Z", 60)]
    [InlineData("2026-03-07T00:00Z", "2026-03-08T23:59Z", 0)]
    [InlineData("2026-03-02T09:00Z", "2026-03-09T09:00Z", 2400)]
    public void Business_time_between_examples(string from, string to, int expectedMinutes)
    {
        Assert.Equal(TimeSpan.FromMinutes(expectedMinutes), Calculator().BusinessTimeBetween(At(from), At(to)));
    }

    [Fact]
    public void Sub_minute_precision_is_preserved()
    {
        var calculator = Calculator();
        var start = At("2026-03-02T09:00:30.25Z");

        var due = calculator.AddBusinessTime(start, TimeSpan.FromMinutes(60));

        Assert.Equal(At("2026-03-02T10:00:30.25Z"), due);
        Assert.Equal(TimeSpan.FromSeconds(29.75), calculator.BusinessTimeBetween(due, At("2026-03-02T10:01Z")));
    }

    [Fact]
    public void Instants_with_a_non_utc_offset_are_handled_as_the_same_instant()
    {
        var calculator = Calculator();
        var sameInstantAsMondayNineUtc = new DateTimeOffset(2026, 3, 2, 11, 0, 0, TimeSpan.FromHours(2));

        var due = calculator.AddBusinessTime(sameInstantAsMondayNineUtc, TimeSpan.FromMinutes(60));

        Assert.Equal(At("2026-03-02T10:00Z"), due);
        Assert.Equal(TimeSpan.Zero, due.Offset);
    }

    [Fact]
    public void The_calculator_keeps_a_snapshot_of_the_calendar()
    {
        var calendar = Calendar();
        var calculator = new BusinessTimeCalculator(calendar);

        calendar.AddHoliday(new DateOnly(2026, 3, 2), "Added later");

        Assert.True(calculator.IsWorkingDay(new DateOnly(2026, 3, 2)));
        Assert.False(new BusinessTimeCalculator(calendar).IsWorkingDay(new DateOnly(2026, 3, 2)));
    }

    [Fact]
    public void Daylight_saving_ending_in_autumn_is_handled()
    {
        // New York returns to standard time on Sunday 1 November 2026.
        // Friday 16:00 EDT (20:00Z) + 2h: one hour Friday, then Monday 09:00-10:00 EST (15:00Z).
        var calculator = new BusinessTimeCalculator(Calendar("America/New_York"));

        Assert.Equal(At("2026-11-02T15:00Z"), calculator.AddBusinessTime(At("2026-10-30T20:00Z"), TimeSpan.FromMinutes(120)));
        Assert.Equal(TimeSpan.FromMinutes(120), calculator.BusinessTimeBetween(At("2026-10-30T20:00Z"), At("2026-11-02T15:00Z")));
    }

    [Fact]
    public void Subtracting_across_a_weekend_and_holiday_lands_on_the_last_working_day()
    {
        // Thursday 09:30 minus 90 minutes: 30 on Thursday, Wednesday is a holiday, 60 on Tuesday.
        var calculator = Calculator("2026-03-04");

        Assert.Equal(At("2026-03-03T16:00Z"), calculator.SubtractBusinessTime(At("2026-03-05T09:30Z"), TimeSpan.FromMinutes(90)));
        Assert.Equal(At("2026-03-06T16:00Z"), calculator.SubtractBusinessTime(At("2026-03-08T12:00Z"), TimeSpan.FromMinutes(60)));
    }
}
