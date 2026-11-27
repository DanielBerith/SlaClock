using SlaClock.Domain.Calendars;
using SlaClock.Domain.Common;
using SlaClock.Domain.Policies;
using SlaClock.Domain.Tickets;
using SlaClock.Domain.Tickets.Events;
using static SlaClock.UnitTests.TestData;

namespace SlaClock.UnitTests.Tickets;

public sealed class TicketSlaTests
{
    private static readonly TimeSpan AtRiskThreshold = TimeSpan.FromMinutes(30);

    private readonly BusinessTimeCalculator _calculator = Calculator();
    private readonly SlaPolicy _policy = StandardPolicy();

    [Fact]
    public void Creating_a_ticket_calculates_both_deadlines_in_business_time()
    {
        // Logged Monday 08:00, before opening. High = 120 / 960 minutes.
        var ticket = Create(Priority.High, "2026-03-02T08:00Z");

        Assert.Equal(At("2026-03-02T11:00Z"), ticket.FirstResponse.DueAt);
        Assert.Equal(At("2026-03-03T17:00Z"), ticket.Resolution.DueAt);
        Assert.Equal(TicketStatus.New, ticket.Status);
    }

    [Fact]
    public void First_response_before_the_deadline_is_met()
    {
        var ticket = Create(Priority.High, "2026-03-02T09:00Z");

        Assert.True(ticket.RecordFirstResponse(At("2026-03-02T10:30Z")).IsSuccess);

        var snapshot = ticket.GetSlaSnapshot(_calculator, At("2026-03-02T12:00Z")).FirstResponse;
        Assert.Equal(SlaTimerState.Met, snapshot.State);
        Assert.Equal(30, snapshot.BusinessTimeRemaining.ToWholeMinutes());
        Assert.Empty(ticket.DomainEvents);
    }

    [Fact]
    public void First_response_after_the_deadline_is_breached_and_raises_an_event()
    {
        var ticket = Create(Priority.High, "2026-03-02T09:00Z");

        ticket.RecordFirstResponse(At("2026-03-02T11:15Z"));

        Assert.True(ticket.FirstResponse.IsBreached);
        var breach = Assert.Single(ticket.DomainEvents.OfType<TicketSlaBreachedEvent>());
        Assert.Equal(SlaTimerKind.FirstResponse, breach.Clock);
        Assert.Equal(-15, ticket.GetSlaSnapshot(_calculator, At("2026-03-02T12:00Z")).FirstResponse.BusinessTimeRemaining.ToWholeMinutes());
    }

    [Fact]
    public void First_response_can_only_be_recorded_once()
    {
        var ticket = Create(Priority.High, "2026-03-02T09:00Z");
        ticket.RecordFirstResponse(At("2026-03-02T09:30Z"));

        var second = ticket.RecordFirstResponse(At("2026-03-02T09:45Z"));

        Assert.Equal(TicketErrors.FirstResponseAlreadyRecorded, second.Error);
    }

    [Fact]
    public void Pause_and_resume_pushes_the_resolution_deadline_by_business_time_spent_waiting()
    {
        // Critical: resolution 480 minutes -> due Monday 17:00.
        var ticket = Create(Priority.Critical, "2026-03-02T09:00Z");
        ticket.RecordFirstResponse(At("2026-03-02T09:30Z"));
        ticket.ChangeStatus(TicketStatus.InProgress, _calculator, At("2026-03-02T09:30Z"));
        Assert.Equal(At("2026-03-02T17:00Z"), ticket.Resolution.DueAt);

        // Waiting from Monday 15:00 to Tuesday 11:00 = 2h Monday + 2h Tuesday = 240 business minutes.
        ticket.ChangeStatus(TicketStatus.WaitingOnCustomer, _calculator, At("2026-03-02T15:00Z"));

        var whilePaused = ticket.GetSlaSnapshot(_calculator, At("2026-03-03T10:00Z")).Resolution;
        Assert.Equal(SlaTimerState.Paused, whilePaused.State);
        Assert.Equal(120, whilePaused.BusinessTimeRemaining.ToWholeMinutes()); // frozen at the moment of pausing
        Assert.Equal(180, whilePaused.PausedBusinessTime.ToWholeMinutes());

        ticket.ChangeStatus(TicketStatus.InProgress, _calculator, At("2026-03-03T11:00Z"));

        Assert.Equal(TimeSpan.FromMinutes(240), ticket.Resolution.PausedBusinessTime);
        Assert.Equal(At("2026-03-03T13:00Z"), ticket.Resolution.DueAt);
        Assert.Equal(SlaTimerState.Running, ticket.GetSlaSnapshot(_calculator, At("2026-03-03T11:00Z")).Resolution.State);
    }

