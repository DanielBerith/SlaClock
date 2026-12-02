using SlaClock.Domain.Calendars;
using SlaClock.Domain.Common;
using static SlaClock.UnitTests.TestData;

namespace SlaClock.UnitTests.Calendars;

public sealed class BusinessCalendarTests
{
    private static readonly TimeOnly Nine = new(9, 0);
    private static readonly TimeOnly Five = new(17, 0);

    [Fact]
    public void The_system_default_is_weekdays_nine_to_five_utc_without_holidays()
    {
        var calendar = BusinessCalendar.CreateSystemDefault();

        Assert.Equal(BusinessCalendar.SystemCalendarId, calendar.Id);
        Assert.Equal("UTC", calendar.TimeZoneId);
        Assert.Equal(Nine, calendar.OpensAt);
        Assert.Equal(Five, calendar.ClosesAt);
        Assert.Equal(DaysOfWeek.Weekdays, calendar.WorkingDays);
        Assert.Empty(calendar.Holidays);
    }

    [Fact]
    public void Create_trims_text_and_stores_working_days_as_flags()
    {
        var result = BusinessCalendar.Create(
            "  Support desk  ",
            "  UTC  ",
            Nine,
            Five,
            [DayOfWeek.Saturday, DayOfWeek.Sunday],
            [new HolidayDefinition(new DateOnly(2026, 12, 26), "  Boxing  ")]);

        Assert.True(result.IsSuccess);
        Assert.Equal("Support desk", result.Value.Name);
        Assert.Equal("UTC", result.Value.TimeZoneId);
        Assert.Equal(DaysOfWeek.Saturday | DaysOfWeek.Sunday, result.Value.WorkingDays);
        Assert.Equal("Boxing", Assert.Single(result.Value.Holidays).Name);
    }

