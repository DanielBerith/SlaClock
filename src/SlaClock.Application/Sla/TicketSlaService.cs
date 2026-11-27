using SlaClock.Application.Abstractions.Persistence;
using SlaClock.Application.Calendars;
using SlaClock.Application.Common;
using SlaClock.Domain.Common;
using SlaClock.Domain.Policies;
using SlaClock.Domain.Tickets;

namespace SlaClock.Application.Sla;

public sealed record SlaClockStatusResponse(
    SlaTimerState State,
    int TargetMinutes,
    DateTimeOffset DueAt,
    int BusinessMinutesRemaining,
    bool IsPaused,
    bool IsMet,
    bool IsBreached,
    DateTimeOffset? StoppedAt,
    int PausedBusinessMinutes)
{
    internal static SlaClockStatusResponse From(SlaTimerSnapshot snapshot) => new(
        snapshot.State,
        snapshot.TargetMinutes,
        snapshot.DueAt,
        snapshot.BusinessTimeRemaining.ToWholeMinutes(),
        snapshot.IsPaused,
        snapshot.IsMet,
        snapshot.IsBreached,
        snapshot.StoppedAt,
        snapshot.PausedBusinessTime.ToWholeMinutes());
}

/// <summary>
/// Live SLA view of a ticket. For a running clock, "remaining" is measured from now. For a paused
/// clock it is frozen at the moment of pausing. For a stopped clock it is the margin left when it
/// stopped (negative if late).
/// </summary>
public sealed record TicketSlaStatusResponse(
    Guid TicketId,
    TicketStatus Status,
    Priority Priority,
    DateTimeOffset EvaluatedAt,
    SlaClockStatusResponse FirstResponse,
    SlaClockStatusResponse Resolution);

public sealed record DueSoonResponse(
    Guid TicketId,
    string Title,
    Guid CustomerId,
    Priority Priority,
    TicketStatus Status,
    SlaTimerKind Clock,
    DateTimeOffset DueAt,
    int BusinessMinutesRemaining);

public sealed class TicketSlaService(ITicketRepository tickets, SlaCalendarResolver calendars, TimeProvider timeProvider)
{
    public const int DefaultDueSoonMinutes = 60;
    public const int MaxDueSoonMinutes = 43_200;

    public async Task<Result<TicketSlaStatusResponse>> GetStatusAsync(Guid ticketId, CancellationToken cancellationToken)
    {
        var ticket = await tickets.GetByIdAsync(ticketId, includeHistory: false, cancellationToken);
        if (ticket is null)
        {
            return ApplicationErrors.TicketNotFound(ticketId);
        }

        var calculator = await calendars.ForCustomerAsync(ticket.CustomerId, cancellationToken);
        var now = timeProvider.GetUtcNow();
        var snapshot = ticket.GetSlaSnapshot(calculator, now);

        return new TicketSlaStatusResponse(
            ticket.Id,
            ticket.Status,
            ticket.Priority,
            now,
            SlaClockStatusResponse.From(snapshot.FirstResponse),
            SlaClockStatusResponse.From(snapshot.Resolution));
    }

    /// <summary>
    /// Running clocks on open tickets whose deadline falls within the next <paramref name="withinMinutes"/>
    /// business minutes, soonest first. Paused clocks and clocks already past due are excluded.
    /// </summary>
    public async Task<Result<IReadOnlyList<DueSoonResponse>>> ListDueSoonAsync(int? withinMinutes, CancellationToken cancellationToken)
    {
        var minutes = withinMinutes ?? DefaultDueSoonMinutes;
        if (minutes is < 1 or > MaxDueSoonMinutes)
        {
            return ApplicationErrors.OutOfRange("Sla.InvalidWindow", "withinMinutes", 1, MaxDueSoonMinutes);
        }

        // One calendar system-wide for now. With per-customer calendars this needs a horizon per calendar.
        var calculator = await calendars.SystemAsync(cancellationToken);
        var now = timeProvider.GetUtcNow();
        var horizon = calculator.AddBusinessTime(now, TimeSpan.FromMinutes(minutes));

        var candidates = await tickets.ListWithRunningClockDueByAsync(horizon, cancellationToken);
        var items = new List<DueSoonResponse>();
        foreach (var ticket in candidates)
        {
            foreach (var (kind, timer) in new[] { (SlaTimerKind.FirstResponse, ticket.FirstResponse), (SlaTimerKind.Resolution, ticket.Resolution) })
            {
                if (timer.IsRunning && timer.DueAt > now && timer.DueAt <= horizon)
                {
                    items.Add(new DueSoonResponse(
                        ticket.Id,
                        ticket.Title,
                        ticket.CustomerId,
                        ticket.Priority,
                        ticket.Status,
                        kind,
                        timer.DueAt,
                        calculator.BusinessTimeBetween(now, timer.DueAt).ToWholeMinutes()));
                }
            }
        }

        return Result<IReadOnlyList<DueSoonResponse>>.Success(items.OrderBy(i => i.DueAt).ToList());
    }
}
