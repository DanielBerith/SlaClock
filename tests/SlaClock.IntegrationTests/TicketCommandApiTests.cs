using System.Net;
using System.Net.Http.Json;
using SlaClock.Application.Tickets;
using SlaClock.Domain.Policies;
using SlaClock.Domain.Tickets;
using SlaClock.Domain.Tickets.Events;

namespace SlaClock.IntegrationTests;

/// <summary>Standard policy: Critical 60/480, High 120/960, Medium 240/1440, Low 480/2400.</summary>
public sealed class TicketCommandApiTests
{
    private static CancellationToken CT => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Creating_a_ticket_returns_201_with_deadlines_history_and_next_statuses()
    {
        await using var api = TestApi.Start();
        var customer = await api.CreateStandardCustomerAsync();
        api.SetTime("2026-03-02T09:00Z");

        using var response = await api.PostRawAsync(
            "/api/tickets",
            new CreateTicketRequest(customer.Id, "  Checkout fails  ", "Since the 08:45 deploy", Priority.High));
        var ticket = await response.Content.ReadFromJsonAsync<TicketResponse>(SlaClockApiFactory.Json, CT);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.NotNull(ticket);
        Assert.Equal($"/api/tickets/{ticket.Id}", response.Headers.Location?.ToString());
        Assert.Equal(("Checkout fails", "Since the 08:45 deploy"), (ticket.Title, ticket.Description));
        Assert.Equal((TicketStatus.New, Priority.High, customer.SlaPolicyId), (ticket.Status, ticket.Priority, ticket.SlaPolicyId));
        Assert.Equal(TestApi.At("2026-03-02T09:00Z"), ticket.CreatedAt);
        Assert.Equal((120, TestApi.At("2026-03-02T11:00Z")), (ticket.FirstResponse.TargetMinutes, ticket.FirstResponse.DueAt));
        Assert.Equal((960, TestApi.At("2026-03-03T17:00Z")), (ticket.Resolution.TargetMinutes, ticket.Resolution.DueAt));
        Assert.Equal(new[] { TicketStatus.InProgress, TicketStatus.WaitingOnCustomer, TicketStatus.Resolved }, ticket.AllowedTransitions);
        var created = Assert.Single(ticket.History);
        Assert.Equal((TicketChangeType.Created, (string?)null, "New"), (created.ChangeType, created.From, created.To));
    }

    [Fact]
    public async Task Creating_a_ticket_validates_the_request()
    {
        await using var api = TestApi.Start();
        var customer = await api.CreateStandardCustomerAsync();

        var unknownCustomer = await TestApi.ExpectProblemAsync(
            api.PostRawAsync("/api/tickets", new CreateTicketRequest(Guid.NewGuid(), "Title", null, Priority.High)), HttpStatusCode.BadRequest);
        var blankTitle = await TestApi.ExpectProblemAsync(
            api.PostRawAsync("/api/tickets", new CreateTicketRequest(customer.Id, " ", null, Priority.High)), HttpStatusCode.BadRequest);
        var longTitle = await TestApi.ExpectProblemAsync(
            api.PostRawAsync("/api/tickets", new CreateTicketRequest(customer.Id, new string('t', 201), null, Priority.High)), HttpStatusCode.BadRequest);
        var noPriority = await TestApi.ExpectProblemAsync(
            api.SendRawJsonAsync(HttpMethod.Post, "/api/tickets", $$"""{ "customerId": "{{customer.Id}}", "title": "No priority" }"""),
            HttpStatusCode.BadRequest);

        Assert.Equal("Ticket.CustomerNotFound", unknownCustomer.Code);
        Assert.Equal("Ticket.TitleRequired", blankTitle.Code);
        Assert.Equal("Ticket.TitleTooLong", longTitle.Code);
        Assert.Equal("Ticket.InvalidPriority", noPriority.Code);
        Assert.Equal(0, (await api.ListTicketsAsync()).TotalCount);
    }

    [Fact]
    public async Task The_first_response_can_only_be_recorded_once()
    {
        await using var api = TestApi.Start();
        var customer = await api.CreateStandardCustomerAsync();
        var ticket = await api.CreateTicketAsync(customer.Id, Priority.High);
        api.SetTime("2026-03-02T09:15Z");
        var responded = await api.RecordFirstResponseAsync(ticket.Id);

        api.SetTime("2026-03-02T09:45Z");
        var again = await TestApi.ExpectProblemAsync(api.PostRawAsync($"/api/tickets/{ticket.Id}/first-response"), HttpStatusCode.Conflict);

        Assert.Equal(TestApi.At("2026-03-02T09:15Z"), responded.FirstResponse.StoppedAt);
        Assert.Equal("Ticket.FirstResponseAlreadyRecorded", again.Code);
        Assert.Equal(TestApi.At("2026-03-02T09:15Z"), (await api.GetTicketAsync(ticket.Id)).FirstResponse.StoppedAt);
    }

