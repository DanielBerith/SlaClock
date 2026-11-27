using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using SlaClock.Application.Calendars;
using SlaClock.Application.Common;
using SlaClock.Application.Customers;
using SlaClock.Application.Policies;
using SlaClock.Application.Sla;
using SlaClock.Application.Tickets;
using SlaClock.Domain.Policies;
using SlaClock.Domain.Tickets;

namespace SlaClock.IntegrationTests;

public sealed class TicketApiTests
{
    private static CancellationToken CT => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Ticket_lifecycle_tracks_sla_deadlines_through_the_api()
    {
        await using var factory = new SlaClockApiFactory();
        using var client = factory.CreateClient();
        var json = SlaClockApiFactory.Json;

        // Calendar: Mon-Fri 09:00-17:00 UTC, with Wednesday 4 March 2026 as a holiday.
        var calendar = await client.PutAsJsonAsync(
            "/api/calendar",
            new BusinessCalendarRequest(
                "Default",
                "UTC",
                new TimeOnly(9, 0),
                new TimeOnly(17, 0),
                [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday],
                [new HolidayDto(new DateOnly(2026, 3, 4), "Company day")]),
            json,
            CT).ReadAsync<BusinessCalendarResponse>(CT);
        Assert.Single(calendar.Holidays);

        var policy = await client.PostAsJsonAsync(
            "/api/sla-policies",
            new SlaPolicyRequest(
                "Premium",
                null,
                [
                    new SlaTargetDto(Priority.Low, 240, 1440),
                    new SlaTargetDto(Priority.Medium, 120, 960),
                    new SlaTargetDto(Priority.High, 60, 1200),
                    new SlaTargetDto(Priority.Critical, 30, 240),
                ]),
            json,
            CT).ReadAsync<SlaPolicyResponse>(CT);

        var customer = await client.PostAsJsonAsync("/api/customers", new CustomerRequest("Contoso", policy.Id), json, CT)
            .ReadAsync<CustomerResponse>(CT);

        // Monday 08:00, before opening. High: 60 / 1200 business minutes.
        var ticket = await client.PostAsJsonAsync(
            "/api/tickets",
            new CreateTicketRequest(customer.Id, "Checkout fails with HTTP 500", null, Priority.High),
            json,
            CT).ReadAsync<TicketResponse>(CT);

        Assert.Equal(At("2026-03-02T10:00Z"), ticket.FirstResponse.DueAt);
        // 1200 = Monday 480 + Tuesday 480 + (Wednesday holiday) + Thursday 240 -> Thursday 13:00.
        Assert.Equal(At("2026-03-05T13:00Z"), ticket.Resolution.DueAt);

        factory.Clock.SetUtcNow(At("2026-03-02T09:30Z"));
        ticket = await client.PostAsync($"/api/tickets/{ticket.Id}/first-response", null, CT).ReadAsync<TicketResponse>(CT);
        Assert.Equal(At("2026-03-02T09:30Z"), ticket.FirstResponse.StoppedAt);

        await ChangeStatus(client, ticket.Id, TicketStatus.InProgress);

        factory.Clock.SetUtcNow(At("2026-03-02T15:00Z"));
        await ChangeStatus(client, ticket.Id, TicketStatus.WaitingOnCustomer);

        factory.Clock.SetUtcNow(At("2026-03-03T10:00Z"));
        var paused = await client.GetAsync($"/api/tickets/{ticket.Id}/sla", CT).ReadAsync<TicketSlaStatusResponse>(CT);
        Assert.Equal(SlaTimerState.Met, paused.FirstResponse.State);
        Assert.Equal(SlaTimerState.Paused, paused.Resolution.State);
        Assert.True(paused.Resolution.IsPaused);

        // Back from waiting on Tuesday 11:00: 240 business minutes paused (Mon 15-17, Tue 9-11).
        factory.Clock.SetUtcNow(At("2026-03-03T11:00Z"));
        ticket = await ChangeStatus(client, ticket.Id, TicketStatus.InProgress);
        Assert.Equal(At("2026-03-05T17:00Z"), ticket.Resolution.DueAt);
        Assert.Equal(240, ticket.Resolution.PausedBusinessMinutes);

        var running = await client.GetAsync($"/api/tickets/{ticket.Id}/sla", CT).ReadAsync<TicketSlaStatusResponse>(CT);
        Assert.Equal(SlaTimerState.Running, running.Resolution.State);
        Assert.Equal(360 + 480, running.Resolution.BusinessMinutesRemaining); // rest of Tuesday + Thursday

        // InProgress -> Closed skips Resolved, so it is rejected.
        using var invalid = await client.PutAsJsonAsync(
            $"/api/tickets/{ticket.Id}/status",
            new ChangeTicketStatusRequest(TicketStatus.Closed),
            json,
            CT);
        Assert.Equal(HttpStatusCode.Conflict, invalid.StatusCode);

        var stored = await client.GetAsync($"/api/tickets/{ticket.Id}", CT).ReadAsync<TicketResponse>(CT);
        Assert.Equal(TicketStatus.InProgress, stored.Status);
        Assert.Equal(
            new[] { TicketChangeType.Created, TicketChangeType.StatusChanged, TicketChangeType.StatusChanged, TicketChangeType.StatusChanged },
            stored.History.Select(h => h.ChangeType));
    }

