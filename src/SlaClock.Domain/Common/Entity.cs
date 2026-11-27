namespace SlaClock.Domain.Common;

public abstract class Entity
{
    /// <summary>Client-generated, time-ordered identifier (UUID v7).</summary>
    public Guid Id { get; protected init; } = Guid.CreateVersion7();
}
