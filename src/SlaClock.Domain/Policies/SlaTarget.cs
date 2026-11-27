namespace SlaClock.Domain.Policies;

/// <summary>The first-response and resolution targets, in business minutes, for one priority.</summary>
public sealed class SlaTarget
{
    private SlaTarget()
    {
    }

    internal SlaTarget(Priority priority, int firstResponseMinutes, int resolutionMinutes)
    {
        Priority = priority;
        FirstResponseMinutes = firstResponseMinutes;
        ResolutionMinutes = resolutionMinutes;
    }

    public Priority Priority { get; private set; }

    public int FirstResponseMinutes { get; private set; }

    public int ResolutionMinutes { get; private set; }

    internal void Update(int firstResponseMinutes, int resolutionMinutes)
    {
        FirstResponseMinutes = firstResponseMinutes;
        ResolutionMinutes = resolutionMinutes;
    }
}

/// <summary>Input used to create or update a policy's targets.</summary>
public sealed record SlaTargetDefinition(Priority Priority, int FirstResponseMinutes, int ResolutionMinutes);
