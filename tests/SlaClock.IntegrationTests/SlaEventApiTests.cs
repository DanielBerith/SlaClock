using Microsoft.Extensions.DependencyInjection;
using SlaClock.Application.Abstractions.Events;
using SlaClock.Domain.Policies;
using SlaClock.Domain.Tickets;
using SlaClock.Domain.Tickets.Events;

namespace SlaClock.IntegrationTests;

/// <summary>
/// The SLA monitor and the events it publishes. The at-risk threshold is 30 business minutes.
/// Standard policy: Critical 60/480, High 120/960.
/// </summary>
public sealed class SlaEventApiTests
{
    [Fact]
    public async Task The_monitor_publishes_one_warning_and_one_breach_per_deadline()
    {
        await using var api = TestApi.Start();
        var customer = await api.CreateStandardCustomerAsync();
        api.SetTime("2026-03-02T09:00Z");
        var ticket = await api.CreateTicketAsync(customer.Id, Priority.Critical); // response due 10:00

        var results = new List<(int Breaches, int AtRisk)>();
        foreach (var time in new[] { "09:20", "09:35", "09:40", "10:05", "10:10" })
        {
            api.SetTime($"2026-03-02T{time}Z");
            var result = await api.RunMonitorAsync();
            results.Add((result.BreachesDetected, result.AtRiskDetected));
        }

        Assert.Equal(new[] { (0, 0), (0, 1), (0, 0), (1, 0), (0, 0) }, results);
        Assert.Collection(
            api.Events.All,
            e =>
            {
                var warning = Assert.IsType<TicketSlaAtRiskEvent>(e);
                Assert.Equal((ticket.Id, SlaTimerKind.FirstResponse, 25), (warning.TicketId, warning.Clock, warning.BusinessMinutesRemaining));
                Assert.Equal(TestApi.At("2026-03-02T09:35Z"), warning.OccurredAt);
            },
            e =>
            {
                var breach = Assert.IsType<TicketSlaBreachedEvent>(e);
                Assert.Equal((ticket.Id, SlaTimerKind.FirstResponse), (breach.TicketId, breach.Clock));
                Assert.Equal((TestApi.At("2026-03-02T10:00Z"), TestApi.At("2026-03-02T10:05Z")), (breach.DueAt, breach.OccurredAt));
            });

        var stored = await api.GetTicketAsync(ticket.Id);
        Assert.True(stored.FirstResponse.IsBreached);
        Assert.Equal(TestApi.At("2026-03-02T10:05Z"), stored.FirstResponse.BreachedAt);
        Assert.Equal(TestApi.At("2026-03-02T10:05Z"), stored.UpdatedAt);
    }

    [Fact]
    public async Task The_monitor_only_looks_at_tickets_close_to_a_deadline()
    {
        await using var api = TestApi.Start();
        var customer = await api.CreateStandardCustomerAsync();
        api.SetTime("2026-03-02T09:00Z");
        await api.CreateTicketAsync(customer.Id, Priority.Low); // due 17:00
        await api.CreateTicketAsync(customer.Id, Priority.High); // due 11:00
        await api.CreateTicketAsync(customer.Id, Priority.Critical); // due 10:00

        api.SetTime("2026-03-02T09:45Z");
        var result = await api.RunMonitorAsync();

        Assert.Equal(1, result.TicketsEvaluated);
        Assert.Equal(1, result.AtRiskDetected);
    }

    [Fact]
    public async Task The_monitor_flags_every_overdue_ticket_in_one_pass()
    {
        await using var api = TestApi.Start();
        var customer = await api.CreateStandardCustomerAsync();
        api.SetTime("2026-03-02T09:00Z");
        var first = await api.CreateTicketAsync(customer.Id, Priority.Critical);
        var second = await api.CreateTicketAsync(customer.Id, Priority.High);

        api.SetTime("2026-03-03T09:30Z"); // both responses and the Critical resolution are overdue
        var result = await api.RunMonitorAsync();

        Assert.Equal((2, 3, 0), (result.TicketsEvaluated, result.BreachesDetected, result.AtRiskDetected));
        var breaches = api.Events.Of<TicketSlaBreachedEvent>().Select(b => (b.TicketId, b.Clock)).ToList();
        var expected = new HashSet<(Guid, SlaTimerKind)>
        {
            (first.Id, SlaTimerKind.FirstResponse),
            (first.Id, SlaTimerKind.Resolution),
            (second.Id, SlaTimerKind.FirstResponse),
        };
        Assert.Equal(3, breaches.Count);
        Assert.True(expected.SetEquals(breaches), $"Unexpected breaches: {string.Join(", ", breaches)}");
    }

