namespace SlaClock.Domain.Policies;

/// <summary>Starts at 1 so a missing value (0) is caught by validation.</summary>
public enum Priority
{
    Low = 1,
    Medium = 2,
    High = 3,
    Critical = 4,
}
