using System.Collections.Concurrent;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SlaClock.Application.Abstractions.Events;
using SlaClock.Domain.Common;
using SlaClock.Domain.Tickets.Events;

namespace SlaClock.Infrastructure.Events;

/// <summary>
/// Publishes domain events in process to every registered <see cref="IDomainEventHandler{TEvent}"/>.
/// The change is already committed, so a failing handler is logged and does not fail the request.
/// </summary>
internal sealed class DomainEventDispatcher(IServiceProvider serviceProvider, ILogger<DomainEventDispatcher> logger)
    : IDomainEventDispatcher
{
    private static readonly ConcurrentDictionary<Type, (Type HandlerType, MethodInfo Handle)> HandlerCache = new();

    public async Task DispatchAsync(IReadOnlyCollection<IDomainEvent> domainEvents, CancellationToken cancellationToken)
    {
        foreach (var domainEvent in domainEvents)
        {
            var (handlerType, handle) = HandlerCache.GetOrAdd(domainEvent.GetType(), static eventType =>
            {
                var type = typeof(IDomainEventHandler<>).MakeGenericType(eventType);
                return (type, type.GetMethod(nameof(IDomainEventHandler<IDomainEvent>.HandleAsync))!);
            });

            foreach (var handler in serviceProvider.GetServices(handlerType))
            {
                try
                {
                    await (Task)handle.Invoke(handler, [domainEvent, cancellationToken])!;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError(
                        ex,
                        "Handler {Handler} failed for {EventType}",
                        handler?.GetType().Name,
                        domainEvent.GetType().Name);
                }
            }
        }
    }
}

/// <summary>
/// Placeholder subscriber: logs SLA events. Escalation and notification handlers will sit next to it.
/// </summary>
internal sealed class SlaEventLogger(ILogger<SlaEventLogger> logger)
    : IDomainEventHandler<TicketSlaAtRiskEvent>, IDomainEventHandler<TicketSlaBreachedEvent>
{
    public Task HandleAsync(TicketSlaAtRiskEvent domainEvent, CancellationToken cancellationToken)
    {
        logger.LogWarning(
            "SLA at risk: ticket {TicketId} {Clock} clock is due at {DueAt:u} ({Minutes} business minutes left)",
            domainEvent.TicketId,
            domainEvent.Clock,
            domainEvent.DueAt,
            domainEvent.BusinessMinutesRemaining);
        return Task.CompletedTask;
    }

    public Task HandleAsync(TicketSlaBreachedEvent domainEvent, CancellationToken cancellationToken)
    {
        logger.LogWarning(
            "SLA breached: ticket {TicketId} {Clock} clock was due at {DueAt:u}",
            domainEvent.TicketId,
            domainEvent.Clock,
            domainEvent.DueAt);
        return Task.CompletedTask;
    }
}