    [Fact]
    public void Waiting_on_customer_does_not_pause_the_first_response_clock()
    {
        var ticket = Create(Priority.High, "2026-03-02T09:00Z");

        ticket.ChangeStatus(TicketStatus.WaitingOnCustomer, _calculator, At("2026-03-02T09:30Z"));

        Assert.False(ticket.FirstResponse.IsPaused);
        Assert.True(ticket.Resolution.IsPaused);
        Assert.Equal(At("2026-03-02T11:00Z"), ticket.FirstResponse.DueAt);
    }

    [Fact]
    public void Paused_resolution_clock_is_not_breached_while_waiting()
    {
        var ticket = Create(Priority.Critical, "2026-03-02T09:00Z");
        ticket.RecordFirstResponse(At("2026-03-02T09:10Z"));
        ticket.ChangeStatus(TicketStatus.WaitingOnCustomer, _calculator, At("2026-03-02T15:00Z"));

        // Well past the original Monday 17:00 deadline.
        ticket.EvaluateSla(_calculator, At("2026-03-04T12:00Z"), AtRiskThreshold);

        Assert.False(ticket.Resolution.IsBreached);
        Assert.Empty(ticket.DomainEvents);
    }

    [Fact]
    public void Resolving_from_waiting_resumes_then_stops_the_clock_and_counts_as_first_response()
    {
        var ticket = Create(Priority.Critical, "2026-03-02T09:00Z");
        ticket.ChangeStatus(TicketStatus.WaitingOnCustomer, _calculator, At("2026-03-02T09:30Z"));

        ticket.ChangeStatus(TicketStatus.Resolved, _calculator, At("2026-03-02T10:30Z"));

        Assert.Equal(At("2026-03-02T10:30Z"), ticket.FirstResponse.StoppedAt);
        Assert.Equal(At("2026-03-02T10:30Z"), ticket.Resolution.StoppedAt);
        Assert.Equal(TimeSpan.FromMinutes(60), ticket.Resolution.PausedBusinessTime);
        Assert.Equal(SlaTimerState.Met, ticket.GetSlaSnapshot(_calculator, At("2026-03-05T09:00Z")).Resolution.State);
    }

    [Fact]
    public void Priority_change_recalculates_deadlines_from_the_original_creation_time()
    {
        // Created Low (480 / 2400) on Monday 09:00, escalated to Critical (60 / 480) at 09:30.
        var ticket = Create(Priority.Low, "2026-03-02T09:00Z");

        var result = ticket.ChangePriority(Priority.Critical, _policy, _calculator, At("2026-03-02T09:30Z"));

        Assert.True(result.IsSuccess);
        Assert.Equal(Priority.Critical, ticket.Priority);
        Assert.Equal(At("2026-03-02T10:00Z"), ticket.FirstResponse.DueAt);
        Assert.Equal(At("2026-03-02T17:00Z"), ticket.Resolution.DueAt);
        Assert.Empty(ticket.DomainEvents);
    }

    [Fact]
    public void Priority_change_keeps_business_time_already_spent_paused()
    {
        // Medium (240 / 1440), paused Monday 10:00-12:00 (120 minutes), then changed to High (120 / 960).
        var ticket = Create(Priority.Medium, "2026-03-02T09:00Z");
        ticket.ChangeStatus(TicketStatus.WaitingOnCustomer, _calculator, At("2026-03-02T10:00Z"));
        ticket.ChangeStatus(TicketStatus.InProgress, _calculator, At("2026-03-02T12:00Z"));

        ticket.ChangePriority(Priority.High, _policy, _calculator, At("2026-03-02T13:00Z"));

        // Resolution: 960 + 120 paused = 1080 business minutes from Monday 09:00 -> Wednesday 11:00.
        Assert.Equal(At("2026-03-04T11:00Z"), ticket.Resolution.DueAt);

        // First response is never paused: 120 minutes from Monday 09:00 -> 11:00, already passed at 13:00.
        Assert.Equal(At("2026-03-02T11:00Z"), ticket.FirstResponse.DueAt);
        Assert.True(ticket.FirstResponse.IsBreached);
        var breach = Assert.Single(ticket.DomainEvents.OfType<TicketSlaBreachedEvent>());
        Assert.Equal(SlaTimerKind.FirstResponse, breach.Clock);
    }

    [Fact]
    public void Lowering_priority_clears_a_breach_that_the_new_deadline_no_longer_has()
    {
        var ticket = Create(Priority.Critical, "2026-03-02T09:00Z");
        ticket.EvaluateSla(_calculator, At("2026-03-02T10:30Z"), AtRiskThreshold);
        Assert.True(ticket.FirstResponse.IsBreached);

        ticket.ChangePriority(Priority.Low, _policy, _calculator, At("2026-03-02T10:45Z"));

        Assert.False(ticket.FirstResponse.IsBreached);
        Assert.Equal(At("2026-03-02T17:00Z"), ticket.FirstResponse.DueAt);
    }