    [Fact]
    public async Task A_late_first_response_is_flagged_and_published_straight_away()
    {
        await using var api = TestApi.Start();
        var customer = await api.CreateStandardCustomerAsync();
        api.SetTime("2026-03-02T09:00Z");
        var ticket = await api.CreateTicketAsync(customer.Id, Priority.Critical);

        api.SetTime("2026-03-02T10:20Z");
        var responded = await api.RecordFirstResponseAsync(ticket.Id);

        Assert.True(responded.FirstResponse.IsBreached);
        Assert.Equal(TestApi.At("2026-03-02T10:20Z"), responded.FirstResponse.BreachedAt);
        var breach = Assert.Single(api.Events.Of<TicketSlaBreachedEvent>());
        Assert.Equal((ticket.Id, SlaTimerKind.FirstResponse, TestApi.At("2026-03-02T10:00Z")), (breach.TicketId, breach.Clock, breach.DueAt));
    }

    [Fact]
    public async Task Changing_priority_recalculates_from_creation_and_is_recorded_in_history()
    {
        await using var api = TestApi.Start();
        var customer = await api.CreateStandardCustomerAsync();
        api.SetTime("2026-03-02T09:00Z");
        var ticket = await api.CreateTicketAsync(customer.Id, Priority.Low);

        api.SetTime("2026-03-02T09:30Z");
        var escalated = await api.ChangePriorityAsync(ticket.Id, Priority.High);
        var unchanged = await api.ChangePriorityAsync(ticket.Id, Priority.High);

        Assert.Equal(Priority.High, escalated.Priority);
        Assert.Equal(TestApi.At("2026-03-02T11:00Z"), escalated.FirstResponse.DueAt);
        Assert.Equal(TestApi.At("2026-03-03T17:00Z"), escalated.Resolution.DueAt);
        var change = escalated.History[^1];
        Assert.Equal((2, TicketChangeType.PriorityChanged, (string?)"Low", "High", TestApi.At("2026-03-02T09:30Z")), (change.Sequence, change.ChangeType, change.From, change.To, change.OccurredAt));
        Assert.Equal(2, unchanged.History.Count);
    }

    [Fact]
    public async Task Priority_cannot_change_once_the_ticket_is_resolved()
    {
        await using var api = TestApi.Start();
        var customer = await api.CreateStandardCustomerAsync();
        var ticket = await api.CreateTicketAsync(customer.Id, Priority.Low);
        await api.ChangeStatusAsync(ticket.Id, TicketStatus.Resolved);

        var problem = await TestApi.ExpectProblemAsync(
            api.PutRawAsync($"/api/tickets/{ticket.Id}/priority", new ChangeTicketPriorityRequest(Priority.Critical)), HttpStatusCode.Conflict);

        Assert.Equal("Ticket.NotOpen", problem.Code);
        Assert.Equal(Priority.Low, (await api.GetTicketAsync(ticket.Id)).Priority);
    }

    [Fact]
    public async Task A_ticket_can_go_all_the_way_from_new_to_closed()
    {
        await using var api = TestApi.Start();
        var customer = await api.CreateStandardCustomerAsync();
        api.SetTime("2026-03-02T09:00Z");
        var ticket = await api.CreateTicketAsync(customer.Id, Priority.Medium);

        api.SetTime("2026-03-02T09:30Z");
        await api.ChangeStatusAsync(ticket.Id, TicketStatus.InProgress);
        api.SetTime("2026-03-02T11:00Z");
        var resolved = await api.ChangeStatusAsync(ticket.Id, TicketStatus.Resolved);
        api.SetTime("2026-03-03T09:00Z");
        var closed = await api.ChangeStatusAsync(ticket.Id, TicketStatus.Closed);

        Assert.Equal(TestApi.At("2026-03-02T11:00Z"), resolved.ResolvedAt);
        Assert.Equal(TestApi.At("2026-03-02T11:00Z"), resolved.FirstResponse.StoppedAt); // resolving counts as responding
        Assert.Equal(new[] { TicketStatus.Closed }, resolved.AllowedTransitions);
        Assert.Equal(TestApi.At("2026-03-03T09:00Z"), closed.ClosedAt);
        Assert.Empty(closed.AllowedTransitions);
        Assert.Equal(
            new[] { "Created:->New", "StatusChanged:New->InProgress", "StatusChanged:InProgress->Resolved", "StatusChanged:Resolved->Closed" },
            closed.History.Select(h => $"{h.ChangeType}:{h.From}->{h.To}"));
        Assert.Equal(new[] { 1, 2, 3, 4 }, closed.History.Select(h => h.Sequence));
    }

