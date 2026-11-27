using SlaClock.Domain.Calendars;
using SlaClock.Domain.Common;
using SlaClock.Domain.Customers;
using SlaClock.Domain.Policies;
using SlaClock.Domain.Tickets.Events;

namespace SlaClock.Domain.Tickets;

public sealed class Ticket : AggregateRoot
{
    public const int TitleMaxLength = 200;
    public const int DescriptionMaxLength = 4000;

    private readonly List<TicketHistoryEntry> _history = [];

    // Persisted, so history sequence numbers stay unique even when History is not loaded.
    private int _lastHistorySequence;

    private Ticket()
    {
    }

    public Guid CustomerId { get; private set; }

    /// <summary>The policy in force when the ticket was created. Priority changes use its current targets.</summary>
    public Guid SlaPolicyId { get; private set; }

    public string Title { get; private set; } = null!;

    public string? Description { get; private set; }

    public Priority Priority { get; private set; }

    public TicketStatus Status { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public DateTimeOffset? ResolvedAt { get; private set; }

    public DateTimeOffset? ClosedAt { get; private set; }

    public SlaTimer FirstResponse { get; private set; } = null!;

    public SlaTimer Resolution { get; private set; } = null!;

    public IReadOnlyList<TicketHistoryEntry> History => _history;

    public bool IsOpen => Status is not (TicketStatus.Resolved or TicketStatus.Closed);

    public bool IsBreached => FirstResponse.IsBreached || Resolution.IsBreached;

    public IReadOnlyList<TicketStatus> AllowedTransitions => TicketStatusTransitions.AllowedFrom(Status);

    public static Result<Ticket> Create(
        Customer customer,
        SlaPolicy policy,
        string? title,
        string? description,
        Priority priority,
        BusinessTimeCalculator calculator,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(customer);
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(calculator);
        if (customer.SlaPolicyId != policy.Id)
        {
            throw new ArgumentException("The policy must be the customer's SLA policy.", nameof(policy));
        }

        if (string.IsNullOrWhiteSpace(title))
        {
            return TicketErrors.TitleRequired;
        }

        if (title.Trim().Length > TitleMaxLength)
        {
            return TicketErrors.TitleTooLong;
        }

        if (description?.Trim().Length > DescriptionMaxLength)
        {
            return TicketErrors.DescriptionTooLong;
        }

        if (!Enum.IsDefined(priority))
        {
            return TicketErrors.InvalidPriority;
        }

        var target = policy.TargetFor(priority);
        var ticket = new Ticket
        {
            CustomerId = customer.Id,
            SlaPolicyId = policy.Id,
            Title = title.Trim(),
            Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim(),
            Priority = priority,
            Status = TicketStatus.New,
            CreatedAt = now,
            UpdatedAt = now,
            FirstResponse = SlaTimer.Start(target.FirstResponseMinutes, now, calculator),
            Resolution = SlaTimer.Start(target.ResolutionMinutes, now, calculator),
        };

        ticket.AddHistory(TicketChangeType.Created, null, TicketStatus.New.ToString(), now);
        return ticket;
    }

    public Result ChangeStatus(TicketStatus newStatus, BusinessTimeCalculator calculator, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(calculator);
        if (!Enum.IsDefined(newStatus))
        {
            return TicketErrors.InvalidStatus;
        }

        if (!TicketStatusTransitions.IsAllowed(Status, newStatus))
        {
            return TicketErrors.InvalidTransition(Status, newStatus);
        }

        var previous = Status;

        // Leaving WaitingOnCustomer pushes the resolution deadline out by the business time spent waiting.
        if (previous == TicketStatus.WaitingOnCustomer)
        {
            Resolution.Resume(now, calculator);
        }

        switch (newStatus)
        {
            case TicketStatus.WaitingOnCustomer:
                Resolution.Pause(now);
                break;

            case TicketStatus.Resolved:
                // Resolving answers the customer, so it also stops a first-response clock still running.
                FirstResponse.Stop(now);
                Resolution.Stop(now);
                ResolvedAt = now;
                break;

            case TicketStatus.Closed:
                ClosedAt = now;
                break;
        }

        Status = newStatus;
        UpdatedAt = now;
        AddHistory(TicketChangeType.StatusChanged, previous.ToString(), newStatus.ToString(), now);
        EvaluateBreaches(now);
        return Result.Success();
    }

    public Result RecordFirstResponse(DateTimeOffset now)
    {
        if (!IsOpen)
        {
            return TicketErrors.NotOpen(Status);
        }

        if (FirstResponse.IsStopped)
        {
            return TicketErrors.FirstResponseAlreadyRecorded;
        }

        FirstResponse.Stop(now);
        UpdatedAt = now;
        EvaluateBreaches(now);
        return Result.Success();
    }

    /// <summary>
    /// Changes the priority and recalculates both deadlines from the original creation time, as if the
    /// ticket had always had the new priority. Business time already spent paused stays included.
    /// Breach flags are re-evaluated against the new deadlines.
    /// </summary>
    public Result ChangePriority(Priority newPriority, SlaPolicy policy, BusinessTimeCalculator calculator, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(calculator);
        if (policy.Id != SlaPolicyId)
        {
            throw new ArgumentException("The policy must be the ticket's SLA policy.", nameof(policy));
        }

        if (!Enum.IsDefined(newPriority))
        {
            return TicketErrors.InvalidPriority;
        }

        if (!IsOpen)
        {
            return TicketErrors.NotOpen(Status);
        }

        if (newPriority == Priority)
        {
            return Result.Success();
        }

        var previous = Priority;
        var target = policy.TargetFor(newPriority);
        Priority = newPriority;
        FirstResponse.Retarget(target.FirstResponseMinutes, calculator);
        Resolution.Retarget(target.ResolutionMinutes, calculator);
        UpdatedAt = now;
        AddHistory(TicketChangeType.PriorityChanged, previous.ToString(), newPriority.ToString(), now);
        EvaluateBreaches(now);
        return Result.Success();
    }

    /// <summary>
    /// Called by the SLA monitor: flags breached clocks and warns about clocks close to breaching.
    /// Each event is raised once per deadline.
    /// </summary>
    public void EvaluateSla(BusinessTimeCalculator calculator, DateTimeOffset now, TimeSpan atRiskThreshold)
    {
        ArgumentNullException.ThrowIfNull(calculator);
        if (!IsOpen)
        {
            return;
        }

        var changed = EvaluateBreaches(now);
        changed |= CheckAtRisk(SlaTimerKind.FirstResponse, FirstResponse, calculator, now, atRiskThreshold);
        changed |= CheckAtRisk(SlaTimerKind.Resolution, Resolution, calculator, now, atRiskThreshold);

        if (changed)
        {
            UpdatedAt = now;
        }
    }

    public TicketSlaSnapshot GetSlaSnapshot(BusinessTimeCalculator calculator, DateTimeOffset now) =>
        new(FirstResponse.Snapshot(calculator, now), Resolution.Snapshot(calculator, now));

    private bool EvaluateBreaches(DateTimeOffset now)
    {
        var firstResponseBreached = EvaluateBreach(SlaTimerKind.FirstResponse, FirstResponse, now);
        var resolutionBreached = EvaluateBreach(SlaTimerKind.Resolution, Resolution, now);
        return firstResponseBreached || resolutionBreached;
    }

    private bool EvaluateBreach(SlaTimerKind kind, SlaTimer timer, DateTimeOffset now)
    {
        if (!timer.UpdateBreach(now))
        {
            return false;
        }

        Raise(new TicketSlaBreachedEvent(Id, kind, timer.DueAt, now));
        return true;
    }

    private bool CheckAtRisk(SlaTimerKind kind, SlaTimer timer, BusinessTimeCalculator calculator, DateTimeOffset now, TimeSpan threshold)
    {
        if (!timer.TryFlagAtRisk(calculator, now, threshold, out var remaining))
        {
            return false;
        }

        Raise(new TicketSlaAtRiskEvent(Id, kind, timer.DueAt, remaining.ToWholeMinutes(), now));
        return true;
    }

    private void AddHistory(TicketChangeType changeType, string? from, string to, DateTimeOffset at)
    {
        _lastHistorySequence++;
        _history.Add(new TicketHistoryEntry(Id, _lastHistorySequence, at, changeType, from, to));
    }
}

public static class TicketErrors
{
    public static readonly Error TitleRequired =
        Error.Validation("Ticket.TitleRequired", "A ticket title is required.");