    [Theory]
    [InlineData("Europe/Paris")]
    [InlineData("America/New_York")]
    [InlineData("Asia/Tokyo")]
    public void Iana_time_zone_ids_are_accepted(string timeZoneId)
    {
        Assert.True(Create(timeZoneId: timeZoneId).IsSuccess);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Mars/Olympus_Mons")]
    [InlineData("Not a zone")]
    public void Unknown_time_zones_are_rejected(string? timeZoneId)
    {
        var result = Create(timeZoneId: timeZoneId);

        Assert.True(result.IsFailure);
        Assert.Equal("BusinessCalendar.UnknownTimeZone", result.Error.Code);
    }

    [Theory]
    [InlineData(17, 0, 9, 0)]
    [InlineData(9, 0, 9, 0)]
    [InlineData(12, 30, 12, 29)]
    public void Opening_time_must_be_before_closing_time(int openHour, int openMinute, int closeHour, int closeMinute)
    {
        var result = Create(opensAt: new TimeOnly(openHour, openMinute), closesAt: new TimeOnly(closeHour, closeMinute));

        Assert.Equal(BusinessCalendarErrors.InvalidOpeningHours, result.Error);
    }

    [Fact]
    public void At_least_one_valid_working_day_is_required()
    {
        Assert.Equal(BusinessCalendarErrors.WorkingDaysRequired, Create(useDefaultWorkingDays: false).Error);
        Assert.Equal(BusinessCalendarErrors.WorkingDaysRequired, Create(workingDays: []).Error);
        Assert.Equal(BusinessCalendarErrors.WorkingDaysRequired, Create(workingDays: [DayOfWeek.Monday, (DayOfWeek)7]).Error);
    }

    [Fact]
    public void Duplicate_holiday_dates_are_rejected()
    {
        var result = Create(holidays:
        [
            new HolidayDefinition(new DateOnly(2026, 12, 25), "Christmas"),
            new HolidayDefinition(new DateOnly(2026, 12, 25), "Christmas again"),
        ]);

        Assert.True(result.IsFailure);
        Assert.Equal("BusinessCalendar.DuplicateHoliday", result.Error.Code);
        Assert.Contains("2026-12-25", result.Error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Holidays_need_a_name_within_the_length_limit()
    {
        var date = new DateOnly(2026, 12, 25);

        Assert.Equal(BusinessCalendarErrors.HolidayNameRequired, Create(holidays: [new HolidayDefinition(date, " ")]).Error);
        Assert.Equal(
            BusinessCalendarErrors.HolidayNameTooLong,
            Create(holidays: [new HolidayDefinition(date, new string('h', BusinessCalendar.HolidayNameMaxLength + 1))]).Error);
    }

    [Fact]
    public void Calendar_names_are_validated()
    {
        Assert.Equal(BusinessCalendarErrors.NameRequired, Create(name: "").Error);
        Assert.Equal(BusinessCalendarErrors.NameTooLong, Create(name: new string('n', BusinessCalendar.NameMaxLength + 1)).Error);
    }

    [Fact]
    public void AddHoliday_adds_a_new_date_and_rejects_an_existing_one()
    {
        var calendar = BusinessCalendar.CreateSystemDefault();
        var christmas = new DateOnly(2026, 12, 25);

        Assert.True(calendar.AddHoliday(christmas, " Christmas Day ").IsSuccess);
        var duplicate = calendar.AddHoliday(christmas, "Again");

        Assert.Equal("Christmas Day", Assert.Single(calendar.Holidays).Name);
        Assert.Equal(ErrorType.Conflict, duplicate.Error?.Type);
        Assert.Equal("BusinessCalendar.HolidayAlreadyExists", duplicate.Error?.Code);
    }

    [Fact]
    public void AddHoliday_validates_the_name()
    {
        var calendar = BusinessCalendar.CreateSystemDefault();

        Assert.Equal(BusinessCalendarErrors.HolidayNameRequired, calendar.AddHoliday(new DateOnly(2026, 1, 1), null).Error);
        Assert.Empty(calendar.Holidays);
    }

    [Fact]
    public void RemoveHoliday_removes_an_existing_date_and_reports_a_missing_one()
    {
        var calendar = BusinessCalendar.CreateSystemDefault();
        var newYear = new DateOnly(2027, 1, 1);
        calendar.AddHoliday(newYear, "New Year's Day");

        Assert.True(calendar.RemoveHoliday(newYear).IsSuccess);
        var missing = calendar.RemoveHoliday(newYear);

        Assert.Empty(calendar.Holidays);
        Assert.Equal(ErrorType.NotFound, missing.Error?.Type);
    }

    [Fact]
    public void Update_keeps_renames_removes_and_adds_holidays()
    {
        var keep = new DateOnly(2026, 12, 25);
        var drop = new DateOnly(2026, 12, 26);
        var add = new DateOnly(2027, 1, 1);
        var calendar = Create(holidays: [new HolidayDefinition(keep, "Xmas"), new HolidayDefinition(drop, "Boxing")]).Value;
        var keptRow = calendar.Holidays.Single(h => h.Date == keep);

        var result = calendar.Update(
            "Default",
            "UTC",
            Nine,
            Five,
            Weekdays,
            [new HolidayDefinition(keep, "Christmas Day"), new HolidayDefinition(add, "New Year's Day")]);

        Assert.True(result.IsSuccess);
        Assert.Equal(new[] { keep, add }, calendar.Holidays.Select(h => h.Date).Order());
        Assert.Same(keptRow, calendar.Holidays.Single(h => h.Date == keep));
        Assert.Equal("Christmas Day", keptRow.Name);
    }

    [Fact]
    public void Update_with_null_holidays_clears_them()
    {
        var calendar = Create(holidays: [new HolidayDefinition(new DateOnly(2026, 12, 25), "Christmas")]).Value;

        Assert.True(calendar.Update("Default", "UTC", Nine, Five, Weekdays, null).IsSuccess);

        Assert.Empty(calendar.Holidays);
    }

    [Fact]
    public void A_failed_update_leaves_the_calendar_unchanged()
    {
        var calendar = Create(holidays: [new HolidayDefinition(new DateOnly(2026, 12, 25), "Christmas")]).Value;

        var result = calendar.Update("Changed", "Nowhere/Invalid", new TimeOnly(8, 0), new TimeOnly(18, 0), [DayOfWeek.Saturday], []);

        Assert.True(result.IsFailure);
        Assert.Equal("Test", calendar.Name);
        Assert.Equal("UTC", calendar.TimeZoneId);
        Assert.Equal(Nine, calendar.OpensAt);
        Assert.Equal(DaysOfWeek.Weekdays, calendar.WorkingDays);
        Assert.Single(calendar.Holidays);
    }

    private static Result<BusinessCalendar> Create(
        string? name = "Test",
        string? timeZoneId = "UTC",
        TimeOnly? opensAt = null,
        TimeOnly? closesAt = null,
        IReadOnlyCollection<DayOfWeek>? workingDays = null,
        IReadOnlyCollection<HolidayDefinition>? holidays = null,
        bool useDefaultWorkingDays = true) =>
        BusinessCalendar.Create(
            name,
            timeZoneId,
            opensAt ?? Nine,
            closesAt ?? Five,
            workingDays ?? (useDefaultWorkingDays ? Weekdays : null),
            holidays);
}