    [Theory]
    [InlineData(TicketStatus.Closed, "InProgress, WaitingOnCustomer, Resolved")]
    [InlineData(TicketStatus.New, "InProgress, WaitingOnCustomer, Resolved")]
    public async Task Invalid_transitions_are_409_and_name_the_allowed_statuses(TicketStatus target, string allowed)
    {
        await using var api = TestApi.Start();
        var customer = await api.CreateStandardCustomerAsync();
        var ticket = await api.CreateTicketAsync(customer.Id, Priority.High);

        var problem = await TestApi.ExpectProblemAsync(
            api.PutRawAsync($"/api/tickets/{ticket.Id}/status", new ChangeTicketStatusRequest(target)), HttpStatusCode.Conflict);

        Assert.Equal("Ticket.InvalidStatusTransition", problem.Code);
        Assert.Contains(allowed, problem.Detail, StringComparison.Ordinal);
        var unchanged = await api.GetTicketAsync(ticket.Id);
        Assert.Equal(TicketStatus.New, unchanged.Status);
        Assert.Single(unchanged.History);
    }

    [Fact]
    public async Task Unknown_status_values_are_bad_requests()
    {
        await using var api = TestApi.Start();
        var customer = await api.CreateStandardCustomerAsync();
        var ticket = await api.CreateTicketAsync(customer.Id, Priority.High);

        await TestApi.ExpectStatusAsync(
            api.SendRawJsonAsync(HttpMethod.Put, $"/api/tickets/{ticket.Id}/status", """{ "status": "Pending" }"""),
            HttpStatusCode.BadRequest);
        var numericUnknown = await TestApi.ExpectProblemAsync(
            api.SendRawJsonAsync(HttpMethod.Put, $"/api/tickets/{ticket.Id}/status", """{ "status": 42 }"""),
            HttpStatusCode.BadRequest);

        Assert.Equal("Ticket.InvalidStatus", numericUnknown.Code);
    }

    [Fact]
    public async Task Resolving_while_waiting_adds_the_wait_then_stops_both_clocks()
    {
        await using var api = TestApi.Start();
        var customer = await api.CreateStandardCustomerAsync();
        api.SetTime("2026-03-02T09:00Z");
        var ticket = await api.CreateTicketAsync(customer.Id, Priority.High);

        api.SetTime("2026-03-02T10:00Z");
        await api.ChangeStatusAsync(ticket.Id, TicketStatus.WaitingOnCustomer);
        api.SetTime("2026-03-02T12:00Z");
        var resolved = await api.ChangeStatusAsync(ticket.Id, TicketStatus.Resolved);
        var sla = await api.GetSlaAsync(ticket.Id);

        Assert.Equal(120, resolved.Resolution.PausedBusinessMinutes);
        Assert.Equal(TestApi.At("2026-03-04T11:00Z"), resolved.Resolution.DueAt); // 960 + 120 from Monday 09:00
        Assert.Equal(TestApi.At("2026-03-02T12:00Z"), resolved.Resolution.StoppedAt);
        Assert.Null(resolved.Resolution.PausedAt);
        Assert.Equal(SlaTimerState.Met, sla.Resolution.State);

        // The response clock was never paused: it was due at 11:00 and stopped at 12:00.
        Assert.Equal(SlaTimerState.Breached, sla.FirstResponse.State);
        Assert.Equal(-60, sla.FirstResponse.BusinessMinutesRemaining);
    }

    [Fact]
    public async Task A_ticket_resolved_late_reports_the_margin_it_missed_by()
    {
        await using var api = TestApi.Start();
        var customer = await api.CreateStandardCustomerAsync();
        api.SetTime("2026-03-02T09:00Z");
        var ticket = await api.CreateTicketAsync(customer.Id, Priority.Critical);
        api.SetTime("2026-03-02T09:30Z");
        await api.RecordFirstResponseAsync(ticket.Id);
        api.SetTime("2026-03-03T10:00Z");
        await api.ChangeStatusAsync(ticket.Id, TicketStatus.Resolved);

        api.SetTime("2026-03-05T12:00Z"); // later views keep the same, frozen numbers
        var sla = await api.GetSlaAsync(ticket.Id);

        Assert.Equal((SlaTimerState.Met, 30, true), (sla.FirstResponse.State, sla.FirstResponse.BusinessMinutesRemaining, sla.FirstResponse.IsMet));
        Assert.Equal((SlaTimerState.Breached, -60, false), (sla.Resolution.State, sla.Resolution.BusinessMinutesRemaining, sla.Resolution.IsMet));
        Assert.Equal(TestApi.At("2026-03-05T12:00Z"), sla.EvaluatedAt);
        Assert.Equal(TicketStatus.Resolved, sla.Status);
        Assert.Single(api.Events.Of<TicketSlaBreachedEvent>());
    }
}