    public static readonly Error TitleTooLong =
        Error.Validation("Ticket.TitleTooLong", $"The title must be at most {Ticket.TitleMaxLength} characters.");

    public static readonly Error DescriptionTooLong =
        Error.Validation("Ticket.DescriptionTooLong", $"The description must be at most {Ticket.DescriptionMaxLength} characters.");

    public static readonly Error InvalidPriority =
        Error.Validation("Ticket.InvalidPriority", $"Priority must be one of: {string.Join(", ", Enum.GetNames<Priority>())}.");

    public static readonly Error InvalidStatus =
        Error.Validation("Ticket.InvalidStatus", $"Status must be one of: {string.Join(", ", Enum.GetNames<TicketStatus>())}.");

    public static readonly Error FirstResponseAlreadyRecorded =
        Error.Conflict("Ticket.FirstResponseAlreadyRecorded", "The first response has already been recorded.");

    public static Error InvalidTransition(TicketStatus from, TicketStatus to)
    {
        var allowed = TicketStatusTransitions.AllowedFrom(from);
        var options = allowed.Count == 0 ? "none" : string.Join(", ", allowed);
        return Error.Conflict(
            "Ticket.InvalidStatusTransition",
            $"A ticket cannot move from {from} to {to}. Allowed from {from}: {options}.");
    }

    public static Error NotOpen(TicketStatus status) =>
        Error.Conflict("Ticket.NotOpen", $"The ticket is {status} and its SLA can no longer change.");
}
