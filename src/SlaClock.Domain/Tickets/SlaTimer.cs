using SlaClock.Domain.Calendars;

namespace SlaClock.Domain.Tickets;

public enum SlaTimerKind
{
    FirstResponse = 1,
    Resolution = 2,
}

public enum SlaTimerState
{
    Running = 1,
    Paused = 2,
    Met = 3,
    Breached = 4,
}

/// <summary>
/// One SLA clock on a ticket (first response or resolution).
/// <para>
/// The deadline is always <c>StartedAt + target + business time spent paused</c>, measured in business
/// time. Pausing and resuming, and changing the target, recalculate it from the same origin, so the
/// results agree however the operations are combined.
/// </para>
/// </summary>
public sealed class SlaTimer
{
    private SlaTimer()
    {
    }

    public int TargetMinutes { get; private set; }

    public DateTimeOffset StartedAt { get; private set; }

    public DateTimeOffset DueAt { get; private set; }

    /// <summary>Set while the timer is paused (ticket waiting on the customer).</summary>
    public DateTimeOffset? PausedAt { get; private set; }

    /// <summary>Business time spent in completed pauses. Already included in <see cref="DueAt"/>.</summary>
    public TimeSpan PausedBusinessTime { get; private set; }

    /// <summary>When the clock stopped: first response recorded, or ticket resolved.</summary>
    public DateTimeOffset? StoppedAt { get; private set; }

    /// <summary>When the breach was detected. Null while the timer is within its target.</summary>
    public DateTimeOffset? BreachedAt { get; private set; }

    /// <summary>When the "about to breach" warning was raised, so it is raised once per deadline.</summary>
    public DateTimeOffset? AtRiskAt { get; private set; }

    public bool IsPaused => PausedAt.HasValue;

    public bool IsStopped => StoppedAt.HasValue;

    public bool IsRunning => !IsPaused && !IsStopped;

    public bool IsBreached => BreachedAt.HasValue;

    public SlaTimerSnapshot Snapshot(BusinessTimeCalculator calculator, DateTimeOffset now)
    {
        var measuredAt = MeasuredAt(now);
        var breached = measuredAt > DueAt;
        var state = breached ? SlaTimerState.Breached
            : IsStopped ? SlaTimerState.Met
            : IsPaused ? SlaTimerState.Paused
            : SlaTimerState.Running;

        var pausedSoFar = PausedBusinessTime;
        if (PausedAt is { } pausedAt && now > pausedAt)
        {
            pausedSoFar += calculator.BusinessTimeBetween(pausedAt, now);
        }

        return new SlaTimerSnapshot(
            State: state,
            TargetMinutes: TargetMinutes,
            DueAt: DueAt,
            BusinessTimeRemaining: calculator.BusinessTimeBetween(measuredAt, DueAt),
            IsPaused: IsPaused,
            IsMet: state == SlaTimerState.Met,
            IsBreached: breached,
            StoppedAt: StoppedAt,
            PausedBusinessTime: pausedSoFar);
    }

    internal static SlaTimer Start(int targetMinutes, DateTimeOffset startedAt, BusinessTimeCalculator calculator)
    {
        var timer = new SlaTimer { TargetMinutes = targetMinutes, StartedAt = startedAt };
        timer.RecalculateDueAt(calculator);
        return timer;
    }

    internal void Pause(DateTimeOffset at)
    {
        if (IsRunning)
        {
            PausedAt = at;
        }
    }

    /// <summary>Ends the pause and pushes the deadline out by the business time spent paused.</summary>
    internal void Resume(DateTimeOffset at, BusinessTimeCalculator calculator)
    {
        if (PausedAt is not { } pausedAt)
        {
            return;
        }

        var paused = calculator.BusinessTimeBetween(pausedAt, at);
        if (paused > TimeSpan.Zero)
        {
            PausedBusinessTime += paused;
        }

        PausedAt = null;
        RecalculateDueAt(calculator);
    }

    internal void Stop(DateTimeOffset at)
    {
        if (!IsStopped)
        {
            StoppedAt = at;
        }
    }

    /// <summary>Applies a new target, recalculating from the original start and keeping paused time.</summary>
    internal void Retarget(int targetMinutes, BusinessTimeCalculator calculator)
    {
        TargetMinutes = targetMinutes;
        AtRiskAt = null;
        RecalculateDueAt(calculator);
    }

    /// <summary>
    /// Brings the breach flag in line with the deadline. Returns true only when the timer has just
    /// become breached. The flag is cleared if a recalculated deadline makes the timer compliant again.
    /// </summary>
    internal bool UpdateBreach(DateTimeOffset now)
    {
        var breached = MeasuredAt(now) > DueAt;
        if (breached == IsBreached)
        {
            return false;
        }

        BreachedAt = breached ? now : null;
        return breached;
    }

    /// <summary>Flags the timer as at risk once, when a running timer is within the threshold.</summary>
    internal bool TryFlagAtRisk(BusinessTimeCalculator calculator, DateTimeOffset now, TimeSpan threshold, out TimeSpan remaining)
    {
        remaining = TimeSpan.Zero;
        if (!IsRunning || IsBreached || AtRiskAt.HasValue)
        {
            return false;
        }

        remaining = calculator.BusinessTimeBetween(now, DueAt);
        if (remaining > threshold)
        {
            return false;
        }

        AtRiskAt = now;
        return true;
    }

    // The instant the timer is measured at: frozen when stopped or paused, otherwise now.
    private DateTimeOffset MeasuredAt(DateTimeOffset now) => StoppedAt ?? PausedAt ?? now;

    private void RecalculateDueAt(BusinessTimeCalculator calculator) =>
        DueAt = calculator.AddBusinessTime(StartedAt, TimeSpan.FromMinutes(TargetMinutes) + PausedBusinessTime);
}

/// <summary>A point-in-time view of a timer, computed live against the business calendar.</summary>
public sealed record SlaTimerSnapshot(
    SlaTimerState State,
    int TargetMinutes,
    DateTimeOffset DueAt,
    TimeSpan BusinessTimeRemaining,
    bool IsPaused,
    bool IsMet,
    bool IsBreached,
    DateTimeOffset? StoppedAt,
    TimeSpan PausedBusinessTime);

public sealed record TicketSlaSnapshot(SlaTimerSnapshot FirstResponse, SlaTimerSnapshot Resolution);
