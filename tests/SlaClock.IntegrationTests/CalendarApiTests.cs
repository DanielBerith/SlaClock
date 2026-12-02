using System.Net;
using SlaClock.Application.Calendars;
using SlaClock.Domain.Calendars;
using SlaClock.Domain.Policies;

namespace SlaClock.IntegrationTests;

public sealed class CalendarApiTests
{
    [Fact]
    public async Task The_system_calendar_exists_from_the_first_start()
    {
        await using var api = TestApi.Start();

        var calendar = await api.GetAsync<BusinessCalendarResponse>("/api/calendar");

        Assert.Equal(BusinessCalendar.SystemCalendarId, calendar.Id);
        Assert.Equal("UTC", calendar.TimeZoneId);
        Assert.Equal(new TimeOnly(9, 0), calendar.OpensAt);
        Assert.Equal(new TimeOnly(17, 0), calendar.ClosesAt);
        Assert.Equal(Requests.Weekdays, calendar.WorkingDays);
        Assert.Empty(calendar.Holidays);
    }

    [Fact]
    public async Task Replacing_the_calendar_returns_holidays_in_date_order()
    {
        await using var api = TestApi.Start();

        var updated = await api.PutCalendarAsync(Requests.Calendar(
            "Europe/Paris",
            8,
            18,
            [DayOfWeek.Saturday, DayOfWeek.Monday],
            new HolidayDto(new DateOnly(2026, 12, 25), "Christmas Day"),
            new HolidayDto(new DateOnly(2026, 5, 1), "Labour Day")));

        Assert.Equal("Europe/Paris", updated.TimeZoneId);
        Assert.Equal((new TimeOnly(8, 0), new TimeOnly(18, 0)), (updated.OpensAt, updated.ClosesAt));
        Assert.Equal(new[] { DayOfWeek.Monday, DayOfWeek.Saturday }, updated.WorkingDays);
        Assert.Equal(new[] { new DateOnly(2026, 5, 1), new DateOnly(2026, 12, 25) }, updated.Holidays.Select(h => h.Date));

        var fetched = await api.GetAsync<BusinessCalendarResponse>("/api/calendar");
        Assert.Equal(updated.Holidays, fetched.Holidays);
        Assert.Equal(updated.WorkingDays, fetched.WorkingDays);
    }

    [Fact]
    public async Task Times_can_be_sent_with_or_without_seconds()
    {
        await using var api = TestApi.Start();
        const string Json = """
            {
              "timeZoneId": "UTC",
              "opensAt": "08:30",
              "closesAt": "16:45:00",
              "workingDays": ["Monday", "Tuesday"]
            }
            """;

        using var response = await api.SendRawJsonAsync(HttpMethod.Put, "/api/calendar", Json);
        var calendar = await api.GetAsync<BusinessCalendarResponse>("/api/calendar");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(new TimeOnly(8, 30), calendar.OpensAt);
        Assert.Equal(new TimeOnly(16, 45), calendar.ClosesAt);
        Assert.Equal("Default", calendar.Name); // name is optional on update and kept
    }

    [Theory]
    [InlineData("unknown-zone", "BusinessCalendar.UnknownTimeZone")]
    [InlineData("closes-before-opening", "BusinessCalendar.InvalidOpeningHours")]
    [InlineData("no-working-days", "BusinessCalendar.WorkingDaysRequired")]
    [InlineData("duplicate-holiday", "BusinessCalendar.DuplicateHoliday")]
    [InlineData("unnamed-holiday", "BusinessCalendar.HolidayNameRequired")]
    public async Task Invalid_calendars_are_rejected_and_the_current_one_is_kept(string scenario, string expectedCode)
    {
        await using var api = TestApi.Start();
        var before = await api.GetAsync<BusinessCalendarResponse>("/api/calendar");

        var problem = await TestApi.ExpectProblemAsync(api.PutRawAsync("/api/calendar", InvalidCalendar(scenario)), HttpStatusCode.BadRequest);
        var after = await api.GetAsync<BusinessCalendarResponse>("/api/calendar");

        Assert.Equal(expectedCode, problem.Code);
        Assert.Equal((before.TimeZoneId, before.OpensAt, before.ClosesAt), (after.TimeZoneId, after.OpensAt, after.ClosesAt));
        Assert.Equal(before.WorkingDays, after.WorkingDays);
        Assert.Empty(after.Holidays);
    }

