using SlaClock.Api.Http;
using SlaClock.Application.Calendars;

namespace SlaClock.Api.Endpoints;

internal static class CalendarEndpoints
{
    public static IEndpointRouteBuilder MapCalendarEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/calendar").WithTags("Business calendar");

        group.MapGet("", async (BusinessCalendarService calendar, CancellationToken ct) =>
            TypedResults.Ok(await calendar.GetAsync(ct)));

        group.MapPut("", async (BusinessCalendarRequest request, BusinessCalendarService calendar, CancellationToken ct) =>
            (await calendar.UpdateAsync(request, ct)).ToOk());

        group.MapPost("/holidays", async (HolidayDto holiday, BusinessCalendarService calendar, CancellationToken ct) =>
            (await calendar.AddHolidayAsync(holiday, ct)).ToOk());

        group.MapDelete("/holidays/{date}", async (DateOnly date, BusinessCalendarService calendar, CancellationToken ct) =>
            (await calendar.RemoveHolidayAsync(date, ct)).ToNoContent());

        return app;
    }
}
