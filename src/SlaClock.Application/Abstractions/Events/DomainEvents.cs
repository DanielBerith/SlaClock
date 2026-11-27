using SlaClock.Domain.Common;

namespace SlaClock.Application.Abstractions.Events;

/// <summary>
/// Reacts to a domain event after the change that raised it has been committed. Escalations and
/// notifications plug in here by registering more handlers.
/// </summary>
public interface IDomainEventHandler<in TEvent>
    where TEvent : IDomainEvent
{
    Task HandleAsync(TEvent domainEvent, CancellationToken cancellationToken);
}

public interface IDomainEventDispatcher
{
    Task DispatchAsync(IReadOnlyCollection<IDomainEvent> domainEvents, CancellationToken cancellationToken);
}
