using SlaClock.Domain.Common;

namespace SlaClock.Domain.Tickets.Events;

/// <summary>A running clock is within the at-risk threshold of its deadline. Raised once per deadline.</summary>
public sealed record TicketSlaAtRiskEvent(
    Guid TicketId,
    SlaTimerKind Clock,
    DateTimeOffset DueAt,
    int BusinessMinutesRemaining,
    DateTimeOffset OccurredAt) : IDomainEvent;

/// <summary>A clock has passed its deadline without being met.</summary>
public sealed record TicketSlaBreachedEvent(
    Guid TicketId,
    SlaTimerKind Clock,
    DateTimeOffset DueAt,
    DateTimeOffset OccurredAt) : IDomainEvent;
