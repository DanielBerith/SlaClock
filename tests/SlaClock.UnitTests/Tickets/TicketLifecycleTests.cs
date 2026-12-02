using SlaClock.Domain.Calendars;
using SlaClock.Domain.Common;
using SlaClock.Domain.Policies;
using SlaClock.Domain.Tickets;
using SlaClock.Domain.Tickets.Events;
using static SlaClock.UnitTests.TestData;

namespace SlaClock.UnitTests.Tickets;

/// <summary>
/// Clock behaviour across a ticket's life. Standard policy: Critical 60/480, High 120/960,
/// Medium 240/1440, Low 480/2400. Calendar: Mon-Fri 09:00-17:00 UTC; week of Monday 2 March 2026.
/// </summary>
public sealed class TicketLifecycleTests
{
    private static readonly TimeSpan Threshold = TimeSpan.FromMinutes(30);

    private readonly BusinessTimeCalculator _calculator = Calculator();
    private readonly SlaPolicy _policy = StandardPolicy();

    [Fact]
    public void Several_pauses_accumulate_and_each_pushes_the_deadline()
    {
        var ticket = Create(Priority.Critical); // resolution due Monday 17:00

        Wait(ticket, "2026-03-02T10:00Z", "2026-03-02T10:30Z"); // 30 minutes: 480 + 30 from Monday 09:00
        Assert.Equal(At("2026-03-03T09:30Z"), ticket.Resolution.DueAt);

        Wait(ticket, "2026-03-02T11:00Z", "2026-03-02T12:15Z"); // 75 minutes

        Assert.Equal(TimeSpan.FromMinutes(105), ticket.Resolution.PausedBusinessTime);
        Assert.Equal(At("2026-03-03T10:45Z"), ticket.Resolution.DueAt);
    }

    [Fact]
    public void Waiting_entirely_outside_business_hours_does_not_move_the_deadline()
    {
        var ticket = Create(Priority.High); // resolution due Tuesday 17:00

        Wait(ticket, "2026-03-02T17:30Z", "2026-03-03T08:30Z");

        Assert.Equal(TimeSpan.Zero, ticket.Resolution.PausedBusinessTime);
        Assert.Equal(At("2026-03-03T17:00Z"), ticket.Resolution.DueAt);
    }

    [Fact]
    public void Waiting_over_a_weekend_counts_only_business_time()
    {
        var ticket = Create(Priority.Low); // resolution 2400 minutes -> Friday 17:00

        Wait(ticket, "2026-03-06T16:00Z", "2026-03-09T10:00Z"); // Fri 16-17 and Mon 09-10

        Assert.Equal(TimeSpan.FromMinutes(120), ticket.Resolution.PausedBusinessTime);
        Assert.Equal(At("2026-03-09T11:00Z"), ticket.Resolution.DueAt);
    }

    [Fact]
    public void Resolving_on_time_meets_the_resolution_clock()
    {
        var ticket = Create(Priority.Critical);
        ticket.RecordFirstResponse(At("2026-03-02T09:20Z"));

        ticket.ChangeStatus(TicketStatus.Resolved, _calculator, At("2026-03-02T16:59Z"));

        var sla = ticket.GetSlaSnapshot(_calculator, At("2026-03-04T12:00Z"));
        Assert.Equal(SlaTimerState.Met, sla.FirstResponse.State);
        Assert.Equal(SlaTimerState.Met, sla.Resolution.State);
        Assert.Equal(1, sla.Resolution.BusinessTimeRemaining.ToWholeMinutes());
        Assert.Equal(At("2026-03-02T16:59Z"), ticket.ResolvedAt);
        Assert.Empty(ticket.DomainEvents);
    }

    [Fact]
    public void Resolving_exactly_at_the_deadline_still_meets_it()
    {
        var ticket = Create(Priority.Critical);
        ticket.RecordFirstResponse(At("2026-03-02T10:00Z"));

        ticket.ChangeStatus(TicketStatus.Resolved, _calculator, At("2026-03-02T17:00Z"));

        Assert.False(ticket.FirstResponse.IsBreached);
        Assert.False(ticket.Resolution.IsBreached);
    }

    [Fact]
    public void Resolving_late_breaches_the_resolution_clock_and_raises_an_event()
    {
        var ticket = Create(Priority.Critical);
        ticket.RecordFirstResponse(At("2026-03-02T09:20Z"));

        ticket.ChangeStatus(TicketStatus.Resolved, _calculator, At("2026-03-03T09:45Z"));

        var breach = Assert.Single(ticket.DomainEvents.OfType<TicketSlaBreachedEvent>());
        Assert.Equal((SlaTimerKind.Resolution, At("2026-03-02T17:00Z"), At("2026-03-03T09:45Z")), (breach.Clock, breach.DueAt, breach.OccurredAt));
        var snapshot = ticket.GetSlaSnapshot(_calculator, At("2026-03-05T09:00Z")).Resolution;
        Assert.Equal(SlaTimerState.Breached, snapshot.State);
        Assert.Equal(-45, snapshot.BusinessTimeRemaining.ToWholeMinutes()); // frozen at resolution time
        Assert.False(snapshot.IsMet);
    }

