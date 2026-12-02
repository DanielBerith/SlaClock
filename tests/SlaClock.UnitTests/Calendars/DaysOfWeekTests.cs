using SlaClock.Domain.Calendars;

namespace SlaClock.UnitTests.Calendars;

public sealed class DaysOfWeekTests
{
    [Theory]
    [InlineData(DayOfWeek.Sunday, DaysOfWeek.Sunday)]
    [InlineData(DayOfWeek.Monday, DaysOfWeek.Monday)]
    [InlineData(DayOfWeek.Tuesday, DaysOfWeek.Tuesday)]
    [InlineData(DayOfWeek.Wednesday, DaysOfWeek.Wednesday)]
    [InlineData(DayOfWeek.Thursday, DaysOfWeek.Thursday)]
    [InlineData(DayOfWeek.Friday, DaysOfWeek.Friday)]
    [InlineData(DayOfWeek.Saturday, DaysOfWeek.Saturday)]
    public void Each_day_maps_to_its_own_flag(DayOfWeek day, DaysOfWeek expected)
    {
        Assert.Equal(expected, day.ToFlag());
    }

    [Fact]
    public void Weekdays_are_monday_to_friday()
    {
        Assert.Equal(
            DaysOfWeek.Weekdays,
            new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday }.ToDaysOfWeek());
        Assert.False(DaysOfWeek.Weekdays.Includes(DayOfWeek.Saturday));
        Assert.False(DaysOfWeek.Weekdays.Includes(DayOfWeek.Sunday));
    }

    [Fact]
    public void Repeated_days_combine_into_a_single_flag()
    {
        var days = new[] { DayOfWeek.Friday, DayOfWeek.Friday, DayOfWeek.Monday }.ToDaysOfWeek();

        Assert.Equal(DaysOfWeek.Monday | DaysOfWeek.Friday, days);
    }

    [Fact]
    public void No_days_combine_into_none()
    {
        Assert.Equal(DaysOfWeek.None, Array.Empty<DayOfWeek>().ToDaysOfWeek());
        Assert.Empty(DaysOfWeek.None.ToDayList());
    }

    [Fact]
    public void Day_lists_start_on_monday_and_end_on_sunday()
    {
        var all = Enum.GetValues<DayOfWeek>().ToDaysOfWeek();

        Assert.Equal(
            new[]
            {
                DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday,
                DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday,
            },
            all.ToDayList());
    }

    [Fact]
    public void Converting_to_a_list_and_back_is_lossless()
    {
        var days = DaysOfWeek.Sunday | DaysOfWeek.Wednesday | DaysOfWeek.Saturday;

        Assert.Equal(days, days.ToDayList().ToDaysOfWeek());
    }
}
