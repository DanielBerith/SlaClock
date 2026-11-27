namespace SlaClock.Domain.Common;

public interface IDomainEvent
{
    DateTimeOffset OccurredAt { get; }
}