    [Fact]
    public async Task A_paused_resolution_clock_is_never_breached_by_the_monitor()
    {
        await using var api = TestApi.Start();
        var customer = await api.CreateStandardCustomerAsync();
        api.SetTime("2026-03-02T09:00Z");
        var ticket = await api.CreateTicketAsync(customer.Id, Priority.Critical); // resolution due 17:00
        api.SetTime("2026-03-02T09:10Z");
        await api.RecordFirstResponseAsync(ticket.Id);
        api.SetTime("2026-03-02T16:00Z");
        await api.ChangeStatusAsync(ticket.Id, TicketStatus.WaitingOnCustomer);

        api.SetTime("2026-03-04T12:00Z");
        var result = await api.RunMonitorAsync();
        var sla = await api.GetSlaAsync(ticket.Id);

        Assert.Equal(0, result.BreachesDetected);
        Assert.Empty(api.Events.All);
        Assert.Equal(SlaTimerState.Paused, sla.Resolution.State);
        Assert.Equal(60, sla.Resolution.BusinessMinutesRemaining);
        Assert.Equal(60 + 480 + 180, sla.Resolution.PausedBusinessMinutes); // Mon 16-17, Tue, Wed 09-12
    }

    [Fact]
    public async Task A_failing_handler_neither_fails_the_request_nor_stops_other_handlers()
    {
        await using var api = TestApi.Start(configureServices: services =>
            services.AddScoped<IDomainEventHandler<TicketSlaBreachedEvent>, ThrowingHandler>());
        var customer = await api.CreateStandardCustomerAsync();
        api.SetTime("2026-03-02T09:00Z");
        var ticket = await api.CreateTicketAsync(customer.Id, Priority.Critical);

        api.SetTime("2026-03-02T10:30Z");
        var responded = await api.RecordFirstResponseAsync(ticket.Id);

        Assert.True(responded.FirstResponse.IsBreached);
        Assert.True((await api.GetTicketAsync(ticket.Id)).FirstResponse.IsBreached);
        Assert.Single(api.Events.Of<TicketSlaBreachedEvent>());
    }

    [Fact]
    public async Task Lowering_priority_clears_a_breach_until_the_new_deadline_passes()
    {
        await using var api = TestApi.Start();
        var customer = await api.CreateStandardCustomerAsync();
        api.SetTime("2026-03-02T09:00Z");
        var ticket = await api.CreateTicketAsync(customer.Id, Priority.Critical);
        api.SetTime("2026-03-02T10:30Z");
        await api.RunMonitorAsync();
        Assert.Single((await api.ListTicketsAsync("?breached=true")).Items);

        var lowered = await api.ChangePriorityAsync(ticket.Id, Priority.Low); // response now due 17:00

        Assert.False(lowered.FirstResponse.IsBreached);
        Assert.Empty((await api.ListTicketsAsync("?breached=true")).Items);

        api.SetTime("2026-03-02T17:30Z");
        await api.RunMonitorAsync();

        Assert.Equal(
            new[] { TestApi.At("2026-03-02T10:00Z"), TestApi.At("2026-03-02T17:00Z") },
            api.Events.Of<TicketSlaBreachedEvent>().Where(b => b.Clock == SlaTimerKind.FirstResponse).Select(b => b.DueAt));
    }

    [Fact]
    public async Task Raising_priority_into_the_past_breaches_immediately()
    {
        await using var api = TestApi.Start();
        var customer = await api.CreateStandardCustomerAsync();
        api.SetTime("2026-03-02T09:00Z");
        var ticket = await api.CreateTicketAsync(customer.Id, Priority.Low);

        api.SetTime("2026-03-02T10:15Z");
        var raised = await api.ChangePriorityAsync(ticket.Id, Priority.Critical); // response was due 10:00

        Assert.True(raised.FirstResponse.IsBreached);
        var breach = Assert.Single(api.Events.Of<TicketSlaBreachedEvent>());
        Assert.Equal(TestApi.At("2026-03-02T10:00Z"), breach.DueAt);
    }

    private sealed class ThrowingHandler : IDomainEventHandler<TicketSlaBreachedEvent>
    {
        public Task HandleAsync(TicketSlaBreachedEvent domainEvent, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Notification service is down.");
    }
}