    [Fact]
    public void Priority_cannot_change_once_resolved()
    {
        var ticket = Create(Priority.Low, "2026-03-02T09:00Z");
        ticket.ChangeStatus(TicketStatus.Resolved, _calculator, At("2026-03-02T10:00Z"));

        var result = ticket.ChangePriority(Priority.High, _policy, _calculator, At("2026-03-02T11:00Z"));

        Assert.Equal(ErrorType.Conflict, result.Error?.Type);
    }

    [Theory]
    [InlineData(TicketStatus.New, TicketStatus.Closed)]
    [InlineData(TicketStatus.New, TicketStatus.New)]
    [InlineData(TicketStatus.InProgress, TicketStatus.New)]
    [InlineData(TicketStatus.WaitingOnCustomer, TicketStatus.Closed)]
    [InlineData(TicketStatus.Resolved, TicketStatus.InProgress)]
    [InlineData(TicketStatus.Closed, TicketStatus.InProgress)]
    [InlineData(TicketStatus.Closed, TicketStatus.Resolved)]
    public void Invalid_status_transitions_are_rejected(TicketStatus from, TicketStatus to)
    {
        var ticket = Create(Priority.Medium, "2026-03-02T09:00Z");
        MoveTo(ticket, from);
        var historyBefore = ticket.History.Count;

        var result = ticket.ChangeStatus(to, _calculator, At("2026-03-02T16:00Z"));

        Assert.True(result.IsFailure);
        Assert.Equal("Ticket.InvalidStatusTransition", result.Error.Code);
        Assert.Equal(from, ticket.Status);
        Assert.Equal(historyBefore, ticket.History.Count);
    }

    [Fact]
    public void Every_status_and_priority_change_is_recorded_in_history()
    {
        var ticket = Create(Priority.Low, "2026-03-02T09:00Z");
        ticket.ChangeStatus(TicketStatus.InProgress, _calculator, At("2026-03-02T09:10Z"));
        ticket.ChangePriority(Priority.High, _policy, _calculator, At("2026-03-02T09:20Z"));
        ticket.ChangeStatus(TicketStatus.Resolved, _calculator, At("2026-03-02T09:30Z"));

        Assert.Collection(
            ticket.History,
            h => Assert.Equal((1, TicketChangeType.Created, (string?)null, "New"), (h.Sequence, h.ChangeType, h.FromValue, h.ToValue)),
            h => Assert.Equal((2, TicketChangeType.StatusChanged, (string?)"New", "InProgress"), (h.Sequence, h.ChangeType, h.FromValue, h.ToValue)),
            h => Assert.Equal((3, TicketChangeType.PriorityChanged, (string?)"Low", "High"), (h.Sequence, h.ChangeType, h.FromValue, h.ToValue)),
            h => Assert.Equal((4, TicketChangeType.StatusChanged, (string?)"InProgress", "Resolved"), (h.Sequence, h.ChangeType, h.FromValue, h.ToValue)));
    }

    [Fact]
    public void Monitor_raises_at_risk_and_breach_events_once_each()
    {
        // Critical first response due Monday 10:00.
        var ticket = Create(Priority.Critical, "2026-03-02T09:00Z");

        ticket.EvaluateSla(_calculator, At("2026-03-02T09:20Z"), AtRiskThreshold);
        Assert.Empty(ticket.DomainEvents);

        ticket.EvaluateSla(_calculator, At("2026-03-02T09:35Z"), AtRiskThreshold);
        ticket.EvaluateSla(_calculator, At("2026-03-02T09:40Z"), AtRiskThreshold);
        var atRisk = Assert.Single(ticket.DomainEvents.OfType<TicketSlaAtRiskEvent>());
        Assert.Equal(25, atRisk.BusinessMinutesRemaining);

        ticket.EvaluateSla(_calculator, At("2026-03-02T10:01Z"), AtRiskThreshold);
        ticket.EvaluateSla(_calculator, At("2026-03-02T10:02Z"), AtRiskThreshold);
        var breach = Assert.Single(ticket.DomainEvents.OfType<TicketSlaBreachedEvent>());
        Assert.Equal(At("2026-03-02T10:00Z"), breach.DueAt);
    }

    private Ticket Create(Priority priority, string createdAt) =>
        Ticket.Create(CustomerOn(_policy), _policy, "Checkout fails", null, priority, _calculator, At(createdAt)).Value;

    private void MoveTo(Ticket ticket, TicketStatus status)
    {
        var at = At("2026-03-02T10:00Z");
        TicketStatus[] path = status switch
        {
            TicketStatus.New => [],
            TicketStatus.InProgress => [TicketStatus.InProgress],
            TicketStatus.WaitingOnCustomer => [TicketStatus.WaitingOnCustomer],
            TicketStatus.Resolved => [TicketStatus.Resolved],
            TicketStatus.Closed => [TicketStatus.Resolved, TicketStatus.Closed],
            _ => throw new ArgumentOutOfRangeException(nameof(status)),
        };

        foreach (var step in path)
        {
            Assert.True(ticket.ChangeStatus(step, _calculator, at).IsSuccess);
        }
    }
}