    [Fact]
    public async Task Monitor_flags_breaches_and_due_soon_lists_upcoming_deadlines()
    {
        await using var factory = new SlaClockApiFactory();
        using var client = factory.CreateClient();
        var json = SlaClockApiFactory.Json;

        // The default system calendar (Mon-Fri 09:00-17:00 UTC) is created on startup.
        var policy = await client.PostAsJsonAsync(
            "/api/sla-policies",
            new SlaPolicyRequest(
                "Standard",
                null,
                [
                    new SlaTargetDto(Priority.Low, 480, 2400),
                    new SlaTargetDto(Priority.Medium, 240, 1440),
                    new SlaTargetDto(Priority.High, 120, 960),
                    new SlaTargetDto(Priority.Critical, 60, 480),
                ]),
            json,
            CT).ReadAsync<SlaPolicyResponse>(CT);
        var customer = await client.PostAsJsonAsync("/api/customers", new CustomerRequest("Fabrikam", policy.Id), json, CT)
            .ReadAsync<CustomerResponse>(CT);

        factory.Clock.SetUtcNow(At("2026-03-02T09:00Z"));
        var ticket = await client.PostAsJsonAsync(
            "/api/tickets",
            new CreateTicketRequest(customer.Id, "Payments down", null, Priority.Critical),
            json,
            CT).ReadAsync<TicketResponse>(CT);

        factory.Clock.SetUtcNow(At("2026-03-02T09:40Z"));
        var dueSoon = await client.GetAsync("/api/tickets/due-soon?withinMinutes=30", CT).ReadAsync<List<DueSoonResponse>>(CT);
        var item = Assert.Single(dueSoon);
        Assert.Equal((ticket.Id, SlaTimerKind.FirstResponse, 20), (item.TicketId, item.Clock, item.BusinessMinutesRemaining));

        // First response was due at 10:00. Run one monitor pass at 10:15.
        factory.Clock.SetUtcNow(At("2026-03-02T10:15Z"));
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var result = await scope.ServiceProvider.GetRequiredService<SlaMonitor>().RunAsync(CT);
            Assert.Equal(1, result.BreachesDetected);
        }

        var breached = await client.GetAsync("/api/tickets?breached=true", CT).ReadAsync<PagedResult<TicketSummaryResponse>>(CT);
        Assert.Equal(ticket.Id, Assert.Single(breached.Items).Id);

        var sla = await client.GetAsync($"/api/tickets/{ticket.Id}/sla", CT).ReadAsync<TicketSlaStatusResponse>(CT);
        Assert.Equal(SlaTimerState.Breached, sla.FirstResponse.State);
        Assert.Equal(-15, sla.FirstResponse.BusinessMinutesRemaining);
        Assert.Empty(await client.GetAsync("/api/tickets/due-soon?withinMinutes=30", CT).ReadAsync<List<DueSoonResponse>>(CT));
    }

    private static Task<TicketResponse> ChangeStatus(HttpClient client, Guid ticketId, TicketStatus status) =>
        client.PutAsJsonAsync($"/api/tickets/{ticketId}/status", new ChangeTicketStatusRequest(status), SlaClockApiFactory.Json, CT)
            .ReadAsync<TicketResponse>(CT);

    private static DateTimeOffset At(string iso) => DateTimeOffset.Parse(iso, System.Globalization.CultureInfo.InvariantCulture);
}