    [Fact]
    public void Closing_a_resolved_ticket_ends_its_life()
    {
        var ticket = Create(Priority.High);
        ticket.ChangeStatus(TicketStatus.Resolved, _calculator, At("2026-03-02T10:00Z"));

        var closed = ticket.ChangeStatus(TicketStatus.Closed, _calculator, At("2026-03-03T10:00Z"));

        Assert.True(closed.IsSuccess);
        Assert.Equal(At("2026-03-03T10:00Z"), ticket.ClosedAt);
        Assert.False(ticket.IsOpen);
        Assert.Empty(ticket.AllowedTransitions);
        Assert.Equal(ErrorType.Conflict, ticket.RecordFirstResponse(At("2026-03-03T11:00Z")).Error?.Type);
        Assert.Equal(ErrorType.Conflict, ticket.ChangePriority(Priority.Low, _policy, _calculator, At("2026-03-03T11:00Z")).Error?.Type);
    }

    [Fact]
    public void The_monitor_ignores_resolved_and_closed_tickets()
    {
        var ticket = Create(Priority.Critical);
        ticket.ChangeStatus(TicketStatus.Resolved, _calculator, At("2026-03-02T09:30Z"));
        ticket.ClearDomainEvents();
        var updatedAt = ticket.UpdatedAt;

        ticket.EvaluateSla(_calculator, At("2026-03-10T09:00Z"), Threshold);

        Assert.Empty(ticket.DomainEvents);
        Assert.Equal(updatedAt, ticket.UpdatedAt);
    }

    [Fact]
    public void The_resolution_clock_also_warns_before_it_breaches()
    {
        var ticket = Create(Priority.Critical);
        ticket.RecordFirstResponse(At("2026-03-02T09:10Z"));

        ticket.EvaluateSla(_calculator, At("2026-03-02T16:40Z"), Threshold);

        var warning = Assert.Single(ticket.DomainEvents.OfType<TicketSlaAtRiskEvent>());
        Assert.Equal((SlaTimerKind.Resolution, 20), (warning.Clock, warning.BusinessMinutesRemaining));
        Assert.Equal(At("2026-03-02T16:40Z"), ticket.UpdatedAt);
    }

    [Fact]
    public void A_target_shorter_than_the_threshold_warns_on_the_first_evaluation()
    {
        var ticket = Create(Priority.Critical);

        ticket.EvaluateSla(_calculator, At("2026-03-02T09:00Z"), TimeSpan.FromMinutes(90));

        var warning = Assert.Single(ticket.DomainEvents.OfType<TicketSlaAtRiskEvent>());
        Assert.Equal((SlaTimerKind.FirstResponse, 60), (warning.Clock, warning.BusinessMinutesRemaining));
    }

    [Fact]
    public void An_evaluation_with_nothing_to_report_does_not_touch_the_ticket()
    {
        var ticket = Create(Priority.Low);

        ticket.EvaluateSla(_calculator, At("2026-03-02T10:00Z"), Threshold);

        Assert.Empty(ticket.DomainEvents);
        Assert.Equal(At("2026-03-02T09:00Z"), ticket.UpdatedAt);
    }

    [Fact]
    public void A_priority_change_resets_the_warning_for_the_new_deadline()
    {
        var ticket = Create(Priority.Critical);
        ticket.EvaluateSla(_calculator, At("2026-03-02T09:40Z"), Threshold); // warned for the 10:00 deadline
        Assert.NotNull(ticket.FirstResponse.AtRiskAt);

        ticket.ChangePriority(Priority.High, _policy, _calculator, At("2026-03-02T09:45Z")); // now due 11:00
        Assert.Null(ticket.FirstResponse.AtRiskAt);
        ticket.EvaluateSla(_calculator, At("2026-03-02T10:35Z"), Threshold);

        Assert.Equal(2, ticket.DomainEvents.OfType<TicketSlaAtRiskEvent>().Count());
    }

    [Fact]
    public void Changing_to_the_same_priority_does_nothing()
    {
        var ticket = Create(Priority.High);

        var result = ticket.ChangePriority(Priority.High, _policy, _calculator, At("2026-03-02T10:00Z"));

        Assert.True(result.IsSuccess);
        Assert.Single(ticket.History);
        Assert.Equal(At("2026-03-02T09:00Z"), ticket.UpdatedAt);
    }