    [Fact]
    public async Task Holidays_can_be_added_and_removed_one_at_a_time()
    {
        await using var api = TestApi.Start();
        var christmas = new HolidayDto(new DateOnly(2026, 12, 25), "Christmas Day");

        var added = await api.PostAsync<BusinessCalendarResponse>("/api/calendar/holidays", christmas);
        var duplicate = await TestApi.ExpectProblemAsync(api.PostRawAsync("/api/calendar/holidays", christmas), HttpStatusCode.Conflict);
        await TestApi.ExpectStatusAsync(api.DeleteRawAsync("/api/calendar/holidays/2026-12-25"), HttpStatusCode.NoContent);
        var missing = await TestApi.ExpectProblemAsync(api.DeleteRawAsync("/api/calendar/holidays/2026-12-25"), HttpStatusCode.NotFound);

        Assert.Equal(christmas, Assert.Single(added.Holidays));
        Assert.Equal("BusinessCalendar.HolidayAlreadyExists", duplicate.Code);
        Assert.Equal("BusinessCalendar.HolidayNotFound", missing.Code);
        Assert.Empty((await api.GetAsync<BusinessCalendarResponse>("/api/calendar")).Holidays);
    }

    [Fact]
    public async Task A_holiday_needs_a_name_and_a_valid_date()
    {
        await using var api = TestApi.Start();

        var unnamed = await TestApi.ExpectProblemAsync(
            api.PostRawAsync("/api/calendar/holidays", new HolidayDto(new DateOnly(2026, 12, 25), "")), HttpStatusCode.BadRequest);
        await TestApi.ExpectStatusAsync(api.DeleteRawAsync("/api/calendar/holidays/not-a-date"), HttpStatusCode.BadRequest);

        Assert.Equal("BusinessCalendar.HolidayNameRequired", unnamed.Code);
    }

    [Fact]
    public async Task A_new_holiday_moves_deadlines_of_tickets_created_afterwards_only()
    {
        await using var api = TestApi.Start();
        var customer = await api.CreateStandardCustomerAsync();
        var before = await api.CreateTicketAsync(customer.Id, Priority.High); // Monday 08:00 -> resolution Tuesday 17:00

        await api.PostAsync<BusinessCalendarResponse>("/api/calendar/holidays", new HolidayDto(new DateOnly(2026, 3, 3), "Company day"));
        var after = await api.CreateTicketAsync(customer.Id, Priority.High);

        Assert.Equal(TestApi.At("2026-03-03T17:00Z"), (await api.GetTicketAsync(before.Id)).Resolution.DueAt);
        Assert.Equal(TestApi.At("2026-03-04T17:00Z"), after.Resolution.DueAt);
    }

    [Fact]
    public async Task Opening_hours_and_working_days_drive_new_deadlines()
    {
        await using var api = TestApi.Start();
        var customer = await api.CreateStandardCustomerAsync();
        DayOfWeek[] mondayToSaturday = [.. Requests.Weekdays, DayOfWeek.Saturday];
        await api.PutCalendarAsync(Requests.Calendar("UTC", 8, 12, mondayToSaturday));
        api.SetTime("2026-03-06T11:00Z"); // Friday, one hour before closing

        var ticket = await api.CreateTicketAsync(customer.Id, Priority.High);

        // First response 120: Friday 11-12, then Saturday 08-09.
        Assert.Equal(TestApi.At("2026-03-07T09:00Z"), ticket.FirstResponse.DueAt);

        // Resolution 960 at 240 a day: Fri 60, Sat 240, Mon 240, Tue 240, Wed 180 -> Wednesday 11:00.
        Assert.Equal(TestApi.At("2026-03-11T11:00Z"), ticket.Resolution.DueAt);
    }

    [Fact]
    public async Task Deadlines_follow_the_calendar_time_zone()
    {
        await using var api = TestApi.Start();
        var customer = await api.CreateStandardCustomerAsync();
        await api.PutCalendarAsync(Requests.Calendar("America/New_York"));
        api.SetTime("2026-03-02T13:00Z"); // 08:00 in New York (EST, UTC-5)

        var ticket = await api.CreateTicketAsync(customer.Id, Priority.High);

        Assert.Equal(TestApi.At("2026-03-02T16:00Z"), ticket.FirstResponse.DueAt); // 11:00 EST
        Assert.Equal(TestApi.At("2026-03-03T22:00Z"), ticket.Resolution.DueAt); // Tuesday 17:00 EST
    }

    private static BusinessCalendarRequest InvalidCalendar(string scenario)
    {
        var valid = Requests.Calendar();
        var christmas = new HolidayDto(new DateOnly(2026, 12, 25), "Christmas");
        return scenario switch
        {
            "unknown-zone" => valid with { TimeZoneId = "Atlantis/Lost_City" },
            "closes-before-opening" => valid with { OpensAt = new TimeOnly(18, 0) },
            "no-working-days" => valid with { WorkingDays = [] },
            "duplicate-holiday" => valid with { Holidays = [christmas, christmas with { Name = "Again" }] },
            "unnamed-holiday" => valid with { Holidays = [christmas with { Name = " " }] },
            _ => throw new ArgumentOutOfRangeException(nameof(scenario)),
        };
    }
}