    [Fact]
    public void Changing_priority_while_waiting_recalculates_and_the_wait_is_added_on_resume()
    {
        var ticket = Create(Priority.Medium);
        ticket.ChangeStatus(TicketStatus.WaitingOnCustomer, _calculator, At("2026-03-02T10:00Z"));

        ticket.ChangePriority(Priority.Critical, _policy, _calculator, At("2026-03-02T11:00Z"));
        Assert.Equal(At("2026-03-02T17:00Z"), ticket.Resolution.DueAt); // no completed pause yet
        Assert.True(ticket.Resolution.IsPaused);

        ticket.ChangeStatus(TicketStatus.InProgress, _calculator, At("2026-03-02T12:00Z"));

        Assert.Equal(At("2026-03-03T11:00Z"), ticket.Resolution.DueAt); // + 120 minutes waited
    }

    [Fact]
    public void A_policy_from_another_contract_is_a_programming_error()
    {
        var ticket = Create(Priority.High);

        Assert.Throws<ArgumentException>(() => ticket.ChangePriority(Priority.Low, StandardPolicy(), _calculator, At("2026-03-02T10:00Z")));
    }

    [Fact]
    public void Undefined_status_and_priority_values_are_rejected()
    {
        var ticket = Create(Priority.High);

        Assert.Equal(TicketErrors.InvalidStatus, ticket.ChangeStatus((TicketStatus)0, _calculator, At("2026-03-02T10:00Z")).Error);
        Assert.Equal(TicketErrors.InvalidPriority, ticket.ChangePriority((Priority)9, _policy, _calculator, At("2026-03-02T10:00Z")).Error);
        Assert.Single(ticket.History);
    }

    [Fact]
    public void A_snapshot_of_a_paused_clock_includes_the_pause_in_progress()
    {
        var ticket = Create(Priority.High);
        Wait(ticket, "2026-03-02T10:00Z", "2026-03-02T11:00Z"); // 60 completed
        ticket.ChangeStatus(TicketStatus.WaitingOnCustomer, _calculator, At("2026-03-02T15:00Z"));

        var snapshot = ticket.GetSlaSnapshot(_calculator, At("2026-03-02T16:30Z")).Resolution;

        Assert.True(snapshot.IsPaused);
        Assert.Equal(150, snapshot.PausedBusinessTime.ToWholeMinutes()); // 60 + 90 in progress
        Assert.Equal(TimeSpan.FromMinutes(60), ticket.Resolution.PausedBusinessTime);
    }

    [Fact]
    public void A_snapshot_of_a_running_clock_counts_down_in_business_time()
    {
        var ticket = Create(Priority.High); // first response due 11:00

        var overnight = ticket.GetSlaSnapshot(_calculator, At("2026-03-02T08:00Z")).FirstResponse;
        var midway = ticket.GetSlaSnapshot(_calculator, At("2026-03-02T10:15Z")).FirstResponse;

        Assert.Equal((SlaTimerState.Running, 120), (overnight.State, overnight.BusinessTimeRemaining.ToWholeMinutes()));
        Assert.Equal((SlaTimerState.Running, 45), (midway.State, midway.BusinessTimeRemaining.ToWholeMinutes()));
        Assert.False(midway.IsMet);
        Assert.False(midway.IsBreached);
    }

    [Fact]
    public void Each_change_moves_UpdatedAt_forward()
    {
        var ticket = Create(Priority.High);

        ticket.ChangeStatus(TicketStatus.InProgress, _calculator, At("2026-03-02T09:30Z"));
        Assert.Equal(At("2026-03-02T09:30Z"), ticket.UpdatedAt);

        ticket.RecordFirstResponse(At("2026-03-02T09:40Z"));
        Assert.Equal(At("2026-03-02T09:40Z"), ticket.UpdatedAt);

        ticket.ChangePriority(Priority.Low, _policy, _calculator, At("2026-03-02T09:50Z"));
        Assert.Equal(At("2026-03-02T09:50Z"), ticket.UpdatedAt);
    }

    [Fact]
    public void A_rejected_change_leaves_the_ticket_untouched()
    {
        var ticket = Create(Priority.High);
        ticket.ChangeStatus(TicketStatus.Resolved, _calculator, At("2026-03-02T10:00Z"));
        var before = (ticket.Status, ticket.UpdatedAt, ticket.History.Count, ticket.Priority);

        ticket.ChangeStatus(TicketStatus.InProgress, _calculator, At("2026-03-02T11:00Z"));
        ticket.ChangePriority(Priority.Critical, _policy, _calculator, At("2026-03-02T11:00Z"));
        ticket.RecordFirstResponse(At("2026-03-02T11:00Z"));

        Assert.Equal(before, (ticket.Status, ticket.UpdatedAt, ticket.History.Count, ticket.Priority));
    }

    private Ticket Create(Priority priority) =>
        Ticket.Create(CustomerOn(_policy), _policy, "Checkout fails", null, priority, _calculator, At("2026-03-02T09:00Z")).Value;

    private void Wait(Ticket ticket, string from, string until)
    {
        Assert.True(ticket.ChangeStatus(TicketStatus.WaitingOnCustomer, _calculator, At(from)).IsSuccess);
        Assert.True(ticket.ChangeStatus(TicketStatus.InProgress, _calculator, At(until)).IsSuccess);
    }
}
